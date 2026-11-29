#!/usr/bin/env python3
"""kit 15 tools: checks one Mac proof run of the sampling profiler (vita/tests/sprof/run.sh) -- the samples in <dir>/sprof.tsv against the
workload's own times (<dir>/expected.txt, K15T.cs): SpinA's and SpinB's SELF share, Middle's INCLUSIVE share (= SpinB's: it only calls it),
Main's inclusive share (~ everything the test ran), the native spin as class N (native running) and the native wait as class W (native
waiting). Each within +-TOL percentage points. Prints one line per check and a verdict; exit 0 = all pass.
Mode "fail" (review): the run ended through the host's FAIL END path from GC-unsafe code (k15t_fail_now) -- checks that the sampler's END lines
were printed (no WARN), that the sampled thread served the sampler's ask itself, that the thread was RUNNING at the hook, and that sprof.tsv's
last segment is the FAIL END's.
usage: check.py <dir> <mode> [tol]"""
import sys, os, collections, re
d, mode = sys.argv[1], sys.argv[2]; tol = float(sys.argv[3]) if len(sys.argv) > 3 else 3.0
if mode.startswith('fail'):
    log = open(os.path.join(d, 'k15t.log'), errors='replace').read()
    segs = [l.split('\t') for l in open(os.path.join(d, 'sprof.tsv')) if l.startswith('s\t')]
    m = re.search(r'state at the hook (-?\d+), after (\d+) ms without a poll (-?\d+)', log)
    srv = re.search(r'served (\d+) stop\(s\) itself', log)
    checks = [('END lines printed', 'K15 SPROF (FAIL END): ' in log and 'K15 SPROF (FAIL END) top self' in log),
              ('no WARN', 'WARN K15 SPROF' not in log),
              ('the thread RUNNING (GC-unsafe) at the hook', bool(m) and m.group(1) == '2'),
              ('the sampled thread served the ask itself', bool(srv) and int(srv.group(1)) >= 1),
              ("sprof.tsv's last segment is the FAIL END's", bool(segs) and segs[-1][13].strip() == 'fail'),
              ('the process exited through the test (exit 3)', 'K15T FAIL END test: exit 3' in log)]
    ok = all(c for _, c in checks)
    print(f'{mode}: ' + (m.group(0) if m else 'no state line') + (f'; served {srv.group(1)}' if srv else ''))
    for label, c in checks: print(f'  {"PASS" if c else "FAIL"} {label}')
    for l in log.splitlines():
        if 'K15 SPROF (FAIL END)' in l or 'WARN K15 SPROF' in l: print('  | ' + l[:400])
    print(f'{mode}: {"PASS" if ok else "FAIL"}')
    sys.exit(0 if ok else 1)
exp = dict(l.split() for l in open(os.path.join(d, 'expected.txt')) if l.strip())
names, self_, incl, cls = {}, collections.Counter(), collections.Counter(), collections.Counter()
for l in open(os.path.join(d, 'sprof.tsv')):
    p = l.rstrip('\n').split('\t')
    if p[0] == 'n': names[(p[1], p[2])] = p[4]
    elif p[0] == 'm': self_[(p[2], p[3])] += int(p[4]); incl[(p[2], p[3])] += int(p[5])
    elif p[0] == 's':
        for c, v in zip('MNWGX', p[7:12]): cls[c] += int(v)
total = sum(cls.values())
if not total: sys.exit(f'{mode}: FAIL no samples')
def by(name_part, table):
    keys = [k for k in table if name_part in names.get(k, '')]
    return sum(table[k] for k in keys) * 100.0 / total, [names[k] for k in keys]
checks = []
for label, part, table, want in (('SpinA self', 'K15T:SpinA', self_, float(exp['A'])), ('SpinB self', 'K15T:SpinB', self_, float(exp['B'])),
                                 ('Middle inclusive', 'K15T:Middle', incl, float(exp['B']))):
    got, who = by(part, table)
    checks.append((label, got, want * 100, who))
checks.append(('native running (class N)', cls['N'] * 100.0 / total, float(exp['NS']) * 100, ['N']))
checks.append(('native waiting (class W)', cls['W'] * 100.0 / total, float(exp['NW']) * 100, ['W']))
main_incl, who = by('K15T:Main', incl)
ok = True
print(f'{mode}: {total} samples over {float(exp["total_s"]):.1f} s ({exp["rounds"]} rounds); classes ' +
      ' '.join(f'{c} {cls[c] * 100.0 / total:.1f}%' for c in 'MNWGX'))
info = mode.startswith('nt')   # (the no-transition demonstration: its shares are INFO -- it moves the other parts' samples on purpose)
for label, got, want, who in checks:
    good = abs(got - want) <= tol
    ok &= good
    tag = ("info, within tol" if good else "info, OUTSIDE tol") if info else ("PASS" if good else "FAIL")
    print(f'  {tag} {label}: sampled {got:.1f}%, measured {want:.1f}% (diff {got - want:+.1f} pp; tol {tol})  [{", ".join(sorted(set(who)))[:120]}]')
good = main_incl >= 100.0 - (cls['G'] + cls['X']) * 100.0 / total - tol
ok &= good
print(f'  {("info" if info else "PASS" if good else "FAIL")} Main inclusive: {main_incl:.1f}% of every sample (the test ran only inside Main)')
# the known bias (never a pass / fail): a loop-free interpreted method's time is sampled at the next poll -- its caller's back-edge
if 'ST' in exp:
    st_self, _ = by('K15T:Straight(', self_) if any('K15T:Straight(' in v for v in names.values()) else by('K15T:Straight', self_)
    st_self = sum(self_[k] for k in self_ if names.get(k, '').endswith('K15T:Straight')) * 100.0 / total
    loop_self = sum(self_[k] for k in self_ if names.get(k, '').endswith('K15T:StraightLoop')) * 100.0 / total
    st_incl = sum(incl[k] for k in incl if names.get(k, '').endswith('K15T:Straight')) * 100.0 / total
    print(f'  INFO the safepoint bias ({mode}): the loop-free Straight ran {float(exp["ST"]) * 100:.1f}% of the time (with its calling loop); sampled: '
          f'Straight self {st_self:.1f}% / inclusive {st_incl:.1f}%, its caller StraightLoop self {loop_self:.1f}%')
# (review) native C called WITHOUT a GC transition (never a pass / fail): the thread stays RUNNING inside it, so the stop waits for the poll after
# it returns -- class M, never N / W; where its time lands is printed (the call's wrapper, or the caller's next poll)
if 'NT' in exp:
    nt_wr = sum(self_[k] for k in self_ if 'k15t_native_spin_nt' in names.get(k, '')) * 100.0 / total
    print(f'  INFO native C without a GC transition ({mode}; the thread\'s state inside it {exp.get("NT_STATE", "?")}, 2 = RUNNING): ran '
          f'{float(exp["NT"]) * 100:.1f}% of the time; sampled as class M (never N / W) -- self on its managed-to-native wrapper {nt_wr:.1f}%, '
          f'the rest on the next poll (the caller Main self {sum(self_[k] for k in self_ if names.get(k, "").endswith("K15T:Main")) * 100.0 / total:.1f}%)')
top = sorted(self_.items(), key=lambda kv: -kv[1])[:6]
print('  top self: ' + '; '.join(f'{names.get(k, k[0])} {v * 100.0 / total:.1f}%' for k, v in top))
if mode.startswith('nt'):   # (the no-transition demonstration: INFO only -- the checks above show what it does to the other parts' shares)
    print(f'{mode}: INFO (not a pass / fail: the native C without a GC transition moves the other parts\' samples to its next poll)')
    sys.exit(0)
print(f'{mode}: {"PASS" if ok else "FAIL"}')
sys.exit(0 if ok else 1)
