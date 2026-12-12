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
from .screen_context import is_screen_context_enabled
from .web_search import is_web_search_enabled

DEFAULT_LLAMA_SERVER = "bin/llama/llama-server.exe"
DEFAULT_LLM_MODEL = "models/LFM2.5-1.2B-JP-202606-Q4_K_M.gguf"
DEFAULT_LLM_THREADS = 4
DEFAULT_LLM_GPU_LAYERS = 0
DEFAULT_SEARCH_LLM_MODEL = "models/Qwen3.5-4B-Q4_K_M.gguf"
DEFAULT_SEARCH_LLM_THREADS = 4
SEARCH_LLM_PORT = 8091
DEFAULT_VISION_LLM_MODEL = "models/LFM3-VL-2B-Q4_K_M.gguf"
DEFAULT_VISION_LLM_MMPROJ = "models/mmproj-LFM3-VL-2B-F16.gguf"
DEFAULT_VISION_LLM_THREADS = 4
VISION_LLM_PORT = 8092


def check_ports(search: bool, screen: bool):
    for port in (8765, 8090, *((SEARCH_LLM_PORT,) if search else ()), *((VISION_LLM_PORT,) if screen else ())):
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


def search_llama_args(port: int) -> list[str]:
    # The search model runs behind the conversation, so it gets its own small slot count
    # and runs at below-normal priority (see start_search_llama).
    return [
        llm_asset_path("INSPIRE_LLM_SERVER", DEFAULT_LLAMA_SERVER),
        "-m", llm_asset_path("INSPIRE_SEARCH_LLM_MODEL", DEFAULT_SEARCH_LLM_MODEL),
        "--host", "127.0.0.1", "--port", str(port), "-c", "4096",
        "-t", llm_int_setting("INSPIRE_SEARCH_LLM_THREADS", DEFAULT_SEARCH_LLM_THREADS),
        "-ngl", llm_int_setting("INSPIRE_SEARCH_LLM_GPU_LAYERS", DEFAULT_LLM_GPU_LAYERS),
        "--parallel", "1", "--reasoning", "off", "--offline", "--no-webui",
    ]


def vision_llama_args(port: int) -> list[str]:
    # Screens are described about once a minute, never in real time, so this server gets
    # one slot and the lowest priority (see start_vision_llama).
    return [
        llm_asset_path("INSPIRE_LLM_SERVER", DEFAULT_LLAMA_SERVER),
        "-m", llm_asset_path("INSPIRE_VISION_LLM_MODEL", DEFAULT_VISION_LLM_MODEL),
        "--mmproj", llm_asset_path("INSPIRE_VISION_LLM_MMPROJ", DEFAULT_VISION_LLM_MMPROJ),
        "--host", "127.0.0.1", "--port", str(port), "-c", "4096",
        "-t", llm_int_setting("INSPIRE_VISION_LLM_THREADS", DEFAULT_VISION_LLM_THREADS),
        "-ngl", llm_int_setting("INSPIRE_VISION_LLM_GPU_LAYERS", DEFAULT_LLM_GPU_LAYERS),
        "--parallel", "1", "--reasoning", "off", "--offline", "--no-webui",
    ]


def search_available() -> bool:
    """Web search runs only when it is switched on and its model file is in place."""
    if not is_web_search_enabled():
        return False
    if not Path(search_llama_args(SEARCH_LLM_PORT)[2]).is_file():
        print("Web 検索用のモデルがないため、Web 検索は使えません。", flush=True)
        return False
    return True


def screen_available() -> bool:
    """Screen context runs unless it is switched off, and only when its model files are in place."""
    if not is_screen_context_enabled():
        return False
    args = vision_llama_args(VISION_LLM_PORT)
    if not all(Path(args[args.index(flag) + 1]).is_file() for flag in ("-m", "--mmproj")):
        print("画像認識のモデルがないため、画面からの作業の読み取りは使えません。", flush=True)
        return False
    return True


def start_vision_llama() -> subprocess.Popen:
    return subprocess.Popen(
        vision_llama_args(VISION_LLM_PORT), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS,
    )


def start_search_llama() -> subprocess.Popen:
    return subprocess.Popen(
        search_llama_args(SEARCH_LLM_PORT), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        creationflags=subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS,
    )


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--debug", action="store_true")
    args = parser.parse_args()
    # Uvicorn re-raises Windows console signals after shutdown. Convert
    # Ctrl+Break to a Python interrupt so the subprocess cleanup still runs.
    signal.signal(signal.SIGBREAK, signal.default_int_handler)
    search = search_available()
    screen = screen_available()
    check_ports(search, screen)
    llama = subprocess.Popen(
        llama_args(8090), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW,
    )
    search_llama = start_search_llama() if search else None
    vision_llama = start_vision_llama() if screen else None
    try:
        if args.debug:
            print("デバッグ画面: http://127.0.0.1:8765/debug", flush=True)
        uvicorn.run(create_app(debug=args.debug, search=search, screen=screen), host="127.0.0.1", port=8765,
                    ws="websockets-sansio", access_log=False)
    finally:
        processes = (llama, search_llama, vision_llama)
        for process in processes:
            if process is not None and process.poll() is None:
                process.terminate()
        for process in processes:
            if process is not None:
                process.wait()


if __name__ == "__main__":
    main()
