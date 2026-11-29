#!/usr/bin/env python3
# kit 15 aot (vita/notes/kit15-aot.md section 5): order a shared-set list (k10_learn.py safe v3 output) by VALUE PER BYTE for the apps with little room:
#   value = the AOT -> interpreter entries the reference count walk saw for the method (interp-entries.tsv of a JIT=0 count run, the name
#           matched as 'Ns.Type:Method' over every overload), + 1 per recorded session (evidence) so a method no count run reached still ranks;
#   bytes = the method's code in the full-list build (the new symbols of its image's -llvm.o, matched by Mono's symbol prefix), the image's
#           average for a record nothing matched.
# usage: k15_tier.py <list.tsv> <interp-entries.tsv> <newsym.txt> <out.tsv> [budget bytes]
#   -> <out.tsv>: the list ordered (the header kept first: build.sh checks it), each record's value / bytes on stderr; with a budget, only the
#      head whose estimated bytes fit it.
import sys, re, collections
lst, ent, syms, out = sys.argv[1:5]; budget = int(sys.argv[5]) if len(sys.argv) > 5 else None
def recs(p):
    for l in open(p):
        if l.startswith('#') or not l.strip(): continue
        yield l.rstrip('\n').split('\t')
hdr = [l for l in open(lst) if l.startswith('#')]
R = list(recs(lst))
cnt = collections.Counter()
for l in open(ent, errors='replace'):
    p = l.rstrip('\n').split('\t')
    if len(p) < 3 or not p[0].isdigit(): continue
    nm = p[2].split(' (')[0]            # 'Ns.Type:Method (sig)' -> 'Ns.Type:Method'
    cnt[nm] += int(p[0])
ALIAS = {'System.String': 'string', 'System.Object': 'object', 'System.Int32': 'int', 'System.Int64': 'long', 'System.UInt32': 'uint', 'System.UInt64': 'ulong',
         'System.Int16': 'int16', 'System.UInt16': 'uint16', 'System.Byte': 'byte', 'System.SByte': 'sbyte', 'System.Char': 'char', 'System.Boolean': 'bool',
         'System.Double': 'double', 'System.Single': 'single'}
S = [(l.split()[0], int(l.split()[1], 16)) for l in open(syms) if l.strip()]
def pref(img, name):
    t, m = name.rsplit(':', 1); t = ALIAS.get(t, t)
    head = {'System.Private.CoreLib': 'corlib', 'System.Linq': 'System_Linq'}.get(img, img.replace('.', '_'))
    return (head + '_' + t + '_' + m).replace('.', '_').replace('/', '_').replace('<', '_').replace('>', '_').replace(',', '_').replace('`', '_')
used = set(); size = {}
for q in R:
    p = pref(q[1], q[4]); tot = 0
    for s, v in S:
        if s not in used and (s == p or s.startswith(p + '_')):
            used.add(s); tot += v
    size[q[3]] = tot
matched = [size[q[3]] for q in R if size[q[3]] > 0]
avg = (sum(v for s, v in S) / max(1, len(R)))   # every new symbol's bytes spread over the records (tables + closures included)
def val(q):
    return cnt.get(q[4], 0) + (int(q[5]) if len(q) > 5 and q[5].isdigit() else 1)
order = sorted(R, key=lambda q: (-(val(q) / max(size[q[3]] or avg, 16)), -val(q)))
tot = 0; kept = []
for q in order:
    b = size[q[3]] or avg
    if budget is not None and tot + b > budget: continue
    tot += b; kept.append(q)
    print('%8d entries %6d B  %s %s %s' % (cnt.get(q[4], 0), b, q[0], q[1], q[4][:90]), file=sys.stderr)
with open(out, 'w') as o:
    o.writelines(hdr); o.write('# kit 15 aot tier.py: ordered by AOT -> interpreter entries per byte%s; %d of %d records, ~%d B of method code (estimate)\n' % (
        ' within %d B' % budget if budget else '', len(kept), len(R), tot))
    for q in kept: o.write('\t'.join(q) + '\n')
print('%s: %d of %d records, ~%d B of method code (matched %d records; %d new symbols, %d B in all); entries covered %d of %d' % (
    out, len(kept), len(R), tot, len(matched), len(S), sum(v for s, v in S), sum(cnt.get(q[4], 0) for q in kept), sum(cnt.get(q[4], 0) for q in R)))
