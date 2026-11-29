#!/usr/bin/env python3
# kit 15 headers: split a K10 class census (k10-classes.tsv + k10-sizes.tsv of one VLX run) into what a 4-byte object header
# could save per kind of object. An ESTIMATE of the census's exact figure, which only a walk with SHEPHERD_K12_HDRCENSUS=1
# gives (k12_walkb.inc.c: every object's slot with 8- and 4-byte headers, and the sync words in use); this tool reads files only.
#
#   plain objects (fixed-size classes): DERIVED, exact in sgen's slots (slot(size) - slot(size - 4) per object; above 8000 B, the
#       large-object space, the arithmetic falls back to the aligned size). Fixed-size arrays get the same exact arithmetic.
#   strings and variable-size arrays: the census has no per-object sizes, so two ESTIMATES are printed:
#       upper  "half of them drop one 8-byte step" = 4 B each. An UPPER bound: on kit 12's walk (the only exact census on file) the
#              tool's total is 9,142 KiB against the exact 8,177 (+965 KiB) -- larger size classes and 8- / 16-byte elements save
#              less than 4 B.
#       k12    kit 12's exact rates (VLX glaudio-b1bwcen, its "K12 HDR census" line, after major #26): String -657 KiB over 192,079
#              = 3.50 B each (measured per class there); arrays the residual 8,177 - 6,342 (this tool's plain objects on the same
#              census) - 657 = 1,178 KiB over 535,165 = 2.25 B each (DERIVED there). On any other census these rates are carried
#              over: an ESTIMATE (the mix of string lengths and array element sizes changes with the build and the place).
#   The array rows assume array data moves to +12; with data kept at +16 (kit15-headers.md 2(c)) arrays save nothing.
#   8-byte primitive arrays (long / ulong / double) are listed apart and left out of both totals: their data must stay 8-aligned.
#   Other variable-size classes (none in kits 12 / 14.3's censuses) count 4 B each in both totals.
# MiB = KiB / 1024. The class table's slot sum is a sum of per-class KiB, not the HDR line's per-object total (kit 12: 166,737 vs
# 167,726 KiB; the difference is not explained here).
import csv, bisect, sys
d = sys.argv[1]
slots = {}
for r in csv.DictReader(open(d + '/k10-sizes.tsv'), delimiter='\t'):
    slots[int(r['size_aligned8'])] = int(r['slot'])
ks = sorted(slots)
def slot(sz):
    a = (sz + 7) & ~7
    if a in slots: return slots[a]
    i = bisect.bisect_left(ks, a)
    return slots[ks[i]] if i < len(ks) else a
K12_STR_B = 657 * 1024 / 192079                  # kit 12, String, exact (VLX)
K12_ARR_B = (8177 - 6342 - 657) * 1024 / 535165  # kit 12, arrays, residual of the exact total (DERIVED)
A8 = {'System.Int64[]', 'System.UInt64[]', 'System.Double[]'}
tot = {}
rows = list(csv.DictReader(open(d + '/k10-classes.tsv'), delimiter='\t'))
for r in rows:
    n = int(r['count']); mn = int(r['min_size']); mx = int(r['max_size']); name = r['class']
    k = ('array8' if name in A8 else 'array') if name.endswith(']') else 'string' if name == 'System.String' else 'object' if mn == mx else 'other-var'
    t = tot.setdefault(k, [0, 0, 0, 0]); t[0] += n; t[1] += int(r['slot_kib']); t[3] += int(r['true_kib'])
    t[2] += n * (slot(mn) - slot(mn - 4)) if mn == mx else n * 4
print('objects', sum(int(r['count']) for r in rows), 'slots KiB', sum(int(r['slot_kib']) for r in rows), '(per-class KiB sums)')
rate = {'string': K12_STR_B, 'array': K12_ARR_B}
est = {}
for k, (n, s, sv, tk) in sorted(tot.items()):
    e = sv / 1024 if k in ('object', 'other-var') else n * rate[k] / 1024 if k in rate else None
    est[k] = (sv / 1024, e)
    tail = ('  (exact, DERIVED)' if k == 'object' else '  (no kit 12 rate: 4 B each in both totals)' if k == 'other-var'
            else f'  k12-rate -{e:6.0f} KiB (ESTIMATE)' if e is not None else '  (not in the totals)')
    print(f'{k:10} count {n:9}  true {tk:8} KiB  slots {s:8} KiB  4-byte header: upper -{sv/1024:6.0f} KiB{tail}')
def g(keys, i):
    return sum(est[k][i] for k in keys if k in est and est[k][i] is not None)
for label, keys in (('array data kept at +16 (objects + strings)', ('object', 'string', 'other-var')),
                    ('array data at +12 (+ arrays)', ('object', 'string', 'other-var', 'array'))):
    lo = g(keys, 1); hi = g(keys, 0)
    print(f'gross, {label:42}: k12 rates -{lo:6.0f} KiB = -{lo/1024:.2f} MiB (ESTIMATE); upper -{hi:6.0f} KiB = -{hi/1024:.2f} MiB; '
          'the side table not subtracted')
