# -*- coding: utf-8 -*-
""".cuf(ROME II のビットマップフォント)の読み書きとグリフの追加。

形式(原作の 37 ファイルを読み書き往復してバイト一致を確認済み):

    0x00  4        マジック "CUF0"(カーニングあり) / "CUF1"(カーニングなし)
    0x04  2 x 11   フォント全体の値(下の PROP_* を参照)
    0x1A  2        グリフ数 n
    0x1C  4        ビットマップ領域のバイト数
    0x20  2 x 65536  文字(U+0000〜U+FFFF)→ グリフ番号の表
                     値が n のとき「グリフなし」。U+0000 だけは 0xFFFF
    +     4 x n    グリフごとの [フラグ, 送り幅, 幅, 高さ]
    +     4 x n    グリフごとのビットマップ位置(幅×高さの累積。空グリフも累積値を持つ)
    +     ...      8bit 濃度のビットマップ(行優先・無圧縮)
    +     ...      末尾ブロック
                     CUF0: u16 個数 350, u16 開始文字 0x21, 350×350 バイトのカーニング行列
                     CUF1: 6 バイト

    グリフのフラグ: 通常のグリフは行の高さと同じ値、空白類は 0x80、U+2028 は 0。
    通常のグリフは幅と送り幅が等しく、高さは必ず行の高さ(上下の余白もビットマップに含む)。

    カーニング行列は「文字コード - 0x21」を添字にする(行 = 先行文字、列 = 後続文字、
    値 = その組のときの先行文字の送り幅)。対象は U+0021〜U+017E だけなので、
    日本語のグリフを足しても影響を受けない。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass, replace
from typing import Mapping

MAGIC_WITH_KERNING = b"CUF0"
MAGIC_WITHOUT_KERNING = b"CUF1"

TABLE_SIZE = 0x10000          # 文字 → グリフ番号の表の件数(BMP のみ)
_HEADER_SIZE = 0x20
_RECORD_START = _HEADER_SIZE + TABLE_SIZE * 2

NO_GLYPH = -1                 # 表の値: グリフなし(ファイル上はグリフ数 n で表す)
RAW_INVALID = 0xFFFF          # 表の値: U+0000 に入っている特殊値(そのまま書き戻す)

FLAG_SPACE = 0x80             # 空白類のグリフ(ビットマップなし)

# props の添字(意味は原作フォントの値と実測から推定)
PROP_EM_ADVANCE = 0           # 'M' の送り幅
PROP_LINE_HEIGHT = 1          # 行の高さ(= PROP_V_SIZE)
PROP_POINT_SIZE = 2           # ファイル名に付いているサイズ
PROP_ASCENT = 5               # 上端からベースラインまでの行数
PROP_DESCENT = 6              # ベースラインから下端までの行数
PROP_SPACE_ADVANCE = 7        # 空白の送り幅
PROP_H_SIZE = 9
PROP_V_SIZE = 10

_MAX_GLYPHS = 0xFFFE          # 0xFFFF は特殊値に使われているため


class CufFormatError(ValueError):
    """.cuf の内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class CufGlyph:
    """グリフ 1 個。"""

    flag: int       # レコードの 1 バイト目
    advance: int    # 送り幅(次の文字までのピクセル数)
    width: int      # ビットマップの幅
    height: int     # ビットマップの高さ
    bitmap: bytes   # width × height バイト。0 = 透明、255 = 不透明


@dataclass(frozen=True)
class CufFont:
    """.cuf 1 ファイルの内容。"""

    magic: bytes
    props: tuple[int, ...]       # ヘッダの u16 × 11
    mapping: tuple[int, ...]     # 65536 件。グリフ番号、NO_GLYPH、RAW_INVALID のいずれか
    glyphs: tuple[CufGlyph, ...]
    tail: bytes                  # 末尾ブロック(カーニング等)。解釈せずそのまま保持する

    @property
    def line_height(self) -> int:
        return self.props[PROP_LINE_HEIGHT]

    @property
    def ascent(self) -> int:
        return self.props[PROP_ASCENT]

    @property
    def descent(self) -> int:
        return self.props[PROP_DESCENT]

    @property
    def point_size(self) -> int:
        return self.props[PROP_POINT_SIZE]


def parse_cuf(data: bytes) -> CufFont:
    """.cuf のバイト列を構造に分解する。

    ビットマップ位置が「幅×高さの累積」になっていることも検証する。書き出し側が
    その規則で位置を作り直すため、規則に合わないファイルは受け付けない。
    """
    magic = data[:4]
    if magic not in (MAGIC_WITH_KERNING, MAGIC_WITHOUT_KERNING):
        raise CufFormatError(f".cuf のマジックが一致しません (先頭 = {magic!r})")
    if len(data) < _RECORD_START:
        raise CufFormatError(".cuf が文字表の途中で終わっています")

    props = struct.unpack_from("<11H", data, 4)
    (count,) = struct.unpack_from("<H", data, 0x1A)
    (bitmap_size,) = struct.unpack_from("<I", data, 0x1C)
    raw_table = struct.unpack_from(f"<{TABLE_SIZE}H", data, _HEADER_SIZE)

    offset_start = _RECORD_START + 4 * count
    bitmap_start = offset_start + 4 * count
    bitmap_end = bitmap_start + bitmap_size
    if bitmap_end > len(data):
        raise CufFormatError(".cuf がビットマップ領域の途中で終わっています")
    offsets = struct.unpack_from(f"<{count}I", data, offset_start)

    glyphs: list[CufGlyph] = []
    expected_offset = 0
    for index in range(count):
        flag, advance, width, height = data[_RECORD_START + 4 * index: _RECORD_START + 4 * index + 4]
        if offsets[index] != expected_offset:
            raise CufFormatError(
                f"グリフ {index} のビットマップ位置が想定と違います ({offsets[index]} != {expected_offset})"
            )
        size = width * height
        start = bitmap_start + expected_offset
        glyphs.append(CufGlyph(flag, advance, width, height, data[start: start + size]))
        expected_offset += size
    if expected_offset != bitmap_size:
        raise CufFormatError(f"ビットマップ領域のサイズが合いません ({expected_offset} != {bitmap_size})")

    mapping = tuple(_decode_table_value(value, count, codepoint) for codepoint, value in enumerate(raw_table))
    return CufFont(magic, tuple(props), mapping, tuple(glyphs), data[bitmap_end:])


def build_cuf(font: CufFont) -> bytes:
    """構造から .cuf のバイト列を組み立てる。"""
    count = len(font.glyphs)
    if count > _MAX_GLYPHS:
        raise CufFormatError(f"グリフ数が上限を超えています ({count} > {_MAX_GLYPHS})")
    if len(font.props) != 11 or len(font.mapping) != TABLE_SIZE:
        raise CufFormatError("props は 11 件、mapping は 65536 件でなければなりません")

    records = bytearray()
    offsets: list[int] = []
    bitmaps: list[bytes] = []
    position = 0
    for index, glyph in enumerate(font.glyphs):
        if not (0 <= glyph.flag <= 255 and 0 <= glyph.advance <= 255 and 0 <= glyph.width <= 255 and 0 <= glyph.height <= 255):
            raise CufFormatError(f"グリフ {index} の値が 1 バイトに収まりません: {glyph.flag}, {glyph.advance}, {glyph.width}, {glyph.height}")
        if len(glyph.bitmap) != glyph.width * glyph.height:
            raise CufFormatError(f"グリフ {index} のビットマップ長が 幅×高さ と合いません")
        records += bytes((glyph.flag, glyph.advance, glyph.width, glyph.height))
        offsets.append(position)
        bitmaps.append(glyph.bitmap)
        position += len(glyph.bitmap)

    table = [_encode_table_value(value, count, codepoint) for codepoint, value in enumerate(font.mapping)]
    return b"".join([
        font.magic,
        struct.pack("<11H", *font.props),
        struct.pack("<H", count),
        struct.pack("<I", position),
        struct.pack(f"<{TABLE_SIZE}H", *table),
        bytes(records),
        struct.pack(f"<{count}I", *offsets),
        *bitmaps,
        font.tail,
    ])


def add_glyphs(font: CufFont, additions: Mapping[int, CufGlyph]) -> CufFont:
    """文字コード → グリフ の対応を追加した新しいフォントを返す(元のフォントは変更しない)。

    追加するグリフは既存グリフの後ろに並べる。既存の文字に割り当てがあっても、
    additions に含まれる文字は新しいグリフに付け替える。
    """
    glyphs = list(font.glyphs)
    mapping = list(font.mapping)
    for codepoint in sorted(additions):
        if not 0 < codepoint < TABLE_SIZE:
            raise CufFormatError(f"追加できない文字コードです: U+{codepoint:04X}")
        mapping[codepoint] = len(glyphs)
        glyphs.append(additions[codepoint])
    return replace(font, mapping=tuple(mapping), glyphs=tuple(glyphs))


def _decode_table_value(value: int, count: int, codepoint: int) -> int:
    """ファイル上の表の値を、グリフ番号 / NO_GLYPH / RAW_INVALID に直す。"""
    if value < count:
        return value
    if value == count:
        return NO_GLYPH
    if value == RAW_INVALID:
        return RAW_INVALID
    raise CufFormatError(f"U+{codepoint:04X} の表の値が範囲外です ({value}, グリフ数 {count})")


def _encode_table_value(value: int, count: int, codepoint: int) -> int:
    """グリフ番号 / NO_GLYPH / RAW_INVALID を、ファイル上の表の値に直す。"""
    if value == NO_GLYPH:
        return count
    if value == RAW_INVALID or 0 <= value < count:
        return value
    raise CufFormatError(f"U+{codepoint:04X} のグリフ番号が範囲外です ({value}, グリフ数 {count})")
