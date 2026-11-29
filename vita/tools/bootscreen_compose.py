#!/usr/bin/env python3
"""Kit #12 boot track (vita/notes/kit12-boot.md section 2): the boot-seq emblem set -- the loading screen recordings with the controller notice's
icon in the bottom-right corner, for the owner's boot sequence (SHEPHERD_K12_BOOTSEQ=1).

The owner's layout (2026-10-30): the game's own controller-notice icon (the 'Controller Recommended' screen of LoadMainMenu: the sprite
gamepad-modern-solid_EYE), moved to the BOTTOM-RIGHT corner as the mirror of the loading ring (bottom-left): the same edge distance, size and
baseline -- the SAME size as the ring, never smaller -- in the screen's red, with its USUAL animation (the notice's own entrance: the pop and the
colour sweep, ~1 s), then steady for the whole loading screen; no text ("connect a controller" dropped: a Vita always has its controls). The icon
is composited here, on the Mac, into every recording, so it costs nothing on the Vita:
  * the icon's pictures are the engine's own screenshots of the notice (vita/tools/bootscreen_record.sh's Mac run of level0, frames --icon-from
    .. --icon-to: its entrance, every second frame for the boot screen's 30 pictures a second, then the last one held), cut out around the icon
    (the notice draws it on black: the pixels are the icon over black), scaled by the ring's width over the icon's steady width (Lanczos), and
    recoloured to the screen's red (each channel times red / the icon's own steady colour: its flash stays a flash, in red);
  * placed as the ring's mirror on the owner's terms -- the same edge distance and the same BASELINE: the icon's steady pixels end on the
    same bottom row as the ring's pixels and as far from the right edge as the ring's are from the left (review fix: it was centred on the
    ring's middle, and the controller glyph is wider than tall, so it stood ~11 px above the ring's baseline). The ring's pixels are measured
    in the recordings (inside its box read from the engine, 21.6..108 x 11.2..97.6 px from the bottom-left, + 8 px), the glyph's in the
    icon's steady picture; after composing, the steady frame is measured again and the file is refused unless both edges match exactly
    (--nudge DX,DY, test only, shifts the icon: the negative control). Over the recording's black there (refused when that area is not black
    in every frame); icon-box rows / columns past the screen are dropped only when they are black in every icon picture;
  * the recording's intro is extended by the icon's entrance where the entrance is longer (the first loop pictures with the icon still moving);
    the loop then starts where the icon is steady -- the same 180 pictures, rotated, so it still loops exactly; lossless, with
    bootscreen_pack.py's playback check (no check, no file).
DEVICE KIT 15.1 (track bootlooks, vita/notes/kit15-1-bootlooks.md): THE ICON REBALANCED (the owner's design, approved 2026-11-25: "a hair
smaller ... balanced to look like it goes on the opposite side of the ring loader"; it replaces the 30 Oct "same size, never smaller"). Three
options, each off by default (the defaults give kit 13.1's set byte for byte):
  * --icon-lit-w N: the icon's steady glyph N px wide (its lit pixels), the aspect kept (one Lanczos scale for both axes, the first scale in
    0.001 steps around the estimate whose steady picture is N px wide); --icon-scale S names the scale itself;
  * --place middle: the glyph's lit box CENTRED on the ring's middle line, as the ring's mirror -- its middle column (W - 1) - the ring's middle
    column, its middle row the ring's (the ring's lit box over its whole loop: it turns) or --icon-mid X,Y; THE MIDDLE CHECK (instead of the
    edge check): the composed steady glyph's middle within half a pixel of the target in both axes (a half pixel is all an even width or height
    can do), its width = --icon-lit-w; --nudge shifts it (the negative control: refused);
  * --red ring: the ring's own red from the SAME recording -- the mean colour of the ring's SOLID line pixels (lit, and all 8 neighbours lit:
    no anti-aliased edge) over the first recording's loop, outside the crown (from --ring-solid-r of the ring's outer radius outwards);
    --recolour hue: the icon's own colours turned to that red by ONE hue shift, ONE saturation factor and ONE brightness factor (HSV), taken
    from the icon's own solid colour (the commonest colour of its solid pixels in the steady picture) -> the red: the steady glyph lands on the
    red exactly, black stays black, its edges stay edges, its entrance (the pop, the colour sweep, the white flash) stays its own in the new
    red (kit 12's per-channel rule cannot give a red with blue in it from an icon with none: its blue gain would be red / 1); THE COLOUR CHECK:
    the commonest colour of the composed steady glyph's solid pixels = the red;
  * --against DIR: every written file is compared, frame by frame, with the same-named recording in DIR (today's set): the same frame count
    and loop, and every pixel outside the two icon rectangles (DIR's icon -- its lit pixels in the bottom-right corner over all its frames --
    and this one's) equal, else nothing is written.
The output is GAME-DERIVED (the owner's copy, drawn): the owner folder only, never in git, never in a VPK.
usage: bootscreen_compose.py <icon shots dir> <in.shb>... -o <out dir> [--icon-from 543 --icon-to 606] [--ring-x0 21.6 --ring-x1 108 --ring-y0 11.2 --ring-y1 97.6]
       [--icon-box 430,223,100,76] [--icon-w 75] [--red 253,29,3 | ring] [--nudge DX,DY (test only: must be refused)]
       kit 15.1: [--icon-lit-w N | --icon-scale S] [--place baseline|middle] [--icon-mid X,Y] [--recolour gain|hue] [--ring-solid-r 0.8] [--against DIR]
Only reads its inputs; standard library + the local ffmpeg (no download)."""
import argparse, colorsys, os, struct, subprocess, sys, zlib
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import bootscreen_set as bs
import bootscreen_pack as bp

W, H = 960, 544
ROW, FRAME = W * 4, W * 544 * 4

def run(cmd):
    r = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if r.returncode: sys.stderr.write(r.stderr.decode("utf-8", "replace")[-2000:]); raise SystemExit(f"failed: {' '.join(cmd[:3])} ...")
    return r.stdout

def icon_frames(shots, f0, f1, box, scale, red, mode="gain"):
    """the icon's pictures: cut, scaled, recoloured -- (w, h, [rgb bytes per picture], the icon's own colour the recolour started from)"""
    x, y, w, h = box
    ow, oh = round(w * scale), round(h * scale)
    nums = list(range(f0, f1 + 1, 2))
    if nums[-1] != f1: nums.append(f1)
    pics = []
    for n in nums:
        p = os.path.join(shots, f"f{n:05d}.png")
        if not os.path.exists(p): raise SystemExit(f"icon screenshot missing: {p}")
        pics.append(run(["ffmpeg", "-v", "error", "-i", p, "-vf", f"crop={w}:{h}:{x}:{y},scale={ow}:{oh}:flags=lanczos", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]))
    last = pics[-1]
    if mode == "hue":   # kit 15.1: one hue shift + one saturation and one brightness factor, from the icon's own solid colour to the red
        sc = solid_mode(last, ow, oh)
        if sc is None: raise SystemExit("the icon's steady picture has no solid pixel")
        f = hue_map(sc, red)
        cache = {}
        out = []
        for p in pics:
            b = bytearray(len(p))
            for i in range(0, len(p), 3):
                k = p[i:i + 3]
                v = cache.get(k)
                if v is None: v = cache[k] = f(k)
                b[i:i + 3] = v
            out.append(bytes(b))
        return ow, oh, out, sc
    # the icon's own steady colour: the brightest pixels of the last (steady) picture
    px = sorted((last[i] + last[i + 1] + last[i + 2], i) for i in range(0, len(last), 3))
    top = [i for _, i in px[-max(1, len(px) // 50):]]
    sc = [max(1.0, sum(last[i + c] for i in top) / len(top)) for c in range(3)]
    gain = [red[c] / sc[c] for c in range(3)]
    out = []
    for p in pics:
        b = bytearray(len(p))
        for i in range(0, len(p), 3):
            for c in range(3): b[i + c] = min(255, int(p[i + c] * gain[c] + 0.5))
        out.append(bytes(b))
    return ow, oh, out, sc

def hue_map(own, red):
    """kit 15.1 --recolour hue: rgb bytes -> rgb bytes; own -> red exactly (HSV: hue + (red's - own's), saturation x red's / own's, value x red's /
    own's, each clamped to 1); black stays black, a scaled copy of own (an edge over black) a scaled copy of red, white stays white (x the value)"""
    ho, so, vo = colorsys.rgb_to_hsv(*(c / 255 for c in own))
    hr, sr, vr = colorsys.rgb_to_hsv(*(c / 255 for c in red))
    if vo <= 0 or so <= 0: raise SystemExit(f"the icon's own colour {tuple(own)} has no hue to turn")
    dh, sf, vf = hr - ho, sr / so, vr / vo
    def f(px):
        h, s, v = colorsys.rgb_to_hsv(px[0] / 255, px[1] / 255, px[2] / 255)
        rgb = colorsys.hsv_to_rgb((h + dh) % 1.0, min(1.0, s * sf), min(1.0, v * vf))
        return bytes(min(255, max(0, int(c * 255 + 0.5))) for c in rgb)
    return f

def solid_px(rgb, w, h, x0=0, y0=0, x1=None, y1=None, keep=None):
    """the SOLID pixels of an rgb picture (lit, and all 8 neighbours lit: no anti-aliased edge) inside x0..x1-1, y0..y1-1 (and keep(x, y)): their colours"""
    x1 = w if x1 is None else x1; y1 = h if y1 is None else y1
    def lit(i, j): o = (j * w + i) * 3; return max(rgb[o], rgb[o + 1], rgb[o + 2]) >= LIT
    out = []
    for j in range(max(1, y0), min(h - 1, y1)):
        for i in range(max(1, x0), min(w - 1, x1)):
            if keep is not None and not keep(i, j): continue
            if all(lit(i + di, j + dj) for dj in (-1, 0, 1) for di in (-1, 0, 1)):
                o = (j * w + i) * 3; out.append(bytes(rgb[o:o + 3]))
    return out

def solid_mode(rgb, w, h):
    """the commonest colour of a picture's solid pixels (None without one)"""
    cnt = {}
    for c in solid_px(rgb, w, h): cnt[c] = cnt.get(c, 0) + 1
    return tuple(max(cnt.items(), key=lambda kv: (kv[1], kv[0]))[0]) if cnt else None

def rgba_to_rgb(fr, x0, y0, x1, y1):
    """a whole-screen RGBA frame's rectangle x0..x1-1, y0..y1-1 as rgb bytes"""
    out = bytearray()
    for y in range(y0, y1):
        row = fr[y * ROW + 4 * x0:y * ROW + 4 * x1]
        for k in range(0, len(row), 4): out += row[k:k + 3]
    return bytes(out)

def ring_red(loop, ring, frac):
    """kit 15.1 --red ring: the mean colour of the ring's solid line pixels over the loop's frames -- inside the ring's lit box (+ 1 px), from frac
    of its outer radius outwards (the crown inside it is another colour); (red, how many pixels, the inner radius)"""
    x0, x1, y0, y1 = ring
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    r_in = frac * max(x1 - x0, y1 - y0) / 2
    bx0, by0, bx1, by1 = max(0, x0 - 1), max(0, y0 - 1), min(W, x1 + 2), min(H, y1 + 2)
    bw, bh = bx1 - bx0, by1 - by0
    keep = lambda i, j: ((bx0 + i - cx) ** 2 + (by0 + j - cy) ** 2) >= r_in * r_in
    tot, n = [0, 0, 0], 0
    for fr in loop:
        for c in solid_px(rgba_to_rgb(fr, bx0, by0, bx1, by1), bw, bh, keep=keep):
            tot[0] += c[0]; tot[1] += c[1]; tot[2] += c[2]; n += 1
    if not n: raise SystemExit("the ring has no solid pixel: no red to take")
    return [int(t / n + 0.5) for t in tot], n, r_in

def scale_for_lit_w(shots, f1, box, want, est):
    """kit 15.1 --icon-lit-w: the scale (0.001 steps, nearest the estimate first) whose steady picture's glyph is `want` px wide"""
    x, y, w, h = box
    p = os.path.join(shots, f"f{f1:05d}.png")
    def lit_w(s):
        ow, oh = round(w * s), round(h * s)
        rgb = run(["ffmpeg", "-v", "error", "-i", p, "-vf", f"crop={w}:{h}:{x}:{y},scale={ow}:{oh}:flags=lanczos", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"])
        b = rgb_box(rgb, ow, oh)
        return (b[1] - b[0] + 1, b[3] - b[2] + 1) if b else (0, 0)
    for k in range(0, 61):
        for s in ((est + k * 0.001,) if k == 0 else (est - k * 0.001, est + k * 0.001)):
            s = round(s, 3)
            lw, lh = lit_w(s)
            if lw == want: return s, lw, lh
    raise SystemExit(f"no scale within 0.06 of {est:.3f} gives a {want} px wide glyph: nothing written")

def compose(fr, icon, at):
    """fr: whole-screen RGBA; icon: (w, h, rgb); at: (x, y) top-left -- the icon's pixels replace the (black) screen there"""
    w, h, rgb = icon
    x0, y0 = at
    b = bytearray(fr)
    for j in range(h):
        o = ((y0 + j) * W + x0) * 4
        for i in range(w):
            r, g, bb = rgb[(j * w + i) * 3:(j * w + i) * 3 + 3]
            b[o + 4 * i] = r; b[o + 4 * i + 1] = g; b[o + 4 * i + 2] = bb; b[o + 4 * i + 3] = 255
    return bytes(b)

LIT = 8   # a pixel of the glyph / the ring: some channel >= 8 (both are drawn on black)

def rgb_box(rgb, w, h):
    """the lit pixels' box in an rgb picture: (x0, x1, y0, y1) inclusive, or None"""
    xs, ys = [], []
    for j in range(h):
        row = rgb[j * w * 3:(j + 1) * w * 3]
        for i in range(w):
            if max(row[3 * i], row[3 * i + 1], row[3 * i + 2]) >= LIT: xs.append(i); ys.append(j)
    return (min(xs), max(xs), min(ys), max(ys)) if xs else None

def screen_box(frames, x0, y0, x1, y1):
    """the lit pixels' box over these whole-screen RGBA frames inside x0..x1-1, y0..y1-1: (x0, x1, y0, y1) inclusive, or None"""
    bx = None
    for fr in frames:
        for y in range(y0, y1):
            o = y * ROW
            for x in range(x0, x1):
                p = o + 4 * x
                if max(fr[p], fr[p + 1], fr[p + 2]) >= LIT:
                    bx = (x, x, y, y) if bx is None else (min(bx[0], x), max(bx[1], x), min(bx[2], y), max(bx[3], y))
    return bx

def clip_icon(pics, iw, ih, at):
    """drop the icon-box rows / columns that fall off the screen -- only when black in every icon picture (else refuse)"""
    x0, y0 = at
    cl, ct, cr, cb = max(0, -x0), max(0, -y0), max(0, x0 + iw - W), max(0, y0 + ih - H)
    if not (cl or ct or cr or cb): return pics, iw, ih, at
    nw, nh = iw - cl - cr, ih - ct - cb
    out = []
    for p in pics:
        for j in range(ih):
            for i in range(iw):
                if (i < cl or i >= iw - cr or j < ct or j >= ih - cb) and max(p[(j * iw + i) * 3:(j * iw + i) * 3 + 3]) >= LIT:
                    raise SystemExit(f"the icon's lit pixels fall off the screen at ({x0 + i},{y0 + j}): nothing written")
        out.append(b"".join(p[(j * iw + cl) * 3:(j * iw + cl + nw) * 3] for j in range(ct, ct + nh)))
    return out, nw, nh, (x0 + cl, y0 + ct)

def area_black(fr, x0, y0, w, h):
    for j in range(h):
        o = ((y0 + j) * W + x0) * 4
        row = fr[o:o + 4 * w]
        if any(row[k] or row[k + 1] or row[k + 2] for k in range(0, len(row), 4)): return False
    return True

def encode(frames, k0, rate, src_fnv):
    """bootscreen_pack.py's encoding and playback check, on whole frames (k0 = the loop's first frame)"""
    period = len(frames) - k0
    rects = [(0, 0, W, H)]
    for k in range(1, len(frames)):
        r = bp.bbox(frames[k], frames[k - 1])
        if k == k0: r = bp.union(r, bp.bbox(frames[k], frames[-1]))
        rects.append(r)
    payload = [None if r is None else bp.crop(frames[k], r) for k, r in enumerate(rects)]
    idx, data, max_raw = b"", b"", 0
    for k, r in enumerate(rects):
        ff = bp.fnv32(frames[k])
        if r is None: idx += struct.pack("<4H4I", 0, 0, 0, 0, 0, 0, 0, ff); continue
        z = zlib.compress(payload[k], 9)
        idx += struct.pack("<4H4I", r[0], r[1], r[2], r[3], len(data), len(z), bp.fnv32(payload[k]), ff); data += z
        max_raw = max(max_raw, len(payload[k]))
    bufs = [bytearray(FRAME), bytearray(FRAME)]
    order = list(range(len(frames))) + [k0 + i for i in range(period)] * 2
    prev = None
    for n, k in enumerate(order):
        buf = bufs[n & 1]
        for kk in ([prev] if prev is not None else []) + [k]:
            if rects[kk] is not None: bp.paste(buf, rects[kk], payload[kk])
        if bytes(buf) != frames[k]: raise SystemExit(f"the playback check failed at step {n} (frame {k}): nothing written")
        prev = k
    hdr = struct.pack("<15I", bp.MAGIC, 1, 64, W, H, len(frames), k0, rate, 1, 64, 64 + len(idx), len(data), max_raw, bp.fnv32(idx), src_fnv)
    hdr += struct.pack("<I", bp.fnv32(hdr))
    return hdr + idx + data, len(order)

def against(path, out, old_dir, new_rect):
    """kit 15.1 --against: the composed frames vs the same-named recording in old_dir -- the same frames and loop, every pixel outside the old
    icon's rectangle (its lit pixels in the bottom-right corner over all its frames) and the new one's equal; -> (old rect, pixels that differ inside)"""
    op = os.path.join(old_dir, os.path.basename(path))
    hd, rects = bs.read_shb(op)
    old = list(bs.frames(hd, rects))
    if len(old) != len(out[0]) or hd["loop_start"] != out[1]:
        raise SystemExit(f"{path}: --against {op}: {len(old)} frames, loop {hd['loop_start']} vs {len(out[0])}, loop {out[1]}: nothing written")
    ob = screen_box(old, 700, 400, W, H)
    if ob is None: raise SystemExit(f"{op}: no icon in the bottom-right corner")
    rs = [(ob[0], ob[2], ob[1] + 1, ob[3] + 1), (new_rect[0], new_rect[1], new_rect[0] + new_rect[2], new_rect[1] + new_rect[3])]
    inside = 0
    for k, (a, b) in enumerate(zip(old, out[0])):
        if a == b: continue
        for y in range(H):
            ra, rb = a[y * ROW:(y + 1) * ROW], b[y * ROW:(y + 1) * ROW]
            if ra == rb: continue
            cut = sorted((x0, x1) for x0, y0, x1, y1 in rs if y0 <= y < y1)
            x = 0
            for x0, x1 in cut + [(W, W)]:
                if x < x0 and ra[4 * x:4 * x0] != rb[4 * x:4 * x0]:
                    raise SystemExit(f"{path}: --against: frame {k} row {y} differs from {op} OUTSIDE the icons' rectangles {rs}: nothing written")
                x = max(x, x1)
            inside += sum(1 for q in range(0, ROW, 4) if ra[q:q + 4] != rb[q:q + 4])
    return rs[0], inside

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("icon_shots"); ap.add_argument("shb", nargs="+"); ap.add_argument("-o", "--out", required=True)
    ap.add_argument("--icon-from", type=int, default=543); ap.add_argument("--icon-to", type=int, default=606)
    ap.add_argument("--icon-box", default="430,223,100,76"); ap.add_argument("--icon-w", type=float, default=75.0)
    ap.add_argument("--ring-x0", type=float, default=21.6); ap.add_argument("--ring-x1", type=float, default=108.0)
    ap.add_argument("--ring-y0", type=float, default=11.2); ap.add_argument("--ring-y1", type=float, default=97.6)
    ap.add_argument("--red", default="253,29,3", help="R,G,B or 'ring' (kit 15.1: the ring's solid line pixels' mean colour in the first recording)")
    ap.add_argument("--nudge", default="0,0", help="TEST ONLY: shift the icon by DX,DY px -- the edge / middle check must refuse it (negative control)")
    ap.add_argument("--icon-lit-w", type=int, default=0, help="kit 15.1: the steady glyph's lit width in px (the aspect kept); 0 = the ring's width (kit 12)")
    ap.add_argument("--icon-scale", type=float, default=0.0, help="kit 15.1: the Lanczos scale itself (wins over --icon-lit-w)")
    ap.add_argument("--place", choices=("baseline", "middle"), default="baseline", help="kit 15.1: middle = centred on the ring's middle line, mirrored")
    ap.add_argument("--icon-mid", default="", help="kit 15.1, with --place middle: the glyph's middle X,Y (default: the ring's middle, mirrored)")
    ap.add_argument("--recolour", choices=("gain", "hue"), default="gain", help="kit 15.1: hue = one hue shift + saturation / brightness factors")
    ap.add_argument("--ring-solid-r", type=float, default=0.8, help="kit 15.1, --red ring: the ring's pixels from this share of its outer radius outwards")
    ap.add_argument("--against", default="", help="kit 15.1: compare every output with the same-named recording in this folder (outside the icons: equal)")
    a = ap.parse_args()
    nudge = tuple(int(v) for v in a.nudge.split(","))
    box = tuple(int(v) for v in a.icon_box.split(","))
    ring_w = a.ring_x1 - a.ring_x0
    scale = ring_w / a.icon_w                     # the same size as the ring, never smaller (kit 12; kit 15.1: --icon-lit-w / --icon-scale)
    # the ring's pixels: its box from the engine (bottom-left, + 8 px), measured in the first recording's loop (the ring rotates: the union)
    rx0, rx1 = max(0, int(a.ring_x0) - 8), min(W, int(a.ring_x1 + 0.999) + 8)
    ry0, ry1 = max(0, H - int(a.ring_y1 + 0.999) - 8), min(H, H - int(a.ring_y0) + 8)
    hd0, rects0 = bs.read_shb(a.shb[0])
    fr0 = list(bs.frames(hd0, rects0))
    ring = screen_box(fr0[hd0["loop_start"]:], rx0, ry0, rx1, ry1)
    if ring is None: raise SystemExit(f"{a.shb[0]}: no ring pixels inside {rx0}..{rx1 - 1} x {ry0}..{ry1 - 1}: nothing written")
    red_note = ""
    if a.red == "ring":
        red, nsolid, r_in = ring_red(fr0[hd0["loop_start"]:], ring, a.ring_solid_r)
        red_note = f" (the ring's solid line pixels' mean: {nsolid} pixels over the loop's {len(fr0) - hd0['loop_start']} frames, {r_in:.1f} px and more from its middle)"
    else:
        red = [int(v) for v in a.red.split(",")]
    if a.icon_scale: scale = a.icon_scale
    elif a.icon_lit_w:
        b0 = rgb_box(run(["ffmpeg", "-v", "error", "-i", os.path.join(a.icon_shots, f"f{a.icon_to:05d}.png"), "-vf",
                          f"crop={box[2]}:{box[3]}:{box[0]}:{box[1]},scale={round(box[2] * scale)}:{round(box[3] * scale)}:flags=lanczos", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]),
                     round(box[2] * scale), round(box[3] * scale))
        scale, _, _ = scale_for_lit_w(a.icon_shots, a.icon_to, box, a.icon_lit_w, round(scale * a.icon_lit_w / (b0[1] - b0[0] + 1), 3))
    iw, ih, pics, steady = icon_frames(a.icon_shots, a.icon_from, a.icon_to, box, scale, red, a.recolour)
    g = rgb_box(pics[-1], iw, ih)                 # the glyph's steady pixels in the icon picture
    if g is None: raise SystemExit("the icon's steady picture has no lit pixel")
    if a.place == "middle":
        if a.icon_mid: want_mx, want_my = (float(v) for v in a.icon_mid.split(","))
        else: want_mx, want_my = (W - 1) - (ring[0] + ring[1]) / 2, (ring[2] + ring[3]) / 2
        # the glyph's middle on the target: the nearest whole-pixel place (a half pixel left only by an even width / height; .5 rounds up)
        at = (int(want_mx - (g[0] + g[1]) / 2 + 0.5 + 1000) - 1000 + nudge[0], int(want_my - (g[2] + g[3]) / 2 + 0.5 + 1000) - 1000 + nudge[1])
    else:
        # the same edge distance and baseline: the glyph's last row = the ring's last row, its last column as far from the right edge as
        # the ring's first column is from the left
        want_r, want_b = (W - 1) - ring[0], ring[3]
        at = (want_r - g[1] + nudge[0], want_b - g[3] + nudge[1])
    pics, iw, ih, at = clip_icon(pics, iw, ih, at)
    g = rgb_box(pics[-1], iw, ih)
    if at[0] < 0 or at[1] < 0 or at[0] + iw > W or at[1] + ih > H: raise SystemExit(f"the icon ({iw} x {ih} at {at}) does not fit the screen")
    os.makedirs(a.out, exist_ok=True)
    E = len(pics)                                 # the entrance's pictures (the last one = steady)
    for path in a.shb:
        if path == a.shb[0]: hd, fr = hd0, fr0
        else:
            hd, rects = bs.read_shb(path)
            fr = list(bs.frames(hd, rects))
        k0 = hd["loop_start"]; period = len(fr) - k0
        rb = screen_box(fr[k0:], rx0, ry0, rx1, ry1)
        if rb is None: raise SystemExit(f"{path}: no ring pixels inside {rx0}..{rx1 - 1} x {ry0}..{ry1 - 1}: nothing written")
        if rb != ring: raise SystemExit(f"{path}: the ring's pixels {rb} differ from the first recording's {ring}: nothing written")
        for f in fr:
            if not area_black(f, at[0], at[1], iw, ih): raise SystemExit(f"{path}: the corner is not black in every frame: nothing written")
        intro = fr[:k0]; loop = fr[k0:]
        extra = max(0, E - 1 - len(intro))        # loop pictures still carrying the entrance
        out = [compose(f, (iw, ih, pics[min(i, E - 1)]), at) for i, f in enumerate(intro)]
        out += [compose(loop[j % period], (iw, ih, pics[min(len(intro) + j, E - 1)]), at) for j in range(extra)]
        k1 = len(out)
        out += [compose(loop[(extra + m) % period], (iw, ih, pics[E - 1]), at) for m in range(period)]
        ib = screen_box([out[-1]], at[0], at[1], at[0] + iw, at[1] + ih)
        if a.place == "middle":
            # THE MIDDLE CHECK (kit 15.1): the composed steady glyph's middle within half a pixel of the target in both axes, its width the asked one
            mx, my = ((ib[0] + ib[1]) / 2, (ib[2] + ib[3]) / 2) if ib else (-1, -1)
            if ib is None or abs(mx - want_mx) > 0.5 or abs(my - want_my) > 0.5 or (a.icon_lit_w and ib[1] - ib[0] + 1 != a.icon_lit_w):
                raise SystemExit(f"{path}: THE MIDDLE CHECK failed -- icon pixels {ib} (middle {mx}, {my}) vs the target middle ({want_mx}, {want_my})"
                                 f"{f', width {a.icon_lit_w}' if a.icon_lit_w else ''}: nothing written")
            place_note = (f"the ring's mirror on its middle line -- middle check: its pixels x {ib[0]}..{ib[1]} y {ib[2]}..{ib[3]} ({ib[1] - ib[0] + 1} x {ib[3] - ib[2] + 1}), "
                          f"middle ({mx:g}, {my:g}) vs the target ({want_mx:g}, {want_my:g}){'' if a.icon_mid else ' = the ring' + chr(39) + 's middle (' + format((ring[0] + ring[1]) / 2, 'g') + ', ' + format((ring[2] + ring[3]) / 2, 'g') + ') mirrored'}; x {scale:.3f}")
        else:
            # THE EDGE CHECK: in the composed steady frame, the icon's lit pixels (inside its box: black in the recording, area_black above) end on
            # the ring's bottom row and as far from the right edge as the ring's begin from the left -- exactly, or nothing is written
            if ib is None or ib[3] != ring[3] or (W - 1) - ib[1] != ring[0]:
                raise SystemExit(f"{path}: THE EDGE CHECK failed -- icon pixels {ib} vs the ring's {ring} (wanted the last row {ring[3]}, the last column {(W - 1) - ring[0]}): nothing written")
            place_note = (f"the ring's mirror -- edge check: its pixels end on row {ib[3]} = the ring's baseline, {(W - 1) - ib[1]} px from the right = the ring's "
                          f"{ring[0]} from the left; x {scale:.3f}{' = the ring' + chr(39) + 's width' if not (a.icon_scale or a.icon_lit_w) else ''}")
        col_note = ""
        if a.red == "ring" or a.recolour == "hue":
            # THE COLOUR CHECK (kit 15.1): the commonest colour of the composed steady glyph's solid pixels = the red
            sm = solid_mode(rgba_to_rgb(out[-1], at[0], at[1], at[0] + iw, at[1] + ih), iw, ih)
            if sm is None or list(sm) != list(red):
                raise SystemExit(f"{path}: THE COLOUR CHECK failed -- the steady glyph's solid colour {sm} vs the red {tuple(red)}: nothing written")
            sp = solid_px(rgba_to_rgb(out[-1], at[0], at[1], at[0] + iw, at[1] + ih), iw, ih)
            col_note = f"; colour check: {sum(1 for c in sp if list(c) == list(red))} of its {len(sp)} solid pixels = {tuple(red)}"
        ag_note = ""
        if a.against:
            orect, inside = against(path, (out, k1), a.against, (at[0], at[1], iw, ih))
            ag_note = (f"; against {a.against}: {len(out)} frames, loop {k1} = its; every pixel outside its icon (x {orect[0]}..{orect[2] - 1} y {orect[1]}..{orect[3] - 1}) "
                       f"and this icon (x {at[0]}..{at[0] + iw - 1} y {at[1]}..{at[1] + ih - 1}) equal in every frame; {inside} pixel(s) differ inside them in all")
        body, shown = encode(out, k1, hd["rate_num"] // max(1, hd["rate_den"]), hd["src_fnv"])
        dst = os.path.join(a.out, os.path.basename(path))
        with open(dst + ".tmp", "wb") as f: f.write(body)
        os.replace(dst + ".tmp", dst)
        print(f"{os.path.basename(path)}: + the controller icon ({iw} x {ih} at {at[0]},{at[1]}: {place_note}; the notice's frames "
              f"f{a.icon_from}..f{a.icon_to} every 2nd = {E} pictures, then held; recoloured ({a.recolour}) from its own {tuple(round(c) for c in steady)} to {tuple(red)}{red_note}{col_note}); "
              f"intro {len(intro)} -> {k1} pictures, loop {period} (rotated by {extra}){ag_note}; {len(body)} B; playback check: {shown} frames shown, every one = its composed frame")

if __name__ == "__main__":
    main()
