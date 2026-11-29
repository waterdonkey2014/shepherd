#!/usr/bin/env python3
"""k15_evictgate.py -- kit 15, track evict (vita/notes/kit15-evict.md): the reader of JIT eviction's gates.

It reads finished vlx runs (their out folders: the host log play*.txt) or pulled device log folders and says GO only when every gate of the
verb holds. It runs nothing itself. The record / lockstep / walk gates are kit 14.4's reader's (vita/tools/k144_jitgate.py pair | lockstep |
walk): an eviction run must pass those as any JIT run does; this reader adds what only eviction has.

  k15_evictgate.py default <dir> ...   a run on the kit's defaults: PASS END, the "J2 kit 15 evict ON" line without a TEST / NEGATIVE CONTROL
                                       switch, 0 ranges lost, 0 passes without their lists, 0 failed poison windows, "block full 0" (no entry
                                       point switched off for a full block), every J3 line a pass or a handoff (no WARN J3); and the JIT's
                                       report at the last checkpoint ("CPend j2" lines: the main line + both kit 15 lines). (verify round) The
                                       policy fired: passes > 0 and traces EVICTED >= --min-evicted (default 1); the last arming sweep left at
                                       most --max-unarmed-kib (default 64) KiB of running code in another wrapper's hands (no default rule can
                                       drop that code); the block line carries the verify round's fields (high water = the most the bump
                                       pointer reached, the arming sweeps)
  k15_evictgate.py stress <dir> ...    a run with the test switches (SHEPHERD_JIT_EVICT_EVERY / _HANDOFF=2 / _DEEP): the same, and the paths
                                       ran: traces EVICTED > 0, COMPILED AGAIN after an eviction > 0, code placed into holes > 0, poison
                                       windows > 0; with --deep also passes from inside the interpreter > 0
  k15_evictgate.py off <dir> ...       SHEPHERD_JIT_EVICT=0: PASS END and the "J2 kit 15 evict off" line (kit 14.4's tier), no J3 line
  k15_evictgate.py negctl <dir> ...    the negative control (SHEPHERD_JIT_EVICT_NEGCTL=1 with _DEEP): the run must NOT end PASS (the stacks
                                       are not read, running code is evicted and overwritten) AND (verify round) it must fail the way the
                                       control says: vlx's fatal signal 4 (SIGILL: the poison, a Thumb UDF) at a pc inside the code block the
                                       log's J1 line names, read from vlx's console beside the run (<dir>.console, or run-<tag>.console) and its
                                       verdict; any other end (no END for another reason, a different fault, a fault outside the block) or no
                                       console = NO-GO / NOT READ -- a broken control run is never proof that the stack rule matters
  k15_evictgate.py failend <dir> ...   a run the host ended itself (FAIL END ... the app ends itself here): the "J2 baseline JIT at the FAIL
                                       END" line and both "J2 (FAIL END) kit 15" lines must be there (kit 14.4 STEP 1 lost the report)
  options: --frames <n> (the END frame wanted; default: any PASS END)  --deep  --min-evicted <n> (default 1)  --max-unarmed-kib <n> (default 64)
Exit 0 = every line GO, 1 = a NO-GO, 2 = a run could not be read (a line the gate needs that the run lacks is NOT READ, never 0).
"""
import sys, os, re, glob

def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''

def host(d):
    fs = [f for f in sorted(glob.glob(os.path.join(d, 'play*.txt')) + glob.glob(os.path.join(d, 'menu*.txt'))) if '.prev.' not in f]
    return rd(fs[0]) if fs else ''

def num(pat, s):
    m = re.search(pat, s)
    return int(m[1]) if m else None

def facts(d):
    s = host(d)
    if not s: return None
    f = {'log': s}
    m = re.findall(r'^((PASS|FAIL) END frame (\d+))[^\n]*', s, re.M)
    f['end'] = m[-1][0] if m else 'no END line'; f['pass'] = bool(m) and m[-1][1] == 'PASS'; f['frame'] = int(m[-1][2]) if m else -1
    j2 = re.findall(r'^J2 baseline JIT at the end: ([^\n]*)', s, re.M)
    f['j2'] = j2[-1] if j2 else None
    f['block_full'] = num(r'block full (\d+)', f['j2']) if f['j2'] else None
    ev = re.findall(r'^J2 (kit 15 evict [^\n]*)', s, re.M)
    bl = re.findall(r'^J2 (kit 15 block[^\n]*)', s, re.M)
    f['ev'] = ev[-1] if ev else None; f['bl'] = bl[-1] if bl else None
    e, b = f['ev'] or '', f['bl'] or ''
    f['on'] = e.startswith('kit 15 evict ON'); f['off'] = e.startswith('kit 15 evict off')
    f['test'] = 'TEST' in e.split('):')[0] if e else False
    f['negctl'] = 'NEGATIVE CONTROL' in e
    f['passes'] = num(r'passes (\d+) \(', e); f['deep'] = num(r'(\d+) from inside the interpreter', e)
    f['busy'] = num(r'(\d+) met another pass', e); f['nolists'] = num(r'(\d+) without their lists', e)
    f['handoffs'] = num(r'handoffs (\d+)', e); f['evicted'] = num(r'EVICTED (\d+) traces', e); f['evicted_kib'] = num(r'EVICTED \d+ traces \((\d+) KiB', e)
    f['dead_kib'] = num(r'dead code reclaimed (\d+) KiB', e)
    f['held_code'] = num(r'left alone: (\d+) by an address', e); f['held_data'] = num(r"(\d+) by their trace's data", e); f['held_q'] = num(r'(\d+) in the queue', e)
    f['again'] = num(r'COMPILED AGAIN after an eviction (\d+)', e); f['holes'] = num(r'placed into holes (\d+)', e); f['holes_kib'] = num(r'placed into holes \d+ \((\d+) KiB', e)
    f['in_use'] = num(r'code in use (\d+) KiB', b); f['high'] = num(r'high water (\d+) of', b); f['size'] = num(r'high water \d+ of (\d+) KiB', b)
    f['bump'] = num(r'the most the bump pointer reached; now (\d+)\)', b)
    f['relife'] = num(r'a later life switched off (\d+)', e); f['noplace'] = num(r'compiled with no place (\d+)', e); f['retry'] = num(r'asked again (\d+)\)', e)
    m = re.search(r"arming sweeps ([\d.]+) ms in all \(longest ([\d.]+)\), the last armed (\d+) running \+ (\d+) monitored \((\d+) monitored in all\), left (\d+) in another wrapper's hands \((\d+) KiB\)", b)
    f['arm'] = m.groups() if m else None
    f['free'] = num(r'free holes (\d+) KiB', b); f['noroom'] = num(r'no room at a request (\d+)', b); f['side_kib'] = num(r'side data given back (\d+) KiB', b)
    f['pw'] = num(r'poison windows (\d+)', b); f['pwf'] = num(r'poison windows \d+ \((\d+) failed', b); f['lost'] = num(r'ranges lost (\d+)', b)
    m = re.search(r'stops ([\d.]+) ms in all \(longest ([\d.]+)\), passes ([\d.]+) ms in all \(longest ([\d.]+)\)', b)
    f['stops'] = m.groups() if m else None
    f['j3'] = len(re.findall(r'^J3 evict f=', s, re.M)); f['j3warn'] = len(re.findall(r'^WARN J3', s, re.M)); f['j1warn'] = len(re.findall(r'^WARN J1 evict', s, re.M))
    cps = re.findall(r'^(CP\w+) j2: ', s, re.M)
    f['cp_tags'] = cps
    last = cps[-1] if cps else None
    f['cp_last'] = last
    f['cp_ok'] = bool(last) and bool(re.search(r'^%s j2 kit 15 evict' % re.escape(last), s, re.M)) and bool(re.search(r'^%s j2 kit 15 block' % re.escape(last), s, re.M))
    f['failend'] = bool(re.search(r'^FAIL END frame[^\n]*the app ends itself here', s, re.M))
    f['fe_main'] = bool(re.search(r'^J2 baseline JIT at the FAIL END: ', s, re.M))
    f['fe_ev'] = bool(re.search(r'^J2 \(FAIL END\) kit 15 evict', s, re.M)); f['fe_bl'] = bool(re.search(r'^J2 \(FAIL END\) kit 15 block', s, re.M))
    return f

def show(f):
    a = f.get('arm')
    arm = ('arming %s ms (longest %s), last armed %s running + %s monitored (%s monitored in all), %s in other hands (%s KiB)' % a) if a else 'arming: no verify-round fields'
    return ('%s; passes %s (%s from inside), handoffs %s, EVICTED %s traces (%s KiB), dead code %s KiB, left alone %s / %s / %s, compiled again %s, into holes %s (%s KiB); '
            'in use %s of high water %s / %s KiB (bump now %s), free %s KiB; no room %s; no place %s; a later life off %s; retries %s; side data back %s KiB; poison windows %s (%s failed); '
            'lost %s; stops / passes ms %s; %s; J3 lines %s; block full %s; last checkpoint report %s'
            % (f['end'], f['passes'], f['deep'], f['handoffs'], f['evicted'], f['evicted_kib'], f['dead_kib'], f['held_code'], f['held_data'], f['held_q'], f['again'], f['holes'],
               f['holes_kib'], f['in_use'], f['high'], f['size'], f.get('bump'), f['free'], f['noroom'], f.get('noplace'), f.get('relife'), f.get('retry'), f['side_kib'], f['pw'], f['pwf'],
               f['lost'], '/'.join(f['stops']) if f['stops'] else None, arm, f['j3'], f['block_full'], (f['cp_last'] + (' ok' if f['cp_ok'] else ' INCOMPLETE')) if f['cp_last'] else 'none'))

def negctl_fault(d, s):
    """(verify round) the control's own fault: vlx's fatal SIGILL at a pc inside the block the J1 line names. -> (ok, what was found) or None = not readable"""
    m = re.search(r'^J1 baseline JIT ON[^\n]*code block (\d+) MiB of ForVM at 0x([0-9a-f]+)', s, re.M)
    if not m: return (False, 'no "J1 baseline JIT ON ... code block N MiB of ForVM at 0x..." line: the block is not known')
    lo = int(m[2], 16); hi = lo + int(m[1]) * 1024 * 1024
    base = d.rstrip('/'); tag = os.path.basename(base).split('-', 1)[-1]
    cons = [base + '.console', os.path.join(os.path.dirname(base), 'run-%s.console' % tag)]
    txt = ''.join(rd(c) for c in cons) + rd(base + '.verdict')
    if not txt: return None
    sig = re.findall(r'FATAL signal (\d+) \((\w+)\)[^\n]*?si_addr=0x([0-9a-f]+)', txt)
    pcs = re.findall(r'\bpc =([0-9a-f]{8})', txt)
    if not sig: return (False, 'no vlx fatal signal in the console (%s)' % ('vlx rc=%s' % num(r'vlx rc=(\d+)', txt) if 'vlx rc=' in txt else 'no rc line'))
    n, name, sa = sig[-1]; sa = int(sa, 16); pc = int(pcs[-1], 16) if pcs else sa
    inside = lo <= pc < hi or lo <= sa < hi
    if n != '4': return (False, 'the run died of signal %s (%s), not the poison\'s SIGILL' % (n, name))
    if not inside: return (False, 'SIGILL at pc 0x%08x, outside the code block 0x%08x-0x%08x' % (pc, lo, hi))
    return (True, 'SIGILL at pc 0x%08x inside the code block 0x%08x-0x%08x (the poison of an evicted range, run into)' % (pc, lo, hi))

def main(a):
    opt = {'frames': None, 'deep': False, 'min_evicted': 1, 'max_unarmed_kib': 64}
    args = []
    i = 0
    while i < len(a):
        if a[i] == '--frames': opt['frames'] = int(a[i + 1]); i += 2
        elif a[i] == '--min-evicted': opt['min_evicted'] = int(a[i + 1]); i += 2
        elif a[i] == '--max-unarmed-kib': opt['max_unarmed_kib'] = int(a[i + 1]); i += 2
        elif a[i] == '--deep': opt['deep'] = True; i += 1
        else: args.append(a[i]); i += 1
    if len(args) < 2 or args[0] not in ('default', 'stress', 'off', 'negctl', 'failend'):
        print(__doc__); return 2
    verb, rc = args[0], 0
    for d in args[1:]:
        name = os.path.basename(d.rstrip('/'))
        f = facts(d)
        if f is None:
            print('NOT READ %s %s: no host log in %s' % (verb, name, d)); rc = max(rc, 2); continue
        why = []
        if verb == 'negctl':
            if f['pass']: why.append('the negative control ended PASS (%s): running code was evicted and nothing noticed' % f['end'])
            if not f['negctl'] and not re.search(r'^J1 evict ON[^\n]*NEGATIVE CONTROL', f['log'], re.M): why.append('the NEGATIVE CONTROL switch is not in the J1 / J2 evict line')
            nf = negctl_fault(d, f['log'])
            if nf is None:
                print('NOT READ negctl %s: no vlx console / verdict beside %s (the control is read on vlx only)' % (name, d)); rc = max(rc, 2); continue
            if not nf[0]: why.append('it did not fail the way the control must: ' + nf[1])
            print('%s negctl %s: %s' % ('NO-GO' if why else 'GO   ', name, '; '.join(why) if why else 'did not end PASS (%s); %s' % (f['end'], nf[1])))
            rc = max(rc, 1 if why else 0); continue
        if verb == 'failend':
            if not f['failend']: why.append('not a run the host ended itself (no "FAIL END ... the app ends itself here" line)')
            if not f['fe_main']: why.append('no "J2 baseline JIT at the FAIL END" line')
            if not (f['fe_ev'] and f['fe_bl']): why.append('the kit 15 lines of the FAIL END report are missing')
            print('%s failend %s: %s' % ('NO-GO' if why else 'GO   ', name, '; '.join(why) if why else 'the J2 report is in the log of a run the host ended itself'))
            rc = max(rc, 1 if why else 0); continue
        if not f['pass']: why.append(f['end'])
        if opt['frames'] is not None and f['frame'] != opt['frames']: why.append('END frame %d, wanted %d' % (f['frame'], opt['frames']))
        if f['j2'] is None or f['ev'] is None:
            print('NOT READ %s %s: no J2 / "J2 kit 15 evict" line (%s)' % (verb, name, f['end'])); rc = max(rc, 2); continue
        if verb == 'off':
            if not f['off']: why.append('eviction is not off: %s' % f['ev'][:60])
            if f['j3']: why.append('%d J3 lines with eviction off' % f['j3'])
            print('%s off %s: %s' % ('NO-GO' if why else 'GO   ', name, '; '.join(why) if why else '%s; %s' % (f['end'], f['ev'][:80])))
            rc = max(rc, 1 if why else 0); continue
        need = ['passes', 'nolists', 'evicted', 'again', 'holes', 'lost', 'pw', 'pwf', 'block_full', 'noroom']
        missing = [k for k in need if f.get(k) is None]
        if not f['on'] or f['bl'] is None or missing:
            print('NOT READ %s %s: eviction ON line / block line / fields missing (%s)' % (verb, name, ', '.join(missing) or f['ev'][:60])); rc = max(rc, 2); continue
        if f['negctl']: why.append('the NEGATIVE CONTROL switch is set')
        if f['lost']: why.append('%d ranges lost' % f['lost'])
        if f['nolists']: why.append('%d passes without their lists' % f['nolists'])
        if f['pwf']: why.append('%d poison windows failed' % f['pwf'])
        if f['block_full']: why.append('block full %d (an entry point switched off for a full block)' % f['block_full'])
        if f['j3warn'] or f['j1warn']: why.append('%d WARN J3 / %d WARN J1 evict lines' % (f['j3warn'], f['j1warn']))
        if not f['cp_ok']: why.append('the JIT report at the last checkpoint is missing or incomplete (%s)' % (f['cp_last'] or 'no "<tag> j2" line'))
        if verb == 'default':
            if f['test']: why.append('a TEST switch is set: not the defaults')
            if not f['passes']: why.append('no pass ran: the policy never fired')
            if f['evicted'] < opt['min_evicted']: why.append('EVICTED %d < %d: the policy never dropped a trace' % (f['evicted'], opt['min_evicted']))
            if f.get('arm') is None or f.get('bump') is None or f.get('relife') is None: why.append('no verify-round fields in the J2 kit 15 lines (an older runtime)')
            elif int(f['arm'][6]) > opt['max_unarmed_kib']: why.append('the last arming sweep left %s KiB of running code in another wrapper\'s hands (> %d): no default rule can drop it' % (f['arm'][6], opt['max_unarmed_kib']))
        else:
            if not f['test']: why.append('no TEST switch in the J2 line: not a stress run')
            if f['evicted'] < opt['min_evicted']: why.append('EVICTED %d < %d' % (f['evicted'], opt['min_evicted']))
            if not f['again']: why.append('nothing compiled again after an eviction')
            if not f['holes']: why.append('no code placed into a hole')
            if not f['pw']: why.append('no poison window')
            if opt['deep'] and not f['deep']: why.append('no pass from inside the interpreter')
        print('%s %s %s: %s%s' % ('NO-GO' if why else 'GO   ', verb, name, ('; '.join(why) + ' | ') if why else '', show(f)))
        rc = max(rc, 1 if why else 0)
    print('%s: %s, %d run(s)' % ('GO' if rc == 0 else 'NO-GO' if rc == 1 else 'NOT DECIDED', verb, len(args) - 1))
    return rc

if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
