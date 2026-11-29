#!/usr/bin/env python3
"""k15_aotset.py -- SHEPHERD-VITA kit 15, track aot: "everything the walk touches precompiled" (vita/notes/kit15-aot.md).

The SHARED SET: the methods the walk's runs reached that one of the app's own AOT images could hold but its build left out (the runtime's
learning record, vita/notes/kit10-aot.md section 4.3: flag m = a method of an AOT image the build left out, g = a generic instance compiled
code asked for whose definition's image is AOT, h = the same with the definition's image interpreted). This tool reads the records (device
logs and vlx runs), keeps only the sessions of the builds it is told about, sorts every record into the shared set or "to the JIT /
interpreter" with the reason, and counts a later run's misses against the set (the device check: "close to 0 for the shared set").

The tool is generic; its INPUTS AND OUTPUTS name the owner's game methods: keep them owner-local, never in git (build.sh refuses a learned
list inside the repo). The list it feeds the build is k10_learn.py safe's output (v3) of `shared` -- build.sh refuses any other.

  k15_aotset.py sessions <out dir> <tag>=<file|dir> ...     every '# session' block of every aot-learn.tsv (aot-learn.prev.tsv too) into
                                                            its own file <out dir>/<tag>.<n>.<app>.<build>.tsv + index.tsv (app, build,
                                                            counts) -- a card's file carries older builds' sessions behind the newest
  k15_aotset.py merge <out.tsv> [--builds a,b] [--apps x,y] <session file> ...
                                                            one line per exact method (k10_learn.py merge's form: flag image token desc
                                                            name starts) over the sessions of the named builds / apps only
  k15_aotset.py classify <merged.tsv> <out prefix> --aot <image,...> [--area <image,...>] [--norva <image!token,...>]
                                                            -> <prefix>.shared.tsv: m / g records of the app's AOT images (the candidates
                                                               for k10_learn.py safe), area images and never-compiled entry points out
                                                            -> <prefix>.jit.tsv: every other record + its reason (reason TAB the record)
                                                               noimage = h: the definition's image has no AOT module in this app (the
                                                                 runtime's mono_aot_get_method returns NULL at its first test for an image
                                                                 with IL and no aot_module: no other image can hold it)
                                                               area = the image is an area's own game code (each area's code: the JIT on
                                                                 the JIT apps, the interpreter elsewhere)
                                                               norva = an entry point with no IL body the compiler takes (the engine's
                                                                 native-callable accessors: "Method has zero rva")
                                                               unnamed = a record no build can name ('?' in its description)
                                                               bclx = a g record of a BCL definition whose description names an engine /
                                                                 game type: compiled concretely it goes INTO the BCL image and puts that
                                                                 image in the BCL module's table (VLX c1j: the engine and 300 assemblies
                                                                 loaded with CoreLib, OOM) -- kept out; `tables` gates every build (build.sh, after the AOT GUID gate)
  k15_aotset.py rank <shared.tsv> <out.tsv> <weight>=<session file>...
                                                            the shared set ordered by evidence: device sessions first (weight), then
                                                            the number of sessions that reached it, then the record order; each line +
                                                            its score -- the tiers (head -n) a build can afford
  k15_aotset.py dropped <shared.tsv> <safe.tsv> <out.tsv>  the records safe dropped (they stay interpreted / JIT: "unsafe")
  k15_aotset.py name <out dir> --vb <vb dir>[,<vb dir>...] <session file> ...
                                                            the BUILT images' type tokens inside each record's description (Shepherd.Engine,
                                                            .Derived, .Assets, .Hooks: compiled from the source, so every build -- and every
                                                            app's switches -- moves them: the launcher's engine is not Play MT's) replaced by
                                                            the type's full name ('T<image>!=Ns.Type/Nested'), read from the session's own
                                                            build (its build id -> the vb dir whose out/build-info.txt names it); a record of
                                                            a built image's own method keeps its token (build.sh's remapname moves those by
                                                            name). Merge the named sessions: one method = one line whatever the build.
  k15_aotset.py rekey <in.tsv> <out.tsv> <image>=<dll> ...  the named form back to THIS build's tokens (build.sh runs it on every learned list
                                                            with a named description, after the engine is compiled); a name the dll lacks or
                                                            holds twice = the record dropped (it stays interpreted / JIT, as without the list)
  k15_aotset.py tables <out/aot-guids.txt> ...              the build gate: every BCL image's AOT image table names BCL images only; build.sh runs it on every build
                                                            (exit 1 and a FAIL line per image otherwise)
  k15_aotset.py misses <list.tsv> --aot <image,...> [--area ...] [--norva ...] [--known <dropped.tsv,...>] <aot-learn.tsv|session file> ...
                                                            per session: records, the shared-set misses (m / g of AOT images; area, norva
                                                            and bclx out), how many of those the list names (listed: the build should have
                                                            held them -- a fault), how many a known-out list names (safe's drops, a tier's
                                                            cut) and how many neither (new: the next round's -- the cascade, a new place)
"""
import sys, os, re, collections

def _sessions(path):
    cur = None; out = []
    for l in open(path, errors='replace'):
        if l.startswith('# session'):
            m = re.match(r'# session (\S+) build (\S+)', l)
            cur = {'app': m.group(1) if m else '?', 'build': m.group(2) if m else '?', 'head': l, 'recs': []}
            out.append(cur); continue
        if l.startswith('#') or not l.strip():
            continue
        p = l.rstrip('\n').split('\t')
        if len(p) >= 5 and p[0] in ('m', 'g', 'h'):
            if cur is None:
                cur = {'app': '?', 'build': '?', 'head': '# session ? build ? (no session line)\n', 'recs': []}; out.append(cur)
            cur['recs'].append(p[:5])
    return out

def _files(arg):
    if os.path.isdir(arg):
        r = []
        for root, ds, fs in os.walk(arg):
            for f in fs:
                if f.startswith('aot-learn') and f.endswith('.tsv'):
                    r.append(os.path.join(root, f))
        return sorted(r)
    return [arg]

def sessions(outdir, args):
    os.makedirs(outdir, exist_ok=True)
    idx = open(os.path.join(outdir, 'index.tsv'), 'a')
    for a in args:
        tag, src = a.split('=', 1)
        for f in _files(src):
            for n, s in enumerate(_sessions(f)):
                c = collections.Counter(r[0] for r in s['recs'])
                name = '%s.%d.%s.%s.tsv' % (tag, n, s['app'], s['build'])
                with open(os.path.join(outdir, name), 'w') as o:
                    o.write('# k15_aotset.py sessions: %s session %d of %s\n' % (tag, n, f))
                    o.write(s['head'])
                    for r in s['recs']:
                        o.write('\t'.join(r) + '\n')
                idx.write('%s\t%s\t%s\tm=%d g=%d h=%d\t%s\n' % (name, s['app'], s['build'], c['m'], c['g'], c['h'], f))
                print('%s: %s %s m %d g %d h %d' % (name, s['app'], s['build'], c['m'], c['g'], c['h']))

def _opts(argv, names):
    o = {}; rest = []; i = 0
    while i < len(argv):
        if argv[i] in names:
            o[argv[i]] = argv[i + 1]; i += 2
        else:
            rest.append(argv[i]); i += 1
    return o, rest

def merge(out, argv):
    o, files = _opts(argv, ('--builds', '--apps'))
    builds = set(x for x in o.get('--builds', '').split(',') if x); apps = set(x for x in o.get('--apps', '').split(',') if x)
    seen = collections.OrderedDict(); starts = collections.Counter(); used = 0
    for f in files:
        for s in _sessions(f):
            if (builds and s['build'] not in builds) or (apps and s['app'] not in apps):
                continue
            used += 1; ss = set()
            for r in s['recs']:
                seen.setdefault(r[3], r); ss.add(r[3])
            for d in ss:
                starts[d] += 1
    with open(out, 'w') as w:
        w.write('# k15_aotset.py merge: %d methods from %d session(s) (builds %s, apps %s) -- flag image token desc name starts (owner-local)\n'
                % (len(seen), used, ','.join(sorted(builds)) or 'any', ','.join(sorted(apps)) or 'any'))
        for d, r in seen.items():
            w.write('\t'.join(r + [str(starts[d])]) + '\n')
    c = collections.Counter(r[0] for r in seen.values())
    print('%d methods (m %d, g %d, h %d) from %d session(s) -> %s' % (len(seen), c['m'], c['g'], c['h'], used, out))

def _recs(path):
    for l in open(path, errors='replace'):
        if l.startswith('#') or not l.strip():
            continue
        p = l.rstrip('\n').split('\t')
        if len(p) >= 5 and p[0] in ('m', 'g', 'h'):
            yield p

def _sets(o):
    aot = set(x for x in o.get('--aot', '').split(',') if x)
    area = set(x for x in o.get('--area', '').split(',') if x)
    norva = set(x.lower() for x in o.get('--norva', '').split(',') if x)
    if not aot:
        sys.exit('--aot <image,...> is required (the app\'s AOT images: its build\'s out/aot-sizes.txt)')
    return aot, area, norva

def _bcl(image):
    """the runtime's own class libraries (the linux-arm BCL): System.*, Microsoft.*, mscorlib, netstandard"""
    return image.startswith('System.') or image.startswith('Microsoft.') or image in ('mscorlib', 'netstandard', 'System')

_IMG = re.compile(r'[TG]([A-Za-z0-9_.\-]+)!')

def _why(p, aot, area, norva):
    if '?' in p[3]:
        return 'unnamed'
    if (p[1] + '!' + p[2]).lower() in norva:
        return 'norva'
    if p[1] in area:
        return 'area'
    if p[0] == 'h' or p[1] not in aot:
        return 'noimage'
    # (VLX c1j, kit 15 aot) a learned instance of a BCL definition over a type of the engine / the game compiles INTO the BCL image when the
    # instance is concrete (a value type argument): System.Private.CoreLib's AOT image table then names Shepherd.Engine, CoreLib's module
    # loads the engine and its references with it (300 assemblies, 130 MiB of IL in newlib, the icall registry's auto-props 0, OOM at
    # f1150). Kept out (conservative: reference-type arguments too) -- the build gate `tables` checks every BCL image's table.
    if p[0] == 'g' and _bcl(p[1]):
        h, sep, rest = p[3].partition('|')
        if any(not _bcl(m.group(1)) for m in _IMG.finditer(rest)):
            return 'bclx'
    return None

def classify(inp, prefix, argv):
    o, _ = _opts(argv, ('--aot', '--area', '--norva'))
    aot, area, norva = _sets(o)
    sh = open(prefix + '.shared.tsv', 'w'); jt = open(prefix + '.jit.tsv', 'w')
    sh.write('# k15_aotset.py classify of %s: the shared set (m / g of the AOT images %s; area %s out) -- the input of k10_learn.py safe\n'
             % (os.path.basename(inp), ','.join(sorted(aot)), ','.join(sorted(area)) or 'none'))
    jt.write('# k15_aotset.py classify of %s: what goes to the JIT / interpreter -- reason TAB flag image token desc name starts\n' % os.path.basename(inp))
    cs = collections.Counter(); cj = collections.Counter(); ci = collections.Counter()
    for p in _recs(inp):
        w = _why(p, aot, area, norva)
        if w is None:
            sh.write('\t'.join(p) + '\n'); cs[p[0]] += 1
        else:
            jt.write(w + '\t' + '\t'.join(p) + '\n'); cj[w] += 1; ci[(w, p[1])] += 1
    sh.close(); jt.close()
    print('shared %d (%s) -> %s.shared.tsv; to the JIT / interpreter %d (%s) -> %s.jit.tsv' % (
        sum(cs.values()), ', '.join('%s %d' % kv for kv in sorted(cs.items())), prefix,
        sum(cj.values()), ', '.join('%s %d' % kv for kv in sorted(cj.items())), prefix))
    for (w, i), n in sorted(ci.items(), key=lambda kv: (kv[0][0], -kv[1])):
        print('  %-8s %-40s %d' % (w, i, n))

def rank(inp, out, args):
    w = collections.Counter(); n = collections.Counter()
    for a in args:
        wt, f = a.split('=', 1); wt = int(wt)
        for s in _sessions(f):
            for d in set(r[3] for r in s['recs']):
                w[d] += wt; n[d] += 1
    rows = list(_recs(inp))
    order = sorted(range(len(rows)), key=lambda i: (-w[rows[i][3]], -n[rows[i][3]], i))
    with open(out, 'w') as o:
        for l in open(inp):
            if l.startswith('#'):
                o.write(l.rstrip('\n') + ' -- k15_aotset.py rank: ordered by evidence (score = the weighted sessions that reached it)\n')
        for i in order:
            o.write('\t'.join(rows[i]) + '\n')
    print('%d records ranked -> %s (score > 0: %d)' % (len(rows), out, sum(1 for r in rows if w[r[3]] > 0)))

def dropped(shared, safe, out):
    kept = set(p[3] for p in _recs(safe))
    k = 0
    with open(out, 'w') as o:
        o.write('# k15_aotset.py dropped: the shared-set records k10_learn.py safe dropped (they stay interpreted / JIT: compiled ARM code is not exact there)\n')
        for p in _recs(shared):
            if p[3] not in kept:
                o.write('unsafe\t' + '\t'.join(p) + '\n'); k += 1
    print('%d dropped by safe -> %s' % (k, out))

def misses(lst, argv):
    o, files = _opts(argv, ('--aot', '--area', '--norva', '--known'))
    aot, area, norva = _sets(o)
    listed = set(p[3] for p in _recs(lst))
    known = set()
    for k in [x for x in o.get('--known', '').split(',') if x]:
        for l in open(k, errors='replace'):
            if l.startswith('#') or not l.strip():
                continue
            p = l.rstrip('\n').split('\t')
            if len(p) >= 5 and p[0] in ('m', 'g', 'h'): known.add(p[3])
            elif len(p) >= 6 and p[1] in ('m', 'g', 'h'): known.add(p[4])   # (a dropped / to-the-JIT list: reason first)
    print('list %s: %d records%s' % (lst, len(listed), '; known out (safe / room): %d' % len(known) if known else ''))
    for a in files:
        for f in _files(a):
            for s in _sessions(f):
                sh = [r for r in s['recs'] if _why(r, aot, area, norva) is None]
                li = [r for r in sh if r[3] in listed]
                kn = [r for r in sh if r[3] not in listed and r[3] in known]
                c = collections.Counter(r[1] for r in sh if r[3] not in listed and r[3] not in known)
                print('%s [%s %s]: records %d, shared-set misses %d (listed %d, known out %d, new %d: %s)' % (
                    f, s['app'], s['build'], len(s['recs']), len(sh), len(li), len(kn), len(sh) - len(li) - len(kn),
                    ', '.join('%s %d' % kv for kv in c.most_common(6)) or '-'))

# ---- the built images' type tokens <-> names (the description's T / G items) ----
BUILT = ('Shepherd.Engine', 'Shepherd.Engine.Derived', 'Shepherd.Assets', 'Shepherd.Hooks')
_ITEM = re.compile(r'([TG])(Shepherd\.Engine\.Derived|Shepherd\.Engine|Shepherd\.Assets|Shepherd\.Hooks)!(=[^<>,|]+|[0-9a-f]{8})')

def _esc(n):
    """a type name inside a description: <, >, ',' and | are its syntax (compiler-generated names carry '<>')"""
    return n.replace('%', '%25').replace('<', '%3C').replace('>', '%3E').replace(',', '%2C').replace('|', '%7C')

def _unesc(n):
    return n.replace('%3C', '<').replace('%3E', '>').replace('%2C', ',').replace('%7C', '|').replace('%25', '%')

def _typedefs(dll):
    """({typedef token: full name}, {full name: token or None when twice}) of one DLL; nested = Enclosing/Name"""
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import k10_ilz as k
    data = open(dll, 'rb').read(); img = k.Image(data)
    def s(si):
        so = img.streams['#Strings'][0] + si
        return data[so:data.index(b'\0', so)].decode('utf-8', 'replace')
    enc = {}
    for r in range(img.row_count.get(0x29, 0)):
        enc[img.read_col(0x29, r, 0) - 1] = img.read_col(0x29, r, 1) - 1
    memo = {}
    def full(r, d=0):
        if r in memo: return memo[r]
        n = s(img.read_col(0x02, r, 1))
        if r in enc and d < 16: v = full(enc[r], d + 1) + '/' + n
        else:
            ns = s(img.read_col(0x02, r, 2)); v = (ns + '.' if ns else '') + n
        memo[r] = v; return v
    byt = {}; byn = {}
    for r in range(img.row_count.get(0x02, 0)):
        t = 0x02000000 | (r + 1); f = full(r); byt[t] = f
        byn[f] = None if f in byn else t
    return byt, byn

def _builds(vbs):
    m = {}
    for vb in vbs:
        for d in sorted(os.listdir(vb)):
            bi = os.path.join(vb, d, 'out', 'build-info.txt')
            if os.path.exists(bi):
                l = open(bi).readline().split()
                if len(l) >= 2 and l[0] == 'build':
                    m[l[1]] = os.path.join(vb, d, 'work')
    return m

def _dlls(work):
    return {'Shepherd.Engine': os.path.join(work, 'engine', 'Shepherd.Engine.dll'), 'Shepherd.Assets': os.path.join(work, 'engine', 'Shepherd.Assets.dll'),
            'Shepherd.Hooks': os.path.join(work, 'engine', 'Shepherd.Hooks.dll'), 'Shepherd.Engine.Derived': os.path.join(work, 'derived', 'Shepherd.Engine.Derived.dll')}

def name(outdir, argv):
    o, files = _opts(argv, ('--vb',))
    bm = _builds([x for x in o.get('--vb', '').split(',') if x])
    os.makedirs(outdir, exist_ok=True); cache = {}
    for f in files:
        ss = _sessions(f)
        if len(ss) != 1:
            sys.exit('%s: %d sessions (name one session file at a time: k15_aotset.py sessions)' % (f, len(ss)))
        s = ss[0]; work = bm.get(s['build']); n = k = bad = 0
        def sub(mo):
            nonlocal k, bad
            tag, im, tok = mo.group(1), mo.group(2), mo.group(3)
            if tok.startswith('='): return mo.group(0)
            if work is None: bad += 1; return tag + im + '!?'
            key = (work, im)
            if key not in cache:
                p = _dlls(work)[im]; cache[key] = _typedefs(p)[0] if os.path.exists(p) else {}
            nm = cache[key].get(int(tok, 16))
            if nm is None: bad += 1; return tag + im + '!?'
            k += 1; return tag + im + '!=' + _esc(nm)
        out = os.path.join(outdir, os.path.basename(f))
        with open(out, 'w') as w:
            w.write('# k15_aotset.py name: %s -- the built images\' type tokens named from %s\n' % (os.path.basename(f), work or 'NO BUILD FOUND'))
            w.write(s['head'])
            for r in s['recs']:
                d = r[3]; head, sep, rest = d.partition('|')
                if sep: d = head + '|' + _ITEM.sub(sub, rest)
                n += 1; w.write('\t'.join(r[:3] + [d] + r[4:]) + '\n')
        print('%s: %d records, %d built-image types named%s (build %s -> %s)' % (out, n, k, ', %d NOT NAMEABLE (\'?\')' % bad if bad else '', s['build'], work))

def rekey(inp, out, args):
    tabs = {}
    for a in args:
        im, dll = a.split('=', 1)
        tabs[im] = _typedefs(dll)[1]
    n = k = drop = 0; why = collections.Counter()
    with open(out, 'w') as w:
        for l in open(inp, errors='replace'):
            if l.startswith('#') or not l.strip():
                w.write(l); continue
            p = l.rstrip('\n').split('\t')
            if len(p) < 5 or '!=' not in p[3]:
                w.write(l); continue
            n += 1; miss = []
            def sub(mo):
                tag, im, tok = mo.group(1), mo.group(2), mo.group(3)
                if not tok.startswith('='): return mo.group(0)
                t = tabs.get(im, {}).get(_unesc(tok[1:]))
                if t is None: miss.append(im + '!' + tok); return mo.group(0)
                return '%s%s!%08x' % (tag, im, t)
            head, sep, rest = p[3].partition('|')
            d = head + sep + _ITEM.sub(sub, rest)
            if miss or '!=' in d:
                drop += 1; why['no such type (or twice) in this build' if miss else 'a named item outside the type arguments'] += 1; continue
            k += 1; w.write('\t'.join(p[:3] + [d] + p[4:]) + '\n')
    print('k15 rekey %s: %d named records -> %d at this build\'s tokens, %d dropped (%s)' % (os.path.basename(inp), n, k, drop, ', '.join('%s %d' % kv for kv in why.items()) or '-'))

def tables(paths):
    """the build gate: every BCL image's AOT image table (out/aot-guids.txt) names BCL images only. Never vacuous: a file with no
    System.Private.CoreLib table line (empty, cut short, a changed check_aot_guids format) FAILS -- nothing was checked"""
    bad = 0; seen = 0
    for pth in paths:
        n = 0; core = False
        for l in open(pth, errors='replace'):
            m = re.match(r'^(\S+): self .*\| image_table (\d+): (.*)$', l.rstrip('\n'))
            if not m or not _bcl(m.group(1)):
                continue
            names = [x.split(':')[0].replace(' (owner)', '').strip() for x in m.group(3).split(', ') if x.strip()]
            if len(names) != int(m.group(2)):
                bad += 1; print('FAIL %s: %s\'s image table says %s entries, the line lists %d (format changed? nothing checked there)' % (pth, m.group(1), m.group(2), len(names)))
                continue
            n += 1; core = core or m.group(1) == 'System.Private.CoreLib'
            off = [x for x in names if not _bcl(x)]
            if off:
                bad += 1; print('FAIL %s: %s\'s AOT image table names %s (a learned instance over their types: the BCL module would load them with it)' % (pth, m.group(1), ', '.join(off)))
        if not core:
            bad += 1; print('FAIL %s: no System.Private.CoreLib image table line (%d BCL table line(s) read): nothing checked' % (pth, n))
        seen += n
    print('k15 tables: %d BCL image table(s) checked, %d naming a non-BCL image or unreadable%s' % (seen, bad, ' -- FAIL' if bad else ' -- PASS'))
    return 1 if bad else 0

def main(a):
    if len(a) < 2:
        sys.exit(__doc__)
    c = a[1]
    if c == 'sessions' and len(a) >= 4: sessions(a[2], a[3:])
    elif c == 'name' and len(a) >= 4: name(a[2], a[3:])
    elif c == 'rekey' and len(a) >= 5: rekey(a[2], a[3], a[4:])
    elif c == 'merge' and len(a) >= 4: merge(a[2], a[3:])
    elif c == 'classify' and len(a) >= 4: classify(a[2], a[3], a[4:])
    elif c == 'rank' and len(a) >= 5: rank(a[2], a[3], a[4:])
    elif c == 'dropped' and len(a) == 5: dropped(a[2], a[3], a[4])
    elif c == 'misses' and len(a) >= 4: misses(a[2], a[3:])
    elif c == 'tables' and len(a) >= 3: sys.exit(tables(a[2:]))
    else: sys.exit(__doc__)

if __name__ == '__main__':
    main(sys.argv)
