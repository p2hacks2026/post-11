import asyncio
import json
from threading import Event, current_thread
import time

from fastapi.testclient import TestClient
import httpx
import pytest
from starlette.websockets import WebSocketDisconnect

from inspire_gateway import context_socket, work_context
from inspire_gateway.app import create_app
from inspire_gateway.language import FIXED_MESSAGE_COUNT, fixed_messages, make_prompt
from inspire_gateway.models import Completion, Inference, Llama
from inspire_gateway.protocol import Context
from inspire_gateway.work_context import ContextDelta, Statement, WorkSummary
from test_gateway import StubVad, assert_inline_script_hash, generate, hello
from test_protocol import CONTEXT, HELLO

BASE = "http://127.0.0.1:18765"
LISTEN = "ws://127.0.0.1:18765/v1/listen"
CONSULT = "ws://127.0.0.1:18765/v1/consult"
CONTEXT_SOCKET = "ws://127.0.0.1:18765/v1/context"
AUDIO = bytes(32 * 1024)
SUMMARY = {
    "purpose": "展示を企画する", "discussion": "", "current_issue": "",
    "ideas": [], "open_issues": [],
}
EMPTY_DELTA = {
    "purpose": "", "current_issue": "", "discussion_add": "",
    "ideas_add": [], "open_issues_add": [], "resolved": [],
}


class ContextLlm:
    def __init__(self):
        self.started = Event()
        self.cancelled = Event()
        self.primed = Event()
        self.prompts = []
        self.mode = "success"

    async def __call__(self, messages):
        self.prompts.append(messages)
        return Completion("小学生向けなら、恐竜の足あとが面白そう。", "stop")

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

    async def prime(self):
        self.primed.set()


@pytest.fixture
def context_gateway(tmp_path, monkeypatch):
    llm = ContextLlm()
    context = work_context.WorkContext()
    monkeypatch.setattr("inspire_gateway.app.WorkContext", lambda: context)
    asr_calls = []
    asr_called = Event()
    vad_calls = []

    def new_vad():
        vad = StubVad()
        vad_calls.append((vad, current_thread().name))
        return vad

    def asr(_):
        asr_calls.append(len(asr_calls))
        asr_called.set()
        return "展示の題は恐竜です。" if len(asr_calls) != 2 else "…。"

    inference = Inference(new_vad, asr, llm)
    app = create_app(inference, tmp_path, debug=True, port=18765)
    try:
        with TestClient(app, base_url=BASE) as client:
            yield client, llm, asr_calls, asr_called, vad_calls, context
    finally:
        inference.close()


def acknowledge_display(socket, reply):
    socket.send_json({
        "type": "displayed", "job_id": reply["job_id"], "turn_id": reply["turn_id"],
        "received_to_displayed_ms": 0, "rtt_ms": 0,
    })
    socket.send_json({"type": "ping", "client_ms": 0})
    assert socket.receive_json()["type"] == "pong"


def state(client):
    response = client.get("/context/state")
    assert response.status_code == 200
    return response.json()


def integration_finished(client):
    deadline = time.monotonic() + 2
    while time.monotonic() < deadline:
        current = state(client)
        if not current["integrating"]:
            return current
        time.sleep(.01)
    pytest.fail("Integration is still running")


def record_monologue(client):
    with client.websocket_connect(LISTEN) as listener:
        hello(listener)
        listener.send_bytes(AUDIO)
        assert listener.receive_json() == {"type": "heard", "chars": 10, "pending": 1}


def hello_context(socket):
    socket.send_json({"type": "hello", "v": 1})
    snapshot = socket.receive_json()
    assert snapshot["type"] == "state"
    return snapshot


@pytest.mark.parametrize("headers", [{"Origin": BASE}, {"Host": "example.test:18765"}])
def test_context_socket_rejects_untrusted_connections(context_gateway, headers):
    client, *_ = context_gateway
    with pytest.raises(WebSocketDisconnect) as refused:
        with client.websocket_connect(CONTEXT_SOCKET, headers=headers):
            pytest.fail("WebSocket accepted")
    assert refused.value.code == 1008


def test_context_socket_hello_only_sends_public_state(context_gateway):
    client, *_, context = context_gateway
    client.portal.call(context.append, "monologue", "sample")
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        assert hello_context(socket) == {
            "type": "state",
            "revision": 0,
            "context": {**WorkSummary.empty().model_dump(), "updated_at": None},
            "integrating": False,
            "consulting": False,
            "listening": False,
            "pending_count": 1,
            "last_integration": None,
        }


def test_context_socket_save_and_conflict(context_gateway):
    client, *_ = context_gateway
    with client.websocket_connect(CONTEXT_SOCKET) as first, client.websocket_connect(CONTEXT_SOCKET) as second:
        initial = hello_context(first)
        assert hello_context(second) == initial
        revision = initial["revision"]
        edit = {"type": "save", "revision": revision, "context": {**SUMMARY, "purpose": "ア" * 201}}
        first.send_json(edit)
        assert first.receive_json() == {"type": "saved", "revision": revision + 1}
        latest = first.receive_json()
        assert latest["type"] == "state"
        assert latest["revision"] == revision + 1
        assert latest["context"]["purpose"] == "ア" * 200
        assert second.receive_json() == latest
        second.send_json(edit)
        assert second.receive_json() == {"type": "conflict", "revision": revision + 1}
        assert second.receive_json() == latest

        response = client.post("/context", json={**SUMMARY, "revision": revision + 1})
        assert response.status_code == 200
        for socket in (first, second):
            updated = socket.receive_json()
            assert updated["type"] == "state"
            assert updated["revision"] == revision + 2
            assert updated["context"] == response.json()["context"]


def test_context_socket_save_ignores_updated_at(context_gateway):
    client, *_ = context_gateway
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        initial = hello_context(socket)
        edit = {
            "type": "save",
            "revision": initial["revision"],
            "context": {**initial["context"], "updated_at": "client timestamp"},
        }
        socket.send_json({**edit, "context": {**edit["context"], "unexpected": None}})
        assert socket.receive_json() == {"type": "error", "code": "bad_request"}
        socket.send_json(edit)
        revision = initial["revision"] + 1
        assert socket.receive_json() == {"type": "saved", "revision": revision}
        saved = socket.receive_json()
        assert saved["type"] == "state"
        assert saved["revision"] == revision
        assert saved["context"]["updated_at"] != edit["context"]["updated_at"]
        assert saved["context"] == state(client)["context"]


def test_context_socket_integrate(context_gateway):
    client, *_, context = context_gateway
    client.portal.call(context.append, "monologue", "sample")
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        hello_context(socket)
        socket.send_json({"type": "integrate"})
        assert socket.receive_json() == {"type": "integration", "status": "started"}


def test_context_socket_bad_requests_keep_connection_open(context_gateway):
    client, *_ = context_gateway
    error = {"type": "error", "code": "bad_request"}
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        socket.send_json({"type": "ping"})
        assert socket.receive_json() == error
        for hello_message in (
            {"type": "hello"},
            {"type": "hello", "v": "1"},
            {"type": "hello", "v": 1.0},
            {"type": "hello", "v": True},
        ):
            socket.send_json(hello_message)
            assert socket.receive_json() == error
        initial = hello_context(socket)
        for message in ("{", '{"type":"unknown"}', '{"type":"save","revision":true,"context":{}}'):
            socket.send_text(message)
            assert socket.receive_json() == error
        socket.send_bytes(b"{}")
        assert socket.receive_json() == error
        socket.send_text('{"type":"ping"}'.ljust(16 * 1024))
        assert socket.receive_json() == {"type": "pong"}
        assert state(client)["revision"] == initial["revision"]


def test_context_socket_rejects_unsupported_version(context_gateway):
    client, *_ = context_gateway
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        socket.send_json({"type": "hello", "v": 2})
        assert socket.receive_json() == {"type": "error", "code": "unsupported_version"}
        with pytest.raises(WebSocketDisconnect) as closed:
            socket.receive_json()
        assert closed.value.code == 1008


def test_context_socket_closes_when_hello_times_out(context_gateway, monkeypatch):
    client, *_ = context_gateway
    monkeypatch.setattr(context_socket, "HELLO_TIMEOUT_SECONDS", 0.01)
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        with pytest.raises(WebSocketDisconnect) as closed:
            socket.receive_json()
        assert closed.value.code == 1008


def test_context_socket_message_limit_counts_utf8_bytes(context_gateway):
    client, *_ = context_gateway
    with client.websocket_connect(CONTEXT_SOCKET) as socket:
        hello_context(socket)
        socket.send_text("あ" * 5500)
        assert socket.receive_json() == {"type": "error", "code": "bad_request"}
        with pytest.raises(WebSocketDisconnect) as closed:
            socket.receive_json()
        assert closed.value.code == 1009


def test_listen_consent_and_replacement(context_gateway):
    client, _, _, _, vad_calls, _ = context_gateway
    with client.websocket_connect(LISTEN) as first:
        hello(first)
        with client.websocket_connect(LISTEN) as second:
            second.send_json({**HELLO, "consent": {"mic": True}})
            assert second.receive_json()["code"] == "consent_required"
            with pytest.raises(WebSocketDisconnect):
                second.receive_json()
        assert state(client)["listening"]
        for headers in ({"Origin": BASE}, {"Host": "example.test:18765"}):
            with pytest.raises(WebSocketDisconnect) as refused:
                with client.websocket_connect(LISTEN, headers=headers):
                    pytest.fail("WebSocket accepted")
            assert refused.value.code == 1008
        with client.websocket_connect(LISTEN) as third:
            hello(third)
            with pytest.raises(WebSocketDisconnect):
                first.receive_json()
            third.send_json({"type": "ping", "client_ms": 10})
            assert third.receive_json()["type"] == "pong"
            third.send_json({"type": "bye", "reason": "user_closed"})
            with pytest.raises(WebSocketDisconnect):
                third.receive_json()
    assert len({id(vad) for vad, _ in vad_calls}) == 2
    assert all(thread.startswith("asyncio") for _, thread in vad_calls)


def test_failed_vad_keeps_previous_listener(context_gateway, monkeypatch):
    client, _, _, _, _, context = context_gateway
    with client.websocket_connect(LISTEN) as first:
        hello(first)
        inference = client.portal.call(lambda: context.listener.inference)
        original = client.portal.call(lambda: context.listener)

        def unavailable_vad():
            raise RuntimeError("VAD unavailable")

        monkeypatch.setattr(inference, "vad_factory", unavailable_vad)
        with client.websocket_connect(LISTEN) as second:
            second.send_json(HELLO)
            assert second.receive_json()["code"] == "model_unavailable"
            with pytest.raises(WebSocketDisconnect):
                second.receive_json()
        assert client.portal.call(lambda: context.listener) is original
        first.send_json({"type": "ping", "client_ms": 0})
        assert first.receive_json()["type"] == "pong"


def test_listen_defers_transcription_and_discards_empty(context_gateway):
    client, _, calls, asr_called, *_ = context_gateway
    with client.websocket_connect(LISTEN) as listener:
        hello(listener)
        with client.websocket_connect(CONSULT) as consult:
            hello(consult)
            listener.send_bytes(AUDIO)
            listener.send_json({"type": "ping", "client_ms": 0})
            assert listener.receive_json()["type"] == "pong"
            assert not state(client)["pending"]
            assert not calls
            consult.send_json({"type": "bye", "reason": "user_closed"})
            with pytest.raises(WebSocketDisconnect):
                consult.receive_json()
        assert listener.receive_json() == {"type": "heard", "chars": 10, "pending": 1}
        current = state(client)
        assert [entry["source"] for entry in current["pending"] + current["processed"]] == ["monologue"]
        assert current["last_heard_at"]
    asr_called.clear()
    with client.websocket_connect(LISTEN) as listener:
        hello(listener)
        listener.send_bytes(AUDIO)
        assert asr_called.wait(2)
    current = state(client)
    assert len(current["pending"] + current["processed"]) == 1


def test_integration_preserves_pending_on_failure_and_commits_bounded_summary(context_gateway, monkeypatch):
    monkeypatch.setattr(work_context, "INTEGRATION_AFTER_CLOSE_SECS", .01)
    client, llm, *_ = context_gateway
    record_monologue(client)
    original = state(client)
    llm.mode = "invalid"
    assert client.post("/context/integrate", json={}).status_code == 202
    failed = integration_finished(client)
    assert failed["last_integration"]["status"] == "failed"
    assert failed["context"] == original["context"]
    assert failed["pending"] == original["pending"]
    llm.mode = "success"
    assert client.post("/context/integrate", json={}).json()["status"] == "backoff"
    llm.started.clear()
    with client.websocket_connect(CONSULT) as consult:
        hello(consult)
        generate(consult)
        reply = consult.receive_json()
        assert reply["type"] == "reply"
        acknowledge_display(consult, reply)
    assert llm.started.wait(2)
    done = integration_finished(client)
    assert done["last_integration"]["status"] == "success"
    assert done["context"]["purpose"] == "ア" * 200
    assert done["context"]["ideas"] == [f"{index}" + "案" * 59 for index in range(2, 10)]
    assert not done["pending"]
    assert done["processed"][0]["source"] == "consult_ai"
    assert done["processed"][1:] == original["pending"]
    conflict = client.post("/context", json={**SUMMARY, "revision": original["revision"]})
    assert conflict.status_code == 409
    assert llm.primed.wait(2)


@pytest.mark.parametrize("interruption", ["consult", "save", "clear"])
def test_integration_cancellation(context_gateway, interruption):
    client, llm, *_ = context_gateway
    record_monologue(client)
    llm.mode = "block"
    assert client.post("/context/integrate", json={}).status_code == 202
    assert llm.started.wait(2)
    if interruption == "consult":
        with client.websocket_connect(CONSULT) as consult:
            hello(consult)
            assert client.post("/context/integrate", json={}).status_code == 409
            assert llm.cancelled.wait(2)
            current = integration_finished(client)
    else:
        if interruption == "save":
            assert client.post("/context", json={
                **SUMMARY, "revision": state(client)["revision"],
            }).status_code == 200
        else:
            assert client.post("/context/clear", json={}).status_code == 200
        assert llm.cancelled.wait(2)
        current = integration_finished(client)
    if interruption == "clear":
        assert current["last_integration"] is None
    else:
        assert current["last_integration"]["status"] == "cancelled"
    assert len(current["pending"]) == (0 if interruption == "clear" else 1)
    assert current["context"]["purpose"] == (SUMMARY["purpose"] if interruption == "save" else "")


def test_context_api_and_latest_consultation_summary(context_gateway):
    client, llm, *_ = context_gateway
    assert client.get("/context", headers={"Host": "example.com"}).status_code == 404
    assert client.post("/context", content="{}").status_code == 415
    assert client.post("/context/clear", json={}, headers={"Origin": "http://example.com"}).status_code == 403
    assert client.get("/context").headers["cache-control"] == "no-store"
    assert_inline_script_hash(client.get("/context"))
    response = client.post("/context", json={**SUMMARY, "revision": state(client)["revision"]})
    assert response.json()["context"]["updated_at"]
    with client.websocket_connect(CONSULT) as socket:
        hello(socket, debug=True)
        socket.send_bytes(bytes(50 * 1024))
        assert socket.receive_json()["type"] == "speech_start"
        utterance = socket.receive_json()
        assert utterance["type"] == "utterance_final"
        socket.send_json({
            "type": "transcribe", "job_id": "transcribe-first", "turn_id": 1,
            "utterance_ids": [utterance["utterance_id"]],
        })
        assert socket.receive_json()["type"] == "transcript"
        generate(socket)
        reply = socket.receive_json()
        assert reply["type"] == "reply"
        initial = socket.receive_json()
        assert [entry["source"] for entry in state(client)["pending"]] == ["consult_user"]
        acknowledge_display(socket, reply)
        assert [entry["source"] for entry in state(client)["pending"]] == ["consult_user", "consult_ai"]
        assert "展示を企画する" in initial["input"][0]["content"]
        assert client.post("/context", json={
            **SUMMARY, "purpose": "差し替える", "revision": state(client)["revision"],
        }).status_code == 200
        socket.send_json({
            "type": "generate", "job_id": "next", "turn_id": 2, "context": CONTEXT,
        })
        assert socket.receive_json()["type"] == "reply"
        updated = socket.receive_json()["input"]
        assert "差し替える" in updated[0]["content"]
        assert updated[1:] == initial["input"][1:]
        assert llm.prompts[-1][FIXED_MESSAGE_COUNT:] == updated
        assert [entry["source"] for entry in state(client)["pending"]] == [
            "consult_user", "consult_ai",
        ]
    assert llm.prompts[0][:FIXED_MESSAGE_COUNT] == fixed_messages()
    cleared = client.post("/context/clear", json={}).json()
    assert not cleared["pending"] and not cleared["processed"]
    assert cleared["context"]["purpose"] == ""
    with client.websocket_connect(CONSULT) as socket:
        hello(socket)
        generate(socket)
        assert socket.receive_json()["type"] == "reply"
    assert llm.prompts[-1] == make_prompt(Context.model_validate(CONTEXT))


@pytest.mark.parametrize("malformed", [True, False])
@pytest.mark.parametrize(("purpose", "expected_purpose"), [
    ("作業：ＡＢＣＤ", "作業：ＡＢＣＤ"),
    ("AIの発言", ""),
    ("別の発言", ""),
    ("まったく別の内容を長々と掲げるABCD", ""),
    ("認証を使わない", ""),
    ("ログイン画面作成は不要", ""),
    ("サーバーを使うのはやめる", ""),
    ("認証", ""),
    ("通信を許可しない", "通信を許可しない"),
    ("通信を許可する", ""),
    ("始点終点", ""),
])
def test_llama_context_schema_and_checks_quote_overlap(malformed, purpose, expected_purpose):
    def handler(request):
        payload = json.loads(request.content)
        assert set(payload["response_format"]["schema"]["required"]) == set(EMPTY_DELTA)
        assert payload["max_tokens"] == 400
        assert payload["stream"] is True
        assert "相談（AI）の発言は利用者の考えとして扱わず" in payload["messages"][0]["content"]
        assert '相談（本人）："本人の発言・ab cd"' in payload["messages"][1]["content"]
        assert '相談（AI）："AIの発言"' in payload["messages"][1]["content"]
        reply = "{invalid" if malformed else json.dumps({
            **EMPTY_DELTA, "purpose": purpose,
            "current_issue": "本人の発言",
            "ideas_add": [
                "本人の発言", "発言", "AIの発言", "発言にない案",
                "音を追加してみる", "すごーいね", "くり々かえす",
            ],
        })
        chunk = json.dumps({"choices": [{"finish_reason": "stop", "delta": {"content": reply}}]})
        return httpx.Response(200, text=f"data: {chunk}\n\ndata: [DONE]\n\n")

    async def check():
        llama = Llama(transport=httpx.MockTransport(handler))
        try:
            summary = WorkSummary.model_validate(SUMMARY)
            entries = [
                Statement("time", "consult_user", "本人の発言・ab cd"),
                Statement("time", "monologue", "色を変えてみる"),
                Statement("time", "monologue", "認証を使う。テストは書かない"),
                Statement("time", "monologue", "ログイン画面作成を進める"),
                Statement("time", "monologue", "サーバーを使う"),
                Statement("time", "monologue", "すごーいね、くり々かえす"),
                Statement("time", "monologue", "通信を許可しない！接続は続ける"),
                Statement("time", "monologue", "始点\n終点"),
                Statement("time", "consult_ai", "AIの発言"),
            ]
            if malformed:
                with pytest.raises(ValueError):
                    await llama.integrate_context(summary, entries)
            else:
                delta = await llama.integrate_context(summary, entries)
                assert delta.purpose == expected_purpose
                assert delta.current_issue == "本人の発言"
                assert delta.ideas_add == ["本人の発言", "AIの発言"]
        finally:
            await llama.http.aclose()

    asyncio.run(check())


def test_last_consultation_close_requests_integration_after_delay(monkeypatch):
    delay_secs = .05
    monkeypatch.setattr(work_context, "INTEGRATION_AFTER_CLOSE_SECS", delay_secs)

    async def check():
        context = work_context.WorkContext()
        context.append("monologue", "検討する案")
        context.consultation_opened()
        context.consultation_opened()
        integrated = asyncio.Event()

        class Inference:
            async def integrate_context(self, summary, entries):
                integrated.set()
                return ContextDelta.model_validate(EMPTY_DELTA)

        inference = Inference()
        scheduled = asyncio.create_task(context.integrate_periodically(lambda: inference))
        try:
            context.consultation_closed()
            assert context.integration_after_close is None
            context.consultation_closed()
            with pytest.raises(TimeoutError):
                await asyncio.wait_for(integrated.wait(), delay_secs / 2)
            await asyncio.wait_for(integrated.wait(), 1)
            assert not context.pending
        finally:
            scheduled.cancel()
            await asyncio.gather(scheduled, return_exceptions=True)

    asyncio.run(check())


def test_reopening_consultation_cancels_delayed_integration(monkeypatch):
    delay_secs = .05
    monkeypatch.setattr(work_context, "INTEGRATION_AFTER_CLOSE_SECS", delay_secs)

    async def check():
        context = work_context.WorkContext()
        context.consultation_opened()
        context.consultation_closed()
        context.consultation_opened()
        with pytest.raises(TimeoutError):
            await asyncio.wait_for(context.integration_requested.wait(), delay_secs * 2)
        context.consultation_closed()
        await asyncio.wait_for(context.integration_requested.wait(), 1)

    asyncio.run(check())


def test_periodic_integration_runs_with_close_timer_pending(monkeypatch):
    monkeypatch.setattr(work_context, "INTEGRATION_INTERVAL_SECS", .02)

    async def check():
        context = work_context.WorkContext()
        context.append("monologue", "検討する案")
        integrated = asyncio.Event()

        class Inference:
            async def integrate_context(self, summary, entries):
                integrated.set()
                return ContextDelta.model_validate(EMPTY_DELTA)

        inference = Inference()
        scheduled = asyncio.create_task(context.integrate_periodically(lambda: inference))
        try:
            for _ in range(3):
                context.consultation_opened()
                context.consultation_closed()
                await asyncio.sleep(0)
            await asyncio.wait_for(integrated.wait(), 1)
            assert context.integration_after_close is not None
            assert not context.pending
        finally:
            context.consultation_opened()
            scheduled.cancel()
            await asyncio.gather(scheduled, return_exceptions=True)

    asyncio.run(check())


def test_periodic_integration_preserves_caps_and_waits_for_consultation(monkeypatch):
    monkeypatch.setattr(work_context, "INTEGRATION_INTERVAL_SECS", .001)
    monkeypatch.setattr(work_context, "INTEGRATION_AFTER_CLOSE_SECS", .001)

    async def check():
        context = work_context.WorkContext()
        context.append("monologue", "あ" * 2000)
        for _ in range(51):
            context.append("monologue", "案")
        assert context.dropped == 1
        assert context.pending_chars == 51
        integrated = asyncio.Event()

        class ScheduledInference:
            async def integrate_context(self, summary, entries):
                assert len(entries) == 51
                integrated.set()
                return ContextDelta.model_validate(EMPTY_DELTA)

        context.consultation_opened()
        inference = ScheduledInference()

        def get_inference():
            if not seen_error.is_set():
                seen_error.set()
                raise RuntimeError("fixture failure")
            return inference

        seen_error = asyncio.Event()
        scheduled = asyncio.create_task(context.integrate_periodically(get_inference))
        try:
            with pytest.raises(TimeoutError):
                await asyncio.wait_for(integrated.wait(), .015)
            context.consultation_closed()
            await asyncio.wait_for(integrated.wait(), 1)
            assert not context.pending
            assert len(context.processed) == 50
        finally:
            scheduled.cancel()
            await asyncio.gather(scheduled, return_exceptions=True)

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

def test_listener_bye_discards_audio_waiting_for_consultation(context_gateway):
    client, _, _, _, _, context = context_gateway
    with client.websocket_connect(CONSULT) as consult:
        hello(consult)
        with client.websocket_connect(LISTEN) as listener:
            hello(listener)
            listener.send_bytes(AUDIO)
            listener.send_json({"type": "ping", "client_ms": 0})
            assert listener.receive_json()["type"] == "pong"
            assert client.portal.call(lambda: len(context.audio_queue)) == 1
            listener.send_json({"type": "bye", "reason": "user_closed"})
            with pytest.raises(WebSocketDisconnect):
                listener.receive_json()
        assert client.portal.call(lambda: len(context.audio_queue)) == 0

def test_clear_discards_partial_audio_queue_debug_and_active_consultation_memory(context_gateway):
    client, _, _, _, _, context = context_gateway
    assert client.post("/context", json={**SUMMARY, "revision": state(client)["revision"]}).status_code == 200
    with client.websocket_connect(CONSULT) as consult, client.websocket_connect(LISTEN) as listener:
        hello(consult, debug=True)
        hello(listener)
        listener.send_bytes(AUDIO)
        listener.send_bytes(b"\x00")
        listener.send_json({"type": "ping", "client_ms": 0})
        assert listener.receive_json()["type"] == "pong"
        old_audio = client.portal.call(lambda: context.listener.audio)
        assert old_audio.tail and client.portal.call(lambda: len(context.audio_queue)) == 1
        generate(consult)
        reply = consult.receive_json()
        assert reply["type"] == "reply"
        assert SUMMARY["purpose"] in consult.receive_json()["input"][0]["content"]
        assert client.get("/debug/turns").json()["turns"]
        assert client.post("/context/clear", json={}).status_code == 200
        assert not state(client)["pending"]
        assert client.get("/debug/turns").json()["turns"] == []
        acknowledge_display(consult, reply)
        assert not state(client)["pending"]
        assert not old_audio.tail
        assert client.portal.call(lambda: len(context.audio_queue)) == 0
        assert client.portal.call(lambda: context.listener.audio.vad.windows) == 0
        consult.send_json({"type": "generate", "job_id": "after-clear", "turn_id": 2, "context": CONTEXT})
        assert consult.receive_json()["type"] == "reply"
        assert consult.receive_json()["input"] == make_prompt(Context.model_validate(CONTEXT))[FIXED_MESSAGE_COUNT:]


def test_clear_keeps_running_reply_but_discards_it_from_context(context_gateway, monkeypatch):
    client, llm, *_ = context_gateway
    started = Event()
    release = client.portal.call(asyncio.Event)
    complete = ContextLlm.__call__
    job = None

    async def blocked_reply(self, messages):
        nonlocal job
        job = asyncio.current_task()
        started.set()
        await release.wait()
        return await complete(self, messages)

    async def wait_for_job():
        done, _ = await asyncio.wait([job], timeout=2)
        assert job in done and not job.cancelled()

    monkeypatch.setattr(ContextLlm, "__call__", blocked_reply)
    assert client.post("/context", json={**SUMMARY, "revision": state(client)["revision"]}).status_code == 200
    with client.websocket_connect(CONSULT) as consult:
        hello(consult)
        generate(consult)
        assert started.wait(2)
        assert client.post("/context/clear", json={}).status_code == 200
        client.portal.call(release.set)
        client.portal.call(wait_for_job)
        consult.send_json({"type": "ping", "client_ms": 0})
        reply = consult.receive_json()
        assert reply["type"] == "reply"
        assert not reply["fallback"]
        assert consult.receive_json()["type"] == "pong"
        acknowledge_display(consult, reply)
        assert SUMMARY["purpose"] in llm.prompts[0][FIXED_MESSAGE_COUNT]["content"]
        assert not state(client)["pending"]
