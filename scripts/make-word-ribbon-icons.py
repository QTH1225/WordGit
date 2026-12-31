#!/usr/bin/env python3
"""Generate Word-flavoured ribbon icons for the Word for Mac task pane add-in.

Draws at 4x supersampling on a 24x24 grid and downscales to 16/32/80 px PNGs.
Palette follows Microsoft Word: blue #2B579A, pale blue #E8F0FA, slate #5A6573,
plus restrained green/orange accents for add/remove/import actions.
"""
from pathlib import Path
from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "addins" / "word-officejs" / "ribbon-icons"
BLUE = (43, 87, 154, 255)
BLUE_DARK = (31, 63, 115, 255)
PALE = (232, 240, 250, 255)
PALE2 = (214, 227, 244, 255)
GRAY = (90, 101, 115, 255)
GRAY_LINE = (140, 150, 162, 255)
GRAY_LIGHT = (236, 239, 242, 255)
WHITE = (255, 255, 255, 255)
GREEN = (86, 130, 48, 255)
ORANGE = (197, 90, 17, 255)
RED = (184, 58, 46, 255)

S = 320  # master size (24*13.333), divisible by 16, 32, 80


def u(v):
    return v / 24.0 * S


def width(w):
    return max(1, round(w / 24.0 * S))


def line(d, pts, color=BLUE, w=1.7):
    pix = [(u(x), u(y)) for x, y in pts]
    d.line(pix, fill=color, width=width(w), joint="curve")
    r = width(w) / 2.0
    for x, y in pix:
        d.ellipse([x - r, y - r, x + r, y + r], fill=color)


def poly(d, pts, fill=None, outline=None, w=1.6):
    pix = [(u(x), u(y)) for x, y in pts]
    if fill is not None:
        d.polygon(pix, fill=fill)
    if outline is not None:
        d.line(pix + [pix[0]], fill=outline, width=width(w), joint="curve")


def rrect(d, box, radius=1.8, fill=None, outline=None, w=1.6):
    x0, y0, x1, y1 = [u(v) for v in box]
    d.rounded_rectangle([x0, y0, x1, y1], radius=u(radius) if radius < 24 else radius,
                        fill=fill, outline=outline, width=width(w) if outline else 0)


def circle(d, cx, cy, r, fill=None, outline=None, w=1.6):
    d.ellipse([u(cx - r), u(cy - r), u(cx + r), u(cy + r)], fill=fill,
              outline=outline, width=width(w) if outline else 0)


def arc(d, cx, cy, r, start, end, color=BLUE, w=1.7):
    d.arc([u(cx - r), u(cy - r), u(cx + r), u(cy + r)], start, end,
          fill=color, width=width(w))


def page(d, box=(7, 2.5, 17, 21.5), fold=2.6, fill=PALE, outline=BLUE, w=1.7):
    x0, y0, x1, y1 = box
    poly(d, [(x0, y0), (x1 - fold, y0), (x1, y0 + fold), (x1, y1), (x0, y1)],
         fill=fill, outline=outline, w=w)
    line(d, [(x1 - fold, y0), (x1 - fold, y0 + fold), (x1, y0 + fold)], outline, 1.3)


def text_lines(d, x0, x1, ys, color=GRAY_LINE, w=1.2):
    for y in ys:
        line(d, [(x0, y), (x1, y)], color, w)


def plus(d, cx, cy, r=4.2, color=GREEN):
    circle(d, cx, cy, r, fill=WHITE, outline=color, w=1.4)
    line(d, [(cx - r * 0.5, cy), (cx + r * 0.5, cy)], color, 1.6)
    line(d, [(cx, cy - r * 0.5), (cx, cy + r * 0.5)], color, 1.6)


def cross(d, cx, cy, r=4.2, color=RED):
    circle(d, cx, cy, r, fill=WHITE, outline=color, w=1.4)
    k = r * 0.42
    line(d, [(cx - k, cy - k), (cx + k, cy + k)], color, 1.6)
    line(d, [(cx + k, cy - k), (cx - k, cy + k)], color, 1.6)


def arrow_head(d, tip, direction, size=3.2, color=BLUE):
    x, y = tip
    if direction == "down":
        pts = [(x, y), (x - size * 0.8, y - size), (x + size * 0.8, y - size)]
    elif direction == "up":
        pts = [(x, y), (x - size * 0.8, y + size), (x + size * 0.8, y + size)]
    elif direction == "left":
        pts = [(x, y), (x + size, y - size * 0.8), (x + size, y + size * 0.8)]
    else:
        pts = [(x, y), (x - size, y - size * 0.8), (x - size, y + size * 0.8)]
    d.polygon([(u(a), u(b)) for a, b in pts], fill=color)


def tray(d, color=BLUE, fill=PALE):
    poly(d, [(4, 14), (20, 14), (18.2, 20.5), (5.8, 20.5)], fill=fill, outline=color, w=1.6)
    line(d, [(4, 14), (20, 14)], color, 1.6)


def cloud_shape(d, dy=0, fill=WHITE, outline=BLUE, w=1.6):
    # silhouette built from overlapping ellipses + base; outline via slightly bigger shape
    if outline is not None:
        circle(d, 8.5, 13 + dy, 4.6, fill=outline)
        circle(d, 14.5, 12 + dy, 5.4, fill=outline)
        rrect(d, (4, 13 + dy, 21, 19.5 + dy), 3, fill=outline)
    circle(d, 8.5, 13 + dy, 4.6 - w * 0.45, fill=fill)
    circle(d, 14.5, 12 + dy, 5.4 - w * 0.45, fill=fill)
    rrect(d, (4 + w * 0.45, 13 + dy + w * 0.45, 21 - w * 0.45, 19.5 + dy - w * 0.45), 3, fill=fill)


# ---------- individual icons ----------

def icon_commit(d):
    page(d, (6.5, 2.5, 17, 21.5))
    text_lines(d, 9.2, 14.2, [7.2, 10.5, 13.8])
    circle(d, 16.8, 16.8, 5.2, fill=BLUE, outline=WHITE, w=1.6)
    line(d, [(14.4, 16.9), (16.1, 18.5), (19.4, 15.1)], WHITE, 1.8)


def icon_graph(d):
    line(d, [(7.5, 4), (7.5, 20)], BLUE, 1.8)
    line(d, [(7.5, 11.5), (12.5, 11.5), (12.5, 7.5), (16.5, 7.5)], ORANGE, 1.7)
    line(d, [(12.5, 11.5), (12.5, 16.5), (16.5, 16.5)], BLUE, 1.7)
    for cy, col in [(4.5, BLUE), (11.5, BLUE), (20, BLUE), (7.5, ORANGE), (16.5, BLUE)]:
        cx = 7.5 if cy != 7.5 and cy != 16.5 else 16.5
        circle(d, cx, cy, 2.3, fill=WHITE, outline=col, w=1.8)


def icon_compare(d):
    rrect(d, (2.5, 4, 11, 19.5), 1.4, fill=WHITE, outline=GRAY, w=1.5)
    text_lines(d, 4.6, 8.9, [7.5, 10.5])
    line(d, [(4.6, 14.2), (7.2, 14.2)], GREEN, 1.7)
    line(d, [(8.1, 14.2), (8.9, 14.2)], GREEN, 1.7)
    rrect(d, (12.5, 4.5, 21.5, 20), 1.4, fill=PALE, outline=BLUE, w=1.7)
    text_lines(d, 14.6, 19.4, [8, 11])
    line(d, [(14.6, 14.7), (17.2, 14.7)], RED, 1.7)
    line(d, [(18.2, 14.7), (19.4, 14.7)], RED, 1.7)
    line(d, [(11.8, 11.5), (12.2, 11.5)], BLUE, 1.4)


def icon_import_review(d):
    page(d, (7, 2, 16.5, 14.5), fill=WHITE, outline=BLUE, w=1.6)
    text_lines(d, 9.5, 14.2, [6, 8.8], GRAY_LINE, 1.1)
    line(d, [(11.8, 10.2), (11.8, 15.2)], ORANGE, 1.9)
    arrow_head(d, (11.8, 17.2), "down", 3.4, ORANGE)
    poly(d, [(3.5, 16), (20.5, 16), (18.6, 21.2), (5.4, 21.2)], fill=PALE, outline=BLUE, w=1.7)
    line(d, [(7.2, 19.2), (16.8, 19.2)], BLUE, 1.3)


def icon_merge(d):
    line(d, [(6, 4), (6, 8), (11.8, 12.5)], ORANGE, 1.8)
    line(d, [(18, 4), (18, 8), (11.8, 12.5)], BLUE, 1.8)
    line(d, [(11.8, 12.5), (11.8, 17.5)], BLUE, 1.9)
    circle(d, 6, 4, 2.2, fill=WHITE, outline=ORANGE, w=1.7)
    circle(d, 18, 4, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    arrow_head(d, (11.8, 20.5), "down", 3.4, BLUE)


def icon_branch_new(d):
    line(d, [(7, 5), (7, 20)], BLUE, 1.8)
    line(d, [(7, 11.5), (11.5, 8), (15, 8)], ORANGE, 1.7)
    circle(d, 7, 4.5, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 7, 20, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 15.5, 8, 2.2, fill=WHITE, outline=ORANGE, w=1.7)
    plus(d, 17.8, 16.8, 4.4, GREEN)


def icon_branch_switch(d):
    line(d, [(6, 4), (6, 20)], BLUE, 1.8)
    line(d, [(18, 4), (18, 20)], GRAY_LINE, 1.8)
    circle(d, 6, 4.5, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 18, 4.5, 2.2, fill=WHITE, outline=GRAY_LINE, w=1.7)
    circle(d, 6, 19.5, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 18, 19.5, 2.2, fill=WHITE, outline=GRAY_LINE, w=1.7)
    line(d, [(9, 9), (15, 9)], ORANGE, 1.6)
    arrow_head(d, (16, 9), "right", 2.4, ORANGE)
    line(d, [(15, 15), (9, 15)], BLUE, 1.6)
    arrow_head(d, (8, 15), "left", 2.4, BLUE)


def icon_branch_delete(d):
    line(d, [(7, 5), (7, 20)], BLUE, 1.8)
    line(d, [(7, 11.5), (11.5, 8), (15, 8)], ORANGE, 1.7)
    circle(d, 7, 4.5, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 7, 20, 2.2, fill=WHITE, outline=BLUE, w=1.7)
    circle(d, 15.5, 8, 2.2, fill=WHITE, outline=ORANGE, w=1.7)
    cross(d, 17.8, 16.8, 4.4, RED)


def icon_preview(d):
    page(d, (5.5, 2.5, 16, 20.5))
    text_lines(d, 8.2, 13.5, [7.2, 10.2])
    # eye badge
    circle(d, 16.5, 16.5, 5.7, fill=WHITE, outline=BLUE, w=1.4)
    d.ellipse([u(12.7), u(14.4), u(20.3), u(18.6)], fill=WHITE, outline=BLUE, width=width(1.4))
    circle(d, 16.5, 16.5, 1.55, fill=BLUE)
    circle(d, 17.0, 16.0, 0.45, fill=WHITE)


def icon_export(d):
    page(d, (6.5, 2.5, 17, 20.5))
    text_lines(d, 9.2, 14.4, [7, 10])
    tray(d)
    line(d, [(12, 4.5), (12, 13)], ORANGE, 1.9)
    arrow_head(d, (12, 15.2), "down", 3.2, ORANGE)


def icon_restore(d):
    # clockwise loop with a gap at upper-left, arrowhead at top pointing left
    arc(d, 12, 12.6, 8.2, 270, 205, BLUE, 1.8)
    d.polygon([(u(8.4), u(4.4)), (u(12.2), u(1.9)), (u(12.2), u(6.9))], fill=BLUE)
    line(d, [(12, 8.4), (12, 12.6), (15.4, 14.6)], BLUE, 1.8)
    circle(d, 12, 12.6, 0.95, fill=BLUE)


def icon_project(d):
    rrect(d, (3, 4, 21, 20), 1.8, fill=WHITE, outline=BLUE, w=1.7)
    rrect(d, (3.2, 4.2, 9, 19.8), 1.4, fill=PALE, outline=BLUE, w=1.5)
    line(d, [(9, 4.2), (9, 19.8)], BLUE, 1.5)
    # mini folder in sidebar
    poly(d, [(4.6, 8), (6.2, 8), (6.9, 9), (7.8, 9), (7.8, 12.2), (4.6, 12.2)], fill=BLUE, outline=BLUE, w=1.1)
    # rows on right
    line(d, [(11.5, 8), (18.5, 8)], GRAY_LINE, 1.5)
    line(d, [(11.5, 11.8), (18.5, 11.8)], GRAY_LINE, 1.5)
    line(d, [(11.5, 15.6), (16, 15.6)], GRAY_LINE, 1.5)


def icon_overview(d):
    rrect(d, (3, 3.5, 11, 11), 1.6, fill=BLUE, outline=BLUE, w=1.4)
    line(d, [(5.5, 8.8), (5.5, 6.8)], WHITE, 1.5)
    line(d, [(7.6, 8.8), (7.6, 5.6)], WHITE, 1.5)
    rrect(d, (13, 3.5, 21, 11), 1.6, fill=PALE, outline=BLUE, w=1.5)
    line(d, [(15.2, 7.4), (18.8, 7.4)], BLUE, 1.5)
    rrect(d, (3, 13, 11, 20.5), 1.6, fill=PALE, outline=BLUE, w=1.5)
    line(d, [(5.2, 17), (8.8, 17)], BLUE, 1.5)
    rrect(d, (13, 13, 21, 20.5), 1.6, fill=WHITE, outline=GRAY_LINE, w=1.5)
    line(d, [(15.2, 17), (18.8, 17)], GRAY_LINE, 1.5)


def icon_pull(d):
    tray(d)
    line(d, [(12, 3.5), (12, 13.5)], BLUE, 2.0)
    arrow_head(d, (12, 15.8), "down", 3.6, BLUE)


def icon_push(d):
    tray(d)
    line(d, [(12, 14), (12, 4)], GREEN, 2.0)
    arrow_head(d, (12, 2.2), "up", 3.6, GREEN)


def icon_fetch(d):
    cloud_shape(d, dy=0.5, fill=WHITE, outline=BLUE, w=1.7)
    line(d, [(12, 8.5), (12, 15.5)], BLUE, 1.9)
    arrow_head(d, (12, 17.6), "down", 3.0, BLUE)


def icon_link(d):
    # two interlocking capsule links, diagonal
    def capsule(a, b, color, w):
        line(d, [a, b], color, w)
    capsule((6.2, 17.8), (11.2, 12.8), GRAY, 5.2)
    capsule((12.8, 11.2), (17.8, 6.2), ORANGE, 5.2)
    line(d, [(6.2, 17.8), (11.2, 12.8)], GRAY, 2.4)
    line(d, [(12.8, 11.2), (17.8, 6.2)], ORANGE, 2.4)
    # inner white cutouts to make them hollow rings
    capsule((6.4, 17.6), (10.8, 13.2), WHITE, 2.6)
    capsule((13.2, 10.8), (17.6, 6.4), WHITE, 2.6)
    # redraw outer stroke edges roughly
    line(d, [(7.4, 16.6), (10.2, 13.8)], GRAY, 0.9)
    line(d, [(13.8, 10.2), (16.6, 7.4)], ORANGE, 0.9)


def icon_clone(d):
    rrect(d, (3, 6, 14, 19.5), 1.8, fill=GRAY_LIGHT, outline=GRAY, w=1.6)
    rrect(d, (9, 3.5, 21, 17), 1.8, fill=PALE, outline=BLUE, w=1.8)
    # small folder glyph on the front tile
    poly(d, [(12, 7.2), (14.2, 7.2), (15.1, 8.4), (17.5, 8.4), (17.5, 13.4), (12, 13.4)],
         fill=BLUE, outline=BLUE, w=1.1)


def icon_settings(d):
    # 8-tooth gear silhouette
    import math
    pts = []
    teeth = 8
    for i in range(teeth):
        a0 = (i / teeth) * 2 * math.pi
        for da, r in [(-0.24, 7.6), (-0.18, 10.4), (0.18, 10.4), (0.24, 7.6)]:
            ang = a0 + da
            pts.append((12 + r * math.cos(ang), 12 + r * math.sin(ang)))
    d.polygon([(u(x), u(y)) for x, y in pts], fill=BLUE)
    circle(d, 12, 12, 4.7, fill=WHITE)
    circle(d, 12, 12, 2.2, outline=BLUE, w=1.5)


def icon_clean(d):
    # trash bin with sparkle
    rrect(d, (6, 7.5, 16.5, 20.5), 1.8, fill=PALE, outline=BLUE, w=1.7)
    line(d, [(4.5, 6.6), (18, 6.6)], BLUE, 1.9)
    line(d, [(9.2, 4.4), (13.3, 4.4)], BLUE, 1.9)
    line(d, [(9.2, 10.5), (9.2, 17.5)], GRAY, 1.3)
    line(d, [(13.2, 10.5), (13.2, 17.5)], GRAY, 1.3)
    # sparkle top-right
    cx, cy = 18.2, 6.2
    line(d, [(cx, cy - 2.7), (cx, cy + 2.7)], ORANGE, 1.5)
    line(d, [(cx - 2.7, cy), (cx + 2.7, cy)], ORANGE, 1.5)
    line(d, [(cx - 1.5, cy - 1.5), (cx + 1.5, cy + 1.5)], ORANGE, 1.0)
    line(d, [(cx + 1.5, cy - 1.5), (cx - 1.5, cy + 1.5)], ORANGE, 1.0)


ICONS = {
    "commit": icon_commit,
    "graph": icon_graph,
    "compare": icon_compare,
    "import-review": icon_import_review,
    "merge": icon_merge,
    "branch-new": icon_branch_new,
    "branch-switch": icon_branch_switch,
    "branch-delete": icon_branch_delete,
    "preview": icon_preview,
    "export": icon_export,
    "restore": icon_restore,
    "project": icon_project,
    "overview": icon_overview,
    "pull": icon_pull,
    "push": icon_push,
    "fetch": icon_fetch,
    "link": icon_link,
    "clone": icon_clone,
    "settings": icon_settings,
    "clean": icon_clean,
}


def render(name, draw_fn, sizes=(80, 32, 16)):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    draw_fn(d)
    for size in sizes:
        out = img.resize((size, size), Image.Resampling.LANCZOS)
        out.save(OUT / f"{name}-{size}.png")


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for name, fn in ICONS.items():
        render(name, fn)
    # contact sheet for review
    names = list(ICONS)
    sheet = Image.new("RGBA", (5 * 96, 4 * 96), (243, 242, 241, 255))
    for i, name in enumerate(names):
        icon = Image.open(OUT / f"{name}-80.png")
        x = (i % 5) * 96 + 8
        y = (i // 5) * 96 + 8
        sheet.alpha_composite(icon, (x, y))
    sheet.save("/tmp/wordgit-ribbon-icons-sheet.png")
    print(f"generated {len(ICONS)} icons x 3 sizes in {OUT}")


if __name__ == "__main__":
    main()
