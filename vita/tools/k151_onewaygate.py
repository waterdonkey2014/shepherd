#!/usr/bin/env python3
"""Kit 15.1, track oneway (vita/notes/kit15-1-oneway.md): the reader for a run's one-way exit lines. It RUNS NOTHING: it reads a host log
(play-mt.txt / play-mt-launcher.txt / play.txt of a JIT app) and, when given, the engine log beside it.

THE RUNTIME'S TWO SLOTS (k15-evict.patch, mono_shepjit_evict_area / _beat): a handoff with nothing pending becomes PENDING; one that comes
while one is pending goes to NEXT -- a third before the pending pass OVERWRITES next (that handoff never gets a pass of its own). The pass
of the area left serves PENDING at the first heartbeat at or after its due frame, then NEXT moves up. The reader replays the log's handoff
lines and 'the area left' pass lines IN LOG ORDER through that model, so every pass is tied to the ONE handoff it served. The model's
basis is checked against the runtime's own END counters (J2 kit 15 evict ...: 'handoffs H', 'passes N (area A'): the host prints its
handoff line whether or not the runtime took the call, so a runtime that dropped a handoff shows here as H < the host's lines.

  k151_onewaygate.py on <host log> [--engine <engine.log>] [--want <label>[,<label>...]] [--grace <frames>] [--unload-off] [--allow-displaced]
      the row ON: the J1 line says ON and prints the table; the runtime's eviction ON at the END with its handoff / area-pass counts = the
      log's lines; every exit the engine saw ('[k151 exits] f<N> one-way exit ...', when the engine log is given) has its
      'J3 evict f=<N> ...: an area handoff (exit: <label>)' line at the same frame, printing the exit grace; every label of --want was seen;
      each exit handoff is SERVED BY ITS OWN PASS (the model: not overwritten, its pass at or after its due frame, at most 400 frames late);
      no handoff of the whole run is left unserved 400 frames past its due before the END, and no pass is one the model cannot place;
      NO game handoff lost its own pass BECAUSE of an exit (an exit holding PENDING while two more handoffs came before its pass, or an exit
      overwriting a handoff in NEXT) -- --allow-displaced reads that as a counted note instead of NO-GO; no 'WARN J3' line; the END's
      'J2 kit 15.1 one-way exits ON: <n> exit note(s)' = the J3 exit lines; PASS END. kit 15's unload rule must be in force (no
      'SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0' J1 line) unless --unload-off, which requires it. --grace: the grace the J1 line must name.
  k151_onewaygate.py back <host log> [--engine <engine.log>]
      the switch back (SHEPHERD_K151_ONEWAY=0) = kit 15's two rules: 'J1 one-way exits off (SHEPHERD_K151_ONEWAY=0)', eviction ON (J1 and the
      END's runtime report), NO exit note anywhere, NO 'SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0' line (that arm is not kit 15's rules), the engine's
      'no row' line, the END's 'J2 kit 15.1 one-way exits off', PASS END.
  k151_onewaygate.py evictoff <host log>
      the OFF arm of eviction (SHEPHERD_JIT_EVICT=0): 'J1 evict off', 'J1 one-way exits off (no JIT eviction ...)', no J3 line.
  k151_onewaygate.py table <host log> [<host log> ...] [--from <frame>]
      no verdict: per checkpoint from --from, each run's code in use / high water / EVICTED / COMPILED AGAIN (the numbers the note
      quotes), every J3 pass line's frame, mode, evicted count and KiB, and the model's assignment of each handoff to its pass.
  k151_onewaygate.py selftest
      the reader's own negative controls on synthetic logs: each must read as stated.
Limits: a handoff the runtime serves before its compiler thread exists prints no pass line (boot only; the model would place later passes
wrongly -- the END-count and late / unplaced-pass checks then read NO-GO). Exit 0 = GO, 1 = NO-GO, 2 = usage / a file that cannot be read."""
import re, sys

HANDOFF = re.compile(r'J3 evict f=(\d+) wall=[\d.]+s: an area handoff \((.*?)\) -- .* at the heartbeat (\d+) frames after')
PASS = re.compile(r'J3 evict f=(\d+) wall=[\d.]+s \(the heartbeat; ([^)]*(?:\([^)]*\))?[^)]*)\): (\d+) candidates; EVICTED (\d+) traces \((\d+) KiB of code')
ENG_EXIT = re.compile(r"\[k151 exits\] f(\d+) one-way exit '([^']+)'")
ENDREP = re.compile(r'J2 kit 15 evict (ON|off)\b(?:.*?passes (\d+) \(area (\d+).*?handoffs (\d+),)?')
UNLOAD_OFF = 'SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0'
LATE = 400   # frames: a pass at most this late after its due (heartbeat every 50 frames, none at a checkpoint frame)


def read(path):
    try:
        return open(path, errors='replace').read().splitlines()
    except OSError as e:
        print(f'cannot read {path}: {e}'); sys.exit(2)


def facts(lines):
    f = {'handoffs': [], 'passes': [], 'events': [], 'warn': 0, 'j1': None, 'j1evict': None, 'j2': None, 'end': None, 'endframe': None,
         'rep': None, 'unload_off': False}
    for l in lines:
        m = HANDOFF.search(l)
        if m:
            h = (int(m.group(1)), m.group(2), int(m.group(3))); f['handoffs'].append(h); f['events'].append(('h', h))
        m = PASS.search(l)
        if m:
            p = (int(m.group(1)), m.group(2), int(m.group(3)), int(m.group(4)), int(m.group(5))); f['passes'].append(p)
            if p[1].startswith('the area left'): f['events'].append(('p', p))
        if 'WARN J3' in l: f['warn'] += 1
        if 'J1 one-way exits ' in l: f['j1'] = l[l.index('J1 one-way exits '):]
        if 'J1 evict ON' in l: f['j1evict'] = 'on'
        if 'J1 evict off' in l: f['j1evict'] = 'off'
        if 'J1 evict:' in l and UNLOAD_OFF in l: f['unload_off'] = True
        m = re.search(r'J2 kit 15\.1 one-way exits (ON: (\d+) exit note\(s\) taken as area handoffs \(grace (\d+) frames\)|off)', l)
        if m and not re.search(r'CP\w+ j2', l): f['j2'] = m
        m = ENDREP.search(l)
        if m and not re.search(r'CP\w+ j2', l): f['rep'] = m
        m = re.search(r'(PASS|FAIL) END frame (-?\d+)', l)
        if m: f['end'] = m.group(0); f['endframe'] = int(m.group(2))
    return f


def model(events):
    """Replay the handoffs and area passes through the runtime's two slots. Returns per handoff (index into the handoff order):
    {'h': (frame, note, grace), 'due', 'slot': 1|2, 'served': pass frame | None, 'over': (frame, note) of the handoff that overwrote it | None},
    and the passes the model could not place."""
    hs, pend, nxt, unplaced = [], None, None, []
    for kind, x in events:
        if kind == 'h':
            r = {'h': x, 'due': x[0] + x[2], 'slot': 1, 'served': None, 'over': None, 'behind': None}
            hs.append(r)
            if pend is None: pend = r
            else:
                if nxt is not None: nxt['over'] = x[:2]
                r['slot'] = 2; r['behind'] = pend; nxt = r
        else:
            if pend is None or x[0] < pend['due']: unplaced.append(x[0]); continue
            pend['served'] = x[0]; pend, nxt = nxt, None
    return hs, unplaced


def is_exit(r): return r['h'][1].startswith('exit: ')


def displaced_by_exits(hs):
    """the game handoffs that lost their own pass BECAUSE of an exit: (1) an exit held PENDING and two or more game handoffs came before its
    pass -- without the exit the first of them would have been PENDING (served); (2) an exit went to NEXT over a game handoff."""
    out = []
    for i, r in enumerate(hs):
        if not is_exit(r): continue
        if r['slot'] == 1:
            stop = r['served'] if r['served'] is not None else 10**12
            after = [g for g in hs[i + 1:] if g['h'][0] <= stop and g['slot'] == 2 and g['behind'] is r and not is_exit(g)]
            if len(after) >= 2 and after[0]['over'] is not None: out.append((after[0]['h'], r['h']))
        for g in hs[:i]:
            if g['slot'] == 2 and not is_exit(g) and g['over'] == r['h'][:2]: out.append((g['h'], r['h']))
    return out


def basis(f, why):
    """the model's basis: the runtime's END report against the log's lines; passes the model cannot place; handoffs never served"""
    hs, unplaced = model(f['events'])
    rep = f['rep']
    if not rep or rep.group(1) != 'ON': why.append(f"the END's runtime report does not say 'J2 kit 15 evict ON' ({rep.group(0)[:40] if rep else 'no line'})")
    elif rep.group(4) is not None:
        if int(rep.group(4)) != len(f['handoffs']): why.append(f"the runtime took {rep.group(4)} handoff(s), the log prints {len(f['handoffs'])} handoff line(s)")
        area = sum(1 for e in f['events'] if e[0] == 'p')
        if int(rep.group(3)) != area: why.append(f"the runtime counts {rep.group(3)} area pass(es), the log prints {area}")
    if unplaced: why.append(f"{len(unplaced)} area pass(es) the two-slot model cannot place (nothing due): f{unplaced[:4]}")
    endf = f['endframe'] if f['endframe'] is not None else 10**12
    for r in hs:
        if r['served'] is not None and r['served'] - r['due'] > LATE:
            why.append(f"the handoff ({r['h'][1]}) at f{r['h'][0]} served {r['served'] - r['due']} frames after its due (f{r['served']})")
        if r['served'] is None and r['over'] is None and endf >= r['due'] + LATE:
            why.append(f"the handoff ({r['h'][1]}) at f{r['h'][0]} never served (due f{r['due']}, the END at f{endf})")
    return hs


def verdict(ok, why, text):
    print(('GO: ' if ok else 'NO-GO: ') + text + ('' if ok else ' -- ' + '; '.join(why)))
    return 0 if ok else 1


def gate_on(lines, eng, want, grace, unload_off=False, allow_displaced=False):
    f = facts(lines); why = []
    if not f['j1'] or not f['j1'].startswith('J1 one-way exits ON'): why.append('no "J1 one-way exits ON" line')
    if f['j1evict'] != 'on': why.append('no "J1 evict ON" line')
    if f['unload_off'] and not unload_off: why.append(f'the run carries {UNLOAD_OFF} (the opt-in arm, not the default row): read it with --unload-off')
    if unload_off and not f['unload_off']: why.append(f'--unload-off given, the run has no {UNLOAD_OFF} line')
    g = None
    if f['j1']:
        m = re.search(r'what has not run (\d+) frames later', f['j1']); g = int(m.group(1)) if m else None
    if grace is not None and g != grace: why.append(f'the J1 line names grace {g}, wanted {grace}')
    hs = basis(f, why)
    ex = [r for r in hs if is_exit(r)]
    if not ex: why.append('no exit handoff line')
    for r in ex:
        fr, lab, gr = r['h'][0], r['h'][1][6:], r['h'][2]
        if g is not None and gr != g: why.append(f"exit '{lab}' at f{fr} was handed off with grace {gr}, the J1 line says {g}")
        if r['over'] is not None: why.append(f"exit '{lab}' at f{fr}: overwritten in the runtime's second slot by ({r['over'][1]}) at f{r['over'][0]} -- no pass of its own")
        elif r['served'] is None and (f['endframe'] or 0) >= r['due'] + LATE: pass   # (named by basis())
        elif r['served'] is None: why.append(f"exit '{lab}' at f{fr}: not served before the END (due f{r['due']})")
    for w in want:
        if not any(r['h'][1][6:] == w for r in ex): why.append(f"no exit '{w}' seen")
    if eng is not None:
        ee = [(int(m.group(1)), m.group(2)) for m in (ENG_EXIT.search(l) for l in eng) if m]
        if sorted(ee) != sorted((r['h'][0], r['h'][1][6:]) for r in ex): why.append(f"the engine saw {len(ee)} exit(s) {ee[:6]}, the host took {[(r['h'][0], r['h'][1][6:]) for r in ex][:6]}")
        if not any('[k151 exits] ON:' in l for l in eng): why.append('the engine log has no "[k151 exits] ON" line')
    disp = displaced_by_exits(hs)
    dtext = '; '.join(f"({gh[1]}) at f{gh[0]} lost its own pass to the exit ({xh[1]}) at f{xh[0]}" for gh, xh in disp)
    if disp and not allow_displaced: why.append(f'{len(disp)} game handoff(s) displaced by an exit: {dtext}')
    if f['warn']: why.append(f"{f['warn']} WARN J3 line(s)")
    if not f['j2'] or f['j2'].group(2) is None: why.append('no "J2 kit 15.1 one-way exits ON" line at the END')
    elif int(f['j2'].group(2)) != len(ex): why.append(f"the END counts {f['j2'].group(2)} exit note(s), the log has {len(ex)} exit handoff line(s)")
    if not f['end'] or not f['end'].startswith('PASS'): why.append(f"END: {f['end']}")
    area = [p for p in f['passes'] if p[1].startswith('the area left')]
    served = ', '.join(f"{r['h'][1][6:]}@f{r['h'][0]}->" + (f"f{r['served']}" if r['served'] is not None else 'none') for r in ex)
    return verdict(not why, why, f"one-way exits ON, grace {g}{' (opt-in: the unload call no handoff)' if f['unload_off'] else ''}: {len(ex)} exit handoff(s) "
                   f"(each -> its own pass) {served}; {len(f['handoffs'])} handoffs in all, {len(area)} area passes; displaced by an exit {len(disp)}"
                   + (f' (allowed: {dtext})' if disp and allow_displaced else '') + f"; {f['end']}")


def gate_back(lines, eng):
    f = facts(lines); why = []
    if not f['j1'] or 'J1 one-way exits off (SHEPHERD_K151_ONEWAY=0)' not in f['j1']: why.append('no "J1 one-way exits off (SHEPHERD_K151_ONEWAY=0)" line')
    if f['j1evict'] != 'on': why.append('eviction is not on (J1 evict ON missing): this is not the switch back to kit 15\'s two rules')
    if f['unload_off']: why.append(f'the run carries {UNLOAD_OFF}: the game\'s unload call is no handoff -- not kit 15\'s two rules')
    rep = f['rep']
    if not rep or rep.group(1) != 'ON': why.append("the END's runtime report does not say 'J2 kit 15 evict ON'")
    elif rep.group(4) is not None and int(rep.group(4)) != len(f['handoffs']): why.append(f"the runtime took {rep.group(4)} handoff(s), the log prints {len(f['handoffs'])}")
    ex = [h for h in f['handoffs'] if h[1].startswith('exit: ')]
    if ex: why.append(f'{len(ex)} exit handoff line(s) with the row off')
    if eng is not None:
        if any(ENG_EXIT.search(l) for l in eng): why.append('the engine log has a one-way exit line')
        if not any('[k151 exits] no row' in l for l in eng): why.append('the engine log has no "[k151 exits] no row" line')
    if not f['j2'] or f['j2'].group(2) is not None: why.append('no "J2 kit 15.1 one-way exits off" line at the END')
    if not f['end'] or not f['end'].startswith('PASS'): why.append(f"END: {f['end']}")
    return verdict(not why, why, f"one-way exits off (the switch back): {len(f['handoffs'])} handoffs, {len(ex)} of them an exit; {f['end']}")


def gate_evictoff(lines):
    f = facts(lines); why = []
    if f['j1evict'] != 'off': why.append('no "J1 evict off" line')
    if not f['j1'] or 'J1 one-way exits off (no JIT eviction' not in f['j1']: why.append('no "J1 one-way exits off (no JIT eviction ...)" line')
    if f['handoffs'] or f['passes']: why.append(f"{len(f['handoffs']) + len(f['passes'])} J3 line(s) with eviction off")
    if not f['end'] or not f['end'].startswith('PASS'): why.append(f"END: {f['end']}")
    return verdict(not why, why, f"eviction off, one-way exits off with it; {f['end']}")


def table(paths, frm):
    for p in paths:
        lines = read(p); print(f'== {p}')
        cps = {}
        for l in lines:
            m = re.search(r'(CP\d+|CPend) j2 kit 15 evict .*?handoffs (\d+), .*?EVICTED (\d+) traces \((\d+) KiB\).*?COMPILED AGAIN after an eviction (\d+)', l)
            if m: cps.setdefault(m.group(1), {}).update(handoffs=m.group(2), evicted=m.group(3), ekib=m.group(4), again=m.group(5))
            m = re.search(r'(CP\d+|CPend) j2 kit 15 block: code in use (\d+) KiB, high water (\d+) of (\d+) KiB', l)
            if m: cps.setdefault(m.group(1), {}).update(inuse=m.group(2), high=m.group(3))
            m = re.search(r'(CP\d+|CPend) j2: .*?compiled (\d+) .*?live (\d+),.*?block full (\d+).*?block (\d+) of (\d+) KiB', l)
            if m: cps.setdefault(m.group(1), {}).update(compiled=m.group(2), live=m.group(3), full=m.group(4), block=m.group(5))
        print('checkpoint\tcompiled\tlive\tblock KiB\tin use KiB\thigh water KiB\thandoffs\tEVICTED\tKiB\tCOMPILED AGAIN\tblock full')
        for k, v in cps.items():
            n = int(k[2:]) if k[2:].isdigit() else 10**9
            if n < frm: continue
            print('\t'.join([k] + [str(v.get(x, '-')) for x in ('compiled', 'live', 'block', 'inuse', 'high', 'handoffs', 'evicted', 'ekib', 'again', 'full')]))
        f = facts(lines)
        hs, unplaced = model(f['events'])
        for r in hs:
            if r['h'][0] >= frm:
                print(f"  f{r['h'][0]} handoff ({r['h'][1]}) grace {r['h'][2]}, slot {r['slot']} -> " +
                      (f"its pass at f{r['served']}" if r['served'] is not None else f"overwritten by ({r['over'][1]}) at f{r['over'][0]}" if r['over'] else 'no pass before the END'))
        for fr, mode, cand, ev, kib in f['passes']:
            if fr >= frm: print(f'  f{fr} pass ({mode}): {cand} candidates, EVICTED {ev} traces, {kib} KiB')
        for gh, xh in displaced_by_exits(hs): print(f'  DISPLACED: the handoff ({gh[1]}) at f{gh[0]} lost its own pass to the exit ({xh[1]}) at f{xh[0]}')
        if unplaced: print(f'  passes the two-slot model cannot place: {unplaced}')
        print(f"  {f['j1']}"[:260]); print(f"  END: {f['end']}")
    return 0


def selftest():
    h = lambda fr, n, g=300: f'J3 evict f={fr} wall=1.0s: an area handoff ({n}) -- every running trace marked; at the heartbeat {g} frames after a handoff, the ones not run since it are dropped'
    p = lambda fr, mode='the area left', ev=5: f'J3 evict f={fr} wall=2.0s (the heartbeat; {mode}): 10 candidates; EVICTED {ev} traces (5 KiB of code; 1 KiB of side data back to newlib), dead code reclaimed 0 KiB'
    rep = lambda hn, an: f'J2 kit 15 evict ON (grace 300 frames, clock 600, idle 1800, poison 1, side data freed, handoff 1): passes {an + 3} (area {an}, idle 3, pressure 0, cold 0, all 0, dead-only 0; 0 from inside the interpreter; 0 met another pass, 0 without their lists, asked again 0), handoffs {hn}, clock sweeps 9'
    j1e = 'J1 evict ON (kit 15 evict; SHEPHERD_JIT_EVICT=0 = kit 14.4)'
    j1 = 'J1 one-way exits ON (kit 15.1; SHEPHERD_K151_ONEWAY=0 = kit 15\'s two rules): ... SHEPHERD_K151_EXITS=a=b (the port\'s data); at one, every running trace is marked and what has not run 300 frames later is dropped'
    j1u = f'J1 evict: the game\'s own unload of unused assets is NOT an area handoff in this run ({UNLOAD_OFF}; the default 1 = kit 15): ...'
    j2 = lambda n: f'J2 kit 15.1 one-way exits ON: {n} exit note(s) taken as area handoffs (grace 300 frames), the last at f1000'
    end = 'PASS END frame 3000'
    # the good log: a scene load (its pass), the map exit and the node exit (each its own pass), the game's unload call 74 frames after the node (its own pass)
    good = [j1e, j1, h(200, 'Assets/Scenes/A.unity'), p(500), h(1000, 'exit: map'), p(1300), h(1400, 'exit: node'), h(1474, 'UnloadUnusedAssets'), p(1700),
            p(1800), rep(4, 4), j2(2), end]
    eng = ["[    0]     [k151 exits] ON: 2 one-way exit(s)", "[1000]     [k151 exits] f1000 one-way exit 'map' (x)", "[1400]     [k151 exits] f1400 one-way exit 'node' (x)"]
    eng1 = ["[    0]     [k151 exits] ON: 1 one-way exit(s)", "[1000]     [k151 exits] f1000 one-way exit 'node' (x)"]
    # the finding's case in log order: the exit at f1000, the game's call at f1074, ONE pass (FIFO: the exit's) -- the game's call never gets one
    onepass = [j1e, j1, h(1000, 'exit: node'), h(1074, 'UnloadUnusedAssets'), p(1300), rep(2, 1), j2(1), end]
    # the same, with the runtime ignoring the exit's call (its count one short) and the only pass the game's
    ignored = [j1e, j1, h(1000, 'exit: node'), h(1074, 'UnloadUnusedAssets'), p(1400), rep(1, 1), j2(1), end]
    # three handoffs inside one grace: the exit PENDING, the game's call NEXT, a scene load overwrites it -- the game's call lost its pass to the exit
    three = [j1e, j1, h(1000, 'exit: node'), h(1074, 'UnloadUnusedAssets'), h(1200, 'Assets/Scenes/B.unity'), p(1300), p(1550), rep(3, 2), j2(1), end]
    # the exit goes to NEXT behind a scene load and a game call overwrites it: no pass of its own
    over = [j1e, j1, h(900, 'Assets/Scenes/B.unity'), h(1000, 'exit: node'), h(1074, 'UnloadUnusedAssets'), p(1200), p(1400), rep(3, 2), j2(1), end]
    back = [j1e, 'J1 one-way exits off (SHEPHERD_K151_ONEWAY=0): kit 15\'s two area rules', h(500, 'Assets/Scenes/A.unity'), p(800), rep(1, 1),
            'J2 kit 15.1 one-way exits off', end]
    engb = ['[    0]     [k151 exits] no row: no one-way exit table (SHEPHERD_K151_ONEWAY=0)']
    cases = [('the good ON log', lambda: gate_on(good, eng, ['map', 'node'], 300), 0),
             ('ON without its node handoff line', lambda: gate_on([l for l in good if 'exit: node' not in l], eng, ['map', 'node'], 300), 1),
             ('ON with no area pass at all', lambda: gate_on([l for l in good if 'the area left' not in l], eng, ['map'], 300), 1),
             ('ON whose exit and the game\'s call 74 frames later share ONE pass (the game\'s call never served)', lambda: gate_on(onepass, eng1, ['node'], 300), 1),
             ('ON whose runtime did not take the exit\'s call (its handoff count one short)', lambda: gate_on(ignored, eng1, ['node'], 300), 1),
             ('ON where the exit makes a third handoff overwrite the game\'s call', lambda: gate_on(three, eng1, ['node'], 300), 1),
             ('the same with --allow-displaced (a counted note)', lambda: gate_on(three, eng1, ['node'], 300, allow_displaced=True), 0),
             ('ON whose exit is overwritten in the second slot', lambda: gate_on(over, eng1, ['node'], 300), 1),
             ('ON whose END says the runtime\'s eviction is off', lambda: gate_on([l.replace('evict ON (grace', 'evict off (grace') if l.startswith('J2 kit 15 evict') else l for l in good], eng, ['map'], 300), 1),
             ('ON with a wrong count at the END', lambda: gate_on(good[:-2] + [j2(5), good[-1]], eng, ['map'], 300), 1),
             ('ON with a wrong grace', lambda: gate_on(good, eng, ['map'], 100), 1),
             ('ON whose engine saw an exit the host did not take', lambda: gate_on(good, eng + ["[1500]     [k151 exits] f1500 one-way exit 'map' (x)"], ['map'], 300), 1),
             ('ON with a FAIL END', lambda: gate_on(good[:-1] + ['FAIL END frame 1500'], eng, ['map'], 300), 1),
             ('ON with the opt-in unload arm, read as the default row', lambda: gate_on(good[:1] + [j1u] + good[1:], eng, ['map'], 300), 1),
             ('ON with the opt-in unload arm, read with --unload-off', lambda: gate_on(good[:1] + [j1u] + good[1:], eng, ['map'], 300, unload_off=True), 0),
             ('the good switch-back log', lambda: gate_back(back, engb), 0),
             ('a switch-back log that carries an exit note', lambda: gate_back(back[:2] + [h(900, 'exit: map')] + back[2:], engb), 1),
             ('a switch-back log with eviction off', lambda: gate_back(['J1 evict off (SHEPHERD_JIT_EVICT=0)'] + back[1:], engb), 1),
             ('a switch-back log with the opt-in unload arm', lambda: gate_back(back[:1] + [j1u] + back[1:], engb), 1)]
    bad = 0
    for name, fn, want in cases:
        print(f'[{name}] ', end=''); rc = fn()
        if rc != want: bad += 1; print(f'  ^ SELFTEST WRONG: read {rc}, must read {want}')
    print(f'selftest: {len(cases)} cases ({sum(1 for c in cases if c[2])} must read NO-GO), {bad} wrong -> ' + ('PASS' if not bad else 'FAIL'))
    return 1 if bad else 0


def main():
    a = sys.argv[1:]
    if not a: print(__doc__); return 2
    def opt(name, d=None):
        if name in a:
            i = a.index(name); v = a[i + 1]; del a[i:i + 2]; return v
        return d
    def flag(name):
        if name in a: a.remove(name); return True
        return False
    eng = opt('--engine'); want = [w for w in (opt('--want', '') or '').split(',') if w]; grace = opt('--grace'); frm = int(opt('--from', '0'))
    uo = flag('--unload-off'); ad = flag('--allow-displaced')
    verb = a[0]
    if verb == 'selftest': return selftest()
    if len(a) < 2: print(__doc__); return 2
    if verb == 'table': return table(a[1:], frm)
    lines = read(a[1]); el = read(eng) if eng else None
    if verb == 'on': return gate_on(lines, el, want, int(grace) if grace else None, uo, ad)
    if verb == 'back': return gate_back(lines, el)
    if verb == 'evictoff': return gate_evictoff(lines)
    print(__doc__); return 2


if __name__ == '__main__':
    sys.exit(main())
