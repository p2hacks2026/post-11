"""Start both services and own the llama-server subprocess lifetime."""
import argparse
import signal
import socket
import subprocess

import uvicorn

from .app import create_app
from .resources import local_only


def check_ports():
    for port in (8765, 8090):
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", port))


def llama_args(port: int) -> list[str]:
    assets = local_only() / "llm"
    return [
        str(assets / "bin/llama/llama-server.exe"),
        "-m", str(assets / "models/LFM2.5-1.2B-JP-202606-Q4_K_M.gguf"),
        "--host", "127.0.0.1", "--port", str(port), "-c", "8192", "-t", "4", "-ngl", "0",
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
