# -*- coding: utf-8 -*-
"""フォントに追加する文字の集合を決める。

方針:
    - かな・記号・全角英数・JIS 第 1 水準漢字は、訳文で使っていなくても入れる
      (将軍名などをゲーム内で入力するときに使えるようにするため)
    - 第 1 水準にない漢字や記号は、訳文で実際に使っているものだけ足す
    - 元のフォントが自前の字形を持つ欧文記号は上書きしない(英字の見た目を変えない)
"""
from __future__ import annotations

from typing import Iterable, Iterator

from .cuffont import NO_GLYPH, RAW_INVALID, CufFont

ZERO_WIDTH_SPACE = 0x200B

# JIS X 0208 の区。1〜2 = 記号、3 = 全角英数、4 = ひらがな、5 = カタカナ、16〜47 = 第 1 水準漢字
_SYMBOL_ROWS = (1, 2)
_ALNUM_KANA_ROWS = (3, 4, 5)
_LEVEL1_KANJI_ROWS = tuple(range(16, 48))

# Windows の日本語入力が JIS とは別の文字コードで出す記号など、JIS の表から漏れるもの
_EXTRA_CODEPOINTS = (
    0x200B,                          # ゼロ幅スペース(折り返し位置の指定に使う)
    0x2014,                          # —
    0x2225,                          # ∥
    0x3094, 0x30F4, 0x30F5, 0x30F6,  # ゔ ヴ ヵ ヶ
    0x309B, 0x309C,                  # ゛ ゜
    0xFF0D, 0xFF5E,                  # － ～
    0xFFE0, 0xFFE1, 0xFFE2, 0xFFE3, 0xFFE5,  # ￠ ￡ ￢ ￣ ￥
)

# 元のフォントが字形を持っていても、日本語の組版に合わせて日本語フォントの字形に替える文字
#   … と ‥ は、欧文フォントだと下付き、日本語フォントだと中央に置かれる
#   ― は 2 つ並べて 1 本の線に見せるが、欧文フォントだと左右に余白があり「- -」のように離れる
_ALWAYS_REPLACE = frozenset({0x2015, 0x2025, 0x2026})

# これより前の文字コードは欧文の領域。元のフォントが字形を持つなら触らない
_CJK_START = 0x2E80
# 欧文領域のうち Latin-1 までは、日本語フォントの字形に替える理由がないので常に対象外
_LATIN1_END = 0x0100


def jis_row_codepoints(rows: Iterable[int]) -> Iterator[int]:
    """JIS X 0208 の指定した区に含まれる文字のコードを返す。"""
    for row in rows:
        for cell in range(1, 95):
            try:
                char = bytes((0xA0 + row, 0xA0 + cell)).decode("euc_jp")
            except UnicodeDecodeError:
                continue  # 未定義の点
            if len(char) == 1:
                yield ord(char)


def base_codepoints() -> frozenset[int]:
    """訳文に関係なく常に入れる文字の集合。"""
    return frozenset(jis_row_codepoints(_SYMBOL_ROWS + _ALNUM_KANA_ROWS + _LEVEL1_KANJI_ROWS)) | frozenset(_EXTRA_CODEPOINTS)


def codepoints_in_texts(texts: Iterable[str]) -> frozenset[int]:
    """訳文に現れる文字のうち、フォントへの追加を検討する範囲(欧文領域より後ろ)のものを返す。"""
    return frozenset(ord(char) for text in texts for char in text if ord(char) >= _LATIN1_END)


def has_own_glyph(font: CufFont, codepoint: int) -> bool:
    """元のフォントが、その文字のための字形を持っているかを返す。

    ゲームのフォントは、字形を持たない文字に「その後ろで最初に字形を持つ文字」の字形を割り当てて、
    文字表の穴を埋めている。たとえば「―」(U+2015)は「‘」(U+2018)の字形を指していて、
    そのまま使うと画面に「‘」が出る。すぐ後ろの文字と同じ字形を指している文字は穴埋めなので、
    自前の字形を持たないとみなす(穴埋めの並びの最後の 1 文字だけが、その字形の持ち主)。
    """
    index = font.mapping[codepoint]
    if index in (NO_GLYPH, RAW_INVALID):
        return False
    return index not in font.mapping[codepoint + 1:codepoint + 2]


def codepoints_to_add(font: CufFont, wanted: Iterable[int], supported: frozenset[int]) -> tuple[int, ...]:
    """wanted のうち、このフォントに実際に追加する文字を昇順で返す。

    Args:
        font: 追加先の元フォント。
        wanted: 追加したい文字(base_codepoints と訳文の文字の和集合)。
        supported: 日本語フォントが収録している文字。
    """
    def should_add(codepoint: int) -> bool:
        if codepoint == ZERO_WIDTH_SPACE:
            return True  # 字形を描かず幅 0 のグリフを作るので、日本語フォントの収録は問わない
        if codepoint < _LATIN1_END or codepoint > 0xFFFF or codepoint not in supported:
            return False
        if codepoint in _ALWAYS_REPLACE or codepoint >= _CJK_START:
            return True
        return not has_own_glyph(font, codepoint)

    return tuple(sorted(codepoint for codepoint in set(wanted) if should_add(codepoint)))
