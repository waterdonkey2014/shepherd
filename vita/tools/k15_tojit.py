# kit 15 aot (vita/notes/kit15-aot.md section 8): the human-readable list of what the walk touched that does NOT go into the precompiled shared set (owner-local: names the game's methods)
# usage: k15_tojit.py <class name> <jit.tsv> <dropped.tsv> <full list> <tier list or -> <out.txt>
import sys, collections
cls, jit, drop, full, tier, out = sys.argv[1:7]
def rows(p, reason_first):
    for l in open(p):
        if l.startswith('#') or not l.strip(): continue
        q = l.rstrip('\n').split('\t')
        yield (q[0], q[1:]) if reason_first else ('', q)
R = {'area': "game code: each area's own -- the JIT on Play MT / the MT launcher / the JIT app, interpreted elsewhere; leaves with JIT eviction",
     'noimage': "h: a generic instance of a definition whose image has no AOT module in this app: mono_aot_get_method returns NULL at its first test for such an image, so no other image can hold it -> the JIT (interpreted on the apps without one)",
     'norva': "the engine's four native-callable accessors (no IL body the compiler takes); never entered from AOT code",
     'unnamed': "a record no build can name",
     'bclx': "a generic instance of a BCL definition over an engine / game type: compiled concretely it lands IN the BCL image and puts that image in the BCL module's table (VLX c1j: the engine + 300 assemblies loaded with CoreLib, OOM) -> stays interpreted / JIT",
     'unsafe': "k10_learn.py safe v3: its IL (or an inlinable callee's) loads / stores a float, 64-bit value or struct through an unmanaged address, or calls what the scan cannot resolve: compiled ARM code would fault where the interpreter does not -> stays interpreted / JIT",
     'room': "precompilable, but past this app class's room (the tier's cut: section 4-5 of vita/notes/kit15-aot.md) -> the JIT on the JIT apps, interpreted elsewhere; in if the merged build has the room"}
by = collections.defaultdict(list)
for r, q in rows(jit, True): by[r].append(q)
for r, q in rows(drop, True): by['unsafe'].append(q)
if tier != '-':
    t = set(q[3] for _, q in rows(tier, False))
    for _, q in rows(full, False):
        if q[3] not in t: by['room'].append(q)
with open(out, 'w') as o:
    o.write('# kit 15 aot (OWNER-LOCAL: names the game\'s methods) -- %s: what the walk touched and did NOT go into the precompiled shared set, and why.\n# reason, then flag / image / method / sessions that reached it\n' % cls)
    for r in ('room', 'noimage', 'area', 'unsafe', 'bclx', 'norva', 'unnamed'):
        L = by.get(r, [])
        if not L: continue
        c = collections.Counter(x[1] for x in L)
        o.write('\n== %s: %d records -- %s\n   by image: %s\n' % (r, len(L), R[r], ', '.join('%s %d' % kv for kv in c.most_common())))
        for x in sorted(L, key=lambda x: (x[1], x[4])):
            o.write('   %s %-28s %-100s %s\n' % (x[0], x[1], x[4][:100], x[5] if len(x) > 5 else ''))
print(out, {k: len(v) for k, v in by.items()})
