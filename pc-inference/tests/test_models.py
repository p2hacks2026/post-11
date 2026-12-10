import asyncio
import json
from threading import Event
from unittest.mock import AsyncMock

import httpx
import numpy as np
import pytest

from inspire_gateway import models
from inspire_gateway.models import INTENT_PREFIX, Completion, Inference, Llama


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
                    "timings": {"prompt_ms": 123.5, "cache_n": 357, "prompt_n": 11},
                },
                "data: [DONE]",
            )
            return httpx.Response(200, stream=ChunkedByteStream([body[:40], body[40:]]))

        llama = Llama(transport=httpx.MockTransport(handler))
        try:
            completion = await llama([{"role": "user", "content": "迷っています。"}])
            assert seen_body["stream"] is True
            assert seen_body["stop"] == ["\n"]
            assert seen_body["cache_prompt"] is True
            assert seen_body["temperature"] == 0
            assert seen_body["max_tokens"] == 60
            assert seen_body["id_slot"] == 0
            assert completion == Completion(
                text="まずどこで止まってる？",
                finish_reason="stop",
                prompt_ms=123.5,
                cached_tokens=357,
                prompt_tokens=11,
            )
        finally:
            await llama.http.aclose()

    asyncio.run(run())


def test_prime_renders_fixed_prompt_once_and_skips_intent_when_off(monkeypatch):
    monkeypatch.setenv("INSPIRE_INTENT_LLM", "off")

    async def run():
        requests = []
        fixed_prompt = "固定部分<|im_start|>user\n"

        def handler(request: httpx.Request) -> httpx.Response:
            payload = json.loads(request.content)
            requests.append((request.url.path, payload))
            if request.url.path == "/apply-template":
                return httpx.Response(200, json={
                    "prompt": fixed_prompt + payload["messages"][-1]["content"],
                })
            return httpx.Response(200, json={})

        llama = Llama(transport=httpx.MockTransport(handler))
        inference = Inference(None, None, llama)
        classify_intent = AsyncMock(wraps=llama.classify_intent)
        monkeypatch.setattr(llama, "classify_intent", classify_intent)
        try:
            await llama.prime()
            await llama.prime()
            assert await inference.classify_intent("", "架空の相談", 1) == models.IntentDecision(
                "continue", source="disabled",
            )
            classify_intent.assert_not_awaited()
        finally:
            inference.close()
            await llama.http.aclose()

        first, second, *primes = requests
        assert first[0] == second[0] == "/apply-template"
        assert first[1]["messages"][:-1] == second[1]["messages"][:-1]
        assert first[1]["messages"][-1] != second[1]["messages"][-1]
        assert primes == [
            ("/completion", {"prompt": fixed_prompt, "n_predict": 0, "cache_prompt": True, "id_slot": 0}),
        ] * 2

    asyncio.run(run())


@pytest.mark.parametrize(("probability", "expected"), [
    (0.95, "end"), (0.9, "end"), (0.7, "continue"), (None, None),
])
def test_llama_intent_uses_separate_slot_and_checks_probability(monkeypatch, probability, expected):
    monkeypatch.setattr(models, "INTENT_END_THRESHOLD", 0.9)

    async def run():
        requests = []
        tokenize_labels = []

        def handler(request):
            payload = json.loads(request.content)
            if request.url.path == "/apply-template":
                return httpx.Response(200, json={
                    "prompt": "固定<|im_start|>user\n" + payload["messages"][-1]["content"],
                })
            if request.url.path == "/tokenize":
                token_ids = {"end": 10, "continue": 20}
                label = payload["content"]
                tokenize_labels.append(label)
                return httpx.Response(200, json={"tokens": [token_ids[label]]})
            assert request.url.path == "/completion"
            if payload["id_slot"] == 0:
                return httpx.Response(200, json={})
            requests.append(payload)
            assert payload["id_slot"] == 1
            assert payload["cache_prompt"] is True
            if payload["n_predict"] == 0:
                assert payload["prompt"] == INTENT_PREFIX
                return httpx.Response(200, json={})
            assert payload["n_probs"] == 2
            assert payload["post_sampling_probs"] is True
            assert payload["temperature"] == 1
            assert payload["n_predict"] == 1
            assert payload["top_k"] == 2
            assert payload["samplers"] == ["top_k"]
            assert payload["logit_bias"] == [[10, 100], [20, 100]]
            assert payload["grammar"] == 'root ::= "end" | "continue"'
            assert payload["prompt"].startswith(INTENT_PREFIX)
            dialogue = payload["prompt"][len(INTENT_PREFIX):].split("<|im_end|>", 1)[0]
            assert json.loads(dialogue) == {
                "AI": "ほかにありますか？", "user": "大丈夫です",
            }
            body = {"truncated": False, "timings": {"cache_n": 17, "prompt_n": 32}}
            if probability is not None:
                body["completion_probabilities"] = [{"top_probs": [
                    {"id": 10, "prob": probability}, {"id": 20, "prob": 1 - probability},
                ]}]
            return httpx.Response(200, json=body)

        llama = Llama(transport=httpx.MockTransport(handler))
        inference = Inference(None, None, llama)
        try:
            await llama.prime()
            await llama.prime()
            assert tokenize_labels == ["end", "continue"]
            assert [payload["n_predict"] for payload in requests] == [0, 0]
            decision = await inference.classify_intent("ほかにありますか？", "大丈夫です", 1)
            assert decision == (
                models.IntentDecision(expected, 17, 32) if expected else
                models.IntentDecision("continue", source="error")
            )
            assert [payload["n_predict"] for payload in requests] == [0, 0, 1]
        finally:
            inference.close()
            await llama.http.aclose()

    asyncio.run(run())


def test_intent_cooldown_after_three_consecutive_failures(monkeypatch):
    async def run():
        class Stub:
            calls = 0
            intent_llm_enabled = True

            async def classify_intent(self, _previous, _utterance):
                self.calls += 1
                if self.calls == 2:
                    await asyncio.Future()
                if self.calls < 4:
                    raise RuntimeError("private upstream content")
                return models.IntentDecision("continue")

        now = 100
        monkeypatch.setattr(models, "monotonic", lambda: now)
        llm = Stub()
        inference = Inference(None, None, llm)
        try:
            for _ in range(3):
                decision = await inference.classify_intent("", "架空の相談", 0.01)
                assert decision.source == "error"
            now += 59
            assert (await inference.classify_intent("", "架空の相談", 1)).source == "cooldown"
            assert llm.calls == 3
            now += 1
            assert await inference.classify_intent("", "架空の相談", 1) == models.IntentDecision("continue")
            assert llm.calls == 4
        finally:
            inference.close()

    asyncio.run(run())


def test_intent_slot_is_independent_and_cleanup_failure_is_retried(monkeypatch, caplog):
    monkeypatch.setattr(models, "PRIME_RETRY_DELAYS_SECS", (0,))

    async def run():
        can_prime_intent = False

        def handler(request):
            payload = json.loads(request.content)
            if request.url.path == "/apply-template":
                return httpx.Response(200, json={
                    "prompt": "固定<|im_start|>user\n" + payload["messages"][-1]["content"],
                })
            if request.url.path == "/tokenize":
                return httpx.Response(200, json={"tokens": [10 if payload["content"] == "end" else 20]})
            if payload["id_slot"] == 1:
                assert inference.llm_slot.locked() and inference.intent_slot.locked()
                if not can_prime_intent:
                    return httpx.Response(500, text="private upstream content")
            return httpx.Response(200, json={})

        llama = Llama(transport=httpx.MockTransport(handler))
        inference = Inference(None, None, llama)
        classify_intent = AsyncMock(return_value=models.IntentDecision("end"))
        monkeypatch.setattr(llama, "classify_intent", classify_intent)
        try:
            async with inference.llm_slot:
                assert (await inference.classify_intent("", "架空の相談", 1)).intent == "end"
            async with inference.intent_slot:
                assert (await inference.classify_intent("", "架空の相談", 1)).source == "busy"
            classify_intent.assert_awaited_once()

            inference.prime_after_consultation()
            await inference.wait_for_prime()
            assert not inference.llm_ready
            assert caplog.text.count("Could not prepare the LLM intent classifier.") == 1
            can_prime_intent = True
            inference.prime_after_consultation()
            await inference.wait_for_prime()
            assert inference.llm_ready
            can_prime_intent = False
            inference.prime_after_consultation()
            await inference.wait_for_prime()
            assert not inference.llm_ready
            assert caplog.text.count("Could not prepare the LLM intent classifier.") == 2
            assert "private upstream content" not in caplog.text
        finally:
            inference.close()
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


class OrderedLlm:
    def __init__(self):
        self.slot = asyncio.Lock()
        self.generation_started = asyncio.Event()
        self.generation_cancelled = asyncio.Event()
        self.release_generation = asyncio.Event()
        self.prime_started = asyncio.Event()
        self.release_prime = asyncio.Event()
        self.calls = []

    async def __call__(self, name):
        assert not self.slot.locked()
        async with self.slot:
            self.calls.append(name)
            if name == "old":
                self.generation_started.set()
                try:
                    await self.release_generation.wait()
                except asyncio.CancelledError:
                    self.generation_cancelled.set()
                    await self.release_generation.wait()
                    raise
            return Completion("いいね。", "stop")

    async def prime(self):
        assert not self.slot.locked()
        async with self.slot:
            self.calls.append("prime")
            self.prime_started.set()
            await self.release_prime.wait()


def test_prime_waits_for_cancelled_generation_to_release_slot():
    async def run():
        llm = OrderedLlm()
        inference = Inference(None, None, llm)
        try:
            async with asyncio.timeout(2), asyncio.TaskGroup() as group:
                old = group.create_task(inference.generate("old", lambda: 0))
                await llm.generation_started.wait()
                old.cancel()
                await llm.generation_cancelled.wait()
                inference.prime_after_consultation()
                await asyncio.sleep(0)
                assert llm.calls == ["old"]
                llm.release_generation.set()
                await llm.prime_started.wait()
                assert old.cancelled()
                llm.release_prime.set()
                await inference.wait_for_prime()
        finally:
            llm.release_generation.set()
            llm.release_prime.set()
            await inference.wait_for_prime()
            inference.close()

    asyncio.run(run())


@pytest.mark.parametrize("queued_before_prime", [True, False], ids=["queued", "new-consultation"])
def test_prime_runs_before_next_generation(queued_before_prime):
    async def run():
        llm = OrderedLlm()
        inference = Inference(None, None, llm)
        waiting = asyncio.Event()

        async def next_generation():
            waiting.set()
            return await inference.generate("next", lambda: 0)

        try:
            async with asyncio.timeout(2), asyncio.TaskGroup() as group:
                if queued_before_prime:
                    group.create_task(inference.generate("old", lambda: 0))
                    await llm.generation_started.wait()
                    next_turn = group.create_task(next_generation())
                    await waiting.wait()
                inference.prime_after_consultation()
                llm.release_generation.set()
                await llm.prime_started.wait()
                if not queued_before_prime:
                    next_turn = group.create_task(next_generation())
                    await waiting.wait()
                assert not next_turn.done()
                assert llm.calls[-1] == "prime"
                assert "next" not in llm.calls
                llm.release_prime.set()
                await next_turn
            assert llm.calls[-2:] == ["prime", "next"]
        finally:
            llm.release_generation.set()
            llm.release_prime.set()
            await inference.wait_for_prime()
            inference.close()

    asyncio.run(run())


def test_transient_prime_failure_is_retried_before_generation(monkeypatch):
    monkeypatch.setattr("inspire_gateway.models.PRIME_RETRY_DELAYS_SECS", (0.001, 0, 0))

    class FlakyLlm(OrderedLlm):
        async def prime(self):
            if not self.calls:
                self.calls.append("failed prime")
                raise RuntimeError("upstream unavailable")
            await super().prime()

    async def run():
        llm = FlakyLlm()
        inference = Inference(None, None, llm)
        try:
            llm.release_prime.set()
            inference.prime_after_consultation()
            completion, _, _ = await asyncio.wait_for(inference.generate("next", lambda: 0), 2)
            assert completion.finish_reason == "stop"
            assert llm.calls == ["failed prime", "prime", "next"]
            assert inference.llm_ready is True
        finally:
            await inference.wait_for_prime()
            inference.close()

    asyncio.run(run())
