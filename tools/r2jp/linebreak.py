# -*- coding: utf-8 -*-
"""日本語の訳文に、折り返してよい位置の目印(ゼロ幅スペース U+200B)を入れる。

ゲームは空白でしか折り返さないので、空白を使わない日本語はそのままだと 1 行に
伸び続ける。そこで折り返してよい文字の間にゼロ幅スペースを入れておく。

入れる位置の決め方:
    - 行頭に来てはいけない文字(句読点・閉じ括弧・小書きのかな・長音など)の前には入れない
    - 行末に来てはいけない文字(開き括弧など)の後ろには入れない
    - 英単語・数字・タグ・書式指定子(%n など)の途中には入れない
    - 数字や書式指定子と、それに続く日本語(「10人」「%d ターン」)の間には入れない
    - ……や――のように 2 つ続けて使う記号の間には入れない
    - 「第3軍団」「約10人」のように、数字にかかる接頭の字と数字の間には入れない
    - 短いカタカナ語(5 文字まで)の途中には入れない。長いカタカナ語も、端の 1 文字だけが
      別の行に残る位置には入れない(地名・人名・部隊名が読みにくくならないようにするため)

短い名前やラベル(部隊名・ボタンなど)は、単語の途中で折り返されると読みにくいので、
文字種の切れ目(カタカナ→漢字など)や「・」の後ろといった自然な切れ目だけを目印にする。
"""
from __future__ import annotations

import re
from dataclasses import dataclass
from enum import Enum

ZERO_WIDTH_SPACE = "\u200b"

# ラベル扱いにする長さの上限(タグを除いた見える文字数)
LABEL_MAX_LENGTH = 16
# ラベルでも、自然な切れ目が 1 つもなくこれ以上長い場合は、文章と同じ規則に切り替える
LABEL_FALLBACK_LENGTH = 11

# 行頭禁則(この文字の前では折り返さない)
_NO_BREAK_BEFORE = frozenset(
    "、。，．・：；？！゛゜ヽヾゝゞ々ー～〜…‥"
    "’”）〕］｝〉》」』】"
    "ぁぃぅぇぉっゃゅょゎゕゖァィゥェォッャュョヮヵヶ"
    ")]}.,:;!?%"
)
# 行末禁則(この文字の後ろでは折り返さない)
_NO_BREAK_AFTER = frozenset("‘“（〔［｛〈《「『【([{")
# 同じ文字が続くとき、その間で折り返さない記号
_INSEPARABLE_PAIRS = frozenset("…‥―—")
# 後ろに続く数字と切り離さない字(「第3」「約10」など)
_BIND_TO_NEXT_DIGIT = frozenset("第約計全各毎満残")
# この長さまでのカタカナ語は途中で折り返さない
KATAKANA_KEEP_LENGTH = 5
# 長いカタカナ語を折り返すとき、行の端に最低これだけの文字数を残す
_KATAKANA_MIN_PIECE = 2
# カタカナの並びを区切る字(語の切れ目になる)
_KATAKANA_SEPARATOR = "・"
# 文章とみなす手がかりになる文字
_SENTENCE_MARKS = frozenset("。、！？\n")
# 欧文領域にあるが、日本語の文中で全角の記号として使う文字
_WIDE_SYMBOLS = frozenset("…‥―—※→←↑↓⇒○●◎■□▲△▼▽◆◇★☆♪")

# 途中で切ってはいけないまとまり
_TOKEN_PATTERN = re.compile(
    r"\[\[[^\]]*\]\]"            # [[col:red]] [[/col]] [[url:...]] などのタグ
    r"|%%"                       # パーセント記号そのもの
    r"|%[-+]?[a-zA-Z]"           # %n %+n %d %S などの書式指定子
    r"|<[A-Za-z/][^<>]{0,30}>"   # <p> <TAB> など
    r"|\|\|"                     # 見出しと本文の区切り
    r"|\[[A-Z_]{2,}\]"           # [FEM] など
)


class _Kind(Enum):
    """折り返し判定のための、文字やまとまりの種別。"""

    WIDE = "wide"            # かな・漢字・全角記号
    NARROW = "narrow"        # 英字・半角記号
    DIGIT = "digit"          # 数字と、数値や名前に置き換わる書式指定子
    BOUNDARY = "boundary"    # 空白・改行・区切り(もともと折り返せる、または区切られている)
    INVISIBLE = "invisible"  # 表示されないタグ


@dataclass(frozen=True)
class _Unit:
    """折り返し判定の最小単位(1 文字、または切ってはいけないまとまり)。"""

    text: str
    kind: _Kind


def insert_break_opportunities(text: str) -> str:
    """折り返してよい位置にゼロ幅スペースを入れた文字列を返す。

    すでに入っているゼロ幅スペースは一度取り除いてから入れ直すので、何度適用しても結果は同じ。
    日本語(全角文字)を含まない文字列はそのまま返す。
    """
    clean = text.replace(ZERO_WIDTH_SPACE, "")
    units = _split_units(clean)
    if not any(unit.kind is _Kind.WIDE for unit in units):
        return clean

    visible = [unit for unit in units if unit.kind is not _Kind.INVISIBLE]
    as_label = _is_label(visible)
    positions = _break_positions(units, natural_only=as_label)
    if as_label and not positions and _visible_length(visible) >= LABEL_FALLBACK_LENGTH:
        positions = _break_positions(units, natural_only=False)

    pieces: list[str] = []
    for index, unit in enumerate(units):
        if index in positions:
            pieces.append(ZERO_WIDTH_SPACE)
        pieces.append(unit.text)
    return "".join(pieces)


def _split_units(text: str) -> list[_Unit]:
    """文字列を、判定の最小単位の並びに分ける。"""
    units: list[_Unit] = []
    position = 0
    for match in _TOKEN_PATTERN.finditer(text):
        units.extend(_Unit(char, _char_kind(char)) for char in text[position: match.start()])
        units.append(_Unit(match.group(0), _token_kind(match.group(0))))
        position = match.end()
    units.extend(_Unit(char, _char_kind(char)) for char in text[position:])
    return units


def _token_kind(token: str) -> _Kind:
    """切ってはいけないまとまりの種別を決める。"""
    if token.startswith("[["):
        return _Kind.INVISIBLE
    if token == "%%":
        return _Kind.NARROW
    if token.startswith("%"):
        return _Kind.DIGIT
    if token in ("||", "<p>") or (token.startswith("[") and token.endswith("]")):
        return _Kind.BOUNDARY
    return _Kind.NARROW  # <TAB> など、キー名として表示されるもの


def _char_kind(char: str) -> _Kind:
    """1 文字の種別を決める。"""
    if char.isspace():
        return _Kind.BOUNDARY
    if char.isascii():
        return _Kind.DIGIT if char.isdigit() else _Kind.NARROW
    codepoint = ord(char)
    if codepoint >= 0x2E80 or char in _WIDE_SYMBOLS:
        return _Kind.WIDE
    return _Kind.NARROW  # アクセント付きの英字や欧文の引用符など


def _break_positions(units: list[_Unit], natural_only: bool) -> frozenset[int]:
    """「この添字の単位の直前にゼロ幅スペースを入れる」位置の集合を返す。"""
    # タグは無いものとして、前後の見える文字どうしで判定する
    visible = [(index, unit) for index, unit in enumerate(units) if unit.kind is not _Kind.INVISIBLE]
    runs = _katakana_runs([unit for _, unit in visible])
    positions: set[int] = set()
    for order in range(1, len(visible)):
        before = visible[order - 1][1]
        index, after = visible[order]
        if not _can_break(before, after, natural_only):
            continue
        if _splits_katakana_word(runs[order - 1], runs[order]):
            continue
        positions.add(index)
    return frozenset(positions)


def _katakana_runs(visible: list[_Unit]) -> list[tuple[int, int, int] | None]:
    """見える単位ごとに、属しているカタカナの並びの (並びの番号, 並びの中の位置, 並びの長さ) を返す。

    カタカナでない単位は None。「・」は並びを区切る。
    """
    info: list[tuple[int, int, int] | None] = [None] * len(visible)
    start = 0
    run_number = 0
    while start < len(visible):
        if not _is_katakana_letter(visible[start]):
            start += 1
            continue
        end = start
        while end < len(visible) and _is_katakana_letter(visible[end]):
            end += 1
        for position in range(start, end):
            info[position] = (run_number, position - start, end - start)
        run_number += 1
        start = end
    return info


def _is_katakana_letter(unit: _Unit) -> bool:
    """カタカナ語を構成する 1 文字(長音・小書きを含み、「・」は含まない)かを返す。"""
    return len(unit.text) == 1 and unit.text != _KATAKANA_SEPARATOR and _script(unit.text) == "katakana"


def _splits_katakana_word(before: tuple[int, int, int] | None, after: tuple[int, int, int] | None) -> bool:
    """before と after の間で折り返すと、カタカナ語が読みにくい形に分かれるかを返す。"""
    if before is None or after is None or before[0] != after[0]:
        return False  # 同じカタカナ語の中ではない
    _, position, length = after
    if length <= KATAKANA_KEEP_LENGTH:
        return True
    return position < _KATAKANA_MIN_PIECE or length - position < _KATAKANA_MIN_PIECE


def _can_break(before: _Unit, after: _Unit, natural_only: bool) -> bool:
    """before と after の間で折り返してよいかを返す。"""
    if _Kind.BOUNDARY in (before.kind, after.kind):
        return False  # 空白や改行の隣は、目印がなくても折り返せる
    if _Kind.WIDE not in (before.kind, after.kind):
        return False  # 英単語や数字の途中
    if before.text in _NO_BREAK_AFTER or after.text in _NO_BREAK_BEFORE:
        return False
    if before.text == after.text and before.text in _INSEPARABLE_PAIRS:
        return False
    if before.kind is _Kind.DIGIT and after.kind is _Kind.WIDE:
        return False  # 「10人」「%d ターン」を分けない
    if after.kind is _Kind.DIGIT and (natural_only or before.text in _BIND_TO_NEXT_DIGIT):
        return False  # 「第3軍団」「約10人」を分けない。短いラベルでは数字の前で折り返さない
    if natural_only and before.kind is _Kind.WIDE and after.kind is _Kind.WIDE:
        return _is_natural_boundary(before.text, after.text)
    return True


def _is_natural_boundary(before: str, after: str) -> bool:
    """全角文字どうしの間が、単語の切れ目らしい位置かを返す。"""
    if before in "・＝）」』】" or after in "（「『【":
        return True
    script_before, script_after = _script(before), _script(after)
    if script_before == script_after:
        return False
    # 漢字 → ひらがな は送りがな・助詞なので切らない。それ以外の文字種の変わり目は切れ目とみなす
    return (script_before, script_after) in {
        ("katakana", "kanji"), ("kanji", "katakana"), ("hiragana", "kanji"), ("hiragana", "katakana"),
    }


def _script(char: str) -> str:
    """全角文字の文字種を返す。"""
    codepoint = ord(char)
    if 0x3041 <= codepoint <= 0x309F:
        return "hiragana"
    if 0x30A1 <= codepoint <= 0x30FF:
        return "katakana"
    if 0x3400 <= codepoint <= 0x9FFF or codepoint in (0x3005, 0x3007):
        return "kanji"
    return "other"


def _visible_length(visible: list[_Unit]) -> int:
    """見える文字数を数える(書式指定子などは 1 つを 1 文字と数える)。"""
    return len(visible)


def _is_label(visible: list[_Unit]) -> bool:
    """短い名前やラベルとして扱う文字列かを返す。"""
    if _visible_length(visible) > LABEL_MAX_LENGTH:
        return False
    return not any(unit.text in _SENTENCE_MARKS or unit.text in ("||", "<p>") for unit in visible)
