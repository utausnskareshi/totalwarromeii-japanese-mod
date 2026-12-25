# -*- coding: utf-8 -*-
"""文字だけの画像(歴史的会戦の導入地図に出る地名ラベル)を、日本語で一から描く。

ゲームの画面には、文字をあらかじめ画像にしてあるものが少しだけある。テキストの表を訳しても
変わらないので、同じ大きさ・同じ位置に日本語の文字を描いた画像を用意して差し替える。

* 原作の画像は使わない。指定(translation/images/labels.tsv)にあるのは、画像の大きさと、
  文字・目印を置く位置だけ。色や光彩は、ここで決めた値で描く。
* 文字は同梱の BIZ UDP 明朝(SIL Open Font License)で描く。地名札は太字、地図に直接書く大きな文字は標準の太さ。
* 3 倍の大きさで描いてから縮める(輪郭と、傾けた文字をなめらかにするため)。
"""
from __future__ import annotations

import random
from dataclasses import dataclass
from pathlib import Path
from typing import Callable

from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

from . import patchdata


class LabelSpecError(ValueError):
    """ラベルの指定の書き方が正しくないとき。"""


@dataclass(frozen=True)
class LabelSpec:
    """ラベル 1 枚の指定。"""

    path: str                         # pack 内パス("/" 区切り)
    size: tuple[int, int]             # 画像の幅と高さ
    text: str                         # 描く文字
    box: tuple[int, int, int, int]    # 文字を収める枠(左, 上, 右, 下)
    marker: tuple[int, int] | None    # 目印の輪の中心。無ければ None
    angle: float                      # 文字の傾き(反時計回りの度数)
    style: str                        # 描き方の名前(STYLES のキー)


@dataclass(frozen=True)
class LabelStyle:
    """描き方(書体・色・光彩)。"""

    font: str                            # 書体(FONT_FILES のキー)
    top_color: tuple[int, int, int]      # 文字の上端の色
    bottom_color: tuple[int, int, int]   # 文字の下端の色(上から下へなめらかに変える)
    body_alpha: int                      # 文字の不透明度
    glow_color: tuple[int, int, int]     # 光彩の色
    glow_alpha: int                      # 光彩のいちばん濃いところの不透明度
    glow_radius: float                   # 光彩のぼかしの半径(仕上がりの画素数)
    glow_gain: float                     # 光彩の濃さ(ぼかした形に掛ける倍率)
    stroke: float                        # 文字を太らせる幅(仕上がりの画素数)
    max_height_ratio: float              # 文字の高さの上限(枠の高さに対する比)
    justify: bool                        # 字間を空けて、枠の幅いっぱいに広げるか
    wear: float                          # かすれの強さ(0 でかすれなし。1 でいちばん強い)


# 書体の名前 → third_party/fonts からの相対パス
FONT_FILES: dict[str, str] = {
    "bold": "bizudpmincho/BIZUDPMincho-Bold.ttf",
    "regular": "bizudpmincho/BIZUDPMincho-Regular.ttf",
}

STYLES: dict[str, LabelStyle] = {
    # 地図の上に置く地名札: こげ茶の太い文字に、羊皮紙色の光彩。
    # かなは欧文の大文字より少し大きく描くと高さが揃うので、枠の高さの 1.15 倍まで使う
    "label": LabelStyle(
        "bold", (78, 52, 24), (34, 22, 10), 255, (246, 208, 150), 205, 2.6, 2.6, 0.45, 1.15, False, 0.0
    ),
    # 地図に直接書き込んだような大きな文字: 細めの書体を字間を空けて並べ、インクがかすれたように描く
    "map": LabelStyle(
        "regular", (82, 62, 36), (62, 46, 26), 236, (250, 236, 200), 120, 4.5, 1.8, 0.9, 0.86, True, 0.4
    ),
}

SCALE = 3                 # 描くときの倍率
MARGIN = 5                # 文字と画像の端のあいだに残す幅(光彩が切れないようにする)
MARKER_GAP = 5            # 文字と目印のあいだに残す幅
MIN_FONT_SIZE = 10
MAX_GAP_RATIO = 0.6       # 字間の上限(文字の大きさに対する比)
MARKER_OUTER = 10.0       # 目印の輪の外側の半径
MARKER_INNER = 5.5        # 目印の輪の穴の半径
WEAR_CELL = 2             # かすれの模様の細かさ(仕上がりの画素数)
WEAR_SEED = 20261224      # かすれの模様を決める乱数の種(固定して、いつ描いても同じ絵にする)
_COLUMNS = 8


def parse_specs(content: str, origin: str = "labels.tsv") -> tuple[LabelSpec, ...]:
    """指定の表を読む(# で始まる行と空行は読み飛ばす)。"""
    specs: list[LabelSpec] = []
    seen: set[str] = set()
    for number, line in enumerate(content.replace("\r\n", "\n").split("\n"), start=1):
        if not line.strip() or line.startswith("#"):
            continue
        cells = line.split("\t")
        where = f"{origin} {number} 行目"
        if len(cells) != _COLUMNS:
            raise LabelSpecError(f"{where}: 列の数が {_COLUMNS} ではありません({len(cells)} 列)")
        path, width, height, text, box, marker, angle, style = (cell.strip() for cell in cells)
        try:
            patchdata.check_extra_path(path)
        except patchdata.PatchDataError as error:
            raise LabelSpecError(f"{where}: {error}") from error
        if path.lower() in seen:
            raise LabelSpecError(f"{where}: 同じパスが 2 回出てきます({path})")
        seen.add(path.lower())
        if style not in STYLES:
            raise LabelSpecError(f"{where}: 知らない描き方です({style})")
        if not text:
            raise LabelSpecError(f"{where}: 文字が空です")
        try:
            size = (int(width), int(height))
            left, top, right, bottom = (int(value) for value in box.split(","))
            center = None if marker == "-" else tuple(int(value) for value in marker.split(","))
            slant = float(angle)
        except ValueError as error:
            raise LabelSpecError(f"{where}: 数値として読めない項目があります({error})") from error
        if center is not None and len(center) != 2:
            raise LabelSpecError(f"{where}: 目印の中心は「x,y」で書きます({marker})")
        if not (0 <= left < right < size[0] and 0 <= top < bottom < size[1]):
            raise LabelSpecError(f"{where}: 文字の枠が画像の外に出ています({box})")
        specs.append(LabelSpec(path, size, text, (left, top, right, bottom), center, slant, style))
    return tuple(specs)


def allowed_height(spec: LabelSpec) -> float:
    """文字に使える高さ。枠の高さに描き方ごとの比を掛けた値までで、画像の端と目印に掛からない範囲。"""
    left, top, right, bottom = spec.box
    middle = (top + bottom) / 2
    limit = (bottom - top + 1) * STYLES[spec.style].max_height_ratio
    if spec.angle:
        return limit   # 傾ける文字は枠が画像の内側に十分入っている前提で、枠だけで決める
    room_above = middle - MARGIN
    room_below = spec.size[1] - 1 - MARGIN - middle
    if spec.marker is not None:
        marker_y = spec.marker[1]
        if marker_y > middle:
            room_below = min(room_below, marker_y - MARKER_OUTER - MARKER_GAP - middle)
        else:
            room_above = min(room_above, middle - (marker_y + MARKER_OUTER + MARKER_GAP))
    return max(1.0, min(limit, 2 * min(room_above, room_below)))


def fit_font_size(spec: LabelSpec, measure: Callable[[int], tuple[float, float]]) -> int:
    """枠に収まるいちばん大きな文字の大きさを返す。

    measure は、文字の大きさ(画素数)から、字間を空けずに描いたときの (幅, 高さ) を返す関数。
    幅は枠の幅まで、高さは allowed_height までを使う。

    Raises:
        LabelSpecError: 最小の大きさ(MIN_FONT_SIZE)でも収まらない。そのまま描くと文字の端が切れるため。
    """
    max_width = spec.box[2] - spec.box[0] + 1
    max_height = allowed_height(spec)
    for size in range(max(MIN_FONT_SIZE, int(max_height * 1.4)), MIN_FONT_SIZE - 1, -1):
        width, height = measure(size)
        if width <= max_width and height <= max_height:
            return size
    raise LabelSpecError(
        f"{spec.path}: 「{spec.text}」が枠に収まりません(最小の大きさ {MIN_FONT_SIZE} でも、"
        f"使える幅 {max_width}・高さ {max_height:.0f} を超えます)。枠を広げるか、文字を短くしてください"
    )


def letter_gap(spec: LabelSpec, font_size: int, natural_width: float) -> float:
    """字間(仕上がりの画素数)。枠の幅いっぱいに広げる描き方のときだけ空ける。"""
    if not STYLES[spec.style].justify or len(spec.text) < 2:
        return 0.0
    spare = (spec.box[2] - spec.box[0] + 1) - natural_width
    return max(0.0, min(spare / (len(spec.text) - 1), font_size * MAX_GAP_RATIO))


def _vertical_gradient(size: tuple[int, int], top: int, bottom: int, style: LabelStyle) -> Image.Image:
    """文字の上端から下端へ、色をなめらかに変えた画像を作る。"""
    width, height = size
    span = max(1, bottom - top)
    column = Image.new("RGB", (1, height))
    pixels = column.load()
    for row in range(height):
        ratio = min(1.0, max(0.0, (row - top) / span))
        pixels[0, row] = tuple(
            round(start + (end - start) * ratio) for start, end in zip(style.top_color, style.bottom_color)
        )
    return column.resize((width, height), Image.NEAREST)


def _wear_mask(size: tuple[int, int], amount: float) -> Image.Image:
    """インクのかすれの模様(255 = そのまま、小さいほど薄くなる)を作る。

    粗い乱数の画像をなめらかに引き伸ばし、値の大きいところだけを薄くする。乱数の種を固定してあるので、
    いつ描いても同じ模様になる。
    """
    cell = WEAR_CELL * SCALE
    small_size = (size[0] // cell + 2, size[1] // cell + 2)
    generator = random.Random(WEAR_SEED)
    small = Image.new("L", small_size)
    small.putdata([generator.randrange(256) for _ in range(small_size[0] * small_size[1])])
    noise = small.resize(size, Image.BICUBIC)
    threshold = 150
    return noise.point(lambda value: 255 - round(min(1.0, max(0, value - threshold) / 60) * 255 * amount))


def draw_label(spec: LabelSpec, font_root: Path) -> Image.Image:
    """ラベル 1 枚を描く(透明な背景に、光彩つきの文字と目印)。font_root は third_party/fonts。"""
    style = STYLES[spec.style]
    font_path = font_root / FONT_FILES[style.font]
    width, height = spec.size
    big = (width * SCALE, height * SCALE)
    left, top, right, bottom = spec.box
    center_x, center_y = (left + right) / 2, (top + bottom) / 2
    stroke = round(style.stroke * SCALE)

    def load(size: int) -> ImageFont.FreeTypeFont:
        return ImageFont.truetype(str(font_path), size * SCALE)

    def measure(size: int) -> tuple[float, float]:
        ink_left, ink_top, ink_right, ink_bottom = load(size).getbbox(spec.text)
        return (ink_right - ink_left + 2 * stroke) / SCALE + 1, (ink_bottom - ink_top + 2 * stroke) / SCALE + 1

    font_size = fit_font_size(spec, measure)
    font = load(font_size)
    gap = letter_gap(spec, font_size, measure(font_size)[0]) * SCALE

    # 1 文字ずつの位置(字間を空けるため)。左端を 0 として、送り幅と字間を足していく
    offsets: list[float] = []
    cursor = 0.0
    for char in spec.text:
        offsets.append(cursor)
        cursor += font.getlength(char) + gap
    boxes = [font.getbbox(char) for char in spec.text]
    ink_left = min(offset + box[0] for offset, box in zip(offsets, boxes))
    ink_right = max(offset + box[2] for offset, box in zip(offsets, boxes))
    ink_top = min(box[1] for box in boxes)
    ink_bottom = max(box[3] for box in boxes)
    # インクの範囲の中心を、枠の中心に合わせる
    origin_x = center_x * SCALE - (ink_left + ink_right) / 2
    origin_y = center_y * SCALE - (ink_top + ink_bottom) / 2

    ink = Image.new("L", big, 0)
    pen = ImageDraw.Draw(ink)
    for char, offset in zip(spec.text, offsets):
        pen.text((round(origin_x + offset), round(origin_y)), char, font=font, fill=255, stroke_width=stroke, stroke_fill=255)
    text_top, text_bottom = round(origin_y + ink_top) - stroke, round(origin_y + ink_bottom) + stroke
    if spec.angle:
        ink = ink.rotate(spec.angle, resample=Image.BICUBIC, center=(center_x * SCALE, center_y * SCALE))
        rotated = ink.getbbox()
        if rotated is not None:
            text_top, text_bottom = rotated[1], rotated[3]

    dot = Image.new("L", big, 0)
    if spec.marker is not None:
        marker_x, marker_y = (value * SCALE for value in spec.marker)
        outer, inner = MARKER_OUTER * SCALE, MARKER_INNER * SCALE
        ring = ImageDraw.Draw(ink)
        ring.ellipse((marker_x - outer, marker_y - outer, marker_x + outer, marker_y + outer), fill=255)
        ring.ellipse((marker_x - inner, marker_y - inner, marker_x + inner, marker_y + inner), fill=0)
        ImageDraw.Draw(dot).ellipse((marker_x - inner, marker_y - inner, marker_x + inner, marker_y + inner), fill=255)

    # 光彩: インクの形をぼかして濃くしたもの。目印の穴は光彩の色で埋める
    glow = ink.filter(ImageFilter.GaussianBlur(style.glow_radius * SCALE)).point(
        lambda value: min(255, round(value * style.glow_gain))
    )
    glow_alpha = ImageChops.lighter(glow.point(lambda value: value * style.glow_alpha // 255), dot)
    body = ink if style.wear <= 0 else ImageChops.multiply(ink, _wear_mask(big, style.wear))
    body_alpha = body.point(lambda value: value * style.body_alpha // 255)
    # 不透明度は「文字」と「光彩」の合成(文字の下にも光彩がある)。色は、文字の濃さに応じて光彩の色と混ぜる。
    # 色と不透明度を別々に縮めるので、透明な部分の色が輪郭ににじまない
    alpha = ImageChops.screen(glow_alpha, body_alpha)
    color = Image.composite(
        _vertical_gradient(big, text_top, text_bottom, style), Image.new("RGB", big, style.glow_color), body
    )
    small_color = color.resize(spec.size, Image.LANCZOS)
    small_alpha = alpha.resize(spec.size, Image.LANCZOS)
    result = small_color.convert("RGBA")
    result.putalpha(small_alpha)
    return result
