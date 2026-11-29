#!/usr/bin/env python3
"""SHEPHERD-VITA kit 15, track cardstore (vita/notes/kit15-cardstore.md): the card code store's gate reader. Reads finished runs' host logs
(a vlx run's folder with play-mt.txt, or a log file); runs nothing.

  k15_cardgate.py off    <run> [...]                 the store off (kit 15's default: not built in, no J1 card line; or built in and switched off:
                                                     the J1 line says so), no J2 card line, the run ended PASS
  k15_cardgate.py bake   <run> [...]                 a bake arm: records written, 0 write errors, the bake file is there
  k15_cardgate.py load   [--min N] <run> [...]       the store on: >= N traces attached (default 1), 0 unreadable records, the run ended PASS
  k15_cardgate.py verify [--min N] <run> [...]       ... with VERIFY: every attach identical to the JIT's own compile, 0 DIFFERENT
  k15_cardgate.py negctl <run>[=<twin>] [...]       a negative control (changed blobs), the store ON: a run that ended PASS must have attached
                                                     records and report VERIFY DIFFERENT > 0 (the VERIFY arm) or lockstep MISMATCHES > 0; a run
                                                     that did not end PASS counts as caught ONLY with vlx's fatal signal at a pc inside the JIT's
                                                     code block (the J1 baseline line names it; the run's .console / .verdict beside its folder)
                                                     AND a twin -- the same line with the unchanged blobs -- that ended PASS with the store ON,
                                                     records attached and every check clean (lockstep MISMATCHES 0 / VERIFY 0 DIFFERENT, as its
                                                     arm has them). Any other end (no fault, a fault outside the block, no twin) is NO-GO; no
                                                     console beside the run = NOT READ (exit 2)
  k15_cardgate.py phys   <run>=<ref> [...]           information (not a gate): the physics hash over the WHOLE walk against a reference -- equal
                                                     at every checkpoint to f12500 (kit 14.4's walk gate: the frame-exact part), then how many of
                                                     the later checkpoints differ and the first that does (the fight is not frame-exact between
                                                     two walks of one build: kit 14.4 jit section 7)
The record / lockstep / walk comparisons themselves are kit 14.4's reader's (k144_jitgate.py pair | lockstep | walk) and eviction's
(k15_evictgate.py). Exit 0 = every run GO; 1 = a NO-GO; 2 = something NOT READ.
"""
import sys, os, re


def log_of(run):
    if os.path.isdir(run):
        for n in ('play-mt.txt', 'play.txt', 'play-mt-launcher.txt'):
            p = os.path.join(run, n)
            if os.path.isfile(p):
                return p
        sys.exit('%s: no host log' % run)
    return run


def read(run):
    t = open(log_of(run), errors='replace').read()
    d = {'run': run, 'text': t}
    d['pass_end'] = bool(re.search(r'^PASS END', t, re.M)) or 'PASS END frame' in t
    j1 = re.findall(r'^J1 card .*$', t, re.M)
    d['j1'] = j1[0] if j1 else ''
    j2 = [l for l in re.findall(r'^J2 kit 15 card .*$', t, re.M) if not l.startswith('J2 kit 15 card times')]
    tm = re.findall(r'^J2 kit 15 card times: .*$', t, re.M)
    d['j2'] = j2[-1] if j2 else ''
    if not d['j2']:   # (a run that did not reach its END: the last checkpoint's card line, if any)
        cp = re.findall(r'^\S+ j2 kit 15 card ON.*$', t, re.M)
        d['j2'] = cp[-1] if cp else ''
    d['times'] = tm[-1] if tm else ''
    l = d['j2']

    def n(pat, s=None):
        m = re.search(pat, l if s is None else s)
        return int(m.group(1)) if m else None
    d['on'] = ' card ON' in l
    d['verify_arm'] = '+ VERIFY' in l
    d['opened'], d['refused'] = n(r'opened (\d+)'), n(r'refused (\d+)')
    d['lookups'], d['notfound'], d['hashmiss'], d['found'] = n(r'lookups (\d+)'), n(r'not in a blob (\d+)'), n(r'IR hash differs (\d+)'), n(r'found (\d+)\)')
    d['attached'], d['again'], d['bytes'] = n(r'ATTACHED (\d+)'), n(r'\((\d+) of them again'), n(r'; (\d+) B of code')
    d['rel'] = tuple(n(r'%s (\d+)' % k) for k in ('data', 'helper', 'ip', 'bl'))
    d['stale'], d['unreadable'], d['nofit'] = n(r'closed meanwhile (\d+)'), n(r'unreadable (\d+)'), n(r'does not fit (\d+)')
    d['identical'], d['different'] = n(r'verify: (\d+) identical'), n(r'(\d+) DIFFERENT')
    d['baked'], d['bake_err'], d['unbakeable'] = n(r'(\d+) records', d['times']), n(r'(\d+) write errors', d['times']), n(r'(\d+) not bakeable', d['times'])
    m = re.search(r'MISMATCHES (\d+)', t)
    d['mismatches'] = int(m.group(1)) if m else None
    lm = re.findall(r'MISMATCHES (\d+)', t)
    if lm:
        d['mismatches'] = int(lm[-1])
    return d


def fault_in_block(run, text):
    """vlx's fatal signal at a pc inside the JIT's code block (the J1 baseline line names the block). -> (ok, what was found), or None when the
    run has no vlx console / verdict beside its folder"""
    m = re.search(r'^J1 baseline JIT ON[^\n]*code block (\d+) MiB of ForVM at 0x([0-9a-f]+)', text, re.M)
    base = run.rstrip('/')
    txt = ''
    for c in (base + '.console', base + '.verdict'):
        if os.path.isfile(c):
            txt += open(c, errors='replace').read()
    if not txt:
        return None
    if not m:
        return (False, 'no "J1 baseline JIT ON ... code block N MiB of ForVM at 0x..." line: the block is not known')
    lo = int(m.group(2), 16)
    hi = lo + int(m.group(1)) * 1024 * 1024
    sig = re.findall(r'FATAL signal (\d+) \((\w+)\)', txt)
    pcs = re.findall(r'\bpc =([0-9a-f]{8})', txt)
    if not sig or not pcs:
        return (False, 'no vlx fatal signal with a pc in the console (a hang, a harness failure or another end: not tied to the changed blobs)')
    pc = int(pcs[-1], 16)
    n, name = sig[-1]
    if not lo <= pc < hi:
        return (False, 'fatal signal %s (%s) at pc 0x%08x, OUTSIDE the JIT\'s code block 0x%08x-0x%08x' % (n, name, pc, lo, hi))
    return (True, 'fatal signal %s (%s) at pc 0x%08x, inside the JIT\'s code block 0x%08x-0x%08x' % (n, name, pc, lo, hi))


def phys(run, ref, to=12500):
    """the physics hash over the whole walk (information): {n, n_to, diff_to, diff_after, first, last_equal, last} or None"""
    def rd(r):
        p = os.path.join(r, 'phys-hash.txt') if os.path.isdir(r) else r
        if not os.path.isfile(p):
            return None
        h = {}
        for l in open(p, errors='replace'):
            t = l.split()
            if len(t) >= 8 and t[0] == 'step' and t[2] == 'frame' and t[6] == 'hash':
                h[int(t[1])] = (int(t[3]), t[7])
        return h
    a, b = rd(ref), rd(run)
    if not a or not b:
        return None
    keys = sorted(set(a) & set(b))
    diff = [k for k in keys if a[k][1] != b[k][1]]
    upto = [k for k in keys if a[k][0] <= to]
    first = a[diff[0]][0] if diff else None
    eq = [a[k][0] for k in keys if not diff or k < diff[0]]
    return {'n': len(keys), 'n_to': len(upto), 'diff_to': len([k for k in diff if a[k][0] <= to]), 'diff_after': len([k for k in diff if a[k][0] > to]),
            'first': first, 'last_equal': max(eq) if eq else 0, 'last': a[keys[-1]][0] if keys else 0}


def verdict(run, ok, why, extra=''):
    print('%s %s: %s%s' % ('GO' if ok else 'NO-GO', run, '; '.join(why), (' | ' + extra) if extra else ''))
    return ok


def facts(d):
    if not d['j2']:
        return ''
    return ('lookups %s (not in a blob %s, IR hash differs %s), attached %s (%s again after an eviction; %s B; relocations data/helper/ip/bl %s), not attached: stale %s, '
            'unreadable %s, no fit %s; verify %s identical / %s different; blobs opened %s, refused %s' % (d['lookups'], d['notfound'], d['hashmiss'], d['attached'], d['again'],
             d['bytes'], '/'.join(str(x) for x in d['rel']), d['stale'], d['unreadable'], d['nofit'], d['identical'], d['different'], d['opened'], d['refused']))


def main():
    a = sys.argv[1:]
    if len(a) < 2 or a[0] not in ('off', 'bake', 'load', 'verify', 'negctl', 'phys'):
        sys.exit(__doc__)
    verb, a = a[0], a[1:]
    minimum = 1
    if a[0] == '--min':
        minimum, a = int(a[1]), a[2:]
    allok, notread = True, False
    if verb == 'phys':
        for pair in a:
            run, ref = pair.split('=', 1)
            r = phys(run, ref)
            if r is None:
                print('NOT READ phys %s: no phys-hash.txt in the run or the reference' % run)
                notread = True
                continue
            ok = r['n_to'] > 0 and r['diff_to'] == 0
            allok = ok and allok
            print('%s phys %s against %s: %d checkpoints in common (to f%d); to f12500: %d of %d equal%s; after f12500: %d of %d differ%s'
                  % ('GO   ' if ok else 'NO-GO', run, ref, r['n'], r['last'], r['n_to'] - r['diff_to'], r['n_to'],
                     '' if ok else ' (the first difference at f%d)' % r['first'], r['diff_after'], r['n'] - r['n_to'],
                     (' from f%d (equal through f%d)' % (r['first'], r['last_equal'])) if r['diff_after'] and ok else ''))
        sys.exit(2 if notread else (0 if allok else 1))
    for spec in a:
        run, twin = (spec.split('=', 1) + [None])[:2]
        d = read(run)
        why, ok = [], True

        def need(c, text):
            nonlocal ok
            why.append(('' if c else 'NOT: ') + text)
            ok = ok and bool(c)
        if verb == 'off':
            need(d['pass_end'], 'the run ended PASS')
            need(d['j1'].startswith('J1 card off') or not d['j1'], 'the store is off (%s)' % ('the J1 line says so' if d['j1'] else 'not built in: no J1 card line'))
            need(not d['j2'], 'no J2 card line')
        elif verb == 'bake':
            need(d['pass_end'], 'the run ended PASS')
            need((d['baked'] or 0) > 0, 'records baked (%s)' % d['baked'])
            need(d['bake_err'] == 0, '0 write errors (%s)' % d['bake_err'])
            need(os.path.isdir(run) and os.path.getsize(os.path.join(run, 'shepjit-card-bake.sjb')) > 64 if os.path.isdir(run) and os.path.isfile(os.path.join(run, 'shepjit-card-bake.sjb')) else False,
                 'the bake file is in the run folder')
            why.append('%s not bakeable' % d['unbakeable'])
        elif verb in ('load', 'verify'):
            need(d['pass_end'], 'the run ended PASS')
            need(d['on'], 'the store is ON')
            need((d['attached'] or 0) >= minimum, 'attached %s >= %d' % (d['attached'], minimum))
            need(d['unreadable'] == 0, '0 unreadable records')
            if verb == 'verify':
                need(d['verify_arm'], 'the VERIFY arm')
                need(d['different'] == 0, '0 DIFFERENT')
                need(d['identical'] == d['attached'], 'every attach verified (%s of %s)' % (d['identical'], d['attached']))
            if d['mismatches'] is not None:
                need(d['mismatches'] == 0, 'lockstep MISMATCHES 0 (%s)' % d['mismatches'])
        elif verb == 'negctl':
            need(d['j1'].startswith('J1 card ON'), 'the store is ON (the J1 card line)')
            if d['pass_end']:
                need((d['attached'] or 0) > 0, 'records were attached (%s)' % d['attached'])
                caught = (d['verify_arm'] and (d['different'] or 0) > 0) or (d['mismatches'] or 0) > 0
                need(caught, 'the changed blobs were caught (VERIFY arm %s, DIFFERENT %s; lockstep MISMATCHES %s)' % (d['verify_arm'], d['different'], d['mismatches']))
            elif (d['mismatches'] or 0) > 0 and (d['attached'] or 0) > 0:
                need(True, 'the run did not end PASS; lockstep MISMATCHES %s with %s records attached before it stopped' % (d['mismatches'], d['attached']))
            else:
                f = fault_in_block(run, d['text'])
                if f is None:
                    print('NOT READ negctl %s: the run did not end PASS, no lockstep MISMATCHES with records attached, and no vlx console / verdict beside it '
                          '(the fault is read on vlx only)' % run)
                    notread = True
                    continue
                need(f[0], 'the run did not end PASS: %s' % f[1])
            if twin is None:
                if not d['pass_end']:
                    need(False, 'a twin with the unchanged blobs (<run>=<twin>): without it a run that did not end PASS is not tied to the changed blobs')
            else:
                t = read(twin)
                tok = t['pass_end'] and t['j1'].startswith('J1 card ON') and (t['attached'] or 0) > 0 and t['unreadable'] == 0
                tlock = re.search(r'^J1 baseline JIT ON, LOCKSTEP', t['text'], re.M) is not None
                dlock = re.search(r'^J1 baseline JIT ON, LOCKSTEP', d['text'], re.M) is not None
                if tlock:
                    tok = tok and t['mismatches'] == 0
                if t['verify_arm']:
                    tok = tok and t['different'] == 0
                same_arm = tlock == dlock and ('+ VERIFY' in t['j1']) == ('+ VERIFY' in d['j1'])
                need(tok and same_arm, 'the twin %s (the unchanged blobs, the same arm: lockstep %s, VERIFY %s) ended PASS with the store ON, %s attached, '
                     'unreadable %s, lockstep MISMATCHES %s, VERIFY DIFFERENT %s' % (twin, tlock, t['verify_arm'], t['attached'], t['unreadable'], t['mismatches'], t['different']))
        allok = verdict(run, ok, why, facts(d)) and allok
    sys.exit(2 if notread and allok else (0 if allok else 1))


if __name__ == '__main__':
    main()
