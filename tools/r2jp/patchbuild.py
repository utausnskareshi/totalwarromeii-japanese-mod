# -*- coding: utf-8 -*-
"""英語版の pack の中身と配布用データから、日本語化した中身を作る。

パッチツール(C#)が利用者の PC で行う処理と同じことを Python で行う。
開発中の動作確認と、C# 実装の出力との突き合わせ(同じ入力なら同じバイト列になること)に使う。

    text\\db\\<表名>.loc : キーが訳文にあり、原文ハッシュも一致する行だけ日本語に置き換える
    font\\<名前>.cuf      : 配布用データのグリフを足す
    それ以外               : 何もしない

このほかに、配布用データに入っている「そのまま足すファイル」(文字入りの画像を日本語で描き直したもの)を
pack に加える。

C# 側の対応: Core/PatchBuilder.cs(1 ファイルの処理)と Core/PatchService.cs の BuildPack(pack の組み立て)。
"""
from __future__ import annotations

import hashlib
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Iterable, Iterator

from . import cuffont, glyphdata, locfile, packfile, patchinfo, textcodec
from .patchdata import PatchData

_LOC_PREFIX = "text\\db\\"
_LOC_SUFFIX = ".loc"
_FONT_PREFIX = "font\\"
_FONT_SUFFIX = ".cuf"


class PatchBuildError(ValueError):
    """日本語化した中身を作れないときの例外。"""


@dataclass(frozen=True)
class PatchStats:
    """置き換えの集計。"""

    translated: int = 0      # 日本語に置き換えた行数
    untranslated: int = 0    # 訳文がなく英語のまま残した行数
    stale: int = 0           # 訳文はあるが原文が変わっていて英語のまま残した行数
    fonts: int = 0           # グリフを足したフォント数

    def __add__(self, other: "PatchStats") -> "PatchStats":
        return PatchStats(
            self.translated + other.translated,
            self.untranslated + other.untranslated,
            self.stale + other.stale,
            self.fonts + other.fonts,
        )


@dataclass(frozen=True)
class PatchedFile:
    """pack 内の 1 ファイルの処理結果。"""

    path: str
    data: bytes
    changed: bool        # 元と内容が変わったか
    stats: PatchStats


@dataclass(frozen=True)
class BuiltPack:
    """組み立てた日本語化 pack(まだ書き出していない)。"""

    header: packfile.PackHeader
    files: tuple[tuple[str, bytes], ...]
    info: patchinfo.PatchInfo


def translate_loc(
    entries: Iterable[locfile.LocEntry], translations: Iterable[textcodec.Translation]
) -> tuple[tuple[locfile.LocEntry, ...], PatchStats]:
    """.loc の行を訳文で置き換える(純粋関数)。

    同じキーが原文違いで複数ある場合に備えて、キーごとに候補を並べ、原文ハッシュの一致するものを使う。
    """
    by_key: dict[str, list[textcodec.Translation]] = {}
    for row in translations:
        by_key.setdefault(row.key, []).append(row)

    result: list[locfile.LocEntry] = []
    translated = untranslated = stale = 0
    for entry in entries:
        candidates = by_key.get(entry.key)
        if candidates is None:
            untranslated += 1
            result.append(entry)
            continue
        hash_value = textcodec.source_hash(entry.text)
        match = next((row for row in candidates if row.source_hash == hash_value), None)
        if match is None:
            # 訳文を作ったときと原文が違う(ゲームの更新など)。誤った訳を出さないよう英語のまま残す
            stale += 1
            result.append(entry)
        else:
            translated += 1
            result.append(replace(entry, text=match.text))
    return tuple(result), PatchStats(translated=translated, untranslated=untranslated, stale=stale)


def patch_font(font: cuffont.CufFont, glyph_set: glyphdata.GlyphSet, name: str) -> cuffont.CufFont:
    """フォントに日本語グリフを足す。行の高さが合わないデータは使わない。"""
    if glyph_set.line_height != font.line_height:
        raise PatchBuildError(
            f"フォント {name} の行の高さがグリフデータと合いません "
            f"(ゲーム側 {font.line_height}, データ側 {glyph_set.line_height})。"
            "ゲームの更新でフォントが変わった可能性があります。"
        )
    return cuffont.add_glyphs(font, glyph_set.glyphs)


def table_name(path: str) -> str | None:
    """pack 内パスがテキストの表なら表名を返す。そうでなければ None。"""
    return _strip_affixes(path, _LOC_PREFIX, _LOC_SUFFIX)


def font_name(path: str) -> str | None:
    """pack 内パスがフォントならフォント名を返す。そうでなければ None。"""
    return _strip_affixes(path, _FONT_PREFIX, _FONT_SUFFIX)


def patch_files(files: Iterable[tuple[str, bytes]], data: PatchData) -> Iterator[PatchedFile]:
    """pack 内のファイルを順に処理して返す。"""
    # ゲーム側のファイル名と大文字小文字が違っても対応できるよう、小文字にそろえて引く
    translations = {name.lower(): rows for name, rows in data.translations.items()}
    glyph_sets = {name.lower(): glyph_set for name, glyph_set in data.glyph_sets.items()}

    for path, content in files:
        table = table_name(path)
        font = font_name(path)
        if table is not None:
            rows = translations.get(table.lower())
            if rows is None:
                # 訳文のない表は解析せず、行数だけを「未訳」として数える
                yield PatchedFile(path, content, False, PatchStats(untranslated=locfile.count_entries(content)))
                continue
            version, entries = locfile.parse_loc(content)
            patched, stats = translate_loc(entries, rows)
            yield PatchedFile(path, locfile.build_loc(patched, version), stats.translated > 0, stats)
        elif font is not None:
            glyph_set = glyph_sets.get(font.lower())
            if glyph_set is None:
                yield PatchedFile(path, content, False, PatchStats())
                continue
            patched_font = patch_font(cuffont.parse_cuf(content), glyph_set, font)
            yield PatchedFile(path, cuffont.build_cuf(patched_font), True, PatchStats(fonts=1))
        else:
            yield PatchedFile(path, content, False, PatchStats())


def build_overlay_pack(source_pack: Path, data: PatchData, tool_version: str) -> BuiltPack:
    """英語版の pack と配布用データから、日本語化 pack の中身を組み立てる。

    変更のあったファイルだけを元の並び順で入れ、そのまま足すファイルをパスの順に続け、最後に目印ファイルを加える。
    種別は movie、依存なし、日時は元の pack と同じ。

    種別を movie にするのは、同じパスのファイルは種別が後のもの(release < patch < mod < movie)が使われるため。
    テキストとフォントは release 型の local_en.pack にあるので patch 型でも上書きできるが、UI の画像は
    patch 型の data_rome2.pack にあり、同じ patch 型では上書きできない。

    Raises:
        PatchBuildError: 適用できる訳文が 1 行もない、フォントの形が違う。
    """
    source_bytes = source_pack.read_bytes()
    header, entries = packfile.read_pack_index(source_pack)

    stats = PatchStats()
    files: list[tuple[str, bytes]] = []
    for patched in patch_files(packfile.iter_pack_files(source_pack, entries), data):
        stats += patched.stats
        if patched.changed:
            files.append((patched.path, patched.data))

    if stats.translated == 0:
        raise PatchBuildError(
            "訳文を 1 行も適用できませんでした。ゲームの版が訳文データの対象と合っていない可能性があります。"
        )

    info = patchinfo.PatchInfo(
        tool=patchinfo.TOOL_NAME,
        tool_version=tool_version,
        data_version=data.data_version,
        game_version=data.game_version,
        source_pack=source_pack.name,
        source_size=len(source_bytes),
        source_sha256=hashlib.sha256(source_bytes).hexdigest(),
        translated_rows=stats.translated,
        untranslated_rows=stats.untranslated,
        stale_rows=stats.stale,
        fonts=stats.fonts,
    )
    files.extend(extra_pack_files(data))
    files.append((patchinfo.PACK_PATH, info.to_bytes()))
    out_header = packfile.PackHeader(packfile.PackType.MOVIE, 0, header.timestamp, ())
    return BuiltPack(out_header, tuple(files), info)


def extra_pack_files(data: PatchData) -> tuple[tuple[str, bytes], ...]:
    """配布用データの「そのまま足すファイル」を、pack 内パス("\\" 区切り)とパスの順(文字コード順)で返す。"""
    return tuple((path.replace("/", "\\"), data.extra_files[path]) for path in sorted(data.extra_files))


def _strip_affixes(path: str, prefix: str, suffix: str) -> str | None:
    """先頭と末尾が一致すれば、その間の名前を返す(大文字小文字は区別しない。名前が空なら対象外)。"""
    lowered = path.lower()
    if len(path) <= len(prefix) + len(suffix) or not lowered.startswith(prefix) or not lowered.endswith(suffix):
        return None
    return path[len(prefix): -len(suffix)]
