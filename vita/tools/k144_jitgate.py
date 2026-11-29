#!/usr/bin/env python3
"""k144_jitgate.py -- kit 14.4, track jit (vita/notes/kit14-4-jit.md): the GO / NO-GO test for shipping the JIT in a play app, and the
memory gate of the learned-AOT list (row (b)) on the game-AOT apps.

It reads finished vlx runs (their out folders: the host log play*.txt, <run>.console, glrec.txt, stream-hash.txt, phys-hash.txt) and says GO
only when every gate holds. It runs nothing itself; <work>/scripts of a kit stage make and run the lines. Kit 14.3's lesson is built in: "0
heap-cap refusals" is not a fit -- the room left at the END (the arena's largest free block and the gap between newlib's floor and the arena's
lowest page), the halved block requests (ARENA FAIL) and the refusals "let through after a drop" are gates too. A line the gate needs that a
run does not have is never read as 0: the run is NOT READ (exit 2).

  k144_jitgate.py walk <dir>=<ref dir> ...       the memory gate of each walk + fight run (JIT on, the kit 14.4 lean tier, the app that would
                                                 ship); <ref dir> = the same line WITHOUT the JIT on the same build: the physics hash must equal
                                                 it at every checkpoint to --phys-to (the walk is frame-exact there: the only exact check of the
                                                 default tier's heap stores and in-trace calls up to the fight)
  k144_jitgate.py pair <run dir>=<reference dir> ...   records: the GL record must be equal; the stream hash too where the reference wrote one
                                                 (a stream file on one side only = NOT COMPARED)
  k144_jitgate.py lockstep <dir> ...             a SHEPHERD_JIT=lockstep run: MISMATCHES 0, 0 "on a first run"
  k144_jitgate.py need <dir of a walk WITHOUT the JIT> ...   the pre-check on the merged build before any JIT build: the same END as a walk
                                                 (PASS END frame --frames, 0 FAIL lines, 0 OOM, 0 refusals) and the room for the block + the
                                                 tier's data + the bar
  k144_jitgate.py aotlist <with-list walk>=<without-list walk> ...   row (b): a game-AOT app's walk + fight WITH the learned Settings list
                                                 against the same line on the build WITHOUT it -- PASS END, 0 FAIL lines, 0 OOM, 0 refusals, the
                                                 physics hash equal to --phys-to, fewer methods interpreted, and at the checkpoint --exact-cp (the
                                                 frame-exact part of the walk) newlib LOWER than without (the list's own effect: fewer methods
                                                 transformed; two walks of ONE build differ there by <= 244 KiB). The GC heap in use and the arena
                                                 are printed, not gated: two walks of one build differ there by up to 4-5.8 MiB before f12500 (the
                                                 GC's timing; kit 14.3's repeats) -- --gc-slack <KiB> gates the GC heap at that checkpoint if asked.
                                                 The END's room / ladder / ARENA FAIL are printed beside (VLX's spread after the walks part: read)
  options (before or after the verb): --min-free <KiB> (default 1024)  --min-gap <KiB> (default 1024)  --frames <n> (default 18200)
                                         --jit-pool <KiB> (default 2048: the code block)  --jit-side <KiB> (default 1792: the tier's C-heap data at the fight's end, VLX 1,737 KiB, rounded up)
                                         --phys-to <frame> (default 12500)  --exact-cp <checkpoint frame> (default 12500)  --gc-slack <KiB> (default: not gated)
Exit 0 = every line GO, 1 = a NO-GO, 2 = a run could not be read or compared (never a silent pass).
(Kit 14.4 verify round: ARENA FAIL lines are counted once -- the host log and <run>.console carry the same lines; the larger of the two counts,
never their sum.)
"""
import sys, os, re, glob, hashlib

def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''

def host(d):
    fs = [f for f in sorted(glob.glob(os.path.join(d, 'play*.txt')) + glob.glob(os.path.join(d, 'menu*.txt'))) if '.prev.' not in f]
    return rd(fs[0]) if fs else ''

def j2_end(s):
    """the END's J2 lines (kit 15 evict: the same report is printed at every checkpoint as "<tag> j2 ...": never read those for the END)"""
    return '\n'.join(re.findall(r'^J2 [^\n]*', s, re.M))

def end_facts(s, f):
    m = re.findall(r'^((PASS|FAIL) END frame (\d+))[^\n]*?(\d+) FAIL line\(s\), (\d+) OOM, (\d+) heap-cap refusal', s, re.M)
    f['end'] = m[-1][0] if m else 'no END line'; f['pass'] = bool(m) and m[-1][1] == 'PASS'; f['frame'] = int(m[-1][2]) if m else -1
    f['fail_lines'] = int(m[-1][3]) if m else -1; f['oom'] = int(m[-1][4]) if m else -1; f['refusals'] = int(m[-1][5]) if m else -1

def walk_facts(d):
    s = host(d)
    if not s: return None
    c = rd(d.rstrip('/') + '.console')
    f = {}
    end_facts(s, f)
    # the K10 MEM end line carries the let-through count; a run without it is not read as 0
    f['k10end'] = bool(re.search(r'^K10 MEM end', s, re.M))
    m = re.search(r'(\d+) guard refusals let through after a drop', s); f['let_through'] = int(m[1]) if m else None
    # the host log and the console carry the same ARENA FAIL lines (vlx copies the app's output to both): count them once
    f['arena_fail'] = max(len(re.findall(r'^ARENA FAIL', s, re.M)), len(re.findall(r'^ARENA FAIL', c, re.M)))
    m = re.search(r'^MEM end:[^\n]*newlib used=(\d+) KiB \(sbrk \d+, peak (\d+)\)[^\n]*arena used=(\d+) KiB peak=(\d+)[^\n]*largest free (\d+) KiB[^\n]*gap (\d+) KiB, GC cap (\d+) MiB', s, re.M)
    if m: f['newlib'], f['newlib_peak'], f['arena'], f['arena_peak'], f['free'], f['gap'], f['cap_end'] = (int(x) for x in m.groups())
    caps = [int(x) for x in re.findall(r'GC heap cap (\d+)\.\.\d+ MiB', s)]; f['cap_low'] = min(caps) if caps else -1
    m = re.search(r'ladder: highest level (\d+)', s); f['ladder'] = int(m[1]) if m else -1
    m = re.search(r'\((\d+) stopped short by the arena\)', s); f['short'] = int(m[1]) if m else -1
    m = re.search(r'^J1 baseline JIT(?: (ON)[^(]*|: (OFF))', s, re.M); f['jit'] = ((m[1] or m[2]) if m else 'no J1 line (not a JIT build)')
    # (kit 15 evict: the JIT's report is also printed at every checkpoint -- "<tag> j2 ..." -- so the fields are read from the END's own
    # lines, the ones that START with "J2 ": the first match in the whole log was CP0's)
    j2 = j2_end(s)
    m = re.search(r'block (\d+) of (\d+) KiB', j2); f['block'] = (int(m[1]), int(m[2])) if m else None
    m = re.search(r'^J2 [^\n]*?block full (\d+)', j2, re.M); f['block_full'] = int(m[1]) if m else None
    m = re.search(r'kit 14\.4 side data (\w+) \(SHEPHERD_K144_JIT_LEAN=(\d)\)[^\n]*?(\d+) seeds in (\d+) chunks, (\d+) traces, (\d+) KiB asked', j2)
    f['side'] = (m[1], int(m[3]), int(m[5]), int(m[6]), int(m[2])) if m else None
    m = re.search(r'learning cache: (\d+) read', j2); f['learn_read'] = int(m[1]) if m else -1
    m = re.search(r'K10 learn \(CPend\): (\d+) method', s); f['interp'] = int(m[1]) if m else -1
    # the GC heap's layout mode (playbook, kit 14.2: it follows the pool size; the high mode sits ~3.65 MiB higher from frame 0): the arena's use at CP0
    m = re.search(r'^CP0 ram:[^\n]*arena used (\d+) KiB', s, re.M); f['cp0_arena'] = int(m[1]) if m else -1
    f['cp'] = {int(k): (int(n), int(a)) for k, n, a in re.findall(r'^CP(\d+) ram:[^\n]*newlib heap used (\d+) KiB[^\n]*arena used (\d+) KiB', s, re.M)}
    f['cpgc'] = {int(k): int(h) for k, h in re.findall(r'^CP(\d+) gc: heap in use (\d+) KiB', s, re.M)}
    return f

def phys(d):
    return {int(p[1]): (int(p[3]), tuple(p[5:8])) for p in (l.split() for l in rd(os.path.join(d, 'phys-hash.txt')).splitlines()) if len(p) >= 8 and p[0] == 'step'}

def phys_cmp(d, ref, to):
    """(ok, text): every checkpoint of the reference up to frame `to` present in the run with the same bodies + hash"""
    a, b = phys(d), phys(ref)
    want = [k for k in sorted(b) if b[k][0] <= to]
    if not want: return None, f'the reference {os.path.basename(ref)} has no physics hash to f{to}'
    have = [k for k in want if k in a]; diff = [k for k in have if a[k] != b[k]]
    ok = len(have) == len(want) and not diff
    return ok, f"physics = {os.path.basename(ref)}'s at {len(have) - len(diff)} of {len(want)} checkpoints to f{to}" + (f' (first difference step {diff[0]})' if diff else '') + ('' if len(have) == len(want) else f' ({len(want) - len(have)} missing)')

def glrec_hash(d):
    p = os.path.join(d, 'glrec.txt')
    if not os.path.exists(p): return None
    return hashlib.sha1(''.join(l.split('|')[0] + '\n' for l in rd(p).splitlines()[1:]).encode()).hexdigest()[:12]

def stream_hash(d):
    p = os.path.join(d, 'stream-hash.txt')
    if not os.path.exists(p): return None
    def cut(l):
        c = l.split('\t'); return l if len(c) == 1 else '\t'.join(c[i] for i in (0, 4) if i < len(c))
    return hashlib.sha1(''.join(cut(l) + '\n' for l in rd(p).splitlines()).encode()).hexdigest()[:12]

def end_why(f, frames):
    why = []
    if not f['pass'] or f['frame'] != frames: why.append(f"{f['end']} (wanted PASS END frame {frames})")
    if f['fail_lines']: why.append(f"{f['fail_lines']} FAIL line(s)")
    if f['oom']: why.append(f"{f['oom']} OOM")
    if f['refusals']: why.append(f"{f['refusals']} heap-cap refusal(s)")
    if f['let_through']: why.append(f"{f['let_through']} refusals let through after a drop")
    return why

def main(a):
    opt = {'--min-free': 1024, '--min-gap': 1024, '--frames': 18200, '--jit-pool': 2048, '--jit-side': 1792, '--phys-to': 12500, '--exact-cp': 12500, '--gc-slack': -1}
    rest = []
    while a:   # (options anywhere: before or after the verb)
        if a[0] in opt and len(a) > 1: opt[a[0]] = int(a[1]); a = a[2:]
        else: rest.append(a[0]); a = a[1:]
    a = rest
    if len(a) < 2 or a[0] not in ('walk', 'pair', 'lockstep', 'need', 'aotlist'): print(__doc__); return 2
    verb, args = a[0], a[1:]; rc = 0; n = 0
    for x in args:
        n += 1
        if verb == 'pair':
            if '=' not in x: print(f'NOT COMPARED {x}: pair wants <run>=<reference>'); rc = max(rc, 2); continue
            r, ref = x.split('=', 1); g1, g2 = glrec_hash(r), glrec_hash(ref); s1, s2 = stream_hash(r), stream_hash(ref)
            e1 = re.findall(r'^((?:PASS|FAIL) END frame \d+)', host(r), re.M)
            if g1 is None or g2 is None or not e1: print(f'NOT COMPARED {os.path.basename(r)}: a record or the END line is missing (run {g1}, reference {g2})'); rc = max(rc, 2); continue
            if (s1 is None) != (s2 is None):
                print(f"NOT COMPARED {os.path.basename(r)} = {os.path.basename(ref)}: the stream hash written by {'the reference only' if s1 is None else 'the run only'} (a lost stream file is not a pass)"); rc = max(rc, 2); continue
            why = []
            if not e1[-1].startswith('PASS'): why.append(e1[-1])
            if g1 != g2: why.append(f'GL record {g1} != {g2}')
            if s1 is not None and s1 != s2: why.append(f'stream {s1} != {s2}')
            st = 'not written by this line (GL record only)' if s1 is None else s1
            print(f"{'GO   ' if not why else 'NO-GO'} pair {os.path.basename(r)} = {os.path.basename(ref)}: {e1[-1]}; GL record {g1}; stream {st}" + (': ' + '; '.join(why) if why else ''))
            if why: rc = max(rc, 1)
            continue
        if verb in ('walk', 'aotlist'):
            if '=' not in x: print(f'NOT DECIDED {x}: {verb} wants <run>=<the same line without ' + ('the JIT' if verb == 'walk' else 'the list') + '> (the physics hash and the frame-exact part are compared with it)'); rc = max(rc, 2); continue
            x, ref = x.split('=', 1)
        s = host(x)
        if not s: print(f'NOT READ {x}: no host log'); rc = max(rc, 2); continue
        if verb == 'lockstep':
            m = re.search(r'lockstep runs (\d+), MISMATCHES (\d+)[^\n]*?on a first run (\d+)', j2_end(s)); e = re.findall(r'^((?:PASS|FAIL) END frame \d+)', s, re.M)
            if not m or not e: print(f'NOT READ {os.path.basename(x)}: no lockstep line / END line (was SHEPHERD_JIT=lockstep set?)'); rc = max(rc, 2); continue
            ok = e[-1].startswith('PASS') and int(m[2]) == 0 and int(m[3]) == 0 and int(m[1]) > 0
            print(f"{'GO   ' if ok else 'NO-GO'} lockstep {os.path.basename(x)}: {e[-1]}; {int(m[1]):,} trace runs checked, MISMATCHES {m[2]}, on a first run {m[3]} (lockstep checks the store-free, call-free trace form only)")
            if not ok: rc = max(rc, 1)
            continue
        f = walk_facts(x)
        if 'free' not in f: print(f"NOT READ {os.path.basename(x)}: no 'MEM end' line ({f['end']})"); rc = max(rc, 2 if f['pass'] else 1); continue
        if not f['k10end'] or f['let_through'] is None:
            print(f"NOT READ {os.path.basename(x)}: no 'K10 MEM end' line with the refusals let through after a drop ({f['end']})"); rc = max(rc, 2); continue
        if verb == 'need':
            # the room a build WITHOUT the JIT must show before the JIT can be tried on it: the block comes out of the pool, the tier's data out of newlib --
            # both out of the same shared pool, so the END's gap and largest free block must hold both and still leave the bar; measured at the fight's
            # END of the walk's own line (an earlier END shows more room than the fight leaves)
            want = opt['--jit-pool'] + opt['--jit-side'] + max(opt['--min-free'], opt['--min-gap'])
            why = end_why(f, opt['--frames'])
            if f['arena_fail']: why.append(f"{f['arena_fail']} ARENA FAIL line(s)")
            if min(f['free'], f['gap']) < want: why.append(f"END room {min(f['free'], f['gap'])} KiB < {want}")
            if f['jit'].startswith('ON'): why.append('a JIT-on run (the pre-check reads the build WITHOUT the JIT)')
            ok = not why
            print(f"{'GO   ' if ok else 'NO-GO'} need {os.path.basename(x)} ({f['jit']}): {f['end']}; END largest free {f['free']} KiB, gap {f['gap']} KiB; the JIT wants {want} KiB of both "
                  f"(block {opt['--jit-pool']} + its data {opt['--jit-side']} + the bar {max(opt['--min-free'], opt['--min-gap'])}); refusals {f['refusals']} (let through {f['let_through']}), ARENA FAIL {f['arena_fail']}, cap low {f['cap_low']}, ladder {f['ladder']}, arena at CP0 {f['cp0_arena']} KiB (the layout mode)"
                  + ('' if ok else ' -> ' + '; '.join(why) + ' -> do not build the JIT recipes on this shape'))
            if not ok: rc = max(rc, 1)
            continue
        r = walk_facts(ref)
        if r is None: print(f'NOT DECIDED {os.path.basename(x)}: the reference {ref} has no host log'); rc = max(rc, 2); continue
        pok, ptxt = phys_cmp(x, ref, opt['--phys-to'])
        if pok is None: print(f'NOT DECIDED {os.path.basename(x)}: {ptxt}'); rc = max(rc, 2); continue
        if verb == 'aotlist':
            why = end_why(f, opt['--frames'])
            if not pok: why.append(ptxt)
            k = opt['--exact-cp']
            if k not in f['cp'] or k not in r['cp'] or k not in f['cpgc'] or k not in r['cpgc']: print(f'NOT DECIDED {os.path.basename(x)}: no CP{k} ram / gc line in both runs'); rc = max(rc, 2); continue
            (n1, a1), (n0, a0) = f['cp'][k], r['cp'][k]; g1, g0 = f['cpgc'][k], r['cpgc'][k]
            if n1 >= n0: why.append(f'newlib at CP{k} {n1} KiB not lower than {n0} without the list')
            if opt['--gc-slack'] >= 0 and g1 > g0 + opt['--gc-slack']: why.append(f"the GC heap in use at CP{k} {g1} KiB > {g0} + {opt['--gc-slack']} without the list")
            if r['interp'] >= 0 and f['interp'] >= r['interp']: why.append(f"interpreted methods {f['interp']} not fewer than {r['interp']} without the list")
            print(f"{'GO   ' if not why else 'NO-GO'} aotlist {os.path.basename(x)} = {os.path.basename(ref)}: {f['end']}; {ptxt}; CP{k} newlib {n1 - n0:+d} KiB, GC heap in use {g1 - g0:+d} (read), arena {a1 - a0:+d} (read), pool {n1 + a1 - n0 - a0:+d} (read); "
                  f"interpreted (CPend) {f['interp']} vs {r['interp']}; END (VLX's tail, read not gated): largest free {f['free']} / {r['free']} KiB, gap {f['gap']} / {r['gap']}, ladder {f['ladder']} / {r['ladder']}, "
                  f"ARENA FAIL {f['arena_fail']} / {r['arena_fail']}, floor moves stopped short {f['short']} / {r['short']}, cap low {f['cap_low']} / {r['cap_low']}" + (' -> ' + '; '.join(why) if why else ''))
            if why: rc = max(rc, 1)
            continue
        # walk
        why = end_why(f, opt['--frames'])
        if f['arena_fail']: why.append(f"{f['arena_fail']} ARENA FAIL line(s) (halved block requests)")
        if f['free'] < opt['--min-free']: why.append(f"END largest free {f['free']} KiB < {opt['--min-free']}")
        if f['gap'] < opt['--min-gap']: why.append(f"END gap {f['gap']} KiB < {opt['--min-gap']}")
        if not f['jit'].startswith('ON'): why.append(f"not a JIT-on run ({f['jit']})")
        elif f['block_full'] is None: why.append("no J2 'block full' count (the END's JIT lines are missing)")
        elif f['block_full']: why.append(f"the code block filled up ({f['block_full']} entry points refused)")
        if f['jit'].startswith('ON') and (not f['side'] or f['side'][0] != 'lean' or f['side'][4] != 1):
            why.append('not the kit 14.4 lean tier (no "side data lean (SHEPHERD_K144_JIT_LEAN=1)" line: a runtime built without k144-jit.patch, or LEAN=0)')
        if r['jit'].startswith('ON'): why.append(f'the reference {os.path.basename(ref)} is a JIT-on run (it must be the line without the JIT)')
        if not pok: why.append(ptxt)
        side = f"side data {f['side'][0]}: {f['side'][1]} seeds, {f['side'][2]} traces, {f['side'][3]} KiB" if f['side'] else 'no kit 14.4 side-data line'
        blk = f"block {f['block'][0]} of {f['block'][1]} KiB" if f['block'] else 'no block'
        print(f"{'GO   ' if not why else 'NO-GO'} walk {os.path.basename(x)} ({f['jit']}): {f['end']}; END largest free {f['free']} KiB, gap {f['gap']} KiB, cap low {f['cap_low']} (END {f['cap_end']}), "
              f"newlib peak {f['newlib_peak']} KiB, arena peak {f['arena_peak']} KiB (at CP0 {f['cp0_arena']}: the layout mode), ladder {f['ladder']}, refusals {f['refusals']} (let through {f['let_through']}), ARENA FAIL {f['arena_fail']}; {blk}; {side}; learning cache {f['learn_read']} read; {ptxt}"
              + (' -> ' + '; '.join(why) if why else ''))
        if why: rc = max(rc, 1)
    if n == 0: print('NOT COMPARED: no runs given'); rc = 2
    print(('GO' if rc == 0 else 'NO-GO' if rc == 1 else 'NOT DECIDED (a run could not be read)') + f': {verb}, {n} run(s)')
    return rc

if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
