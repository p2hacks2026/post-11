import asyncio
from base64 import b64encode
from hashlib import sha256
import json
import re
from threading import Event

from fastapi.testclient import TestClient
import numpy as np
import pytest
from starlette.websockets import WebSocketDisconnect

from inspire_gateway.app import create_app
from inspire_gateway.debug import DebugTurns, MAX_DEBUG_TURNS
from inspire_gateway.language import FALLBACK, FIXED_MESSAGE_COUNT
from inspire_gateway import models
from inspire_gateway.models import Completion, Inference, IntentDecision, Segment, VadFrame
from test_protocol import CONTEXT, HELLO, JOB

URL = "ws://127.0.0.1:18765/v1/consult"
DEBUG_BASE = "http://127.0.0.1:18765"


class StubVad:
    def __init__(self):
        self.windows = 0

    def reset(self):
        self.windows = 0

    def accept(self, _samples):
        self.windows += 1
        if self.windows == 1:
            return VadFrame(0, [])
        if self.windows == 10:
            return VadFrame(None, [Segment(0, np.zeros(2048, dtype=np.float32))])
        return VadFrame(None, [])


class StubLlm:
    intent_llm_enabled = True

    def __init__(self):
        self.started = Event()
        self.cancelled = Event()
        self.primed = Event()
        self.block = False
        self.completion = None
        self.transcript = "本文を保存しないでください。"
        self.intent = None
        self.intent_inputs = []
        self.block_intent = False

    async def __call__(self, _prompt):
        self.started.set()
        if self.block:
            try:
                await asyncio.Future()
            finally:
                self.cancelled.set()
        if self.completion is None:
            raise RuntimeError("private upstream content")
        return self.completion

    async def prime(self):
        self.primed.set()

    async def classify_intent(self, previous_reply, utterance):
        self.intent_inputs.append((previous_reply, utterance))
        if self.block_intent:
            await asyncio.Future()
        if self.intent is None:
            raise RuntimeError("private upstream content")
        return IntentDecision(self.intent, cached_tokens=17, prompt_tokens=32)


@pytest.fixture
def gateway(tmp_path, request):
    llm = StubLlm()
    asr_started = Event()
    debug_enabled = getattr(request, "param", False)

    def decode(_samples):
        asr_started.set()
        return llm.transcript

    inference = Inference(StubVad, decode, llm)
    app = create_app(inference, tmp_path, debug=debug_enabled, port=18765)
    with TestClient(app, base_url=DEBUG_BASE) as client:
        yield client, llm, asr_started, tmp_path, debug_enabled
    inference.close()


def hello(socket, **options):
    socket.send_json({**HELLO, **options})
    assert socket.receive_json() == {"type": "ready", "session_id": HELLO["session_id"], "server_ms": 0}


def generate(socket, deadline_ms=5000):
    socket.send_json({"type": "generate", **JOB, "context": CONTEXT, "deadline_ms": deadline_ms})


def test_consent_required_and_close(gateway):
    client, *_ = gateway
    with client.websocket_connect(URL) as socket:
        socket.send_json({**HELLO, "consent": {"mic": True}})
        assert socket.receive_json()["code"] == "consent_required"
        with pytest.raises(WebSocketDisconnect):
            socket.receive_json()


def test_health_ping_and_unknown_utterance(gateway):
    client, *_ = gateway
    assert client.get("/health").json() == {
        "status": "ok", "models": {"vad": True, "asr": True, "llm": True},
    }
    with client.websocket_connect(URL) as socket:
        hello(socket)
        socket.send_json({"type": "ping", "client_ms": 100})
        pong = socket.receive_json()
        assert pong["type"] == "pong"
        assert pong["client_ms"] == 100
        assert pong["server_ms"] >= 0
        socket.send_json({"type": "transcribe", **JOB, "utterance_ids": ["u404"]})
        error = socket.receive_json()
        assert (error["type"], error["code"], error["job_id"]) == (
            "error", "unknown_utterance", JOB["job_id"],
        )


@pytest.mark.parametrize("close_action", ["cancel", "disconnect", "bye"])
@pytest.mark.parametrize("gateway", [True], indirect=True)
def test_running_job_is_cancelled(gateway, close_action):
    client, llm, *_ = gateway
    llm.block = True
    with client.websocket_connect(URL) as socket:
        hello(socket, debug=True)
        generate(socket)
        assert llm.started.wait(2)
        if close_action == "cancel":
            socket.send_json({"type": "cancel", "job_id": JOB["job_id"]})
            assert llm.cancelled.wait(2)
            socket.send_json({"type": "ping", "client_ms": 0})
            assert socket.receive_json()["type"] == "pong"
        elif close_action == "bye":
            socket.send_json({"type": "bye", "reason": "user_closed"})
            with pytest.raises(WebSocketDisconnect):
                socket.receive_json()
    assert llm.cancelled.wait(2)
    assert llm.primed.wait(2)


@pytest.mark.parametrize("gateway", [True], indirect=True)
def test_expired_job_reports_only_error(gateway):
    client, llm, *_ = gateway
    llm.block = True
    with client.websocket_connect(URL) as socket:
        hello(socket, debug=True)
        generate(socket, deadline_ms=50)
        assert socket.receive_json()["code"] == "deadline_exceeded"
        socket.send_json({"type": "ping", "client_ms": 0})
        assert socket.receive_json()["type"] == "pong"
        assert llm.cancelled.wait(2)
        turn, = client.get("/debug/turns").json()["turns"]
        assert turn["errors"] == [{"job_id": JOB["job_id"], "code": "deadline_exceeded"}]


@pytest.mark.parametrize("gateway", [True], indirect=True)
def test_displayed_logs_metadata_only_once(gateway):
    client, _llm, asr_started, metrics_dir, _debug = gateway
    with client.websocket_connect(URL) as socket:
        hello(socket, debug=True)
        socket.send_bytes(bytes(10 * 1024))
        assert socket.receive_json()["type"] == "speech_start"
        assert asr_started.wait(2)
        socket.send_bytes(bytes(40 * 1024))
        final = socket.receive_json()
        assert final["type"] == "utterance_final"
        socket.send_json({
            "type": "transcribe", "job_id": "asr", "turn_id": 1,
            "utterance_ids": [final["utterance_id"]],
        })
        transcript = socket.receive_json()
        assert transcript["type"] == "transcript"
        assert transcript["intent"] == "continue"
        generate(socket)
        reply = socket.receive_json()
        assert reply["type"] == "reply"
        assert reply["text"] == FALLBACK
        assert reply["fallback"] is True
        debug_frame = socket.receive_json()
        assert debug_frame["verdict"] == "fallback"
        assert debug_frame["reason"] == debug_frame["finish_reason"] == "error"
        assert debug_frame["raw_output"] == ""
        first = client.get("/debug/turns").json()
        displayed = {"type": "displayed", **JOB, "received_to_displayed_ms": 20, "rtt_ms": 12}
        socket.send_json(displayed)
        socket.send_json(displayed)
        socket.send_json({"type": "bye", "reason": "user_closed"})
        with pytest.raises(WebSocketDisconnect):
            socket.receive_json()
    path, = metrics_dir.glob("consult-*.jsonl")
    row, = map(json.loads, path.read_text(encoding="utf-8").splitlines())
    assert set(row) == {
        "session_id", "turn_id", "intent", "fallback", "speech_end", "vad_end", "final",
        "asr_start", "asr_end", "llm_start", "llm_end", "sent", "rtt_ms",
        "received_to_displayed_ms", "displayed_est", "total_ms", "prompt_chars", "reply_chars",
    }
    assert row["reply_chars"] == len(FALLBACK)
    assert row["prompt_chars"] == len(CONTEXT["utterance"])
    assert row["rtt_ms"] == 12
    assert row["displayed_est"] == reply["timings"]["sent"] + 26
    updates = client.get("/debug/turns", params={"after": first["cursor"]}).json()
    turn, = updates["turns"]
    assert turn["number"] == first["turns"][0]["number"]
    assert turn["total_ms"] == row["total_ms"]
    assert turn["transcript"] == {
        "job_id": "asr", "text": transcript["text"], "intent": transcript["intent"],
        "asr_ms": transcript["timings"]["asr_end"] - transcript["timings"]["asr_start"],
        "intent_source": "error", "intent_ms": turn["transcript"]["intent_ms"],
    }
    assert turn["transcript"]["intent_ms"] >= 0
    assert "private upstream content" not in json.dumps(turn)


@pytest.mark.parametrize("gateway", [True], indirect=True)
@pytest.mark.parametrize(("text", "answer", "block", "expected", "intent_source"), [
    ("候補はこれです", "continue", False, "continue", "llm"),
    ("以上です", "end", False, "end", "llm"),
    ("終了", "continue", False, "end", "rule"),
    ("Finish", "continue", False, "end", "rule"),
    ("候補はこれです", None, False, "continue", "error"),
    ("候補はこれです", None, True, "continue", "error"),
    ("……", "end", False, "empty", "rule"),
])
def test_transcript_intent_and_previous_reply(
    gateway, monkeypatch, text, answer, block, expected, intent_source,
):
    client, llm, _, _, _ = gateway
    llm.completion = Completion("これは別の案です。", "stop")
    llm.transcript = text
    llm.intent = answer
    llm.block_intent = block
    monkeypatch.setattr(models, "INTENT_TIMEOUT_SECS", 0.05)
    with client.websocket_connect(URL) as socket:
        hello(socket)
        generate(socket)
        reply = socket.receive_json()
        assert reply["text"] == llm.completion.text
        socket.send_bytes(bytes(50 * 1024))
        assert socket.receive_json()["type"] == "speech_start"
        final = socket.receive_json()
        assert final["type"] == "utterance_final"
        socket.send_json({
            "type": "transcribe", "job_id": "asr", "turn_id": 2,
            "utterance_ids": [final["utterance_id"]],
        })
        transcript = socket.receive_json()
        assert set(transcript) == {"type", "job_id", "turn_id", "text", "intent", "timings"}
        assert transcript["intent"] == expected
        if intent_source == "rule":
            assert llm.intent_inputs == []
        else:
            assert llm.intent_inputs == [(reply["text"], text)]
    turns = client.get("/debug/turns").json()["turns"]
    turn, = [turn for turn in turns if turn["turn_id"] == 2]
    assert turn["transcript"]["intent_source"] == intent_source
    if intent_source == "llm":
        assert turn["transcript"]["intent_cache_n"] == 17
        assert turn["transcript"]["intent_prompt_n"] == 32


def test_fallback_reply_clears_previous_reply(gateway):
    client, llm, _, _, _ = gateway
    llm.completion = Completion("これは別の案です。", "stop")
    llm.intent = "continue"
    with client.websocket_connect(URL) as socket:
        hello(socket)
        generate(socket)
        assert socket.receive_json()["text"] == llm.completion.text
        llm.completion = None
        socket.send_json({"type": "generate", "job_id": "fallback", "turn_id": 2, "context": CONTEXT})
        assert socket.receive_json()["fallback"] is True
        socket.send_bytes(bytes(50 * 1024))
        assert socket.receive_json()["type"] == "speech_start"
        final = socket.receive_json()
        socket.send_json({
            "type": "transcribe", "job_id": "asr", "turn_id": 3,
            "utterance_ids": [final["utterance_id"]],
        })
        assert socket.receive_json()["intent"] == "continue"
        assert llm.intent_inputs == [("", llm.transcript)]


@pytest.mark.parametrize(("gateway", "opt_in"), [(False, True), (True, False), (True, True)], indirect=["gateway"])
def test_debug_routes_and_frame(gateway, opt_in):
    client, llm, _, _, debug_enabled = gateway
    raw_output = "  一緒に考えよう。\n続き"
    llm.completion = Completion(raw_output, "stop", prompt_ms=12.3, cached_tokens=357)
    assert client.get("/debug").status_code == (200 if debug_enabled else 404)
    with client.websocket_connect(URL) as socket:
        hello(socket, **({"debug": True} if opt_in else {}))
        generate(socket)
        reply = socket.receive_json()
        assert reply["type"] == "reply"
        assert reply["text"] == "一緒に考えよう。"
        if debug_enabled and opt_in:
            assert socket.receive_json() == {
                "type": "debug", **JOB, "input": [{"role": "user", "content": CONTEXT["utterance"]}],
                "raw_output": raw_output, "finish_reason": "stop", "verdict": "accepted",
                "reason": None, "llm_ms": reply["timings"]["llm_end"] - reply["timings"]["llm_start"],
                "cached_tokens": 357,
            }
        socket.send_json({"type": "ping", "client_ms": 0})
        assert socket.receive_json()["type"] == "pong"

    if not debug_enabled:
        assert client.get("/debug").status_code == 404
        assert client.get("/debug/turns").status_code == 404
        assert client.post("/debug/clear", json={}).status_code == 404
        return
    records = client.get("/debug/turns", headers={"Host": "localhost:18765"})
    assert records.headers["cache-control"] == "no-store"
    assert "access-control-allow-origin" not in records.headers
    payload = records.json()
    assert payload["fixed_message_count"] == len(payload["fixed_messages"]) == FIXED_MESSAGE_COUNT
    turn, = payload["turns"]
    assert turn["generation"]["prompt_ms"] == 12.3
    assert turn["generation"]["raw_output"] == raw_output
    for path in ("/debug", "/debug/turns"):
        assert client.get(path, headers={"Host": "other.test:18765"}).status_code == 404
    assert client.post("/debug/clear", json={}, headers={"Host": "localhost:8765"}).status_code == 404
    assert client.post("/debug/clear", data={"clear": "1"}).status_code == 415
    assert client.post("/debug/clear", json={}, headers={"Origin": "https://other.test"}).status_code == 403
    assert len(client.get("/debug/turns").json()["turns"]) == 1
    assert client.post("/debug/clear", json={}, headers={"Origin": DEBUG_BASE}).status_code == 200
    assert client.get("/debug/turns").json()["turns"] == []


def test_debug_turns_evict_oldest_and_keep_cursor_after_clear():
    turns = DebugTurns()
    for turn_id in range(1, MAX_DEBUG_TURNS + 2):
        turns.update("session", turn_id, job_id=str(turn_id))
    initial = turns.since(0)
    assert [turn["turn_id"] for turn in initial["turns"]] == list(range(MAX_DEBUG_TURNS + 1, 1, -1))
    turns.clear()
    turns.update("new-session", 1, job_id="new-job")
    updated = turns.since(initial["cursor"])
    assert updated["cleared"] > initial["cursor"]
    assert updated["turns"][0]["number"] == MAX_DEBUG_TURNS + 2


def test_failed_cleanup_marks_llm_unavailable_until_prime_recovers(monkeypatch, tmp_path, caplog):
    monkeypatch.setattr("inspire_gateway.models.PRIME_RETRY_DELAYS_SECS", (0, 0, 0))

    class FailingCleanupLlm:
        def __init__(self):
            self.calls = []
            self.can_prime = False

        async def prime(self):
            self.calls.append("prime")
            if not self.can_prime:
                raise RuntimeError("private upstream content")

        async def __call__(self, _prompt):
            self.calls.append("generate")
            return Completion("ゆっくり話そう。", "stop")

    llm = FailingCleanupLlm()
    inference = Inference(StubVad, None, llm)
    try:
        with TestClient(create_app(inference, tmp_path, port=18765), base_url=DEBUG_BASE) as client:
            with client.websocket_connect(URL) as socket:
                hello(socket)
            client.portal.call(inference.wait_for_prime)
            assert llm.calls == ["prime"] * 4
            assert client.get("/health").json()["models"]["llm"] is False

            with client.websocket_connect(URL) as socket:
                hello(socket)
                generate(socket)
                assert socket.receive_json()["fallback"] is True
                assert llm.calls[-1] == "prime"
                assert "generate" not in llm.calls
                assert client.get("/health").json()["models"]["llm"] is False

                llm.can_prime = True
                socket.send_json({"type": "generate", **JOB, "job_id": "recovered", "context": CONTEXT})
                assert socket.receive_json()["fallback"] is False
                assert llm.calls[-2:] == ["prime", "generate"]
                assert client.get("/health").json()["models"]["llm"] is True
        assert "private upstream content" not in caplog.text
        assert "Restart the gateway to stop llama-server and clear its memory." in caplog.text
    finally:
        inference.close()

@pytest.mark.parametrize(("headers", "allowed"), [
    ({"Origin": DEBUG_BASE}, False),
    ({"Host": "example.test:18765"}, False),
    ({"Host": "localhost:18765"}, True),
])
def test_consult_websocket_requires_loopback_host_without_origin(gateway, headers, allowed):
    client, *_ = gateway
    if allowed:
        with client.websocket_connect(URL, headers=headers) as socket:
            hello(socket)
    else:
        with pytest.raises(WebSocketDisconnect) as closed:
            with client.websocket_connect(URL, headers=headers):
                pytest.fail("WebSocket accepted")
        assert closed.value.code == 1008


def assert_inline_script_hash(response):
    script = re.search(r"<script>(.*?)</script>", response.text, re.DOTALL)[1]
    digest = b64encode(sha256(script.encode("utf-8")).digest()).decode("ascii")
    directive = next(part for part in response.headers["content-security-policy"].split(";")
                     if part.strip().startswith("script-src"))
    assert directive.strip() == f"script-src 'sha256-{digest}'"


@pytest.mark.parametrize("gateway", [True], indirect=True)
def test_debug_page_uses_inline_script_hash(gateway):
    client, *_ = gateway
    assert_inline_script_hash(client.get("/debug"))
