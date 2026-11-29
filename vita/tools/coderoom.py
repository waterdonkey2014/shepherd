#!/usr/bin/env python3
"""CODE ROOM: an app's text against its 64 KiB-aligned data segment and the 1 MiB step of free user memory (kit 15 integration, section 7: "a
per-track span is not a code-room gate once tracks merge: read the text end against the data segment (readelf -lW) and report TEXT growth").

Why: the eboot's data segment starts at the next 64 KiB boundary after the text, so text growth first fills that hole and moves nothing (the span,
span.sh's figure, stays); the byte that crosses the boundary moves the data segment -- and the span -- by a whole 64 KiB. Kit 15's tracks each grew
the text inside their own hole (span +0.2..5.5 KB each); merged, Play MT's text passed three boundaries (+192 KiB of span) and the play apps lost a
MiB step. The span alone hides text growth: this tool reads the text, the hole, the data, the span and the step together.

THE STEP (span.sh's rule, kit #4 device logs): free user memory + newlib = floor(T - span / 1 MiB) for T in [359.104, 359.23) MiB. "step a..b" =
the step at the low and the high end of T (a < b: the app straddles: it depends on the device's T).

A LAUNCHER app (00193 / 00194: work/obj/ holds launcher.o and launcher.velf beside shepherd_menu.velf, vita/vlx/link.sh's own test) loads two
ELFs: its eboot (launcher.velf) and the engine module (shepherd_menu.velf = shepherd.suprx). Its span here is BOTH spans summed (link.sh's model,
which vlx's partition uses; span.sh reads the module alone). DEVICE (kit 14.4): 00193's MEM start free user was 342,016 KiB against 00098's
343,040 with module spans 512 B apart (22.0555 / 22.0550 MiB): the module span alone said 337 for both, the device gave 00193 one MiB less;
module + launcher (22.1249 MiB) says 336..337. The launcher's text, hole and data move are gated as the module's are. --module-only = the
module span alone (this tool before kit 15.1's review: span.sh's figure).
The hole (data_va - text end) is measured on the velf: 677 of 678 velfs on disk (kit 14 / 15) place the data at ALIGN64K(text end); the one
exception ended 112 B before the boundary (the smallest gap that stayed: 272 B) -- treat a hole's last ~0.3 KB as gone.

usage (a BUILD is a vb build folder holding work/obj/shepherd_menu.velf, or a .velf / .elf path; readelf from $VITASDK/bin or PATH; every
command takes --module-only):
  coderoom.py show BUILD ...                         per build: text [start, end), the hole before the data segment, data + bss, the span, the step
                                                     over T, the room (text growth before the data segment moves; span growth before the step drops at
                                                     the low end of T) and the ladder: the text to cut for each 64 KiB the data segment moves back
  coderoom.py gate BASE HEAD [--budget-text BYTES] [--allow-step-loss]
  coderoom.py gate --base-vb DIR --base-prefix P --head-vb DIR --head-prefix Q [--apps a,b] [--allow-missing] [...]
                                                     per app: the TEXT growth over the base (the text segment's end; by section), the data segment's
                                                     move, the data + bss growth, the span and the step before -> after (a launcher app: its eboot's
                                                     too). FAIL (exit 1): the step at either end of T below the base's (unless --allow-step-loss: then a
                                                     loud WARN), the text growth (module + launcher eboot) over --budget-text, an app the base has and
                                                     the head lacks or --apps names without both builds (never measured; --allow-missing: a WARN), a
                                                     launcher build against a plain one. The base is the build the branch started from.
  coderoom.py budget BASE NAME=BUILD [NAME=BUILD ...]  the integration's sum BEFORE merging: each track's TEXT and data + bss growth over the same
                                                     base, the sum against the base's hole and room: where the merged data segment and step land
                                                     (an ESTIMATE: tracks' text can share or interact; the merged build's own gate decides)
  coderoom.py objects BASE HEAD [--top N] [--symbols PATTERN] [--strings] [--tsv FILE]
                                                     where the text went: per input object of the link maps (<velf>.map's sibling shepherd_menu.map),
                                                     the bytes in the text segment base -> head; --symbols: per symbol (nm -S) of the objects whose path
                                                     matches PATTERN (a regex; e.g. 'host\\.o|Engine-llvm'); --strings: each object's string
                                                     literals before ld pools them (the map files the pool under its first object)
Labels: every figure here is MEASURED-M from the builds' own files (DERIVED where it is arithmetic on them: the step, the ladder, the budget).
"""
import argparse
import math
import os
import re
import shutil
import subprocess
import sys

MIB = 1048576
T_LO, T_HI = 359.104, 359.23   # MiB (span.sh, kit #4 device logs)
ALIGN = 0x10000                # the data segment's alignment (64 KiB)


def tool(name):
    for d in (os.path.join(os.environ.get("VITASDK", os.path.expanduser("~/vitasdk")), "bin"),):
        p = os.path.join(d, "arm-vita-eabi-" + name)
        if os.path.isfile(p):
            return p
    p = shutil.which("arm-vita-eabi-" + name)
    if not p:
        sys.exit(f"STOP: arm-vita-eabi-{name} not found (VITASDK / PATH)")
    return p


def velf_of(b):
    if os.path.isfile(b):
        return b
    for c in ("work/obj/shepherd_menu.velf", "obj/shepherd_menu.velf", "shepherd_menu.velf"):
        p = os.path.join(b, c)
        if os.path.isfile(p):
            return p
    sys.exit(f"STOP: {b}: no work/obj/shepherd_menu.velf (a vb build folder, or a .velf)")


def map_of(velf):
    for p in (os.path.splitext(velf)[0] + ".map", os.path.join(os.path.dirname(velf), "shepherd_menu.map")):
        if os.path.isfile(p):
            return p
    return None


def name_of(b):
    b = os.path.abspath(b)
    if b.endswith(".velf") or b.endswith(".elf"):
        parts = b.split(os.sep)
        return parts[-4] if len(parts) > 4 and parts[-3] == "work" else os.path.basename(b)
    return os.path.basename(b.rstrip("/"))


MODULE_ONLY = False   # --module-only: a launcher app's span = its engine module's alone (span.sh's figure; this tool before kit 15.1's review)


def launcher_of(v):
    """a launcher app's eboot beside its engine module (vita/vlx/link.sh's test: launcher.o and launcher.velf in the module's obj/), or None"""
    d = os.path.dirname(os.path.abspath(v))
    if os.path.basename(v) == "shepherd_menu.velf" and os.path.isfile(os.path.join(d, "launcher.o")) and os.path.isfile(os.path.join(d, "launcher.velf")):
        return os.path.join(d, "launcher.velf")
    return None


def read(b):
    """the build's LOAD segments and sections (readelf -lW -SW); a launcher app: + its eboot's (r['launcher']), the span = both spans"""
    v = velf_of(b)
    r = read_velf(v)
    r["name"] = name_of(b)
    r["mod_span"] = r["span"]
    r["launcher"] = None
    lv = None if MODULE_ONLY else launcher_of(v)
    if lv:
        r["launcher"] = read_velf(lv)
        r["span"] = r["mod_span"] + r["launcher"]["span"]
    return r


def read_velf(v):
    out = subprocess.run([tool("readelf"), "-lW", "-SW", v], capture_output=True, text=True, check=True).stdout
    loads = [(int(m[1], 16), int(m[2], 16), int(m[3], 16), m[4].strip()) for m in
             re.finditer(r"^\s+LOAD\s+0x[0-9a-f]+\s+0x([0-9a-f]+)\s+0x[0-9a-f]+\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)\s+([RWE ]+?)\s+0x", out, re.M)]
    if len(loads) != 2:
        sys.exit(f"STOP: {v}: {len(loads)} LOAD segments (want 2: the text, then the data)")
    (tva, tfs, tms, tfl), (dva, dfs, dms, dfl) = loads
    if "E" not in tfl or "W" not in dfl or dva < tva + tms:
        sys.exit(f"STOP: {v}: the LOAD segments are not text (R E) then data (RW)")
    secs = {}
    for m in re.finditer(r"^\s+\[\s*\d+\]\s+(\S+)\s+\S+\s+([0-9a-f]{8})\s+[0-9a-f]+\s+([0-9a-f]+)\s", out, re.M):
        name, addr, size = m[1], int(m[2], 16), int(m[3], 16)
        if addr and tva <= addr < tva + tms:
            k = ".text" if name == ".text" or name.startswith(".text.") or name in (".init", ".fini") else \
                ".rodata" if name.startswith(".rodata") else ".ARM.ex*" if name.startswith(".ARM.ex") else "other"
            secs[k] = secs.get(k, 0) + size
        elif addr and dva <= addr < dva + dms:
            k = ".bss" if name in (".bss", ".noinit") else "data"
            secs[k] = secs.get(k, 0) + size
    lo, hi = min(tva, dva), max(tva + tms, dva + dms)
    return {"name": os.path.basename(v), "velf": v, "text_lo": tva, "text_end": tva + tms, "data_va": dva, "data_ms": dms, "data_fs": dfs,
            "span": hi - lo, "lo": lo, "secs": secs}


def step(span):
    s = span / MIB
    a, b = T_LO - s, T_HI - s
    return math.floor(a), math.floor(b - 1e-9), a - math.floor(a)   # step at the low / high end of T, the room (MiB) before the low end's step drops


def fmt_step(span):
    a, b, _ = step(span)
    return f"{a}" if a == b else f"{a}..{b} (STRADDLES)"


def aligned(x):
    return (x + ALIGN - 1) // ALIGN * ALIGN


def ladder(r, n=4):
    """the text to cut for the data segment to move back 1..n 64 KiB boundaries, and the span / step then (DERIVED)"""
    out = []
    for k in range(1, n + 1):
        target = r["data_va"] - k * ALIGN
        if target < r["text_lo"]:
            break
        cut = max(0, r["text_end"] - target)
        sp = r["span"] - k * ALIGN
        out.append((k, cut, sp))
    return out


def show(r):
    hole = r["data_va"] - r["text_end"]
    a, b, room = step(r["span"])
    print(f"{r['name']}: text 0x{r['text_lo']:08x}..0x{r['text_end']:08x} ({r['text_end'] - r['text_lo']:,} B: " +
          ", ".join(f"{k} {v:,}" for k, v in sorted(r["secs"].items()) if k not in ("data", ".bss")) + ")")
    print(f"   data segment at 0x{r['data_va']:08x} (64 KiB-aligned): HOLE {hole:,} B of text growth before it moves 64 KiB; data {r['data_fs']:,} B + bss "
          f"{r['data_ms'] - r['data_fs']:,} B")
    L = r["launcher"]
    if L:
        print(f"   + the launcher eboot {L['velf']}: text 0x{L['text_lo']:08x}..0x{L['text_end']:08x} ({L['text_end'] - L['text_lo']:,} B), data "
              f"segment at 0x{L['data_va']:08x}: HOLE {L['data_va'] - L['text_end']:,} B; data + bss {L['data_ms']:,} B; span {L['span']:,} B "
              f"(counted: a launcher app loads both ELFs, vita/vlx/link.sh's model)")
        print(f"   span {r['span']:,} B = {r['span'] / MIB:.4f} MiB (the module {r['mod_span']:,} + the launcher eboot {L['span']:,}); step "
              f"{fmt_step(r['span'])} MiB over T [{T_LO}, {T_HI}) (the module alone: {fmt_step(r['mod_span'])}); room before the low end's step "
              f"drops {room * MIB:,.0f} B of span ({room:.3f} MiB)")
    else:
        print(f"   span {r['span']:,} B = {r['span'] / MIB:.4f} MiB; step {fmt_step(r['span'])} MiB over T [{T_LO}, {T_HI}); room before the low end's "
              f"step drops {room * MIB:,.0f} B of span ({room:.3f} MiB)")
    k_keep = int(room * MIB) // ALIGN
    print(f"   text growth this app takes before it loses the step at the low end of T: {hole + k_keep * ALIGN:,} B (the hole + {k_keep} x 64 KiB) -- "
          f"or {int(room * MIB):,} B of data / bss alone (DERIVED)")
    for k, cut, sp in ladder(r):
        print(f"   ladder: -{cut:,} B of text -> the data segment back {k} x 64 KiB -> span {sp / MIB:.4f} MiB, step {fmt_step(sp)}")


def pairs_from(a):
    """([(base, head)], [the apps never measured: why]) -- an app the base has and the head lacks, or one --apps names without both builds,
    is never measured: the gate counts it (FAIL, or WARN with --allow-missing); an app only the head has is a note (no base to lose a step to)"""
    if a.base and a.head:
        return [(a.base, a.head)], []
    if not (a.base_vb and a.base_prefix and a.head_vb and a.head_prefix):
        sys.exit("STOP: give BASE HEAD, or --base-vb / --base-prefix / --head-vb / --head-prefix")
    apps = a.apps.split(",") if a.apps else None
    built = lambda vb, pre: {d[len(pre) + 1:]: os.path.join(vb, d) for d in sorted(os.listdir(vb))
                             if d.startswith(pre + "-") and os.path.isdir(os.path.join(vb, d))}
    hb, bb = built(a.head_vb, a.head_prefix), built(a.base_vb, a.base_prefix)
    out, missing = [], []
    for app in sorted(set(hb) | set(bb) | set(apps or [])):
        if apps and app not in apps:
            continue
        if app in hb and app in bb:
            out.append((bb[app], hb[app]))
        elif app in hb:
            if apps:
                missing.append((f"{a.head_prefix}-{app}", f"--apps names it, but there is no base build {a.base_vb}/{a.base_prefix}-{app}"))
            else:
                print(f"note {a.head_prefix}-{app}: no base build {a.base_vb}/{a.base_prefix}-{app} (a new app: not gated)")
        else:
            missing.append((f"{a.base_prefix}-{app}", f"no head build {a.head_vb}/{a.head_prefix}-{app}" +
                            (" (the base has it)" if app in bb else " (--apps names it; no base build either)")))
    if not out and not missing:
        sys.exit("STOP: no app with both a base and a head build")
    return out, missing


def gate(a):
    bad = 0
    pairs, missing = pairs_from(a)
    for app, why in missing:
        v = "WARN" if a.allow_missing else "FAIL"
        print(f"{v} {app}: NOT MEASURED -- {why}" + (" (--allow-missing)" if a.allow_missing else " (a gate that skips an app passes nothing: build "
                                                                                                    "it, or leave it out with --apps on purpose)"))
        bad += v == "FAIL"
    for bp, hp in pairs:
        b, h = read(bp), read(hp)
        if bool(b["launcher"]) != bool(h["launcher"]):
            print(f"FAIL {h['name']} vs {b['name']}: {'the head' if h['launcher'] else 'the base'} is a launcher build (launcher.velf), the other is "
                  f"not: not the same app")
            bad += 1
            continue
        dt = h["text_end"] - b["text_end"]
        dd = h["data_va"] - b["data_va"]
        dbss = (h["data_ms"]) - (b["data_ms"])
        ds = h["span"] - b["span"]
        ba, bb, _ = step(b["span"])
        ha, hb, room = step(h["span"])
        secs = ", ".join(f"{k} {h['secs'].get(k, 0) - b['secs'].get(k, 0):+,}" for k in (".text", ".rodata", ".ARM.ex*", "other"))
        bL, hL = b["launcher"], h["launcher"]
        lt = (hL["text_end"] - bL["text_end"]) if hL else 0
        lost = ha < ba or hb < bb
        over = a.budget_text is not None and dt + lt > a.budget_text
        verdict = "FAIL" if (lost and not a.allow_step_loss) or over else "WARN" if lost else "ok  "
        print(f"{verdict} {h['name']} vs {b['name']}: TEXT {dt:+,} B ({secs}); data segment 0x{b['data_va']:08x} -> 0x{h['data_va']:08x} ({dd:+,} B = "
              f"{dd // ALIGN:+d} x 64 KiB); data + bss {dbss:+,} B; span {ds:+,} B ({b['span'] / MIB:.4f} -> {h['span'] / MIB:.4f} MiB"
              + (", module + launcher eboot" if hL else "") + f"); step {fmt_step(b['span'])} -> {fmt_step(h['span'])}"
              + (" -- THE MiB STEP IS LOST" if lost else "") + (f" -- text over the budget {a.budget_text:,} B" if over else ""))
        if hL:
            ldd = hL["data_va"] - bL["data_va"]
            print(f"     the launcher eboot: TEXT {lt:+,} B; its data segment 0x{bL['data_va']:08x} -> 0x{hL['data_va']:08x} ({ldd // ALIGN:+d} x 64 KiB); "
                  f"data + bss {hL['data_ms'] - bL['data_ms']:+,} B; its span {bL['span']:,} -> {hL['span']:,} B ({hL['span'] - bL['span']:+,}); its hole "
                  f"{hL['data_va'] - hL['text_end']:,} B (the module alone: step {fmt_step(b['mod_span'])} -> {fmt_step(h['mod_span'])})")
            if lt > 0 and ldd == 0:
                print(f"     NOTE: the launcher eboot's text grew {lt:,} B inside its hole -- its next {hL['data_va'] - hL['text_end']:,} B move its data "
                      f"segment 64 KiB")
        print(f"     the head's hole {h['data_va'] - h['text_end']:,} B before its data segment; room before its low-T step drops {room * MIB:,.0f} B of span")
        if dt > 0 and dd == 0:
            print(f"     NOTE: the text grew {dt:,} B inside the hole: the span moved {ds:+,} B only -- the next {h['data_va'] - h['text_end']:,} B of text "
                  f"anywhere in this app move the data segment 64 KiB")
        bad += verdict == "FAIL"
    print("PASS code room" if not bad else f"FAIL code room: {bad} app(s)")
    return 1 if bad else 0


def keep_room(span):
    """span bytes an app can still grow and keep its step at BOTH ends of T (the smaller of the two rooms; DERIVED)"""
    a, b, _ = step(span)
    lo = (T_LO - a) * MIB - span          # floor(T_LO - (span + g)) >= a  <=>  g <= lo
    hi = (T_HI - b) * MIB - span - 1      # T < T_HI: floor(T_HI - eps - (span + g)) >= b  <=>  g < (T_HI - b) * MIB - span
    return math.floor(min(lo, hi))


def launcher_sum(bL, tracks_L):
    """the launcher eboot's merged span estimate: its text growths summed against its own hole, its data + bss growths summed"""
    lt = sum(L["text_end"] - bL["text_end"] for L in tracks_L)
    ld = sum(L["data_ms"] - bL["data_ms"] for L in tracks_L)
    end = bL["text_end"] + lt
    va = max(bL["data_va"], aligned(end)) if lt >= 0 else aligned(end)
    return lt, ld, bL["span"] + (va - bL["data_va"]) + ld


def budget(a):
    b = read(a.base)
    hole = b["data_va"] - b["text_end"]
    ba, bb, room = step(b["span"])
    tt = dd = 0
    tracks_L = []
    print(f"base {b['name']}: hole {hole:,} B, span {b['span'] / MIB:.4f} MiB" + (" (the module + the launcher eboot)" if b["launcher"] else "")
          + f", step {fmt_step(b['span'])}")
    for spec in a.tracks:
        if "=" not in spec:
            sys.exit(f"STOP: {spec!r} is not NAME=BUILD")
        n, p = spec.split("=", 1)
        h = read(p)
        if bool(h["launcher"]) != bool(b["launcher"]):
            sys.exit(f"STOP: {n}={p}: {'a launcher build against a plain base' if h['launcher'] else 'a plain build against a launcher base'}")
        t = h["text_end"] - b["text_end"]
        d = h["data_ms"] - b["data_ms"]
        tt += t
        dd += d
        if h["launcher"]:
            tracks_L.append(h["launcher"])
        print(f"   {n:<14} TEXT {t:+,} B, data + bss {d:+,} B (its own build: data segment {(h['data_va'] - b['data_va']) // ALIGN:+d} x 64 KiB, span "
              f"{h['span'] - b['span']:+,} B, step {fmt_step(h['span'])})"
              + (f"; the launcher eboot TEXT {h['launcher']['text_end'] - b['launcher']['text_end']:+,} B, data + bss "
                 f"{h['launcher']['data_ms'] - b['launcher']['data_ms']:+,} B" if h["launcher"] else ""))
    new_end = b["text_end"] + tt
    new_va = max(b["data_va"], aligned(new_end)) if tt >= 0 else aligned(new_end)
    dl = 0   # the launcher eboot's span growth (0 for a plain app)
    if b["launcher"]:
        lt, ld, lspan = launcher_sum(b["launcher"], tracks_L)
        dl = lspan - b["launcher"]["span"]
    new_span = b["span"] + (new_va - b["data_va"]) + dd + dl
    print(f"SUM (ESTIMATE: the merge's own gate decides): TEXT {tt:+,} B, data + bss {dd:+,} B -> the data segment 0x{b['data_va']:08x} -> 0x{new_va:08x} "
          f"({(new_va - b['data_va']) // ALIGN:+d} x 64 KiB)" + (f", the launcher eboot TEXT {lt:+,} B, data + bss {ld:+,} B -> its span {dl:+,} B"
                                                                  if b["launcher"] else "")
          + f", span {new_span / MIB:.4f} MiB, step {fmt_step(b['span'])} -> {fmt_step(new_span)}")
    na, nb, _ = step(new_span)
    if na < ba or nb < bb:
        # the text the data segment may move past the base's hole: whole 64 KiB steps inside the base's room LESS this sum's data + bss
        # (and the launcher eboot's span growth), at both ends of T
        rb = keep_room(b["span"])
        left = rb - dd - dl
        k = math.floor(left / ALIGN)
        over = new_end - (b["data_va"] + k * ALIGN)
        print(f"FAIL budget: the sum costs the MiB step ({fmt_step(b['span'])} -> {fmt_step(new_span)}); {over:,} B of text over what keeps it "
              f"(the base's room {rb:,} B of span, less this data + bss {dd:+,} B" + (f" and the launcher eboot's {dl:+,} B" if b["launcher"] else "")
              + f" = {left:,} B: {max(k, 0)} x 64 KiB of text past the base's hole)"
              + (f"; the data + bss growth alone is {-left:,} B over the room: no text keeps the step without cutting data / bss or base text"
                 if left < 0 else ""))
        return 1
    print("PASS budget")
    return 0


MAP_IN = re.compile(r"^ (\S+)\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)\s+(\S.*)$")
MAP_CONT = re.compile(r"^\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)\s+(\S.*)$")
STR_SEC = re.compile(r"\.str\d*\.\d+$|^\.rodata\.str")
STR_POOL = "(merged string literals of every object: the map files them under the first)"


def norm_obj(p):
    p = p.strip()
    m = re.match(r"^(.*)\((.*)\)$", p)
    if m:
        return f"{os.path.basename(m[1])}({m[2]})"
    if "/work/" in p:
        return p.split("/work/", 1)[1]
    return os.path.basename(p)


def map_objects(r):
    """{object: [bytes in the text segment, bytes in the data segment, path]} from the link map's input sections"""
    mp = map_of(r["velf"])
    if not mp:
        sys.exit(f"STOP: no link map beside {r['velf']}")
    objs = {}
    started = False
    pend = None
    pool_end = {}
    tlo, tend, dva, dend = r["text_lo"], r["text_end"], r["data_va"], r["data_va"] + r["data_ms"]
    with open(mp, encoding="utf-8", errors="replace") as f:
        for line in f:
            if not started:
                started = line.startswith("Linker script and memory map")
                continue
            line = line.rstrip("\n")
            m = MAP_IN.match(line)
            if m and not m[1].startswith("0x"):
                sec, addr, size, path = m[1], int(m[2], 16), int(m[3], 16), m[4]
                pend = None
            elif pend and (m2 := MAP_CONT.match(line)):
                sec, addr, size, path = pend, int(m2[1], 16), int(m2[2], 16), m2[3]
                pend = None
            else:
                pend = line[1:] if re.match(r"^ \.\S+$", line) else None
                continue
            if size == 0 or addr == 0 or path.startswith("*") or " " in path.strip() and not path.strip().startswith("/"):
                continue
            # a merged string-literal section (SHF_MERGE | SHF_STRINGS): ld pools every object's literals of one alignment into ONE input entry under
            # the FIRST object that has such a section (crt0.o here) -- it is every object's strings, not that object's; the other objects' entries
            # of that pool are listed after it at the pool's END address with their own (pre-merge) sizes and take no room: counted 0 here
            sm = STR_SEC.search(sec)
            if sm:
                suf = re.search(r"\.str\d*\.\d+$", sec)
                suf = suf[0] if suf else sec
                if pool_end.get(suf) == addr:
                    continue
                pool_end[suf] = addr + size
            o = STR_POOL if sm else norm_obj(path)
            e = objs.setdefault(o, [0, 0, path.strip()])
            if tlo <= addr < tend:
                e[0] += size
            elif dva <= addr < dend:
                e[1] += size
    return objs


_STRCACHE = {}


def str_bytes(path):
    """the bytes of an object's string-literal sections before ld merges them; path = an .o or 'lib.a(member)'"""
    if not path:
        return 0
    m = re.match(r"^(.*)\((.*)\)$", path.strip())
    lib, mem = (m[1], m[2]) if m else (path.strip(), None)
    if lib not in _STRCACHE:
        if not os.path.isfile(lib):
            _STRCACHE[lib] = {}
        else:
            out = subprocess.run([tool("readelf"), "-SW", lib], capture_output=True, text=True).stdout
            per, cur = {}, None
            for line in out.split("\n"):
                fm = re.match(r"^File: .*\((.*)\)$", line)
                if fm:
                    cur = fm[1]
                    continue
                sm = re.match(r"^\s+\[\s*\d+\]\s+(\S+)\s+\S+\s+[0-9a-f]+\s+[0-9a-f]+\s+([0-9a-f]+)\s", line)
                if sm and STR_SEC.search(sm[1]):
                    per[cur] = per.get(cur, 0) + int(sm[2], 16)
            _STRCACHE[lib] = per
    return _STRCACHE[lib].get(mem, 0)


def nm_sizes(path):
    out = subprocess.run([tool("nm"), "-S", "--defined-only", path], capture_output=True, text=True).stdout
    sizes = {}
    for line in out.split("\n"):
        p = line.split(None, 3)
        if len(p) == 4 and p[2] in "tTrRwW":
            sizes[p[3]] = sizes.get(p[3], 0) + int(p[1], 16)
    return sizes


def objects(a):
    b, h = read(a.base), read(a.head)
    bo, ho = map_objects(b), map_objects(h)
    rows = []
    for o in sorted(set(bo) | set(ho)):
        bt, bd = bo.get(o, [0, 0])[:2]
        ht, hd = ho.get(o, [0, 0])[:2]
        if bt != ht or bd != hd:
            rows.append((ht - bt, hd - bd, o, bt, ht))
    rows.sort(key=lambda x: -abs(x[0]))
    st = sum(x[0] for x in rows)
    print(f"{h['name']} vs {b['name']}: the text segment {h['text_end'] - b['text_end']:+,} B; the input objects' text-segment bytes {st:+,} B "
          f"(the rest: alignment fill); {len(rows)} object(s) changed")
    for dt, dd, o, bt, ht in rows[:a.top]:
        print(f"   {dt:+10,} B text  {dd:+9,} B data   {o}  ({bt:,} -> {ht:,})")
    if a.tsv:
        with open(a.tsv, "w") as f:
            f.write("object\tbase_text\thead_text\tdelta_text\tdelta_data\n")
            for dt, dd, o, bt, ht in rows:
                f.write(f"{o}\t{bt}\t{ht}\t{dt}\t{dd}\n")
    if a.strings:
        print(f"   string literals per object before ld pools them (readelf -SW: the *.str* sections' sizes; the pool dedupes across objects):")
        rows2 = []
        for o in sorted(set(bo) | set(ho)):
            if o == STR_POOL:
                continue
            bs, hs = str_bytes(bo.get(o, [0, 0, None])[2]), str_bytes(ho.get(o, [0, 0, None])[2])
            if bs != hs:
                rows2.append((hs - bs, o, bs, hs))
        rows2.sort(key=lambda x: -abs(x[0]))
        for d, o, bs, hs in rows2[:a.top]:
            print(f"      {d:+9,} B  {o}  ({bs:,} -> {hs:,})")
        print(f"      sum {sum(x[0] for x in rows2):+,} B (the pool itself: {ho.get(STR_POOL, [0])[0] - bo.get(STR_POOL, [0])[0]:+,} B)")
    if a.symbols:
        pat = re.compile(a.symbols)
        for o in sorted(set(bo) | set(ho)):
            if not pat.search(o) or "(" in o:
                continue
            bp, hp = bo.get(o, [0, 0, None])[2], ho.get(o, [0, 0, None])[2]
            bs = nm_sizes(bp) if bp and os.path.isfile(bp) else {}
            hs = nm_sizes(hp) if hp and os.path.isfile(hp) else {}
            ch = sorted(((hs.get(s, 0) - bs.get(s, 0), s) for s in set(bs) | set(hs) if hs.get(s, 0) != bs.get(s, 0)), key=lambda x: -abs(x[0]))
            print(f"   == {o}: symbols {sum(d for d, _ in ch):+,} B over {len(ch)} symbol(s) (new {sum(1 for _, s in ch if s not in bs)}, gone "
                  f"{sum(1 for _, s in ch if s not in hs)})")
            for d, s in ch[:a.top]:
                print(f"      {d:+9,}  {s[:160]}" + ("  (new)" if s not in bs else "  (gone)" if s not in hs else ""))
            if a.tsv:
                with open(a.tsv, "a") as f:
                    for d, s in ch:
                        f.write(f"sym:{o}\t{bs.get(s, 0)}\t{hs.get(s, 0)}\t{d}\t{s}\n")
    return 0


def main():
    ap = argparse.ArgumentParser(description="an app's text against its 64 KiB-aligned data segment and the 1 MiB step")
    sub = ap.add_subparsers(dest="cmd", required=True)
    s = sub.add_parser("show")
    s.add_argument("builds", nargs="+")
    g = sub.add_parser("gate")
    g.add_argument("base", nargs="?")
    g.add_argument("head", nargs="?")
    g.add_argument("--base-vb")
    g.add_argument("--base-prefix")
    g.add_argument("--head-vb")
    g.add_argument("--head-prefix")
    g.add_argument("--apps")
    g.add_argument("--budget-text", type=int)
    g.add_argument("--allow-step-loss", action="store_true")
    g.add_argument("--allow-missing", action="store_true")
    bu = sub.add_parser("budget")
    bu.add_argument("base")
    bu.add_argument("tracks", nargs="+")
    o = sub.add_parser("objects")
    o.add_argument("base")
    o.add_argument("head")
    o.add_argument("--top", type=int, default=25)
    o.add_argument("--symbols")
    o.add_argument("--strings", action="store_true")
    o.add_argument("--tsv")
    for p in (s, g, bu, o):
        p.add_argument("--module-only", action="store_true", help="a launcher app's span = its engine module's alone (span.sh's figure)")
    a = ap.parse_args()
    global MODULE_ONLY
    MODULE_ONLY = a.module_only
    if a.cmd == "show":
        for b in a.builds:
            show(read(b))
        return 0
    return {"gate": gate, "budget": budget, "objects": objects}[a.cmd](a)


if __name__ == "__main__":
    sys.exit(main())
