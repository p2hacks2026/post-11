"""Start both services and own the llama-server subprocess lifetime."""
import argparse
import os
from pathlib import Path
import signal
import socket
import subprocess

import uvicorn

from .app import create_app
from .resources import local_only

DEFAULT_LLAMA_SERVER = "bin/llama/llama-server.exe"
DEFAULT_LLM_MODEL = "models/LFM2.5-1.2B-JP-202606-Q4_K_M.gguf"
DEFAULT_LLM_THREADS = 4
DEFAULT_LLM_GPU_LAYERS = 0


def check_ports():
    for port in (8765, 8090):
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", port))


def llm_asset_path(env_name: str, default: str) -> str:
    """Resolve an override, or the default, relative to local_only/llm unless it is absolute."""
    path = Path(os.getenv(env_name, "").strip() or default)
    if not path.is_absolute():
        path = local_only() / "llm" / path
    return str(path)


def llm_int_setting(env_name: str, default: int) -> str:
    value = os.getenv(env_name, "").strip()
    if not value:
        return str(default)
    try:
        number = int(value)
    except ValueError:
        raise ValueError(f"{env_name} must be an integer.") from None
    if number < 0:
        raise ValueError(f"{env_name} must not be negative.")
    return str(number)


def llama_args(port: int) -> list[str]:
    # Unset variables keep the CPU defaults. A GPU build and a larger model can be
    # selected per PC without code changes.
    return [
        llm_asset_path("INSPIRE_LLM_SERVER", DEFAULT_LLAMA_SERVER),
        "-m", llm_asset_path("INSPIRE_LLM_MODEL", DEFAULT_LLM_MODEL),
        "--host", "127.0.0.1", "--port", str(port), "-c", "8192",
        "-t", llm_int_setting("INSPIRE_LLM_THREADS", DEFAULT_LLM_THREADS),
        "-ngl", llm_int_setting("INSPIRE_LLM_GPU_LAYERS", DEFAULT_LLM_GPU_LAYERS),
        "--parallel", "2", "--reasoning", "off", "--offline", "--no-webui", "--cache-ram", "0",
        "--checkpoint-min-step", "0",
    ]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--debug", action="store_true")
    args = parser.parse_args()
    # Uvicorn re-raises Windows console signals after shutdown. Convert
    # Ctrl+Break to a Python interrupt so the subprocess cleanup still runs.
    signal.signal(signal.SIGBREAK, signal.default_int_handler)
    check_ports()
    llama = subprocess.Popen(
        llama_args(8090), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW,
    )
    try:
        if args.debug:
            print("デバッグ画面: http://127.0.0.1:8765/debug", flush=True)
        uvicorn.run(create_app(debug=args.debug), host="127.0.0.1", port=8765,
                    ws="websockets-sansio", access_log=False)
    finally:
        if llama.poll() is None:
            llama.terminate()
        llama.wait()


if __name__ == "__main__":
    main()
