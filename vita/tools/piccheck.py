#!/usr/bin/env python3
"""Kit #13 looks: the PC-capture picture check -- key Mac screens against the owner's PC captures, every kit, as a report with a threshold.

The owner's PC captures (the game on his PC, owner-local: never in git) are 1920x1080 frames, optionally under a 44 px window bar (1920x1124).
A Mac shot is the engine's 960x544 GL frame of the same screen (a scripted route, SHEPHERD_SHOT_FRAMES). The PC frame is brought to the Vita's
picture: the bar dropped, scaled by 544 / 1080 (the cameras keep their vertical field of view, so the world keeps its size per screen row) and
centre-cropped to 960 columns. Both are then box-filtered to 240 x 136 (4 x 4 Vita pixels per cell: the Stylizer's hatching, single-pixel
edges and text anti-aliasing average out) and compared in CIELAB (D65):

  dE     = the CIE76 colour difference per cell
  mean   = the mean dE over the screen (or a region), p90 = its 90th percentile, far = the % of cells with dE > 20 (a different colour)

A screen PASSes when its mean dE is at or under the manifest's threshold AND every region with its own threshold passes AND the picture is
in place. A region named "!name" is EXCLUDED from the whole-screen numbers (what the Vita build leaves out on purpose or cannot match: the PC's
mouse cursor, its keyboard prompts, the online store panels, the version text). A comparison that cannot run (a missing / unreadable file, a
frame of another size) is a FAIL, never a PASS.

In place (the alignment check): the whole-screen mean dE is also computed with the Mac picture moved by every whole number of cells up to
ALIGN_CELLS (4 Vita pixels a cell) in x and y (over the overlapping, non-excluded cells). The picture is MISPLACED -- a FAIL -- when the best
offset is 2 cells (8 px) or more away in either axis and beats the unmoved mean by ALIGN_GAIN dE or more. A mean dE alone does not see a
moved picture: a screen whose content is mostly flat colour keeps a low mean when it is moved (the title moved 24 px: mean 4.7), so a screen
with no region thresholds would PASS a misplaced picture without this check.

Negative control: `piccheck.py selftest` -- with the SAME verdict as `run` (the manifest row's threshold and regions with --manifest /
--screen, else threshold 12 and no regions: the weakest rule a new screen can have): the frame against itself must PASS; the frame moved
24 px across, moved 16 px down, recoloured and blanked must FAIL. `--no-align` turns the alignment check off (the selftest must then FAIL:
the check of the check).

Pattern check (kit 14.1 looks): block-averaged colour cannot see HOW a colour is made -- a one-pixel diagonal hatch of tan and mint and a
random grain of the same two colours average to the same cell colour (the crowd of kit 14: clean hatch lines where the PC has grain over the
hatch, and orange / mint outlines the PC does not have). `pattern` compares, per region, at the frames' OWN resolution (no scaling: a grain is a
per-pixel thing, and a scaled frame loses it):
  pal    = the colour composition: the reference region's own colour mix (its commonest colours, up to 12) as the bins, every pixel of both
           regions to the nearest (CIELAB; farther than 25 dE = "other"), half the L1 distance between the two share lists, in % (0 = the same
           mix; a capture's colour levels a few off the palette's still land in the same bins)
  grain  = % of the region's pixels that differ (> 24 levels in a channel) from all 8 of their neighbours: isolated dots
  hatch  = % of the region's edge pixels (pixels that differ from an axis neighbour) that equal (<= 8 levels) both neighbours along one diagonal:
           one-pixel diagonal lines
A region PASSes when pal <= --pal (default 25) and the grain is not off (more than 0.1 points apart AND outside half to twice the
reference's: a region with little grain must still keep it; --grain G = an absolute tolerance instead) and |hatch - the reference's| <=
--hatch (default 10 points). --native compares two frames of the same size as they are (e.g. the PC capture at 1920x1080 and a Mac shot made
at that size with SHEPHERD_K141_SCREEN=1920x1080; regions are still given in Vita pixels and mapped onto the frame); without it the PC frame is
brought to 960x544 as for `compare`. Negative control: `pattern-selftest REF.png --region ...` builds, from the reference region's own pixels,
a HATCH-ONLY version (its colours in one-pixel diagonal lines) and a GRAIN-ONLY version (the same colours placed at random): both have the
reference's colour mix and block-average colour (so `compare` passes them), and the pattern check must FAIL each where the reference has the
other pattern; a GRAIN-REMOVED version (each isolated dot replaced by the median of its 8 neighbours, everything else kept) must FAIL on the
grain wherever the reference has any (> 0.1 %); identity must PASS with 0.

Frame series: `series A_DIR B_DIR` compares every f<frame>.png the two shot folders share (two Mac runs, a Mac run and a device run's shots made
with the same SHEPHERD_SHOT_FRAMES, a probe series), frame by frame, with the cell dE (and the pattern numbers with --pattern): per frame mean /
p90 / far, the worst frame, the frames over the threshold. No frame in common = NOT COMPARED (FAIL).

Usage:
  piccheck.py compare PC.png MAC.png [--threshold T] [--region name=x,y,w,h[:T]]... [--out DIR] [--label L] [--no-align]
  piccheck.py pattern REF.png PIC.png --region name=x,y,w,h... [--native] [--pal P] [--grain G] [--hatch H] [--out DIR]
  piccheck.py pattern-selftest REF.png --region name=x,y,w,h... [--native]
  piccheck.py series A_DIR B_DIR [--frames a-b] [--threshold T] [--region name=x,y,w,h[:T]]... [--pattern] [--report FILE]
  piccheck.py run MANIFEST.tsv --pc-dir DIR --runs DIR [--arm NAME=RUNDIR]... [--out DIR] [--report FILE] [--no-align]
  piccheck.py selftest IMAGE.png [--manifest MANIFEST.tsv --screen NAME] [--no-align]

Manifest (TAB): name, pc file (in --pc-dir), the Mac shot (relative to a run dir), threshold, regions ("name=x,y,w,h[:T];..." in Vita
pixels, or -), what the screen is. Each --arm is one Mac run dir (e.g. kit12=<dir> k13=<dir>); every screen is compared for every arm, so
one report shows the kit #12 picture and the kit #13 picture against the same PC frame (before / after).
Output: the report (markdown) and, with --out, per screen and arm a side-by-side PNG (PC | Mac | dE heat map) -- owner-local (game pixels)."""
import sys, os, argparse
import numpy as np
from PIL import Image

W, H = 960, 544
CW, CH = 240, 136
ALIGN_CELLS = 10    # the alignment check's search: +-10 cells = +-40 Vita pixels in x and y
ALIGN_GAIN = 0.4    # dE: measured (kit #13 looks) -- the key screens' own best offsets are 0 or 1 cell with gains <= 0.30; Mac pictures moved
                    # 8-24 px give gains of 0.53-5.8 at the moved offset


def load_pc(path):
    im = Image.open(path).convert('RGB')
    w, h = im.size
    if (w, h) == (1920, 1124):
        im = im.crop((0, 44, 1920, 1124)); w, h = 1920, 1080
    if (w, h) == (W, H):
        return np.asarray(im)
    if h <= 0 or abs(w / h - 16 / 9) > 0.02:
        raise ValueError(f"{path}: {w}x{h} is not a 16:9 frame (or 1920x1124 with the window bar)")
    s = H / h; sw = round(w * s)
    im = im.resize((sw, H), Image.LANCZOS)
    x0 = (sw - W) // 2
    return np.asarray(im.crop((x0, 0, x0 + W, H)))


def load_mac(path):
    im = Image.open(path).convert('RGB')
    if im.size != (W, H):
        raise ValueError(f"{path}: {im.size[0]}x{im.size[1]}, not a {W}x{H} Mac shot")
    return np.asarray(im)


def cells_of(rgb):
    a = rgb.astype(np.float64).reshape(CH, H // CH, CW, W // CW, 3).mean(axis=(1, 3))
    return a / 255.0


def lab(c):
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    m = np.array([[0.4124564, 0.3575761, 0.1804375], [0.2126729, 0.7151522, 0.0721750], [0.0193339, 0.1191920, 0.9503041]])
    xyz = c @ m.T / np.array([0.95047, 1.0, 1.08883])
    f = np.where(xyz > (6 / 29) ** 3, np.cbrt(xyz), xyz / (3 * (6 / 29) ** 2) + 4 / 29)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], axis=-1)


def de_map(pc, mac):
    return np.sqrt(((lab(cells_of(pc)) - lab(cells_of(mac))) ** 2).sum(axis=-1))


def stats(d):
    return dict(mean=float(d.mean()), p90=float(np.percentile(d, 90)), far=float((d > 20).mean() * 100))


def region_of(d, x, y, w, h):
    sx, sy = CW / W, CH / H
    x0, y0 = int(x * sx), int(y * sy); x1, y1 = max(x0 + 1, int(round((x + w) * sx))), max(y0 + 1, int(round((y + h) * sy)))
    return d[y0:y1, x0:x1]


def parse_regions(spec):
    out = []
    if not spec or spec == '-':
        return out
    for part in spec.replace(';', ' ').split():
        name, rest = part.split('=', 1)
        t = None
        if ':' in rest:
            rest, t = rest.split(':', 1); t = float(t)
        x, y, w, h = (int(v) for v in rest.split(','))
        out.append((name, x, y, w, h, t))
    return out


def keep_mask(regions):
    keep = np.ones((CH, CW), bool)
    sx, sy = CW / W, CH / H
    for (name, x, y, w, h, t) in regions:
        if name.startswith('!'):
            keep[int(y * sy):max(int(y * sy) + 1, int(round((y + h) * sy))), int(x * sx):max(int(x * sx) + 1, int(round((x + w) * sx)))] = False
    return keep


def align(pc, mac, keep, cells=ALIGN_CELLS):
    """The whole-screen mean dE with the Mac picture moved by (dx, dy) cells, every offset up to `cells`: (best dx px, best dy px, gain over the
    unmoved mean, unmoved mean, best mean, misplaced)."""
    a, b = lab(cells_of(pc)), lab(cells_of(mac))
    best, zero = None, None
    for dy in range(-cells, cells + 1):
        for dx in range(-cells, cells + 1):
            ys, xs = slice(max(0, dy), CH + min(0, dy)), slice(max(0, dx), CW + min(0, dx))
            yb, xb = slice(max(0, -dy), CH + min(0, -dy)), slice(max(0, -dx), CW + min(0, -dx))
            k = keep[ys, xs]
            if not k.any():
                continue
            m = float(np.sqrt(((a[ys, xs] - b[yb, xb]) ** 2).sum(axis=-1))[k].mean())
            if dx == 0 and dy == 0:
                zero = m
            if best is None or m < best[2] - 1e-9 or (abs(m - best[2]) <= 1e-9 and max(abs(dx), abs(dy)) < max(abs(best[0]), abs(best[1]))):
                best = (dx, dy, m)
    gain = zero - best[2]
    misplaced = max(abs(best[0]), abs(best[1])) >= 2 and gain >= ALIGN_GAIN
    return dict(dx=best[0] * (W // CW), dy=best[1] * (H // CH), gain=gain, zero=zero, best=best[2], misplaced=misplaced)


def side_by_side(pc, mac, d, path):
    heat = np.clip(d / 40.0, 0, 1)
    hm = np.zeros((CH, CW, 3)); hm[..., 0] = heat * 255; hm[..., 1] = (1 - np.abs(heat - 0.5) * 2) * 160
    hm = np.asarray(Image.fromarray(hm.astype('uint8')).resize((W, H), Image.NEAREST))
    Image.fromarray(np.concatenate([pc, mac, hm], axis=1)).save(path)


def evaluate(pc, mac, threshold, regions, use_align=True):
    """The verdict of one comparison (both frames as 960x544 RGB arrays): (ok, whole-screen stats, region stats, alignment or None, dE map)."""
    d = de_map(pc, mac)
    keep = keep_mask(regions)
    s = stats(d[keep])
    rs = []
    ok = s['mean'] <= threshold
    for (name, x, y, w, h, t) in regions:
        if name.startswith('!'):
            continue
        r = stats(region_of(d, x, y, w, h)); r['name'] = name; r['t'] = t
        r['ok'] = t is None or r['mean'] <= t
        ok = ok and r['ok']
        rs.append(r)
    al = align(pc, mac, keep) if use_align else None
    if al is not None and al['misplaced']:
        ok = False
    return ok, s, rs, al, d


def compare(pc_path, mac_path, threshold, regions, out=None, label='mac', use_align=True):
    pc, mac = load_pc(pc_path), load_mac(mac_path)
    ok, s, rs, al, d = evaluate(pc, mac, threshold, regions, use_align)
    if out:
        os.makedirs(out, exist_ok=True)
        side_by_side(pc, mac, d, os.path.join(out, f"{label}.png"))
    return ok, s, rs, al


def fmt_align(al):
    if al is None:
        return "not checked"
    where = f"best offset {al['dx']:+d},{al['dy']:+d} px (mean {al['best']:.1f} vs {al['zero']:.1f}, gain {al['gain']:.2f})"
    return ("MISPLACED: " if al['misplaced'] else "in place: ") + where


def fmt(s):
    return f"mean {s['mean']:.1f} / p90 {s['p90']:.1f} / far {s['far']:.1f} %"


def cmd_compare(a):
    try:
        ok, s, rs, al = compare(a.pc, a.mac, a.threshold, parse_regions(';'.join(a.region or [])), a.out, a.label, not a.no_align)
    except Exception as e:
        print(f"NOT COMPARED: {e}"); return 2
    print(f"{'PASS' if ok else 'FAIL'}: {fmt(s)} (threshold {a.threshold}); {fmt_align(al)}")
    for r in rs:
        print(f"  region {r['name']}: {fmt(r)}" + (f" (threshold {r['t']}: {'PASS' if r['ok'] else 'FAIL'})" if r['t'] is not None else ""))
    return 0 if ok else 1


def cmd_run(a):
    rows = []
    for line in open(a.manifest, encoding='utf-8'):
        line = line.rstrip('\n')
        if not line or line.startswith('#'):
            continue
        f = line.split('\t')
        if len(f) < 5:
            print(f"NOT COMPARED: bad manifest row: {line}"); return 2
        rows.append(f)
    if not rows:
        print("NOT COMPARED: the manifest lists no screen"); return 2
    arms = [x.split('=', 1) for x in (a.arm or [])] or [['mac', a.runs]]
    lines = ["| screen | arm | whole screen (dE) | verdict | regions | alignment |", "|---|---|---|---|---|---|"]
    bad = 0
    for f in rows:
        name, pcf, shot, thr, reg = f[0], f[1], f[2], float(f[3]), f[4]
        for arm, rundir in arms:
            try:
                ok, s, rs, al = compare(os.path.join(a.pc_dir, pcf), os.path.join(rundir, shot), thr, parse_regions(reg), os.path.join(a.out, name) if a.out else None, arm, not a.no_align)
            except Exception as e:
                lines.append(f"| {name} | {arm} | NOT COMPARED: {e} | FAIL | | |"); bad += 1; continue
            bad += 0 if ok else 1
            rt = "; ".join(f"{r['name']} {r['mean']:.1f}" + (f" (<= {r['t']:g}: {'ok' if r['ok'] else 'FAIL'})" if r['t'] is not None else "") for r in rs)
            lines.append(f"| {name} | {arm} | {fmt(s)} (<= {thr:g}) | {'PASS' if ok else 'FAIL'} | {rt} | {fmt_align(al)} |")
    rep = "\n".join(lines) + f"\n\nRESULT: {'PASS' if bad == 0 else f'FAIL ({bad})'}\n"
    if a.report:
        open(a.report, 'w', encoding='utf-8').write(rep)
    print(rep)
    return 0 if bad == 0 else 1


def shifted(img, dx, dy):
    """The picture moved by (dx, dy) pixels; the uncovered edge repeats the nearest row / column (no wrap-around)."""
    h, w = img.shape[:2]
    p = np.pad(img, ((abs(dy), abs(dy)), (abs(dx), abs(dx)), (0, 0)), mode='edge')
    return p[abs(dy) - dy:abs(dy) - dy + h, abs(dx) - dx:abs(dx) - dx + w].copy()


def cmd_selftest(a):
    base = load_mac(a.image) if Image.open(a.image).size == (W, H) else load_pc(a.image)
    thr, regions, rule = 12.0, [], "threshold 12, no regions (the weakest rule a new screen can have)"
    if a.manifest:
        if not a.screen:
            print("NOT COMPARED: --manifest needs --screen"); return 2
        rows = [l.rstrip('\n').split('\t') for l in open(a.manifest, encoding='utf-8') if l.strip() and not l.startswith('#')]
        row = next((f for f in rows if f[0] == a.screen), None)
        if row is None or len(row) < 5:
            print(f"NOT COMPARED: no screen '{a.screen}' in {a.manifest}"); return 2
        thr, regions, rule = float(row[3]), parse_regions(row[4]), f"the manifest's '{a.screen}' row (threshold {row[3]}, regions {row[4]})"
    use_align = not a.no_align
    print(f"verdict: {rule}; alignment check {'on' if use_align else 'OFF'}")
    fails = 0
    ok, s, rs, al, _ = evaluate(base, base, thr, regions, use_align)
    good = ok and s['mean'] == 0 and s['far'] == 0
    print(f"identity: {fmt(s)}; {fmt_align(al)} -> {'PASS' if good else 'FAIL'} (must PASS with 0)"); fails += 0 if good else 1
    for name, img in (("moved 24 px across", shifted(base, 24, 0)), ("moved 16 px down", shifted(base, 0, 16)), ("hue-swapped", base[..., ::-1].copy()), ("blank", np.zeros_like(base))):
        ok, s, rs, al, _ = evaluate(base, img, thr, regions, use_align)
        why = [] if ok else ([f"mean {s['mean']:.1f} > {thr:g}"] if s['mean'] > thr else []) + [f"region {r['name']}" for r in rs if not r['ok']] + (["misplaced"] if al is not None and al['misplaced'] else [])
        print(f"negative control, {name}: {fmt(s)}; {fmt_align(al)} -> {'FAILS as it must (' + ', '.join(why) + ')' if not ok else 'PASSED: the check is too weak'}"); fails += 0 if not ok else 1
    print(f"RESULT: {'PASS' if fails == 0 else f'FAIL ({fails})'}")
    return 0 if fails == 0 else 1


# ---------------- kit 14.1 looks: the pattern check and the frame series ----------------

PAT_DIFF, PAT_SAME = 24, 8   # levels: "differs" (an isolated dot / an edge) and "equals" (along a hatch line)


def load_native(path):
    """A frame as it is (RGB), the PC capture's 44 px window bar dropped."""
    im = Image.open(path).convert('RGB')
    if im.size == (1920, 1124):
        im = im.crop((0, 44, 1920, 1124))
    return np.asarray(im)


def vita_box(x, y, w, h, fw, fh):
    """A region in Vita pixels (960x544, the PC frame's vertical field kept and centre-cropped) on a frame of fw x fh (16:9 or the Vita's own)."""
    if (fw, fh) == (W, H):
        return x, y, w, h
    s = fh / H; sw = round(fw / s); x0 = (sw - W) // 2   # the Vita picture's column 0 in the frame scaled to 544 rows
    return int(round((x + x0) * s)), int(round(y * s)), int(round(w * s)), int(round(h * s))


def pattern_stats(rgb):
    """grain %, hatch %, edges % of one region (an RGB array)."""
    a = rgb.astype(np.int32)
    p = np.pad(a, ((1, 1), (1, 1), (0, 0)), mode='edge')
    c = p[1:-1, 1:-1]
    def nb(dy, dx): return p[1 + dy:p.shape[0] - 1 + dy, 1 + dx:p.shape[1] - 1 + dx]
    diff = lambda b: np.abs(c - b).max(axis=-1)
    d8 = [diff(nb(dy, dx)) for dy in (-1, 0, 1) for dx in (-1, 0, 1) if dy or dx]
    isolated = np.all(np.stack(d8) > PAT_DIFF, axis=0)
    edge = (diff(nb(0, 1)) > PAT_DIFF) | (diff(nb(1, 0)) > PAT_DIFF) | (diff(nb(0, -1)) > PAT_DIFF) | (diff(nb(-1, 0)) > PAT_DIFF)
    line = ((diff(nb(-1, 1)) <= PAT_SAME) & (diff(nb(1, -1)) <= PAT_SAME)) | ((diff(nb(-1, -1)) <= PAT_SAME) & (diff(nb(1, 1)) <= PAT_SAME))
    n = isolated.size
    return dict(grain=100.0 * isolated.sum() / n, hatch=100.0 * (edge & line).sum() / max(edge.sum(), 1), edges=100.0 * edge.sum() / n)


PAL_DE = 25.0   # dE: a pixel farther than this from every colour of the reference's mix counts as "other"


def ref_palette(rgb, cover=0.97, kmax=12):
    """The reference region's colour mix: its commonest colours (8-level bins, merged while within 6 dE), up to kmax or `cover` of the pixels, in Lab."""
    a = rgb.reshape(-1, 3).astype(np.int32); key = (a // 8); k = key[:, 0] * 1024 + key[:, 1] * 32 + key[:, 2]
    vals, inv, cnt = np.unique(k, return_inverse=True, return_counts=True)
    order = np.argsort(-cnt); cols = []; got = 0
    for i in order:
        m = a[inv == i].mean(axis=0) / 255.0; L = lab(m[None, :])[0]
        if all(np.sqrt(((L - c) ** 2).sum()) > 6 for c in cols): cols.append(L)
        got += cnt[i]
        if len(cols) >= kmax or got >= cover * len(a): break
    return np.array(cols)


def shares(rgb, pal):
    L = lab(rgb.reshape(-1, 3).astype(np.float64) / 255.0)
    d = np.sqrt(((L[:, None, :] - pal[None, :, :]) ** 2).sum(-1)); j = d.argmin(1); far = d.min(1) > PAL_DE
    sh = np.bincount(np.where(far, len(pal), j), minlength=len(pal) + 1).astype(np.float64)
    return sh / max(sh.sum(), 1)


GRAIN_FLOOR = 0.1   # points: two grain figures closer than this are the same (both ~none); kit 14.1 fix: was 0.5, which let a region with
                    # 0.5 % grain pass with none at all (the PC title's back rows 0.52 % vs a grainless picture 0.06 %)


def grain_bad(g_ref, g_pic):
    """Grain differs: more than GRAIN_FLOOR points apart AND outside half / twice the reference's."""
    return abs(g_pic - g_ref) > GRAIN_FLOOR and (g_pic < 0.5 * g_ref or g_pic > 2.0 * g_ref)


def pattern_compare(ref, pic, regions, pal_t=25.0, grain_t=None, hatch_t=10.0):
    """Per region: (name, pal %, ref grain, pic grain, ref hatch, pic hatch, ok, why). Both frames the same size. grain_t: None = grain_bad's rule,
    else an absolute tolerance in points."""
    if ref.shape != pic.shape:
        raise ValueError(f"frames of different sizes: {ref.shape[1]}x{ref.shape[0]} vs {pic.shape[1]}x{pic.shape[0]}")
    fh, fw = ref.shape[:2]; out = []
    for (name, x, y, w, h, t) in regions:
        if name.startswith('!'):
            continue
        X, Y, Wd, Hd = vita_box(x, y, w, h, fw, fh)
        ra, rb = ref[Y:Y + Hd, X:X + Wd], pic[Y:Y + Hd, X:X + Wd]
        A, B = pattern_stats(ra), pattern_stats(rb)
        pal_cols = ref_palette(ra)
        pal = 50.0 * np.abs(shares(ra, pal_cols) - shares(rb, pal_cols)).sum()
        gb = grain_bad(A['grain'], B['grain']) if grain_t is None else abs(B['grain'] - A['grain']) > grain_t
        why = ([f"pal {pal:.1f} > {pal_t:g}"] if pal > pal_t else []) + ([f"grain {B['grain']:.2f} vs {A['grain']:.2f}"] if gb else []) \
            + ([f"hatch {B['hatch']:.1f} vs {A['hatch']:.1f}"] if abs(B['hatch'] - A['hatch']) > hatch_t else [])
        out.append((name, pal, A['grain'], B['grain'], A['hatch'], B['hatch'], not why, why))
    return out


def load_pair(ref_path, pic_path, native):
    if native:
        return load_native(ref_path), load_native(pic_path)
    ref = load_pc(ref_path) if Image.open(ref_path).size != (W, H) else load_mac(ref_path)
    pic = load_pc(pic_path) if Image.open(pic_path).size != (W, H) else load_mac(pic_path)
    return ref, pic


def fmt_pat(r):
    name, pal, ga, gb, ha, hb, ok, why = r
    return f"{name}: pal {pal:.1f} %, grain {gb:.2f} % (ref {ga:.2f}), hatch {hb:.1f} % (ref {ha:.1f}) -> {'PASS' if ok else 'FAIL (' + '; '.join(why) + ')'}"


def cmd_pattern(a):
    regions = parse_regions(';'.join(a.region or []))
    if not regions:
        print("NOT COMPARED: no --region"); return 2
    try:
        ref, pic = load_pair(a.ref, a.pic, a.native)
        rs = pattern_compare(ref, pic, regions, a.pal, a.grain, a.hatch)
    except Exception as e:
        print(f"NOT COMPARED: {e}"); return 2
    if not rs:
        print("NOT COMPARED: only excluded regions"); return 2
    for r in rs: print("  " + fmt_pat(r))
    if a.out:
        os.makedirs(a.out, exist_ok=True); fh, fw = ref.shape[:2]
        for (name, x, y, w, h, t) in regions:
            if name.startswith('!'): continue
            X, Y, Wd, Hd = vita_box(x, y, w, h, fw, fh)
            Image.fromarray(np.concatenate([ref[Y:Y + Hd, X:X + Wd], pic[Y:Y + Hd, X:X + Wd]], axis=1)).save(os.path.join(a.out, f"pattern-{name}.png"))
    ok = all(r[6] for r in rs)
    print(f"RESULT: {'PASS' if ok else 'FAIL'} ({len(rs)} region(s))")
    return 0 if ok else 1


def synth(region, kind, seed=1234):
    """The region's own pixels rearranged: 'hatch' = its two commonest colours (by 16-level bins) in one-pixel 45-degree lines at the share of the
    second; 'grain' = the same pixels placed at random (a permutation: the exact colour mix); 'nograin' = the region with every isolated dot (the
    grain measure's own pixels) replaced by the per-channel median of its 8 neighbours, every other pixel as it is."""
    h, w = region.shape[:2]
    if kind == 'nograin':
        a = region.astype(np.int32); p = np.pad(a, ((1, 1), (1, 1), (0, 0)), mode='edge')
        nbs = np.stack([p[1 + dy:p.shape[0] - 1 + dy, 1 + dx:p.shape[1] - 1 + dx] for dy in (-1, 0, 1) for dx in (-1, 0, 1) if dy or dx])
        iso = np.all(np.abs(nbs - a[None]).max(axis=-1) > PAT_DIFF, axis=0)
        out = a.copy(); out[iso] = np.median(nbs, axis=0)[iso]
        return np.clip(np.rint(out), 0, 255).astype(np.uint8)
    if kind == 'grain':
        flat = region.reshape(-1, 3).copy(); np.random.default_rng(seed).shuffle(flat); return flat.reshape(h, w, 3)
    q = (region.astype(np.int32) // 16); key = q[..., 0] * 256 + q[..., 1] * 16 + q[..., 2]
    vals, cnt = np.unique(key, return_counts=True); order = np.argsort(-cnt)
    c0 = region[key == vals[order[0]]].mean(axis=0); c1 = region[key == vals[order[1]]].mean(axis=0) if len(order) > 1 else c0
    share = cnt[order[1]] / max(cnt[order[0]] + cnt[order[1]], 1) if len(order) > 1 else 0.0
    period = max(2, int(round(1 / max(share, 1e-3))))
    yy, xx = np.mgrid[0:h, 0:w]
    out = np.empty((h, w, 3)); on = ((xx + yy) % period) == 0
    out[...] = c0; out[on] = c1
    return np.clip(np.rint(out), 0, 255).astype(np.uint8)


def cmd_pattern_selftest(a):
    regions = [r for r in parse_regions(';'.join(a.region or [])) if not r[0].startswith('!')]
    if not regions:
        print("NOT COMPARED: no --region"); return 2
    ref = load_native(a.ref) if a.native else (load_pc(a.ref) if Image.open(a.ref).size != (W, H) else load_mac(a.ref))
    fh, fw = ref.shape[:2]; fails = 0
    for (name, x, y, w, h, t) in regions:
        X, Y, Wd, Hd = vita_box(x, y, w, h, fw, fh); reg = ref[Y:Y + Hd, X:X + Wd]
        st = pattern_stats(reg)
        print(f"region {name} ({Wd}x{Hd} px): grain {st['grain']:.1f} %, hatch {st['hatch']:.1f} %, edges {st['edges']:.1f} %")
        same = pattern_compare(ref, ref, [(name, x, y, w, h, None)])[0]
        good = same[6] and same[1] == 0
        print(f"  identity: {fmt_pat(same)} (must PASS with pal 0: {'ok' if good else 'NOT ok'})"); fails += 0 if good else 1
        alt = ref.copy(); alt[Y:Y + Hd, X:X + Wd] = reg[..., ::-1]
        r = pattern_compare(ref, alt, [(name, x, y, w, h, None)])[0]
        print(f"  negative control, recoloured (channels swapped): {fmt_pat(r)} -> {'FAILS as it must' if not r[6] else 'PASSED: the check is too weak'}"); fails += 0 if not r[6] else 1
        for kind in ('hatch', 'grain', 'nograin'):
            alt = ref.copy(); alt[Y:Y + Hd, X:X + Wd] = synth(reg, kind)
            r = pattern_compare(ref, alt, [(name, x, y, w, h, None)])[0]
            cm = np.sqrt(((lab(alt[Y:Y + Hd, X:X + Wd].reshape(-1, 3).mean(0) / 255.0) - lab(reg.reshape(-1, 3).mean(0) / 255.0)) ** 2).sum())
            other = 'hatch' if kind == 'grain' else 'grain'
            must = (st['grain'] > GRAIN_FLOOR) if other == 'grain' else (st['hatch'] > 10.0)   # the reference has the pattern this version lacks
            res = 'FAILS as it must' if (must and not r[6]) else ('PASSED: the check is too weak' if must else ('fails' if not r[6] else 'passes') + f" (the reference has no {other} to miss: not a control here)")
            lbl = 'grain removed' if kind == 'nograin' else kind + '-only'
            print(f"  negative control, {lbl} (region mean colour dE {cm:.2f}: the block colour check cannot see it): {fmt_pat(r)} -> {res}")
            fails += 1 if (must and r[6]) else 0
    print(f"RESULT: {'PASS' if fails == 0 else f'FAIL ({fails})'}")
    return 0 if fails == 0 else 1


def frame_files(d):
    import re
    out = {}
    for f in os.listdir(d):
        m = re.fullmatch(r'f(\d+)\.png', f)
        if m: out[int(m.group(1))] = os.path.join(d, f)
    return out


def to_vita(rgb):
    if rgb.shape[:2] == (H, W): return rgb
    return np.asarray(Image.fromarray(rgb).resize((W, H), Image.BOX))


def cmd_series(a):
    A, B = frame_files(a.a), frame_files(a.b)
    common = sorted(set(A) & set(B))
    if a.frames:
        lo, hi = (int(v) for v in a.frames.split('-')); common = [f for f in common if lo <= f <= hi]
    regions = parse_regions(';'.join(a.region or []))
    if not common:
        print(f"NOT COMPARED: no frame in common ({len(A)} / {len(B)} shots)"); return 2
    lines = [f"| frame | whole (dE) | regions | {'pattern | ' if a.pattern else ''}verdict |", "|---|---|---|" + ("---|" if a.pattern else "") + "---|"]
    bad, worst = [], None
    for f in common:
        try:
            x, y = load_native(A[f]), load_native(B[f])
            if x.shape != y.shape: raise ValueError(f"sizes differ: {x.shape[1]}x{x.shape[0]} vs {y.shape[1]}x{y.shape[0]}")
            vx, vy = to_vita(x), to_vita(y)
            ok, s, rs, al, d = evaluate(vx, vy, a.threshold, regions, use_align=False)
            pat = pattern_compare(x, y, [r for r in regions if not r[0].startswith('!')]) if a.pattern and regions else []
            ok = ok and all(r[6] for r in pat)
        except Exception as e:
            lines.append(f"| {f} | NOT COMPARED: {e} | | {'| ' if a.pattern else ''}FAIL |"); bad.append(f); continue
        if worst is None or s['mean'] > worst[1]: worst = (f, s['mean'])
        if not ok: bad.append(f)
        rt = "; ".join(f"{r['name']} {r['mean']:.1f}" + (f" (<= {r['t']:g})" if r['t'] is not None else "") for r in rs)
        pt = "; ".join(f"{r[0]} pal {r[1]:.0f} grain {r[3]:.1f}/{r[2]:.1f} hatch {r[5]:.0f}/{r[4]:.0f}" for r in pat)
        lines.append(f"| {f} | {fmt(s)} | {rt} | {pt + ' | ' if a.pattern else ''}{'PASS' if ok else 'FAIL'} |")
    rep = "\n".join(lines) + f"\n\n{len(common)} frame(s) compared ({a.a} vs {a.b}); worst f{worst[0] if worst else '-'} mean {worst[1] if worst else 0:.2f}; " \
        + (f"over the rule: {len(bad)} ({', '.join(str(b) for b in bad[:12])}{' ...' if len(bad) > 12 else ''})" if bad else "every frame within the rule") \
        + f"\nRESULT: {'PASS' if not bad else f'FAIL ({len(bad)})'}\n"
    if a.report: open(a.report, 'w', encoding='utf-8').write(rep)
    print(rep)
    return 0 if not bad else 1


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sp = p.add_subparsers(dest='cmd', required=True)
    c = sp.add_parser('compare'); c.add_argument('pc'); c.add_argument('mac'); c.add_argument('--threshold', type=float, default=10.0)
    c.add_argument('--region', action='append'); c.add_argument('--out'); c.add_argument('--label', default='mac'); c.add_argument('--no-align', action='store_true')
    r = sp.add_parser('run'); r.add_argument('manifest'); r.add_argument('--pc-dir', required=True); r.add_argument('--runs', default='.')
    r.add_argument('--arm', action='append'); r.add_argument('--out'); r.add_argument('--report'); r.add_argument('--no-align', action='store_true')
    t = sp.add_parser('selftest'); t.add_argument('image'); t.add_argument('--manifest'); t.add_argument('--screen'); t.add_argument('--no-align', action='store_true')
    q = sp.add_parser('pattern'); q.add_argument('ref'); q.add_argument('pic'); q.add_argument('--region', action='append'); q.add_argument('--native', action='store_true')
    q.add_argument('--pal', type=float, default=25.0); q.add_argument('--grain', type=float, default=None); q.add_argument('--hatch', type=float, default=10.0); q.add_argument('--out')
    qs = sp.add_parser('pattern-selftest'); qs.add_argument('ref'); qs.add_argument('--region', action='append'); qs.add_argument('--native', action='store_true')
    se = sp.add_parser('series'); se.add_argument('a'); se.add_argument('b'); se.add_argument('--frames'); se.add_argument('--threshold', type=float, default=2.0)
    se.add_argument('--region', action='append'); se.add_argument('--pattern', action='store_true'); se.add_argument('--report')
    a = p.parse_args()
    return {'compare': cmd_compare, 'run': cmd_run, 'selftest': cmd_selftest, 'pattern': cmd_pattern, 'pattern-selftest': cmd_pattern_selftest, 'series': cmd_series}[a.cmd](a)


if __name__ == '__main__':
    sys.exit(main())
