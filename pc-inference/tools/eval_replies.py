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
from inspire_gateway.models import Llama
from inspire_gateway.protocol import Context, HistoryEntry
from inspire_gateway.resources import local_only

CASES = Path(__file__).with_name("eval_cases.json")


async def evaluate_case(llama: Llama, case: dict, results: list[dict]) -> None:
    history = []
    turns = []
    case_result = {"id": case["id"], "kind": case["kind"], "turns": turns}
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
            prompt = make_prompt(context)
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


async def evaluate(base_url: str, results: list[dict]) -> None:
    cases = json.loads(CASES.read_text(encoding="utf-8"))
    llama = Llama(base_url=base_url)
    try:
        await warm_llama(llama)
        for case in cases:
            await evaluate_case(llama, case, results)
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
    args = parser.parse_args()
    output_dir = local_only() / "eval"
    output_dir.mkdir(parents=True, exist_ok=True)
    results = []
    evaluation_completed = False
    try:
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
