# -*- coding: utf-8 -*-
""".loc(ゲーム内テキストの表)の読み書き。

形式(英語版の 191 ファイルを読み書き往復してバイト一致を確認済み):

    FF FE            BOM
    "LOC" 00         マジック
    u32              バージョン(1)
    u32              行数
    各行: u16 文字数 + UTF-16LE のキー / u16 文字数 + UTF-16LE の本文 / u8 フラグ

文字数は UTF-16 のコード単位数。サロゲートが単独で現れても壊さないよう、
エンコードとデコードには surrogatepass を使う。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass
from typing import Sequence

_PREFIX = b"\xff\xfeLOC\x00"
_HEADER_SIZE = len(_PREFIX) + 8
_MINIMUM_ENTRY_SIZE = 5  # 1 行は最低 5 バイト(文字数 2 + 文字数 2 + フラグ 1)
LOC_VERSION = 1
_MAX_UNITS = 0xFFFF  # 文字数は u16 で持つ


class LocFormatError(ValueError):
    """.loc の内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class LocEntry:
    """.loc の 1 行。"""

    key: str    # 例: "uied_component_texts_localised_string_button_txt_..."
    text: str   # 画面に出る本文
    flag: int   # 原作では全行 1。意味は不明なので、読んだ値をそのまま書き戻す


def parse_loc(data: bytes) -> tuple[int, tuple[LocEntry, ...]]:
    """.loc のバイト列を (バージョン, 行の並び) に分解する。"""
    if data[: len(_PREFIX)] != _PREFIX:
        raise LocFormatError(f".loc のマジックが一致しません (先頭 = {data[:6]!r})")
    if len(data) < _HEADER_SIZE:
        raise LocFormatError(".loc のヘッダが途中で終わっています")
    version, count = struct.unpack_from("<II", data, len(_PREFIX))

    entries: list[LocEntry] = []
    position = _HEADER_SIZE
    for index in range(count):
        key, position = _read_string(data, position, index)
        text, position = _read_string(data, position, index)
        if position >= len(data):
            raise LocFormatError(f".loc の {index} 行目がフラグの手前で終わっています")
        entries.append(LocEntry(key, text, data[position]))
        position += 1

    if position != len(data):
        raise LocFormatError(f".loc の末尾に余分なデータがあります ({len(data) - position} バイト)")
    return version, tuple(entries)


def count_entries(data: bytes) -> int:
    """中身を解析せずに、ヘッダに書かれた行数だけを返す。

    ヘッダが読めないときと、ファイルの長さに対して多すぎるときは 0(C# 実装と同じ規則)。
    """
    if len(data) < _HEADER_SIZE or not data.startswith(_PREFIX):
        return 0
    (count,) = struct.unpack_from("<I", data, len(_PREFIX) + 4)
    return count if count <= (len(data) - _HEADER_SIZE) // _MINIMUM_ENTRY_SIZE else 0


def build_loc(entries: Sequence[LocEntry], version: int = LOC_VERSION) -> bytes:
    """行の並びから .loc のバイト列を組み立てる。"""
    chunks: list[bytes] = [_PREFIX, struct.pack("<II", version, len(entries))]
    for entry in entries:
        chunks.append(_write_string(entry.key))
        chunks.append(_write_string(entry.text))
        chunks.append(bytes([entry.flag]))
    return b"".join(chunks)


def _read_string(data: bytes, position: int, index: int) -> tuple[str, int]:
    """u16 の文字数に続く UTF-16LE 文字列を読み、(文字列, 次の位置) を返す。"""
    if position + 2 > len(data):
        raise LocFormatError(f".loc の {index} 行目が文字数の手前で終わっています")
    (units,) = struct.unpack_from("<H", data, position)
    start = position + 2
    end = start + units * 2
    if end > len(data):
        raise LocFormatError(f".loc の {index} 行目の文字列が途中で終わっています")
    return data[start:end].decode("utf-16-le", "surrogatepass"), end


def _write_string(text: str) -> bytes:
    """文字列を u16 の文字数 + UTF-16LE に変換する。"""
    encoded = text.encode("utf-16-le", "surrogatepass")
    units = len(encoded) // 2
    if units > _MAX_UNITS:
        raise LocFormatError(f".loc に書ける長さ({_MAX_UNITS} 文字)を超えています: {text[:30]!r}...")
    return struct.pack("<H", units) + encoded
