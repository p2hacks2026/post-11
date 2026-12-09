import json
import uuid

from pydantic import ValidationError
import pytest

from inspire_gateway.language import (
    FALLBACK, MAX_PROMPT_CHARS, SHOTS, SYSTEM, classify, make_prompt, validate_reply,
    validate_reply_with_reason,
)
from inspire_gateway.protocol import CLIENT_MESSAGE, Context

HELLO = {
    "type": "hello", "session_id": str(uuid.uuid4()), "v": 1, "sample_rate": 16000,
    "consent": {"mic": True, "send_to_pc": True},
}
JOB = {"job_id": "job-1", "turn_id": 1}
CONTEXT = {"work_context": "", "history": [], "utterance": "相談です"}


@pytest.mark.parametrize(("message", "invalid"), [
    (HELLO, {"v": True}),
    (HELLO, {"sample_rate": 16000.0}),
    (HELLO, {"sample_rate": 48000}),
    (HELLO, {"session_id": "not-guid"}),
    (HELLO, {"work_context": "あ" * 201}),
    (HELLO, {"debug": "true"}),
    ({"type": "transcribe", **JOB, "utterance_ids": ["u1"]}, {"utterance_ids": []}),
    ({"type": "transcribe", **JOB, "utterance_ids": ["u1"]}, {"deadline_ms": -1}),
    ({"type": "generate", **JOB, "context": CONTEXT}, {"turn_id": 0}),
    ({"type": "generate", **JOB, "context": CONTEXT},
     {"context": {**CONTEXT, "history": [{"role": "user", "text": "文"}] * 7}}),
    ({"type": "generate", **JOB, "context": CONTEXT},
     {"context": {**CONTEXT, "history": [{"role": "system", "text": "文"}]}}),
    ({"type": "cancel", "job_id": "job-1"}, {"job_id": ""}),
    ({"type": "displayed", **JOB, "received_to_displayed_ms": 0, "rtt_ms": 0},
     {"received_to_displayed_ms": "0"}),
    ({"type": "displayed", **JOB, "received_to_displayed_ms": 0, "rtt_ms": 0},
     {"rtt_ms": -1}),
    ({"type": "ping", "client_ms": 2.5}, {"client_ms": -1}),
    ({"type": "bye", "reason": "no_response"}, {"reason": "finished"}),
])
def test_client_message_validation(message, invalid):
    assert CLIENT_MESSAGE.validate_json(json.dumps(message)).type == message["type"]
    with pytest.raises(ValidationError):
        CLIENT_MESSAGE.validate_json(json.dumps({**message, **invalid}))


@pytest.mark.parametrize(("utterance", "intent"), [
    ("解決した", "end"), ("もう大丈夫", "end"), ("一旦自分で考えたい", "end"),
    ("自分で考えてみる", "end"), ("特に困ってない", "end"), ("今は困っていません", "end"),
    ("大丈夫です", "end"), ("ありがとう、もういいよ", "end"),
    ("特に困ってないです。", "end"), ("大丈夫だけど、まだ迷ってる", "continue"),
    ("解決したと思ったけど違った", "continue"), ("うーん、どうかな。", "continue"),
    ("", "empty"), ("えー", "continue"), ("うーん", "continue"), ("あの", "continue"),
    ("えー、あの。", "continue"), (" ！？…＋", "empty"), ("おお！", "continue"),
    ("\u200b\ufeff\x00", "empty"),
    ("えっと、解決した。ありがとう", "end"),
    ("うん、一旦自分で考えたい", "end"),
    ("解決しました、ありがとうございます", "end"),
    ("ありがとうございます、えー、もういいよ、ありがとう", "end"),
    ("その、もう大丈夫です", "end"),
    ("ありがとう", "end"),
    ("えっと、ありがとう", "end"),
    ("あの、ありがとうございます", "end"),
    ("ありがとう、助かった", "end"), ("じゃあ、やってみる", "end"),
    ("構成を変えてやってみる", "continue"), ("よし、また今度", "end"),
    ("また後で", "end"), ("じゃあ、またあとで。", "end"),
    ("大丈夫じゃない", "continue"), ("解決してない", "continue"),
    ("やってみたけど", "continue"), ("でも、試してみる", "continue"),
    ("どう考えてみる", "continue"), ("もう大丈夫です？", "continue"),
    ("解決した、", "end"),
    ("新しい構成に変えて最初からもう一度やってみます", "continue"),
    ("えっと、大丈夫だけど、まだ迷ってる。ありがとう", "continue"),
    ("どうもありがとう", "end"), ("いつもありがとう", "end"),
    ("ありがとうございました", "end"), ("ありがとうね", "end"),
    ("わかった、ありがとう", "end"), ("助かったよ", "end"),
    ("じゃあ、ありがとね", "end"), ("なんとかやってみる", "end"),
    ("何とかやってみる", "end"), ("それじゃあ、了解、試してみます", "end"),
    ("お疲れ様でした", "end"), ("また明日", "end"), ("もういいです", "end"),
    ("もうだいじょうぶです", "end"), ("じゃあね〜", "end"),
    ("それじゃあ、じゃあね〜", "end"),
    ("A案で大丈夫です", "continue"), ("それで大丈夫です", "continue"),
    ("これで大丈夫です", "continue"), ("認証の件は解決した", "continue"),
    ("一部は解決した", "continue"), ("ファイルの終わり", "continue"),
    ("ループの終わり", "continue"), ("一緒に考えてみる", "continue"),
    ("まずそこからやってみる", "continue"), ("うまくいかなくて、やってみる", "continue"),
    ("どうやってみる？", "continue"), ("何か試してみる", "continue"),
    ("やってみたけどだめだった", "continue"), ("ありがとう、ちょっと助かった", "continue"),
    ("うん", "continue"), ("なるほど", "continue"), ("わかった", "continue"),
    ("大丈夫ですよね", "continue"), ("もういいよね", "continue"), ("解決したよね", "continue"),
    ("終わりにするな", "continue"), ("どうも", "continue"), ("大丈夫かな", "continue"),
    ("解決したよな", "continue"), ("大丈夫ですか", "continue"),
    ("じゃあな", "end"), ("ok、ありがとう", "end"), ("ありがとう♪", "end"),
    ("ありがとう😊", "end"), ("じゃあねっ", "end"), ("ありがとね", "end"),
])
def test_intent(utterance, intent):
    assert classify(utterance) == intent


@pytest.mark.parametrize(("output", "reply", "reason"), [
    ("  最初の一文。 \n次の文。", "最初の一文。", None),
    ("最初の文。\r\n次の文。", "最初の文。", None),
    ("あ" * 80, "あ" * 80, None),
    ("あ" * 81, FALLBACK, "too_long"),
    ("了解！" + "あ" * 80 + "。", "了解！", None),
    ("\n有効な長さ", FALLBACK, "too_short"),
    ("あ", FALLBACK, "too_short"),
    (" ", FALLBACK, "too_short"),
    ("まだ途中", "まだ途中", None),
    ("迷って います？", FALLBACK, "echo"),
    ("迷っています。\u200b😊\ue000", FALLBACK, "echo"),
    ("😊😊！？", FALLBACK, "no_text"),
    ("\u200b\ufeff！", FALLBACK, "no_text"),
    ("ＡＩ： Ａ案がいいよ。", "Ａ案がいいよ。", None),
    ("AI ： Ａ案がいいよ。", "Ａ案がいいよ。", None),
    ("相手 : いいと思うよ。", "いいと思うよ。", None),
])
def test_reply_validation(output, reply, reason):
    assert validate_reply(output, "迷っています。", "stop") == (reply, reason is not None)
    assert validate_reply_with_reason(output, "迷っています。", "stop") == (reply, reason)


@pytest.mark.parametrize("line_break", ["\u2028", "\x85", "\v", "\f"])
def test_reply_stops_at_unicode_line_break(line_break):
    output = f"最初の行。{line_break}次の行。"
    assert validate_reply(output, "迷っています。", "stop") == ("最初の行。", False)


@pytest.mark.parametrize(("output", "reply", "reason"), [
    ("それは大変だったね。でも、ここまで来たら", "それは大変だったね。", None),
    ("大変だったね。休もう！それから", "大変だったね。休もう！", None),
    ("ここまで来たら", FALLBACK, "truncated"),
])
def test_reply_at_token_limit_discards_incomplete_sentences(output, reply, reason):
    assert validate_reply(output, "迷っています。", "length") == (reply, reason is not None)
    assert validate_reply_with_reason(output, "迷っています。", "length") == (reply, reason)


@pytest.mark.parametrize("label", ["相手", "あなた", "AI", "アシスタント", "本人", "ユーザー", "相談相手"])
def test_reply_strips_speaker_label_and_keeps_at_most_two_sentences(label):
    output = f"{label}: まず確かめよう！次に整理する。続きは明日。"
    assert validate_reply(output, "どうしよう", "stop") == ("まず確かめよう！次に整理する。", False)


def test_prompt_uses_role_messages_with_work_context_only_in_the_last_message():
    context = Context(work_context="研究\r\n資料\n", utterance="迷っています。", history=[
        {"role": "user", "text": "直前の発話"},
        {"role": "assistant", "text": "直前の返事"},
    ])
    system, *messages = make_prompt(context)
    assert system == {"role": "system", "content": SYSTEM}
    expected_shots = [
        {"role": role, "content": content}
        for user, assistant in SHOTS
        for role, content in (("user", user), ("assistant", assistant))
    ]
    assert messages[:-3] == expected_shots
    assert messages[-3:] == [
        {"role": "user", "content": "直前の発話"},
        {"role": "assistant", "content": "直前の返事"},
        {"role": "user", "content": "（いまの作業：研究 資料 ）\n迷っています。"},
    ]


def test_prompt_retains_newest_history_and_tail_of_oldest_remaining_entry():
    context = Context(work_context="作" * 200, utterance="前" * 50 + "今" * 100, history=[
        {"role": "user", "text": "最古"},
        {"role": "assistant", "text": "先" * 150 + "後" * 200},
        {"role": "user", "text": "直前" * 25},
    ])
    last_user = "（いまの作業：" + "作" * 200 + "）\n" + "今" * 100
    messages = make_prompt(context)[1 + len(SHOTS) * 2:]
    oldest_budget = MAX_PROMPT_CHARS - len(last_user) - len("直前" * 25)
    assert messages == [
        {"role": "assistant", "content": ("先" * 150 + "後" * 200)[-oldest_budget:]},
        {"role": "user", "content": "直前" * 25},
        {"role": "user", "content": last_user},
    ]
    assert sum(len(message["content"]) for message in messages) == MAX_PROMPT_CHARS


def test_prompt_without_work_context_uses_only_utterance_in_last_message():
    prompt = make_prompt(Context(work_context="", utterance="質問です", history=[]))
    assert prompt[-1] == {"role": "user", "content": "質問です"}
