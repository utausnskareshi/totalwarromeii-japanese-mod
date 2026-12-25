# -*- coding: utf-8 -*-
"""配布用の ZIP(dist/R2JpPatcher-<バージョン>.zip)を組み立てる。

使い方:
    python -I -X utf8 tools/make_dist.py

事前に、パッチツールのビルド(dotnet build -c Release)と tools/build_data.py を済ませておく。

ZIP の中身:
    R2JpPatcher.exe / R2JpPatcher.exe.config   パッチツール(.NET Framework 4.8 で動く。追加のランタイムは不要)
    r2jp-data.zip                              訳文と日本語の文字のデータ
    README.txt / LICENSE.txt / THIRD-PARTY-NOTICES.txt
    licenses/OFL-*.txt                         フォントのライセンス全文

原作のデータ(pack・テキスト・フォントなど)が紛れ込んでいないことも確かめる。
ビルドや build_data.py を忘れて古い exe やデータを配ってしまわないよう、次のときも作らない。
    - exe の版が csproj と、データの版が translation/VERSION と違う
    - 版は同じでも、exe より新しいソースがある、またはデータの中身が今の訳文や画像と違う
"""
from __future__ import annotations

import argparse
import hashlib
import io
import struct
import sys
import zipfile
from pathlib import Path
from typing import Sequence

sys.path.insert(0, str(Path(__file__).resolve().parent))

from build_data import (  # noqa: E402
    DEFAULT_EXTRA_DIR, DEFAULT_TRANSLATION_DIR, DataVersionError, load_extra_files, load_translations, read_data_version,
)
from build_pack import REPO_ROOT, read_tool_version  # noqa: E402
from r2jp import patchdata, safewrite, textcodec  # noqa: E402

SOURCE_DIR = REPO_ROOT / "src" / "R2JpPatcher"
RELEASE_DIR = SOURCE_DIR / "bin" / "Release"
DIST_DIR = REPO_ROOT / "dist"
TRANSLATION_DIR = DEFAULT_TRANSLATION_DIR
EXTRA_DIR = DEFAULT_EXTRA_DIR
FONT_ROOT = REPO_ROOT / "third_party" / "fonts"
# 原作のデータの拡張子。配布物に入っていてはいけない
FORBIDDEN_SUFFIXES = frozenset({".pack", ".loc", ".cuf", ".esf", ".dds"})
# ZIP に記録する日時は固定する(同じ入力からは同じ ZIP ができるようにするため)
FIXED_TIME = (2026, 1, 1, 0, 0, 0)
# exe の版の情報(VS_FIXEDFILEINFO)の先頭。目印 0xFEEF04BD と構造の版 1.0
_VERSION_INFO_HEAD = struct.pack("<II", 0xFEEF04BD, 0x00010000)


def as_windows_text(path: Path) -> bytes:
    """文書を、メモ帳でそのまま読める形(BOM 付き UTF-8・CRLF 改行)にする。"""
    text = path.read_text(encoding="utf-8").replace("\r\n", "\n").replace("\n", "\r\n")
    return b"\xef\xbb\xbf" + text.encode("utf-8")


def collect_files() -> list[tuple[str, bytes]]:
    """ZIP に入れるファイルを (ZIP の中の名前, 中身) の並びで返す。足りないものがあれば例外にする。"""
    binaries = [
        ("R2JpPatcher.exe", RELEASE_DIR / "R2JpPatcher.exe"),
        ("R2JpPatcher.exe.config", RELEASE_DIR / "R2JpPatcher.exe.config"),
        ("r2jp-data.zip", DIST_DIR / "r2jp-data.zip"),
    ]
    documents = [
        ("README.txt", REPO_ROOT / "README.md"),
        ("LICENSE.txt", REPO_ROOT / "LICENSE"),
        ("THIRD-PARTY-NOTICES.txt", REPO_ROOT / "THIRD-PARTY-NOTICES.md"),
        ("licenses/OFL-BIZUDPGothic.txt", FONT_ROOT / "bizudpgothic" / "OFL.txt"),
        ("licenses/OFL-BIZUDPMincho.txt", FONT_ROOT / "bizudpmincho" / "OFL.txt"),
    ]
    missing = [str(path) for _, path in binaries + documents if not path.is_file()]
    if missing:
        raise FileNotFoundError("配布物に必要なファイルがありません:\n  " + "\n  ".join(missing))
    return [(name, path.read_bytes()) for name, path in binaries] + [(name, as_windows_text(path)) for name, path in documents]


def forbidden_entries(files: list[tuple[str, bytes]]) -> list[str]:
    """原作のデータらしいファイル名を返す(r2jp-data.zip の中も調べる)。"""
    names = [name for name, _ in files]
    for name, content in files:
        if name.endswith(".zip"):
            with zipfile.ZipFile(io.BytesIO(content)) as inner:
                names.extend(f"{name}!{inner_name}" for inner_name in inner.namelist())
    return [name for name in names if Path(name.split("!")[-1]).suffix.lower() in FORBIDDEN_SUFFIXES]


def executable_version(content: bytes) -> str | None:
    """exe に書かれているファイルの版を "1.2.3" の形で返す。版の情報がなければ None。"""
    start = content.find(_VERSION_INFO_HEAD)
    if start < 0 or start + 16 > len(content):
        return None
    high, low = struct.unpack_from("<II", content, start + 8)
    return f"{high >> 16}.{high & 0xFFFF}.{low >> 16}"


def version_problems(executable: bytes, data_version: str, tool_version: str, expected_data_version: str) -> list[str]:
    """入れようとしている exe とデータの版が、いまのソースの版と違えば、その説明を返す。"""
    problems: list[str] = []
    built = executable_version(executable)
    if built != tool_version:
        problems.append(
            f"R2JpPatcher.exe の版は {built or '不明'} ですが、csproj は {tool_version} です。"
            "dotnet build -c Release をやり直してください。"
        )
    if data_version != expected_data_version:
        problems.append(
            f"r2jp-data.zip の版は {data_version or '不明'} ですが、translation/VERSION は {expected_data_version} です。"
            "tools/build_data.py をやり直してください。"
        )
    return problems


def rebuild_problems(data: patchdata.PatchData) -> list[str]:
    """版の番号は同じでも、今のソースや訳文から作り直していない exe とデータがあれば、その説明を返す。"""
    problems: list[str] = []
    built_at = (RELEASE_DIR / "R2JpPatcher.exe").stat().st_mtime
    newer = [
        path.relative_to(SOURCE_DIR).as_posix()
        for path in sorted(SOURCE_DIR.rglob("*"))
        if path.is_file() and path.relative_to(SOURCE_DIR).parts[0] not in ("bin", "obj") and path.stat().st_mtime > built_at
    ]
    if newer:
        problems.append(
            f"R2JpPatcher.exe を作ったあとに変わったソースがあります({newer[0]}{f' など {len(newer)} 個' if len(newer) > 1 else ''})。"
            "dotnet build -c Release をやり直してください。"
        )
    if data.translations != load_translations(TRANSLATION_DIR) or data.extra_files != load_extra_files(EXTRA_DIR):
        problems.append("r2jp-data.zip の中身が、今の訳文か画像と違います。tools/build_data.py をやり直してください。")
    return problems


def main(argv: Sequence[str] = ()) -> int:
    # 受け取る引数はない。--help や打ち間違えた引数を付けて実行したときに、配布物を作り直してしまわないよう断る
    argparse.ArgumentParser(description="配布用の ZIP(dist/R2JpPatcher-<バージョン>.zip)を組み立てる").parse_args(argv)
    version = read_tool_version()
    try:
        files = collect_files()
    except FileNotFoundError as error:
        print(error, file=sys.stderr)
        return 2

    try:
        # 中身が目録どおり揃っているかも、読むときに確かめられる
        data = patchdata.read_patch_data(DIST_DIR / "r2jp-data.zip")
        problems = version_problems(dict(files)["R2JpPatcher.exe"], data.data_version, version, read_data_version()) or rebuild_problems(data)
    except (patchdata.PatchDataError, DataVersionError, textcodec.TranslationFormatError) as error:
        print(error, file=sys.stderr)
        return 1
    if bad := forbidden_entries(files):
        print("原作のデータらしいファイルが含まれています。配布物を作るのをやめます:\n  " + "\n  ".join(bad), file=sys.stderr)
        return 1
    if problems:
        print("古いファイルが混ざっています。配布物を作るのをやめます:\n  " + "\n  ".join(problems), file=sys.stderr)
        return 1

    folder = f"R2JpPatcher-{version}"
    target = DIST_DIR / f"{folder}.zip"
    with safewrite.replace_when_complete(target) as temporary, zipfile.ZipFile(temporary, "w") as archive:
        for name, content in files:
            info = zipfile.ZipInfo(f"{folder}/{name}", date_time=FIXED_TIME)
            # すでに圧縮してあるデータは、そのまま格納する
            info.compress_type = zipfile.ZIP_STORED if name.endswith(".zip") else zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            archive.writestr(info, content)
            print(f"  {name:<34}{len(content):>12,} バイト")
    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    print(f"{target} ({target.stat().st_size / 1e6:.1f} MB)\nSHA-256: {digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
