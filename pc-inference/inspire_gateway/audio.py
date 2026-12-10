"""PCM framing and utterance assembly on the audio sample clock."""
import asyncio
from collections import deque
from collections.abc import Awaitable, Callable
from dataclasses import dataclass, field

import numpy as np

from .language import trails_off
from .models import SAMPLE_RATE, VAD_BUFFER_SAMPLES, WINDOW_SAMPLES, Inference, Segment, Vad

SAMPLES_PER_MS = SAMPLE_RATE // 1000
PCM_SAMPLE_BYTES = 2
SHORT_PAUSE = SAMPLE_RATE // 2
LONG_PAUSE = SAMPLE_RATE * 12 // 10
MAX_UTTERANCE = 25 * SAMPLE_RATE
Recognition = tuple[str, float, float]


@dataclass
class Utterance:
    id: str
    start_sample: int
    segments: list[Segment] = field(default_factory=list)
    vad_end_ms: float = 0
    speech_end_received_ms: float = 0
    final_ms: float = 0
    recognition: asyncio.Task[Recognition] | None = None
    recognition_waiters: int = 0

    @property
    def end_sample(self) -> int:
        return self.segments[-1].end_sample

    def cancel_recognition(self):
        if self.recognition is not None:
            if self.recognition.done() and not self.recognition.cancelled():
                self.recognition.exception()
            self.recognition.cancel()
            self.recognition = None
        self.recognition_waiters = 0


class Audio:
    def __init__(
        self, inference: Inference, vad: Vad, clock: Callable[[], float],
        send: Callable[[dict], Awaitable[None]], *, eager_recognition: bool = True,
    ):
        self.inference = inference
        self.vad = vad
        self.clock = clock
        self.send = send
        self.eager_recognition = eager_recognition
        self.tail = b""
        self.received_bytes = 0
        self.frame_receipts: deque[tuple[int, float]] = deque()
        self.processed_samples = 0
        self.current: Utterance | None = None
        self.finalized: dict[str, Utterance] = {}
        self.is_speaking = False
        self.next_id = 1

    async def feed(self, pcm: bytes, received_ms: float):
        if not pcm:
            return
        self.received_bytes += len(pcm)
        self.frame_receipts.append((self.received_bytes, received_ms))
        pcm = self.tail + pcm
        window_bytes = WINDOW_SAMPLES * PCM_SAMPLE_BYTES
        complete_bytes = len(pcm) // window_bytes * window_bytes
        self.tail = pcm[complete_bytes:]
        for offset in range(0, complete_bytes, window_bytes):
            window = np.frombuffer(pcm, dtype="<i2", count=WINDOW_SAMPLES, offset=offset)
            await self._accept_window(window.astype(np.float32) / 32768)

    async def _accept_window(self, window: np.ndarray):
        self.processed_samples += len(window)
        frame = self.vad.accept(window)
        for segment in frame.segments:
            if self.current is None:
                await self._speech_start(segment.start_sample)
            await self._segment_end(segment)
        # The detector cannot emit samples older than its waveform buffer.
        oldest_sample = self.processed_samples - VAD_BUFFER_SAMPLES
        oldest_byte = oldest_sample * PCM_SAMPLE_BYTES
        while self.frame_receipts and self.frame_receipts[0][0] <= oldest_byte:
            self.frame_receipts.popleft()
        if frame.start_sample is not None:
            if self.current is not None and not self.is_speaking:
                pause_samples = frame.start_sample - self.current.end_sample
                if pause_samples >= self._pause_limit(self.current):
                    await self._finalize()
            await self._speech_start(frame.start_sample)
        if self.current is None:
            return
        if self.is_speaking:
            await self._cut_long_utterance()
        elif not frame.has_speech_candidate:
            if self.processed_samples - self.current.end_sample >= self._pause_limit(self.current):
                await self._finalize()

    async def _cut_long_utterance(self):
        end_sample = self.current.start_sample + MAX_UTTERANCE
        if self.processed_samples < end_sample:
            return
        segment = self.vad.cut_at(end_sample)
        if segment is not None:
            await self._segment_end(segment)
            await self._speech_start(end_sample)

    async def _speech_start(self, start_sample: int):
        self.is_speaking = True
        if self.current is not None:
            self.current.cancel_recognition()
            return
        utterance_id = f"u{self.next_id}"
        self.next_id += 1
        self.current = Utterance(utterance_id, start_sample)
        await self.send({
            "type": "speech_start", "utterance_id": utterance_id,
            "audio_ms": start_sample / SAMPLES_PER_MS,
        })

    async def _segment_end(self, segment: Segment):
        utterance = self.current
        self.is_speaking = False
        utterance.segments.append(segment)
        end_byte = segment.end_sample * PCM_SAMPLE_BYTES
        # Segment end is exclusive; the frame that completes the last sample
        # can end at exactly that byte, including across split PCM samples.
        utterance.speech_end_received_ms = next(
            receipt_ms for frame_end, receipt_ms in self.frame_receipts if frame_end >= end_byte
        )
        utterance.vad_end_ms = self.clock()
        if self.eager_recognition:
            utterance.recognition = self._start_recognition([utterance])
        if utterance.end_sample - utterance.start_sample >= MAX_UTTERANCE:
            await self._finalize()

    def _pause_limit(self, utterance: Utterance) -> int:
        recognition = utterance.recognition
        if recognition is None:
            return SHORT_PAUSE
        if not recognition.done():
            return LONG_PAUSE
        if not recognition.cancelled() and recognition.exception() is None:
            if trails_off(recognition.result()[0]):
                return LONG_PAUSE
        return SHORT_PAUSE

    async def _finalize(self):
        utterance = self.current
        self.current = None
        utterance.final_ms = self.clock()
        self.finalized[utterance.id] = utterance
        await self.send({
            "type": "utterance_final", "utterance_id": utterance.id,
            "start_audio_ms": utterance.start_sample / SAMPLES_PER_MS,
            "end_audio_ms": utterance.end_sample / SAMPLES_PER_MS,
        })

    def discard_finalized_before(self, oldest_requested_id: str):
        # Finalization order is the order in which IDs are assigned.
        while (oldest_id := next(iter(self.finalized))) != oldest_requested_id:
            self.finalized.pop(oldest_id).cancel_recognition()

    async def transcribe(self, utterances: list[Utterance]) -> Recognition:
        if len(utterances) != 1:
            return await self._start_recognition(utterances)
        utterance = utterances[0]
        recognition = utterance.recognition
        if recognition is None or recognition.cancelled() or recognition.cancelling():
            recognition = utterance.recognition = self._start_recognition(utterances)
            utterance.recognition_waiters = 0
        utterance.recognition_waiters += 1
        try:
            return await asyncio.shield(recognition)
        except asyncio.CancelledError:
            is_last_waiter = utterance.recognition is recognition and utterance.recognition_waiters == 1
            if is_last_waiter and not recognition.done():
                utterance.cancel_recognition()
            raise
        finally:
            if utterance.recognition is recognition:
                utterance.recognition_waiters -= 1

    def _start_recognition(self, utterances: list[Utterance]) -> asyncio.Task[Recognition]:
        samples = utterance_samples(utterances)
        return asyncio.create_task(self.inference.transcribe(samples, self.clock))

    def close(self):
        for utterance in self.finalized.values():
            utterance.cancel_recognition()
        if self.current is not None:
            self.current.cancel_recognition()
        self.current = None
        self.finalized.clear()
        self.frame_receipts.clear()
        self.tail = b""


def utterance_samples(utterances: list[Utterance]) -> np.ndarray:
    return np.concatenate([
        segment.samples for utterance in utterances for segment in utterance.segments
    ])
