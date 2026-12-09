import asyncio
import json
from threading import Event

from fastapi.testclient import TestClient
import httpx
import pytest

from inspire_gateway import work_context
from inspire_gateway import app as gateway_app
from inspire_gateway.language import FIXED_MESSAGE_COUNT, make_prompt
from inspire_gateway.models import Completion, Inference, Llama
from inspire_gateway.protocol import Context
from inspire_gateway.work_context import ContextDelta, Statement, WorkSummary
from test_gateway import DEBUG_BASE as BASE, URL as CONSULT
from test_gateway import StubLlm, StubVad, generate, hello
from test_protocol import CONTEXT

SUMMARY = {
    "purpose": "展示を企画する", "discussion": "", "current_issue": "",
    "ideas": [], "open_issues": [],
}
EMPTY_DELTA = {
    "purpose": "", "current_issue": "", "discussion_add": "",
    "ideas_add": [], "open_issues_add": [], "resolved": [],
}


class ContextLlm(StubLlm):
    def __init__(self):
        super().__init__()
        self.completion = Completion("小学生向けなら、恐竜の足あとが面白そう。", "stop")
        self.mode = "success"

    async def integrate_context(self, summary, entries):
        self.started.set()
        if self.mode == "block":
            try:
                await asyncio.Future()
            finally:
                self.cancelled.set()
        if self.mode == "invalid":
            raise ValueError("bad JSON")
        return ContextDelta.model_validate({
            **EMPTY_DELTA, "purpose": "ア" * 201,
            "ideas_add": [f"{index}" + "案" * 60 for index in range(10)],
        })


@pytest.fixture
def context_gateway(tmp_path, monkeypatch):
    llm = ContextLlm()
    context = work_context.WorkContext()
    monkeypatch.setattr(gateway_app, "WorkContext", lambda: context)
    inference = Inference(StubVad, lambda _: "展示の題は恐竜です。", llm)
    app = gateway_app.create_app(inference, tmp_path, debug=True, port=18765)
    try:
        with TestClient(app, base_url=BASE) as client:
            yield client, llm, context, inference
    finally:
        inference.close()


def acknowledge_display(socket, reply):
    socket.send_json({
        "type": "displayed", "job_id": reply["job_id"], "turn_id": reply["turn_id"],
        "received_to_displayed_ms": 0, "rtt_ms": 0,
    })
    socket.send_json({"type": "ping", "client_ms": 0})
    assert socket.receive_json()["type"] == "pong"


def test_integration_preserves_pending_on_failure_and_commits_bounded_summary(context_gateway):
    client, llm, context, inference, *_ = context_gateway

    async def check():
        original = context.append("consult_user", "展示の題は恐竜です。")
        llm.mode = "invalid"
        context.start_integration(inference)
        await context.integration_task
        assert context.last_integration["status"] == "failed"
        assert context.summary == WorkSummary.empty()
        assert list(context.pending) == [original]
        llm.mode = "success"
        context.start_integration(inference)
        assert context.integration_task is None
        context.append("consult_user", "新しい発言です。")
        context.start_integration(inference)
        await context.integration_task
        assert context.last_integration["status"] == "success"
        assert context.summary.purpose == "ア" * 200
        assert context.summary.ideas == [f"{index}" + "案" * 59 for index in range(2, 10)]
        assert not context.pending
        assert [entry.text for entry in context.processed] == [original.text, "新しい発言です。"]

    client.portal.call(check)
    assert llm.primed.wait(2)


def test_consultation_cancels_integration_and_preserves_pending(context_gateway):
    client, llm, context, inference, *_ = context_gateway
    llm.mode = "block"
    original = client.portal.call(context.append, "consult_user", "展示の題は恐竜です。")
    client.portal.call(context.start_integration, inference)
    assert llm.started.wait(2)
    with client.websocket_connect(CONSULT) as consult:
        hello(consult)
        assert llm.cancelled.wait(2)
        client.portal.call(context.start_integration, inference)
        assert client.portal.call(lambda: context.last_integration["status"]) == "cancelled"
        assert client.portal.call(lambda: list(context.pending)) == [original]


def test_consultation_uses_hello_snapshot_and_collects_both_speakers(context_gateway):
    client, _, context, *_ = context_gateway
    context.summary = WorkSummary.model_validate(SUMMARY)
    with client.websocket_connect(CONSULT) as socket:
        hello(socket, debug=True)
        socket.send_bytes(bytes(50 * 1024))
        assert socket.receive_json()["type"] == "speech_start"
        utterance = socket.receive_json()
        socket.send_json({"type": "transcribe", "job_id": "asr", "turn_id": 1,
                          "utterance_ids": [utterance["utterance_id"]]})
        assert socket.receive_json()["type"] == "transcript"
        generate(socket)
        reply = socket.receive_json()
        assert reply["type"] == "reply"
        prompt = socket.receive_json()["input"]
        assert client.portal.call(lambda: [entry.source for entry in context.pending]) == ["consult_user"]
        acknowledge_display(socket, reply)
        assert client.portal.call(lambda: [entry.source for entry in context.pending]) == ["consult_user", "consult_ai"]
        assert SUMMARY["purpose"] in prompt[0]["content"]
        client.portal.call(setattr, context, "summary", WorkSummary.empty())
        socket.send_json({"type": "generate", "job_id": "next", "turn_id": 2, "context": CONTEXT})
        assert socket.receive_json()["type"] == "reply"
        assert socket.receive_json()["input"] == prompt
    assert client.portal.call(lambda: [entry.source for entry in context.pending]) == [
        "consult_user", "consult_ai",
    ]
    with client.websocket_connect(CONSULT) as socket:
        hello(socket, debug=True)
        generate(socket)
        assert socket.receive_json()["type"] == "reply"
        assert socket.receive_json()["input"] == make_prompt(Context.model_validate(CONTEXT))[FIXED_MESSAGE_COUNT:]


@pytest.mark.parametrize("malformed", [True, False])
def test_llama_context_schema_and_extracts_quoted_ideas(malformed):
    def handler(request):
        payload = json.loads(request.content)
        assert set(payload["response_format"]["schema"]["required"]) == set(EMPTY_DELTA)
        assert payload["max_tokens"] == 400
        assert payload["stream"] is True
        assert "相談（AI）の発言は利用者の考えとして扱わず" in payload["messages"][0]["content"]
        assert '相談（本人）："本人の発言"' in payload["messages"][1]["content"]
        assert '相談（AI）："AIの発言"' in payload["messages"][1]["content"]
        reply = "{invalid" if malformed else json.dumps({
            **EMPTY_DELTA, "purpose": "AIの発言",
            "current_issue": "本人の発言", "ideas_add": ["本人の発言", "発言", "AIの発言", "発言にない案"],
        })
        chunk = json.dumps({"choices": [{"finish_reason": "stop", "delta": {"content": reply}}]})
        return httpx.Response(200, text=f"data: {chunk}\n\ndata: [DONE]\n\n")

    async def check():
        llama = Llama(transport=httpx.MockTransport(handler))
        try:
            summary = WorkSummary.model_validate(SUMMARY)
            entries = [
                Statement("time", "consult_user", "本人の発言"),
                Statement("time", "consult_ai", "AIの発言"),
            ]
            if malformed:
                with pytest.raises(ValueError):
                    await llama.integrate_context(summary, entries)
            else:
                delta = await llama.integrate_context(summary, entries)
                assert delta.purpose == ""
                assert delta.current_issue == "本人の発言"
                assert delta.ideas_add == ["本人の発言", "AIの発言"]
        finally:
            await llama.http.aclose()

    asyncio.run(check())


def test_periodic_integration_preserves_caps(monkeypatch):
    monkeypatch.setattr(work_context, "INTEGRATION_INTERVAL_SECS", .001)

    async def check():
        context = work_context.WorkContext()
        context.append("monologue", "あ" * 2000)
        for _ in range(51):
            context.append("monologue", "案")
        llm = ContextLlm()
        inference = Inference(StubVad, None, llm)

        def get_inference():
            if not seen_error.is_set():
                seen_error.set()
                raise RuntimeError("fixture failure")
            return inference

        seen_error = asyncio.Event()
        scheduled = asyncio.create_task(context.integrate_periodically(get_inference))
        try:
            async with asyncio.timeout(1):
                while context.pending:
                    await asyncio.sleep(.001)
            assert (context.dropped, context.pending_chars, len(context.processed)) == (1, 0, 50)
        finally:
            scheduled.cancel()
            await asyncio.gather(scheduled, return_exceptions=True)
            await inference.wait_for_prime()
            inference.close()

    asyncio.run(check())


def test_delta_keeps_edited_fields_and_merges_new_information():
    original = WorkSummary.model_validate({
        **SUMMARY, "discussion": "古" * 180 + "。残す文。", "ideas": ["初案", "次案"],
        "open_issues": ["協力者を探す", "取り消し位置"],
    })
    delta = ContextDelta.model_validate({
        **EMPTY_DELTA, "current_issue": "案を試す",
        "discussion_add": "画面の下に固定して進めることを決めた。",
        "ideas_add": ["次案", "画面下に固定する"],
        "open_issues_add": ["取り消し位置", "文字拡大時の表示を確認する"],
        "resolved": ["協力者を探す", "位置"],
    })
    merged = delta.apply(original)
    assert merged.purpose == original.purpose
    assert merged.current_issue == "案を試す"
    assert merged.discussion == "残す文。\n画面の下に固定して進めることを決めた。"
    assert merged.ideas == ["初案", "次案", "画面下に固定する"]
    assert merged.open_issues == ["取り消し位置", "文字拡大時の表示を確認する"]


def test_work_summary_does_not_shorten_consultation_history():
    context = Context.model_validate({
        **CONTEXT, "history": [{"role": "assistant", "text": "あ" * 700}],
    })
    original = make_prompt(context)
    with_summary = make_prompt(context, "メ" * 300)
    assert with_summary[:FIXED_MESSAGE_COUNT] == original[:FIXED_MESSAGE_COUNT]
    assert with_summary[FIXED_MESSAGE_COUNT + 1:] == original[FIXED_MESSAGE_COUNT:]
