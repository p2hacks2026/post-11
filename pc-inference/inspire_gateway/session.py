"""One WebSocket consultation, including cancellation and display receipts."""
import asyncio
import logging
import time
from typing import Literal
from weakref import WeakValueDictionary

from pydantic import BaseModel, ValidationError

from .audio import Audio
from .debug import DebugTurns
from .language import FALLBACK, FIXED_MESSAGE_COUNT, classify, make_prompt, validate_reply_with_reason
from .metrics import displayed_metric
from .models import Inference
from .protocol import CLIENT_MESSAGE, Bye, Cancel, Displayed, Generate, Hello, Ping, Transcribe
from .work_context import Statement, WorkContext

LOGGER = logging.getLogger(__name__)
BENCHMARK_LOGGER = logging.getLogger("uvicorn.error")
TRANSCRIPT_SEND_MARGIN_SECS = 0.05
ERROR_MESSAGES = {
    "consent_required": "Both microphone and PC transmission consent are required.",
    "bad_request": "Invalid consultation message.",
    "unknown_utterance": "A requested utterance is unavailable.",
    "deadline_exceeded": "The job deadline expired.",
    "model_unavailable": "The inference models are unavailable.",
    "internal": "The consultation request failed.",
}


class ErrorFrame(BaseModel):
    type: Literal["error"] = "error"
    code: str
    message: str
    job_id: str | None = None


class Consultation:
    def __init__(
        self, websocket, inference: Inference | None, record_metric,
        debug_turns: DebugTurns | None = None, work_context: WorkContext | None = None,
        web_search=None,
    ):
        self.websocket = websocket
        self.web_search = web_search
        self.inference = inference
        self.record_metric = record_metric
        self.debug_turns = debug_turns
        self.work_context = work_context
        self.context_transcripts: WeakValueDictionary[int, Statement] = WeakValueDictionary()
        self.debug_send_lock: asyncio.Lock | None = None
        self.session_id: str | None = None
        self.ready_at = None
        self.audio: Audio | None = None
        self.is_closed = False
        self.jobs: dict[str, asyncio.Task] = {}
        self.used_job_ids: set[str] = set()
        self.transcripts: dict[int, dict] = {}
        self.previous_reply = ""
        self.displayable: dict[str, tuple[dict, dict | None]] = {}
        self.displayed_turns: set[int] = set()
        self.pending_context_replies: dict[str, tuple[int, str]] = {}
        self.context_generation = 0

    def clock(self) -> float:
        return (time.perf_counter() - self.ready_at) * 1000

    async def send(self, message: dict, *, debug_frame: dict | None = None):
        if self.is_closed:
            return
        if self.debug_send_lock is None:
            await self.websocket.send_json(message)
        else:
            async with self.debug_send_lock:
                if not self.is_closed:
                    await self.websocket.send_json(message)
                    if debug_frame is not None:
                        await self.websocket.send_json(debug_frame)

    async def error(self, code: str, job_id: str | None = None):
        await self.send(ErrorFrame(code=code, message=ERROR_MESSAGES[code], job_id=job_id)
                        .model_dump(exclude_none=True))

    async def job_error(self, code: str, job_id: str, turn_id: int):
        if self.debug_turns is not None:
            self.debug_turns.error(self.session_id, turn_id, job_id, code)
        await self.error(code, job_id)

    async def run(self):
        await self.websocket.accept()
        try:
            while not self.is_closed:
                frame = await self.websocket.receive()
                received_at = time.perf_counter()
                if frame["type"] == "websocket.disconnect":
                    break
                if frame.get("bytes") is not None:
                    if self.audio is None:
                        await self.error("bad_request")
                    else:
                        received_ms = (received_at - self.ready_at) * 1000
                        await self.audio.feed(frame["bytes"], received_ms)
                    continue
                await self._dispatch_text(frame["text"], received_at)
        finally:
            self.is_closed = True
            for job in self.jobs.values():
                job.cancel()
            if self.session_id is not None and self.inference is not None:
                self.inference.prime_after_consultation()
            if self.audio is not None:
                self.audio.close()
            await asyncio.gather(*self.jobs.values(), return_exceptions=True)
            self.jobs.clear()
            self.transcripts.clear()
            self.previous_reply = ""
            self.displayable.clear()
            self.pending_context_replies.clear()
            self.context_transcripts.clear()
            self.used_job_ids.clear()
            self.displayed_turns.clear()
            self.audio = None

    def clear_work_context(self):
        self.previous_reply = ""
        self.context_transcripts.clear()
        self.pending_context_replies.clear()
        self.context_generation += 1

    async def _dispatch_text(self, text: str, received_at: float):
        try:
            message = CLIENT_MESSAGE.validate_json(text)
        except ValidationError:
            await self.error("bad_request")
            return

        if self.audio is None:
            if isinstance(message, Hello):
                await self._hello(message)
            else:
                await self.error("bad_request")
            return

        if isinstance(message, Ping):
            await self.send({"type": "pong", "client_ms": message.client_ms, "server_ms": self.clock()})
        elif isinstance(message, Bye):
            self.is_closed = True
            await self.websocket.close()
        elif isinstance(message, Cancel):
            task = self.jobs.get(message.job_id)
            if task is not None:
                task.cancel()
            self.displayable.pop(message.job_id, None)
            self.pending_context_replies.pop(message.job_id, None)
        elif isinstance(message, Displayed):
            await self._displayed(message)
        elif isinstance(message, (Transcribe, Generate)):
            await self._start_job(message, received_at)
        else:
            await self.error("bad_request")

    async def _hello(self, hello: Hello):
        if not (hello.consent.mic and hello.consent.send_to_pc):
            await self.error("consent_required")
        elif self.inference is None:
            await self.error("model_unavailable")
        else:
            self.session_id = hello.session_id
            if hello.debug and self.debug_turns is not None:
                self.debug_send_lock = asyncio.Lock()
            vad = self.inference.vad_factory()
            self.audio = Audio(self.inference, vad, self.clock, self.send)
            self.ready_at = time.perf_counter()
            await self.send({"type": "ready", "session_id": hello.session_id, "server_ms": 0})
            return
        await self.websocket.close()
        self.is_closed = True

    async def _start_job(self, message: Transcribe | Generate, received_at: float):
        job_id = message.job_id
        if job_id in self.used_job_ids:
            await self.job_error("bad_request", job_id, message.turn_id)
            return
        self.used_job_ids.add(job_id)
        expires_at = received_at + message.deadline_ms / 1000
        task = asyncio.create_task(self._run_job(message, expires_at, self.context_generation))
        self.jobs[job_id] = task
        task.add_done_callback(lambda _task: self.jobs.pop(job_id, None))

    async def _run_job(
        self, message: Transcribe | Generate, expires_at: float, context_generation: int,
    ):
        try:
            generation = None
            remaining_secs = expires_at - time.perf_counter()
            if remaining_secs <= 0:
                raise TimeoutError
            async with asyncio.timeout(remaining_secs):
                if isinstance(message, Transcribe):
                    result, intent_debug = await self._transcribe(message, expires_at)
                else:
                    result, generation = await self._generate(message)
                    intent_debug = None
                if time.perf_counter() >= expires_at:
                    raise TimeoutError
                if result is not None:
                    await self._deliver(result, generation, context_generation, intent_debug)
            if isinstance(message, Generate) and result is not None and self.web_search is not None:
                # The reply goes out first; the search decides and runs behind it.
                self.web_search.consider(
                    message.context.utterance, [entry.model_dump() for entry in message.context.history],
                )
        except TimeoutError:
            await self.job_error("deadline_exceeded", message.job_id, message.turn_id)
        except Exception:
            # Engine exceptions can include request content.
            await self.job_error("internal", message.job_id, message.turn_id)

    async def _transcribe(self, request: Transcribe, expires_at: float):
        ids = request.utterance_ids
        if len(set(ids)) != len(ids):
            await self.job_error("bad_request", request.job_id, request.turn_id)
            return None, None
        if any(utterance_id not in self.audio.finalized for utterance_id in ids):
            await self.job_error("unknown_utterance", request.job_id, request.turn_id)
            return None, None
        utterances = sorted(
            (self.audio.finalized[utterance_id] for utterance_id in ids),
            key=lambda utterance: (utterance.start_sample, utterance.end_sample),
        )
        self.audio.discard_finalized_before(utterances[0].id)
        text, asr_start_ms, asr_end_ms = await self.audio.transcribe(utterances)
        intent_started_at = time.perf_counter()
        intent = classify(text)
        intent_source = "rule"
        decision = None
        if intent == "continue":
            remaining_secs = expires_at - intent_started_at - TRANSCRIPT_SEND_MARGIN_SECS
            decision = await self.inference.classify_intent(
                self.previous_reply, text, remaining_secs,
            )
            intent, intent_source = decision.intent, decision.source
        intent_debug = None
        if self.debug_turns is not None:
            intent_debug = {
                "intent_source": intent_source,
                "intent_ms": (time.perf_counter() - intent_started_at) * 1000,
            }
            if decision is not None and intent_source == "llm":
                intent_debug.update(intent_cache_n=decision.cached_tokens, intent_prompt_n=decision.prompt_tokens)
        last = utterances[-1]
        return {
            "type": "transcript", "job_id": request.job_id, "turn_id": request.turn_id,
            "text": text, "intent": intent,
            "timings": {
                "speech_end": last.speech_end_received_ms, "vad_end": last.vad_end_ms,
                "final": last.final_ms, "asr_start": asr_start_ms, "asr_end": asr_end_ms,
            },
        }, intent_debug

    async def _generate(self, request: Generate):
        work_summary = ""
        if self.work_context is not None:
            work_summary = self.work_context.summary.for_consultation()
        prompt = make_prompt(request.context, work_summary)
        dynamic_input = prompt[FIXED_MESSAGE_COUNT:]
        debug_start_ms = 0.0
        if self.debug_turns is not None:
            self.debug_turns.update(
                self.session_id, request.turn_id, job_id=request.job_id,
                generation={"job_id": request.job_id, "input": dynamic_input},
            )
            debug_start_ms = self.clock()
        completion = None
        try:
            completion, start_ms, end_ms = await self.inference.generate(prompt, self.clock)
            finish_reason = completion.finish_reason
            text, reason = validate_reply_with_reason(completion.text, request.context.utterance, finish_reason)
        except asyncio.CancelledError:
            self._benchmark_generation(request.job_id, "cancelled", None)
            raise
        except Exception:
            # Upstream errors may carry request content, so use only the fixed fallback.
            start_ms = end_ms = self.clock()
            text, reason = FALLBACK, "error"
            finish_reason = "error"
        self._benchmark_generation(request.job_id, finish_reason, end_ms - start_ms, completion)
        debug_frame = None
        if self.debug_turns is not None:
            llm_ms = end_ms - (debug_start_ms if reason == "error" else start_ms)
            debug_frame = {
                "type": "debug", "job_id": request.job_id, "turn_id": request.turn_id,
                "input": dynamic_input, "raw_output": completion.text if completion else "",
                "finish_reason": finish_reason, "verdict": "accepted" if reason is None else "fallback",
                "reason": reason, "llm_ms": llm_ms,
                "cached_tokens": completion.cached_tokens if completion else None,
            }
        reply = {
            "type": "reply", "job_id": request.job_id, "turn_id": request.turn_id,
            "text": text, "fallback": reason is not None,
            "timings": {
                "llm_start": start_ms, "llm_end": end_ms,
                "prompt_chars": sum(len(message["content"]) for message in dynamic_input),
                "reply_chars": len(text),
            },
        }
        prompt_ms = completion.prompt_ms if debug_frame is not None and completion else None
        return reply, (debug_frame, prompt_ms) if debug_frame is not None else None

    def _benchmark_generation(self, job_id, reason, duration_ms, completion=None):
        if self.inference.benchmark:
            time_ms = "-" if duration_ms is None else f"{duration_ms:.1f}"
            BENCHMARK_LOGGER.info(
                "LLM_BENCHMARK session_id=%s job_id=%r finish_reason=%s llm_ms=%s prompt_ms=%s cached_tokens=%s",
                self.session_id, job_id, reason, time_ms,
                completion.prompt_ms if completion and completion.prompt_ms is not None else "-",
                completion.cached_tokens if completion and completion.cached_tokens is not None else "-",
            )

    async def _deliver(self, result: dict, generation, context_generation: int, intent_debug):
        result["timings"]["sent"] = self.clock()
        turn_id = result["turn_id"]
        job_id = result["job_id"]
        metadata = {key: value for key, value in result.items() if key != "text"}
        if result["type"] == "transcript":
            self.transcripts[turn_id] = metadata
            if result["intent"] == "end":
                self.displayable[job_id] = (metadata, None)
        elif turn_id in self.transcripts:
            self.displayable[job_id] = (self.transcripts[turn_id], metadata)
        debug_frame = generation[0] if generation is not None else None
        if result["type"] == "reply" and context_generation == self.context_generation:
            self.previous_reply = "" if result["fallback"] else result["text"]
        if (
            result["type"] == "reply"
            and not result["fallback"]
            and self.work_context is not None
            and context_generation == self.context_generation
        ):
            # A display receipt can arrive while the send is suspended.
            self.pending_context_replies[job_id] = (turn_id, result["text"])
        try:
            await self.send(result, debug_frame=debug_frame)
        except (Exception, asyncio.CancelledError):
            self.pending_context_replies.pop(job_id, None)
            raise
        if (
            self.work_context is not None
            and context_generation == self.context_generation
            and result["type"] == "transcript"
            and result["intent"] == "continue"
        ):
            self.context_transcripts[turn_id] = self.work_context.append(
                "consult_user", result["text"], replaces=self.context_transcripts.get(turn_id),
            )
        if self.debug_turns is None or context_generation != self.context_generation:
            return
        if result["type"] == "transcript":
            timings = result["timings"]
            self.debug_turns.update(self.session_id, turn_id, job_id=job_id, transcript={
                "job_id": job_id, "text": result["text"], "intent": result["intent"],
                "asr_ms": timings["asr_end"] - timings["asr_start"],
                **intent_debug,
            })
        elif generation is not None:
            frame, prompt_ms = generation
            details = {key: value for key, value in frame.items() if key not in ("type", "turn_id")}
            self.debug_turns.update(
                self.session_id, turn_id, job_id=job_id, existing_only=True,
                generation={**details, "reply": result["text"], "prompt_ms": prompt_ms},
            )

    async def _displayed(self, receipt: Displayed):
        pending = self.pending_context_replies.get(receipt.job_id)
        if pending is not None and self.work_context is not None:
            turn_id, reply_text = pending
            if turn_id == receipt.turn_id:
                self.pending_context_replies.pop(receipt.job_id)
                self.work_context.append("consult_ai", reply_text)
        pair = self.displayable.get(receipt.job_id)
        if not pair or pair[0]["turn_id"] != receipt.turn_id:
            return
        if receipt.turn_id in self.displayed_turns:
            return
        metric = displayed_metric(
            self.session_id, receipt.turn_id, *pair, receipt.received_to_displayed_ms, receipt.rtt_ms,
        )
        if self.debug_turns is not None:
            self.debug_turns.update(
                self.session_id, receipt.turn_id, existing_only=True, total_ms=metric["total_ms"],
            )
        try:
            await asyncio.to_thread(self.record_metric, metric)
        except OSError:
            LOGGER.error("Could not append consultation metrics.")
            await self.job_error("internal", receipt.job_id, receipt.turn_id)
            return
        self.displayed_turns.add(receipt.turn_id)
        self.displayable.pop(receipt.job_id, None)
