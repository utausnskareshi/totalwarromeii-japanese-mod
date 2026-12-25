# -*- coding: utf-8 -*-
"""Epic Games 版 ROME II のインストール先を探す(開発用)。

配布するパッチツール(C#)の検出処理と同じ考え方をここでも実装している。

    1. 新しい Epic Games Launcher の記録
         レジストリ HKCU\\Software\\Epic Games\\EpicGamesLauncher の AppDataPath が指すフォルダ
         (既定は %LOCALAPPDATA%\\com.epicgames.eglv2)にある installations.jsonl。
         1 行 1 JSON の追記ログで、同じ installationId は後の行が有効。"deleted" の行は削除を表す。
         artifactId か namespace のどちらかが ROME II のものなら対象にする。
    2. 従来の Epic Games Launcher の記録
         %ProgramData%\\Epic\\EpicGamesLauncher\\Data\\Manifests\\*.item (JSON)。
    3. どちらの記録でも、フォルダに Rome2.exe と data\\local_en.pack が実在することを確認する。
"""
from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Iterable, Iterator, Mapping

# Epic のカタログ上で ROME II を表す ID(インストール記録から確認)
ROME2_ARTIFACT_ID = "634a920ea3bb4aad8746b59c50603890"
ROME2_NAMESPACE = "47066f6d386e4097a112676b5858e5a6"

GAME_EXECUTABLE = "Rome2.exe"
ENGLISH_PACK = Path("data") / "local_en.pack"


def is_rome2_dir(directory: Path) -> bool:
    """フォルダが ROME II のインストール先として使える状態かを返す。"""
    return (directory / GAME_EXECUTABLE).is_file() and (directory / ENGLISH_PACK).is_file()


def parse_installations_journal(lines: Iterable[str]) -> dict[str, Mapping[str, object]]:
    """installations.jsonl の内容を、installationId → 最新の記録 に畳み込む(純粋関数)。

    壊れた行や ID のない行は読み飛ばす。ランチャーが書き込み途中でも探索を続けられるようにするため。
    """
    latest: dict[str, Mapping[str, object]] = {}
    for line in lines:
        text = line.strip()
        if not text:
            continue
        try:
            record: object = json.loads(text)
        except (json.JSONDecodeError, RecursionError):   # RecursionError は、入れ子が深すぎる行
            continue
        if not isinstance(record, dict):
            continue
        installation_id = record.get("installationId")
        if not isinstance(installation_id, str):
            continue  # 先頭のヘッダ行など
        latest.pop(installation_id, None)   # 書き直された記録は、最後に現れた順番に並べ直す
        if record.get("deleted") is not True:
            latest[installation_id] = record
    return latest


def _has_value(record: Mapping[str, object], key: str, expected: str) -> bool:
    """記録の値が expected と同じか(大文字小文字は区別しない)。"""
    value = record.get(key)
    return isinstance(value, str) and value.lower() == expected.lower()


def candidates_from_journal(records: Mapping[str, Mapping[str, object]]) -> Iterator[Path]:
    """畳み込んだ記録から、ROME II のインストール先候補を返す。"""
    for record in records.values():
        directory = record.get("dir")
        is_rome2 = _has_value(record, "artifactId", ROME2_ARTIFACT_ID) or _has_value(record, "namespace", ROME2_NAMESPACE)
        if is_rome2 and isinstance(directory, str):
            yield Path(directory)


def candidates_from_legacy_manifests(manifest_dir: Path) -> Iterator[Path]:
    """従来ランチャーの *.item から、ROME II のインストール先候補を返す。"""
    if not manifest_dir.is_dir():
        return
    for item in sorted(manifest_dir.glob("*.item")):
        try:
            # UTF-8 として読めないバイトは代わりの文字に置き換える(1 つの記録のために探索全体を止めない)
            record: object = json.loads(item.read_text(encoding="utf-8-sig", errors="replace"))
        except (OSError, json.JSONDecodeError, RecursionError):
            continue
        if not isinstance(record, dict):
            continue
        location = record.get("InstallLocation")
        is_rome2 = _has_value(record, "AppName", ROME2_ARTIFACT_ID) or _has_value(record, "CatalogNamespace", ROME2_NAMESPACE)
        if is_rome2 and isinstance(location, str):
            yield Path(location)


def _egl_data_dir() -> Path | None:
    """新しい Epic Games Launcher のデータフォルダを返す。見つからなければ None。"""
    try:
        import winreg

        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Epic Games\EpicGamesLauncher") as key:
            value, _ = winreg.QueryValueEx(key, "AppDataPath")
        if isinstance(value, str) and value:
            return Path(value)
    except OSError:
        pass
    local = os.environ.get("LOCALAPPDATA")
    return Path(local) / "com.epicgames.eglv2" if local else None


def find_game_dir() -> Path | None:
    """ROME II のインストール先を返す。見つからなければ None。

    環境変数 R2JP_GAME_DIR があればそれを最優先する(開発時の上書き用)。
    """
    override = os.environ.get("R2JP_GAME_DIR")
    if override:
        return Path(override) if is_rome2_dir(Path(override)) else None

    candidates: list[Path] = []
    data_dir = _egl_data_dir()
    if data_dir is not None:
        journal = data_dir / "installations.jsonl"
        try:
            lines = journal.read_text(encoding="utf-8-sig", errors="replace").split("\n")
        except OSError:
            lines = []
        candidates.extend(candidates_from_journal(parse_installations_journal(lines)))

    program_data = os.environ.get("ProgramData", r"C:\ProgramData")
    candidates.extend(candidates_from_legacy_manifests(Path(program_data) / "Epic" / "EpicGamesLauncher" / "Data" / "Manifests"))

    # 相対パスの記録は、いまいるフォルダしだいで意味が変わるので使わない(C# 側と同じ)
    return next((directory for directory in candidates if directory.is_absolute() and is_rome2_dir(directory)), None)
