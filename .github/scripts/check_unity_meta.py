"""Assets/ 以下で、アセットと .meta ファイルが対になっているかを確認する。

Git が追跡しているファイルだけを見る。.meta が無いアセットと、
対応するアセットが無い .meta（孤立した .meta）を報告し、どちらかがあれば失敗する。
Unity が無視する名前（"." で始まるもの、"~" で終わるもの）は対象外。
"""
import subprocess
import sys
from pathlib import PurePosixPath

ASSETS_ROOT = PurePosixPath("Assets")


def tracked_files() -> list[PurePosixPath]:
    output = subprocess.run(
        ["git", "ls-files", "-z", "--", f"{ASSETS_ROOT}/"],
        check=True, capture_output=True,
    ).stdout
    return [PurePosixPath(p) for p in output.decode("utf-8").split("\0") if p]


def ignored_by_unity(path: PurePosixPath) -> bool:
    return any(part.startswith(".") or part.endswith("~") for part in path.parts)


def main() -> int:
    paths = [p for p in tracked_files() if not ignored_by_unity(p)]
    metas = {p for p in paths if p.suffix == ".meta"}
    assets = {p for p in paths if p.suffix != ".meta"}
    folders = {parent for asset in assets for parent in asset.parents if ASSETS_ROOT in parent.parents}

    def meta_of(path: PurePosixPath) -> PurePosixPath:
        return path.with_name(path.name + ".meta")

    missing = sorted(p for p in assets | folders if meta_of(p) not in metas)
    orphaned = sorted(m for m in metas if m.with_name(m.name[: -len(".meta")]) not in assets | folders)

    for path in missing:
        print(f"::error file={path}::.meta がありません: {meta_of(path)}")
    for meta in orphaned:
        print(f"::error file={meta}::対応するアセットがない .meta です")

    if missing or orphaned:
        print(f".meta 不足 {len(missing)} 件 / 孤立した .meta {len(orphaned)} 件")
        return 1
    print(f"OK: アセット {len(assets)} 件・フォルダ {len(folders)} 件の .meta を確認")
    return 0


if __name__ == "__main__":
    sys.exit(main())
