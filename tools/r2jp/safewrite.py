# -*- coding: utf-8 -*-
"""書き終えてから本来の名前に置き換える、ファイルの書き出し。

zipfile は書き込みの途中で例外が起きても目次を書いて閉じるので、直接書くと
「開けるのに中身が欠けている zip」が残り、気づかずに配布してしまうおそれがある。
訳文ファイルも、直接上書きすると、途中で止まったとき(中断やディスクの空き不足)に後ろの行が失われる。
"""
from __future__ import annotations

import os
from contextlib import contextmanager
from pathlib import Path
from typing import Iterator

TEMP_SUFFIX = ".tmp"


@contextmanager
def replace_when_complete(path: Path) -> Iterator[Path]:
    """一時ファイルのパスを渡し、最後まで書けたら path に置き換える。

    途中で例外(中断を含む)が起きたら一時ファイルを消し、path は元のまま残す。
    """
    temporary = path.with_name(path.name + TEMP_SUFFIX)
    try:
        yield temporary
        os.replace(temporary, path)
    except BaseException:
        temporary.unlink(missing_ok=True)
        raise


def write_text(path: Path, content: str) -> None:
    """UTF-8・LF 改行のテキストを、最後まで書けたときだけ path に置き換える。"""
    with replace_when_complete(path) as temporary:
        temporary.write_text(content, encoding="utf-8", newline="\n")
