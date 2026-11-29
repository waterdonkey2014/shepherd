#!/usr/bin/env python3
# Kit 15 studies: cut one window / scene group out of a device profile (prof.tsv, Diag/K7Prof.cs) into the replay's unit-time table:
#   key <tab> calls <tab> inclusive ms <tab> frames <tab> the longest call's ms   (+ a '#fixedsteps <steps a frame>' line from the 'fixed step' zone)
#       key = <script type>|<Update | LateUpdate | FixedUpdate | Start ...> or <state machine type>|coroutine
# usage: devweights.py <prof.tsv> <frames of the group, e.g. 221> [<scene name contains>] > weights.tsv
import sys, collections
prof, frames = sys.argv[1], sys.argv[2]; scene = sys.argv[3] if len(sys.argv) > 3 else ''
rows = collections.OrderedDict(); steps = 0.0
for l in open(prof, encoding='utf-8', errors='replace'):
    p = l.rstrip('\n').split('\t')
    if len(p) >= 7 and p[1] == frames and scene in p[0] and p[2] == 'zone' and p[3] == 'fixed step': steps = float(p[4]) / float(frames)
    if len(p) < 8 or p[1] != frames or scene not in p[0] or p[2] not in ('type', 'coro'): continue
    name = p[3].replace(' [+SkeletonUtility]', '').replace(' [coroutine]', '')
    if p[2] == 'coro': key = name + '|coroutine'
    else:
        i = name.rfind('.'); key = name[:i] + '|' + name[i + 1:]
    c, ms, mx = rows.get(key, (0.0, 0.0, 0.0)); rows[key] = (c + float(p[4]), ms + float(p[5]), max(mx, float(p[7])))
print('# device profile %s, the %s-frame group%s: key, calls, inclusive ms, frames' % (prof.split('/')[-1], frames, ' of ' + scene if scene else ''))
print('#fixedsteps %.4f' % steps)
for k, (c, ms, mx) in rows.items():
    if c > 0: print('%s\t%d\t%.3f\t%s\t%.3f' % (k, c, ms, frames, mx))
