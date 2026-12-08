"""Start both services and own the llama-server subprocess lifetime."""
import signal
import socket
import subprocess

import uvicorn

from .app import create_app
from .models import is_llm_benchmark
from .resources import local_only


def check_ports():
    for port in (8765, 8090):
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", port))


def main():
    # Uvicorn re-raises Windows console signals after shutdown. Convert
    # Ctrl+Break to a Python interrupt so the subprocess cleanup still runs.
    signal.signal(signal.SIGBREAK, signal.default_int_handler)
    check_ports()
    assets = local_only() / "llm"
    llama_args = [
        str(assets / "bin/llama/llama-server.exe"),
        "-m", str(assets / "models/LFM2.5-1.2B-JP-202606-Q4_K_M.gguf"),
        "--host", "127.0.0.1", "--port", "8090", "-c", "4096", "-t", "4", "-ngl", "0",
        "--parallel", "1", "--reasoning", "off", "--offline", "--no-webui",
    ]
    if not is_llm_benchmark():
        llama_args.extend(["--no-cache-prompt", "--cache-ram", "0"])
    llama = subprocess.Popen(
        llama_args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW,
    )
    try:
        uvicorn.run(create_app(), host="127.0.0.1", port=8765,
                    ws="websockets-sansio", access_log=False)
    finally:
        if llama.poll() is None:
            llama.terminate()
        llama.wait()


if __name__ == "__main__":
    main()
