# -*- coding: utf-8 -*-
"""TrueType フォントから、.cuf に追加する日本語グリフを描画する。

ゲームのフォントは「1 文字 = 行の高さぶんの縦長ビットマップ」で、文字はペン位置から
右へ描かれ、幅と送り幅が等しい(原作の全フォントで確認)。日本語グリフも同じ規約で作る。

    - ビットマップの高さは元フォントの行の高さに合わせる
    - ベースライン(上端から ascent 行目)を元フォントと揃える
    - インクが送り幅からはみ出す文字は、はみ出しぶんだけ幅を広げる(欠けさせない)
    - 大きさによっては、細い横棒が画素の格子に合わせる処理(ヒンティング)で消えて、
      真っ白になる(BIZ UDP ゴシック 16px の「―」など)。そのときは 1 段大きく描き直す
"""
from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

from .cuffont import FLAG_SPACE, CufGlyph

# 幅と送り幅は 1 バイトで持つ
_MAX_METRIC = 255

ZERO_WIDTH_SPACE = "\u200b"
IDEOGRAPHIC_SPACE = "\u3000"

# 線が消えてしまう文字を描き直すとき、本来の大きさから何段(ピクセル)まで大きくしてよいか
_MAX_SIZE_BUMP = 2


class GlyphRenderError(ValueError):
    """グリフを .cuf の制約内で描けないときの例外。"""


@dataclass(frozen=True)
class GlyphStyle:
    """日本語グリフの描き方。"""

    font_path: Path         # TrueType フォント
    pixel_size: int         # 全角 1 文字の大きさ(ピクセル)
    baseline_shift: int = 0  # ベースラインを下げる量(負で上げる)
    extra_advance: int = 0   # 字間に足すピクセル数
    stroke_width: int = 0    # 太らせる量(0 で元の太さ)


@dataclass(frozen=True)
class RenderedGlyph:
    """描画結果。はみ出しの有無は品質確認のために持つ。"""

    glyph: CufGlyph
    clipped_rows: int   # 行の高さに収まらず欠けた行数(上下の合計)


def load_face(style: GlyphStyle) -> ImageFont.FreeTypeFont:
    """描画用にフォントを開く。文字の並べ替えや合字をしない BASIC レイアウトを使う。"""
    return ImageFont.truetype(str(style.font_path), style.pixel_size, layout_engine=ImageFont.Layout.BASIC)


def supported_codepoints(font_path: Path) -> frozenset[int]:
    """フォントが収録している文字コードの集合を返す。

    FreeType は未収録の文字にも代替グリフ(豆腐)を描いてしまうので、
    描く前にこの集合で収録の有無を確かめる。
    """
    from fontTools.ttLib import TTFont

    with TTFont(str(font_path), lazy=True) as font:
        cmap = font.getBestCmap()
    return frozenset(cmap) if cmap else frozenset()


def render_glyph(
    face: ImageFont.FreeTypeFont, char: str, line_height: int, ascent: int, style: GlyphStyle
) -> RenderedGlyph:
    """1 文字を描いて .cuf のグリフにする。

    本来の大きさで何も見えなくなる文字は、見えるようになるまで 1 段ずつ大きくして描き直す。

    Raises:
        GlyphRenderError: 大きくしても何も見えない場合や、幅が .cuf に書ける範囲を超える場合。
    """
    rendered = _draw_glyph(face, char, line_height, ascent, style)
    if _is_blank_by_design(char) or any(rendered.glyph.bitmap):
        return rendered
    for bump in range(1, _MAX_SIZE_BUMP + 1):
        larger = _draw_glyph(face.font_variant(size=face.size + bump), char, line_height, ascent, style)
        if any(larger.glyph.bitmap):
            return larger
    raise GlyphRenderError(f"U+{ord(char):04X} は、{face.size}px から {_MAX_SIZE_BUMP} 段大きくしても何も見えません")


def _is_blank_by_design(char: str) -> bool:
    """もともと何も描かない文字(空白類と、折り返し位置の目印)かを返す。"""
    return char == ZERO_WIDTH_SPACE or char.isspace()


def _draw_glyph(
    face: ImageFont.FreeTypeFont, char: str, line_height: int, ascent: int, style: GlyphStyle
) -> RenderedGlyph:
    """渡されたフォントの大きさのまま 1 文字を描く。"""
    if char == ZERO_WIDTH_SPACE:
        # 原作の arialunicode と同じ形(幅 0・送り幅 0・高さは行の高さ)
        return RenderedGlyph(CufGlyph(line_height, 0, 0, line_height, b""), 0)

    advance = max(1, round(face.getlength(char))) + style.extra_advance
    if char == IDEOGRAPHIC_SPACE:
        # 全角空白は、原作の半角空白と同じ「ビットマップなしの空白類」として持つ
        _check_metric(char, advance)
        return RenderedGlyph(CufGlyph(FLAG_SPACE, advance, 0, 0, b""), 0)

    baseline = ascent + style.baseline_shift
    # anchor="ls" の原点はベースライン左端。left が負なら原点より左にインクがある
    left, top, right, bottom = face.getbbox(char, anchor="ls", stroke_width=style.stroke_width)
    shift_right = max(0, -left)
    width = max(advance + shift_right, right + shift_right)
    _check_metric(char, width)

    image = Image.new("L", (width, line_height), 0)
    ImageDraw.Draw(image).text(
        (shift_right, baseline), char, font=face, fill=255, anchor="ls",
        stroke_width=style.stroke_width, stroke_fill=255,
    )
    clipped = max(0, -(baseline + top)) + max(0, baseline + bottom - line_height)
    return RenderedGlyph(CufGlyph(line_height, width, width, line_height, image.tobytes()), clipped)


def _check_metric(char: str, value: int) -> None:
    """幅・送り幅が .cuf に書ける範囲かを確かめる。"""
    if value > _MAX_METRIC:
        raise GlyphRenderError(f"U+{ord(char):04X} の幅 {value} が上限 {_MAX_METRIC} を超えています")
