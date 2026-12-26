"""Makes src/FinanceTracker.App/Assets/CategoryIcons.ttf from the drawings in icons.tsv.

    pip install fonttools skia-pathops
    python tools/category-icons/build.py

A line of icons.tsv is the character, the name, by how many degrees it is turned and an SVG path on a grid of 16 by 16, drawn with a
line 1 wide, as Windows' own icons are. Lines on .5 are sharp at the usual size. Never give a character to another icon: what a user
chose is stored by it. Add new ones at the end, also in CategoryIcons.cs.
"""
from pathlib import Path

import pathops
from fontTools.fontBuilder import FontBuilder
from fontTools.misc.transform import Transform
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.svgLib.path import parse_path
from fontTools.ttLib import newTable

HERE = Path(__file__).parent
TARGET = HERE.parent.parent / "src/FinanceTracker.App/Assets/CategoryIcons.ttf"
EM = 2048  # That and the ascent are the same as in Segoe Fluent Icons, so both stand at the same height.
UNIT = EM / 16


def outline(path, degrees):
    drawn = pathops.Path()
    place = Transform(UNIT, 0, 0, -UNIT, 0, EM).translate(8, 8).rotate(degrees * 3.141592653589793 / 180).translate(-8, -8)
    parse_path(path, TransformPen(drawn.getPen(glyphSet=None), place))
    drawn.stroke(UNIT, pathops.LineCap.ROUND_CAP, pathops.LineJoin.ROUND_JOIN, 4)
    drawn.convertConicsToQuads(1)
    drawn.simplify(fix_winding=True, clockwise=True)
    pen = TTGlyphPen(None)
    drawn.draw(pen)
    return pen.glyph()


def main():
    lines = [line.split("\t") for line in (HERE / "icons.tsv").read_text(encoding="utf-8").splitlines()]
    glyphs = {".notdef": TTGlyphPen(None).glyph(), "space": TTGlyphPen(None).glyph()}
    characters = {0x20: "space"}
    for code, _, degrees, path in lines:
        glyphs[f"uni{code}"] = outline(path, float(degrees))
        characters[int(code, 16)] = f"uni{code}"
    font = FontBuilder(EM, isTTF=True)
    font.setupGlyphOrder(list(glyphs))
    font.setupCharacterMap(characters)
    font.setupGlyf(glyphs)
    font.setupHorizontalMetrics({name: (EM, getattr(glyph, "xMin", 0)) for name, glyph in glyphs.items()})
    font.setupHorizontalHeader(ascent=EM, descent=0)
    font.setupNameTable({"familyName": "Offworld Category Icons", "styleName": "Regular", "uniqueFontIdentifier": "Offworld Category Icons",
                         "fullName": "Offworld Category Icons", "psName": "OffworldCategoryIcons-Regular", "version": "Version 1.0"})
    font.setupOS2(sTypoAscender=EM, sTypoDescender=0, sTypoLineGap=0, usWinAscent=EM, usWinDescent=0, fsSelection=64)
    font.setupPost()
    # Smooth at every size, as there are no hints.
    gasp = font.font["gasp"] = newTable("gasp")
    gasp.version, gasp.gaspRange = 1, {0xFFFF: 0x000A}
    # The same drawings give the same file.
    font.font.recalcTimestamp = False
    font.font["head"].created = font.font["head"].modified = 3_849_000_000
    font.save(TARGET)
    print(f"{len(lines)} icons, {TARGET.stat().st_size:,} bytes")


main()
