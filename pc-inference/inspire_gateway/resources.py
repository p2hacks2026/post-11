import os
from pathlib import Path
import subprocess


def local_only() -> Path:
    configured = os.environ.get("INSPIRE_LOCAL_ONLY")
    if configured:
        return Path(configured).resolve()
    common_dir = subprocess.check_output(
        ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"],
        cwd=Path(__file__).resolve().parent,
        text=True,
    ).strip()
    return Path(common_dir).parent / "local_only"
