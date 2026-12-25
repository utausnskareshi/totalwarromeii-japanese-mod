# -*- coding: utf-8 -*-
"""ゲームのどのフォントに、どの日本語書体をどの大きさで足すかの対応。

原作のフォントは 4 系統 37 ファイル:
    la_gioconda_<n>            本文・一般の表示
    la_gioconda_uppercase_<n>  見出し・ボタン(英字は全部大文字で表示される)
    georgia_italic_<n>         解説文・引用(斜体)
    arialunicode_12            入力欄など。最初から日本語の字形を持っているので触らない

原作の書体の使い分け(本文 / 見出し / 解説)を、日本語側でも
ゴシック / ゴシック太字 / 明朝 の使い分けとして再現する。
"""
from __future__ import annotations

import math
import re
from pathlib import Path

from .glyphgen import GlyphStyle

# third_party/fonts からの相対パス
_FACE_BY_FAMILY = {
    "la_gioconda": Path("bizudpgothic") / "BIZUDPGothic-Regular.ttf",
    "la_gioconda_uppercase": Path("bizudpgothic") / "BIZUDPGothic-Bold.ttf",
    "georgia_italic": Path("bizudpmincho") / "BIZUDPMincho-Regular.ttf",
}

# 日本語の全角の大きさ = 元フォントのサイズ × この比率
#   原作の英大文字は「サイズ × 約 0.92」の高さがあり、その 1.27 倍ほどの全角が並んで釣り合う
_SIZE_RATIO = 7 / 6
# これより小さい全角は漢字が潰れて読めないので、下限にする
_MIN_PIXEL_SIZE = 10

_NAME_PATTERN = re.compile(r"^(?P<family>[a-z_]+?)_(?P<size>\d+)$")


def split_font_name(cuf_name: str) -> tuple[str, int]:
    """"la_gioconda_12" を ("la_gioconda", 12) に分ける。"""
    match = _NAME_PATTERN.match(cuf_name)
    if match is None:
        raise ValueError(f"フォント名を解釈できません: {cuf_name}")
    return match.group("family"), int(match.group("size"))


def pixel_size_for(point_size: int) -> int:
    """元フォントのサイズから、日本語の全角の大きさ(ピクセル)を決める。"""
    return max(_MIN_PIXEL_SIZE, math.floor(point_size * _SIZE_RATIO + 0.5))


def style_for(cuf_name: str, font_root: Path) -> GlyphStyle | None:
    """フォント名に対する日本語グリフの描き方を返す。日本語を足さないフォントは None。"""
    family, size = split_font_name(cuf_name)
    face = _FACE_BY_FAMILY.get(family)
    if face is None:
        return None
    return GlyphStyle(font_path=font_root / face, pixel_size=pixel_size_for(size))
