# -*- coding: utf-8 -*-
"""訳文ファイル(TSV)の読み書きと、原文の変更を検知するためのハッシュ。

訳文ファイルは 1 行 1 項目で、タブ区切りの 3 列:

    キー <TAB> 原文ハッシュ <TAB> 訳文

    - キーはゲームの .loc のキーそのまま
    - 原文ハッシュは英語原文の SHA-1 の先頭 8 桁。英語の原文そのものは持たない
      (原作のテキストを配布物に含めないため)
    - 訳文中の改行・タブ・バックスラッシュは \\n \\t \\\\ と書く
    - 同じキーが原文違いで複数回現れてもよい(原作に、同じキーで本文が違う行があるため)。
      キーと原文ハッシュの組が重複しているのはエラー

パッチツールは、利用者のゲームの英語原文からハッシュを計算し、一致した項目だけを
日本語に置き換える。ゲームの更新で原文が変わった項目は英語のまま残る。
"""
from __future__ import annotations

import hashlib
from dataclasses import dataclass
from typing import Iterable

_ESCAPES = {"\\": "\\\\", "\t": "\\t", "\n": "\\n", "\r": "\\r"}
_UNESCAPES = {"\\": "\\", "t": "\t", "n": "\n", "r": "\r"}


class TranslationFormatError(ValueError):
    """訳文ファイルの内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class Translation:
    """訳文 1 項目。"""

    key: str
    source_hash: str
    text: str


def source_hash(text: str) -> str:
    """英語原文の変更検知用ハッシュを返す(UTF-16LE の SHA-1 の先頭 8 桁)。"""
    return hashlib.sha1(text.encode("utf-16-le", "surrogatepass")).hexdigest()[:8]


def escape(text: str) -> str:
    """改行などを、1 行に収まる書き方に直す。"""
    return "".join(_ESCAPES.get(char, char) for char in text)


def unescape(text: str) -> str:
    """escape の逆変換。"""
    pieces: list[str] = []
    index = 0
    while index < len(text):
        char = text[index]
        if char != "\\":
            pieces.append(char)
            index += 1
            continue
        if index + 1 >= len(text) or text[index + 1] not in _UNESCAPES:
            raise TranslationFormatError(f"不正なエスケープです: {text[index: index + 2]!r} (全体: {text[:40]!r})")
        pieces.append(_UNESCAPES[text[index + 1]])
        index += 2
    return "".join(pieces)


def format_translations(rows: Iterable[Translation]) -> str:
    """訳文の並びを TSV の文字列にする。"""
    return "".join(f"{row.key}\t{row.source_hash}\t{escape(row.text)}\n" for row in rows)


def parse_translations(content: str, origin: str = "") -> tuple[Translation, ...]:
    """TSV の文字列を訳文の並びにする。

    Args:
        content: ファイルの内容。
        origin: エラーメッセージに出すファイル名。
    """
    rows: list[Translation] = []
    seen: set[tuple[str, str]] = set()
    for number, line in enumerate(content.split("\n"), start=1):
        if line.endswith("\r"):
            line = line[:-1]
        if not line:
            continue
        columns = line.split("\t")
        if len(columns) != 3:
            raise TranslationFormatError(f"{origin}:{number}: 列数が 3 ではありません ({len(columns)} 列)")
        key, hash_value, text = columns
        if not key or len(hash_value) != 8 or any(char not in "0123456789abcdef" for char in hash_value):
            raise TranslationFormatError(f"{origin}:{number}: キーまたは原文ハッシュの形式が不正です")
        if (key, hash_value) in seen:
            raise TranslationFormatError(f"{origin}:{number}: キーと原文ハッシュの組が重複しています: {key}")
        seen.add((key, hash_value))
        try:
            rows.append(Translation(key, hash_value, unescape(text)))
        except TranslationFormatError as error:
            raise TranslationFormatError(f"{origin}:{number}: {error}") from error
    return tuple(rows)
