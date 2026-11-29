#!/usr/bin/env python3
"""Kit 15 route: check-kit's scene-stop rules for a kit from 15 on (vita/notes/kit15-route.md; called by check-kit.sh, which keeps kit 14's
rules for the older env folders).

Why: kit 14.4's STEP 4 env files did not name SHEPHERD_STOP_SCENE, and its STEP 7 (no env file) met the engine's default stop at the
intro's load. From kit 15 on the play apps that have been played through on the device (Play MT, the MT launcher) no longer stop by
default; every other app still does, so a step's place must be reachable with THAT step's env file and app. The engine's scene stop
matches the game's announcement EXACTLY (case and spaces): a misspelt scene never stops, and the run goes on past its place.

Rules (kit15+ env folders only: extras/card-env/kit<15 or later>*-env/):
 1. every play-app env file (env_play*.txt) NAMES the stop: one SHEPHERD_STOP_SCENE=<0 | a scene> line (never left to an app default),
    and a named scene is one of SCENES (exact text);
 2. every env file of a walk step (folder walk* / off* / x*-il*) says SHEPHERD_STOP_SCENE=0 or a scene the walk ENDS at (WALK_ENDS,
    exact text) -- never one it passes on the way (an early stop), never a misspelt one -- and holds nothing that ends or plays the step;
 3. the README(s): a step whose text says it is played in the intro / the fight / the dungeon may not use an env file that stops before
    it (an early scene), and a step with 'ENV: none' that plays there must name an app whose default has no stop: '(play MT)' or
    '(play MT, launcher)' in its STEP line. Without a README rule 3 is NOT checked, and that is a FAIL (check-kit finds the kit's own
    README-KIT<15+>*.txt; CHECK_KIT_README adds one).
More scene names for later kits: K15_RULES_SCENES / K15_RULES_WALK_ENDS (comma-separated, exact text).
usage: k15_walk_rules.py <kit dir> [<README> ...]   |   k15_walk_rules.py --selftest
Prints 'ok   ...' / 'FAIL ... (rule N)' lines; exit 1 on any FAIL."""
import os, re, sys, glob, tempfile

EARLY = ('Main Menu', 'QuoteScreen', 'BufferScene', 'Game Biome Intro')   # the scenes a walk passes before it plays (exact text)
WALK_ENDS = ('Base Biome 1',) + tuple(s.strip() for s in os.environ.get('K15_RULES_WALK_ENDS', '').split(',') if s.strip())
SCENES = EARLY + WALK_ENDS + tuple(s.strip() for s in os.environ.get('K15_RULES_SCENES', '').split(',') if s.strip())
PLAYS = re.compile(r'\b(walk|intro|first fight|the fight|dungeon|gameplay)\b', re.I)
NOSTOP_APP = re.compile(r'\(play MT(, launcher)?\)')

def stop_of(path):
    v = None
    for l in open(path, errors='replace'):
        m = re.match(r'^SHEPHERD_STOP_SCENE=(.*?)\s*$', l)
        if m: v = m.group(1)
    return v

def is_walk(folder): return bool(re.match(r'^(walk|off|x.*-il)', folder))
def early(v): return v is not None and v.strip() in EARLY

def check(kit, readmes=()):
    out, bad = [], 0
    def fail(s, rule):
        nonlocal bad; bad += 1; out.append(f'FAIL {s} (rule {rule})')
    files = [f for f in glob.glob(os.path.join(kit, 'extras/card-env/kit*-env/**/env*.txt'), recursive=True)
             if re.search(r'/kit(1[5-9]|[2-9][0-9])[0-9A-Za-z-]*-env/', f)]
    nplay = nwalk = 0
    for f in sorted(files):
        rel = os.path.relpath(f, kit); folder = os.path.basename(os.path.dirname(f)); v = stop_of(f)
        if os.path.basename(f).startswith('env_play'):
            nplay += 1
            if v is None or v.strip() == '': fail(f'{rel}: no SHEPHERD_STOP_SCENE=<0 | scene> line (a play-app env file names the stop; kit 14.4 STEP 4)', 1)
            elif v.strip() != '0' and v.strip() not in SCENES: fail(f"{rel}: SHEPHERD_STOP_SCENE='{v}' is not a scene this kit knows ({', '.join(SCENES)}): the stop matches the announcement exactly, a misspelt one never fires", 1)
        if is_walk(folder):
            nwalk += 1
            vs = (v or '').strip()
            if v is None: fail(f'{rel}: a walk step without a SHEPHERD_STOP_SCENE line (the app default may stop before the walk)', 2)
            elif early(v): fail(f"{rel}: a walk step that stops at '{vs}', before the walk's place", 2)
            elif vs != '0' and vs not in WALK_ENDS: fail(f"{rel}: a walk step that stops at '{vs}', which is not where a walk ends ({', '.join(WALK_ENDS)}; exact text)", 2)
            for l in open(f, errors='replace'):
                if re.match(r'^(SHEPHERD_STOP_AT|SHEPHERD_PAD_FILE|SHEPHERD_PAD)=', l): fail(f'{rel}: a walk step that ends or plays itself (the owner plays): {l.strip()}', 2); break
    if files and not bad: out.append(f'ok   kit 15 scene-stop rules 1-2: {nplay} play-app env file(s) name a known SHEPHERD_STOP_SCENE, {nwalk} walk-step file(s) stop at 0 or a walk end')
    elif files: out.append(f'     ({nplay} play-app env file(s), {nwalk} walk-step file(s) read)')
    if files and not readmes:
        fail('kit 15 scene-stop rule 3 NOT checked: no README (the kit has no README-KIT<15+>*.txt and CHECK_KIT_README is not set)', 3)
    for readme in (readmes if files else ()):
        txt = open(readme, errors='replace').read(); rn = os.path.basename(readme)
        blocks = re.split(r'(?m)^(?=STEP\s+\S+)', txt); nb = 0; b0 = bad
        for b in blocks:
            if not b.startswith('STEP'): continue
            head = b.split('\n', 1)[0]; nb += 1
            if not PLAYS.search(b): continue
            for m in re.finditer(r'ENV: paste ((kit[0-9A-Za-z-]+-env/)?[A-Za-z0-9_.-]+/env[A-Za-z0-9_]*\.txt)', b):
                name = m.group(1); tail = name.split('/', 1)[-1] if name.startswith('kit') else name
                hits = [f for f in files if f.endswith('/' + name) or f.endswith('/' + tail)]
                for f in hits:
                    if os.path.basename(f).startswith('env_play') and early(stop_of(f)): fail(f"{rn} '{head.strip()[:60]}': plays past the menu but {name} stops at '{stop_of(f)}'", 3)
            if re.search(r'ENV: none', b) and not NOSTOP_APP.search(head):
                fail(f"{rn} '{head.strip()[:60]}': 'ENV: none' on an app whose default still stops at the intro's load (only '(play MT)' / '(play MT, launcher)' play on without an env file)", 3)
        if bad == b0: out.append(f'ok   kit 15 scene-stop rule 3 ({rn}): {nb} README step(s) read; every step that plays past the menu can reach its place with its env file / its app')
    return out, bad

def selftest():
    ok = True
    def kit(files, readme=None):
        d = tempfile.mkdtemp(prefix='k15rules.', dir=os.environ.get('TMPDIR') or None)
        for rel, body in files.items():
            p = os.path.join(d, 'extras/card-env/kit15-env', rel); os.makedirs(os.path.dirname(p), exist_ok=True); open(p, 'w').write(body)
        rs = ()
        if readme is not None: r = os.path.join(d, 'README-KIT15.txt'); open(r, 'w').write(readme); rs = (r,)
        return check(d, rs)
    good = {'walk1-playmt/env_play.txt': 'SHEPHERD_STOP_SCENE=Base Biome 1\n', 'off2-rowsoff/env_play.txt': 'SHEPHERD_STOP_SCENE=0\n',
            'boot5a/env_play.txt': 'SHEPHERD_STOP_SCENE=Game Biome Intro\n', 'm-a/env_gl_measure.txt': 'X=1\n'}
    rd = ('STEP 1  Cult of the Lamb (play MT) [k15-4] -- THE WALK\n  ENV: paste kit15-env/walk1-playmt/env_play.txt\n'
          'STEP 2  Cult of the Lamb (play MT) [k15-4] -- the rows OFF, to the dungeon\n  ENV: paste kit15-env/off2-rowsoff/env_play.txt\n'
          'STEP 5  Cult of the Lamb (play MT, launcher) [k15-5] -- boot only\n  ENV: paste kit15-env/boot5a/env_play.txt\n'
          'STEP 6  Cult of the Lamb (play MT) [k15-4] -- A PLAIN START into the intro\n  ENV: none\n')
    # (name, files, readme, the FAIL lines' rule numbers, exactly)
    cases = [('the good kit', good, rd, []),
             ('negative control 1 (a play env file without the line)', {**good, 'boot5a/env_play.txt': 'A=1\n'}, rd, [1]),
             ("negative control 2 (a walk step stopping at 'Game Biome Intro')", {**good, 'walk1-playmt/env_play.txt': 'SHEPHERD_STOP_SCENE=Game Biome Intro\n'}, rd, [2, 3]),
             ('negative control 3 (a walk step with a pad file)', {**good, 'walk1-playmt/env_play.txt': 'SHEPHERD_STOP_SCENE=0\nSHEPHERD_PAD_FILE=x\n'}, rd, [2]),
             ('negative control 4 (a plain start on an app that still stops)', good, rd.replace('STEP 6  Cult of the Lamb (play MT)', 'STEP 6  Cult of the Lamb (play, game AOT)'), [3]),
             ("negative control 5 (a walk step's scene misspelt: 'Base Biome1')", {**good, 'walk1-playmt/env_play.txt': 'SHEPHERD_STOP_SCENE=Base Biome1\n'}, rd, [1, 2]),
             ("negative control 6 (a play env file's scene in the wrong case: 'game biome intro')", {**good, 'boot5a/env_play.txt': 'SHEPHERD_STOP_SCENE=game biome intro\n'}, rd, [1]),
             ('negative control 7 (a walk folder env file without the line)', {**good, 'off2-rowsoff/env_gl_measure.txt': 'X=1\n'}, rd, [2]),
             ('negative control 8 (no README: rule 3 not checked)', good, None, [3])]
    for name, files, readme, want in cases:
        out, bad = kit(files, readme)
        got = sorted(int(m.group(1)) for l in out if l.startswith('FAIL') for m in [re.search(r'\(rule (\d)\)$', l)] if m)
        good_ = got == sorted(want) and bad == len(want)
        print(('ok   ' if good_ else 'FAIL ') + f'kit 15 scene-stop rules, self-test: {name}: ' + ('passed' if not got else f'refused by rule(s) {got}') + ('' if good_ else f' -- expected {sorted(want) or "a pass"}'))
        if not good_: print('\n'.join('       ' + l for l in out))
        ok &= good_
    return 0 if ok else 1

if __name__ == '__main__':
    if len(sys.argv) > 1 and sys.argv[1] == '--selftest': sys.exit(selftest())
    out, bad = check(sys.argv[1], tuple(a for a in sys.argv[2:] if a))
    print('\n'.join(out)); sys.exit(1 if bad else 0)
