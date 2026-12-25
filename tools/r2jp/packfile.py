# -*- coding: utf-8 -*-
"""Total War: ROME II が使う PFH4 形式の pack ファイルの読み書き。

形式(インストール済みの全 pack を読んで確認した内容):

    0x00  4  マジック "PFH4"
    0x04  4  種別(下位 4bit) | フラグ
    0x08  4  依存 pack の数
    0x0C  4  依存 pack 名ブロックのバイト数
    0x10  4  格納ファイル数
    0x14  4  ファイル索引ブロックのバイト数
    0x18  4  タイムスタンプ(UNIX 秒)
    以降     依存 pack 名(NUL 終端)の並び → ファイル索引 → ファイル本体(無圧縮で連結)

    ファイル索引の 1 件: u32 サイズ [+ u32 タイムスタンプ(フラグ 0x40 のとき)] + NUL 終端パス

暗号化(0x80 / 0x10)と拡張ヘッダ(0x100)は ROME II のテキスト・フォント用 pack では
使われていないため、読み込み時に検出したらエラーにする(黙って壊れたデータを返さない)。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass
from enum import IntEnum
from pathlib import Path
from typing import Iterator, Sequence

MAGIC = b"PFH4"
HEADER_SIZE = 28

# フラグ(種別の上位ビット)
FLAG_EXTENDED_HEADER = 0x0100
FLAG_ENCRYPTED_INDEX = 0x0080
FLAG_INDEX_WITH_TIMESTAMPS = 0x0040
FLAG_ENCRYPTED_DATA = 0x0010

# この実装が解釈できないフラグ
_UNSUPPORTED_FLAGS = FLAG_EXTENDED_HEADER | FLAG_ENCRYPTED_INDEX | FLAG_ENCRYPTED_DATA


class PackFormatError(ValueError):
    """pack の内容が想定した形式と合わないときの例外。"""


class PackType(IntEnum):
    """pack の種別。ゲームは boot → release → patch → mod → movie の順に読み込む。"""

    BOOT = 0
    RELEASE = 1
    PATCH = 2
    MOD = 3
    MOVIE = 4


@dataclass(frozen=True)
class PackHeader:
    """pack のヘッダ情報(ファイル数や索引サイズのように中身から決まる値は持たない)。"""

    pack_type: PackType
    flags: int
    timestamp: int
    dependencies: tuple[str, ...] = ()

    @property
    def bitmask(self) -> int:
        """ヘッダ 0x04 に書く値(種別とフラグの合成)。"""
        return int(self.pack_type) | self.flags


@dataclass(frozen=True)
class PackEntry:
    """pack 内の 1 ファイルの位置情報。"""

    path: str      # pack 内パス(区切りは "\")
    size: int      # バイト数
    offset: int    # pack ファイル先頭からの位置


def read_pack_index(pack_path: Path) -> tuple[PackHeader, tuple[PackEntry, ...]]:
    """pack のヘッダと索引だけを読む(本体は読まない)。

    Raises:
        PackFormatError: マジック不一致、未対応フラグ、索引と実ファイルサイズの不整合など。
    """
    file_size = pack_path.stat().st_size
    with pack_path.open("rb") as stream:
        head = stream.read(HEADER_SIZE)
        if len(head) < HEADER_SIZE or head[:4] != MAGIC:
            raise PackFormatError(f"PFH4 形式ではありません: {pack_path} (先頭 4 バイト = {head[:4]!r})")
        bitmask, dep_count, dep_size, file_count, index_size, timestamp = struct.unpack_from("<6I", head, 4)

        flags = bitmask & ~0xF
        if flags & _UNSUPPORTED_FLAGS:
            raise PackFormatError(f"未対応のフラグを持つ pack です: {pack_path} (flags = 0x{flags:X})")
        try:
            pack_type = PackType(bitmask & 0xF)
        except ValueError as error:
            raise PackFormatError(f"未知の pack 種別です: {pack_path} (type = {bitmask & 0xF})") from error

        dep_block = stream.read(dep_size)
        index_block = stream.read(index_size)
        if len(dep_block) != dep_size or len(index_block) != index_size:
            raise PackFormatError(f"索引の途中でファイルが終わっています: {pack_path}")

    dependencies = tuple(_decode_name(name, pack_path) for name in dep_block.split(b"\0") if name)
    if len(dependencies) != dep_count:
        raise PackFormatError(f"依存 pack 数がヘッダと合いません: {pack_path} ({len(dependencies)} != {dep_count})")

    has_timestamps = bool(flags & FLAG_INDEX_WITH_TIMESTAMPS)
    entries: list[PackEntry] = []
    position = 0
    data_offset = HEADER_SIZE + dep_size + index_size
    for _ in range(file_count):
        if position + 4 > len(index_block):
            raise PackFormatError(f"ファイル索引が途中で終わっています: {pack_path}")
        (size,) = struct.unpack_from("<I", index_block, position)
        position += 8 if has_timestamps else 4
        end = index_block.find(b"\0", position)
        if end < 0:
            raise PackFormatError(f"ファイル索引のパスが NUL で終わっていません: {pack_path}")
        entries.append(PackEntry(_decode_name(index_block[position:end], pack_path), size, data_offset))
        position = end + 1
        data_offset += size

    if position != len(index_block):
        raise PackFormatError(f"ファイル索引に余りがあります: {pack_path} ({position} != {len(index_block)})")
    if data_offset != file_size:
        raise PackFormatError(f"索引の合計サイズが実ファイルと合いません: {pack_path} ({data_offset} != {file_size})")

    return PackHeader(pack_type, flags, timestamp, dependencies), tuple(entries)


def _decode_name(raw: bytes, pack_path: Path) -> str:
    """索引の中の名前を文字列にする。"""
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError as error:
        raise PackFormatError(f"名前を UTF-8 として読めません: {pack_path} ({raw!r})") from error


def read_pack_entry(pack_path: Path, entry: PackEntry) -> bytes:
    """索引の 1 件が指すファイル本体を読む。"""
    with pack_path.open("rb") as stream:
        stream.seek(entry.offset)
        data = stream.read(entry.size)
    if len(data) != entry.size:
        raise PackFormatError(f"ファイル本体が途中で終わっています: {pack_path} [{entry.path}]")
    return data


def iter_pack_files(pack_path: Path, entries: Sequence[PackEntry]) -> Iterator[tuple[str, bytes]]:
    """索引の順に (pack 内パス, 本体) を返す。ファイルは 1 回だけ開く。"""
    with pack_path.open("rb") as stream:
        for entry in entries:
            stream.seek(entry.offset)
            data = stream.read(entry.size)
            if len(data) != entry.size:
                raise PackFormatError(f"ファイル本体が途中で終わっています: {pack_path} [{entry.path}]")
            yield entry.path, data


def build_pack(header: PackHeader, files: Sequence[tuple[str, bytes]]) -> bytes:
    """ヘッダと (pack 内パス, 本体) の並びから pack のバイト列を組み立てる。

    索引タイムスタンプ付き(0x40)の書き出しには対応しない。必要な pack はすべて
    タイムスタンプなしのため。
    """
    if header.flags & (_UNSUPPORTED_FLAGS | FLAG_INDEX_WITH_TIMESTAMPS):
        raise PackFormatError(f"このフラグを持つ pack は書き出せません (flags = 0x{header.flags:X})")

    seen: set[str] = set()
    for path, _ in files:
        lowered = path.lower()
        if lowered in seen:
            # ゲームはパスの大文字小文字を区別しないので、重複は読み込み結果が不定になる
            raise PackFormatError(f"pack 内パスが重複しています: {path}")
        seen.add(lowered)

    dep_block = b"".join(name.encode("utf-8") + b"\0" for name in header.dependencies)
    index_block = b"".join(struct.pack("<I", len(data)) + path.encode("utf-8") + b"\0" for path, data in files)
    head = MAGIC + struct.pack(
        "<6I", header.bitmask, len(header.dependencies), len(dep_block), len(files), len(index_block), header.timestamp
    )
    return b"".join([head, dep_block, index_block, *(data for _, data in files)])
