import asyncio
import json
from threading import Event

import numpy as np
import pytest

from inspire_gateway.audio import Utterance
from inspire_gateway.models import Inference, Segment
from inspire_gateway.session import Consultation
from test_protocol import HELLO


class StubWire:
    def __init__(self):
        self.inbound = asyncio.Queue()
        self.outbound = asyncio.Queue()
        self.sent = []

    async def accept(self):
        pass

    async def receive(self):
        return await self.inbound.get()

    async def close(self):
        pass

    async def send_json(self, message):
        self.sent.append(message)
        self.outbound.put_nowait(message)

    def send(self, **message):
        self.inbound.put_nowait({"type": "websocket.receive", "text": json.dumps(message)})

    async def received(self):
        return await asyncio.wait_for(self.outbound.get(), 2)


class ObservableInference(Inference):
    def __init__(self, decode):
        super().__init__(lambda: None, decode, None)
        self.second_queued = asyncio.Event()
        self.merge_queued = asyncio.Event()

    async def transcribe(self, samples, clock):
        if samples[0] == 2:
            self.second_queued.set()
        if samples.size == 2:
            self.merge_queued.set()
        return await super().transcribe(samples, clock)


class SlowAsr:
    def __init__(self):
        self.first_started = Event()
        self.release_first = Event()
        self.started = []

    def __call__(self, samples):
        number = int(samples[0])
        self.started.append(number)
        if number == 1:
            self.first_started.set()
            assert self.release_first.wait(5)
        return "続けたいです"


def add_utterance(consultation, number):
    utterance_id = f"u{number}"
    segment = Segment(number * 512, np.array([number], dtype=np.float32))
    utterance = Utterance(utterance_id, segment.start_sample, [segment])
    audio = consultation.audio
    audio.finalized[utterance_id] = utterance
    utterance.recognition = asyncio.create_task(
        consultation.inference.transcribe(segment.samples, consultation.clock)
    )
    return utterance_id


def test_twenty_turns_keep_only_current_turn_utterances():
    async def run():
        inference = Inference(lambda: None, lambda _samples: "続けたいです", None)
        wire = StubWire()
        consultation = Consultation(wire, inference, None)
        try:
            wire.send(**HELLO)
            running = asyncio.create_task(consultation.run())
            assert (await wire.received())["type"] == "ready"
            for turn in range(1, 21):
                first = add_utterance(consultation, 2 * turn - 1)
                wire.send(type="transcribe", job_id=f"first-{turn}", turn_id=turn, utterance_ids=[first])
                assert (await wire.received())["type"] == "transcript"
                assert list(consultation.audio.finalized) == [first]

                second = add_utterance(consultation, 2 * turn)
                wire.send(
                    type="transcribe", job_id=f"merged-{turn}", turn_id=turn,
                    utterance_ids=[second, first],
                )
                assert (await wire.received())["type"] == "transcript"
                assert list(consultation.audio.finalized) == [first, second]

            wire.send(type="transcribe", job_id="old", turn_id=20, utterance_ids=["u1"])
            assert (await wire.received())["code"] == "unknown_utterance"
            wire.send(type="bye", reason="user_closed")
            await asyncio.wait_for(running, 2)
            assert not consultation.audio.finalized
        finally:
            inference.close()

    asyncio.run(run())


@pytest.mark.parametrize("action", ["cancel", "bye", "disconnect"])
def test_queued_asr_is_discarded_and_active_asr_cannot_send_after_close(action):
    async def run():
        decode = SlowAsr()
        inference = ObservableInference(decode)
        wire = StubWire()
        consultation = Consultation(wire, inference, None)
        try:
            wire.send(**HELLO)
            running = asyncio.create_task(consultation.run())
            assert (await wire.received())["type"] == "ready"
            first = add_utterance(consultation, 1)
            wire.send(type="transcribe", job_id="active", turn_id=1, utterance_ids=[first])
            assert await asyncio.to_thread(decode.first_started.wait, 2)
            second = add_utterance(consultation, 2)
            wire.send(type="transcribe", job_id="queued", turn_id=1, utterance_ids=[first, second])
            # Both the speculative decode and the merged job are waiting.
            await asyncio.wait_for(inference.second_queued.wait(), 2)
            await asyncio.wait_for(inference.merge_queued.wait(), 2)
            wire.send(type="ping", client_ms=0)
            assert (await wire.received())["type"] == "pong"

            if action == "cancel":
                wire.send(type="cancel", job_id="queued")
                wire.send(type="ping", client_ms=1)
                assert (await wire.received())["type"] == "pong"
                # Release the worker while the consultation is still open.
                decode.release_first.set()
                assert (await wire.received())["job_id"] == "active"
                wire.send(type="bye", reason="user_closed")
            elif action == "bye":
                wire.send(type="bye", reason="user_closed")
            else:
                wire.inbound.put_nowait({"type": "websocket.disconnect"})
            await asyncio.wait_for(running, 2)
            decode.release_first.set()
            await asyncio.wait_for(
                inference.transcribe(np.array([3], dtype=np.float32), lambda: 0), 2,
            )
            # The new submission cannot run until all older waiters are done.
            expected_starts = [1, 2, 3] if action == "cancel" else [1, 3]
            assert decode.started == expected_starts
            results = [message["job_id"] for message in wire.sent if message["type"] == "transcript"]
            assert results == (["active"] if action == "cancel" else [])
        finally:
            decode.release_first.set()
            inference.close()

    asyncio.run(run())


def test_cancel_waiting_speculative_decode_and_retry_same_utterance():
    async def run():
        decode = SlowAsr()
        inference = ObservableInference(decode)
        wire = StubWire()
        consultation = Consultation(wire, inference, None)
        try:
            blocker = asyncio.create_task(
                inference.transcribe(np.array([1], dtype=np.float32), lambda: 0)
            )
            assert await asyncio.to_thread(decode.first_started.wait, 2)
            wire.send(**HELLO)
            running = asyncio.create_task(consultation.run())
            assert (await wire.received())["type"] == "ready"
            utterance_id = add_utterance(consultation, 2)
            wire.send(type="transcribe", job_id="cancel-me", turn_id=1, utterance_ids=[utterance_id])
            await asyncio.wait_for(inference.second_queued.wait(), 2)
            wire.send(type="ping", client_ms=0)
            assert (await wire.received())["type"] == "pong"
            wire.send(type="cancel", job_id="cancel-me")
            wire.send(type="ping", client_ms=1)
            assert (await wire.received())["type"] == "pong"
            decode.release_first.set()
            await asyncio.wait_for(blocker, 2)
            await asyncio.wait_for(
                inference.transcribe(np.array([3], dtype=np.float32), lambda: 0), 2,
            )
            assert decode.started == [1, 3]

            wire.send(type="transcribe", job_id="retry", turn_id=1, utterance_ids=[utterance_id])
            transcript = await wire.received()
            assert (transcript["type"], transcript["job_id"]) == ("transcript", "retry")
            assert decode.started == [1, 3, 2]
            wire.send(type="bye", reason="user_closed")
            await asyncio.wait_for(running, 2)
        finally:
            decode.release_first.set()
            inference.close()

    asyncio.run(run())


@pytest.mark.parametrize("cancel_mode", ["cancel", "deadline"])
def test_cancelling_one_shared_transcribe_keeps_other_returning_transcript(cancel_mode):
    async def run():
        decode = SlowAsr()
        inference = ObservableInference(decode)
        wire = StubWire()
        consultation = Consultation(wire, inference, None)
        try:
            wire.send(**HELLO)
            running = asyncio.create_task(consultation.run())
            assert (await wire.received())["type"] == "ready"
            utterance_id = add_utterance(consultation, 1)
            assert await asyncio.to_thread(decode.first_started.wait, 2)

            first_deadline = 50 if cancel_mode == "deadline" else 3000
            wire.send(
                type="transcribe", job_id="first", turn_id=1,
                utterance_ids=[utterance_id], deadline_ms=first_deadline,
            )
            wire.send(
                type="transcribe", job_id="second", turn_id=1,
                utterance_ids=[utterance_id], deadline_ms=3000,
            )
            wire.send(type="ping", client_ms=0)
            assert (await wire.received())["type"] == "pong"

            if cancel_mode == "cancel":
                wire.send(type="cancel", job_id="first")
                wire.send(type="ping", client_ms=1)
                assert (await wire.received())["type"] == "pong"
            else:
                error = await wire.received()
                assert (error["type"], error["code"], error["job_id"]) == (
                    "error", "deadline_exceeded", "first",
                )

            decode.release_first.set()
            transcript = await wire.received()
            assert (transcript["type"], transcript["job_id"]) == ("transcript", "second")
            assert decode.started == [1]

            wire.send(type="bye", reason="user_closed")
            await asyncio.wait_for(running, 2)
            assert [
                msg["job_id"] for msg in wire.sent if msg["type"] == "transcript"
            ] == ["second"]
        finally:
            decode.release_first.set()
            inference.close()

    asyncio.run(run())
