#!/usr/bin/env python3
"""KIT 15.1: the VPK file names carry the kit's own number, and the README deletes the older kits' app files (called by check-kit.sh from its own
folder, as k15_walk_rules.py; the kit stage copies it beside the kit's check-kit.sh).

Why (owner, 24 Nov): "so I don't get confused" -- from kit 15.1 on the kit's app VPKs are named k<kit>-<n>-<app>.vpk (k15.1-4-cotl_play_mt.vpk),
never an older kit's k14-<n>, and without -OWNER-ONLY (the never-share guards stay check_vpk.py's title ids and derived_leaks.py for git). An
update zip's paste MERGES and cannot delete (make-kit-zip.py): the renamed kit lands BESIDE the older kit's files in ux0:data/shepherd/vpk/, two
VPKs per title id, until the owner deletes the old ones -- so the README must tell him to, before he installs.

usage: k151_vpk_rules.py <kit dir> [--readme <README>] [--update-from <older kit dir>]     'ok' / 'note' / 'FAIL [rule]' lines; exit 1 on a FAIL
       k151_vpk_rules.py --selftest                                                      the rules on made-up kits: the good ones pass, every
                                                                                         negative control is refused by exactly its rules

The kit's number is its newest README-KIT<N>[-<x>].txt in the kit folder (README-KIT15-1.txt = kit 15.1, the VPK prefix k15.1-). A kit before
15.1 is not checked (one 'note' line): kit 15 kept kit 14's names because its update could not rename them. From kit 15.1 on:
 V  every app VPK at the top of data/shepherd/vpk/ (not probes/, not alternates/) is named k<the kit's number>-<n>-<app>.vpk: n a whole number
    from 1, used once in the kit; app lowercase letters, digits and '_'; no name carries OWNER-ONLY (any case).
 D  the kit's README holds, inside its "(b) INSTALL" section (from the line that starts "(b) INSTALL" to the next "(<letter>) " line), ONE line
    that names ux0:data/shepherd/vpk/, says delete, and carries the globs k14-* and k15-* (with or without .vpk) and k<M>-* of every older kit
    from 15.1 whose README the folder carries (kit 15.2's line also deletes k15.1-*). No glob on that line may match one of this kit's own VPK
    names (k15* would delete the new apps). With --update-from <the older kit as delivered>: every top-level VPK of the older kit that this kit
    does not carry must match a glob on that line (else the paste leaves it on the card and nothing deletes it).
 R  after the INSTALL section (the controls, the steps, the run order, the glance table, the questions), the README names only this kit's VPKs:
    every k<num>-<n> token is k<this kit>-<n> with an n the kit carries; the same in every file of the kit's own env folder
    (extras/card-env/kit<N>[-<x>]-env/: the env files' headers) AND in every env file the README sends the owner to in ANY kit's folder: an
    'ENV:' line's <folder>/<file> (no kit folder named = the README's own folder: check-kit.sh's rule, kit 14.1), every
    kit<M>[-<x>]-env/<folder>[/<file>] after INSTALL (a folder named alone = every file in it), and a template kit<M>[-<x>]-env/<folder>/...
    (the extras' "Each: ENV: paste kit15-env/<folder>/env_play.txt" + bare folder names) = every file of kit<M>[-<x>]-env/. An older kit's env file keeps that kit's
    header ([k14-4] in kit15-env/): a README step that points there shows the owner a VPK name this kit has deleted. A named file the kit
    carries neither in extras/card-env/ nor in data/shepherd/kit<M>-env-files.zip cannot be read: also a FAIL. Kit 15's verify round found
    env headers naming VPKs that did not exist.
"""
import fnmatch
import os
import re
import shutil
import struct
import sys
import tempfile
import zipfile

README_RE = re.compile(r"README-KIT(\d+)(?:-(\d+))?\.txt")
FIRST = (15, 1)   # the first kit these rules hold for
NAME_TOKEN = re.compile(r"(?<![A-Za-z0-9_.])k(\d+(?:\.\d+)?)-(\d+)(?![0-9A-Za-z])")   # k14-4, [k15.1-4], k15.1-4-cotl_play_mt.vpk (not kit14-4, not k15-p2)
GLOB_TOKEN = re.compile(r"[A-Za-z0-9_.\-]*[*?][A-Za-z0-9_.\-*?]*")
ENV_LINE_REF = re.compile(r"(?<![A-Za-z0-9_.\-])(?:(kit\d+(?:-[0-9A-Za-z]+)?-env)/)?([A-Za-z0-9_.\-]+)/(env[A-Za-z0-9_]*\.txt)")   # on an 'ENV:' line
KIT_ENV_REF = re.compile(r"(?<![A-Za-z0-9_.\-])(kit\d+(?:-[0-9A-Za-z]+)?-env)/([A-Za-z0-9_.\-]+)(?:/(env[A-Za-z0-9_]*\.txt))?")  # anywhere after INSTALL
KIT_ENV_TEMPLATE = re.compile(r"(?<![A-Za-z0-9_.\-])(kit\d+(?:-[0-9A-Za-z]+)?-env)/<[^<>/]+>/")   # kit15-env/<folder>/...: the whole kit folder


def label_of(nx):
    n, x = nx
    return f"{n}" if x is None else f"{n}.{x}"


def key_of(nx):
    return (nx[0], nx[1] or 0)


def readmes(kit):
    out = []
    for f in sorted(os.listdir(kit)):
        m = README_RE.fullmatch(f)
        if m:
            out.append(((int(m[1]), int(m[2]) if m[2] else None), f))
    return out


def title_id(vpk):
    """TITLE_ID from the VPK's sce_sys/param.sfo (check_vpk.py's PSF reading), or None"""
    try:
        with zipfile.ZipFile(vpk) as z:
            d = z.read("sce_sys/param.sfo")
        magic, _, kto, dto, cnt = struct.unpack_from("<4sIIII", d, 0)
        if magic != b"\0PSF":
            return None
        for i in range(cnt):
            ko, fmt, ln, _, do = struct.unpack_from("<HHIII", d, 20 + 16 * i)
            if d[kto + ko:d.index(b"\0", kto + ko)] == b"TITLE_ID" and fmt != 0x0404:
                return d[dto + do:dto + do + ln].rstrip(b"\0").decode("ascii", "replace") or None
    except (OSError, KeyError, ValueError, struct.error, zipfile.BadZipFile):
        return None
    return None


def top_vpks(kit):
    d = os.path.join(kit, "data", "shepherd", "vpk")
    return sorted(f for f in os.listdir(d) if f.lower().endswith(".vpk") and os.path.isfile(os.path.join(d, f)) and not f.startswith("._")) if os.path.isdir(d) else []


def sections(lines):
    """[(letter, first line index, end index)] of the README's '(a) ...' sections"""
    heads = [(i, m[1]) for i, l in enumerate(lines) for m in [re.match(r"^\(([a-z])\) ", l)] if m]
    return [(c, i, heads[k + 1][0] if k + 1 < len(heads) else len(lines)) for k, (i, c) in enumerate(heads)]


def check(kit, readme=None, update_from=None):
    """[(kind, rule, text)]: kind ok / note / FAIL; rule V / D / R / - """
    out = []
    ok = lambda r, t: out.append(("ok", r, t))
    fail = lambda r, t: out.append(("FAIL", r, t))
    rs = readmes(kit)
    if not rs:
        fail("-", f"no README-KIT<N>[-<x>].txt in {kit}: the kit's number is unknown (the VPK name rules need it)")
        return out
    own_nx, own_f = max(rs, key=lambda r: key_of(r[0]))
    lab = label_of(own_nx)
    if key_of(own_nx) < FIRST:
        out.append(("note", "-", f"kit 15.1 VPK name rules: kit {lab} ({own_f}) is before kit 15.1 -- not checked (kit 15 kept kit 14's VPK names: its update "
                                 f"could not rename them)"))
        return out
    if readme and os.path.basename(readme) != own_f:
        m = README_RE.fullmatch(os.path.basename(readme))
        if not m or key_of((int(m[1]), int(m[2]) if m[2] else None)) != key_of(own_nx):
            fail("-", f"CHECK_KIT_README names {os.path.basename(readme)}, but the kit's own (newest) README is {own_f}")
    rp = readme if readme and os.path.basename(readme) == own_f else os.path.join(kit, own_f)
    # V: the names
    names = top_vpks(kit)
    pat = re.compile(r"k" + re.escape(lab) + r"-([1-9][0-9]*)-([a-z0-9_]+)\.vpk")
    nums, badv = {}, 0
    for f in names:
        m = pat.fullmatch(f)
        if "owner-only" in f.lower():
            fail("V", f"data/shepherd/vpk/{f}: the name carries OWNER-ONLY (owner 24 Nov: no -OWNER-ONLY in the kit's VPK names; the never-share guards are "
                      f"the title ids and derived_leaks.py)"); badv += 1
        elif not m:
            fail("V", f"data/shepherd/vpk/{f}: not named k{lab}-<n>-<app>.vpk (owner 24 Nov: the VPK file names carry the kit's own number; app = "
                      f"lowercase letters, digits, '_')"); badv += 1
        elif m[1] in nums:
            fail("V", f"data/shepherd/vpk/{f} and {nums[m[1]]}: the same number {m[1]} (one number per app)"); badv += 1
        else:
            nums[m[1]] = f
    if not names:
        fail("V", "no VPK at the top of data/shepherd/vpk/")
    elif not badv:
        ok("V", f"kit {lab} VPK names (rule V): {len(names)} app VPK(s) named k{lab}-<n>-<app>.vpk, numbers {', '.join(sorted(nums, key=int))}, "
                f"none with OWNER-ONLY")
    # D: the README's delete line
    if not os.path.isfile(rp):
        fail("D", f"{os.path.basename(rp)} is not there")
        return out
    lines = open(rp, encoding="utf-8", errors="replace").read().split("\n")
    secs = sections(lines)
    inst = [(i, e) for c, i, e in secs if c == "b" and lines[i].startswith("(b) INSTALL")]
    need = ["k14-", "k15-"] + [f"k{label_of(nx)}-" for nx, _ in rs if FIRST <= key_of(nx) < key_of(own_nx)]
    need = list(dict.fromkeys(need))
    own_lower = [f.lower() for f in names]
    if not inst:
        fail("D", f"{os.path.basename(rp)} has no '(b) INSTALL' section (the line that deletes the older kits' VPKs belongs there)")
        i0 = e0 = 0
    else:
        i0, e0 = inst[0]
    cands, why = [], []
    for i in range(i0, e0):
        l = lines[i]
        if "ux0:data/shepherd/vpk/" not in l or not re.search(r"delete", l, re.I):
            continue
        globs = GLOB_TOKEN.findall(l)
        gl = [g.lower() for g in globs]
        miss = [p + "*" for p in need if not any(g in (p + "*", p + "*.vpk") for g in gl)]
        hits = sorted({f for g in gl for f in own_lower if fnmatch.fnmatchcase(f, g) or fnmatch.fnmatchcase(f, g + ".vpk")})
        if miss:
            why.append(f"line {i + 1} lacks {', '.join(miss)}")
        if hits:
            why.append(f"line {i + 1}'s globs would delete this kit's own {', '.join(hits)}")
        if not miss and not hits:
            cands.append((i, gl))
    if inst and not cands:
        fail("D", f"{os.path.basename(rp)}: no line in '(b) INSTALL' deletes the older kits' app files: one line naming ux0:data/shepherd/vpk/, "
                  f"'delete' and {', '.join(p + '*' for p in need)}" + (f" ({'; '.join(why)})" if why else ""))
    elif cands:
        i, gl = cands[0]
        ok("D", f"kit {lab} README (rule D): line {i + 1} of '(b) INSTALL' deletes {', '.join(p + '*' for p in need)} in ux0:data/shepherd/vpk/; "
                f"none of its globs matches this kit's {len(names)} VPK(s)")
        if update_from:
            old = [f for f in top_vpks(update_from) if f.lower() not in own_lower]
            left = [f for f in old if not any(fnmatch.fnmatchcase(f.lower(), g) or fnmatch.fnmatchcase(f.lower(), g + ".vpk") for g in gl)]
            if left:
                fail("D", f"--update-from {update_from}: the paste leaves {', '.join(left)} in ux0:data/shepherd/vpk/ and the README's delete line "
                          f"(line {i + 1}) does not cover it")
            else:
                ok("D", f"kit {lab} README (rule D): every one of the older kit's {len(old)} app VPK(s) this kit does not carry is deleted by line {i + 1}"
                        f" ({', '.join(old[:7])}{' ...' if len(old) > 7 else ''})")
    # R: after INSTALL, the README and the kit's env files name only this kit's VPKs
    tail_from = inst[0][1] if inst else 0
    badr = []
    for i in range(tail_from, len(lines)):
        for m in NAME_TOKEN.finditer(lines[i]):
            if m[1] != lab or m[2] not in nums:
                badr.append(f"{os.path.basename(rp)} line {i + 1}: {m[0]}")
    own_env = f"kit{own_nx[0]}" + (f"-{own_nx[1]}" if own_nx[1] is not None else "") + "-env"
    cenv = os.path.join(kit, "extras", "card-env")
    envdir = os.path.join(cenv, own_env)
    seen = set()

    def scan_text(where, text):
        for k, l in enumerate(text.split("\n"), 1):
            for m in NAME_TOKEN.finditer(l):
                if m[1] != lab or m[2] not in nums:
                    badr.append(f"{where} line {k}: {m[0]}")

    def env_files(rel):
        """{relative path under card-env: (where read, text)} of an env file or folder (extras/card-env/ first, else the kit's
        data/shepherd/<kit folder>-files.zip), or None"""
        p = os.path.join(cenv, rel)
        if os.path.isfile(p):
            return {rel: (f"extras/card-env/{rel}", open(p, encoding="utf-8", errors="replace").read())}
        if os.path.isdir(p):
            got = {}
            for root, dirs, files in os.walk(p):
                dirs.sort()
                for f in sorted(files):
                    if not (f.startswith("._") or f == ".DS_Store"):
                        q = os.path.join(root, f)
                        rq = os.path.relpath(q, cenv)
                        got[rq] = (f"extras/card-env/{rq}", open(q, encoding="utf-8", errors="replace").read())
            return got
        z = os.path.join(kit, "data", "shepherd", rel.split("/")[0] + "-files.zip")
        if os.path.isfile(z):
            try:
                with zipfile.ZipFile(z) as zf:
                    got = {n: (f"data/shepherd/{os.path.basename(z)}:{n}", zf.read(n).decode("utf-8", "replace")) for n in sorted(zf.namelist())
                           if not n.endswith("/") and (n == rel or n.startswith(rel.rstrip("/") + "/")) and "/._" not in n}
                if got:
                    return got
            except (OSError, zipfile.BadZipFile):
                return None
        return None

    def scan(rel):
        got = env_files(rel)
        if got is None:
            badr.append(f"{os.path.basename(rp)} names {rel}, which the kit carries neither in extras/card-env/ nor in data/shepherd/"
                        f"{rel.split('/')[0]}-files.zip (its header cannot be checked)")
            return
        for r2, (where, text) in got.items():
            if r2 not in seen:
                seen.add(r2)
                scan_text(where, text)

    if os.path.isdir(envdir):
        scan(own_env)
    nown = len(seen)
    named = []   # every env file / folder the README sends the owner to, in any kit's folder (in order, once)
    for i in range(tail_from, len(lines)):
        refs = [f"{m[1]}/{m[2]}" + (f"/{m[3]}" if m[3] else "") for m in KIT_ENV_REF.finditer(lines[i])]
        refs += [m[1] for m in KIT_ENV_TEMPLATE.finditer(lines[i])]
        if "ENV:" in lines[i]:
            refs += [f"{m[1] or own_env}/{m[2]}/{m[3]}" for m in ENV_LINE_REF.finditer(lines[i])]
        for r in refs:
            if r not in named:
                named.append(r)
    for r in named:
        scan(r)
    other = sorted({r.split("/")[0] for r in seen if r.split("/")[0] != own_env})
    nother = sum(1 for r in seen if r.split("/")[0] != own_env)
    if badr:
        fail("R", f"VPK names this kit does not carry (only k{lab}-{{{','.join(sorted(nums, key=int))}}} after the INSTALL section, in "
                  f"extras/card-env/{own_env}/ and in every env file the README names): " + "; ".join(badr[:8])
                  + (f" (+{len(badr) - 8} more)" if len(badr) > 8 else ""))
    else:
        ok("R", f"kit {lab} names (rule R): the README after '(b) INSTALL', {nown} file(s) of extras/card-env/{own_env}/ and the {len(named)} env "
                f"file(s) / folder(s) the README names" + (f" ({nother} file(s) in {', '.join(o + '/' for o in other)})" if other else "")
                + " name only this kit's VPKs")
    return out


# ---- self-test: made-up kits ------------------------------------------------------------------------------------------------------
def fake_vpk(path, tid):
    keys = [b"TITLE_ID\0"]
    kt = b"".join(keys)
    val = tid.encode() + b"\0"
    kto = 20 + 16
    dto = kto + len(kt) + (-(kto + len(kt)) % 4)
    sfo = struct.pack("<4sIIII", b"\0PSF", 0x101, kto, dto, 1) + struct.pack("<HHIII", 0, 0x0204, len(val), 12, 0)
    sfo += kt + b"\0" * (dto - kto - len(kt)) + val.ljust(12, b"\0")
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("sce_sys/param.sfo", sfo)


DEL_LINE = "5. ux0:data/shepherd/vpk/: FIRST delete the older kits' app files there: every k14-*.vpk and k15-*.vpk (TRIANGLE -> Delete on each).\n"
GOOD_README = ("SHEPHERD ON THE VITA - DEVICE KIT 15.1 (self-test)\n(a) WHAT'S NEW\n- the apps' files are now named k15.1-1 ... k15.1-4 (kit 15 kept "
               "k14-1 ... k14-7)\n(b) INSTALL (about 10 minutes)\n" + DEL_LINE + "   The old names were k14-1 ... k14-7. Then install k15.1-1 ... "
               "k15.1-4 in order.\n(c) THE CONTROLS\n(d) RUN ORDER\nSTEP 1  Cult of the Lamb (play MT) [k15.1-4] -- THE WALK\n"
               "  ENV: paste kit15-1-env/walk1-playmt/env_play.txt\nSTEP 2  Shepherd Measure [k15.1-1]\n  ENV: paste m-a1/env_gl_measure.txt\n"
               "(f) ONE GLANCE\n  1      Cult of the Lamb (play MT)                   k15.1-4       walk1-playmt/env_play.txt\n")


def make_kit(root, name, readmes_text, vpks, env=None):
    k = os.path.join(root, name)
    os.makedirs(os.path.join(k, "data", "shepherd", "vpk", "probes"))
    for f, t in readmes_text.items():
        open(os.path.join(k, f), "w").write(t)
    for f, tid in vpks.items():
        fake_vpk(os.path.join(k, "data", "shepherd", "vpk", f), tid)
    fake_vpk(os.path.join(k, "data", "shepherd", "vpk", "probes", "k15-p2-shepherd_dmrprobe.vpk"), "SHPD00042")
    for rel, t in (env or {}).items():
        if rel.startswith("zip:"):   # only in data/shepherd/<kit folder>-files.zip (no extras/ copy)
            rel = rel[4:]
            with zipfile.ZipFile(os.path.join(k, "data", "shepherd", rel.split("/")[0] + "-files.zip"), "a") as z:
                z.writestr(rel, t)
            continue
        p = os.path.join(k, "extras", "card-env", rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        open(p, "w").write(t)
    return k


def selftest():
    td = tempfile.mkdtemp(prefix="k151vpk-", dir=os.environ.get("TMPDIR"))
    try:
        good_vpks = {"k15.1-1-shepherd_measure.vpk": "SHPD00099", "k15.1-3-cotl_play_jit.vpk": "SHPD00097", "k15.1-4-cotl_play_mt.vpk": "SHPD00098"}
        good_readme = GOOD_README
        good_env = {"kit15-1-env/walk1-playmt/env_play.txt": "# Cult of the Lamb (play MT) [k15.1-4]: the walk\nSHEPHERD_STOP_SCENE=0\n",
                    "kit15-1-env/m-a1/env_gl_measure.txt": "# Shepherd Measure [k15.1-1]: every default\n"}
        old_hdr = "# device kit 15, STEP 1: THE WALK on Cult of the Lamb (play MT) [k14-4]\nSHEPHERD_STOP_SCENE=0\n"   # kit 15's own header
        to_old = lambda t: t.replace("ENV: paste kit15-1-env/walk1-playmt/", "ENV: paste kit15-env/walk1-playmt/")
        rd = {"README-KIT15.txt": "kit 15's README: install k14-1 ... k14-7 [k14-4]\n", "README-KIT15-1.txt": good_readme}
        old = make_kit(td, "old", {"README-KIT15.txt": "x\n"}, {"k14-1-shepherd_measure-OWNER-ONLY.vpk": "SHPD00099",
                                                               "k14-3-cotl_play_jit-OWNER-ONLY.vpk": "SHPD00097",
                                                               "k14-4-cotl_play_mt-OWNER-ONLY.vpk": "SHPD00098"})
        old2 = make_kit(td, "old2", {"README-KIT15.txt": "x\n"}, {"k14-4-cotl_play_mt-OWNER-ONLY.vpk": "SHPD00098", "shepherd_menu.vpk": "SHPD00011"})
        cases = [  # (name, readmes, vpks, env, update_from, the rules that must FAIL)
            ("the good kit 15.1", rd, good_vpks, good_env, None, set()),
            ("the good kit 15.1 against the older kit (--update-from)", rd, good_vpks, good_env, old, set()),
            ("kit 15 itself (k14-* names, OWNER-ONLY): before 15.1, not checked", {"README-KIT15.txt": "x\n", "README-KIT14-4.txt": "y\n"},
             {"k14-4-cotl_play_mt-OWNER-ONLY.vpk": "SHPD00098"}, None, None, set()),
            ("negative control 1 (a VPK name with -OWNER-ONLY)", rd, {**good_vpks, "k15.1-4-cotl_play_mt.vpk": None,
             "k15.1-4-cotl_play_mt-OWNER-ONLY.vpk": "SHPD00098"}, good_env, None, {"V", "R"}),
            ("negative control 2 (a VPK keeping kit 14's name k14-4-cotl_play_mt.vpk)", rd, {**good_vpks, "k15.1-4-cotl_play_mt.vpk": None,
             "k14-4-cotl_play_mt.vpk": "SHPD00098"}, good_env, None, {"V", "D", "R"}),
            ("negative control 3 (two VPKs numbered 4)", rd, {**good_vpks, "k15.1-4-cotl_play_mt_launcher.vpk": "SHPD00193"}, good_env, None, {"V"}),
            ("negative control 4 (an upper-case app name)", rd, {**good_vpks, "k15.1-4-cotl_play_mt.vpk": None, "k15.1-4-Cotl_Play_MT.vpk": "SHPD00098"},
             good_env, None, {"V", "R"}),
            ("negative control 5 (no delete line)", {**rd, "README-KIT15-1.txt": good_readme.replace(DEL_LINE, "5. ux0:data/shepherd/vpk/: install the apps in order.\n")}, good_vpks,
             good_env, None, {"D"}),
            ("negative control 6 (the delete line without k15-*)", {**rd, "README-KIT15-1.txt": good_readme.replace(" and k15-*.vpk", "")}, good_vpks,
             good_env, None, {"D"}),
            ("negative control 7 (a delete glob that also takes the new apps: k15*.vpk)", {**rd, "README-KIT15-1.txt": good_readme.replace(
                "k15-*.vpk (", "k15-*.vpk, k15*.vpk (")}, good_vpks, good_env, None, {"D"}),
            ("negative control 8 (the delete line outside '(b) INSTALL')", {**rd, "README-KIT15-1.txt": good_readme.replace(DEL_LINE, "").replace(
                "(c) THE CONTROLS\n", "(c) THE CONTROLS\n" + DEL_LINE)}, good_vpks,
             good_env, None, {"D"}),
            ("negative control 9 (--update-from: an older VPK the delete line does not cover)", rd, good_vpks, good_env, old2, {"D"}),
            ("negative control 10 (a step naming [k14-4])", {**rd, "README-KIT15-1.txt": good_readme.replace("(play MT) [k15.1-4]", "(play MT) [k14-4]")},
             good_vpks, good_env, None, {"R"}),
            ("negative control 11 (an env header naming [k15.1-9], a number the kit lacks)", rd, good_vpks,
             {**good_env, "kit15-1-env/walk1-playmt/env_play.txt": "# Cult of the Lamb (play MT) [k15.1-9]\nSHEPHERD_STOP_SCENE=0\n"}, None, {"R"}),
            ("negative control 12 (kit 15.2: its delete line lacks k15.1-*)", {**rd, "README-KIT15-2.txt": good_readme.replace("k15.1-", "k15.2-")
                                                                               .replace("kit15-1-env", "kit15-2-env")},
             {f.replace("k15.1-", "k15.2-"): t for f, t in good_vpks.items()},
             {f.replace("kit15-1-env", "kit15-2-env"): t.replace("k15.1-", "k15.2-") for f, t in good_env.items()}, None, {"D"}),
            ("the good kit 15.1 sending the owner to an older kit's env file that names no VPK", {**rd, "README-KIT15-1.txt": to_old(good_readme)},
             good_vpks, {**good_env, "kit15-env/walk1-playmt/env_play.txt": "# the walk (no app named)\nSHEPHERD_STOP_SCENE=0\n"}, None, set()),
            ("negative control 13 (a step's ENV line sends the owner to kit 15's env file, whose header names [k14-4])",
             {**rd, "README-KIT15-1.txt": to_old(good_readme)}, good_vpks, {**good_env, "kit15-env/walk1-playmt/env_play.txt": old_hdr}, None, {"R"}),
            ("negative control 14 (the same file only in data/shepherd/kit15-env-files.zip, no extras/ copy)",
             {**rd, "README-KIT15-1.txt": to_old(good_readme)}, good_vpks, {**good_env, "zip:kit15-env/walk1-playmt/env_play.txt": old_hdr}, None, {"R"}),
            ("negative control 15 (an ENV line naming an env file the kit does not carry)",
             {**rd, "README-KIT15-1.txt": good_readme.replace("m-a1/env_gl_measure.txt", "m-zz/env_gl_measure.txt")}, good_vpks, good_env, None, {"R"}),
            ("negative control 16 (the extras' template 'ENV: paste kit15-env/<folder>/...' + a bare folder whose header names [k14-4])",
             {**rd, "README-KIT15-1.txt": good_readme + "OPTIONAL EXTRAS. Each: ENV: paste kit15-env/<folder>/env_play.txt\nX2 [k15.1-4] x2-clipbench\n"},
             good_vpks, {**good_env, "kit15-env/x2-clipbench/env_play.txt": "# device kit 15, X2: Cult of the Lamb (play MT) [k14-4]\n"}, None, {"R"}),
        ]
        bad = 0
        for i, (name, readm, vpks, env, upd, want) in enumerate(cases):
            k = make_kit(td, f"k{i}", readm, {f: t for f, t in vpks.items() if t}, env)
            res = check(k, None, upd)
            got = {r for kind, r, _ in res if kind == "FAIL"}
            if got == want:
                print(f"ok   k151_vpk_rules self-test: {name}: " + ("passes" if not want else f"refused by exactly rule(s) {', '.join(sorted(got))}"))
            else:
                bad += 1
                print(f"FAIL k151_vpk_rules self-test: {name}: rules failed {sorted(got) or 'none'}, wanted {sorted(want) or 'none'}: "
                      + " | ".join(t for kind, _, t in res if kind == "FAIL")[:400])
        return bad
    finally:
        shutil.rmtree(td, ignore_errors=True)


def main(argv):
    if argv[1:] == ["--selftest"]:
        return 1 if selftest() else 0
    args = argv[1:]
    readme = upd = None
    kit = None
    while args:
        a = args.pop(0)
        if a == "--readme" and args:
            readme = args.pop(0)
        elif a == "--update-from" and args:
            upd = args.pop(0)
        elif kit is None and not a.startswith("--"):
            kit = a
        else:
            print(f"FAIL k151_vpk_rules.py: cannot read the argument {a!r} (usage: <kit dir> [--readme R] [--update-from OLD] | --selftest)")
            return 1
    if not kit or not os.path.isdir(kit):
        print(f"FAIL k151_vpk_rules.py: {kit!r} is not a kit folder")
        return 1
    res = check(kit, readme, upd)
    for kind, r, t in res:
        print(("ok   " if kind == "ok" else "note " if kind == "note" else "FAIL ") + (f"[{r}] " if kind == "FAIL" and r != "-" else "") + t)
    return 1 if any(kind == "FAIL" for kind, _, _ in res) else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
