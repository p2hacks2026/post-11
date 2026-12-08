"""Append one metadata-only measurement for each displayed turn."""
from datetime import date
import json
from pathlib import Path
from threading import Lock

TIMING_FIELDS = ("speech_end", "vad_end", "final", "asr_start", "asr_end")
METRICS_LOCK = Lock()


def append_metric(directory: Path, row: dict):
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"consult-{date.today():%Y%m%d}.jsonl"
    with METRICS_LOCK, path.open("a", encoding="utf-8") as stream:
        stream.write(json.dumps(row, separators=(",", ":")) + "\n")


def displayed_metric(session_id, turn_id, transcript, reply, display_ms, rtt_ms):
    source = transcript["timings"]
    timing = reply["timings"] if reply else source
    displayed_est = timing["sent"] + rtt_ms / 2 + display_ms
    return {
        "session_id": session_id, "turn_id": turn_id, "intent": transcript["intent"],
        "fallback": reply["fallback"] if reply else False,
        **{field: source[field] for field in TIMING_FIELDS},
        "llm_start": timing.get("llm_start"), "llm_end": timing.get("llm_end"),
        "sent": timing["sent"], "rtt_ms": rtt_ms, "received_to_displayed_ms": display_ms,
        "displayed_est": displayed_est, "total_ms": displayed_est - source["speech_end"],
        "prompt_chars": timing.get("prompt_chars", 0), "reply_chars": timing.get("reply_chars", 0),
    }
