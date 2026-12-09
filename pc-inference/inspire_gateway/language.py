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
    "また今度", "また後で", "またあとで", "もういいや", "もういいです",
    "もうだいじょうぶ", "もうだいじょうぶです",
    "今日はこれで", "じゃあこれで", "それではこれで", "ではこれで",
    "今日はこの辺で", "じゃあこの辺で", "それではこの辺で",
    "この辺にしよう", "この辺にしましょう", "この辺にしておきます", "今日はこの辺にしておきます",
}
END_GREETINGS = (
    "バイバイ", "ばいばい", "さようなら", "さよなら", "サヨナラ",
    "おやすみ", "おやすみなさい", "お休みなさい", "失礼しました",
    "お疲れ様", "お疲れ様でした", "お疲れさま", "お疲れさまでした",
    "おつかれさま", "おつかれさまでした",
    "bye", "byebye", "goodbye", "グッバイ",
)
END_POLITE_FAREWELLS = ("失礼します", "失礼いたします")
END_NOUNS = ("終了", "終わり", "おわり", "終り", "おしまい", "お終い")
END_NOUN_PREFIXES = (
    "", "相談", "会話", "相談は", "会話は", "今日は", "今日はもう", "今日はこれで", "今回は",
)
END_NOUN_REQUEST_SUFFIXES = (
    "にしよう", "にしよ", "にしましょう", "にして", "にしてください",
    "でお願い", "でお願いします",
)
END_NOUN_DECLARATION_PREFIXES = ("今日は", "今日はもう", "これで", "相談は", "会話は")
END_NOUN_DECLARATION_SUFFIXES = ("にする", "にします", "にしたい")
CONSULTATION_OBJECT_PREFIXES = ("相談を", "会話を")
END_DECLARATION_PREFIXES = (*CONSULTATION_OBJECT_PREFIXES, "これで", "今日は", "今日はこれで")
END_SURU_REQUEST_PREFIXES = ("", *END_DECLARATION_PREFIXES, "相談", "会話", "相談は", "会話は")
END_SURU_REQUEST_SUFFIXES = (
    "して", "してください", "しよう", "しよ", "しましょう", "お願い", "お願いします",
)
END_SURU_DECLARATION_SUFFIXES = ("する", "します")
END_VERB_REQUESTS = ("終わろう", "終わろ", "終わりましょう", "終わってください")
END_VERBS_REQUIRING_OBJECT = ("終わる", "終わって", "終わりたい", "終了したい")
CLOSE_VERB_REQUESTS = ("閉じて", "閉じてください", "閉じよう", "閉じよ", "閉じましょう")
CLOSE_VERBS_REQUIRING_OBJECT = ("閉じる", "閉じます")
END_HERE_REQUEST_SUFFIXES = ("にしよう", "にしよ", "にしましょう", "にして")
END_ABOVE_PREFIXES = ("相談は", "話は", "今日は", "今回は")
END_FOREIGN_STANDALONE = ("finish", "フィニッシュ")
END_FOREIGN_REQUIRING_CONTEXT = ("finished", "end", "quit", "exit", "close", "エンド", "クローズ")

# Each row gives the allowed prefixes, centers, and suffixes of one form.
type EndCommandForm = tuple[tuple[str, ...], tuple[str, ...], tuple[str, ...]]
END_COMMAND_FORMS: tuple[EndCommandForm, ...] = (
    (("",), END_GREETINGS, ("",)),
    (("今日はこれで", "お先に"), END_POLITE_FAREWELLS, ("",)),
    ((*END_NOUN_PREFIXES, "これで", "もう"), END_NOUNS, END_NOUN_REQUEST_SUFFIXES),
    (END_NOUN_DECLARATION_PREFIXES, END_NOUNS, END_NOUN_DECLARATION_SUFFIXES),
    (END_SURU_REQUEST_PREFIXES, ("終了",), END_SURU_REQUEST_SUFFIXES),
    (END_DECLARATION_PREFIXES, ("終了",), END_SURU_DECLARATION_SUFFIXES),
    (("", "今日は", "これで", "相談を"), END_VERB_REQUESTS, ("",)),
    (END_DECLARATION_PREFIXES, ("終わります",), ("",)),
    (CONSULTATION_OBJECT_PREFIXES, END_VERBS_REQUIRING_OBJECT, ("",)),
    (("", *CONSULTATION_OBJECT_PREFIXES), CLOSE_VERB_REQUESTS, ("",)),
    (CONSULTATION_OBJECT_PREFIXES, CLOSE_VERBS_REQUIRING_OBJECT, ("",)),
    (("今日は",), ("ここまで",), ("", "で", "です", *END_HERE_REQUEST_SUFFIXES, "にする", "にします")),
    (("",), ("ここまで",), (*END_HERE_REQUEST_SUFFIXES, "にしてください")),
    (END_ABOVE_PREFIXES, ("以上",), ("", "です")),
    (("",), (*END_FOREIGN_STANDALONE, *END_FOREIGN_REQUIRING_CONTEXT), ("please", "プリーズ")),
    (("",), END_FOREIGN_STANDALONE, ("",)),
)
END_COMMAND_FORMS_AFTER_CUE_OR_THANKS: tuple[EndCommandForm, ...] = (
    (("これで",), END_NOUNS, ("",)),
    ((*END_NOUN_PREFIXES, "これで"), END_NOUNS, ("で", "です", *END_NOUN_DECLARATION_SUFFIXES)),
    (("",), END_POLITE_FAREWELLS, ("",)),
    (("",), END_FOREIGN_REQUIRING_CONTEXT, ("",)),
    (("",), ("終了",), END_SURU_DECLARATION_SUFFIXES),
    (("",), ("終わります",), ("",)),
)
END_COMMAND_FORMS_AFTER_THANKS: tuple[EndCommandForm, ...] = (
    (("",), ("以上",), ("", "です")),
)
# The prolongation mark is removed before matching these markers.
FILLER = (
    r"(?:えっと|え+|う+ん|あの|その|はい|この辺で|オッケ|ok|"
    r"わかりました|分かりました|わかった|分かった|了解|なるほど|なんとか|何とか)"
)
CLOSING_CUES = r"(?:それでは|それじゃあ?|じゃあ?|よし|では|ほな)"
THANKS = (
    r"(?:今日は)?(?:どうもありがとうございました|どうもありがとうございます|どうもありがとう|"
    r"ありがとうございました|ありがとうございます|いつもありがとう|本当にありがとう|"
    r"ほんとにありがとう|ありがとう|ありがと)"
)
END_PREFIX = re.compile(
    rf"(?:{FILLER}|(?P<soon>そろそろ)|(?P<cue>{CLOSING_CUES})|(?P<thanks>{THANKS}))"
)
TRAILING_THANKS = re.compile(rf"{THANKS}$")
QUESTION_ENDINGS = ("よね", "よな", "かな", "か")
FINAL_PARTICLES = "よねわ"
END_IGNORED_MARKS = "〜~ー"
CONTINUATIONS = ("けど", "が", "で", "て", "から", "し", "とか", "えっと", "あの", "、", ",")
SPEAKER_LABELS = {"相手", "あなた", "AI", "アシスタント", "本人", "ユーザー", "相談相手"}
SENTENCE_END = re.compile(r"[。？！?!]+")
LINE_BREAK = re.compile(r"\r\n|[\n\r\v\f\x1c-\x1e\x85\u2028\u2029]")


def _end_command_alternatives(phrases: tuple[str, ...]) -> str:
    ignored_marks = str.maketrans("", "", END_IGNORED_MARKS)
    alternatives = "|".join(re.escape(phrase.translate(ignored_marks)) for phrase in phrases)
    return f"(?:{alternatives})"


def _compile_end_commands(forms: tuple[EndCommandForm, ...]) -> re.Pattern[str]:
    alternatives = (
        "".join(_end_command_alternatives(phrases) for phrases in form)
        for form in forms
    )
    return re.compile("|".join(alternatives))


END_COMMAND = _compile_end_commands(END_COMMAND_FORMS)
END_NOUN_COMMAND = _compile_end_commands(((END_NOUN_PREFIXES, END_NOUNS, ("",)),))
END_COMMAND_AFTER_CUE_OR_THANKS = _compile_end_commands(END_COMMAND_FORMS_AFTER_CUE_OR_THANKS)
END_COMMAND_AFTER_THANKS = _compile_end_commands(END_COMMAND_FORMS_AFTER_THANKS)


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
    removed_cue = False
    removed_soon = False
    candidate = candidate.rstrip("っ")
    while candidate:
        if candidate.endswith(QUESTION_ENDINGS):
            return "continue"
        # Some phrases contain a closing cue or end in a particle themselves.
        if candidate in END_PHRASES or END_COMMAND.fullmatch(candidate):
            return "end"
        has_closing_context = removed_cue or removed_thanks
        # そろそろ alone expresses timing, so it cannot turn a bare noun into a closing.
        if (has_closing_context or not removed_soon) and END_NOUN_COMMAND.fullmatch(candidate):
            return "end"
        if has_closing_context and END_COMMAND_AFTER_CUE_OR_THANKS.fullmatch(candidate):
            return "end"
        if removed_thanks and END_COMMAND_AFTER_THANKS.fullmatch(candidate):
            return "end"
        trailing_thanks = TRAILING_THANKS.search(candidate)
        if trailing_thanks:
            removed_thanks = True
            candidate = candidate[:trailing_thanks.start()].rstrip("っ")
            continue
        prefix = END_PREFIX.match(candidate)
        if prefix:
            removed_thanks = removed_thanks or prefix.group("thanks") is not None
            removed_cue = removed_cue or prefix.group("cue") is not None
            removed_soon = removed_soon or prefix.group("soon") is not None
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
