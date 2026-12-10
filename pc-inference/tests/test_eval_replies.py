import asyncio
import importlib.util
import json
from pathlib import Path
import sys
from unittest.mock import AsyncMock, Mock

import pytest

from inspire_gateway.models import Completion


SCRIPT = Path(__file__).resolve().parents[1] / "tools" / "eval_replies.py"
SPEC = importlib.util.spec_from_file_location("inspire_eval_replies", SCRIPT)
eval_replies = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(eval_replies)


@pytest.mark.parametrize("generation_fails", [False, True])
def test_eval_saves_partial_results_when_case_prime_fails(monkeypatch, tmp_path, generation_fails):
    cases = tmp_path / "cases.json"
    cases.write_text(json.dumps([
        {"id": "first", "kind": "direct", "turns": ["話そう"]},
        {"id": "second", "kind": "direct", "turns": ["どう思う？"]},
    ]), encoding="utf-8")
    reply = Completion("いいね。", "stop")
    generation_error = ValueError("generation failed")
    prime_error = RuntimeError("prime failed")
    llama = AsyncMock(side_effect=[reply, generation_error if generation_fails else reply])
    llama.prime = AsyncMock(side_effect=[None, prime_error])
    llama.http.aclose = AsyncMock()
    monkeypatch.setattr(eval_replies, "CASES", cases)
    monkeypatch.setattr(eval_replies, "warm_llama", AsyncMock())
    monkeypatch.setattr(eval_replies, "Llama", lambda **_: llama)
    monkeypatch.setenv("INSPIRE_LOCAL_ONLY", str(tmp_path))
    monkeypatch.setattr(sys, "argv", ["eval_replies.py", "http://127.0.0.1:8092"])

    expected_error = generation_error if generation_fails else prime_error
    with pytest.raises(type(expected_error)) as raised:
        eval_replies.main()
    assert raised.value is expected_error

    output, = (tmp_path / "eval").glob("replies-*.json")
    first, second = json.loads(output.read_text(encoding="utf-8"))
    assert first["id"] == "first"
    assert first["turns"][0]["reply"] == "いいね。"
    assert second["id"] == "second"
    assert second["prime_error"] == {"type": "RuntimeError", "message": "prime failed"}
    if generation_fails:
        assert second["generation_error"] == {"type": "ValueError", "message": "generation failed"}
    else:
        assert second["turns"][0]["reply"] == "いいね。"


@pytest.mark.parametrize("interruption", [asyncio.CancelledError, KeyboardInterrupt])
def test_interruption_is_not_a_generation_failure(interruption):
    llama = AsyncMock(side_effect=interruption)
    llama.prime = AsyncMock(side_effect=RuntimeError("prime failed"))
    case = {"id": "interrupted", "kind": "direct", "turns": ["どう思う？"]}
    results = []

    with pytest.raises(interruption):
        asyncio.run(eval_replies.evaluate_case(llama, case, results))

    result, = results
    assert "generation_error" not in result
    assert result["prime_error"] == {"type": "RuntimeError", "message": "prime failed"}


@pytest.mark.parametrize("evaluation_fails", [False, True])
def test_write_failure_reports_error_and_preserves_evaluation_failure(
    monkeypatch, tmp_path, capsys, evaluation_fails,
):
    output_dir = tmp_path / "eval"
    evaluation_error = RuntimeError("evaluation failed")
    write_error = OSError("disk full")

    async def evaluate(_url, results):
        assert output_dir.is_dir()
        results.append({"id": "completed", "turns": []})
        if evaluation_fails:
            raise evaluation_error

    monkeypatch.setattr(eval_replies, "evaluate", evaluate)
    monkeypatch.setattr(eval_replies, "write_results", Mock(side_effect=write_error))
    monkeypatch.setenv("INSPIRE_LOCAL_ONLY", str(tmp_path))
    monkeypatch.setattr(sys, "argv", ["eval_replies.py", "http://127.0.0.1:8092"])

    expected_error = evaluation_error if evaluation_fails else write_error
    with pytest.raises(type(expected_error)) as raised:
        eval_replies.main()
    assert raised.value is expected_error
    assert "disk full" in capsys.readouterr().err
