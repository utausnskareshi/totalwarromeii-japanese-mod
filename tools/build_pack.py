# -*- coding: utf-8 -*-
"""自分のゲームの local_en.pack と配布用データから、日本語化 pack を作る(開発用)。

パッチツール(C#)が data\\rome_test.pack として置くものと同じバイト列を作る。
実機での確認用の pack を作るときと、C# 実装の出力と突き合わせるときに使う。
作った pack は原作のデータを含むので配布しない。

使い方:
    python -I -X utf8 tools/build_pack.py --output <出力 pack> [--data ZIP] [--game-dir DIR] [--tool-version X.Y.Z]
"""
from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from r2jp import gamepaths, packfile, patchbuild, patchdata, safewrite  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_DATA = REPO_ROOT / "dist" / "r2jp-data.zip"
PROJECT_FILE = REPO_ROOT / "src" / "R2JpPatcher" / "R2JpPatcher.csproj"


def read_tool_version(project_file: Path = PROJECT_FILE) -> str:
    """パッチツールの版(csproj の Version)を読む。pack の中の記録を C# 側と同じにするため。"""
    match = re.search(r"<Version>([^<]+)</Version>", project_file.read_text(encoding="utf-8"))
    if match is None:
        raise ValueError(f"{project_file} に <Version> がありません。")
    return match.group(1).strip()


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="日本語化 pack を作る(開発用)")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--data", type=Path, default=DEFAULT_DATA)
    parser.add_argument("--game-dir", type=Path, default=None)
    parser.add_argument("--tool-version", default=None, help="pack に記録するツールの版(既定は csproj の Version)")
    args = parser.parse_args(argv)

    game_dir: Path | None = args.game_dir or gamepaths.find_game_dir()
    if game_dir is None or not gamepaths.is_rome2_dir(game_dir):
        print("ROME II のインストール先が見つかりません。--game-dir で指定してください。", file=sys.stderr)
        return 2
    if args.output.resolve().is_relative_to(game_dir.resolve()):
        # local_en.pack などを指定して、元からあるファイルを上書きしてしまわないように
        print(f"--output に、ゲームのフォルダの中は指定できません: {args.output}", file=sys.stderr)
        return 2

    try:
        built = patchbuild.build_overlay_pack(
            game_dir / gamepaths.ENGLISH_PACK,
            patchdata.read_patch_data(args.data),
            args.tool_version or read_tool_version(),
        )
    except (patchbuild.PatchBuildError, patchdata.PatchDataError, packfile.PackFormatError) as error:
        print(str(error), file=sys.stderr)
        return 1

    args.output.parent.mkdir(parents=True, exist_ok=True)
    with safewrite.replace_when_complete(args.output) as temporary:
        temporary.write_bytes(packfile.build_pack(built.header, built.files))
    info = built.info
    print(
        f"{args.output} ({args.output.stat().st_size / 1e6:.1f} MB, {len(built.files)} ファイル)\n"
        f"  日本語に置き換え {info.translated_rows} 行 / 訳文なし {info.untranslated_rows} 行 / "
        f"原文が変わっていて見送り {info.stale_rows} 行 / フォント {info.fonts} 個"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
