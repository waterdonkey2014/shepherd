#!/usr/bin/env python3
"""CODE ROOM BY TRACK: where an integration's TEXT growth came from, track by track (a report; it changes nothing). The companion of coderoom.py:
coderoom.py says how much each object grew; this splits the growth of the objects built from this repo's own source among the tracks that were
merged, from the two builds' symbols and `git blame` of the merged source.

usage: coderoom_tracks.py --repo R --base-commit B --head-commit H BASE_BUILD HEAD_BUILD [--tsv FILE] [--top N]
  B = the commit the tracks branched from (kit 15: 04a6fe5 = kit 14.4); H = the merged commit the head build was made from (its code; kit 15:
  c4a1911 = 4965904's code). The tracks = the merges on H's first-parent line after B (each merge's second parent = a track's tip; its name
  from the subject's "Merge <branch>"). A line of the merged source belongs to the FIRST track (in merge order) whose tip contains the commit
  `git blame` names for it; a commit on the first-parent line itself = "integration"; a commit B already had = "before".
How a symbol's growth is split (DERIVED; every split is by source lines, not measured per track):
  - host.o (built with -ffunction-sections and no debug info): per function section (the link map's .text.<fn> / .rodata.<fn>; its string
    literals .rodata.<fn>.str1.N from host.o itself, before ld pools them), the function found by its definition in the merged source (vita/ .c / .h files), the growth
    split by the kit's tracks' lines inside its body; a function with no track line in its body (code the compiler now keeps out of line or
    inlines differently) = "churn"; a function only the base has = "churn" too (inlined now, renamed or removed: not attributable by blame).
  - the managed AOT images (<asm>-llvm.o, <asm>.dll.o): per symbol (nm -S, compiler-generated ordinals folded so a renumbered lambda is the
    same symbol), the method found in the C# source by its type and name (lambdas / iterators: their enclosing method), split by the tracks'
    lines in the method's body (a method not found by name, e.g. a static constructor of field initialisers: its type's files, every line);
    Mono's per-image tables (mono_aot_*, info_*, *_offsets, blob, ...) = "AOT tables" (they grow with every method added); a BCL generic
    instance compiled into the image = "BCL instances"; a symbol of no type in the source = "unattributed".
  - other objects (the runtime's archive members, CoreLib's images): reported whole, by object; the caller names their owner.
"""
import argparse
import collections
import os
import re
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.dont_write_bytecode = True
import coderoom as cr  # noqa: E402

FOLD = [(re.compile(r"DisplayClass\d+_\d+"), "DisplayClassN"), (re.compile(r"b__\d+(_\d+)?"), "b__N"), (re.compile(r"d__\d+"), "d__N"),
        (re.compile(r"g__(\w+?)\|?\d+_\d+"), r"g__\1N"), (re.compile(r"\.(\d+)$"), ".N")]


def fold(s):
    for p, r in FOLD:
        s = p.sub(r, s)
    return s


def git(repo, *a):
    return subprocess.run(["git", "-C", repo] + list(a), capture_output=True, text=True, check=True).stdout


class Tracks:
    def __init__(self, repo, base, head):
        self.repo = repo
        self.order = []
        self.sets = []
        for line in git(repo, "log", "--first-parent", "--merges", "--reverse", "--format=%H %P|%s", f"{base}..{head}").splitlines():
            ids, subj = line.split("|", 1)
            parts = ids.split()
            m = re.match(r"Merge (\S+)", subj)
            name = (m[1] if m else parts[0][:7]).replace("k15-", "")
            self.order.append(name)
            self.sets.append(set(git(repo, "rev-list", f"{base}..{parts[2]}").split()))
        self.first = set(git(repo, "rev-list", "--first-parent", f"{base}..{head}").split())
        self.before = None
        self.base = base
        self.cache = {}

    def of(self, c):
        if c in self.cache:
            return self.cache[c]
        t = None
        for n, s in zip(self.order, self.sets):
            if c in s:
                t = n
                break
        if t is None:
            t = "integration" if c in self.first else "before"
        self.cache[c] = t
        return t


class Blame:
    def __init__(self, repo, head, tracks):
        self.repo, self.head, self.tr, self.files = repo, head, tracks, {}

    def lines(self, path):
        """[(track, text)] per line of path at head"""
        if path not in self.files:
            try:
                out = git(self.repo, "blame", "--line-porcelain", "-w", self.head, "--", path)
            except subprocess.CalledProcessError:
                self.files[path] = []
                return []
            res, cur = [], None
            for l in out.split("\n"):
                if re.match(r"^[0-9a-f]{40} \d+ \d+", l):
                    cur = l[:40]
                elif l.startswith("\t"):
                    res.append((self.tr.of(cur), l[1:]))
            self.files[path] = res
        return self.files[path]


def extent(lines, i):
    """the body of the definition starting at line i: to its matching brace, or an expression body's ';'"""
    depth, seen = 0, False
    for j in range(i, min(len(lines), i + 4000)):
        t = re.sub(r'"(\\.|[^"\\])*"|\'(\\.|[^\'\\])*\'|//.*$', "", lines[j][1])
        if not seen and "=>" in t and "{" not in t.split("=>")[0]:
            k = j
            while k < len(lines) and ";" not in lines[k][1]:
                k += 1
            return i, k
        for ch in t:
            if ch == "{":
                depth += 1
                seen = True
            elif ch == "}":
                depth -= 1
                if seen and depth == 0:
                    return i, j
        if not seen and t.rstrip().endswith(";"):
            return i, j
    return i, i


def split(lines, a, b):
    c = collections.Counter(tr for tr, t in lines[a:b + 1] if t.strip() and tr not in ("before",))
    return c


# ---- host.o ---------------------------------------------------------------------------------------------------------------------------
def host_funcs(r):
    """{function: [text, rodata, strings]} of obj/host.o from the link map (function sections)"""
    mp = cr.map_of(r["velf"])
    out = collections.defaultdict(lambda: [0, 0, 0])
    started, pend, hostpath = False, None, None
    for line in open(mp, encoding="utf-8", errors="replace"):
        if not started:
            started = line.startswith("Linker script and memory map")
            continue
        line = line.rstrip("\n")
        m = cr.MAP_IN.match(line)
        if m and not m[1].startswith("0x"):
            sec, addr, size, path = m[1], int(m[2], 16), int(m[3], 16), m[4]
            pend = None
        elif pend and (m2 := cr.MAP_CONT.match(line)):
            sec, addr, size, path = pend, int(m2[1], 16), int(m2[2], 16), m2[3]
            pend = None
        else:
            pend = line[1:] if re.match(r"^ \.\S+$", line) else None
            continue
        if not path.strip().endswith("/obj/host.o") or size == 0 or not (r["text_lo"] <= addr < r["text_end"]):
            continue
        hostpath = path.strip()
        if cr.STR_SEC.search(sec):
            continue   # string literals: the object's own (pre-merge) sizes below -- the map shows the merged pool under its first entry
        sm = re.match(r"^\.(text|rodata)\.(.+)$", sec)
        if not sm:
            out["(host.o " + sec + ")"][0 if sec.startswith(".text") else 1] += size
            continue
        out[sm[2]][0 if sm[1] == "text" else 1] += size
    if hostpath:
        rd = subprocess.run([cr.tool("readelf"), "-SW", hostpath], capture_output=True, text=True).stdout
        for m in re.finditer(r"^\s+\[\s*\d+\]\s+\.rodata\.(\S+?)\.str\d*\.\d+\s+\S+\s+[0-9a-f]+\s+[0-9a-f]+\s+([0-9a-f]+)\s", rd, re.M):
            out[m[1]][2] += int(m[2], 16)
    return out


def find_c_def(repo, head, name, cache={}):
    """(path, line index) of a C function / static's definition in the merged vita/ tree"""
    if "files" not in cache:
        cache["files"] = [p for p in git(repo, "ls-tree", "-r", "--name-only", head, "vita/").split()
                          if re.search(r"\.(c|h|inc)$", p) and "/vlx/" not in p and "/tests/" not in p]
        cache["text"] = {}
    base = name.split(".")[0]
    rx = re.compile(r"^(?!\s*(?:return|if|else|while|for|switch)\b)[A-Za-z_][\w \t\*]*\b" + re.escape(base) + r"\s*\([^;]*$")
    for p in cache["files"]:
        if p not in cache["text"]:
            cache["text"][p] = git(repo, "show", f"{head}:{p}").split("\n")
        for i, l in enumerate(cache["text"][p]):
            if base in l and rx.match(l):
                return p, i
    return None, None


# ---- managed images -------------------------------------------------------------------------------------------------------------------
def cs_index(repo, head, roots=("engine/",)):
    """{mangled type prefix: [(path, type)]}, {(path, type): {method: [line index]}} of the C# source at head"""
    files = [p for p in git(repo, "ls-tree", "-r", "--name-only", head, *roots).split() if p.endswith(".cs")]
    types = collections.defaultdict(list)
    methods = collections.defaultdict(lambda: collections.defaultdict(list))
    for p in files:
        src = git(repo, "show", f"{head}:{p}").split("\n")
        ns = ""
        stack = []   # (type name, brace depth at its opening)
        depth = 0
        for i, l in enumerate(src):
            t = re.sub(r'"(\\.|[^"\\])*"|//.*$', "", l)
            m = re.match(r"^\s*namespace\s+([\w.]+)", t)
            if m:
                ns = m[1]
            m = re.search(r"\b(?:class|struct|record|interface)\s+(\w+)", t)
            if m and not re.search(r"\bnew\s+\w*\s*(class|struct)\b|where\s+\w+\s*:\s*(class|struct)", t):
                full = "_".join([s for s, _ in stack] + [m[1]])
                stack.append((m[1], depth))
                key = (ns.replace(".", "_") + "_" + full) if ns else full
                types[key].append((p, full))
            elif stack:
                mm = re.match(r"^\s*(?:(?:public|private|internal|protected|static|unsafe|override|virtual|abstract|sealed|extern|new|async|readonly|"
                              r"partial|ref)\s+)*[\w<>\[\],.?*() ]+?\s+(\w+)\s*(?:<[^>()]*>)?\s*\(", t)
                if mm and mm[1] not in ("if", "while", "for", "foreach", "switch", "catch", "using", "return", "lock", "fixed", "nameof", "typeof",
                                         "sizeof", "default", "when"):
                    methods[(p, "_".join(s for s, _ in stack))][mm[1]].append(i)
                pm = re.match(r"^\s*(?:(?:public|private|internal|protected|static|override|virtual|abstract|sealed|new|readonly|unsafe)\s+)+"
                              r"[\w<>\[\],.?*]+\s+(\w+)\s*(\{|=>)", t)
                if pm:
                    for acc in ("get_", "set_"):
                        methods[(p, "_".join(s for s, _ in stack))][acc + pm[1]].append(i)
                cm = re.match(r"^\s*(?:(?:public|private|internal|protected|static)\s+)*(\w+)\s*\(", t)
                if cm and cm[1] == stack[-1][0]:
                    methods[(p, "_".join(s for s, _ in stack))]["ctor" if "static" not in t else "cctor"].append(i)
            depth += t.count("{") - t.count("}")
            while stack and depth <= stack[-1][1] and "}" in t:
                stack.pop()
    return types, methods


def sym_method(sym, asm_prefix, types):
    """(type key, method name) for a mangled AOT symbol, or None"""
    if not sym.startswith(asm_prefix):
        return None
    body = sym[len(asm_prefix):]
    best = None
    for k in types:
        if body.startswith(k + "_") and (best is None or len(k) > len(best)):
            best = k
    if not best:
        return None
    rest = body[len(best) + 1:]
    m = re.match(r"_c__DisplayClass\w*?__(\w+?)b__", rest) or re.match(r"_c__(\w+?)b__", rest) or re.match(r"_(\w+?)d__", rest) \
        or re.match(r"_?c__DisplayClass\w*?__(\w+?)g__", rest) or re.match(r"(\w+?)g__", rest)
    if m:
        return best, m[1].lstrip("_")
    if rest.startswith("_ctor"):
        return best, "ctor"
    if rest.startswith("_cctor"):
        return best, "cctor"
    return best, rest


def attribute_managed(sym, asm_prefix, types, methods, blame):
    sm = sym_method(sym, asm_prefix, types)
    if not sm:
        return None
    key, rest = sm
    c = collections.Counter()
    found = False
    for path, tname in types[key]:
        ms = methods.get((path, tname), {})
        cands = [m for m in ms if rest == m or rest.startswith(m + "_")]
        if not cands:
            continue
        mname = max(cands, key=len)
        lines = blame.lines(path)
        for i in ms[mname]:
            a, b = extent(lines, i)
            c += split(lines, a, b)
            found = True
    if found:
        return c if c else collections.Counter({"churn": 1})   # the method has no line of the kit's tracks: codegen / inlining / image moves
    # not found by name (a static constructor made of field initialisers, an accessor the index missed): the type's own files, every line
    for path, tname in types[key]:
        c += split(blame.lines(path), 0, len(blame.lines(path)) - 1)
    return c if c else collections.Counter({"churn": 1})


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base-commit", required=True)
    ap.add_argument("--head-commit", required=True)
    ap.add_argument("base")
    ap.add_argument("head")
    ap.add_argument("--tsv")
    ap.add_argument("--top", type=int, default=12)
    a = ap.parse_args()
    tr = Tracks(a.repo, a.base_commit, a.head_commit)
    bl = Blame(a.repo, a.head_commit, tr)
    b, h = cr.read(a.base), cr.read(a.head)
    bo, ho = cr.map_objects(b), cr.map_objects(h)
    total = collections.Counter()
    detail = collections.defaultdict(list)
    tsv = []

    def add(obj, sym, delta, counter):
        n = sum(counter.values())
        if not n:
            counter = collections.Counter({"churn": 1})
            n = 1
        for t, w in counter.items():
            share = delta * w / n
            total[t] += share
            detail[t].append((share, obj, sym))
        tsv.append(f"{obj}\t{sym}\t{delta}\t" + ",".join(f"{t}:{w}" for t, w in sorted(counter.items())))

    # host.o: per function
    hb, hh = host_funcs(b), host_funcs(h)
    for fn in sorted(set(hb) | set(hh)):
        d = sum(hh.get(fn, [0, 0, 0])) - sum(hb.get(fn, [0, 0, 0]))
        if not d:
            continue
        if fn.startswith("(") or fn not in hh:
            add("host.o", fn, d, collections.Counter({"churn": 1}))
            continue
        p, i = find_c_def(a.repo, a.head_commit, fn)
        if p is None:
            add("host.o", fn, d, collections.Counter({"churn": 1}))
            continue
        lines = bl.lines(p)
        s, e = extent(lines, i)
        add("host.o", fn, d, split(lines, s, e))
    # the managed images
    types, methods = cs_index(a.repo, a.head_commit)
    for o in sorted(set(bo) | set(ho)):
        if not o.startswith("aot/") or "CoreLib" in o or "Derived" in o:
            continue
        asm = re.sub(r"(-llvm\.o|\.dll\.o)$", "", os.path.basename(o))
        pref = asm.replace(".", "_") + "_"
        bp, hp = bo.get(o, [0, 0, None])[2], ho.get(o, [0, 0, None])[2]
        bs, hs = collections.Counter(), collections.Counter()
        for path, dst in ((bp, bs), (hp, hs)):
            if path and os.path.isfile(path):
                for s, z in cr.nm_sizes(path).items():
                    dst[fold(s)] += z
        for s in sorted(set(bs) | set(hs)):
            d = hs[s] - bs[s]
            if not d:
                continue
            if s.startswith("mono_aot_") or s in ("blob", "ex_info_offsets", "class_name_table", "method_addresses", "jit_code_start",
                                                  "jit_code_end") or s.startswith(".L") or s.startswith("info_") or s.endswith("_offsets") or s.endswith("_table") \
                    or re.fullmatch(r"\w+\.N|\w+_got|got|unbox_trampolines\w*", s):
                add(o, s, d, collections.Counter({"AOT tables": 1}))
                continue
            # the LLVM image names a method <assembly>_<namespace>_<type>_<method>...; the .dll.o (Mono's own code generator) <namespace>_<type>_...
            wm = re.match(r"^wrapper_[a-z_]+?_((?:Shepherd|System)_\w+)$", s)   # a managed-to-native / delegate wrapper: its method's type
            if wm:
                s2 = wm[1]
                c = attribute_managed(s2, pref, types, methods, bl) or attribute_managed(pref + s2, pref, types, methods, bl)
                add(o, s, d, c if c else collections.Counter({"unattributed": 1}))
                continue
            if s.startswith(pref + "System_") or s.startswith("System_"):
                add(o, s, d, collections.Counter({"BCL instances": 1}))   # a BCL generic instance compiled into this image (new code's or the lists')
                continue
            c = attribute_managed(s, pref, types, methods, bl) or attribute_managed(pref + s, pref, types, methods, bl)
            add(o, s, d, c if c else collections.Counter({"unattributed": 1}))
    print(f"{h['name']} vs {b['name']}: TEXT {h['text_end'] - b['text_end']:+,} B in all; split by track (DERIVED: by the tracks' source lines in each grown "
          f"symbol; host.o + the repo's own managed images; the runtime's objects and CoreLib's are by object in coderoom.py objects):")
    for t, v in sorted(total.items(), key=lambda x: -x[1]):
        top = sorted(detail[t], key=lambda x: -abs(x[0]))[:a.top]
        print(f"   {t:<14} {v:+10,.0f} B   e.g. " + "; ".join(f"{s[:70]} ({o.split('/')[-1]}) {d:+,.0f}" for d, o, s in top[:4]))
    if a.tsv:
        with open(a.tsv, "w") as f:
            f.write("object\tsymbol\tdelta\ttracks(lines)\n" + "\n".join(tsv) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
