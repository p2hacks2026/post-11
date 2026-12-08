"""Intent rules and the bounded prompt/reply contract."""
import re
import unicodedata

from .protocol import Context

FALLBACK = "いま、どのあたりで手が止まってる？"
SYSTEM = (
    "相談相手として、次に考える手がかりの短い問いか具体的な提案を日本語の1文（30字程）で返してください。"
    "言い換えや説明で終わらず答えは決めつけず、情報が薄ければ1つ聞き返します。"
)
MAX_PROMPT_CHARS = 250
MAX_UTTERANCE_CHARS = 100
MIN_PREV_USER_CHARS = 8
MIN_WORK_CHARS = 8
THANKS = r"(?:ありがとうございます|ありがとう)"
END_PHRASES = {
    "解決した", "解決しました", "もう大丈夫", "もう大丈夫です",
    "一旦自分で考えたい", "自分で考えてみる", "特に困ってない",
    "特に困ってないです", "今は困っていません", "大丈夫です",
    "もういいよ",
}
FILLER = r"(?:え[ーえ]+|えっと|う[ーう]*ん|あの[ー]*|その[ー]*)"
CONTINUATIONS = ("けど", "が", "で", "て", "から", "し", "とか", "えっと", "あの", "、", ",")
END_DECORATION = re.compile(rf"^(?:{FILLER}|{THANKS})+|(?:{THANKS})+$")
SENTENCE_END = re.compile(r"[。？！?!]")


def classify(transcript: str) -> str:
    normalized = unicodedata.normalize("NFKC", transcript)
    compact = re.sub(r"[\s、,。.!！…]+", "", normalized)
    if not compact or re.fullmatch(f"(?:{FILLER})+", compact):
        return "empty"
    candidate = END_DECORATION.sub("", compact) or compact
    return "end" if candidate in END_PHRASES else "continue"


def trails_off(transcript: str) -> bool:
    return transcript.rstrip(" \t\r\n。.!！…").endswith(CONTINUATIONS)


def _speaker(role: str) -> str:
    return "本人：" if role == "user" else "あなた："


def _fit_tail(prefix: str, text: str, budget: int) -> str | None:
    max_chars = budget - len(prefix) - 1
    if max_chars <= 0:
        return None
    return prefix + text[-max_chars:]


def _fit_head(prefix: str, text: str, budget: int) -> str | None:
    max_chars = budget - len(prefix) - 1
    if max_chars <= 0:
        return None
    return prefix + text[:max_chars]


def _reserve(prefix: str, text: str, min_chars: int) -> int:
    return len(prefix) + min(len(text), min_chars) + 1


def make_prompt(context: Context) -> list[dict[str, str]]:
    utterance = "本人：" + context.utterance[-MAX_UTTERANCE_CHARS:]
    remaining = MAX_PROMPT_CHARS - len(SYSTEM) - len(utterance)

    entries = [entry for entry in reversed(context.history) if entry.text]
    work_reserve = _reserve("作業：", context.work_context, MIN_WORK_CHARS) if context.work_context else 0

    recent = []
    if entries:
        e0 = entries[0]
        e1_reserve = 0
        if len(entries) > 1:
            e1 = entries[1]
            e1_reserve = _reserve(_speaker(e1.role), e1.text, MIN_PREV_USER_CHARS)
        line = _fit_tail(_speaker(e0.role), e0.text, remaining - work_reserve - e1_reserve)
        if line is not None:
            recent.append(line)
            remaining -= len(line) + 1
    if len(entries) > 1:
        e1 = entries[1]
        line = _fit_tail(_speaker(e1.role), e1.text, remaining - work_reserve)
        if line is not None:
            recent.append(line)
            remaining -= len(line) + 1

    lines = []
    if context.work_context:
        work = _fit_head("作業：", context.work_context, remaining)
        if work is not None:
            lines.append(work)
            remaining -= len(work) + 1

    for entry in entries[2:]:
        line = _fit_tail(_speaker(entry.role), entry.text, remaining)
        if line is None:
            break
        recent.append(line)
        remaining -= len(line) + 1

    user_text = "\n".join([*lines, *reversed(recent), utterance])
    return [{"role": "system", "content": SYSTEM}, {"role": "user", "content": user_text}]


def validate_reply(output: str) -> tuple[str, bool]:
    first_line = re.split(r"[\r\n]", output, maxsplit=1)[0].strip()
    sentence_end = SENTENCE_END.search(first_line)
    if sentence_end:
        first_line = first_line[:sentence_end.end()]
    if 2 <= len(first_line) <= 200:
        return first_line, False
    return FALLBACK, True
