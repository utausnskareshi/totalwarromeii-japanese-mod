# -*- coding: utf-8 -*-
"""配布用データファイル(r2jp-data.zip)の読み書き。

パッチツールと一緒に配る唯一のデータファイル。中身は自作の訳文と、自由なライセンスの
フォントから描いた日本語グリフだけで、原作のデータは含まない。

    manifest.json        形式の版、データの版、対象のゲームの版
    glyphs/<名前>.r2g    フォント 1 個に足すグリフ(glyphdata の形式)。名前は .cuf の名前
    text/<表名>.tsv      訳文(textcodec の形式)。折り返し用のゼロ幅スペースは挿入済み
    files/<pack 内パス>  日本語化 pack にそのまま足すファイル(文字入りの画像を日本語で描き直したもの)。
                         無くてもよい。パスは「/」区切りで、英小文字・数字・「_」「-」「.」だけを使う

zip にしてあるのは、パッチツール(.NET Framework 4.8)が標準機能だけで
必要な項目を 1 つずつ取り出せるようにするため。
"""
from __future__ import annotations

import json
import re
import zipfile
import zlib
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable, Mapping

from . import glyphdata, safewrite, textcodec

FORMAT_VERSION = 1
_MANIFEST_NAME = "manifest.json"
_GLYPH_DIR = "glyphs/"
_GLYPH_SUFFIX = ".r2g"
_TEXT_DIR = "text/"
_TEXT_SUFFIX = ".tsv"
_FILE_DIR = "files/"

# pack にそのまま足すファイルのパス。大文字小文字の扱いや並び順が実装によって変わらないよう、使える文字を絞る
_EXTRA_SEGMENT = re.compile(r"[a-z0-9_-][a-z0-9_.-]*")
# このパッチがゲームのデータから作るファイルと、目印の置き場所。ここへは足せない
_RESERVED_PREFIXES = ("text/", "font/", "r2jp/")

# zip 内の日時を固定して、同じ入力から常に同じバイト列ができるようにする
_FIXED_DATE = (2026, 1, 1, 0, 0, 0)


class PatchDataError(ValueError):
    """配布用データの内容が想定した形式と合わないときの例外。"""


@dataclass(frozen=True)
class PatchData:
    """配布用データの内容。"""

    data_version: str                                             # 訳文データの版
    game_version: str                                             # 作成時に対象としたゲームの版
    # 名前の大文字小文字は区別しない(patchbuild が小文字にそろえて引く)
    glyph_sets: Mapping[str, glyphdata.GlyphSet]                  # .cuf の名前(拡張子なし)→ グリフ
    translations: Mapping[str, tuple[textcodec.Translation, ...]]  # 表名 → 訳文
    # pack にそのまま足すファイル。pack 内パス("/" 区切り)→ 中身
    extra_files: Mapping[str, bytes] = field(default_factory=dict)


def check_extra_path(path: str) -> None:
    """pack にそのまま足すファイルのパスとして使えるかを確かめる。

    Raises:
        PatchDataError: 使えない文字がある、上の階層を指している、このパッチが作るファイルの場所と重なる。
    """
    segments = path.split("/")
    if not path or any(_EXTRA_SEGMENT.fullmatch(segment) is None or segment.endswith(".") for segment in segments):
        raise PatchDataError(
            f"pack に足すファイルのパスが使えません: {path!r}"
            "(「/」区切りで、英小文字・数字・「_」「-」「.」だけを使います)"
        )
    if len(segments) < 2 or path.startswith(_RESERVED_PREFIXES):
        raise PatchDataError(f"pack に足すファイルを置けない場所です: {path!r}(text/、font/、r2jp/ と、最上位には置けません)")


def write_patch_data(path: Path, data: PatchData) -> None:
    """配布用データを zip に書き出す。

    空の項目は、読むときに「壊れている」とみなすので入れない。訳文が 1 行もない表は、無いものとして扱う。

    Raises:
        PatchDataError: そのまま足すファイルのパスが使えない、中身が空。
    """
    for extra_path, content in data.extra_files.items():
        check_extra_path(extra_path)
        if not content:
            raise PatchDataError(f"pack に足すファイルが空です: {extra_path}")
    tables = sorted(table for table, rows in data.translations.items() if rows)
    manifest = {
        "format": FORMAT_VERSION,
        "dataVersion": data.data_version,
        "gameVersion": data.game_version,
        "fonts": sorted(data.glyph_sets),
        "tables": tables,
        "files": sorted(data.extra_files),
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    with (
        safewrite.replace_when_complete(path) as temporary,
        zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive,
    ):
        _write_entry(archive, _MANIFEST_NAME, json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8"))
        for name in sorted(data.glyph_sets):
            _write_entry(archive, f"{_GLYPH_DIR}{name}{_GLYPH_SUFFIX}", glyphdata.build_glyph_data(data.glyph_sets[name]))
        for table in tables:
            content = textcodec.format_translations(data.translations[table])
            _write_entry(archive, f"{_TEXT_DIR}{table}{_TEXT_SUFFIX}", content.encode("utf-8"))
        for extra_path in sorted(data.extra_files):
            _write_entry(archive, f"{_FILE_DIR}{extra_path}", data.extra_files[extra_path])


def read_patch_data(path: Path) -> PatchData:
    """zip から配布用データを読む。

    Raises:
        PatchDataError: ファイルを開けない、zip や中身が壊れている、目録がない、形式の版が違う、
            目録にある項目が入っていない、足せないパスのファイルがある。
    """
    try:
        with zipfile.ZipFile(path, "r") as archive:
            return _read_archive(archive, path)
    except PatchDataError:
        raise
    except (OSError, EOFError, RuntimeError, ValueError, zipfile.BadZipFile, zlib.error) as error:
        # RuntimeError は、暗号化された項目や知らない圧縮方式の項目があるとき。
        # ValueError は、中の訳文やグリフの形式が違うとき(何が違うかは error の文にある)
        raise PatchDataError(f"配布用データを読めません: {path}({error})") from error


def _read_archive(archive: zipfile.ZipFile, path: Path) -> PatchData:
    """開いた zip から配布用データを読む(path はエラーの説明に使う)。"""
    try:
        manifest: object = json.loads(_read_entry(archive, _MANIFEST_NAME).decode("utf-8"))
    except (KeyError, json.JSONDecodeError, UnicodeDecodeError) as error:
        raise PatchDataError(f"manifest.json を読めません: {path}") from error
    if not isinstance(manifest, dict) or manifest.get("format") != FORMAT_VERSION:
        raise PatchDataError(f"配布用データの形式の版が違います: {path}")

    glyph_sets: dict[str, glyphdata.GlyphSet] = {}
    translations: dict[str, tuple[textcodec.Translation, ...]] = {}
    extra_files: dict[str, bytes] = {}
    for name in archive.namelist():
        if name.startswith(_GLYPH_DIR) and name.endswith(_GLYPH_SUFFIX):
            glyph_sets[name[len(_GLYPH_DIR): -len(_GLYPH_SUFFIX)]] = glyphdata.parse_glyph_data(_read_entry(archive, name))
        elif name.startswith(_TEXT_DIR) and name.endswith(_TEXT_SUFFIX):
            table = name[len(_TEXT_DIR): -len(_TEXT_SUFFIX)]
            translations[table] = textcodec.parse_translations(_read_entry(archive, name).decode("utf-8"), origin=name)
        elif name.startswith(_FILE_DIR) and not name.endswith("/"):
            extra_path = name[len(_FILE_DIR):]
            check_extra_path(extra_path)
            extra_files[extra_path] = _read_entry(archive, name)

    # 書き出しの途中で止まったなどで中身が欠けているデータを、気づかずに使わないようにする
    lacking = [
        f"{label} {name}"
        for label, section, found in (
            ("フォント", "fonts", glyph_sets), ("訳文", "tables", translations), ("ファイル", "files", extra_files)
        )
        for name in _missing_names(manifest.get(section), found)
    ]
    if lacking:
        raise PatchDataError(f"目録にある項目が入っていません({', '.join(lacking[:5])} など {len(lacking)} 個): {path}")

    return PatchData(
        data_version=str(manifest.get("dataVersion", "")),
        game_version=str(manifest.get("gameVersion", "")),
        glyph_sets=glyph_sets,
        translations=translations,
        extra_files=extra_files,
    )


def _read_entry(archive: zipfile.ZipFile, name: str) -> bytes:
    """1 項目を読む。

    目次の検査値と大きさがそろって 0 に化けると「正しい空の項目」に見え、その表の訳文がないものとして進んでしまう。
    書き出すときに空の項目は入れていないので、空なら壊れているとみなす(C# 実装と同じ規則)。

    Raises:
        PatchDataError: 項目が空。
        KeyError: その名前の項目がない。
    """
    content = archive.read(name)
    if not content:
        raise PatchDataError(f"配布用データの項目が空です: {name}")
    return content


def _missing_names(listed: object, found: Iterable[str]) -> tuple[str, ...]:
    """目録に挙がっているのに中身がない名前を返す(大文字小文字は区別しない。目録に一覧がなければ空)。"""
    present = {name.lower() for name in found}
    names = listed if isinstance(listed, list) else []
    return tuple(name for name in names if isinstance(name, str) and name.lower() not in present)


def _write_entry(archive: zipfile.ZipFile, name: str, content: bytes) -> None:
    """日時を固定して 1 項目を書く。"""
    info = zipfile.ZipInfo(name, date_time=_FIXED_DATE)
    info.compress_type = zipfile.ZIP_DEFLATED
    archive.writestr(info, content, compresslevel=9)
