"""In-memory context, consultation priority, and scheduled integration."""
import asyncio
from collections import deque
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
import re
import time
from typing import Literal

from pydantic import BaseModel, ConfigDict

CONTEXT_FIELDS = (
    ("purpose", "目的"), ("discussion", "議論"), ("current_issue", "論点"),
    ("ideas", "候補案"), ("open_issues", "未解決"),
)
INTEGRATION_INTERVAL_SECS = 60
INTEGRATION_AFTER_CLOSE_SECS = 10
INTEGRATION_TIMEOUT_SECS = 60
INTEGRATION_RETRY_SECS = 300
MAX_PENDING_CHARS = 2000
MAX_PROCESSED_STATEMENTS = 50
MAX_QUEUED_UTTERANCES = 20
MAX_CONSULTATION_CONTEXT_CHARS = 300
MAX_SUMMARY_FIELD_CHARS = 200
MAX_SUMMARY_LIST_ITEMS = 8
MAX_SUMMARY_ITEM_CHARS = 60
SENTENCE_BOUNDARY = re.compile(r"[。！？!?\n]+|\.(?=\s|$)")
StatementSource = Literal["monologue", "consult_user", "consult_ai", "screen"]
STATEMENT_LABELS = {
    "monologue": "独り言", "consult_user": "相談（本人）", "consult_ai": "相談（AI）", "screen": "画面",
}


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


class WorkSummary(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")

    purpose: str
    discussion: str
    current_issue: str
    ideas: list[str]
    open_issues: list[str]

    @classmethod
    def empty(cls):
        return cls(purpose="", discussion="", current_issue="", ideas=[], open_issues=[])

    def bounded(self):
        return WorkSummary(
            purpose=self.purpose.strip()[:MAX_SUMMARY_FIELD_CHARS],
            discussion=self.discussion.strip()[:MAX_SUMMARY_FIELD_CHARS],
            current_issue=self.current_issue.strip()[:MAX_SUMMARY_FIELD_CHARS],
            ideas=bound_editor_items(self.ideas),
            open_issues=bound_editor_items(self.open_issues),
        )

    def for_consultation(self) -> str:
        fields = []
        for key, label in CONTEXT_FIELDS:
            value = getattr(self, key)
            if value:
                body = "、".join(value) if isinstance(value, list) else value
                fields.append((label, " ".join(body.split())))
        if not fields:
            return ""
        prefix, suffix = "（これまでの作業：", "）"
        label_chars = sum(len(label) + 1 for label, _ in fields)
        separator_chars = len(fields) - 1
        remaining = MAX_CONSULTATION_CONTEXT_CHARS - len(prefix + suffix) - label_chars - separator_chars
        parts = []
        for index, (label, body) in enumerate(fields):
            excerpt = body[:remaining // (len(fields) - index)]
            parts.append(f"{label}：{excerpt}")
            remaining -= len(excerpt)
        return prefix + "／".join(parts) + suffix


class ContextDelta(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")

    purpose: str
    current_issue: str
    discussion_add: str
    ideas_add: list[str]
    open_issues_add: list[str]
    resolved: list[str]

    def apply(self, summary: WorkSummary) -> WorkSummary:
        resolved = {item.strip() for item in self.resolved} & set(summary.open_issues)
        return WorkSummary(
            purpose=self.purpose.strip()[:MAX_SUMMARY_FIELD_CHARS] or summary.purpose,
            discussion=append_discussion(summary.discussion, self.discussion_add.strip()),
            current_issue=self.current_issue.strip()[:MAX_SUMMARY_FIELD_CHARS] or summary.current_issue,
            ideas=merge_items(summary.ideas, self.ideas_add),
            open_issues=merge_items(summary.open_issues, self.open_issues_add, resolved=resolved),
        )


def append_discussion(current: str, addition: str) -> str:
    combined = "\n".join(part for part in (current, addition) if part)
    overflow = len(combined) - MAX_SUMMARY_FIELD_CHARS
    if overflow <= 0:
        return combined
    for boundary in SENTENCE_BOUNDARY.finditer(combined):
        if overflow <= boundary.end() < len(combined):
            return combined[boundary.end():].lstrip()
    # An individual sentence may itself exceed the limit.
    return combined[-MAX_SUMMARY_FIELD_CHARS:].lstrip()


def bound_editor_items(items: list[str]) -> list[str]:
    return [item.strip()[:MAX_SUMMARY_ITEM_CHARS] for item in items if item.strip()][:MAX_SUMMARY_LIST_ITEMS]


def merge_items(
    current: list[str], additions: list[str], *, resolved: frozenset[str] | set[str] = frozenset(),
) -> list[str]:
    items = (item.strip()[:MAX_SUMMARY_ITEM_CHARS] for item in (*current, *additions))
    return list(dict.fromkeys(item for item in items if item and item not in resolved))[-MAX_SUMMARY_LIST_ITEMS:]


@dataclass(eq=False, frozen=True)
class Statement:
    time: str
    source: StatementSource
    text: str


class WorkContext:
    def __init__(self):
        self.summary = WorkSummary.empty()
        self.updated_at = None
        self.revision = 0
        self.pending: deque[Statement] = deque()
        self.pending_chars = 0
        self.pending_revision = 0
        self.failed_attempt = None
        self.dropped = 0
        self.processed: deque[Statement] = deque(maxlen=MAX_PROCESSED_STATEMENTS)
        self.last_heard_at = None
        self.last_integration = None
        self.integration_task: asyncio.Task | None = None
        self.integration_requested = asyncio.Event()
        self.integration_after_close: asyncio.TimerHandle | None = None
        self.consultations = 0
        self.listener = None
        self.audio_queue = deque(maxlen=MAX_QUEUED_UTTERANCES)
        self.audio_ready = asyncio.Event()
        self.clear_generation = 0

    def append(self, source: StatementSource, text: str, *, timestamp=None, replaces=None) -> Statement:
        if replaces in self.pending:
            self.pending.remove(replaces)
            self.pending_chars -= len(replaces.text)
        statement = Statement(timestamp or utc_now(), source, text)
        if source == "monologue":
            self.last_heard_at = utc_now()
        self.pending.append(statement)
        self.pending_revision += 1
        if len(self.pending) > 1 and statement.time < self.pending[-2].time:
            self.pending = deque(sorted(self.pending, key=lambda entry: entry.time))
        self.pending_chars += len(text)
        while self.pending_chars > MAX_PENDING_CHARS:
            self.pending_chars -= len(self.pending.popleft().text)
            self.dropped += 1
        return statement

    def cancel_integration(self):
        if self.integration_task is not None:
            self.integration_task.cancel()

    def consultation_opened(self):
        self.consultations += 1
        if self.integration_after_close is not None:
            self.integration_after_close.cancel()
            self.integration_after_close = None
        self.integration_requested.clear()
        self.cancel_integration()

    def consultation_closed(self):
        self.consultations -= 1
        if self.consultations == 0:
            self.audio_ready.set()
            self.integration_after_close = asyncio.get_running_loop().call_later(
                INTEGRATION_AFTER_CLOSE_SECS, self._request_integration_after_close,
            )

    def _request_integration_after_close(self):
        self.integration_after_close = None
        self.integration_requested.set()

    def _replace_summary(self, summary: WorkSummary):
        self.summary = summary
        self.updated_at = utc_now()
        self.revision += 1

    def save(self, summary: WorkSummary, *, revision: int) -> bool:
        if revision != self.revision:
            return False
        self.cancel_integration()
        self._replace_summary(summary.bounded())
        return True

    def clear(self):
        self.cancel_integration()
        self._replace_summary(WorkSummary.empty())
        self.failed_attempt = None
        self.last_heard_at = None
        self.last_integration = None
        self.clear_generation += 1
        self.pending.clear()
        self.processed.clear()
        self.audio_queue.clear()
        self.pending_chars = self.dropped = 0

    def state(self) -> dict:
        return {
            "context": {**self.summary.model_dump(), "updated_at": self.updated_at},
            "revision": self.revision,
            "listening": self.listener is not None,
            "last_heard_at": self.last_heard_at,
            "last_integration": self.last_integration,
            "integrating": self.integration_task is not None,
            "consulting": self.consultations > 0,
            "pending": [asdict(entry) for entry in self.pending],
            "processed": [asdict(entry) for entry in reversed(self.processed)],
            "dropped": self.dropped,
        }

    def start_integration(self, inference) -> str:
        if self.consultations:
            return "consulting"
        if self.integration_task is not None:
            return "integrating"
        if not self.pending:
            return "empty"
        if inference is None:
            return "unavailable"
        if self.failed_attempt is not None:
            failed_revision, retry_at = self.failed_attempt
            if self.pending_revision == failed_revision and time.monotonic() < retry_at:
                return "backoff"
        pending_revision = self.pending_revision
        clear_generation = self.clear_generation
        task = asyncio.create_task(self._integrate(inference, tuple(self.pending)))
        self.integration_task = task
        started_at = time.perf_counter()

        def finish(completed):
            self.integration_task = None
            if clear_generation != self.clear_generation:
                return
            status = "cancelled" if completed.cancelled() else completed.result()
            if status == "failed":
                self.failed_attempt = (pending_revision, time.monotonic() + INTEGRATION_RETRY_SECS)
            elif status == "success":
                self.failed_attempt = None
            self.last_integration = {
                "time": utc_now(), "status": status,
                "elapsed_ms": round((time.perf_counter() - started_at) * 1000),
            }

        task.add_done_callback(finish)
        return "started"

    async def _integrate(self, inference, entries):
        try:
            async with asyncio.timeout(INTEGRATION_TIMEOUT_SECS):
                delta = await inference.integrate_context(self.summary, entries)
                updated_summary = delta.apply(self.summary)
        except Exception:
            return "failed"
        self._replace_summary(updated_summary)
        integrated = set(entries)
        self.pending = deque(entry for entry in self.pending if entry not in integrated)
        self.pending_chars = sum(len(entry.text) for entry in self.pending)
        chronological = sorted((*self.processed, *entries), key=lambda entry: entry.time)
        self.processed = deque(chronological[-MAX_PROCESSED_STATEMENTS:], maxlen=MAX_PROCESSED_STATEMENTS)
        return "success"

    async def integrate_periodically(self, inference):
        while True:
            try:
                async with asyncio.timeout(INTEGRATION_INTERVAL_SECS):
                    await self.integration_requested.wait()
            except TimeoutError:
                pass
            self.integration_requested.clear()
            # A consultation can close before the cancelled task's callback runs.
            task = self.integration_task
            if task is not None and task.cancelling():
                await asyncio.wait((task,))
            try:
                self.start_integration(inference())
            except Exception:
                # Wait for the next tick before trying again.
                continue
