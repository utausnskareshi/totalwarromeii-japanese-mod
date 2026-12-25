# -*- coding: utf-8 -*-
"""配布用の日本語グリフデータ(フォント 1 個ぶん)の読み書き。

パッチツール(C#)は、利用者の PC にある元の .cuf にこのデータのグリフを足して
日本語入りの .cuf を作る。元の .cuf そのもの(原作のデータ)は配布物に含めない。

形式(リトルエンディアン):

    0x00  4   マジック "R2JG"
    0x04  2   バージョン(1)
    0x06  2   行の高さ(追加先のフォントと一致していること)
    0x08  4   グリフ数 n
    0x0C  4   ビットマップ領域のバイト数
    0x10  6n  グリフごとの [u16 文字コード, u8 フラグ, u8 送り幅, u8 幅, u8 高さ]
    +     ... ビットマップ(幅×高さ バイトをグリフ順に連結)

グリフは文字コードの昇順に並べる。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass
from typing import Mapping

from .cuffont import CufGlyph

MAGIC = b"R2JG"
VERSION = 1
_HEADER = struct.Struct("<4sHHII")
_RECORD = struct.Struct("<HBBBB")


class GlyphDataError(ValueError):
    """グリフデータの内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class GlyphSet:
    """フォント 1 個に追加するグリフの集合。"""

    line_height: int
    glyphs: Mapping[int, CufGlyph]   # 文字コード → グリフ


def build_glyph_data(glyph_set: GlyphSet) -> bytes:
    """グリフの集合を配布用のバイト列にする。"""
    codepoints = sorted(glyph_set.glyphs)
    records = bytearray()
    bitmaps: list[bytes] = []
    for codepoint in codepoints:
        glyph = glyph_set.glyphs[codepoint]
        if len(glyph.bitmap) != glyph.width * glyph.height:
            raise GlyphDataError(f"U+{codepoint:04X} のビットマップ長が 幅×高さ と合いません")
        records += _RECORD.pack(codepoint, glyph.flag, glyph.advance, glyph.width, glyph.height)
        bitmaps.append(glyph.bitmap)
    bitmap_block = b"".join(bitmaps)
    header = _HEADER.pack(MAGIC, VERSION, glyph_set.line_height, len(codepoints), len(bitmap_block))
    return b"".join([header, bytes(records), bitmap_block])


def parse_glyph_data(data: bytes) -> GlyphSet:
    """配布用のバイト列をグリフの集合に戻す。"""
    if len(data) < _HEADER.size:
        raise GlyphDataError("グリフデータがヘッダの途中で終わっています")
    magic, version, line_height, count, bitmap_size = _HEADER.unpack_from(data, 0)
    if magic != MAGIC or version != VERSION:
        raise GlyphDataError(f"グリフデータの形式が違います (magic = {magic!r}, version = {version})")
    bitmap_start = _HEADER.size + _RECORD.size * count
    if len(data) != bitmap_start + bitmap_size:
        raise GlyphDataError("グリフデータの長さがヘッダの値と合いません")

    glyphs: dict[int, CufGlyph] = {}
    position = bitmap_start
    previous = -1
    for index in range(count):
        codepoint, flag, advance, width, height = _RECORD.unpack_from(data, _HEADER.size + _RECORD.size * index)
        if codepoint <= previous:
            raise GlyphDataError(f"グリフが文字コードの昇順に並んでいません (U+{previous:04X} の次が U+{codepoint:04X})")
        previous = codepoint
        size = width * height
        glyphs[codepoint] = CufGlyph(flag, advance, width, height, data[position: position + size])
        position += size
    if position != len(data):
        raise GlyphDataError("グリフのビットマップ合計がヘッダの値と合いません")
    return GlyphSet(line_height, glyphs)
