#!/usr/bin/env python3
"""k15_sprof.py -- kit 15 tools (vita/notes/kit15-tools.md): reads the Vita sampling profiler's sprof.tsv (vita/shepherd/k15_sprof.inc.c,
SHEPHERD_K15_SPROF) and prints where the main thread spent its time in a frame window: the sample classes (M running managed code, N in
native code and running, W in native code and waiting, G the world stopped for a collection, X no sample), the methods by SELF samples
(the leaf frame: where the CPU was) and by INCLUSIVE samples (on the stack), the assemblies by self, and the leaves' callers (the call-path
rows). With the segments' wall times and frame ranges it also gives each row in ms a frame (the window's ms per frame x its share):
DEVICE when the logs are the owner's, VLX numbers are shares only (VLX time is not the device's).

Windows (the segments that overlap it are summed; a segment is <seg> seconds of samples, its frame range exact from the black box):
  --frames F0:F1          by frame
  --scene NAME[+A:B]      from the frame engine.log says the scene NAME finished loading ("scene 'NAME': ... objects created"), A..B frames
                          after it (default 0:300); NAME may be part of the name (the first load that matches)
  --mark TEXT[+A:B]       (review) from the first engine.log line holding TEXT ("[ 5205] ULG EnterNode DungeonFloor": --mark "EnterNode
                          DungeonFloor+30:330") -- places that are no scene load: the small dungeon's rooms load into 'Game Biome Intro'
  --all                   the whole run (default)
Columns: kind I = interpreted, A = compiled (AOT / JIT), N = an interpreted P/Invoke / icall method.
Samples of class M whose leaf is a "(wrapper managed-to-native)" method are mostly native C called WITHOUT a GC transition (kit 14.4 cprep's
VitaWalk / VitaSort, the runtime's icalls such as __emul_lmul): the stop waits for the poll after the call, so that time is never class N / W,
it lands on the wrapper or on the next poll, and such a call gets fewer samples than its time (the Mac proof's nt runs) -- printed apart.
usage: k15_sprof.py <logs dir | sprof.tsv> [--frames F0:F1 | --scene NAME[+A:B] | --mark TEXT[+A:B] | --all] [--top N] [--paths N] [--engine-log FILE]"""
import argparse, collections, os, re, sys

GROUPS = (("game", ("Assembly-CSharp",)), ("engine", ("Shepherd.",)), ("Spine", ("spine-", "Spine")), ("Rewired", ("Rewired",)),
          ("DOTween", ("DOTween", "DG.")), ("TextMeshPro / UI", ("Unity.TextMeshPro", "UnityEngine.UI", "Febucci")),
          ("UnityEngine", ("UnityEngine",)), ("Unity other", ("Unity.",)), ("CoreLib / System", ("System", "mscorlib", "netstandard")))

def group(asm):
    for g, pre in GROUPS:
        if any(asm.startswith(p) for p in pre): return g
    return "other" if asm != "?" else "(unnamed)"

def load(path):
    segs, meth, paths, names = {}, collections.defaultdict(lambda: [0, 0]), collections.defaultdict(list), {}
    for l in open(path, errors="replace"):
        p = l.rstrip("\n").split("\t")
        if p[0] == "s" and len(p) >= 14:
            segs[int(p[1])] = dict(f0=int(p[2]), f1=int(p[3]), t0=float(p[4]), t1=float(p[5]), n=int(p[6]), cls=dict(zip("MNWGX", map(int, p[7:12]))), late=int(p[12]), why=p[13])
        elif p[0] == "m" and len(p) >= 6:
            meth[(int(p[1]), p[2], p[3])] = [int(p[4]), int(p[5])]
        elif p[0] == "p" and len(p) >= 4:
            paths[int(p[1])].append((int(p[2]), p[3], p[4:]))
        elif p[0] == "n" and len(p) >= 5:
            names[(p[1], p[2])] = (p[3], p[4])
    return segs, meth, paths, names

def scene_frame(elog, name):
    pat = re.compile(r"^\[\s*(\d+)\]\s+scene '([^']*)':")
    for l in open(elog, errors="replace"):
        m = pat.match(l)
        if m and name.lower() in m.group(2).lower(): return int(m.group(1)), m.group(2)
    return None, None

def mark_frame(elog, text):
    pat = re.compile(r"^\[\s*(\d+)\]\s+(.*)$")
    for l in open(elog, errors="replace"):
        m = pat.match(l.rstrip("\n"))
        if m and text.lower() in m.group(2).lower(): return int(m.group(1)), m.group(2)[:80]
    return None, None

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src"); ap.add_argument("--frames"); ap.add_argument("--scene"); ap.add_argument("--mark"); ap.add_argument("--all", action="store_true")
    ap.add_argument("--top", type=int, default=25); ap.add_argument("--paths", type=int, default=12); ap.add_argument("--engine-log")
    a = ap.parse_args()
    path = a.src if os.path.isfile(a.src) else os.path.join(a.src, "sprof.tsv")
    if not os.path.isfile(path): sys.exit(f"NOT READ: {path} missing (was SHEPHERD_K15_SPROF set? read-logs.sh copies the logs folder)")
    segs, meth, paths, names = load(path)
    if not segs: sys.exit(f"{path}: no segment rows (the run ended before its first segment closed?)")
    lo, hi, label = None, None, "the whole run"
    if a.frames:
        lo, hi = (int(x) for x in a.frames.split(":")); label = f"frames {lo}..{hi}"
    elif a.scene:
        nm, _, rng = a.scene.partition("+"); off = (0, 300)
        if rng: off = tuple(int(x) for x in rng.split(":"))
        elog = a.engine_log or os.path.join(os.path.dirname(path), "engine.log")
        if not os.path.isfile(elog): sys.exit(f"--scene needs engine.log ({elog} missing; --engine-log FILE)")
        f, full = scene_frame(elog, nm)
        if f is None: sys.exit(f"no scene matching '{nm}' finished loading in {elog}")
        lo, hi = f + off[0], f + off[1]; label = f"scene '{full}' (loaded f{f}) +{off[0]}..+{off[1]} = frames {lo}..{hi}"
    elif a.mark:
        tx, _, rng = a.mark.rpartition("+") if "+" in a.mark and re.fullmatch(r"-?\d+:-?\d+", a.mark.rpartition("+")[2]) else (a.mark, "", "")
        off = tuple(int(x) for x in rng.split(":")) if rng else (0, 300)
        elog = a.engine_log or os.path.join(os.path.dirname(path), "engine.log")
        if not os.path.isfile(elog): sys.exit(f"--mark needs engine.log ({elog} missing; --engine-log FILE)")
        f, line = mark_frame(elog, tx)
        if f is None: sys.exit(f"no engine.log line holds '{tx}' in {elog}")
        lo, hi = f + off[0], f + off[1]; label = f"mark '{line}' (f{f}) +{off[0]}..+{off[1]} = frames {lo}..{hi}"
    pick = [i for i, s in sorted(segs.items()) if lo is None or (s["f1"] >= lo and s["f0"] <= hi)]
    if not pick: sys.exit(f"no segment overlaps {label}")
    cls = collections.Counter(); n = 0; wall = 0.0; fr = 0; late = 0
    for i in pick:
        s = segs[i]; cls.update(s["cls"]); n += s["n"]; wall += s["t1"] - s["t0"]; fr += max(0, s["f1"] - s["f0"]); late += s["late"]
    mspf = wall * 1000.0 / fr if fr else None
    f0, f1 = segs[pick[0]]["f0"], segs[pick[-1]]["f1"]
    print(f"{path}: {label} -> segments {pick[0]}..{pick[-1]} (frames {f0}..{f1}, {wall:.1f} s, {n} samples, {late} late)" +
          (f"; {mspf:.1f} ms a frame over those segments (shares x this = the ms columns)" if mspf else "; no frame range (ms columns empty)"))
    print("  classes: " + ", ".join(f"{c} {cls[c] * 100.0 / max(1, n):.1f}%" + (f" ({cls[c] * mspf / max(1, n):.1f} ms/f)" if mspf else "")
                                    for c in "MNWGX") + "   (M managed, N native running, W native waiting, G GC, X none)")
    agg = collections.defaultdict(lambda: [0, 0])
    for (sg, key, kind), (sf, inc) in meth.items():
        if sg in pick: agg[(key, kind)][0] += sf; agg[(key, kind)][1] += inc
    def nm(k):
        asm, full = names.get(k, ("?", f"({k[1]} {k[0]}: no name row)"))
        return asm, full
    def row(k, v, idx):
        asm, full = nm(k); sh = v[idx] * 100.0 / max(1, n)
        ms = f"{sh * mspf / 100:7.2f}" if mspf else "      -"
        return f"  {sh:6.2f}% {ms}  {k[1]}  {group(asm):<16} {full[:150]}"
    print(f"\n  TOP {a.top} BY SELF (share, ms/f, kind, group, method)")
    for k, v in sorted(agg.items(), key=lambda kv: -kv[1][0])[:a.top]:
        if v[0]: print(row(k, v, 0))
    print(f"\n  TOP {a.top} BY INCLUSIVE")
    for k, v in sorted(agg.items(), key=lambda kv: -kv[1][1])[:a.top]:
        if v[1]: print(row(k, v, 1))
    byg = collections.Counter(); byk = collections.Counter()
    for k, v in agg.items(): byg[group(nm(k)[0])] += v[0]; byk[k[1]] += v[0]
    print("\n  SELF BY GROUP: " + "; ".join(f"{g} {c * 100.0 / max(1, n):.1f}%" + (f" ({c * mspf / max(1, n):.1f} ms/f)" if mspf else "") for g, c in byg.most_common()))
    print("  SELF BY KIND: " + "; ".join(f"{dict(I='interpreted', A='compiled', N='interp P/Invoke').get(k, k)} {c * 100.0 / max(1, n):.1f}%" for k, c in byk.most_common()))
    nt = [(k, v[0]) for k, v in agg.items() if v[0] and nm(k)[1].startswith("(wrapper managed-to-native)")]
    if nt:
        tot = sum(v for _, v in nt)
        print(f"  MANAGED-TO-NATIVE WRAPPERS AS SELF, class M (mostly native C run WITHOUT a GC transition -- the runtime's icalls such as __emul_lmul, "
              f"SuppressGCTransition P/Invokes such as cprep's VitaWalk -- seen at the poll after it: not split running / waiting, fewer samples than "
              f"its time; a transitioning P/Invoke's M samples are its wrapper's own polls): {tot * 100.0 / max(1, n):.1f}%" + (f" ({tot * mspf / max(1, n):.1f} ms/f)" if mspf else "") +
              "; " + "; ".join(f"{nm(k)[1][len('(wrapper managed-to-native) '):][:60]} {v * 100.0 / max(1, n):.1f}%" for k, v in sorted(nt, key=lambda kv: -kv[1])[:6]))
    if a.paths:
        pc = collections.Counter()
        for i in pick:
            for cnt, c, ks in paths.get(i, []): pc[(c, tuple(ks))] += cnt
        print(f"\n  TOP {a.paths} CALL PATHS (leaf <- callers, up to 4 frames; class)")
        for (c, ks), cnt in pc.most_common(a.paths):
            chain = " <- ".join(nm((x[2:], x[0]))[1].split(" ")[-1][-48:] if ":" in x else x for x in ks)
            print(f"  {cnt * 100.0 / max(1, n):6.2f}%  {c}  {chain}")
    return 0

if __name__ == "__main__": sys.exit(main())
