"""Intent rules and the bounded prompt/reply contract."""
from collections.abc import Iterator
import re
import unicodedata

from .protocol import Context

FALLBACK = "うん、もう少し聞かせて？"
SYSTEM = (
    "あなたは、作業中の人のそばにいる気さくな話し相手です。友だちのようなやわらかい日本語で、短く1〜2文で返します。"
    "聞かれたことには、自分の考えで素直に答えます。知らないことや確かめられないことは、分からないと言います。"
    "相手が迷ったり困ったりしているときは、相手が自分で考えを進められるように、ひとつだけ聞き返します。"
    "答えを押しつけません。相手の話に出てきたことを手がかりにして、話を勝手に広げません。"
    "何の話か分からないときは、そのことを聞きます。説教や注意はしません。"
    "相手のふりをしたり、相手の言葉をそのままくり返したりしません。"
)
SHOTS = (
    ("犬と猫だったらどっちが好き？", "猫かな。気まぐれなところがかわいいから。"),
    ("わっ、びっくりした", "どうしたの？何かあった？"),
    ("おお、動いた！", "やったね！どこを直したら動いたの？"),
    ("企画書の書き出しで手が止まってる", "読む人に一番伝えたいことって、ひと言で言うと何？"),
    ("候補が2つあって決められない", "どんな候補なの？聞かせて。"),
    ("今日はもう疲れたなあ", "ずっと集中してたもんね。少し休憩しない？"),
)
FIXED_MESSAGE_COUNT = 1 + 2 * len(SHOTS)
MAX_PROMPT_CHARS = 600
MAX_UTTERANCE_CHARS = 100
MAX_WORK_CONTEXT_CHARS = 200
MAX_REPLY_CHARS = 80
END_PHRASES = {
    "解決した", "解決しました", "もう大丈夫", "もう大丈夫です",
    "一旦自分で考えたい", "自分で考えてみる", "特に困ってない",
    "特に困ってないです", "今は困っていません", "大丈夫です",
    "もういいよ", "助かった", "助かりました", "やってみる", "やってみます",
    "試してみる", "試してみます", "考えてみる", "考えてみます",
    "そうしてみる", "そうしてみます", "じゃあね", "じゃあな", "またね", "また明日",
    "また今度", "また後で", "またあとで", "終わり", "おわり",
    "終わりにする", "終わりにします", "終わります", "もういいや", "もういいです",
    "もうだいじょうぶ", "もうだいじょうぶです",
    "お疲れ様", "お疲れ様でした", "おつかれさま", "おつかれさまでした",
}
# The prolongation mark is removed before matching these markers.
FILLER = r"(?:えっと|え+|う+ん|あの|その)"
CLOSING_CUES = (
    r"(?:それじゃあ?|じゃあ?|よし|では|オッケ|ok|"
    r"わかりました|分かりました|わかった|分かった|了解|なるほど|なんとか|何とか)"
)
THANKS = (
    r"(?:どうもありがとうございました|どうもありがとうございます|どうもありがとう|"
    r"ありがとうございました|ありがとうございます|いつもありがとう|本当にありがとう|"
    r"ほんとにありがとう|ありがとう|ありがと)"
)
END_PREFIX = re.compile(rf"(?:{FILLER}|{CLOSING_CUES}|(?P<thanks>{THANKS}))")
TRAILING_THANKS = re.compile(rf"{THANKS}$")
QUESTION_ENDINGS = ("よね", "よな", "かな", "か")
FINAL_PARTICLES = "よねわ"
END_IGNORED_MARKS = "〜~ー"
CONTINUATIONS = ("けど", "が", "で", "て", "から", "し", "とか", "えっと", "あの", "、", ",")
SPEAKER_LABELS = {"相手", "あなた", "AI", "アシスタント", "本人", "ユーザー", "相談相手"}
SENTENCE_END = re.compile(r"[。？！?!]+")
LINE_BREAK = re.compile(r"\r\n|[\n\r\v\f\x1c-\x1e\x85\u2028\u2029]")


def _text_characters(text: str) -> Iterator[str]:
    return (
        char for char in text
        if not char.isspace() and unicodedata.category(char)[0] not in "PSC"
    )


def classify(transcript: str) -> str:
    if not any(_text_characters(transcript)):
        return "empty"
    normalized = unicodedata.normalize("NFKC", transcript).casefold()
    if "?" in normalized:
        return "continue"
    candidate = "".join(
        char for char in normalized
        if not char.isspace() and char not in END_IGNORED_MARKS
        and unicodedata.category(char)[0] not in "PS"
    )

    return _classify_end_phrase(candidate)


def _classify_end_phrase(candidate: str) -> str:
    removed_thanks = False
    candidate = candidate.rstrip("っ")
    while candidate:
        if candidate.endswith(QUESTION_ENDINGS):
            return "continue"
        # Some phrases contain a closing cue or end in a particle themselves.
        if candidate in END_PHRASES:
            return "end"
        trailing_thanks = TRAILING_THANKS.search(candidate)
        if trailing_thanks:
            removed_thanks = True
            candidate = candidate[:trailing_thanks.start()].rstrip("っ")
            continue
        prefix = END_PREFIX.match(candidate)
        if prefix:
            removed_thanks = removed_thanks or prefix.group("thanks") is not None
            candidate = candidate[prefix.end():]
            continue
        if candidate[-1] in FINAL_PARTICLES:
            candidate = candidate[:-1]
            continue
        return "continue"
    return "end" if removed_thanks else "continue"


def trails_off(transcript: str) -> bool:
    return transcript.rstrip(" \t\r\n。.!！…").endswith(CONTINUATIONS)


def fixed_messages() -> list[dict[str, str]]:
    messages = [{"role": "system", "content": SYSTEM}]
    for user, assistant in SHOTS:
        messages.extend([
            {"role": "user", "content": user},
            {"role": "assistant", "content": assistant},
        ])
    return messages


def make_prompt(context: Context, work_summary: str = "") -> list[dict[str, str]]:
    utterance = context.utterance[-MAX_UTTERANCE_CHARS:]
    if context.work_context:
        work = LINE_BREAK.sub(" ", context.work_context)[:MAX_WORK_CONTEXT_CHARS]
        utterance = f"（いまの作業：{work}）\n{utterance}"
    summary_messages = [{"role": "user", "content": work_summary}] if work_summary else []
    remaining = MAX_PROMPT_CHARS - len(utterance)
    history_messages = []
    for entry in reversed(context.history):
        if remaining <= 0:
            break
        if entry.text:
            content = entry.text[-remaining:]
            history_messages.append({"role": entry.role, "content": content})
            remaining -= len(content)
    return [*fixed_messages(), *summary_messages, *reversed(history_messages),
            {"role": "user", "content": utterance}]


def _strip_speaker_labels(line: str) -> str:
    reply_start = 0
    for index, char in enumerate(line):
        if unicodedata.normalize("NFKC", char) != ":":
            continue
        label = unicodedata.normalize("NFKC", line[reply_start:index]).strip()
        if label not in SPEAKER_LABELS:
            break
        reply_start = index + 1
    return line[reply_start:].lstrip()


def validate_reply(output: str, utterance: str, finish_reason: str) -> tuple[str, bool]:
    reply, reason = validate_reply_with_reason(output, utterance, finish_reason)
    return reply, reason is not None


def validate_reply_with_reason(
    output: str, utterance: str, finish_reason: str,
) -> tuple[str, str | None]:
    first_line = LINE_BREAK.split(output, maxsplit=1)[0].strip()
    reply = _strip_speaker_labels(first_line)
    sentence_ends = [match.end() for match in SENTENCE_END.finditer(reply)]
    if len(sentence_ends) >= 2:
        reply = reply[:sentence_ends[1]]
    if len(reply) > MAX_REPLY_CHARS or finish_reason == "length":
        last_end = max((end for end in sentence_ends if end <= MAX_REPLY_CHARS), default=0)
        if not last_end:
            return FALLBACK, "truncated" if finish_reason == "length" else "too_long"
        reply = reply[:last_end]
    if len(reply) < 2:
        return FALLBACK, "too_short"
    reply_text = "".join(_text_characters(reply))
    if not reply_text:
        return FALLBACK, "no_text"
    if reply_text == "".join(_text_characters(utterance)):
        return FALLBACK, "echo"
    return reply, None
