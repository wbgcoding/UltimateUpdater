"""Builds the geometry of the two animated icons (broom, trash can).

The outlines are not drawn by hand: both come from the Fluent System Icons "Regular" font that
ships inside the WPF-UI assembly (MIT, Microsoft). The script finds that font in the restored
Wpf.Ui.dll by scanning for an sfnt header whose name table says "FluentSystemIcons-Regular", reads
the glyphs ic_fluent_broom_24_regular and ic_fluent_delete_24_regular with fontTools, converts them
to path data in a 24x24 box and writes src/UltimateUpdater/Views/Controls/MotionIconGeometries.xaml.

The font gives each glyph as ONE set of contours: the broom's handle and head share an outline, and
so do the trash can's lid and body. fontTools has no boolean path cutting, so the script does not
cut. It writes the full glyph once plus one fixed clip shape per icon, and the dictionary builds
each moving part as a CombinedGeometry of the glyph and that clip (Intersect for the part that
moves, Exclude for the rest). The seams are the constants below, in font units.

Deterministic, and a file is only rewritten when its bytes change.

Run:  python tools/make-motion-icons.py [path to Wpf.Ui.dll]
Default dll: the net10.0-windows build of the WPF-UI package in the local NuGet cache.
"""

import io
import struct
import sys
from pathlib import Path

from fontTools.pens.basePen import decomposeQuadraticSegment
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.ttLib import TTFont

FONT_NAME = "FluentSystemIcons-Regular"
BROOM = "ic_fluent_broom_24_regular"
TRASH = "ic_fluent_delete_24_regular"

# Font units: the em is 500 units and maps onto the 24 unit box, y grows upward in the font.
EM = 500.0
BOX = 24.0
SCALE = BOX / EM

# Broom seam: the stick runs at 45 degrees up to the right. Everything with x + y >= BROOM_SEAM
# belongs to the fixed handle end, the rest (bristle head with the stick below the seam) is the
# head that sweeps. 860 cuts the stick about 2.6 px (at 24 px) below its tip, clear of the dome.
BROOM_SEAM = 860.0

# Trash seam: the lid (top bar plus its knob) is everything at or above the top edge of the body's
# inner opening. The script checks the value against the outline below, so a changed font fails
# loudly instead of cutting at the wrong place.
LID_SEAM_Y = 365.0

# Dust dots sit just outside the bristle edge (font units from the edge, dot radius).
DUST_OFFSET = 36.0
DUST_RADIUS = 17.0
DUST_FRACTIONS = (0.22, 0.5, 0.78)

OUTPUT = Path(__file__).resolve().parent.parent / "src" / "UltimateUpdater" / "Views" / "Controls" / "MotionIconGeometries.xaml"


def default_dll() -> Path:
    root = Path.home() / ".nuget" / "packages" / "wpf-ui"
    candidates = sorted(root.glob("*/lib/net10.0-windows*/Wpf.Ui.dll"))
    if not candidates:
        sys.exit("Wpf.Ui.dll not found; restore the project first or pass the path")
    return candidates[-1]


def load_font(dll: Path) -> TTFont:
    data = dll.read_bytes()
    start = 0
    while True:
        start = data.find(b"\x00\x01\x00\x00", start)
        if start < 0:
            sys.exit("no sfnt header with the expected font name in " + str(dll))
        try:
            table_count = struct.unpack(">H", data[start + 4:start + 6])[0]
            if 4 <= table_count <= 40:
                tags = []
                end = 0
                for index in range(table_count):
                    record = data[start + 12 + 16 * index:start + 28 + 16 * index]
                    offset, length = struct.unpack(">II", record[8:16])
                    tags.append(record[:4])
                    end = max(end, offset + length)
                if b"glyf" in tags and b"cmap" in tags:
                    font = TTFont(io.BytesIO(data[start:start + end]))
                    if font["name"].getDebugName(4) == FONT_NAME:
                        return font
        except (struct.error, Exception):  # a stray header inside other binary data
            pass
        start += 4


def point(x: float, y: float) -> tuple[float, float]:
    """Font units to the 24 box (y flipped)."""
    return x * SCALE, (EM - y) * SCALE


def number(value: float) -> str:
    text = f"{value:.3f}".rstrip("0").rstrip(".")
    return "0" if text in ("-0", "") else text


def glyph_path(font: TTFont, name: str) -> str:
    glyph_set = font.getGlyphSet()
    pen = DecomposingRecordingPen(glyph_set)
    glyph_set[name].draw(pen)
    parts = []

    def pair(p):
        x, y = point(*p)
        return f"{number(x)} {number(y)}"

    for op, args in pen.value:
        if op == "moveTo":
            parts.append("M" + pair(args[0]))
        elif op == "lineTo":
            parts.append("L" + pair(args[0]))
        elif op == "qCurveTo":
            for control, end in decomposeQuadraticSegment(args):
                parts.append("Q" + pair(control) + " " + pair(end))
        elif op in ("closePath", "endPath"):
            parts.append("Z")
        else:
            sys.exit("unexpected outline operation " + op)
    return " ".join(parts)


def contours(font: TTFont, name: str):
    table = font["glyf"]
    coords, ends, flags = table[name].getCoordinates(table)
    start = 0
    for end in ends:
        yield [(coords[i][0], coords[i][1], bool(flags[i] & 1)) for i in range(start, end + 1)]
        start = end + 1


def build(font: TTFont) -> str:
    broom_contours = list(contours(font, BROOM))
    trash_contours = list(contours(font, TRASH))

    # Broom: axis of the stick from its two straight edges (on-curve points between the dome and the tip).
    stick = [x - y for x, y, on in broom_contours[0] if on and 600 < x + y <= 910]
    if len(stick) != 4:
        sys.exit("broom outline changed: stick edges not found")
    axis = (max(stick) + min(stick)) / 2
    pivot_x, pivot_y = (BROOM_SEAM + axis) / 2, (BROOM_SEAM - axis) / 2

    # Handle clip: the triangle on the tip side of the seam line, big enough to cover the glyph.
    reach = 600.0
    clip = [(BROOM_SEAM - reach, reach), (reach, BROOM_SEAM - reach), (reach + 100, reach + 100)]
    handle_clip = "M" + " L".join(f"{number(point(x, y)[0])} {number(point(x, y)[1])}" for x, y in clip) + " Z"

    # Bristle edge: the straight lower left edge of the head, between its two rounded corners.
    left_corner = min((p for p in broom_contours[0] if p[2]), key=lambda p: p[0])
    bottom_corner = min((p for p in broom_contours[0] if p[2]), key=lambda p: p[1])
    ex, ey = bottom_corner[0] - left_corner[0], bottom_corner[1] - left_corner[1]
    length = (ex * ex + ey * ey) ** 0.5
    nx, ny = -ey / length, ex / length  # normal of the edge
    if nx + ny > 0:  # must point away from the head (down and left)
        nx, ny = -nx, -ny
    dust = []
    for fraction in DUST_FRACTIONS:
        cx = left_corner[0] + ex * fraction + nx * DUST_OFFSET
        cy = left_corner[1] + ey * fraction + ny * DUST_OFFSET
        dust.append(point(cx, cy))

    # Trash: contour 0 is the hole of the knob (its lower edge is the top of the lid bar), contour 1
    # the outer outline, contour 4 the opening of the body (its upper edge is the seam).
    if len(trash_contours) != 5:
        sys.exit("trash outline changed: expected 5 contours")
    knob_hole, outer, body_hole = trash_contours[0], trash_contours[1], trash_contours[4]
    bar_top = min(y for _, y, _ in knob_hole)
    seam_found = max(y for _, y, _ in body_hole)
    if abs(seam_found - LID_SEAM_Y) > 1.5:
        sys.exit(f"trash outline changed: body opening top is {seam_found}, expected {LID_SEAM_Y}")
    bar_left = min(x for x, _, _ in outer)
    bar_half = (bar_top - LID_SEAM_Y) / 2
    lid_pivot = point(bar_left + bar_half, LID_SEAM_Y + bar_half)
    lid_clip_height = (EM - LID_SEAM_Y) * SCALE

    broom_pivot = point(pivot_x, pivot_y)
    lines = [
        '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
        "    <!-- Generated by tools/make-motion-icons.py from the Fluent System Icons font shipped inside",
        "         WPF-UI (MIT, Microsoft). Never edit by hand: change the script and run it again.",
        "         All shapes live in a 24x24 box. The broom and the trash can are each one glyph outline;",
        "         the moving parts are built as CombinedGeometry of that glyph and one fixed clip shape. -->",
        "",
        "    <!-- Broom -->",
        f'    <Geometry x:Key="BroomGlyphGeometry">F1 {glyph_path(font, BROOM)}</Geometry>',
        f'    <Geometry x:Key="BroomHandleClipGeometry">{handle_clip}</Geometry>',
        '    <CombinedGeometry x:Key="BroomHandleGeometry" GeometryCombineMode="Intersect"',
        '                      Geometry1="{StaticResource BroomGlyphGeometry}" Geometry2="{StaticResource BroomHandleClipGeometry}"/>',
        '    <CombinedGeometry x:Key="BroomHeadGeometry" GeometryCombineMode="Exclude"',
        '                      Geometry1="{StaticResource BroomGlyphGeometry}" Geometry2="{StaticResource BroomHandleClipGeometry}"/>',
        f'    <Point x:Key="BroomPivot">{number(broom_pivot[0])},{number(broom_pivot[1])}</Point>',
    ]
    for index, (dx, dy) in enumerate(dust, start=1):
        radius = number(DUST_RADIUS * SCALE)
        lines.append(f'    <EllipseGeometry x:Key="BroomDust{index}Geometry" Center="{number(dx)},{number(dy)}" RadiusX="{radius}" RadiusY="{radius}"/>')
    lines += [
        "",
        "    <!-- Trash can -->",
        f'    <Geometry x:Key="TrashGlyphGeometry">F1 {glyph_path(font, TRASH)}</Geometry>',
        f'    <RectangleGeometry x:Key="TrashLidClipGeometry" Rect="-1,-1,{number(BOX + 2)},{number(lid_clip_height + 1)}"/>',
        '    <CombinedGeometry x:Key="TrashLidGeometry" GeometryCombineMode="Intersect"',
        '                      Geometry1="{StaticResource TrashGlyphGeometry}" Geometry2="{StaticResource TrashLidClipGeometry}"/>',
        '    <CombinedGeometry x:Key="TrashBodyGeometry" GeometryCombineMode="Exclude"',
        '                      Geometry1="{StaticResource TrashGlyphGeometry}" Geometry2="{StaticResource TrashLidClipGeometry}"/>',
        f'    <Point x:Key="TrashLidPivot">{number(lid_pivot[0])},{number(lid_pivot[1])}</Point>',
        "</ResourceDictionary>",
        "",
    ]
    return "\n".join(lines)


def write_if_changed(path: Path, text: str) -> bool:
    data = text.encode("utf-8")
    if path.exists() and path.read_bytes() == data:
        return False
    path.write_bytes(data)
    return True


def main() -> None:
    dll = Path(sys.argv[1]) if len(sys.argv) > 1 else default_dll()
    font = load_font(dll)
    changed = write_if_changed(OUTPUT, build(font))
    print(("wrote " if changed else "unchanged ") + str(OUTPUT))


if __name__ == "__main__":
    main()
