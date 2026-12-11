"""Background web search: decide per consult turn, ask Exa for results and an answer, deliver to PICO.

The Exa API key is read from the EXA_API_KEY environment variable only. It is never logged,
returned to clients, or written to disk. Only the generated search query is sent to Exa.
"""
import asyncio
from collections import OrderedDict
from dataclasses import dataclass, field
import logging
import os
import re
import sys
import time
from urllib.parse import urlsplit
from uuid import uuid4

import httpx

from .search_page import image_count, render_search_page

LOGGER = logging.getLogger(__name__)
EXA_SEARCH_URL = "https://api.exa.ai/search"
EXA_ANSWER_URL = "https://api.exa.ai/answer"
SEARCH_LLM_URL = "http://127.0.0.1:8091"
RESULT_COUNT = 5
HIGHLIGHT_CHARS = 500
IMAGE_LINKS_PER_PAGE = 6
ANSWER_CHARS = 300
# The answer usually takes about 1 s; past this the windows open without it.
ANSWER_TIMEOUT_SECS = 5
KEPT_RESULTS = 20
REPEAT_WINDOW_SECS = 600
RESEND_AFTER_SECS = 180
DEFAULT_MAX_PER_HOUR = 30
DECIDE_TIMEOUT_SECS = 30
# Only the last turns, shortened, go to the decision: a longer prompt slowed it from 3 s to 7 s on CPU.
HISTORY_TURNS = 2
HISTORY_CHARS = 40
UTTERANCE_CHARS = 200
# PICO opens at most this many source pages, scrolled to the passage, plus one image page.
PAGE_WINDOWS = 2
FRAGMENTS_PER_PAGE = 6
FRAGMENT_CHARS = 80
MIN_FRAGMENT_CHARS = 12
MIN_GALLERY_IMAGES = 2
UNRENDERABLE_PAGES = re.compile(r"\.pdf(\?|#|$)|//(www\.|m\.)?(youtube\.com|youtu\.be)/", re.IGNORECASE)
# Exa joins separate excerpts with "...", so that splits fragments as well as sentence ends do.
SENTENCE_END = re.compile(r"\s*(?:\.{3}|…)\s*|(?<=[。！？!?])|(?<=\.)\s+")
CITATION_MARKS = re.compile(r"\s*\[\d+\]")
# The model sometimes answers 検索 for a request to see something; these words still ask for the image page.
VISUAL_WORDS = re.compile(r"写真|画像|図解|図表|図鑑|図で|グラフ|地図|イラスト|見た目|外観|景色")
WARM_UP_WAIT_SECS = 180

DECIDE_INSTRUCTION = (
    "あなたは相談相手の裏で Web 検索を担当する。利用者の最新の発言を読み、調べると役立つなら検索語を作る。"
    "積極的に検索する。事実、固有名詞、人物、作品、製品、店や場所、ニュースや最新の情報、数字、価格、日付、"
    "手順ややり方、比較、意味や定義、画像や図で見ると分かること、が少しでも含まれていれば調べる。"
    "挨拶、相づち、気持ちだけの発言、本人の予定や作業の報告だけ、相談の終わりの言葉なら調べない。"
    "検索語は検索エンジンに入れる日本語の短い語句（2〜5語）。発言の言い換えではなく、調べる対象を書く。"
    "発言にない年や日付は入れない。"
    "出力は1行だけ。調べないなら「なし」。調べるなら「検索：検索語」。"
    "写真・図・グラフ・地図など見た目で分かることが役立つなら「画像：検索語」。"
)
# A one-line answer instead of JSON: about 8 generated tokens instead of 30 (2.7 s instead of 5.6 s on CPU).
DECISION_GRAMMAR = 'root ::= "なし" | ("検索" | "画像") "：" [^\\n：]{1,40}'
# Sent to Exa with the query. It holds no user data.
ANSWER_PROMPT = "日本語で、です・ます調の2〜3文で答える。見出し・箇条書き・記号は使わない。"
FAILURE_REASONS = {"no_key", "key_rejected", "quota", "network", "no_results", "error"}
MARKDOWN_IMAGE = re.compile(r"!\[[^\]]*\]\([^)]*\)")
MARKDOWN_LINK = re.compile(r"\[([^\]]*)\]\([^)]*\)")
MARKDOWN_MARKS = re.compile(r"(?:^|\s)#{1,6}(?=\s)|-{3,}|\|")
MARKDOWN_EMPHASIS = re.compile(r"\*\*|__|`")


def exa_api_key() -> str | None:
    """Return the key from the process or, on Windows, the user environment (set without restarting)."""
    key = os.environ.get("EXA_API_KEY", "").strip()
    if key:
        return key
    if sys.platform != "win32":
        return None
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as registry:
            value, _ = winreg.QueryValueEx(registry, "EXA_API_KEY")
    except OSError:
        return None
    return str(value).strip() or None


def is_web_search_enabled() -> bool:
    return os.getenv("INSPIRE_WEB_SEARCH", "on").strip().lower() != "off"


def max_searches_per_hour() -> int:
    value = os.getenv("INSPIRE_SEARCH_MAX_PER_HOUR", "").strip()
    if not value:
        return DEFAULT_MAX_PER_HOUR
    try:
        number = int(value)
    except ValueError:
        raise ValueError("INSPIRE_SEARCH_MAX_PER_HOUR must be an integer.") from None
    if number < 0:
        raise ValueError("INSPIRE_SEARCH_MAX_PER_HOUR must not be negative.")
    return number


class SearchFailure(Exception):
    def __init__(self, reason: str):
        super().__init__(reason)
        self.reason = reason if reason in FAILURE_REASONS else "error"


@dataclass(frozen=True)
class Decision:
    query: str
    images: bool


@dataclass(frozen=True)
class Page:
    """A source page PICO opens live, with sentences to find, mark and scroll to."""
    title: str
    url: str
    fragments: tuple[str, ...]


@dataclass(frozen=True)
class Source:
    title: str
    url: str
    highlights: tuple[str, ...] = ()
    image: str | None = None
    favicon: str | None = None
    images: tuple[tuple[str, str], ...] = ()
    published: str | None = None


def is_web_url(value) -> bool:
    return isinstance(value, str) and value.startswith(("https://", "http://")) and len(value) <= 2048


def is_image_url(value) -> bool:
    # The search page only loads https images (its CSP), so http images would show as empty tiles.
    return is_web_url(value) and value.startswith("https://")


def clean_highlight(text: str) -> str:
    """Drop the Markdown that Exa keeps from tables and headings, so excerpts read as plain text."""
    text = MARKDOWN_EMPHASIS.sub("", MARKDOWN_LINK.sub(r"\1", MARKDOWN_IMAGE.sub(" ", text)))
    return " ".join(MARKDOWN_MARKS.sub(" ", text).split())


def passage_fragments(highlights) -> tuple[str, ...]:
    """Split Exa's excerpts into short sentences that PICO can look for in the live page."""
    fragments = []
    for text in highlights:
        for piece in SENTENCE_END.split(text.replace("\\", "")):
            piece = piece.strip()
            if len("".join(piece.split())) < MIN_FRAGMENT_CHARS:
                continue
            fragments.append(piece[:FRAGMENT_CHARS])
            if len(fragments) == FRAGMENTS_PER_PAGE:
                return tuple(fragments)
    return tuple(fragments)


def site_key(url: str) -> str:
    host = (urlsplit(url).hostname or url).lower()
    return host.removeprefix("www.").removeprefix("m.")


def pick_pages(sources: list[Source]) -> list[Page]:
    """The top sources from different sites that WebView can show and that have an excerpt to find."""
    pages, sites = [], set()
    for source in sources:
        fragments = passage_fragments(source.highlights)
        site = site_key(source.url)
        if not fragments or site in sites or UNRENDERABLE_PAGES.search(source.url):
            continue
        sites.add(site)
        pages.append(Page(source.title, source.url, fragments))
        if len(pages) == PAGE_WINDOWS:
            break
    return pages


def parse_sources(payload: dict) -> list[Source]:
    sources = []
    for item in payload.get("results") or []:
        if not isinstance(item, dict) or not is_web_url(item.get("url")):
            continue
        highlights = tuple(
            cleaned for text in item.get("highlights") or []
            if isinstance(text, str) and (cleaned := clean_highlight(text))
        )
        images = []
        extras = item.get("extras") or {}
        for entry in extras.get("richImageLinks") or []:
            if isinstance(entry, dict) and is_image_url(entry.get("url")):
                alt = entry.get("alt") if isinstance(entry.get("alt"), str) else ""
                images.append((entry["url"], alt.strip()[:200]))
        for url in extras.get("imageLinks") or []:
            if is_image_url(url):
                images.append((url, ""))
        title = item.get("title") if isinstance(item.get("title"), str) else ""
        published = item.get("publishedDate") if isinstance(item.get("publishedDate"), str) else None
        sources.append(Source(
            title=title.strip()[:200] or item["url"], url=item["url"], highlights=highlights,
            image=item.get("image") if is_image_url(item.get("image")) else None,
            favicon=item.get("favicon") if is_image_url(item.get("favicon")) else None,
            images=tuple(images), published=published[:10] if published else None,
        ))
    return sources


class Exa:
    def __init__(self, transport: httpx.AsyncBaseTransport | None = None, key_source=exa_api_key):
        self.key_source = key_source
        self.http = httpx.AsyncClient(timeout=30, transport=transport)

    @property
    def has_key(self) -> bool:
        return self.key_source() is not None

    async def search(self, query: str) -> list[Source]:
        key = self.key_source()
        if key is None:
            raise SearchFailure("no_key")
        contents = {
            "highlights": {"maxCharacters": HIGHLIGHT_CHARS},
            # Exa leaves richImageLinks empty unless imageLinks is requested as well.
            "extras": {"imageLinks": IMAGE_LINKS_PER_PAGE, "richImageLinks": IMAGE_LINKS_PER_PAGE},
        }
        try:
            response = await self._post(key, query, contents)
            if response.status_code == 400:
                # Retry once without the image option in case the plan or API version rejects it.
                response = await self._post(key, query, {"highlights": contents["highlights"]})
        except httpx.HTTPError:
            raise SearchFailure("network") from None
        if response.status_code in (401, 403):
            raise SearchFailure("key_rejected")
        if response.status_code in (402, 429):
            raise SearchFailure("quota")
        if not response.is_success:
            raise SearchFailure("error")
        try:
            sources = parse_sources(response.json())
        except ValueError:
            raise SearchFailure("error") from None
        if not sources:
            raise SearchFailure("no_results")
        return sources

    async def answer(self, query: str) -> str:
        """Exa's short answer for the query, or an empty string. The results still show without it."""
        key = self.key_source()
        if key is None:
            return ""
        try:
            response = await self.http.post(
                EXA_ANSWER_URL, headers={"x-api-key": key}, timeout=ANSWER_TIMEOUT_SECS,
                json={"query": query, "systemPrompt": ANSWER_PROMPT, "userLocation": "JP"},
            )
            answer = response.json().get("answer") if response.is_success else None
        except (httpx.HTTPError, ValueError, AttributeError):
            return ""
        if not isinstance(answer, str):
            return ""
        # The answer shows without its sources list, so its [1] marks would point nowhere.
        return clean_highlight(CITATION_MARKS.sub("", answer))[:ANSWER_CHARS]

    async def _post(self, key: str, query: str, contents: dict) -> httpx.Response:
        return await self.http.post(EXA_SEARCH_URL, headers={"x-api-key": key}, json={
            "query": query, "type": "auto", "numResults": RESULT_COUNT, "userLocation": "JP",
            "contents": contents,
        })

    async def aclose(self):
        await self.http.aclose()


class SearchLlm:
    """The separate, larger llama-server that decides in the background whether and what to search."""

    def __init__(self, transport: httpx.AsyncBaseTransport | None = None, *, base_url: str = SEARCH_LLM_URL):
        self.http = httpx.AsyncClient(base_url=base_url, timeout=DECIDE_TIMEOUT_SECS, trust_env=False,
                                      transport=transport)

    async def is_ready(self) -> bool:
        try:
            response = await self.http.get("/health", timeout=2)
        except httpx.HTTPError:
            return False
        return response.is_success

    async def _chat(self, messages, *, max_tokens: int, timeout: float, **options) -> str:
        response = await self.http.post("/v1/chat/completions", timeout=timeout, json={
            "messages": messages, "max_tokens": max_tokens, "temperature": 0, "stream": False,
            "chat_template_kwargs": {"enable_thinking": False}, **options,
        })
        response.raise_for_status()
        choice = response.json()["choices"][0]
        return (choice.get("message") or {}).get("content") or ""

    async def decide(self, utterance: str, history: list[dict]) -> Decision | None:
        lines = [
            f"{'AI' if entry['role'] == 'assistant' else '利用者'}: {' '.join(entry['text'].split())[:HISTORY_CHARS]}"
            for entry in history[-HISTORY_TURNS:]
        ]
        lines.append(f"利用者（最新）: {' '.join(utterance.split())[:UTTERANCE_CHARS]}")
        text = await self._chat([
            {"role": "system", "content": DECIDE_INSTRUCTION},
            {"role": "user", "content": "\n".join(lines)},
        ], max_tokens=40, timeout=DECIDE_TIMEOUT_SECS, grammar=DECISION_GRAMMAR)
        kind, _, query = text.strip().partition("：")
        query = " ".join(query.split())[:40]
        if kind in ("検索", "画像") and query:
            return Decision(query, kind == "画像" or bool(VISUAL_WORDS.search(f"{query} {utterance}")))
        return None

    async def warm_up(self):
        """Read the fixed instruction once, so the first consult turn decides as fast as the rest."""
        for _ in range(WARM_UP_WAIT_SECS):
            if await self.is_ready():
                await self.decide("こんにちは", [])
                return
            await asyncio.sleep(1)

    async def aclose(self):
        await self.http.aclose()


@dataclass
class SearchRecord:
    search_id: str
    query: str
    answer: str
    sources: list[Source]
    html: str
    pages: list[Page]
    gallery: bool
    created: float = field(default_factory=time.monotonic)


class WebSearch:
    """Runs one search at a time behind the conversation and pushes results to /v1/search clients."""

    def __init__(self, exa: Exa, llm: SearchLlm, *, max_per_hour: int | None = None):
        self.exa = exa
        self.llm = llm
        self.max_per_hour = max_searches_per_hour() if max_per_hour is None else max_per_hour
        self.subscribers: set = set()
        self.pending: tuple[str, list[dict]] | None = None
        self.worker: asyncio.Task | None = None
        self.results: OrderedDict[str, SearchRecord] = OrderedDict()
        self.recent_queries: dict[str, str] = {}
        self.search_times: list[float] = []
        self.last_sent: tuple[str, float] | None = None
        self.warm_up_task: asyncio.Task | None = None

    @property
    def available(self) -> bool:
        return self.exa.has_key

    def consider(self, utterance: str, history: list[dict]):
        """Queue the latest consult turn. Older unprocessed turns are replaced, not stacked."""
        if not self.subscribers or not utterance.strip():
            return
        self.pending = (utterance, history)
        self._start_warm_up()
        if self.worker is None or self.worker.done():
            self.worker = asyncio.create_task(self._drain())

    async def _drain(self):
        while self.pending is not None:
            utterance, history = self.pending
            self.pending = None
            try:
                await self._run(utterance, history)
            except asyncio.CancelledError:
                raise
            except Exception:
                # Model and network errors can carry the query, so log only that it failed.
                LOGGER.warning("Web search step failed.")

    async def _run(self, utterance: str, history: list[dict]):
        if not self.available or not await self.llm.is_ready():
            return
        decision = await self.llm.decide(utterance, history)
        if decision is None:
            return
        query = decision.query
        repeated = self.recent_result(query)
        if repeated is not None:
            # A follow-up turn often yields the same query; do not push the page that was just shown.
            if self.last_sent is None or self.last_sent[0] != repeated.search_id \
                    or time.monotonic() - self.last_sent[1] > RESEND_AFTER_SECS:
                await self.send_result(repeated)
            return
        search_id = uuid4().hex[:12]
        if not self.take_quota():
            await self.broadcast({"type": "search_failed", "search_id": search_id, "query": query,
                                  "reason": "quota"})
            return
        await self.broadcast({"type": "search_started", "search_id": search_id, "query": query})
        # The results and the answer come from two Exa calls made at the same time (about 1.5 s).
        sources, answer = await asyncio.gather(
            self.exa.search(query), self.exa.answer(query), return_exceptions=True,
        )
        if isinstance(sources, BaseException):
            reason = sources.reason if isinstance(sources, SearchFailure) else "error"
            await self.broadcast({"type": "search_failed", "search_id": search_id, "query": query,
                                  "reason": reason})
            return
        answer = answer if isinstance(answer, str) else ""
        try:
            html = render_search_page(query, answer, sources)
            pages = pick_pages(sources)
            gallery = not pages or (decision.images and image_count(sources) >= MIN_GALLERY_IMAGES)
        except Exception:
            # PICO already shows "searching"; end it instead of leaving it on until it times out.
            LOGGER.warning("Web search page could not be built.")
            await self.broadcast({"type": "search_failed", "search_id": search_id, "query": query,
                                  "reason": "error"})
            return
        record = SearchRecord(search_id, query, answer, sources, html, pages, gallery)
        self.keep(record)
        await self.send_result(record)

    async def send_result(self, record: SearchRecord):
        self.last_sent = (record.search_id, time.monotonic())
        await self.broadcast(self.result_message(record))

    def take_quota(self) -> bool:
        now = time.monotonic()
        self.search_times = [moment for moment in self.search_times if now - moment < 3600]
        if len(self.search_times) >= self.max_per_hour:
            return False
        self.search_times.append(now)
        return True

    def recent_result(self, query: str) -> SearchRecord | None:
        search_id = self.recent_queries.get(query.casefold())
        record = self.results.get(search_id) if search_id else None
        if record is None or time.monotonic() - record.created > REPEAT_WINDOW_SECS:
            return None
        return record

    def keep(self, record: SearchRecord):
        self.results[record.search_id] = record
        self.recent_queries[record.query.casefold()] = record.search_id
        while len(self.results) > KEPT_RESULTS:
            _, dropped = self.results.popitem(last=False)
            if self.recent_queries.get(dropped.query.casefold()) == dropped.search_id:
                del self.recent_queries[dropped.query.casefold()]

    @staticmethod
    def result_message(record: SearchRecord) -> dict:
        return {
            "type": "search_result", "search_id": record.search_id, "query": record.query,
            "answer": record.answer, "html": record.html if record.gallery else "",
            "pages": [
                {"title": page.title, "url": page.url, "fragments": list(page.fragments)} for page in record.pages
            ],
            "sources": [{"title": source.title, "url": source.url} for source in record.sources],
        }

    async def broadcast(self, message: dict):
        for websocket in list(self.subscribers):
            try:
                await websocket.send_json(message)
            except Exception:
                self.subscribers.discard(websocket)

    async def serve(self, websocket):
        await websocket.accept()
        self.subscribers.add(websocket)
        self._start_warm_up()
        try:
            await websocket.send_json({"type": "search_status", "available": self.available})
            while True:
                frame = await websocket.receive()
                if frame["type"] == "websocket.disconnect":
                    break
        finally:
            self.subscribers.discard(websocket)

    def _start_warm_up(self):
        # Once, as soon as PICO is listening and a key is set (the key may be added after startup).
        if self.warm_up_task is None and self.available:
            self.warm_up_task = asyncio.create_task(self._warm_up())

    async def _warm_up(self):
        try:
            await self.llm.warm_up()
        except Exception:
            LOGGER.warning("Web search model warm-up failed.")

    async def aclose(self):
        for task in (self.worker, self.warm_up_task):
            if task is not None:
                task.cancel()
                await asyncio.gather(task, return_exceptions=True)
        await self.exa.aclose()
        await self.llm.aclose()
