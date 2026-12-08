import json
import uuid

from pydantic import ValidationError
import pytest

from inspire_gateway.language import (
    FALLBACK, MAX_PROMPT_CHARS, SYSTEM, classify, make_prompt, validate_reply,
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
    ("", "empty"), ("えー", "empty"), ("うーん", "empty"), ("あの", "empty"),
    ("えー、あの。", "empty"),
    ("えっと、解決した。ありがとう", "end"),
    ("うん、一旦自分で考えたい", "end"),
    ("解決しました、ありがとうございます", "end"),
    ("ありがとうございます、えー、もういいよ、ありがとう", "end"),
    ("その、もう大丈夫です", "end"),
    ("ありがとう", "continue"),
    ("えっと、ありがとう", "continue"),
    ("えっと、大丈夫だけど、まだ迷ってる。ありがとう", "continue"),
])
def test_intent(utterance, intent):
    assert classify(utterance) == intent


@pytest.mark.parametrize(("output", "expected"), [
    ("  最初の一文。 \n次の文。", ("最初の一文。", False)),
    ("最初の文。\r\n次の文。", ("最初の文。", False)),
    ("あ" * 200, ("あ" * 200, False)),
    ("あ" * 201, (FALLBACK, True)),
    ("\n有効な長さ", (FALLBACK, True)),
    ("あ", (FALLBACK, True)),
    (" ", (FALLBACK, True)),
    ("まだ途中", ("まだ途中", False)),
    ("？次の文。", (FALLBACK, True)),
])
def test_reply_validation(output, expected):
    assert validate_reply(output) == expected


@pytest.mark.parametrize("mark", list("。？！?!"))
def test_reply_ends_at_first_sentence(mark):
    output = f"まず確かめる{mark}次に整理する。"
    assert validate_reply(output) == (f"まず確かめる{mark}", False)


def test_system_prompt_is_concise():
    assert len(SYSTEM) <= 90


@pytest.mark.parametrize(("work_context", "utterance", "min_chars"), [
    ("", "", len(SYSTEM)),
    ("文脈" * 100, "発話" * 500, 150),
])
def test_prompt_length_with_sparse_or_oversized_inputs(work_context, utterance, min_chars):
    prompt = make_prompt(Context(work_context=work_context, utterance=utterance, history=[]))
    total = sum(len(message["content"]) for message in prompt)
    assert min_chars <= total <= MAX_PROMPT_CHARS


def test_prompt_includes_recent_history_within_budget():
    context = Context(work_context="研究資料", utterance="迷っています。", history=[
        {"role": "assistant", "text": "古い" * 200},
        {"role": "user", "text": "直前の発話"},
        {"role": "assistant", "text": "直前の返事"},
    ])
    system, user = make_prompt(context)
    assert 150 <= len(system["content"]) + len(user["content"]) <= MAX_PROMPT_CHARS
    assert user["content"].index("直前の発話") < user["content"].index("直前の返事")
    assert user["content"].endswith("本人：迷っています。")


def test_second_turn_prompt_includes_all_four_sections_within_budget():
    work_context = "作" * 40
    prev_user = "前" * 60
    prev_reply = "返" * 30
    utterance = "今" * 100
    context = Context(
        work_context=work_context,
        utterance=utterance,
        history=[
            {"role": "user", "text": prev_user},
            {"role": "assistant", "text": prev_reply},
        ],
    )
    system, user = make_prompt(context)
    total = len(system["content"]) + len(user["content"])
    assert total <= MAX_PROMPT_CHARS
    lines = user["content"].splitlines()
    assert len(lines) == 4
    assert lines[0].startswith("作業：作")
    assert lines[1].startswith("本人：前")
    assert lines[2] == f"あなた：{prev_reply}"
    assert lines[3] == f"本人：{utterance}"


def test_second_turn_prompt_keeps_work_and_reply_when_reply_is_long():
    context = Context(
        work_context="作" * 40,
        utterance="今" * 100,
        history=[
            {"role": "user", "text": "前" * 60},
            {"role": "assistant", "text": "返" * 80},
        ],
    )
    system, user = make_prompt(context)
    assert len(system["content"]) + len(user["content"]) <= MAX_PROMPT_CHARS
    lines = user["content"].splitlines()
    assert len(lines) == 4
    assert lines[0].startswith("作業：作")
    assert lines[1].startswith("本人：前")
    assert lines[2].startswith("あなた：返")
    assert lines[3] == "本人：" + "今" * 100
