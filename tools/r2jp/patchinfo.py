# -*- coding: utf-8 -*-
"""日本語化 pack の中に入れる目印と、適用時の記録(r2jp\\patch_info.json)。

パッチツール(C#)の Core/PatchInfo.cs と同じ内容を、1 バイトも違わずに作る。
C# 側は pack にこのファイルがあるかどうかで「このツールが作った pack か」を判定し、
記録されている元データのハッシュと訳文データの版で「適用し直しが必要か」を判定する。

書式は両方の実装で固定する(項目の順序、2 スペースの字下げ、LF 改行、末尾に改行 1 つ、
印字可能な ASCII 以外はすべて \\uXXXX)。変えるときは C# と同時に直すこと。
"""
from __future__ import annotations

import json
from dataclasses import dataclass

PACK_PATH = "r2jp\\patch_info.json"
FORMAT = 1
TOOL_NAME = "R2JpPatcher"


class PatchInfoError(ValueError):
    """パッチ情報の内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class PatchInfo:
    """適用時の記録。"""

    tool: str                # 作成したツールの名前
    tool_version: str        # 作成したツールの版
    data_version: str        # 使った訳文データの版
    game_version: str        # 訳文データが対象としたゲームの版(表示用)
    source_pack: str         # 元にした pack のファイル名
    source_size: int         # 元にした pack のバイト数
    source_sha256: str       # 元にした pack の SHA-256(小文字の 16 進)
    translated_rows: int     # 日本語に置き換えた行数
    untranslated_rows: int   # 訳文がなく英語のまま残した行数
    stale_rows: int          # 原文が変わっていて英語のまま残した行数
    fonts: int               # 日本語グリフを足したフォント数

    def to_json(self) -> str:
        """固定の書式で JSON 文字列にする。"""
        members: tuple[tuple[str, str | int], ...] = (
            ("format", FORMAT),
            ("tool", self.tool),
            ("toolVersion", self.tool_version),
            ("dataVersion", self.data_version),
            ("gameVersion", self.game_version),
            ("sourcePack", self.source_pack),
            ("sourceSize", self.source_size),
            ("sourceSha256", self.source_sha256),
            ("translatedRows", self.translated_rows),
            ("untranslatedRows", self.untranslated_rows),
            ("staleRows", self.stale_rows),
            ("fonts", self.fonts),
        )
        lines = [f'  "{name}": {_format_value(value)}' for name, value in members]
        return "{\n" + ",\n".join(lines) + "\n}\n"

    def to_bytes(self) -> bytes:
        """pack に入れるバイト列(ASCII のみ)。"""
        return self.to_json().encode("ascii")


def parse(content: bytes) -> PatchInfo:
    """目印ファイルの内容を読む。

    Raises:
        PatchInfoError: JSON として読めない、必要な項目がない、形式の版が違う。
    """
    try:
        values: object = json.loads(content.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise PatchInfoError("パッチ情報を JSON として読めません。") from error
    if not isinstance(values, dict):
        raise PatchInfoError("パッチ情報の形式が違います。")
    if _read_int(values, "format") != FORMAT:
        raise PatchInfoError(f"パッチ情報の形式の版に対応していません (format = {values.get('format')!r})。")
    return PatchInfo(
        tool=_read_str(values, "tool"),
        tool_version=_read_str(values, "toolVersion"),
        data_version=_read_str(values, "dataVersion"),
        game_version=_read_str(values, "gameVersion"),
        source_pack=_read_str(values, "sourcePack"),
        source_size=_read_int(values, "sourceSize"),
        source_sha256=_read_str(values, "sourceSha256"),
        translated_rows=_read_int(values, "translatedRows"),
        untranslated_rows=_read_int(values, "untranslatedRows"),
        stale_rows=_read_int(values, "staleRows"),
        fonts=_read_int(values, "fonts"),
    )


def _read_str(values: dict[str, object], key: str) -> str:
    value = values.get(key)
    if not isinstance(value, str):
        raise PatchInfoError(f"パッチ情報に文字列の項目 {key} がありません。")
    return value


def _read_int(values: dict[str, object], key: str) -> int:
    value = values.get(key)
    # bool は int の一種として判定されるので、明示的に除く
    if not isinstance(value, int) or isinstance(value, bool):
        raise PatchInfoError(f"パッチ情報に整数の項目 {key} がありません。")
    return value


def _format_value(value: str | int) -> str:
    return str(value) if isinstance(value, int) else f'"{_escape(value)}"'


def _escape(value: str) -> str:
    """JSON の文字列として安全な形にする。

    " と \\ にはバックスラッシュを付け、印字可能な ASCII 以外は UTF-16 の符号単位ごとに
    \\uXXXX(小文字の 16 進 4 桁)にする。C# の文字列が UTF-16 なので、それに合わせる。
    """
    units = value.encode("utf-16-le", "surrogatepass")
    pieces: list[str] = []
    for index in range(0, len(units), 2):
        unit = units[index] | (units[index + 1] << 8)
        if unit in (0x22, 0x5C):
            pieces.append("\\" + chr(unit))
        elif 0x20 <= unit <= 0x7E:
            pieces.append(chr(unit))
        else:
            pieces.append(f"\\u{unit:04x}")
    return "".join(pieces)
