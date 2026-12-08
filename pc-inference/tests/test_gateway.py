import asyncio
import json
from threading import Event

from fastapi.testclient import TestClient
import numpy as np
import pytest
from starlette.websockets import WebSocketDisconnect

from inspire_gateway.app import create_app
from inspire_gateway.language import FALLBACK
from inspire_gateway.models import Completion, Inference, Segment, VadFrame
from test_protocol import CONTEXT, HELLO, JOB

URL = "/v1/consult"


class StubVad:
    def __init__(self):
        self.windows = 0

    def accept(self, _samples):
        self.windows += 1
        if self.windows == 1:
            return VadFrame(0, [])
        if self.windows == 10:
            return VadFrame(None, [Segment(0, np.zeros(2048, dtype=np.float32))])
        return VadFrame(None, [])


class StubLlm:
    def __init__(self):
        self.started = Event()
        self.cancelled = Event()
        self.primed = Event()
        self.block = False

    async def __call__(self, _prompt):
        self.started.set()
        if self.block:
            try:
                await asyncio.Future()
            finally:
                self.cancelled.set()
        raise RuntimeError("private upstream content")

    async def prime(self):
        self.primed.set()


@pytest.fixture
def gateway(tmp_path):
    llm = StubLlm()
    asr_started = Event()

    def decode(_samples):
        asr_started.set()
        return "本文を保存しないでください。"

    inference = Inference(StubVad, decode, llm)
    with TestClient(create_app(inference, tmp_path)) as client:
        yield client, llm, asr_started, tmp_path
    inference.close()


def hello(socket):
    socket.send_json(HELLO)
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
def test_running_job_is_cancelled(gateway, close_action):
    client, llm, *_ = gateway
    llm.block = True
    with client.websocket_connect(URL) as socket:
        hello(socket)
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


def test_expired_job_reports_only_error(gateway):
    client, llm, *_ = gateway
    llm.block = True
    with client.websocket_connect(URL) as socket:
        hello(socket)
        generate(socket, deadline_ms=50)
        assert socket.receive_json()["code"] == "deadline_exceeded"
        socket.send_json({"type": "ping", "client_ms": 0})
        assert socket.receive_json()["type"] == "pong"
        assert llm.cancelled.wait(2)


def test_displayed_logs_metadata_only_once(gateway):
    client, _llm, asr_started, metrics_dir = gateway
    with client.websocket_connect(URL) as socket:
        hello(socket)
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
        with TestClient(create_app(inference, tmp_path)) as client:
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
