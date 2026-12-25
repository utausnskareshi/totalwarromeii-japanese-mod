# -*- coding: utf-8 -*-
"""文字だけの画像(歴史的会戦の地名ラベル)を、日本語で描き直す。

使い方:
    python -I -X utf8 tools/draw_labels.py [--check] [--sheet 確認用の画像.png]

    指定 translation/images/labels.tsv を読み、translation/images/pack/<pack 内パス> に PNG を書く。
    tools/build_data.py が、translation/images/pack/ の下のファイルをそのまま配布用データに入れる。

    --check   書き出さずに、今ある PNG が指定どおりに描いたものと同じ絵かを確かめる(違えば終了コード 1)
    --sheet   全部のラベルを 1 枚に並べた確認用の画像を作る(緑がかった地の上に置いて、光彩の見え方を確かめる)

描いた PNG はリポジトリに入れる(訳文と同じく、このパッチの成果物)。原作の画像は使わない。
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))

from r2jp import labelart  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parent.parent
SPEC_PATH = REPO_ROOT / "translation" / "images" / "labels.tsv"
OUTPUT_ROOT = REPO_ROOT / "translation" / "images" / "pack"
FONT_ROOT = REPO_ROOT / "third_party" / "fonts"
SHEET_BACKGROUND = (96, 120, 96, 255)
SHEET_COLUMNS = 4
SHEET_CELL = (360, 150)


def same_picture(path: Path, image: Image.Image) -> bool:
    """ファイルの絵が image と同じか(PNG の圧縮の違いは無視して、画素で比べる)。"""
    if not path.is_file():
        return False
    with Image.open(path) as existing:
        return existing.size == image.size and existing.convert("RGBA").tobytes() == image.tobytes()


def make_sheet(images: list[Image.Image]) -> Image.Image:
    """ラベルを格子に並べた確認用の画像を作る(大きすぎるものは枠に合わせて縮める)。"""
    rows = (len(images) + SHEET_COLUMNS - 1) // SHEET_COLUMNS
    sheet = Image.new("RGBA", (SHEET_CELL[0] * SHEET_COLUMNS, SHEET_CELL[1] * rows), SHEET_BACKGROUND)
    for index, image in enumerate(images):
        shown = image.copy()
        shown.thumbnail((SHEET_CELL[0] - 8, SHEET_CELL[1] - 8), Image.LANCZOS)
        x = (index % SHEET_COLUMNS) * SHEET_CELL[0] + (SHEET_CELL[0] - shown.width) // 2
        y = (index // SHEET_COLUMNS) * SHEET_CELL[1] + (SHEET_CELL[1] - shown.height) // 2
        sheet.alpha_composite(shown, (x, y))
    return sheet.convert("RGB")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="文字だけの画像を日本語で描き直す")
    parser.add_argument("--check", action="store_true", help="書き出さずに、今ある PNG と同じ絵になるかを確かめる")
    parser.add_argument("--sheet", type=Path, default=None, help="全部を並べた確認用の画像の出力先")
    args = parser.parse_args(argv)

    try:
        specs = labelart.parse_specs(SPEC_PATH.read_text(encoding="utf-8"), origin=SPEC_PATH.name)
    except (OSError, labelart.LabelSpecError) as error:
        print(f"ラベルの指定を読めません: {error}", file=sys.stderr)
        return 2
    missing = [name for name in labelart.FONT_FILES.values() if not (FONT_ROOT / name).is_file()]
    if missing:
        print(f"フォントがありません: {', '.join(str(FONT_ROOT / name) for name in missing)}", file=sys.stderr)
        return 2

    # 1 枚でも描けないものがあれば何も書き出さないよう、先に全部描く
    try:
        images = [labelart.draw_label(spec, FONT_ROOT) for spec in specs]
    except labelart.LabelSpecError as error:
        print(f"ラベルを描けません: {error}", file=sys.stderr)
        return 2
    different: list[str] = []
    for spec, image in zip(specs, images):
        target = OUTPUT_ROOT / spec.path
        if args.check:
            if not same_picture(target, image):
                different.append(spec.path)
            continue
        target.parent.mkdir(parents=True, exist_ok=True)
        image.save(target, format="PNG", optimize=True)
        print(f"{spec.path:<56}{image.width:>4}x{image.height:<4} {spec.text}")

    # 指定にない PNG が残っていると、そのまま配布用データに入ってしまうので知らせる
    wanted = {(OUTPUT_ROOT / spec.path).resolve() for spec in specs}
    stray = [path for path in sorted(OUTPUT_ROOT.rglob("*")) if path.is_file() and path.resolve() not in wanted]
    for path in stray:
        print(f"指定にないファイルがあります: {path.relative_to(REPO_ROOT)}", file=sys.stderr)

    if args.sheet is not None:
        args.sheet.parent.mkdir(parents=True, exist_ok=True)
        make_sheet(images).save(args.sheet)
    if args.check:
        for path in different:
            print(f"指定どおりに描いた絵と違います(tools/draw_labels.py を実行し直してください): {path}", file=sys.stderr)
        print(f"{len(specs)} 枚を確かめました。" + ("すべて一致。" if not different and not stray else ""))
    return 1 if different or stray else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
