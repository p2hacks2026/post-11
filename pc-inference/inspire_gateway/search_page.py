"""The web search image page shown in a PICO browser window (and kept for checking on the PC).

Figures and images come first, so the window opens on them; the answer and the sources follow.

Everything from the web is untrusted: text is escaped, only http(s) URLs become links or images,
and the page carries a CSP that forbids scripts.
"""
from html import escape
import re
from urllib.parse import urlsplit

MAX_IMAGES = 12
# 「図」「表」だけの語（図書館・意図・代表・発表など）は図表にしない。
FIGURE_WORDS = re.compile(
    r"グラフ|(?<![意合指])図(?!書)|(?<![代発公])表(?!紙)|チャート|推移|統計|chart|graph|diagram|figure|table|plot|map",
    re.IGNORECASE,
)
SKIPPED_IMAGES = re.compile(
    r"logo|icon|favicon|sprite|avatar|badge|button|banner|pixel|spacer|tracking|licen[cs]e|cc-zero|cc-by"
    r"|\.svg(\?|$)|\.gif(\?|$)",
    re.IGNORECASE,
)
STYLE = """
:root { color-scheme: light; }
body { margin: 0; padding: 20px 22px 40px; font-family: system-ui, "Noto Sans JP", sans-serif;
  background: #f6f7f9; color: #1d2433; font-size: 17px; line-height: 1.6; }
header { font-size: 14px; color: #5b6475; margin-bottom: -4px; white-space: nowrap; overflow: hidden;
  text-overflow: ellipsis; }
header b { color: #1d2433; }
.answer { background: #fff; border-radius: 14px; padding: 14px 16px; margin: 18px 0 0;
  box-shadow: 0 1px 3px rgba(0,0,0,.08); }
h2 { font-size: 15px; color: #5b6475; margin: 18px 0 10px; }
a { color: inherit; text-decoration: none; }
.source { display: block; background: #fff; border-radius: 12px; padding: 12px 14px; margin-bottom: 10px;
  box-shadow: 0 1px 3px rgba(0,0,0,.08); }
.source .site { display: flex; align-items: center; gap: 8px; font-size: 13px; color: #5b6475; }
.source .site img { width: 16px; height: 16px; border-radius: 3px; }
.source .title { font-weight: 600; margin: 4px 0; color: #1a56c4; }
.source .snippet { font-size: 14px; color: #3c4455; display: -webkit-box; -webkit-line-clamp: 3;
  -webkit-box-orient: vertical; overflow: hidden; }
.grid { display: grid; grid-template-columns: repeat(2, 1fr); gap: 10px; }
.grid a { display: block; background: #fff; border-radius: 10px; overflow: hidden;
  box-shadow: 0 1px 3px rgba(0,0,0,.08); }
.grid img { width: 100%; height: 170px; object-fit: contain; background: #eef0f3; display: block; }
.grid span { display: block; font-size: 12px; color: #5b6475; padding: 4px 8px; white-space: nowrap;
  overflow: hidden; text-overflow: ellipsis; }
"""


def _site(url: str) -> str:
    return urlsplit(url).hostname or url


def _url(value: str) -> str:
    return escape(value, quote=True)


def _figures_and_images(sources) -> tuple[list, list]:
    seen = set()
    figures, images = [], []
    columns = [([(source.image, source.title)] if source.image else []) + list(source.images) for source in sources]
    # Take one image per site in turn, so the gallery is not filled by the first page alone.
    for depth in range(max((len(column) for column in columns), default=0)):
        for source, column in zip(sources, columns):
            if depth >= len(column):
                continue
            url, alt = column[depth]
            if url in seen or SKIPPED_IMAGES.search(url) or SKIPPED_IMAGES.search(alt or ""):
                continue
            seen.add(url)
            entry = (url, alt or source.title, source.url)
            (figures if FIGURE_WORDS.search(alt or "") else images).append(entry)
    return figures, images


def image_count(sources) -> int:
    figures, images = _figures_and_images(sources)
    return min(MAX_IMAGES, len(figures) + len(images))


def _gallery(heading: str, entries) -> str:
    if not entries:
        return ""
    cells = "".join(
        f'<a href="{_url(url)}"><img src="{_url(url)}" alt="" loading="lazy" '
        f'referrerpolicy="no-referrer"><span>{escape(alt or _site(page))}</span></a>'
        for url, alt, page in entries
    )
    return f"<h2>{escape(heading)}</h2><div class=\"grid\">{cells}</div>"


def render_search_page(query: str, answer: str, sources) -> str:
    cards = []
    for number, source in enumerate(sources, start=1):
        favicon = (
            f'<img src="{_url(source.favicon)}" alt="" referrerpolicy="no-referrer">' if source.favicon else ""
        )
        date = f" ・ {escape(source.published)}" if source.published else ""
        snippet = escape(" ".join(source.highlights)[:240])
        cards.append(
            f'<a class="source" href="{_url(source.url)}"><div class="site">{favicon}'
            f"[{number}] {escape(_site(source.url))}{date}</div>"
            f'<div class="title">{escape(source.title)}</div><div class="snippet">{snippet}</div></a>'
        )
    figures, images = _figures_and_images(sources)
    budget = MAX_IMAGES
    figures = figures[:budget]
    images = images[:max(0, budget - len(figures))]
    answer_html = (
        f'<div class="answer">{escape(answer)}</div>' if answer
        else '<div class="answer">要約を作れませんでした。下の出典を開いて確かめてください。</div>'
    )
    return (
        "<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\">"
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
        "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src https:; "
        "style-src 'unsafe-inline'\">"
        f"<title>{escape(query)} - Web 検索</title><style>{STYLE}</style></head><body>"
        f"<header>Web 検索：<b>{escape(query)}</b></header>"
        f"{_gallery('図表', figures)}{_gallery('画像', images)}{answer_html}"
        f"<h2>出典</h2>{''.join(cards)}</body></html>"
    )
