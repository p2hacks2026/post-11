"""Run the checked-in fictional conversations against a local llama-server."""
import argparse
import asyncio
from datetime import datetime, timezone
import json
from pathlib import Path
import sys
import time

if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from inspire_gateway.app import warm_llama
from inspire_gateway.language import classify, make_prompt, validate_reply
from inspire_gateway.models import Inference, Llama
from inspire_gateway.protocol import Context, HistoryEntry
from inspire_gateway.resources import local_only
from inspire_gateway.work_context import WorkContext, WorkSummary

CASES = Path(__file__).with_name("eval_cases.json")
CONTEXT_CASES = (
    {
        "id": "context-exhibit", "kind": "work_context",
        "context": WorkSummary(
            purpose="図書館の小学生向け展示の題名を決める", discussion="恐竜の足あとを扱う",
            current_issue="迫力と親しみやすさのどちらを優先するか",
            ideas=["足あと探検隊", "きょうりゅうの足音"], open_issues=[],
        ),
        "turns": ["候補ならどっちが好き？", "じゃあ、小学生にはどこが伝わりやすい？"],
    },
    {
        "id": "context-prototype", "kind": "work_context",
        "context": WorkSummary(
            purpose="商店街の注文アプリを試作する", discussion="高齢の利用者に試してもらう",
            current_issue="注文確定の位置が見つけにくい", ideas=["画面下に固定する"],
            open_issues=["文字を拡大したときのレイアウト"],
        ),
        "turns": ["先に何を試すといいかな？"],
    },
    {
        "id": "context-invitation", "kind": "work_context",
        "context": WorkSummary(
            purpose="市民農園の説明会に初参加の人を呼ぶ", discussion="集合場所は公民館の玄関",
            current_issue="持ち物に長靴が必要か決まらない",
            ideas=["雨天の案内を最後に載せる"], open_issues=["長靴が必要か確認する"],
        ),
        "turns": ["もう決まってることだけ先に教えて。"],
    },
)
INTEGRATION_BATCHES = (
    ("商店街の注文アプリを試作する。高齢の利用者に使いやすくしたい。",
     "注文確定のボタンが見つけにくいから、画面の下に固定する案が出た。"),
    ("まず文字を大きくしても注文ボタンが画面からはみ出ないか確かめたい。",
     "ボタンは画面の下に固定する方針で進める。"),
    ("利用者の協力を頼めるかはまだ決まっていない。",
     "注文の取り消しの位置も、使ってもらうときに見ておこう。"),
    ("利用者の協力が決まった。商店街の店員2人が試してくれる。",
     "注文の取り消しの位置は、引き続き試して確認する。"),
)


async def evaluate_case(llama: Llama, case: dict, results: list[dict]) -> None:
    history = []
    turns = []
    case_result = {"id": case["id"], "kind": case["kind"], "turns": turns}
    summary = case.get("context", WorkSummary.empty())
    results.append(case_result)
    turns_completed = False
    try:
        for utterance in case["turns"]:
            intent = classify(utterance)
            turn = {
                "utterance": utterance, "intent": intent, "reply": None, "fallback": None,
                "llm_ms": None, "cache_n": None, "prompt_n": None,
            }
            turns.append(turn)
            if intent == "end":
                break
            if intent == "empty":
                continue

            context = Context(work_context="", history=history[-6:], utterance=utterance)
            prompt = make_prompt(context, summary.for_consultation())
            start = time.perf_counter()
            completion = await llama(prompt)
            llm_ms = (time.perf_counter() - start) * 1000
            reply, fallback = validate_reply(completion.text, utterance, completion.finish_reason)
            turn.update(reply=reply, fallback=fallback, llm_ms=round(llm_ms, 1),
                        cache_n=completion.cached_tokens, prompt_n=completion.prompt_tokens)
            history.extend([
                HistoryEntry(role="user", text=utterance),
                HistoryEntry(role="assistant", text=reply),
            ])
        turns_completed = True
    except Exception as error:
        case_result["generation_error"] = {"type": type(error).__name__, "message": str(error)}
        raise
    finally:
        try:
            await llama.prime()
        except Exception as error:
            case_result["prime_error"] = {"type": type(error).__name__, "message": str(error)}
            # Preserve an earlier turn failure or interruption.
            if turns_completed:
                raise


async def evaluate_integrations(llama: Llama, results: list[dict]):
    context = WorkContext()
    inference = Inference(None, None, llama)
    try:
        for index, batch in enumerate(INTEGRATION_BATCHES, 1):
            for text in batch:
                context.append("monologue", text)
            context.start_integration(inference)
            await context.integration_task
            results.append({
                "id": f"integration-{index}", "kind": "integration",
                **context.last_integration, "statements": batch,
                "context": context.summary.model_dump(), "pending": len(context.pending),
            })
            await inference.wait_for_prime()
    finally:
        inference.close()


async def evaluate(base_url: str, results: list[dict], *, with_context: bool = False) -> None:
    cases = json.loads(CASES.read_text(encoding="utf-8"))
    llama = Llama(base_url=base_url)
    try:
        await warm_llama(llama)
        for case in cases:
            await evaluate_case(llama, case, results)
        if with_context:
            for case in CONTEXT_CASES:
                await evaluate_case(llama, case, results)
            await evaluate_integrations(llama, results)
    finally:
        await llama.http.aclose()


def write_results(output_dir: Path, results: list[dict]) -> None:
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    output = output_dir / f"replies-{timestamp}.json"
    with output.open("x", encoding="utf-8") as file:
        json.dump(results, file, ensure_ascii=False, indent=2)
        file.write("\n")
    print(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("url", help="Base URL of the evaluation llama-server")
    parser.add_argument("--with-context", action="store_true", help="Also evaluate work context")
    args = parser.parse_args()
    output_dir = local_only() / "eval"
    output_dir.mkdir(parents=True, exist_ok=True)
    results = []
    evaluation_completed = False
    try:
        if args.with_context:
            asyncio.run(evaluate(args.url, results, with_context=True))
        else:
            asyncio.run(evaluate(args.url, results))
        evaluation_completed = True
    finally:
        if results:
            try:
                write_results(output_dir, results)
            except Exception as error:
                print(f"Could not write evaluation results to {output_dir}: {error}", file=sys.stderr)
                if evaluation_completed:
                    raise


if __name__ == "__main__":
    main()
