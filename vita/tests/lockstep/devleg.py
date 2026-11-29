#!/usr/bin/env python3
"""Kit 15 tools (vita/notes/kit15-tools.md): THE P2 LOCKSTEP RIG'S DEVICE LEG -- a run on the Vita and a run of the same Vita objects on the
Mac (VLX, or the Mac engine for the columns it shares) compared frame by frame, from the hash files each run writes:
  state-hash.txt   Diag/StateHash.cs, one line a frame: frame live active transforms objects behaviours rng time total (the eboots hash the
                   generator's state in the rng column; a Mac engine run needs SHEPHERD_STATE_HASH_RNG=state to be comparable there)
  stream-hash.txt  Render/RenderCheck.cs, one line a frame: the frame's draw stream (every vertex, index, texture handle, blend, clip)
  phys-hash.txt    Physics/PhysWorld.Stage1.cs, every 50 physics steps: the pose hash of every body
Each side is a folder holding those files: the owner's pulled log folder (ux0:data/shepherd/runtime/logs/<step>/, as read-logs.sh copies it)
or a VLX run's output folder (vlx/out/<kind>-<tag>/<step>/). Frames both sides wrote are compared; the FIRST frame that differs is named per
file with the parts that moved (state: the columns; stream: the line; physics: the step), and the frame counts are checked.
  devleg.py --a <dir> --b <dir> [--from F] [--to F] [--dump]    (--names A,B: labels; --log FILE: the output also there)
--dump: when both folders hold state-hash.txt.f<F>.tsv for the first differing frame F (a re-run of each side with SHEPHERD_STATE_DUMP=F),
the records are diffed one by one (rig.py's diff); without them it prints the env line that makes them.
Verdicts (exit code): 0 IN STEP (every common frame equal on every file both have, and the same frame counts); 1 in step over the common
frames but the counts differ (one side stopped earlier); 2 DIVERGED; 3 nothing to compare (no common file / frame)."""
import argparse, importlib.util, os, sys

COLS = ["frame", "live", "active", "transforms", "objects", "behaviours", "rng", "time", "total"]

def rig_diff():
    spec = importlib.util.spec_from_file_location("rig", os.path.join(os.path.dirname(os.path.abspath(__file__)), "rig.py"))
    m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m); return m.diff_dumps

def find(d, name):
    """the file in the folder, or in its one sub-folder that has it (a VLX out dir keeps the step's log folder inside)"""
    p = os.path.join(d, name)
    if os.path.isfile(p): return p
    subs = [os.path.join(d, s, name) for s in sorted(os.listdir(d)) if os.path.isfile(os.path.join(d, s, name))] if os.path.isdir(d) else []
    return subs[0] if len(subs) == 1 else None

def frames(path, kind, lo, hi):
    """{key: line}: state / stream by frame (the first column), physics by step ('step N frame F ...')"""
    out = {}
    for l in open(path, errors="replace"):
        l = l.rstrip("\n")
        if not l or l.startswith("#"): continue
        p = l.split("\t") if kind != "phys" else l.split()
        try:
            if kind == "phys":
                if p[0] != "step": continue
                key, f = int(p[1]), int(p[3])
            else:
                key = f = int(p[0])
        except (ValueError, IndexError): continue
        if lo is not None and f < lo: continue
        if hi is not None and f > hi: continue
        out[key] = (f, l)
    return out

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--a", required=True); ap.add_argument("--b", required=True)
    ap.add_argument("--from", dest="lo", type=int); ap.add_argument("--to", dest="hi", type=int)
    ap.add_argument("--dump", action="store_true"); ap.add_argument("--names", default="A,B"); ap.add_argument("--log")
    a = ap.parse_args()
    na, nb = (a.names.split(",") + ["A", "B"])[:2]
    logf = open(a.log, "w") if a.log else None
    def say(s):
        print(s, flush=True)
        if logf: logf.write(s + "\n")
    say(f"[devleg] {na} = {a.a}\n[devleg] {nb} = {a.b}" + (f"\n[devleg] frames {a.lo}..{a.hi}" if a.lo is not None or a.hi is not None else ""))
    verdict, compared, first_state = 0, 0, None
    for name, kind in (("state-hash.txt", "state"), ("stream-hash.txt", "stream"), ("phys-hash.txt", "phys")):
        fa, fb = find(a.a, name), find(a.b, name)
        if not fa or not fb:
            say(f"  {name}: {'missing on ' + (na if not fa else '') + (' and ' if not fa and not fb else '') + (nb if not fb else '')} -- not compared")
            continue
        A, B = frames(fa, kind, a.lo, a.hi), frames(fb, kind, a.lo, a.hi)
        common = sorted(set(A) & set(B))
        if not common:
            say(f"  {name}: no common {'steps' if kind == 'phys' else 'frames'} ({na} {len(A)}, {nb} {len(B)})"); continue
        compared += 1
        diff = next((k for k in common if A[k][1] != B[k][1]), None)
        unit = "steps" if kind == "phys" else "frames"
        span = f"{min(common)}..{max(common)}"
        counts = f"{na} {len(A)} {unit} (to f{max(v[0] for v in A.values())}), {nb} {len(B)} (to f{max(v[0] for v in B.values())})"
        if diff is None:
            same = len(A) == len(B)
            last_a, last_b = max(v[0] for v in A.values()), max(v[0] for v in B.values())
            sub = set(A) <= set(B) or set(B) <= set(A)
            if not same and sub and last_a == last_b:   # (one side writes every n-th frame, SHEPHERD_STATE_HASH_EVERY: every line it has is in step)
                say(f"  {name}: IN STEP on all {len(common)} common {unit} ({min(common)}..{max(common)}); {counts} -- one side writes fewer lines "
                    f"(SHEPHERD_STATE_HASH_EVERY), both end at f{last_a}")
                continue
            say(f"  {name}: IN STEP on all {len(common)} common {unit} ({span}); {counts}" + ("" if same else "  -- THE COUNTS DIFFER"))
            verdict = max(verdict, 0 if same else 1)
            continue
        verdict = 2
        fA, lA = A[diff]; lB = B[diff][1]
        eq = sum(1 for k in common if k < diff)
        prev = max((k for k in common if k < diff), default=None)
        if prev is not None and prev != diff - 1 and kind == "state":   # (SHEPHERD_STATE_HASH_EVERY > 1: the divergence lies in (prev, diff])
            say(f"  {name}: (lines every {diff - prev} frames here: the first differing frame lies in f{prev + 1}..f{diff} -- re-run both sides with "
                f"'SHEPHERD_STATE_HASH_FROM={prev} SHEPHERD_STATE_HASH_EVERY=1 SHEPHERD_STATE_DUMP={diff} SHEPHERD_STOP_AT={diff + 1}')")
        if kind == "state":
            pa, pb = lA.split("\t"), lB.split("\t")
            parts = [COLS[i] for i in range(1, min(len(pa), len(pb), len(COLS))) if pa[i] != pb[i] and COLS[i] != "total"]
            nd = sum(1 for k in common if A[k][1] != B[k][1])
            say(f"  {name}: DIVERGED at frame {fA} after {eq} equal frames: {', '.join(parts) or 'total only'} moved ({nd} of {len(common)} common frames differ); {counts}\n"
                f"     {na} {lA}\n     {nb} {lB}")
            if first_state is None: first_state = fA
        elif kind == "stream":
            nd = sum(1 for k in common if A[k][1] != B[k][1])
            say(f"  {name}: DIVERGED at frame {fA} after {eq} equal frames ({nd} of {len(common)} common frames differ); {counts}\n     {na} {lA[:200]}\n     {nb} {lB[:200]}")
        else:
            nd = sum(1 for k in common if A[k][1] != B[k][1])
            say(f"  {name}: DIVERGED at step {diff} (frame {fA}) after {eq} equal steps ({nd} of {len(common)} differ); {counts}\n     {na} {lA}\n     {nb} {lB}")
    if compared == 0:
        say("[devleg] NOTHING COMPARED: neither folder pair holds a common hash file with common frames"); return 3
    if first_state is not None:
        da, db = find(a.a, f"state-hash.txt.f{first_state}.tsv"), find(a.b, f"state-hash.txt.f{first_state}.tsv")
        if a.dump and da and db:
            d = rig_diff()(da, db)
            say(f"[devleg] the state dumps at frame {first_state}: {len(d)} records differ; the first:")
            for x, y in d[:16]: say(f"   {na} {x[:240]}\n   {nb} {y[:240]}")
        else:
            say(f"[devleg] to see WHICH records moved: re-run each side with the same env + 'SHEPHERD_STATE_DUMP={first_state}' "
                f"(the files state-hash.txt.f{first_state}.tsv), then --dump")
    say(f"[devleg] {['IN STEP', 'IN STEP over the common frames, but one side has more (it stopped later)', 'DIVERGED', 'NOTHING COMPARED'][verdict]}")
    return verdict

if __name__ == "__main__": sys.exit(main())
