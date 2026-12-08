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

    def accept(self, samples):
        self.cursor += len(samples)
        return VadFrame(*self.events.get(self.cursor, (None, [])))

    def cut_at(self, end_sample):
        return clip(0, end_sample) if end_sample < self.cursor else None


class StubAsr:
    def __init__(self, text):
        self.text = text
        self.calls = 0

    async def transcribe(self, _samples, _clock):
        self.calls += 1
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
