# /// script
# requires-python = ">=3.10"
# dependencies = ["fonttools==4.60.1", "skia-pathops==0.8.0.post2"]
# ///
"""生成播放界面的图标字体 LyriderIcons.ttf。

用法：uv run scripts/build-icon-font.py

图标画在 24x24 网格上。码位沿用 Segoe Fluent Icons 中含义相同的图标，
Segoe 没有对应含义的歌词图标放在 F8E0 起的私用区。
"""

from pathlib import Path

import pathops
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.svgLib.path import parse_path
from fontTools.ttLib import newTable

OUTPUT = Path(__file__).parent.parent / "src/Lyrider.TaskbarWidget/Assets/LyriderIcons.ttf"
FAMILY = "Lyrider Icons"
UPEM = 2048
GRID = 24
WEIGHT = 2.1

# 图形相对 24 网格的放大倍数，使同一 FontSize 下的视觉大小与 Segoe Fluent Icons 相当。
TRANSPORT_SCALE = 1.4
DEFAULT_SCALE = 1.2


def fill(d):
    path = pathops.Path()
    parse_path(d, path.getPen(glyphSet=None))
    return path


def stroke(d, width=WEIGHT):
    path = fill(d)
    path.stroke(width, pathops.LineCap.ROUND_CAP, pathops.LineJoin.ROUND_JOIN, 4)
    # 圆头描边产生圆锥曲线，画笔协议不支持，先转成二次曲线。
    path.convertConicsToQuads(0.002)
    return path


def rounded(d, width):
    """实心形加圆角描边，得到圆角实心形。"""
    return union(fill(d), stroke(d, width))


def union(*paths):
    result = pathops.Path()
    pathops.union(paths, result.getPen(glyphSet=None))
    return result


def mirror(path):
    result = pathops.Path()
    path.draw(TransformPen(result.getPen(glyphSet=None), (-1, 0, 0, 1, GRID, 0)))
    return result


def circle(cx, cy, r):
    return fill(f"M{cx - r} {cy}a{r} {r} 0 1 1 {2 * r} 0a{r} {r} 0 1 1 {-2 * r} 0Z")


def icons():
    next_track = union(rounded("M5.9 7.2 13.5 12l-7.6 4.8Z", 3.6), stroke("M18.7 6.2v11.6", 2.8))
    repeat = union(
        stroke("M4 12v-1a4.5 4.5 0 0 1 4.5-4.5h10.6"),
        stroke("M16.6 3.7 19.4 6.5l-2.8 2.8"),
        stroke("M20 12v1a4.5 4.5 0 0 1-4.5 4.5H4.9"),
        stroke("M7.4 20.3 4.6 17.5l2.8-2.8"),
    )
    lock_body = rounded(
        "M7.2 10.8h9.6a1.8 1.8 0 0 1 1.8 1.8v5.6a1.8 1.8 0 0 1-1.8 1.8H7.2"
        "a1.8 1.8 0 0 1-1.8-1.8v-5.6a1.8 1.8 0 0 1 1.8-1.8Z",
        WEIGHT,
    )
    t, s = TRANSPORT_SCALE, DEFAULT_SCALE
    return {
        # 播放控制
        0xE892: ("previous", t, mirror(next_track)),
        0xE768: ("play", t, rounded("M8.7 6.5 17.6 12l-8.9 5.5Z", 4.2)),
        0xE769: ("pause", t, stroke("M8.1 6v12M15.9 6v12", 4.2)),
        0xE893: ("next", t, next_track),
        0xE8B1: ("shuffle", s, union(
            stroke("M3.2 7h2.4c1.7 0 3.2.8 4.2 2.2l.3.4"),
            stroke("M13.9 14.4l.3.4c1 1.4 2.5 2.2 4.2 2.2h2.2"),
            stroke("M18 14.2 20.8 17 18 19.8"),
            stroke("M3.2 17h2.4c1.7 0 3.2-.8 4.2-2.2l4.4-5.6c1-1.4 2.5-2.2 4.2-2.2h2.2"),
            stroke("M18 4.2 20.8 7 18 9.8"),
        )),
        0xE8EE: ("repeat", s, repeat),
        0xE8ED: ("repeat-one", s, union(repeat, stroke("M10.9 10.7l1.5-1v4.8"))),
        # 队列与歌词
        0xE8FD: ("queue", s, union(
            stroke("M4 5.8h16M4 12h7.4M4 18.2h7.4"), rounded("M15.8 12.6 20 15.4l-4.2 2.8Z", 2),
        )),
        0xF8E0: ("lyrics", s, union(
            fill("M3.59 18.46A3.1 2.5-20 0 1 9.41 16.34A3.1 2.5-20 0 1 3.59 18.46Z"),
            stroke("M9.2 17.2V4.6c.3 2.6 3.7 2.9 3.7 5.8"),
            stroke("M16.4 6h4.2M16.4 12h4.2M13.6 18h7"),
        )),
        0xF8E1: ("lyrics-synced", s, union(stroke("M4 5.4h10M4 18.6h10"), stroke("M4 12h16", 3.6))),
        0xF8E2: ("lyrics-plain", s, stroke("M4 5.4h16M4 12h16M4 18.6h10")),
        0xE8D6: ("music-note", s, union(
            fill("M5.29 18.86A3.1 2.5-20 0 1 11.11 16.74A3.1 2.5-20 0 1 5.29 18.86Z"),
            stroke("M10.9 17.6V4.4c.5 3.4 5.8 3.6 5.8 7.6 0 1-.3 1.8-.8 2.6"),
        )),
        # 菜单与窗口操作
        0xE712: ("more", s, union(circle(5, 12, 1.8), circle(12, 12, 1.8), circle(19, 12, 1.8))),
        0xE8C8: ("copy", s, union(
            stroke("M10.6 8.6h7.2a1.8 1.8 0 0 1 1.8 1.8v7.8a1.8 1.8 0 0 1-1.8 1.8h-7.2"
                   "a1.8 1.8 0 0 1-1.8-1.8v-7.8a1.8 1.8 0 0 1 1.8-1.8Z"),
            stroke("M15.2 5.2A1.8 1.8 0 0 0 13.6 4H6.2a1.8 1.8 0 0 0-1.8 1.8v7.8c0 .7.4 1.3 1 1.6"),
        )),
        0xE713: ("settings", s, union(
            stroke("M4 7.4h6.2M17.4 7.4H20M4 16.6h2.6M13.8 16.6H20"),
            stroke("M16.4 7.4a2.6 2.6 0 1 1-5.2 0 2.6 2.6 0 0 1 5.2 0Z"),
            stroke("M12.8 16.6a2.6 2.6 0 1 1-5.2 0 2.6 2.6 0 0 1 5.2 0Z"),
        )),
        0xE946: ("info", s, union(
            stroke("M20 12a8 8 0 1 1-16 0 8 8 0 0 1 16 0Z"), stroke("M12 11.6v4"), circle(12, 8.2, 1.25),
        )),
        0xE72E: ("lock", s, union(lock_body, stroke("M8.4 10.6V7.8a3.6 3.6 0 0 1 7.2 0v2.8"))),
        0xE785: ("unlock", s, union(lock_body, stroke("M8.4 10.6V7.4a3.6 3.6 0 0 1 6.9-1.4"))),
        0xE711: ("close", s, stroke("M6 6l12 12M18 6 6 18")),
    }


def to_glyph(path, scale):
    unit = UPEM / GRID * scale
    center = UPEM / 2
    pen = TTGlyphPen(None)
    # 网格 y 轴向下，字体 y 轴向上，并以 em 方框中心对齐。
    transform = (unit, 0, 0, -unit, center - 12 * unit, center + 12 * unit)
    outline = pathops.Path()
    path.draw(TransformPen(outline.getPen(glyphSet=None), transform))
    outline.simplify(fix_winding=True, clockwise=True)
    outline.draw(Cu2QuPen(pen, max_err=1.0))
    return pen.glyph()


def main():
    glyphs = {".notdef": TTGlyphPen(None).glyph()}
    cmap = {}
    for codepoint, (name, scale, path) in icons().items():
        glyphs[name] = to_glyph(path, scale)
        cmap[codepoint] = name

    builder = FontBuilder(UPEM, isTTF=True)
    builder.font.recalcTimestamp = False
    builder.setupGlyphOrder(list(glyphs))
    builder.setupCharacterMap(cmap)
    builder.setupGlyf(glyphs)
    glyf = builder.font["glyf"]
    builder.setupHorizontalMetrics({name: (UPEM, getattr(glyf[name], "xMin", 0)) for name in glyphs})
    builder.setupHorizontalHeader(ascent=UPEM, descent=0)
    builder.setupNameTable({
        "familyName": FAMILY,
        "styleName": "Regular",
        "uniqueFontIdentifier": FAMILY,
        "fullName": FAMILY,
        "psName": "LyriderIcons-Regular",
        "version": "Version 1.0",
    })
    builder.setupOS2(sTypoAscender=UPEM, sTypoDescender=0, sTypoLineGap=0, usWinAscent=UPEM, usWinDescent=0)
    builder.setupPost()
    # 不做网格对齐，只开灰度和对称平滑，避免小字号下线条粗细跳变。
    gasp = newTable("gasp")
    gasp.version = 1
    gasp.gaspRange = {0xFFFF: 0x000A}
    builder.font["gasp"] = gasp
    # 固定时间戳，保证相同输入生成相同文件。
    builder.font["head"].created = builder.font["head"].modified = 0

    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    builder.save(OUTPUT)
    print(f"{OUTPUT}: {len(cmap)} 个图标, {OUTPUT.stat().st_size} 字节")


if __name__ == "__main__":
    main()
