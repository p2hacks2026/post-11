import asyncio
import json
from threading import Event

import httpx
import numpy as np
import pytest

from inspire_gateway.models import Completion, Inference, Llama


def sse_lines(*payloads: dict | str) -> bytes:
    lines = []
    for item in payloads:
        if isinstance(item, str):
            lines.append(item)
        else:
            lines.append(f"data: {json.dumps(item, ensure_ascii=False)}")
        lines.append("")
    return ("\n".join(lines) + "\n").encode("utf-8")


class ChunkedByteStream(httpx.AsyncByteStream):
    def __init__(self, chunks, *, error_after=None):
        self.chunks = list(chunks)
        self.error_after = error_after
        self.closed = False

    async def __aiter__(self):
        for chunk in self.chunks:
            yield chunk
        if self.error_after is not None:
            raise self.error_after

    async def aclose(self):
        self.closed = True


class BlockingByteStream(httpx.AsyncByteStream):
    def __init__(self, first_chunk: bytes):
        self.first_chunk = first_chunk
        self.first_sent = asyncio.Event()
        self.closed = False

    async def __aiter__(self):
        yield self.first_chunk
        self.first_sent.set()
        await asyncio.Future()

    async def aclose(self):
        self.closed = True


def test_llama_stream_assembles_text_finish_reason_and_timings():
    async def run():
        seen_body = {}

        def handler(request: httpx.Request) -> httpx.Response:
            seen_body.update(json.loads(request.content.decode("utf-8")))
            body = sse_lines(
                ": keep-alive",
                {"choices": [{"index": 0, "delta": {"role": "assistant", "content": ""}, "finish_reason": None}]},
                {"choices": [{"index": 0, "delta": {"content": "まず"}, "finish_reason": None}]},
                {"choices": [{"index": 0, "delta": {"content": "どこで止まってる？"}, "finish_reason": None}]},
                {
                    "choices": [{"index": 0, "delta": {}, "finish_reason": "stop"}],
                    "timings": {"prompt_ms": 123.5, "cache_n": 0},
                },
                "data: [DONE]",
            )
            return httpx.Response(200, stream=ChunkedByteStream([body[:40], body[40:]]))

        llama = Llama(transport=httpx.MockTransport(handler))
        try:
            completion = await llama([{"role": "user", "content": "迷っています。"}])
            assert seen_body["stream"] is True
            assert seen_body["stop"] == ["\n"]
            assert completion == Completion(
                text="まずどこで止まってる？",
                finish_reason="stop",
                prompt_ms=123.5,
                cached_tokens=0,
            )
        finally:
            await llama.http.aclose()

    asyncio.run(run())


def test_llama_stream_supports_length_finish_reason():
    async def run():
        body = sse_lines(
            {"choices": [{"index": 0, "delta": {"content": "切り分けから試そう。"}, "finish_reason": "length"}]},
            "data: [DONE]",
        )
        llama = Llama(transport=httpx.MockTransport(
            lambda _request: httpx.Response(200, stream=ChunkedByteStream([body])),
        ))
        try:
            completion = await llama([{"role": "user", "content": "迷っています。"}])
            assert completion == Completion(text="切り分けから試そう。", finish_reason="length")
        finally:
            await llama.http.aclose()

    asyncio.run(run())


@pytest.mark.parametrize(("chunks", "error_after", "expected_error"), [
    (
        [sse_lines({"choices": [{"index": 0, "delta": {"content": "途中"}, "finish_reason": None}]})],
        None,
        ValueError,
    ),
    (
        [sse_lines({"choices": [{"index": 0, "delta": {"content": "途中"}, "finish_reason": "stop"}]})],
        None,
        ValueError,
    ),
    (
        [sse_lines({"choices": [{"index": 0, "delta": {"content": "途中"}, "finish_reason": None}]})],
        httpx.ReadError("connection dropped"),
        httpx.ReadError,
    ),
])
def test_llama_stream_disconnect_mid_response_raises(chunks, error_after, expected_error):
    async def run():
        llama = Llama(transport=httpx.MockTransport(
            lambda _request: httpx.Response(
                200, stream=ChunkedByteStream(chunks, error_after=error_after),
            ),
        ))
        try:
            with pytest.raises(expected_error):
                await llama([{"role": "user", "content": "迷っています。"}])
        finally:
            await llama.http.aclose()

    asyncio.run(run())


def test_llama_stream_cancel_closes_response_stream():
    async def run():
        first_chunk = sse_lines(
            {"choices": [{"index": 0, "delta": {"content": "まず"}, "finish_reason": None}]},
        )
        stream = BlockingByteStream(first_chunk)
        llama = Llama(transport=httpx.MockTransport(lambda _request: httpx.Response(200, stream=stream)))
        try:
            task = asyncio.create_task(llama([{"role": "user", "content": "迷っています。"}]))
            await asyncio.wait_for(stream.first_sent.wait(), 2)
            task.cancel()
            with pytest.raises(asyncio.CancelledError):
                await task
            assert stream.closed is True
        finally:
            await llama.http.aclose()

    asyncio.run(run())


def test_asr_slot_releases_when_waiter_times_out():
    async def run():
        first_started = Event()
        release_first = Event()
        started = []

        def decode(samples):
            number = int(samples[0])
            started.append(number)
            if number == 1:
                first_started.set()
                assert release_first.wait(5)
            return f"ok-{number}"

        inference = Inference(lambda: None, decode, None)
        try:
            first = asyncio.create_task(
                inference.transcribe(np.array([1], dtype=np.float32), lambda: 0)
            )
            assert await asyncio.to_thread(first_started.wait, 2)

            with pytest.raises(TimeoutError):
                async with asyncio.timeout(0.05):
                    await inference.transcribe(np.array([2], dtype=np.float32), lambda: 0)

            release_first.set()
            assert (await asyncio.wait_for(first, 2))[0] == "ok-1"
            assert not inference.asr_slot.locked()

            third_text, _, _ = await asyncio.wait_for(
                inference.transcribe(np.array([3], dtype=np.float32), lambda: 0), 2,
            )
            assert third_text == "ok-3"
            assert started == [1, 3]
        finally:
            release_first.set()
            inference.close()

    asyncio.run(run())


def test_asr_slot_releases_when_asr_raises():
    async def run():
        calls = 0

        def decode(_samples):
            nonlocal calls
            calls += 1
            if calls == 1:
                raise RuntimeError("asr failure")
            return "復帰しました"

        inference = Inference(lambda: None, decode, None)
        try:
            with pytest.raises(RuntimeError, match="asr failure"):
                await inference.transcribe(np.array([1], dtype=np.float32), lambda: 0)
            await asyncio.sleep(0)
            assert not inference.asr_slot.locked()

            text, _, _ = await asyncio.wait_for(
                inference.transcribe(np.array([2], dtype=np.float32), lambda: 0), 2,
            )
            assert text == "復帰しました"
            assert calls == 2
            await asyncio.sleep(0)
            assert not inference.asr_slot.locked()
        finally:
            inference.close()

    asyncio.run(run())
