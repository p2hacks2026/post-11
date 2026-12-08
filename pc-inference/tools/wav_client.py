"""Replay fixed WAV cases against a running PC gateway."""
import argparse
import asyncio
from dataclasses import dataclass, field
import json
from pathlib import Path
from statistics import median
import sys
from time import perf_counter
import uuid
import wave

import numpy as np
from websockets.asyncio.client import connect
from websockets.exceptions import WebSocketException

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from inspire_gateway.resources import local_only

URL = "ws://127.0.0.1:8765/v1/consult"
RATE = 16000
FRAME_BYTES = 1024


def silence(seconds: float) -> bytes:
    return bytes(round(seconds * RATE) * 2)


def load_audio(directory: Path, case: dict) -> bytes:
    clips = []
    for name in case["wav"]:
        with wave.open(str(directory / "wav" / name), "rb") as wav:
            if (wav.getframerate(), wav.getnchannels(), wav.getsampwidth()) != (RATE, 1, 2):
                raise ValueError("Fixture must be PCM 16 kHz mono 16-bit.")
            pcm = wav.readframes(wav.getnframes())
            clips.append(trim_digital_silence(pcm) if len(case["wav"]) > 1 else pcm)
    return silence(0.5) + silence(case.get("gap_ms", 0) / 1000).join(clips) + silence(3)


def trim_digital_silence(pcm: bytes) -> bytes:
    nonzero = np.flatnonzero(np.frombuffer(pcm, dtype="<i2"))
    if not nonzero.size:
        return b""
    return pcm[2 * nonzero[0]:2 * (nonzero[-1] + 1)]


async def replay(websocket, pcm: bytes):
    started_at = perf_counter()
    for offset in range(0, len(pcm), FRAME_BYTES):
        chunk_end = min(offset + FRAME_BYTES, len(pcm))
        available_at = started_at + chunk_end / (RATE * 2)
        await asyncio.sleep(max(0, available_at - perf_counter()))
        await websocket.send(pcm[offset:chunk_end])


@dataclass
class CaseResult:
    intent: str | None = None
    utterances: int = 0
    has_reply: bool = False
    has_generated: bool = False
    transcript_intents: list[str] = field(default_factory=list)
    merged: bool = False
    fallback: bool | None = None
    rtt_ms: float = 0
    timings: dict = field(default_factory=dict)
    error: str | None = None

    @property
    def total_ms(self):
        if (self.has_reply or self.intent == "end") and "speech_end" in self.timings:
            return self.timings["sent"] + self.rtt_ms / 2 - self.timings["speech_end"]
        return None

    def matches(self, expected):
        actual = {
            "intent": self.intent, "utterances": self.utterances,
            "reply": self.has_reply, "merged": self.merged,
        }
        if expected.get("reply") is False:
            if self.has_generated or any(intent != "empty" for intent in self.transcript_intents):
                return False
        checks = ((field, value) for field, value in expected.items() if field != "note")
        return self.error is None and all(field in actual and actual[field] == value for field, value in checks)


class ReplayConsultation:
    def __init__(self, websocket, case, show_text):
        self.websocket = websocket
        self.case = case
        self.show_text = show_text
        self.result = CaseResult()
        self.utterance_ids = []
        self.job_id = None
        self.job_number = 0
        self.latest_rtt_ms = 0

    async def send(self, type_, **fields):
        await self.websocket.send(json.dumps({"type": type_, **fields}, ensure_ascii=False))

    async def start_job(self, type_, deadline_ms, **fields):
        self.job_number += 1
        self.job_id = f"job-{self.job_number}"
        await self.send(type_, job_id=self.job_id, turn_id=1, deadline_ms=deadline_ms, **fields)

    async def ping(self):
        while True:
            await self.send("ping", client_ms=perf_counter() * 1000)
            await asyncio.sleep(10)

    async def complete(self, reason):
        self.result.rtt_ms = self.latest_rtt_ms
        await self.send(
            "displayed", job_id=self.job_id, turn_id=1,
            received_to_displayed_ms=0, rtt_ms=self.result.rtt_ms,
        )
        await self.send("bye", reason=reason)

    async def handle(self, message):
        kind = message["type"]
        if kind == "pong":
            self.latest_rtt_ms = perf_counter() * 1000 - message["client_ms"]
        elif kind == "speech_start" and self.job_id is not None:
            await self.send("cancel", job_id=self.job_id)
            self.job_id = None
            self.result.intent = None
            self.result.timings.clear()
        elif kind == "utterance_final":
            self.utterance_ids.append(message["utterance_id"])
            self.result.utterances += 1
            self.result.merged = len(self.utterance_ids) > 1
            await self.start_job("transcribe", 3000, utterance_ids=self.utterance_ids)
        elif kind == "error":
            if message.get("job_id") is None or message["job_id"] == self.job_id:
                self.result.error = message["code"]
                return True
        elif kind in ("transcript", "reply") and message["job_id"] == self.job_id:
            return await self.handle_result(message)
        return False

    async def handle_result(self, message):
        if self.show_text:
            print(f'{self.case["name"]} {message["type"]} {message["text"]}')
        self.result.timings.update(message["timings"])
        if message["type"] == "reply":
            self.result.has_reply = True
            self.result.fallback = message["fallback"]
            await self.complete("user_closed")
            return True
        self.result.intent = message["intent"]
        self.result.transcript_intents.append(message["intent"])
        if self.result.intent == "end":
            await self.complete("user_ended")
            return True
        if self.result.intent == "continue":
            self.result.has_generated = True
            await self.start_job("generate", 5000, context={
                "work_context": self.case["work_context"], "history": [],
                "utterance": message["text"],
            })
        else:
            # The next final after an empty result starts fresh.
            self.utterance_ids.clear()
            self.job_id = None
        return False

    async def run(self, pcm):
        session_id = str(uuid.uuid4())
        await self.send(
            "hello", v=1, session_id=session_id, sample_rate=RATE,
            consent={"mic": True, "send_to_pc": True}, work_context=self.case["work_context"],
        )
        ready = json.loads(await asyncio.wait_for(self.websocket.recv(), 5))
        if ready["type"] != "ready":
            self.result.error = ready.get("code", "expected_ready")
            return self.result
        if self.show_text:
            print(f'{self.case["name"]} session_id={session_id}')
        pings = asyncio.create_task(self.ping())
        sender = asyncio.create_task(replay(self.websocket, pcm))
        try:
            finish_at = perf_counter() + len(pcm) / (2 * RATE) + 0.5
            while True:
                wait_secs = max(0, finish_at - perf_counter())
                if self.job_id:
                    wait_secs = max(wait_secs, 5.5)
                try:
                    frame = await asyncio.wait_for(self.websocket.recv(), wait_secs)
                except TimeoutError:
                    await sender
                    if self.job_id is not None:
                        self.result.error = "result_timeout"
                    await self.send("bye", reason="no_response")
                    break
                if await self.handle(json.loads(frame)):
                    break
        finally:
            sender.cancel()
            pings.cancel()
            await asyncio.gather(sender, pings, return_exceptions=True)
        return self.result


def fmt(value):
    if value is None:
        return "-"
    if isinstance(value, bool):
        return str(value).lower()
    return f"{value:.1f}" if isinstance(value, float) else str(value)


async def run_cases(fixture_dir, show_text):
    cases = json.loads((fixture_dir / "cases.json").read_text(encoding="utf-8-sig"))["cases"]
    rows = []
    for case in cases:
        pcm = load_audio(fixture_dir, case)
        try:
            async with connect(URL, proxy=None) as websocket:
                result = await ReplayConsultation(websocket, case, show_text).run(pcm)
        except (OSError, WebSocketException, TimeoutError):
            result = CaseResult(error="connection_failure")
        rows.append((case, result))

    stages = ("speech_end", "vad_end", "final", "asr_start", "asr_end", "llm_start",
              "llm_end", "sent", "prompt_chars", "reply_chars")
    print("| case | result | intent | utterances | merged | fallback | "
          + " | ".join(stages) + " | rtt_ms | total_ms |")
    print("|" + "---|" * (len(stages) + 8))
    totals = []
    failed = False
    for case, result in rows:
        matches = result.matches(case["expect"])
        failed |= not matches
        status = "ok" if matches else result.error or "mismatch"
        values = [case["name"], status, result.intent, result.utterances, result.merged,
                  result.fallback, *(result.timings.get(stage) for stage in stages),
                  result.rtt_ms if result.total_ms is not None else None, result.total_ms]
        print("| " + " | ".join(map(fmt, values)) + " |")
        if result.total_ms is not None:
            totals.append(result.total_ms)
    print(f"total_ms median={fmt(median(totals) if totals else None)}"
          f" max={fmt(max(totals, default=None))}")
    return int(failed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--show-text", action="store_true")
    options = parser.parse_args()
    return asyncio.run(run_cases(local_only() / "fixtures", options.show_text))


if __name__ == "__main__":
    sys.exit(main())
