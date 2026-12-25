# -*- coding: utf-8 -*-
"""配布用データファイル(r2jp-data.zip)を作る。

    訳文(translation/text/*.tsv)   → 折り返し位置を入れて text/ に格納
    日本語フォント(third_party/fonts) → ゲームの各フォントに合わせて描いて glyphs/ に格納
    描き直した画像(translation/images/pack/) → そのまま files/ に格納(tools/draw_labels.py が描く)

グリフを描くには、追加先のフォントの行の高さとベースラインが必要なので、
先に tools/extract_source.py で自分のゲームから work/ に取り出しておくこと。

訳文データの版は translation/VERSION に書く。パッチツールは、適用済みの版と違う版のデータを見つけると
「適用し直す」を勧めるので、訳文を変えて配布するときは版を上げること。

訳文が 1 行もないときと、グリフを足すフォントが 1 つもないときは、中身の欠けたデータを配ってしまわないよう、
何も書き出さずに終了コード 2 で終わる。

使い方:
    python -I -X utf8 tools/build_data.py [--translation-dir DIR] [--output ZIP]
                                          [--data-version X.Y.Z] [--game-version X.Y.Z]
"""
from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from r2jp import charset, cuffont, fontplan, glyphdata, glyphgen, linebreak, patchdata, textcodec  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_TRANSLATION_DIR = REPO_ROOT / "translation" / "text"
DEFAULT_OUTPUT = REPO_ROOT / "dist" / "r2jp-data.zip"
DEFAULT_EXTRA_DIR = REPO_ROOT / "translation" / "images" / "pack"
SOURCE_FONT_DIR = REPO_ROOT / "work" / "source" / "font"
FONT_ROOT = REPO_ROOT / "third_party" / "fonts"
DATA_VERSION_PATH = REPO_ROOT / "translation" / "VERSION"
_VERSION = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+")


class DataVersionError(ValueError):
    """訳文データの版を読めない。"""


def read_data_version(path: Path = DATA_VERSION_PATH) -> str:
    """訳文データの版(translation/VERSION の 1 行目)を読む。"""
    try:
        version = path.read_text(encoding="utf-8").strip()
    except OSError as error:
        raise DataVersionError(f"{path} を読めません({error})。訳文データの版を 1.2.3 の形で書いてください。") from error
    if not _VERSION.fullmatch(version):
        raise DataVersionError(f"{path} の内容「{version}」が、1.2.3 の形の版ではありません。")
    return version


def load_translations(directory: Path) -> dict[str, tuple[textcodec.Translation, ...]]:
    """訳文ファイルを読み、折り返し位置を入れた形にして返す(表名 → 訳文)。"""
    tables: dict[str, tuple[textcodec.Translation, ...]] = {}
    for path in sorted(directory.glob("*.tsv")):
        rows = textcodec.parse_translations(path.read_text(encoding="utf-8"), origin=path.name)
        tables[path.stem] = tuple(
            textcodec.Translation(row.key, row.source_hash, linebreak.insert_break_opportunities(row.text))
            for row in rows
        )
    return tables


def load_extra_files(directory: Path) -> dict[str, bytes]:
    """pack にそのまま足すファイルを読む(pack 内パス("/" 区切り)→ 中身)。フォルダが無ければ空。"""
    if not directory.is_dir():
        return {}
    return {
        path.relative_to(directory).as_posix(): path.read_bytes()
        for path in sorted(directory.rglob("*"))
        if path.is_file()
    }


def build_glyph_set(
    cuf_path: Path, wanted: frozenset[int], supported_cache: dict[Path, frozenset[int]]
) -> tuple[glyphdata.GlyphSet, int, int] | None:
    """フォント 1 個ぶんのグリフを描く。(グリフ, 上下が欠けた文字数, 収録がなく描けなかった文字数) を返す。"""
    style = fontplan.style_for(cuf_path.stem, FONT_ROOT)
    if style is None:
        return None
    font = cuffont.parse_cuf(cuf_path.read_bytes())
    if style.font_path not in supported_cache:
        supported_cache[style.font_path] = glyphgen.supported_codepoints(style.font_path)
    supported = supported_cache[style.font_path]

    codepoints = charset.codepoints_to_add(font, wanted, supported)
    missing = sum(1 for codepoint in wanted if codepoint >= 0x2E80 and codepoint not in supported)
    face = glyphgen.load_face(style)
    rendered = {
        codepoint: glyphgen.render_glyph(face, chr(codepoint), font.line_height, font.ascent, style)
        for codepoint in codepoints
    }
    clipped = sum(1 for item in rendered.values() if item.clipped_rows > 0)
    glyphs = {codepoint: item.glyph for codepoint, item in rendered.items()}
    return glyphdata.GlyphSet(font.line_height, glyphs), clipped, missing


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="配布用データ r2jp-data.zip を作る")
    parser.add_argument("--translation-dir", type=Path, default=DEFAULT_TRANSLATION_DIR)
    parser.add_argument("--extra-dir", type=Path, default=DEFAULT_EXTRA_DIR, help="pack にそのまま足すファイルの置き場所")
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--data-version", default=None, help="訳文データの版(省略すると translation/VERSION)")
    parser.add_argument("--game-version", default="2.4.4")
    args = parser.parse_args(argv)

    try:
        data_version = args.data_version or read_data_version()
    except DataVersionError as error:
        print(error, file=sys.stderr)
        return 2
    if not SOURCE_FONT_DIR.is_dir():
        print(f"{SOURCE_FONT_DIR} がありません。先に tools/extract_source.py を実行してください。", file=sys.stderr)
        return 2

    translations = load_translations(args.translation_dir)
    row_count = sum(len(rows) for rows in translations.values())
    if row_count == 0:
        print(f"{args.translation_dir} に訳文がありません。フォルダの指定を確かめてください。", file=sys.stderr)
        return 2
    used = charset.codepoints_in_texts(row.text for rows in translations.values() for row in rows)
    wanted = charset.base_codepoints() | used
    print(f"訳文: {len(translations)} 表 {row_count} 行 / 追加を検討する文字: {len(wanted)} 種")

    glyph_sets: dict[str, glyphdata.GlyphSet] = {}
    supported_cache: dict[Path, frozenset[int]] = {}
    total_bytes = 0
    for cuf_path in sorted(SOURCE_FONT_DIR.glob("*.cuf")):
        built = build_glyph_set(cuf_path, wanted, supported_cache)
        if built is None:
            print(f"  {cuf_path.stem:<28} 対象外")
            continue
        glyph_set, clipped, missing = built
        glyph_sets[cuf_path.stem] = glyph_set
        size = sum(len(glyph.bitmap) for glyph in glyph_set.glyphs.values())
        total_bytes += size
        style = fontplan.style_for(cuf_path.stem, FONT_ROOT)
        assert style is not None
        print(
            f"  {cuf_path.stem:<28} {style.font_path.stem:<22} {style.pixel_size:>2}px "
            f"グリフ {len(glyph_set.glyphs):>5} / 上下欠け {clipped:>3} / 未収録 {missing:>3} / {size / 1e6:6.2f} MB"
        )

    if not glyph_sets:
        print(f"{SOURCE_FONT_DIR} に日本語を足せるフォントがありません。先に tools/extract_source.py を実行してください。", file=sys.stderr)
        return 2

    extra_files = load_extra_files(args.extra_dir)
    print(f"そのまま足すファイル: {len(extra_files)} 個 / {sum(map(len, extra_files.values())) / 1e6:.2f} MB")
    try:
        patchdata.write_patch_data(
            args.output,
            patchdata.PatchData(data_version, args.game_version, glyph_sets, translations, extra_files),
        )
    except patchdata.PatchDataError as error:
        print(error, file=sys.stderr)
        return 2
    print(f"ビットマップ合計 {total_bytes / 1e6:.1f} MB → {args.output} ({args.output.stat().st_size / 1e6:.1f} MB)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
