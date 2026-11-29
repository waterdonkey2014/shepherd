#!/usr/bin/env python3
"""THE RECORD LINES' STOP (kit 15.1; kit15-integration.md sections 3a and 7): a gate list's record lines on the apps whose plain start plays on.

Why: kit 14.4's New Game record lines (vlx-intro presses, VLX_WANT "PASS END frame 3292") named no SHEPHERD_STOP_SCENE: the engine's default stop in
the Vita profile ended them where the game announces 'Game Biome Intro'. From kit 15 the apps the owner has played through (Play MT SHPD00098,
the MT launcher SHPD00193: vita/shepherd/k15_route.inc.c) have NO default stop, so the same line plays on past f3292 into the intro's load -- and
on the record card (no route pack) it ends RED at f3300 (kit 15's rstatt / rston: "Unable to load asset ... UI Weapon Pickup.prefab"). The line
must name its stop: SHEPHERD_STOP_SCENE=Game Biome Intro (the same announcement, the same frame: the record = kit 14.4's), or run on the walk card
with the walk's own stop. This tool finds such lines in a vlx-run gate list and, where the line's VLX_WANT is the stop's frame, adds the stop.

usage: k151_recstop.py check LIST [--apps REGEX] [--stop-frame N]     exit 1 = a line needs a stop
       k151_recstop.py fix LIST OUT [--apps REGEX] [--stop-frame N]   OUT = LIST with SHEPHERD_STOP_SCENE=Game~Biome~Intro first in VLX_ENV of every
                                                                      line that needs it AND wants "PASS END frame <the stop frame>"; every other
                                                                      byte as LIST; exit 1 if a line still needs a decision
       k151_recstop.py --selftest
A line = vlx-run's "<kind> <build> <tag> KEY=VALUE ..." (shell quoting; VLX_ENV's '~' = a space, vlx-run.sh's rule). It NEEDS a stop when: its build
is a plain-start app (--apps, default: a build name ending in -play-mt or -play-mt-launcher), it scripts presses (VLX_PAD), and its VLX_ENV names
neither SHEPHERD_STOP_SCENE nor SHEPHERD_K15_PLAINSTART=0. A line without presses stays at the menu (fine as it is); a line with presses whose
VLX_WANT is another frame is reported, not changed: it wants SHEPHERD_STOP_SCENE=0 (plays on) or a stop -- the line's author decides.
"""
import re
import shlex
import sys

APPS = r"-play-mt(-launcher)?$"
STOP_FRAME = 3292           # kit 14.4's New Game record stop (the game's 'Loading scene Game Biome Intro' announcement on the vlx-intro presses)
ADD = "SHEPHERD_STOP_SCENE=Game~Biome~Intro"


def parse(line):
    try:
        w = shlex.split(line)
    except ValueError as e:
        return None, f"cannot split ({e})"
    if len(w) < 3:
        return None, "fewer than <kind> <build> <tag>"
    kv = {}
    for x in w[3:]:
        if "=" in x:
            k, v = x.split("=", 1)
            kv[k] = v
    env = {}
    for item in kv.get("VLX_ENV", "").split():
        if "=" in item:
            k, v = item.split("=", 1)
            env[k] = v.replace("~", " ")
    return {"kind": w[0], "build": w[1], "tag": w[2], "kv": kv, "env": env}, None


def verdict(p, apps, stop_frame):
    """('skip'|'ok'|'idle'|'fix'|'decide', why)"""
    if not re.search(apps, p["build"]):
        return "skip", "not a plain-start app (the engine's default stop applies, as kit 14.4)"
    e = p["env"]
    if "SHEPHERD_STOP_SCENE" in e:
        return "ok", f"names its stop (SHEPHERD_STOP_SCENE='{e['SHEPHERD_STOP_SCENE']}')"
    if e.get("SHEPHERD_K15_PLAINSTART") == "0":
        return "ok", "SHEPHERD_K15_PLAINSTART=0 (the default stop back)"
    if "VLX_PAD" not in p["kv"]:
        return "idle", "no presses (stays at the menu: no stop needed)"
    want = p["kv"].get("VLX_WANT", "")
    m = re.search(r"END frame (\d+)", want)
    if m and int(m[1]) == stop_frame:
        return "fix", f"presses, no stop, wants END f{stop_frame} = kit 14.4's New Game stop: plays past it on a plain-start app"
    return "decide", f"presses, no stop, wants '{want or 'the default PASS END'}': SHEPHERD_STOP_SCENE=0 (play on) or a stop -- not changed here"


def fix_line(line):
    i = line.find("VLX_ENV=")
    if i >= 0:
        return line[:i + 8] + ADD + " " + line[i + 8:]
    return line.rstrip("\n") + f' "VLX_ENV={ADD}"' + ("\n" if line.endswith("\n") else "")


def run(lines, apps, stop_frame, out=None):
    res, need = [], 0
    for n, line in enumerate(lines, 1):
        s = line.strip()
        if not s or s.startswith("#"):
            res.append(line)
            continue
        p, err = parse(s)
        if not p:
            print(f"FAIL line {n}: {err}")
            need += 1
            res.append(line)
            continue
        v, why = verdict(p, apps, stop_frame)
        if v == "fix" and out is not None:
            nl = fix_line(line)
            p2, _ = parse(nl.strip())
            assert p2 and p2["env"].get("SHEPHERD_STOP_SCENE") == "Game Biome Intro" and p2["env"].keys() - {"SHEPHERD_STOP_SCENE"} == p["env"].keys()
            print(f"FIXED line {n} ({p['build']} {p['tag']}): {why} -> + {ADD}")
            res.append(nl)
            continue
        tag = {"skip": "skip", "ok": "ok  ", "idle": "ok  ", "fix": "NEEDS", "decide": "NEEDS"}[v]
        print(f"{tag} line {n} ({p['build']} {p['tag']}): {why}")
        need += tag == "NEEDS"
        res.append(line)
    return res, need


def selftest():
    env = '"VLX_ENV=SHEPHERD_TIME=frame VLX_GL_USERMEM=1"'
    cases = [
        (f'glaudio k15a-play-mt rstatt VLX_PAD=/x/vlx-intro.txt {env} "VLX_ARGS=boot 3700 0" "VLX_WANT=PASS END frame 3292" KEEP=0', "fix"),
        (f'glaudio k15a-play-mt rstoff VLX_PAD=/x/vlx-intro.txt "VLX_ENV=SHEPHERD_K15_PLAINSTART=0 SHEPHERD_TIME=frame" "VLX_WANT=PASS END frame 3292"', "ok"),
        (f'glaudio k15a-play-mt g98a VLX_PAD=/x/v12.txt "VLX_ENV=SHEPHERD_TIME=frame SHEPHERD_STOP_SCENE=0" "VLX_WANT=PASS END frame 18200"', "ok"),
        (f'glaudio k15a-play-mt rmfoff {env} VLX_FRAMES=1836 KEEP=0', "idle"),
        (f'glaudio k15a-play-mt-launcher b193x VLX_PAD=/x/vlx-intro.txt "VLX_WANT=PASS END frame 3292"', "fix"),
        (f'glaudio k15a-play-mt walkx VLX_PAD=/x/v12.txt {env} "VLX_WANT=PASS END frame 18200"', "decide"),
        (f'glaudio k15a-play rst97 VLX_PAD=/x/vlx-intro.txt {env} "VLX_WANT=PASS END frame 3292"', "skip"),
        (f'glaudio k15a-gaot-play-launcher rst194 VLX_PAD=/x/vlx-intro.txt {env} "VLX_WANT=PASS END frame 3292"', "skip"),
    ]
    bad = 0
    for line, want in cases:
        p, _ = parse(line)
        got, _ = verdict(p, APPS, STOP_FRAME)
        ok = got == want
        if got == "fix":
            f = fix_line(line + "\n")
            p2, _ = parse(f.strip())
            ok = ok and p2["env"].get("SHEPHERD_STOP_SCENE") == "Game Biome Intro" and verdict(p2, APPS, STOP_FRAME)[0] == "ok" \
                and f.replace(ADD + " ", "", 1).replace(f' "VLX_ENV={ADD}"', "") == line + "\n"
        print(("ok   " if ok else "FAIL ") + f"k151_recstop self-test: {p['build']} {p['tag']}: {got} (wanted {want})")
        bad += not ok
    return bad


def main(a):
    if a[1:] == ["--selftest"]:
        return 1 if selftest() else 0
    if len(a) < 3 or a[1] not in ("check", "fix"):
        print(__doc__)
        return 2
    apps, stop_frame = APPS, STOP_FRAME
    rest = a[2:]
    if "--apps" in rest:
        i = rest.index("--apps")
        apps = rest[i + 1]
        rest = rest[:i] + rest[i + 2:]
    if "--stop-frame" in rest:
        i = rest.index("--stop-frame")
        stop_frame = int(rest[i + 1])
        rest = rest[:i] + rest[i + 2:]
    lines = open(rest[0]).readlines()
    if a[1] == "check":
        _, need = run(lines, apps, stop_frame)
        print("PASS record-line stops" if not need else f"FAIL record-line stops: {need} line(s) need a stop (k151_recstop.py fix)")
        return 1 if need else 0
    res, need = run(lines, apps, stop_frame, out=True)
    open(rest[1], "w").write("".join(res))
    print(f"wrote {rest[1]}" + (f"; {need} line(s) still need a decision" if need else "; every line names its stop or needs none"))
    return 1 if need else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
