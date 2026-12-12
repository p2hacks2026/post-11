"""Inference adapters and shared scheduling across consultation sessions."""
import asyncio
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
import json
import logging
import os
from pathlib import Path
import re
from time import monotonic
from typing import Protocol
import unicodedata

import httpx
import numpy as np
import sherpa_onnx

from .language import LINE_BREAK, fixed_messages
from .work_context import ContextDelta, STATEMENT_LABELS

LOGGER = logging.getLogger(__name__)

SAMPLE_RATE = 16_000
WINDOW_SAMPLES = 512
VAD_BUFFER_SECS = 45
VAD_BUFFER_SAMPLES = VAD_BUFFER_SECS * SAMPLE_RATE
LLAMA_URL = "http://127.0.0.1:8090"
PRIME_RETRY_DELAYS_SECS = (0.5, 1, 2)
MIN_QUOTED_CHARS = 4
NEGATION_MARKERS = (
    "ない", "ません", "なかった", "ず", "不要", "いらない",
    "やめる", "やめた", "やめ", "なし", "不可", "禁止",
)
QUOTE_SENTENCE_BOUNDARY = re.compile(rf"[。！？!?]|{LINE_BREAK.pattern}")


def _normalize_quote(text: str) -> str:
    return "".join(
        char for char in unicodedata.normalize("NFKC", text).casefold()
        if not char.isspace() and unicodedata.category(char)[0] not in "PSZ"
    )


def _has_quote_content(text: str) -> bool:
    return any(
        (char.isascii() and char.isalnum())
        or unicodedata.name(char, "").startswith(("CJK UNIFIED IDEOGRAPH-", "KATAKANA LETTER "))
        for char in text
    )


@dataclass
class Segment:
    start_sample: int
    samples: np.ndarray

    @property
    def end_sample(self) -> int:
        return self.start_sample + len(self.samples)


class Vad(Protocol):
    def accept(self, samples: np.ndarray) -> "VadFrame": ...
    def cut_at(self, end_sample: int) -> Segment | None: ...
    def reset(self) -> None: ...


@dataclass
class VadFrame:
    start_sample: int | None
    segments: list[Segment]
    has_speech_candidate: bool = False


def silero_config(model_path: Path, min_silence_secs: float, min_speech_secs: float):
    config = sherpa_onnx.VadModelConfig()
    config.sample_rate = SAMPLE_RATE
    config.num_threads = 1
    model = config.silero_vad
    model.model = str(model_path)
    model.window_size = WINDOW_SAMPLES
    model.threshold = 0.5
    model.min_silence_duration = min_silence_secs
    model.min_speech_duration = min_speech_secs
    model.max_speech_duration = 25
    return config


class Silero:
    def __init__(self, model_path: Path):
        config = silero_config(model_path, 0.2, 0.15)
        self.detector = sherpa_onnx.VoiceActivityDetector(config, buffer_size_in_seconds=VAD_BUFFER_SECS)
        # The detector exposes only confirmed speech. Use the same model and
        # threshold with sub-window durations for a provisional decision.
        self.candidate = sherpa_onnx.VadModel.create(silero_config(model_path, 0.001, 0.001))
        self.was_speech = False
        self.first_unemitted_sample = 0

    def reset(self) -> None:
        self.detector.reset()
        self.candidate.reset()
        self.was_speech = False
        self.first_unemitted_sample = 0

    def _unemitted(self, segment) -> Segment:
        start_sample = max(segment.start, self.first_unemitted_sample)
        samples = np.asarray(segment.samples, dtype=np.float32)
        return Segment(start_sample, samples[start_sample - segment.start:])

    def cut_at(self, end_sample: int) -> Segment | None:
        # Silero's max duration lowers the threshold for ending a segment.
        # Continuous speech can still extend beyond it.
        active = self._unemitted(self.detector.current_segment)
        if active.end_sample < end_sample:
            return None
        self.first_unemitted_sample = end_sample
        return Segment(active.start_sample, active.samples[:end_sample - active.start_sample])

    def accept(self, samples: np.ndarray) -> VadFrame:
        self.detector.accept_waveform(samples)
        segments = []
        while not self.detector.empty():
            segment = self._unemitted(self.detector.front)
            if segment.samples.size:
                segments.append(segment)
            self.detector.pop()
        is_speech = self.detector.is_speech_detected()
        start_sample = None
        if is_speech and (not self.was_speech or segments):
            start_sample = self.detector.current_segment.start
        self.was_speech = is_speech
        return VadFrame(start_sample, segments, self.candidate.is_speech(samples))


class Parakeet:
    def __init__(self, model_dir: Path):
        self.recognizer = sherpa_onnx.OfflineRecognizer.from_transducer(
            encoder=str(model_dir / "encoder.int8.onnx"),
            decoder=str(model_dir / "decoder.int8.onnx"),
            joiner=str(model_dir / "joiner.int8.onnx"),
            tokens=str(model_dir / "tokens.txt"),
            model_type="nemo_transducer",
            num_threads=4,
        )

    def __call__(self, samples: np.ndarray) -> str:
        stream = self.recognizer.create_stream()
        stream.accept_waveform(SAMPLE_RATE, samples)
        self.recognizer.decode_stream(stream)
        return stream.result.text.strip()


def is_llm_benchmark() -> bool:
    return os.getenv("INSPIRE_LLM_BENCHMARK") == "1"


@dataclass(frozen=True)
class Completion:
    text: str
    finish_reason: str
    prompt_ms: float | None = None
    cached_tokens: int | None = None
    prompt_tokens: int | None = None


def _parse_stream_chunk(
    payload_text: str,
) -> tuple[str | None, str | None, float | None, int | None, int | None]:
    payload = json.loads(payload_text)
    if "error" in payload:
        raise ValueError("llama-server returned a stream error.")

    content = None
    finish_reason = None
    choices = payload.get("choices") or []
    if choices:
        choice = choices[0]
        delta = choice.get("delta") or {}
        raw_content = delta.get("content")
        if isinstance(raw_content, str):
            content = raw_content
        if choice.get("finish_reason") is not None:
            finish_reason = choice["finish_reason"]

    prompt_ms = None
    cached_tokens = None
    prompt_tokens = None
    timings = payload.get("timings")
    if isinstance(timings, dict):
        raw_prompt_ms = timings.get("prompt_ms")
        if isinstance(raw_prompt_ms, (int, float)) and not isinstance(raw_prompt_ms, bool):
            prompt_ms = raw_prompt_ms
        raw_cached_tokens = timings.get("cache_n")
        if isinstance(raw_cached_tokens, int) and not isinstance(raw_cached_tokens, bool):
            cached_tokens = raw_cached_tokens
        raw_prompt_tokens = timings.get("prompt_n")
        if isinstance(raw_prompt_tokens, int) and not isinstance(raw_prompt_tokens, bool):
            prompt_tokens = raw_prompt_tokens

    return content, finish_reason, prompt_ms, cached_tokens, prompt_tokens


REPLY_SLOT = 0
INTENT_SLOT = 1
INTENT_TIMEOUT_SECS = 1.5
INTENT_FAILURE_LIMIT = 3
INTENT_COOLDOWN_SECS = 60
DEFAULT_INTENT_END_THRESHOLD = 0.999877


def intent_end_threshold_setting() -> float:
    # The default was tuned for LFM2.5-1.2B-JP. Retune it with tools/eval_intent.py
    # when INSPIRE_LLM_MODEL selects another model.
    value = os.getenv("INSPIRE_INTENT_END_THRESHOLD", "").strip()
    if not value:
        return DEFAULT_INTENT_END_THRESHOLD
    try:
        threshold = float(value)
    except ValueError:
        raise ValueError("INSPIRE_INTENT_END_THRESHOLD must be a number.") from None
    if not 0.0 < threshold <= 1.0:
        raise ValueError("INSPIRE_INTENT_END_THRESHOLD must be in (0, 1].")
    return threshold


INTENT_END_THRESHOLD = intent_end_threshold_setting()
INTENT_INSTRUCTION = (
    "相談をここで締める返答だけend。明確な別れ・締めのお礼・終了指示もend。"
    "質問、相づち、話題への回答、引用、未確定の意向はcontinue。"
    "例：他に聞きたいことは？／ありません→end。納期に変更は？／ありません→continue。"
)
INTENT_PREFIX = f"<|im_start|>system\n{INTENT_INSTRUCTION}<|im_end|>\n<|im_start|>user\n"


def is_intent_llm_enabled() -> bool:
    return os.getenv("INSPIRE_INTENT_LLM", "on").strip().lower() != "off"


@dataclass(frozen=True)
class IntentDecision:
    intent: str
    cached_tokens: int | None = None
    prompt_tokens: int | None = None
    source: str = "llm"


class IntentPrimeError(RuntimeError):
    pass


class Llama:
    def __init__(
        self, transport: httpx.AsyncBaseTransport | None = None, *, base_url: str = LLAMA_URL,
        use_intent_slot: bool = True,
    ):
        self.benchmark = is_llm_benchmark()
        self.fixed_prompt: str | None = None
        self.has_intent_cache = False
        self.intent_llm_enabled = use_intent_slot and is_intent_llm_enabled()
        self.intent_slot = asyncio.Lock()
        self.warned_about_intent_prime = False
        self.intent_token_ids: dict[str, int] = {}
        self.http = httpx.AsyncClient(
            base_url=base_url, timeout=15, trust_env=False, transport=transport,
        )

    async def prime(self) -> None:
        if self.fixed_prompt is None:
            rendered = []
            for dummy in ("A", "B"):
                messages = [*fixed_messages(), {"role": "user", "content": dummy}]
                response = await self.http.post("/apply-template", json={"messages": messages})
                response.raise_for_status()
                rendered.append(response.json()["prompt"])
            fixed_prompt = os.path.commonprefix(rendered)
            if not fixed_prompt.endswith("<|im_start|>user\n"):
                raise ValueError("Unexpected llama-server chat template.")
            self.fixed_prompt = fixed_prompt

        response = await self.http.post("/completion", json={
            "prompt": self.fixed_prompt, "n_predict": 0, "cache_prompt": True,
            "id_slot": REPLY_SLOT,
        })
        response.raise_for_status()

        if self.intent_llm_enabled:
            async with self.intent_slot:
                self.has_intent_cache = False
                try:
                    await self._prime_intent()
                except Exception:
                    if not self.warned_about_intent_prime:
                        LOGGER.warning("Could not prepare the LLM intent classifier.")
                        self.warned_about_intent_prime = True
                    raise IntentPrimeError("Could not prepare the LLM intent classifier.") from None
                self.warned_about_intent_prime = False

    async def _prime_intent(self) -> None:
        if not self.intent_token_ids:
            token_ids = {}
            for label in ("end", "continue"):
                response = await self.http.post("/tokenize", json={"content": label})
                response.raise_for_status()
                token_id, = response.json()["tokens"]
                token_ids[label] = token_id
            self.intent_token_ids = token_ids
        response = await self.http.post("/completion", json={
            "prompt": INTENT_PREFIX, "n_predict": 0, "cache_prompt": True, "id_slot": INTENT_SLOT,
        })
        response.raise_for_status()
        self.has_intent_cache = True

    async def classify_intent(self, previous_reply: str, utterance: str) -> IntentDecision:
        end_probability, cached_tokens, prompt_tokens = await self._score_intent(previous_reply, utterance)
        intent = "end" if end_probability >= INTENT_END_THRESHOLD else "continue"
        return IntentDecision(intent, cached_tokens, prompt_tokens)

    async def intent_end_probability(self, previous_reply: str, utterance: str) -> float:
        end_probability, _, _ = await self._score_intent(previous_reply, utterance)
        return end_probability

    async def _score_intent(
        self, previous_reply: str, utterance: str,
    ) -> tuple[float, int | None, int | None]:
        if not self.has_intent_cache:
            raise RuntimeError("LLM intent classifier is unavailable.")
        dialogue = json.dumps(
            {"AI": previous_reply, "user": utterance}, ensure_ascii=False,
        ).replace("<", r"\u003c")
        response = await self.http.post("/completion", json={
            "prompt": f"{INTENT_PREFIX}{dialogue}<|im_end|>\n<|im_start|>assistant\n",
            "n_predict": 1, "temperature": 1, "grammar": 'root ::= "end" | "continue"',
            "n_probs": 2, "post_sampling_probs": True, "top_k": 2, "samplers": ["top_k"],
            # Raise both labels by the same amount without changing their odds.
            "logit_bias": [[token_id, 100] for token_id in self.intent_token_ids.values()],
            "cache_prompt": True, "id_slot": INTENT_SLOT,
        })
        response.raise_for_status()
        payload = response.json()
        if payload["truncated"]:
            raise ValueError("Truncated llama-server intent.")
        candidates = payload["completion_probabilities"][0]["top_probs"]
        probabilities = {entry["id"]: entry["prob"] for entry in candidates}
        end_probability = probabilities[self.intent_token_ids["end"]]
        continue_probability = probabilities[self.intent_token_ids["continue"]]
        if not (0 <= end_probability <= 1 and 0 <= continue_probability <= 1):
            raise ValueError("Invalid llama-server intent probabilities.")
        total_probability = end_probability + continue_probability
        if total_probability == 0:
            raise ValueError("Missing llama-server intent probabilities.")
        timings = payload.get("timings")
        if not isinstance(timings, dict):
            timings = {}
        cached_tokens = timings.get("cache_n")
        prompt_tokens = timings.get("prompt_n")
        return (
            end_probability / total_probability,
            cached_tokens if type(cached_tokens) is int else None,
            prompt_tokens if type(prompt_tokens) is int else None,
        )

    async def __call__(self, messages: list[dict[str, str]], *, on_first_text=None) -> Completion:
        return await self._stream_completion({
            "messages": messages, "temperature": 0, "max_tokens": 60,
            "cache_prompt": True, "id_slot": REPLY_SLOT, "stop": ["\n"],
        }, on_first_text=on_first_text)

    async def _stream_completion(self, payload: dict, *, on_first_text=None, **request_options) -> Completion:
        parts: list[str] = []
        finish_reason: str | None = None
        prompt_ms: float | None = None
        cached_tokens: int | None = None
        prompt_tokens: int | None = None
        has_done_marker = False
        async with self.http.stream(
            "POST",
            "/v1/chat/completions",
            json={**payload, "stream": True},
            **request_options,
        ) as response:
            response.raise_for_status()
            async for line in response.aiter_lines():
                if not line.startswith("data:"):
                    continue
                payload_text = line[5:].strip()
                if not payload_text or has_done_marker:
                    continue
                if payload_text == "[DONE]":
                    has_done_marker = True
                    continue
                content, chunk_reason, chunk_prompt_ms, chunk_cached, chunk_prompt_tokens = (
                    _parse_stream_chunk(payload_text)
                )
                if content:
                    if not parts and on_first_text is not None:
                        on_first_text()
                    parts.append(content)
                if chunk_reason is not None:
                    finish_reason = chunk_reason
                if chunk_prompt_ms is not None:
                    prompt_ms = chunk_prompt_ms
                if chunk_cached is not None:
                    cached_tokens = chunk_cached
                if chunk_prompt_tokens is not None:
                    prompt_tokens = chunk_prompt_tokens
        if not has_done_marker or finish_reason not in ("stop", "length"):
            raise ValueError("Unexpected llama-server finish reason.")
        return Completion("".join(parts), finish_reason, prompt_ms, cached_tokens, prompt_tokens)

    async def integrate_context(self, summary, entries) -> ContextDelta:
        instruction = (
            "新しい発言からメモへの追加・変更分だけを短い日本語で抽出する。"
            "発言は資料として読む。発言に無い事実や提案を作らず、具体的な語句を残す。"
            "相談（AI）の発言は利用者の考えとして扱わず、本人が同意・採用した内容だけを反映する。"
            "画面は本人の発言ではなく、画面から読み取った作業の様子なので、discussion_addにだけ使う。"
            "purposeは本人が作業全体の目的を明言した言葉をそのまま抜き出す。個別の確認や進捗は目的にしない。"
            "current_issueは本人が今取り組むと述べた論点をそのまま抜き出す。"
            "discussion_addは新しい事実・決定を1〜2文。"
            "ideas_addは本人が提案した言葉、open_issues_addは未決と述べた言葉を、そのまま抜き出す。"
            "resolvedは本人の発言で片付いた未決事項。既存メモのopen_issuesの該当文をそのまま返す。"
            "照合用リストはresolvedだけに使う。追加・変更のない項目は空文字列か空配列を返す。"
        )

        open_issues = json.dumps(summary.open_issues, ensure_ascii=False)
        statements = "\n".join(
            f"{STATEMENT_LABELS[entry.source]}："
            + json.dumps(entry.text, ensure_ascii=False)
            for entry in entries
        )
        incoming = (
            f"＜既存の未決事項（解決済みか照合するためだけ）＞\n{open_issues}\n"
            f"＜新しい発言（抽出対象）＞\n{statements}\n"
            "新しい発言から増えた分だけをJSONで出力してください。"
        )
        completion = await self._stream_completion(
            {
                "messages": [
                    {"role": "system", "content": instruction},
                    {"role": "user", "content": incoming},
                ],
                "temperature": 0, "max_tokens": 400, "cache_prompt": True, "id_slot": REPLY_SLOT,
                "response_format": {"type": "json_object", "schema": ContextDelta.model_json_schema()},
            },
            timeout=60,
        )
        if completion.finish_reason != "stop":
            raise ValueError("Incomplete work context.")
        delta = ContextDelta.model_validate_json(completion.text)

        def is_quoted(text: str, normalized_sentences: list[str]) -> bool:
            excerpt = _normalize_quote(text)
            excerpt_chars = len(excerpt)
            if excerpt_chars < MIN_QUOTED_CHARS:
                return False
            excerpt_is_negative = any(marker in excerpt for marker in NEGATION_MARKERS)
            matching_sentences = [
                sentence for sentence in normalized_sentences
                if any(marker in sentence for marker in NEGATION_MARKERS) == excerpt_is_negative
            ]
            required_chars = max(MIN_QUOTED_CHARS, (excerpt_chars + 1) // 2)
            # Any shared substring at the threshold satisfies the longest-match rule.
            for start in range(excerpt_chars - required_chars + 1):
                fragment = excerpt[start:start + required_chars]
                if _has_quote_content(fragment) and any(
                    fragment in sentence for sentence in matching_sentences
                ):
                    return True
            return False

        normalized_sentences = [
            (_normalize_quote(sentence), entry.source)
            for entry in entries
            for sentence in QUOTE_SENTENCE_BOUNDARY.split(entry.text)
        ]
        # A screen description is a guess about the work, so it only feeds discussion_add.
        sentences = [text for text, source in normalized_sentences if source != "screen"]
        user_sentences = [
            text for text, source in normalized_sentences if source in ("monologue", "consult_user")
        ]
        return delta.model_copy(update={
            # Screens alone cannot settle an open issue; someone has to say so.
            "resolved": delta.resolved if sentences else [],
            "purpose": delta.purpose if is_quoted(delta.purpose, user_sentences) else "",
            "current_issue": delta.current_issue if is_quoted(delta.current_issue, user_sentences) else "",
            "ideas_add": [item for item in delta.ideas_add if is_quoted(item, sentences)],
            "open_issues_add": [item for item in delta.open_issues_add if is_quoted(item, sentences)],
        })


class Inference:
    def __init__(self, vad_factory, asr, llm, *, benchmark=False):
        self.vad_factory = vad_factory
        self.asr = asr
        self.llm = llm
        self.benchmark = benchmark
        self.asr_worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix="asr")
        self.asr_slot = asyncio.Lock()
        self.llm_slot = asyncio.Lock()
        self.prime_tasks: set[asyncio.Task] = set()
        self.llm_ready = True
        self.intent_llm_enabled = getattr(llm, "intent_llm_enabled", False)
        self.intent_slot = getattr(llm, "intent_slot", None) or asyncio.Lock()
        self.intent_consecutive_failures = 0
        self.intent_retry_at = 0.0

    async def transcribe(self, samples: np.ndarray, clock, *, may_start=None) -> tuple[str, float, float] | None:
        def decode():
            start_ms = clock()
            return self.asr(samples), start_ms, clock()

        # Keep waiting jobs cancellable in asyncio. An active native call
        # owns the slot until it returns, even if its caller has gone away.
        await self.asr_slot.acquire()
        try:
            if may_start is not None and not may_start():
                self.asr_slot.release()
                return None
            active = asyncio.get_running_loop().run_in_executor(self.asr_worker, decode)
        except BaseException:
            self.asr_slot.release()
            raise
        active.add_done_callback(self._release_asr_slot)
        return await asyncio.shield(active)

    def _release_asr_slot(self, active: asyncio.Future):
        self.asr_slot.release()
        if not active.cancelled():
            active.exception()

    async def integrate_context(self, summary, entries) -> ContextDelta:
        await self.wait_for_prime()
        async with self.llm_slot:
            try:
                return await self.llm.integrate_context(summary, entries)
            finally:
                self.prime_after_consultation()

    async def classify_intent(
        self, previous_reply: str, utterance: str, remaining_secs: float,
    ) -> IntentDecision:
        if not self.intent_llm_enabled:
            return IntentDecision("continue", source="disabled")
        if monotonic() < self.intent_retry_at:
            return IntentDecision("continue", source="cooldown")
        if self.intent_slot.locked():
            return IntentDecision("continue", source="busy")
        if not self.llm_ready:
            return IntentDecision("continue", source="error")
        timeout = min(INTENT_TIMEOUT_SECS, remaining_secs)
        if timeout <= 0:
            return IntentDecision("continue", source="error")
        try:
            async with asyncio.timeout(timeout):
                async with self.intent_slot:
                    if monotonic() < self.intent_retry_at:
                        return IntentDecision("continue", source="cooldown")
                    decision = await self.llm.classify_intent(previous_reply, utterance)
        except Exception:
            # Engine exceptions may contain dialogue.
            self.intent_consecutive_failures += 1
            if self.intent_consecutive_failures >= INTENT_FAILURE_LIMIT:
                self.intent_retry_at = monotonic() + INTENT_COOLDOWN_SECS
                self.intent_consecutive_failures = 0
            return IntentDecision("continue", source="error")
        self.intent_consecutive_failures = 0
        return decision

    async def generate(self, messages, clock) -> tuple[Completion, float, float]:
        while True:
            async with self.llm_slot:
                if not self._has_pending_prime() and not self.llm_ready:
                    self.llm_ready = await self._try_prime()
                    if not self.llm_ready:
                        raise RuntimeError("LLM cache cleanup is still pending.")
                # Another cleanup may have been scheduled while recovery was awaiting HTTP.
                if not self._has_pending_prime():
                    start_ms = clock()
                    return await self.llm(messages), start_ms, clock()
            await self.wait_for_prime()

    def _has_pending_prime(self) -> bool:
        # A finished task's discard callback may still be queued.
        return any(not task.done() for task in self.prime_tasks)

    def prime_after_consultation(self):
        task = asyncio.create_task(self._prime_llm())
        self.prime_tasks.add(task)
        task.add_done_callback(self.prime_tasks.discard)

    async def _prime_llm(self):
        async with self.llm_slot:
            for delay_secs in (0, *PRIME_RETRY_DELAYS_SECS):
                if delay_secs:
                    await asyncio.sleep(delay_secs)
                if await self._try_prime():
                    self.llm_ready = True
                    return
            self.llm_ready = False
            LOGGER.warning(
                "LLM cache cleanup failed. Generation is paused pending cleanup. "
                "Restart the gateway to stop llama-server and clear its memory."
            )

    async def _try_prime(self) -> bool:
        try:
            await self.llm.prime()
        except IntentPrimeError:
            # The adapter already warns once per series of intent preparation failures.
            return False
        except Exception:
            LOGGER.warning("Could not prime the LLM cache.")
            return False
        return True

    async def wait_for_prime(self):
        await asyncio.gather(*(asyncio.shield(task) for task in self.prime_tasks))

    def close(self):
        self.asr_worker.shutdown(wait=True, cancel_futures=True)
