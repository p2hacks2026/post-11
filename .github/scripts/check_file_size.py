"""Git が追跡しているファイルのうち、上限サイズを超えるものを報告する。

使い方: python3 check_file_size.py <上限MB>
GitHub は 50MB を超えるファイルに警告を出し、100MB を超えると push を拒否する。
"""
import os
import subprocess
import sys


def main() -> int:
    limit_mb = int(sys.argv[1])
    limit_bytes = limit_mb * 1024 * 1024
    output = subprocess.run(
        ["git", "ls-files", "-z"], check=True, capture_output=True,
    ).stdout
    paths = [p for p in output.decode("utf-8").split("\0") if p and os.path.isfile(p)]

    too_large = [(p, os.path.getsize(p)) for p in paths if os.path.getsize(p) > limit_bytes]
    for path, size in too_large:
        print(f"::error file={path}::{size / 1024 / 1024:.1f}MB あり、上限 {limit_mb}MB を超えています")

    if too_large:
        return 1
    print(f"OK: {len(paths)} 件すべて {limit_mb}MB 以下")
    return 0


if __name__ == "__main__":
    sys.exit(main())
