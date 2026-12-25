# -*- coding: utf-8 -*-
"""自分の PC に入っているゲームから、翻訳作業に必要な原文とフォントを work/ に取り出す。

取り出したものは原作のデータなので、work/ は .gitignore で除外してあり、
リポジトリにも配布物にも含めない。

使い方:
    python -I -X utf8 tools/extract_source.py [--game-dir <ROME II のフォルダ>] [--verify]

    --verify を付けると、取り出したファイルを読み書き往復して元とバイト一致するかも確認する
    (形式の理解が今のゲームのバージョンでも正しいことの検査)。
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from r2jp import cuffont, gamepaths, locfile, packfile, safewrite  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parent.parent
WORK_DIR = REPO_ROOT / "work"


def _escape(text: str) -> str:
    """TSV の 1 セルに収まるよう、制御文字を見える形に直す。"""
    return text.replace("\\", "\\\\").replace("\t", "\\t").replace("\r", "\\r").replace("\n", "\\n")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="ROME II の英語テキストとフォントを work/ に取り出す")
    parser.add_argument("--game-dir", type=Path, default=None, help="ROME II のインストール先(省略時は自動検出)")
    parser.add_argument("--verify", action="store_true", help="読み書き往復でバイト一致するか確認する")
    args = parser.parse_args(argv)

    game_dir: Path | None = args.game_dir or gamepaths.find_game_dir()
    if game_dir is None or not gamepaths.is_rome2_dir(game_dir):
        print("ROME II のインストール先が見つかりません。--game-dir で指定してください。", file=sys.stderr)
        return 2

    pack_path = game_dir / gamepaths.ENGLISH_PACK
    header, entries = packfile.read_pack_index(pack_path)
    print(f"pack: {pack_path} 種別={header.pack_type.name} ファイル数={len(entries)}")

    source_dir = WORK_DIR / "source"
    rows: list[str] = []
    mismatches: list[str] = []
    files: list[tuple[str, bytes]] = []
    for path, data in packfile.iter_pack_files(pack_path, entries):
        files.append((path, data))
        target = source_dir / Path(*path.split("\\"))
        if source_dir.resolve() not in target.resolve().parents:
            raise ValueError(f"pack 内パスが取り出し先の外を指しています: {path}")
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)

        lowered = path.lower()
        if lowered.endswith(".loc"):
            version, loc_entries = locfile.parse_loc(data)
            table = Path(path.split("\\")[-1]).stem
            rows.extend(f"{table}\t{entry.key}\t{_escape(entry.text)}" for entry in loc_entries)
            if args.verify and locfile.build_loc(loc_entries, version) != data:
                mismatches.append(path)
        elif lowered.endswith(".cuf") and args.verify:
            if cuffont.build_cuf(cuffont.parse_cuf(data)) != data:
                mismatches.append(path)

    # 全テキストを 1 枚の表にしたもの(table, key, text)。翻訳作業の入力に使う。
    tsv_path = WORK_DIR / "source_en.tsv"
    safewrite.write_text(tsv_path, "\n".join(rows) + "\n")
    print(f"取り出し先: {source_dir}")
    print(f"原文の表: {tsv_path} ({len(rows)} 行)")

    if args.verify:
        if packfile.build_pack(header, files) != pack_path.read_bytes():
            mismatches.append("(pack 全体)")
        if mismatches:
            print("読み書き往復で一致しなかったもの:", *mismatches, sep="\n  ", file=sys.stderr)
            return 1
        print("読み書き往復: すべてバイト一致")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
