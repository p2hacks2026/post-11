"""Compare intent strategies and reply latency on the isolated Windows server."""
import argparse
import ast
import asyncio
import json
from math import ceil
from pathlib import Path
import socket
from statistics import median
import subprocess
import sys
from time import perf_counter

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from intent_cases import FOLLOW_UPS, PAIRS
from inspire_gateway.__main__ import llama_args
from inspire_gateway.app import warm_llama
from inspire_gateway.language import classify, make_prompt, validate_reply
from inspire_gateway.models import INTENT_END_THRESHOLD, INTENT_TIMEOUT_SECS, Llama
from inspire_gateway.protocol import Context, HistoryEntry
from inspire_gateway.work_context import WorkSummary

PORT = 8092
THRESHOLDS = (0.5, 0.7, 0.8, 0.9, 0.95, 0.98, 0.99, 0.995, 0.999, 0.9995, 0.9999, 1.0)


def intent_cases():
    suite = ast.parse((ROOT / "tests/test_protocol.py").read_text(encoding="utf-8"))
    test = next(node for node in suite.body if isinstance(node, ast.FunctionDef) and node.name == "test_intent")
    cases = [("", text, expected) for text, expected in ast.literal_eval(test.decorator_list[0].args[1])]
    for utterance, closing, continuing in PAIRS:
        cases.extend(((closing, utterance, "end"), (continuing, utterance, "continue")))
    return cases + list(FOLLOW_UPS)


async def evaluate_intents(llama):
    rows = []
    for previous, utterance, expected in intent_cases():
        start = perf_counter()
        rule = classify(utterance)
        rule_ms = (perf_counter() - start) * 1000
        intent = rule
        error = None
        end_probability = None
        if rule != "empty":
            try:
                async with asyncio.timeout(INTENT_TIMEOUT_SECS):
                    end_probability = await llama.intent_end_probability(previous, utterance)
                intent = "end" if end_probability >= INTENT_END_THRESHOLD else "continue"
            except Exception as exc:
                error = type(exc).__name__
        intent_ms = (perf_counter() - start) * 1000
        rows.append({
            "previous": previous, "utterance": utterance, "expected": expected,
            "rule": rule, "rule_ms": rule_ms, "llm": intent, "llm_ms": intent_ms,
            "rule_or_llm": "end" if rule == "end" else intent,
            "rule_or_llm_ms": intent_ms if rule == "continue" else rule_ms,
            "error": error, "end_probability": end_probability,
        })
    return rows


def summarize_thresholds(rows):
    def ends(row, threshold):
        probability = row["end_probability"]
        return row["rule"] == "end" if probability is None else probability >= threshold

    return [
        {
            "threshold": threshold,
            "false_closes": sum(ends(row, threshold) for row in rows if row["expected"] == "continue"),
            "correct_closes": sum(ends(row, threshold) for row in rows if row["expected"] == "end"),
        }
        for threshold in sorted({*THRESHOLDS, INTENT_END_THRESHOLD})
    ]


def summarize_intents(rows):
    summary = {}
    continuations = [row for row in rows if row["expected"] == "continue"]
    endings = [row for row in rows if row["expected"] == "end"]
    for strategy in ("rule", "llm", "rule_or_llm"):
        durations_ms = sorted(row[f"{strategy}_ms"] for row in rows)
        summary[strategy] = {
            "false_closes": sum(row[strategy] == "end" for row in continuations),
            "continue_cases": len(continuations),
            "correct_closes": sum(row[strategy] == "end" for row in endings),
            "end_cases": len(endings),
            "median_ms": median(durations_ms),
            "p95_ms": durations_ms[ceil(0.95 * len(durations_ms)) - 1],
        }
    return summary


async def evaluate_replies(llama, *, classify_with_llm):
    scenarios = json.loads((ROOT / "tools/eval_cases.json").read_text(encoding="utf-8"))
    rows = []
    for case in scenarios:
        history = []
        previous = ""
        await llama.prime()
        for utterance in case["turns"]:
            start = perf_counter()
            intent = classify(utterance)
            # Compare the same user turns even if the candidate would close early.
            if intent != "continue":
                continue
            if classify_with_llm:
                try:
                    async with asyncio.timeout(INTENT_TIMEOUT_SECS):
                        decision = await llama.classify_intent(previous, utterance)
                        intent = decision.intent
                except Exception:
                    pass
            context = Context(work_context="", history=history[-6:], utterance=utterance)
            first_text_ms = None

            def mark_first_text():
                nonlocal first_text_ms
                first_text_ms = (perf_counter() - start) * 1000

            completion = await llama(make_prompt(context), on_first_text=mark_first_text)
            previous, _ = validate_reply(completion.text, utterance, completion.finish_reason)
            rows.append({
                "id": case["id"], "intent": intent, "first_text_ms": first_text_ms,
                "reply_ms": (perf_counter() - start) * 1000,
                "cached_tokens": completion.cached_tokens,
            })
            history.extend((
                HistoryEntry(role="user", text=utterance), HistoryEntry(role="assistant", text=previous),
            ))
    return rows


async def run(args, *, baseline, output, intents_only=False):
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", PORT))
    available_kib = int(subprocess.check_output(
        ["powershell", "-NoProfile", "-Command",
         "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory"],
        text=True, creationflags=subprocess.CREATE_NO_WINDOW,
    ))
    output["available_before_kib"] = available_kib
    if available_kib < 1536 * 1024:
        raise RuntimeError(f"Available RAM is {available_kib / 1024:.0f} MiB, below 1536 MiB.")
    with subprocess.Popen(
        args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW,
    ) as server:
        output["pid"] = server.pid
        llama = Llama(base_url=f"http://127.0.0.1:{PORT}", use_intent_slot=not baseline)
        try:
            await warm_llama(llama)
            if intents_only:
                output["intents"] = await evaluate_intents(llama)
                output["thresholds"] = summarize_thresholds(output["intents"])
                return
            output["replies"] = await evaluate_replies(llama, classify_with_llm=not baseline)
            output["first_text_median_ms"] = median(
                row["first_text_ms"] for row in output["replies"] if row["first_text_ms"] is not None
            )
            output["reply_median_ms"] = median(row["reply_ms"] for row in output["replies"])
            if not baseline:
                output["intents"] = await evaluate_intents(llama)
                output["intent_summary"] = summarize_intents(output["intents"])
                output["context_intent_summary"] = summarize_intents(
                    [row for row in output["intents"] if row["previous"]]
                )
            memory = subprocess.check_output(
                ["powershell", "-NoProfile", "-Command",
                 f"Get-Process -Id {server.pid} | Select-Object PeakWorkingSet64,WorkingSet64,PrivateMemorySize64 | ConvertTo-Json -Compress"],
                text=True, creationflags=subprocess.CREATE_NO_WINDOW,
            )
            output["memory_bytes"] = json.loads(memory)
        finally:
            if server.poll() is None:
                server.terminate()
            output["exit_code"] = server.wait()
            await llama.http.aclose()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New JSON result file in local_only/eval")
    parser.add_argument("--intents-only", action="store_true", help="Only measure intent on the two-slot server")
    args = parser.parse_args()
    args.output.parent.mkdir(parents=True, exist_ok=True)
    baseline_args = llama_args(PORT)
    baseline_args[baseline_args.index("--parallel") + 1] = "1"
    baseline_args[baseline_args.index("-c") + 1] = "4096"
    results = {"baseline": {}, "candidate": {}}
    with args.output.open("x", encoding="utf-8") as file:
        try:
            if not args.intents_only:
                asyncio.run(run(baseline_args, baseline=True, output=results["baseline"]))
            asyncio.run(run(
                llama_args(PORT), baseline=False, output=results["candidate"], intents_only=args.intents_only,
            ))
        finally:
            json.dump(results, file, ensure_ascii=False, indent=2)
            file.write("\n")


if __name__ == "__main__":
    main()
