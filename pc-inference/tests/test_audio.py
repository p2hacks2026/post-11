import asyncio

import numpy as np
import pytest

from inspire_gateway.audio import Audio, LONG_PAUSE, MAX_UTTERANCE, SHORT_PAUSE
from inspire_gateway.metrics import displayed_metric
from inspire_gateway.models import Segment, VadFrame, WINDOW_SAMPLES


class ScriptedVad:
    def __init__(self, events):
        self.events = events
        self.cursor = 0
        self.active_start = 0

    def accept(self, samples):
        self.cursor += len(samples)
        frame = VadFrame(*self.events.get(self.cursor, (None, [])))
        if frame.start_sample is not None:
            self.active_start = frame.start_sample
        return frame

    def cut_at(self, end_sample):
        if end_sample >= self.cursor:
            return None
        segment = clip(self.active_start, end_sample)
        self.active_start = end_sample
        return segment


class StubAsr:
    def __init__(self, text):
        self.text = text
        self.calls = 0

    async def transcribe(self, _samples, _clock):
        self.calls += 1
        return self.text, 0, 0


class DelayedAsr:
    def __init__(self, text, *, release_first_n=0):
        self.text = text
        self.release_first_n = release_first_n
        self.release = asyncio.Event()
        self.calls = 0

    async def transcribe(self, _samples, _clock):
        self.calls += 1
        if self.calls > self.release_first_n:
            await self.release.wait()
        return self.text, 0, 0


def clip(start_sample, end_sample):
    return Segment(start_sample, np.zeros(end_sample - start_sample, dtype=np.float32))


async def feed_to(audio, sample):
    while audio.processed_samples < sample:
        await audio.feed(bytes(WINDOW_SAMPLES * 2), audio.processed_samples / 16)
        await asyncio.sleep(0)


def make_audio(segments, next_start=None, text="相談です。"):
    events = {512: (0, [])}
    for reported_at, segment in segments:
        events[reported_at] = (None, [segment])
    if next_start is not None:
        reported_at = (next_start // WINDOW_SAMPLES + 1) * WINDOW_SAMPLES
        events[reported_at] = (next_start, [])

    messages = []

    async def send(message):
        messages.append(message)

    audio = Audio(StubAsr(text), ScriptedVad(events), lambda: 0, send)
    return audio, messages


@pytest.mark.parametrize(("text", "pause"), [("相談です。", SHORT_PAUSE), ("迷っているけど。", LONG_PAUSE)])
def test_final_at_pause_threshold(text, pause):
    async def run():
        # Choose an end sample so the decision lands exactly on a window boundary.
        end = 8192 - pause % WINDOW_SAMPLES
        audio, messages = make_audio([(12288, clip(0, end))], text=text)
        await feed_to(audio, end + pause - WINDOW_SAMPLES)
        assert [msg["type"] for msg in messages] == ["speech_start"]
        await feed_to(audio, end + pause)
        assert messages[-1]["type"] == "utterance_final"
        assert messages[-1]["end_audio_ms"] == end / 16
        assert await audio.transcribe([audio.finalized["u1"]]) == (text, 0, 0)
        assert audio.inference.calls == 1

    asyncio.run(run())


@pytest.mark.parametrize(("gap", "starts"), [(SHORT_PAUSE - 1, ["u1"]), (SHORT_PAUSE + 1, ["u1", "u2"])])
def test_ids_across_pause(gap, starts):
    async def run():
        end = 8192 - SHORT_PAUSE % WINDOW_SAMPLES
        next_start = end + gap
        audio, messages = make_audio([(12288, clip(0, end))], next_start)
        await feed_to(audio, next_start + WINDOW_SAMPLES)
        assert [msg["utterance_id"] for msg in messages if msg["type"] == "speech_start"] == starts

    asyncio.run(run())


@pytest.mark.parametrize("is_confirmed", [False, True])
def test_candidate_at_deadline_defers_final_until_confirmed_or_rejected(is_confirmed):
    async def run():
        end = 8192 - SHORT_PAUSE % WINDOW_SAMPLES
        deadline = end + SHORT_PAUSE
        audio, messages = make_audio([(12288, clip(0, end))])
        audio.vad.events[deadline] = (None, [], True)
        audio.vad.events[deadline + WINDOW_SAMPLES] = (None, [], True)
        next_start = deadline - WINDOW_SAMPLES if is_confirmed else None
        audio.vad.events[deadline + 2 * WINDOW_SAMPLES] = (next_start, [], is_confirmed)

        await feed_to(audio, deadline + WINDOW_SAMPLES)
        assert [msg["type"] for msg in messages] == ["speech_start"]
        await feed_to(audio, deadline + 2 * WINDOW_SAMPLES)
        assert ("u1" in audio.finalized) is not is_confirmed
        if is_confirmed:
            assert audio.current.id == "u1"
        else:
            assert messages[-1]["type"] == "utterance_final"
        audio.close()

    asyncio.run(run())


def test_max_duration_cuts_continuous_speech():
    async def run():
        reported_at = (MAX_UTTERANCE // WINDOW_SAMPLES + 1) * WINDOW_SAMPLES
        audio, messages = make_audio([])
        await feed_to(audio, reported_at)
        assert messages[-2] == {
            "type": "utterance_final", "utterance_id": "u1",
            "start_audio_ms": 0, "end_audio_ms": 25000,
        }
        assert messages[-1] == {"type": "speech_start", "utterance_id": "u2", "audio_ms": 25000}
        audio.close()

    asyncio.run(run())


def test_speech_end_uses_frame_arrival_after_buffered_audio():
    async def run():
        # The buffered prefix advances the audio clock by 896 ms at once.
        burst_samples = 14336
        latest_end_sample = 16384
        audio, _messages = make_audio([
            (5120, clip(0, 2048)),
            (20480, clip(burst_samples, latest_end_sample)),
        ], next_start=burst_samples)
        await audio.feed(bytes(burst_samples * 2), 5)
        await asyncio.sleep(0)

        while audio.processed_samples < 25088:
            window_index = (audio.processed_samples - burst_samples) // WINDOW_SAMPLES + 1
            await audio.feed(bytes(WINDOW_SAMPLES * 2), 5 + window_index * 32)
            await asyncio.sleep(0)

        assert audio.finalized["u1"].speech_end_received_ms == 5
        latest = audio.finalized["u2"]
        assert latest.end_sample == latest_end_sample
        assert latest.speech_end_received_ms == 133
        transcript = {"intent": "end", "timings": {
            "speech_end": latest.speech_end_received_ms, "vad_end": 389,
            "final": 645, "asr_start": 390, "asr_end": 490, "sent": 650,
        }}
        row = displayed_metric("session", 1, transcript, None, 10, 4)
        assert row["total_ms"] == 529
        audio.close()

    asyncio.run(run())


@pytest.mark.parametrize(("text", "completes_at_800ms", "finalizes_at_800ms"), [
    ("相談です。", True, True),
    ("迷っているけど。", True, False),
    ("相談です。", False, False),
])
def test_slow_speculative_asr_waits_then_finalizes_by_ending(
    text, completes_at_800ms, finalizes_at_800ms,
):
    async def run():
        end = 8192 - LONG_PAUSE % WINDOW_SAMPLES
        asr = DelayedAsr(text)
        messages = []

        async def send(message):
            messages.append(message)

        events = {512: (0, []), 12288: (None, [clip(0, end)])}
        audio = Audio(asr, ScriptedVad(events), lambda: 0, send)
        try:
            # Past 0.5 s while speculative ASR is still running: must wait.
            await feed_to(audio, end + SHORT_PAUSE + WINDOW_SAMPLES)
            assert [msg["type"] for msg in messages] == ["speech_start"]

            # Around 0.8 s after speech end.
            at_800ms = ((end + 12800) // WINDOW_SAMPLES + 1) * WINDOW_SAMPLES
            await feed_to(audio, at_800ms - WINDOW_SAMPLES)
            assert [msg["type"] for msg in messages] == ["speech_start"]

            if completes_at_800ms:
                asr.release.set()
                await asyncio.sleep(0)

            await feed_to(audio, at_800ms)
            if finalizes_at_800ms:
                assert messages[-1]["type"] == "utterance_final"
                assert messages[-1]["end_audio_ms"] == end / 16
                assert await audio.transcribe([audio.finalized["u1"]]) == (text, 0, 0)
                assert asr.calls == 1
                return

            assert [msg["type"] for msg in messages] == ["speech_start"]
            await feed_to(audio, end + LONG_PAUSE - WINDOW_SAMPLES)
            assert [msg["type"] for msg in messages] == ["speech_start"]
            await feed_to(audio, end + LONG_PAUSE)
            assert messages[-1]["type"] == "utterance_final"
            assert messages[-1]["end_audio_ms"] == end / 16
        finally:
            audio.close()

    asyncio.run(run())


def test_discard_finalized_before_through_real_finalization():
    async def run():
        # Let u1's speculative decodes finish immediately so u1 finalizes at SHORT_PAUSE,
        # while u2..u4 stay pending so we also verify their recognitions are cancelled on discard.
        asr = DelayedAsr("相談です。", release_first_n=2)
        messages = []

        async def send(message):
            messages.append(message)

        u2_start = 25600
        u2_end = u2_start + MAX_UTTERANCE
        u3_end = u2_end + 2432
        u4_start = u3_end + LONG_PAUSE + 4096
        u4_end = u4_start + 2048
        events = {
            512: (0, []),
            6144: (None, [clip(0, 4096)]),
            8704: (8192, []),
            14336: (None, [clip(8192, 12288)]),
            u2_start + WINDOW_SAMPLES: (u2_start, []),
            ((u3_end // WINDOW_SAMPLES) + 4) * WINDOW_SAMPLES: (None, [clip(u2_end, u3_end)]),
            ((u4_start // WINDOW_SAMPLES) + 1) * WINDOW_SAMPLES: (u4_start, []),
            ((u4_end // WINDOW_SAMPLES) + 4) * WINDOW_SAMPLES: (None, [clip(u4_start, u4_end)]),
        }
        audio = Audio(asr, ScriptedVad(events), lambda: 0, send)
        try:
            await feed_to(audio, ((u4_end + LONG_PAUSE) // WINDOW_SAMPLES + 1) * WINDOW_SAMPLES)
            final_ids = [msg["utterance_id"] for msg in messages if msg["type"] == "utterance_final"]
            assert final_ids == ["u1", "u2", "u3", "u4"]
            assert list(audio.finalized) == ["u1", "u2", "u3", "u4"]
            assert len(audio.finalized["u1"].segments) == 2
            assert audio.finalized["u2"].end_sample - audio.finalized["u2"].start_sample == MAX_UTTERANCE

            u2_recognition = audio.finalized["u2"].recognition
            u3_recognition = audio.finalized["u3"].recognition
            u4_recognition = audio.finalized["u4"].recognition

            audio.discard_finalized_before("u3")
            await asyncio.sleep(0)
            assert list(audio.finalized) == ["u3", "u4"]
            assert u2_recognition.cancelled()
            assert not u3_recognition.cancelled()
            assert not u4_recognition.cancelled()

            audio.discard_finalized_before("u4")
            await asyncio.sleep(0)
            assert list(audio.finalized) == ["u4"]
            assert u3_recognition.cancelled()
            assert not u4_recognition.cancelled()
        finally:
            audio.close()

    asyncio.run(run())


def test_shared_recognition_survives_single_waiter_cancel_and_cancels_when_none_left():
    async def run():
        asr = DelayedAsr("相談です。")

        async def send(_message):
            pass

        end = 8192 - LONG_PAUSE % WINDOW_SAMPLES
        audio = Audio(asr, ScriptedVad({512: (0, []), 12288: (None, [clip(0, end)])}), lambda: 0, send)
        try:
            await feed_to(audio, end + LONG_PAUSE)
            utterance = audio.finalized["u1"]
            shared = utterance.recognition
            assert shared is not None and not shared.done()

            first = asyncio.create_task(audio.transcribe([utterance]))
            second = asyncio.create_task(audio.transcribe([utterance]))
            await asyncio.sleep(0)

            first.cancel()
            with pytest.raises(asyncio.CancelledError):
                await first
            assert not shared.cancelled()
            assert utterance.recognition is shared

            asr.release.set()
            assert await second == ("相談です。", 0, 0)
            assert asr.calls == 1

            # When every waiter on a new pending recognition is cancelled, the task cancels.
            asr.release.clear()
            utterance.recognition = None
            third = asyncio.create_task(audio.transcribe([utterance]))
            fourth = asyncio.create_task(audio.transcribe([utterance]))
            await asyncio.sleep(0)
            pending = utterance.recognition
            assert pending is not None and not pending.done()

            third.cancel()
            with pytest.raises(asyncio.CancelledError):
                await third
            assert not pending.cancelled()

            fourth.cancel()
            with pytest.raises(asyncio.CancelledError):
                await fourth
            await asyncio.sleep(0)
            assert pending.cancelled()
            assert utterance.recognition is None
        finally:
            audio.close()

    asyncio.run(run())
