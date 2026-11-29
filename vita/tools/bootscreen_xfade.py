#!/usr/bin/env python3
"""bootscreen_xfade.py -- SHEPHERD-VITA device kit #13, track bootc (vita/notes/kit13-bootc.md section 5): THE BOOT LOADING SCREEN'S EMBLEM
CROSSFADE, the owner's design (2026-11-05): ~8 s per emblem, a 1 s crossfade, shuffled with no repeats until all have shown, only the emblems
the save allows -- built as ONE shared stream + ONE still per emblem, blending only the emblem's box.

The tool is generic; its INPUTS AND OUTPUTS are the owner's own recordings (an emblem set made by bootscreen_record.sh / bootscreen_set.py from
the owner's copy of the game): owner-local, never in git or a VPK.

What it checks first (any failure: nothing written, exit 1):
  * every recording of the set has the same size, frame count, loop start and rate (the kit #12 recordings: 196 frames at 30/s, loop 16);
  * at every frame, every pixel OUTSIDE the box is the same in every recording (the recordings are frame-locked: one stream serves them all);
  * in every recording the box does not change from the loop start on (no change rectangle of a loop frame touches the box, and the last
    frame's box = the loop start's: the loop is seamless with any still in the box).
What it writes into the set's folder:
  * XFADE.txt -- "xfade 1", the stream (one of the set's own recordings, by file name and its header checksum), the box, the timing, one line
    per emblem: "emblem <name> <file.shx> <group> <checksum>" (group base / woolhaven / coop: the host shows a group only when the save
    allows it; every emblem recorded so far is the base game's);
  * xf-<name>.shx per emblem: the box (x, y, w, h) of the recording's frames 0 .. loop_start (the intro's fade-in, then the still), each a
    zlib stream of the box's RGBA (k10_shb.h's conventions: rows top-down, w * 4 bytes a row), with the CRC-32 (zlib's) of each box;
  * xf-check.bin -- per stream frame the CRC-32 of the frame with the box left out (the host's CHECK mode: SHEPHERD_K10_BOOTSCREEN_CHECK=1).
The host (vita/shepherd/k13_xfade.inc.c) plays the stream as before and draws the box itself: the first emblem's own intro, then its still,
then every hold - fade pictures a blend of the current still into the next.

DEVICE KIT 14.1 (track boot, vita/notes/kit14-1-boot.md): THE EMBLEMS MOVE. The emblem's material scrolls its clouds by a global shader time
(speed x direction x time); a loading screen between two scenes has no script left that advances that time, so the kit 12 recordings caught a
still. `motion` adds one TAKE per emblem: the emblem's box recorded MOVING -- bootscreen_record.sh's route (vita/tests/macboot.sh, the New Game pad,
SHEPHERD_K12_REC_EMBLEM=<emblem>, the stencil masks + the looks, a screenshot every frame through the loading screen) with the engine's recording aid
SHEPHERD_K141_REC_GLOBALTIME="_GlobalTimeUnscaled _GlobalTimeUnscaled1" (the global time set every frame, as the game's own play-scene script does)
and a pack whose next scene does not load (kit 12's card pack: the loading screen stays up for the whole window); the same route without the aid
gives the set's own recordings byte for byte (that run is the --frozen check below). Picture j is the run's frame first + 2j for the intro's
pictures (the stream's own every-second-frame fade-in) and loop_frame + 2(j - intro) after it (30 pictures a second of real time):
  * xm-<name>.shm -- "SHM1": the box, J pictures (the set's loop + fade + hold: the first emblem plays pictures 0 .. loop + hold - 1, every
    later one fades in from picture `loop` on), each a zlib stream of a RUN LIST against the picture before it (u16 skip, u16 count, count x
    RGBA; a keyframe -- picture 0 and picture `loop` -- is one run of the whole box), with each picture's CRC-32 (zlib's) of the whole box;
  * one line per take in XFADE.txt: "motion <name> <xm-file> <checksum>" (a kit 14 host ignores the line and plays the stills).
Checks before anything is written: the run's frame first - 1 is black and frame first is not (the fade-in starts there); with --frozen (a run
of the same emblem WITHOUT the time aid, i.e. as the kit 12 recordings were made) its boxes at the same frames = the set's .shx intro boxes and
still byte for byte -- the alignment and the engine's draw proven on the set's own pixels; every take decodes back to its pictures.
  bootscreen_xfade.py motion <set dir> --first F --loop-frame L --take NAME=<moving shots dir> ... [--frozen NAME=<shots dir> ...] [--pictures J]
  `check` also decodes every take (each picture's CRC-32 = its index entry; keyframes standalone; the header = XFADE.txt's box and the set).

usage: bootscreen_xfade.py make <set dir> [--stream FILE] [--box X0,Y0,X1,Y1] [--hold PICTURES] [--fade PICTURES] [--group NAME=GROUP ...]
       bootscreen_xfade.py check <set dir>           (re-read what make wrote: every .shx box = its recording's, the check file = the stream's)
       bootscreen_xfade.py motion <set dir> ...      (kit 14.1: the moving takes, above)
       bootscreen_xfade.py --self-test               (synthetic recordings: the checks catch a box change in the loop, a pixel outside the box;
                                                      the takes: a run list round trip, a damaged take refused)
"""
import os, struct, sys, zlib

W, H = 960, 544
BOX_DEFAULT = (355, 147, 604, 396)   # x0, y0, x1, y1 inclusive (kit #12's recordings: the emblem's box, measured on the recordings)
SHX_MAGIC = 0x31584853               # "SHX1"
XFC_MAGIC = 0x31434658               # "XFC1"

def fnv32(b, h=2166136261):
    for x in b:
        h = ((h ^ x) * 16777619) & 0xFFFFFFFF
    return h

class Shb:
    def __init__(self, path):
        b = open(path, 'rb').read()
        hd = struct.unpack('<16I', b[:64])
        (self.magic, ver, hs, self.w, self.h, self.frames, self.loop, self.rn, self.rd, ioff, doff, dbytes, maxraw, ifnv, sfnv, self.checksum) = hd
        if self.magic != 0x31424853 or ver != 1 or hs != 64 or self.w != W or self.h != H:
            raise SystemExit(f"{path}: not a 960 x 544 .shb boot screen file")
        self.rects = [struct.unpack('<4H4I', b[ioff + 24 * i: ioff + 24 * i + 24]) for i in range(self.frames)]
        self.b, self.doff, self.path = b, doff, path
    def frames_rgba(self):
        fb = bytearray(W * H * 4)
        for (x, y, rw, rh, off, ln, rf, ff) in self.rects:
            if rw:
                raw = zlib.decompress(self.b[self.doff + off: self.doff + off + ln])
                for r in range(rh):
                    fb[((y + r) * W + x) * 4: ((y + r) * W + x + rw) * 4] = raw[r * rw * 4:(r + 1) * rw * 4]
            yield bytes(fb)

def box_of(fb, box):
    x0, y0, x1, y1 = box
    return b''.join(fb[(y * W + x0) * 4:(y * W + x1 + 1) * 4] for y in range(y0, y1 + 1))

def outside_crc(fb, box):
    """CRC-32 (zlib's) of the frame in row-major order with the box's pixels left out (the host's check: zlib's crc32 over the same bytes)"""
    x0, y0, x1, y1 = box
    c = zlib.crc32(fb[:y0 * W * 4])
    for y in range(y0, y1 + 1):
        c = zlib.crc32(fb[y * W * 4:(y * W + x0) * 4], c)
        c = zlib.crc32(fb[(y * W + x1 + 1) * 4:(y + 1) * W * 4], c)
    return zlib.crc32(fb[(y1 + 1) * W * 4:], c)

def touches(rect, box):
    x, y, w, h = rect[:4]
    return w and h and not (x > box[2] or x + w - 1 < box[0] or y > box[3] or y + h - 1 < box[1])

def read_set(d):
    t = open(os.path.join(d, 'SET.txt')).read().splitlines()
    em = []
    for line in t:
        p = line.split()
        if len(p) == 5 and p[0] == 'emblem':
            em.append((p[2], p[1]))   # (name, file)
    if not em:
        raise SystemExit(f"{d}/SET.txt: no emblem lines")
    return em

def make(d, stream=None, box=BOX_DEFAULT, hold=240, fade=30, groups=None):
    em = read_set(d)
    recs = {n: Shb(os.path.join(d, f)) for n, f in em}
    files = dict(em)
    names = [n for n, _ in em]
    a = recs[names[0]]
    for n in names[1:]:
        r = recs[n]
        if (r.frames, r.loop, r.rn, r.rd) != (a.frames, a.loop, a.rn, a.rd):
            raise SystemExit(f"{files[n]}: {r.frames} frames loop {r.loop} rate {r.rn}/{r.rd} -- not {a.frames} / {a.loop} / {a.rn}/{a.rd} as {files[names[0]]}")
    sname = stream or files[names[0]]
    sn = next((n for n, f in em if f == sname), None)
    if sn is None:
        raise SystemExit(f"--stream {sname} is not one of the set's recordings")
    for n in names:   # the box is static in the loop: no loop rectangle touches it
        bad = [k for k in range(a.loop, a.frames) if touches(recs[n].rects[k], box)]
        if bad:
            raise SystemExit(f"{files[n]}: loop frame(s) {bad[:5]} change the box -- the emblem is not a still in the loop (no crossfade set written)")
    gens = {n: recs[n].frames_rgba() for n in names}
    boxes = {n: [] for n in names}
    check = []
    for k in range(a.frames):
        fr = {n: next(gens[n]) for n in names}
        ref = outside_crc(fr[sn], box)
        for n in names:
            if n != sn and outside_crc(fr[n], box) != ref:
                raise SystemExit(f"{files[n]} frame {k}: pixels outside the box differ from the stream's ({sname}) -- not frame-locked (no crossfade set written)")
            if k <= a.loop:
                boxes[n].append(box_of(fr[n], box))
            elif k == a.frames - 1 and box_of(fr[n], box) != boxes[n][a.loop]:
                raise SystemExit(f"{files[n]}: the last frame's box differs from the loop start's (no crossfade set written)")
        check.append(ref)
    bw, bh = box[2] - box[0] + 1, box[3] - box[1] + 1
    out = []
    for n in names:
        idx, data = [], b''
        for bx in boxes[n]:
            z = zlib.compress(bx, 9)
            idx.append((len(data), len(z), zlib.crc32(bx)))
            data += z
        nf = len(boxes[n])
        ioff = 64; doff = ioff + nf * 12
        hdr = struct.pack('<12I', SHX_MAGIC, 1, 64, box[0], box[1], bw, bh, nf, ioff, doff, len(data), recs[n].checksum)
        hdr += struct.pack('<I', idx[-1][2])                 # the still's CRC-32
        hdr += struct.pack('<2I', 0, 0)
        hdr += struct.pack('<I', fnv32(hdr))                 # checksum of the 60 bytes before it
        assert len(hdr) == 64
        body = hdr + b''.join(struct.pack('<3I', *e) for e in idx) + data
        fn = f"xf-{n}.shx"
        open(os.path.join(d, fn), 'wb').write(body)
        out.append((n, fn, (groups or {}).get(n, 'base'), fnv32(body)))
    xc = struct.pack('<4I', XFC_MAGIC, 1, a.frames, fnv32(struct.pack(f'<{len(check)}I', *check))) + struct.pack(f'<{len(check)}I', *check)
    open(os.path.join(d, 'xf-check.bin'), 'wb').write(xc)
    lines = ["# the boot screen's emblem crossfade (vita/tools/bootscreen_xfade.py, device kit #13): one shared stream + one still per emblem, the box blended",
             "xfade 1", f"stream {sname} {recs[sn].checksum:08x}", f"box {box[0]} {box[1]} {bw} {bh}", f"frames {a.frames} loop {a.loop} rate {a.rn} {a.rd}",
             f"hold {hold}", f"fade {fade}", f"check xf-check.bin {fnv32(xc):08x}"] + [f"emblem {n} {fn} {g} {ck:08x}" for n, fn, g, ck in out]
    xp = os.path.join(d, 'XFADE.txt')   # kit 14.1: a set re-made keeps its takes' lines (check / the host refuse a take made for other recordings)
    if os.path.exists(xp): lines += [l for l in open(xp).read().splitlines() if l.split()[:1] == ['motion']]
    open(xp, 'w', newline='\n').write('\n'.join(lines) + '\n')
    tot = sum(os.path.getsize(os.path.join(d, fn)) for _, fn, _, _ in out)
    print(f"XFADE: {len(out)} emblems, stream {sname} ({os.path.getsize(os.path.join(d, sname))} B), stills + intros {tot} B ({', '.join(f'{n} {os.path.getsize(os.path.join(d, fn))}' for n, fn, _, _ in out)}); "
          f"box {box} {bw}x{bh}; frames {a.frames} loop {a.loop}; every frame outside the box = the stream's in every recording; the box static in the loop")
    return 0

SHM_MAGIC = 0x314D4853               # "SHM1" (kit 14.1: a moving take)
SHM_KEY = 0x80000000                 # index length's top bit: a keyframe (the whole box, no picture before it needed)

def runs_of(prev, cur, npx):
    """the run list that turns prev into cur (prev None: one run of the whole box) -- u32 nruns, then per run u16 skip, u16 count, count x RGBA"""
    if prev is None:   # a keyframe: the whole box in runs of up to 65,535 pixels
        ch = [(i, min(npx, i + 0xFFFF)) for i in range(0, npx, 0xFFFF)]
        return struct.pack('<I', len(ch)) + b''.join(struct.pack('<HH', 0, j - i) + cur[4 * i:4 * j] for i, j in ch)
    out, n, pos, i = [], 0, 0, 0
    while i < npx:
        if cur[4 * i:4 * i + 4] == prev[4 * i:4 * i + 4]:
            i += 1; continue
        j = i
        while j < npx and j - i < 0xFFFF and cur[4 * j:4 * j + 4] != prev[4 * j:4 * j + 4]:
            j += 1
        skip = i - pos
        while skip > 0xFFFF:   # (a long unchanged stretch: empty runs carry the skip)
            out.append(struct.pack('<HH', 0xFFFF, 0)); n += 1; skip -= 0xFFFF
        out.append(struct.pack('<HH', skip, j - i) + cur[4 * i:4 * j]); n += 1
        pos = i = j
    return struct.pack('<I', n) + b''.join(out)

def apply_runs(buf, raw):
    """the host's decoder (k13_xfade.inc.c k141_apply), in Python: buf (bytearray, the box) changed in place"""
    n, = struct.unpack_from('<I', raw, 0)
    o, pos = 4, 0
    for _ in range(n):
        skip, cnt = struct.unpack_from('<HH', raw, o); o += 4
        pos += skip
        buf[4 * pos:4 * (pos + cnt)] = raw[o:o + 4 * cnt]; o += 4 * cnt; pos += cnt
    if o != len(raw) or pos > len(buf) // 4:
        raise ValueError("a run list longer or shorter than its pictures")

def png_rgba(path):
    import subprocess
    r = subprocess.run(["ffmpeg", "-v", "error", "-i", path, "-f", "rawvideo", "-pix_fmt", "rgba", "-"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if r.returncode or len(r.stdout) != W * H * 4:
        raise SystemExit(f"{path}: not a {W} x {H} picture ffmpeg can read")
    return r.stdout

def read_xfade(d):
    t, em, mo = dict(), [], []
    for line in open(os.path.join(d, 'XFADE.txt')).read().splitlines():
        p = line.split()
        if not p or p[0].startswith('#'):
            continue
        if p[0] == 'emblem': em.append(p[1:])
        elif p[0] == 'motion': mo.append(p[1:])
        else: t[p[0]] = p[1:]
    return t, em, mo

def take_frames(first, loopf, J):
    k0 = len(range(first, loopf, 2))   # the intro's pictures (bootscreen_pack.py: every second frame from the first after black up to the loop's first)
    return k0, [first + 2 * j if j < k0 else loopf + 2 * (j - k0) for j in range(J)]

def shm_bytes(boxes, key_at, box, bw, bh, set_ck, k0, wbits=15):
    npx = bw * bh
    idx, data, prev = [], b'', None
    for j, bx in enumerate(boxes):
        key = j in key_at
        raw = runs_of(None if key else prev, bx, npx)
        c = zlib.compressobj(9, zlib.DEFLATED, wbits); z = c.compress(raw) + c.flush()
        idx.append((len(data), len(z) | (SHM_KEY if key else 0), zlib.crc32(bx)))
        data += z; prev = bx
    J = len(boxes); ioff = 64; doff = ioff + 12 * J
    hdr = struct.pack('<15I', SHM_MAGIC, 1, 64, box[0], box[1], bw, bh, J, ioff, doff, len(data), set_ck, k0, max(i[1] & ~SHM_KEY for i in idx), 0)
    hdr += struct.pack('<I', fnv32(hdr))
    return hdr + b''.join(struct.pack('<3I', *e) for e in idx) + data

def shm_decode(body, box_wh=None):
    """every picture of a take, decoded the host's way (keyframes standalone); raises on any damage"""
    hd = struct.unpack('<16I', body[:64])
    if hd[0] != SHM_MAGIC or hd[1] != 1 or hd[2] != 64 or fnv32(body[:60]) != hd[15]:
        raise ValueError("not an SHM1 take (magic / version / header checksum)")
    bw, bh, J, ioff, doff = hd[5], hd[6], hd[7], hd[8], hd[9]
    if box_wh and (bw, bh) != box_wh: raise ValueError("its box is not XFADE.txt's")
    buf, pics = None, []
    for j in range(J):
        off, ln, crc = struct.unpack_from('<3I', body, ioff + 12 * j)
        key = bool(ln & SHM_KEY); ln &= ~SHM_KEY
        raw = zlib.decompress(body[doff + off: doff + off + ln])
        if key: buf = bytearray(bw * bh * 4)
        elif buf is None: raise ValueError("picture 0 is not a keyframe")
        apply_runs(buf, raw)
        if zlib.crc32(bytes(buf)) != crc: raise ValueError(f"picture {j}: CRC-32 differs from its index entry")
        pics.append(bytes(buf))
    return hd, pics

def motion(d, first, loopf, takes, frozen=None, pictures=None):
    t, em, _mo = read_xfade(d)
    sets = dict(read_set(d))
    box = tuple(int(x) for x in t['box']); bw, bh = box[2], box[3]; box = (box[0], box[1], box[0] + bw - 1, box[1] + bh - 1)
    loop, hold, fade = int(t['frames'][2]), int(t['hold'][0]), int(t['fade'][0])
    J = pictures or loop + fade + hold
    k0, fr = take_frames(first, loopf, J)
    if loop < k0: raise SystemExit(f"the set's loop start {loop} is shorter than the run's intro ({k0} pictures)")
    names = [e[0] for e in em]
    set_ck = {p[2]: int(p[4], 16) for p in (l.split() for l in open(os.path.join(d, 'SET.txt')).read().splitlines()) if len(p) == 5 and p[0] == 'emblem'}
    miss = [n for n in names if n not in takes]
    if miss: raise SystemExit(f"no take for {', '.join(miss)} (every emblem of XFADE.txt needs one)")
    out = []
    for n in names:
        sd = takes[n]
        f0, f1 = png_rgba(os.path.join(sd, f"f{first - 1:05d}.png")), png_rgba(os.path.join(sd, f"f{first:05d}.png"))
        if any(f0[c::4].count(0) != W * H for c in range(3)) or all(f1[c::4].count(0) == W * H for c in range(3)):
            raise SystemExit(f"{sd}: frame {first - 1} is not black or frame {first} is (the fade-in does not start at --first {first}: not the set's alignment)")
        if frozen and n in frozen:   # the alignment and the engine's draw, on the set's own pixels
            shx = open(os.path.join(d, next(e[1] for e in em if e[0] == n)), 'rb').read()
            sh = struct.unpack('<16I', shx[:64]); nf, sioff, sdoff = sh[7], sh[8], sh[9]
            for k in range(nf):
                f = fr[k] if k < k0 else loopf   # (frozen time: every steady picture is the still)
                off, ln, crc = struct.unpack('<3I', shx[sioff + 12 * k: sioff + 12 * k + 12])
                if box_of(png_rgba(os.path.join(frozen[n], f"f{f:05d}.png")), box) != zlib.decompress(shx[sdoff + off: sdoff + off + ln]):
                    raise SystemExit(f"{n}: the frozen run's box at frame {f} is not the set's .shx box {k} -- the alignment or the engine's draw differs (no take written)")
            print(f"  {n}: the frozen run's boxes at frames {fr[0]}..{fr[k0 - 1]} (step 2) and {loopf} = the set's .shx intro ({nf - 1} boxes) and still, byte for byte")
        boxes = [box_of(png_rgba(os.path.join(sd, f"f{f:05d}.png")), box) for f in fr]
        if all(boxes[j] == boxes[k0] for j in range(k0, J)):
            raise SystemExit(f"{n}: the box does not move after the intro (a frozen run given as --take? no take written)")
        body = shm_bytes(boxes, {0, loop}, box, bw, bh, set_ck[n], k0)
        _, back = shm_decode(body, (bw, bh))
        if back != boxes: raise SystemExit(f"{n}: the take does not decode back to its pictures (no take written)")
        fn = f"xm-{n}.shm"
        open(os.path.join(d, fn), 'wb').write(body)
        changed = sum(sum(1 for i in range(0, len(b), 4) if b[i:i + 4] != a[i:i + 4]) for a, b in zip(boxes[k0:], boxes[k0 + 1:])) // max(1, J - k0 - 1)
        out.append((n, fn, fnv32(body), len(body), changed))
    lines = [l for l in open(os.path.join(d, 'XFADE.txt')).read().splitlines() if l.split()[:1] != ['motion']]
    lines += [f"motion {n} {fn} {ck:08x}" for n, fn, ck, _, _ in out]
    open(os.path.join(d, 'XFADE.txt'), 'w', newline='\n').write('\n'.join(lines) + '\n')
    print(f"MOTION: {len(out)} takes of {J} pictures (intro {k0} at frames {fr[0]}..{fr[k0 - 1]} step 2, then {loopf}.. step 2; keyframes at 0 and {loop}); "
          + ", ".join(f"{n} {sz} B ({ch} px change a picture)" for n, _, _, sz, ch in out) + f"; {sum(o[3] for o in out)} B in all")
    return 0

def check(d):
    t = dict()
    em = []
    for line in open(os.path.join(d, 'XFADE.txt')).read().splitlines():
        p = line.split()
        if not p or p[0].startswith('#'):
            continue
        if p[0] == 'emblem':
            em.append(p[1:])
        else:
            t[p[0]] = p[1:]
    sets = dict(read_set(d))
    box = tuple(int(x) for x in t['box']); box = (box[0], box[1], box[0] + box[2] - 1, box[1] + box[3] - 1)
    s = Shb(os.path.join(d, t['stream'][0]))
    xc = open(os.path.join(d, 'xf-check.bin'), 'rb').read()
    ref = struct.unpack(f'<{s.frames}I', xc[16:16 + 4 * s.frames])
    bad = 0
    for k, fb in enumerate(s.frames_rgba()):
        if outside_crc(fb, box) != ref[k]:
            bad += 1
    for n, fn, g, ck in em:
        body = open(os.path.join(d, fn), 'rb').read()
        if fnv32(body) != int(ck, 16):
            print(f"FAIL {fn}: its checksum differs from XFADE.txt"); bad += 1; continue
        hd = struct.unpack('<16I', body[:64]); nf, ioff, doff = hd[7], hd[8], hd[9]
        r = Shb(os.path.join(d, sets[n]))
        for k, fb in enumerate(r.frames_rgba()):
            if k >= nf: break
            off, ln, f = struct.unpack('<3I', body[ioff + 12 * k: ioff + 12 * k + 12])
            if zlib.decompress(body[doff + off: doff + off + ln]) != box_of(fb, box) or zlib.crc32(box_of(fb, box)) != f:
                print(f"FAIL {fn}: box {k} differs from {sets[n]}"); bad += 1
    _, _, mo = read_xfade(d)   # kit 14.1: every take decodes, picture by picture, to its index's CRC-32; made for the set's recording, XFADE.txt's box
    set_ck = {p[2]: int(p[4], 16) for p in (l.split() for l in open(os.path.join(d, 'SET.txt')).read().splitlines()) if len(p) == 5 and p[0] == 'emblem'}
    for n, fn, ck in mo:
        try:
            body = open(os.path.join(d, fn), 'rb').read()
            if fnv32(body) != int(ck, 16): raise ValueError("its checksum differs from XFADE.txt")
            hd, pics = shm_decode(body, (box[2] - box[0] + 1, box[3] - box[1] + 1))
            if (hd[3], hd[4]) != (box[0], box[1]) or hd[11] != set_ck.get(n): raise ValueError("its box or its recording is not the set's")
            need = int(t['frames'][2]) + int(t['fade'][0]) + int(t['hold'][0])   # (review fix: the host refuses a take shorter than its schedule -- so does check)
            if hd[7] < need: raise ValueError(f"{hd[7]} pictures, fewer than the set's loop + fade + hold = {need} (made for a shorter hold: re-run motion)")
            print(f"  take {fn}: {hd[7]} pictures (the schedule needs {need}), every one = its CRC-32")
        except (ValueError, zlib.error, struct.error, OSError) as e:
            print(f"FAIL {fn}: {e}"); bad += 1
    print("XFADE CHECK " + ("OK" if not bad else f"FAIL ({bad})"))
    return 1 if bad else 0

def self_test():
    import tempfile, shutil
    def shb(path, frames_rgba, loop):
        # a tiny .shb writer (whole-frame rectangles where anything changed; enough for the checks)
        idx, data, prev = [], b'', None
        for i, f in enumerate(frames_rgba):
            if prev is None:
                rect = (0, 0, W, H); raw = f
            elif f == prev:
                rect = (0, 0, 0, 0); raw = b''
            else:
                rows = [y for y in range(H) if f[y * W * 4:(y + 1) * W * 4] != prev[y * W * 4:(y + 1) * W * 4]]
                y0, y1 = rows[0], rows[-1]; rect = (0, y0, W, y1 - y0 + 1); raw = f[y0 * W * 4:(y1 + 1) * W * 4]
            z = zlib.compress(raw, 1) if raw else b''
            idx.append(struct.pack('<4H4I', *rect, len(data), len(z), 0, 0)); data += z; prev = f
        ix = b''.join(idx); n = len(frames_rgba)
        hd = struct.pack('<15I', 0x31424853, 1, 64, W, H, n, loop, 30, 1, 64, 64 + 24 * n, len(data), W * H * 4, fnv32(ix), 0)
        hd += struct.pack('<I', fnv32(hd))
        open(path, 'wb').write(hd + ix + data)
    def frame(k, emblem, fade_in=3, outside_bug=False):
        f = bytearray(W * H * 4)
        for y in range(0, H, 8):   # a moving band outside the box (the rings' stand-in)
            pass
        y = 20 + (k % 6); f[(y * W) * 4:(y * W + 40) * 4] = b'\x80\x10\x10\xff' * 40
        a = min(k, fade_in) / fade_in
        for yy in range(200, 210):
            for xx in range(400, 410):
                f[(yy * W + xx) * 4:(yy * W + xx) * 4 + 4] = bytes((int(emblem * a) & 255, 0, 0, 255))
        if outside_bug and k == 7: f[0:4] = b'\x01\x02\x03\xff'
        return bytes(f)
    tmp = tempfile.mkdtemp(prefix='xfade-selftest-')
    try:
        ok = True
        for case, want in (('good', 0), ('outside', 1), ('loopbox', 1)):
            d = os.path.join(tmp, case); os.makedirs(d)
            lines = ["shb-set 1", "rings drawn"]
            for e, val in (('A', 200), ('B', 120)):
                fr = [frame(k, val, outside_bug=(case == 'outside' and e == 'B')) for k in range(12)]
                if case == 'loopbox' and e == 'A': fr[9] = frame(9, 90)
                shb(os.path.join(d, f'rec-{e}.shb'), fr, 4)
                lines.append(f"emblem rec-{e}.shb {e} 1 {Shb(os.path.join(d, f'rec-{e}.shb')).checksum:08x}")
            open(os.path.join(d, 'SET.txt'), 'w').write('\n'.join(lines) + '\n')
            try:
                rc = make(d, box=(395, 195, 414, 214))
                rc = check(d) if rc == 0 else rc
            except SystemExit as e:
                print(f"  ({case}: {e})"); rc = 1
            got = 1 if rc else 0
            print(f"self-test {case}: {'refused' if got else 'made + checked'} -- {'as wanted' if got == want else 'WRONG'}")
            ok &= got == want
        # kit 14.1: the takes -- a run list round trip over moving pictures (a long unchanged stretch, a whole-box change), a damaged take refused
        import random
        rnd = random.Random(7); bw = bh = 300; npx = bw * bh
        pics = [bytes(bw * bh * 4)]
        for j in range(1, 6):
            b = bytearray(pics[-1])
            for _ in range(50 * j): q = rnd.randrange(npx); b[4 * q:4 * q + 4] = bytes((rnd.randrange(256), 0, 0, 255))
            if j == 4: b = bytearray(bytes((j, 1, 2, 255)) * npx)
            pics.append(bytes(b))
        body = shm_bytes(pics, {0, 3}, (0, 0, bw - 1, bh - 1), bw, bh, 0x1234, 2)
        rt = shm_decode(body)[1] == pics
        bad = bytearray(body); bad[-3] ^= 0x40
        try: shm_decode(bytes(bad)); dmg = False
        except (ValueError, zlib.error): dmg = True
        print(f"self-test take: round trip {'= the pictures' if rt else 'WRONG'}; a damaged take {'refused' if dmg else 'NOT refused'}")
        ok &= rt and dmg
        # kit 14.1 review: takes made for the set's schedule (loop + fade + hold pictures) pass check; the set re-made with a longer hold (make keeps the
        # takes' lines) must fail it -- the host would refuse those takes too (k141_load), never wrap them with a seam
        d = os.path.join(tmp, 'takes'); os.makedirs(d)
        lines = ["shb-set 1", "rings drawn"]
        for e, val in (('A', 200), ('B', 120)):
            shb(os.path.join(d, f'rec-{e}.shb'), [frame(k, val) for k in range(12)], 4)
            lines.append(f"emblem rec-{e}.shb {e} 1 {Shb(os.path.join(d, f'rec-{e}.shb')).checksum:08x}")
        open(os.path.join(d, 'SET.txt'), 'w').write('\n'.join(lines) + '\n')
        bx = (395, 195, 414, 214)
        make(d, box=bx, hold=60, fade=10)
        J = 4 + 10 + 60
        set_ck = {p[2]: int(p[4], 16) for p in (l.split() for l in lines) if len(p) == 5 and p[0] == 'emblem'}
        mlines = []
        for e in ('A', 'B'):
            boxes = []
            for j in range(J):
                b = bytearray(20 * 20 * 4)
                for q in range(0, 400, 7): b[4 * q:4 * q + 4] = bytes(((j * 3 + q) & 255, 0, 0, 255))
                boxes.append(bytes(b))
            body = shm_bytes(boxes, {0, 4}, bx, 20, 20, set_ck[e], 2)
            open(os.path.join(d, f'xm-{e}.shm'), 'wb').write(body); mlines.append(f"motion {e} xm-{e}.shm {fnv32(body):08x}")
        open(os.path.join(d, 'XFADE.txt'), 'a').write('\n'.join(mlines) + '\n')
        r1 = check(d)
        make(d, box=bx, hold=90, fade=10)
        r2 = check(d)
        print(f"self-test takes vs the schedule: made for it {'checked OK' if r1 == 0 else 'WRONG (refused)'}; the set re-made with a longer hold {'refused' if r2 else 'NOT refused (WRONG)'}")
        ok &= r1 == 0 and r2 != 0
        print("SELF-TEST " + ("PASS" if ok else "FAIL"))
        return 0 if ok else 1
    finally:
        shutil.rmtree(tmp)

def main(a):
    if a[:1] == ['--self-test']:
        return self_test()
    if len(a) >= 2 and a[0] == 'make':
        kw = {}; groups = {}
        i = 2
        while i < len(a):
            if a[i] == '--stream': kw['stream'] = a[i + 1]; i += 2
            elif a[i] == '--box': kw['box'] = tuple(int(x) for x in a[i + 1].split(',')); i += 2
            elif a[i] == '--hold': kw['hold'] = int(a[i + 1]); i += 2
            elif a[i] == '--fade': kw['fade'] = int(a[i + 1]); i += 2
            elif a[i] == '--group': k, v = a[i + 1].split('='); groups[k] = v; i += 2
            else: raise SystemExit(f"unknown option {a[i]}")
        return make(a[1], groups=groups, **kw)
    if len(a) == 2 and a[0] == 'check':
        return check(a[1])
    if len(a) >= 2 and a[0] == 'motion':
        kw, takes, frozen, i = {}, {}, {}, 2
        while i < len(a):
            if a[i] == '--first': kw['first'] = int(a[i + 1]); i += 2
            elif a[i] == '--loop-frame': kw['loopf'] = int(a[i + 1]); i += 2
            elif a[i] == '--pictures': kw['pictures'] = int(a[i + 1]); i += 2
            elif a[i] in ('--take', '--frozen'): k, v = a[i + 1].split('=', 1); (takes if a[i] == '--take' else frozen)[k] = v; i += 2
            else: raise SystemExit(f"unknown option {a[i]}")
        if 'first' not in kw or 'loopf' not in kw: raise SystemExit("motion needs --first and --loop-frame (bootscreen_pack.py's line for the set's recordings: intro fB.., loop fL..)")
        return motion(a[1], takes=takes, frozen=frozen, **kw)
    print(__doc__); return 2

if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
