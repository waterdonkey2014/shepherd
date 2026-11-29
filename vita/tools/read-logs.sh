#!/bin/zsh
# SHEPHERD DEVICE KIT #14 (2026-11-10; template since kit #11; kit 14.1 2026-11-11, kit 14.2 2026-11-12) -- copies every Shepherd log from the Vita's memory card to the Mac.
# (kit 15: + the README-KIT15 steps' per-start folders runtime/logs/k15-*/ (step0-ev4l, walk1-playmt, walk2-rowsoff, walk3-evict-off, boot5a / boot5b launcher,
#  x*-extras) and STEP 6's plain start (no env file: runtime/logs/play-mt/); section 5k7: the integration's kit 15 lines (eviction, the interpreter rows, the core
#  census, the end reports, mem's holds and index, fixes' guard band and quotes, the plain start, the aot learn count, the room at the end))
# (kit 14.4: + the README-KIT14-4 steps' per-start folders runtime/logs/k144-*/ (walk1-playmt, walk2-rowsoff, m-a4 / m-b4, settings3c, boot4a / boot4b launcher,
#  walk5a-il-vram / walk5b-il-main, clip6a-test / clip6b-pace, x*-extras, if-asked) and STEP 7's plain start (no env file: the app's own runtime/logs/play-mt/);
#  section 5k6: the integration's 14.4 lines (runonce, the clip, the JIT, the room at the end, the engine rows, the profiler windows against 14.3, the
#  IL-in-video-memory pair side by side); 5k5 / 5n4 / 5n5: the cprep / logic / boot tracks')
# (kit 14.3: + the README-KIT14-3 steps' per-start folders runtime/logs/k143-*/ (walk1-playmt, walk2-rowsoff, walk3-prepcheck, boot4a / boot4b launcher, settings5a /
#  settings5b, m-a3 / m-b3, x*-extras, if-asked); section 5k4: THE WALK's kit 14.3 lines of the integration (the crown clip's memory, the IL text let go, every STK end
#  line, the late-binding atlases, the Settings parts, the render prep + the Start pass, the memory's room at the end); 5k3 / 5n1b / 5s3: the pics / boot / spine tracks'; kit 14.4: 5n5 the boot track's lines)
# (kit 14.2: + the README-KIT14-2 steps' per-start folders runtime/logs/k142-*/ (walk1-playmt, walk2-rowsoff, boot3a / boot3b launcher, settings4 / settings4b, m-a2 / m-b2,
#  pics1-selftest, x*-extras, if-asked); section 5k2: THE WALK's kit 14.2 lines (the picture fence's counters, the scene clip's video memory through the intro room, the
#  profiler's anchored windows, the lit draws, the fight's enemy check in game time); 5n1 / 5n2 / 5o: the boot / logic / gpu tracks' lines, the probes' RESULT lines; 5s3: kit 14.3 spine's lines;
#  5n4: kit 14.4 logic's lines -- the trigger step's dispatch, our own diagnostics, the heartbeat frames in the black box)
# (kit 14.1: + the README-KIT14-1 steps' per-start folders runtime/logs/k141-*/ (walk1-playmt, walk2-rowsoff, boot3-mtlauncher, menu4-settings, m-a1 / m-b1,
#  x1-bootoff / x2-looksoff / m-p1 / m-p2, if-asked-k141-off), and in THE WALK section the kit 14.1 lines: vitaGL's GPU memory in newlib at the checkpoints ('CP<n> vgl spill': the highest
#  'now' -- with the texture row ON it should read 0), the runtime rows ('K141 RTMEM rows', the 'k141 ilz' card reads), the Follower read once ('[spineonce]'), the render
#  rows' line; section 5n: the kit 14.1 boot lines of the launchers' host logs (the clip order, the luma clear's time, the work area))
# (kit #14: + THE WALK -- each walk step's per-start folder runtime/logs/k14-*/ (walk1-playmt ... walk5-gameaot-il8, off6-kit14off, m-a1 / m-b1, x1 / x2) and every play
#  app's host log: how far each start got (the rebirth, the swings, hits, the enemies' deaths from the engine log), how it ended (PASS / FAIL END, the FAIL MEM rule), the
#  K14 NEWLIB flags line, IL in video memory, and VIDEO MEMORY IN THE FIGHT: the lowest free vram and the highest newlib among the checkpoints (the walk steps log one every
#  500 frames: the number that decides vita/notes/kit14-integration.md R5), plus 'MISSING from pack' (the card's pack holds the intro room only))
# (kit #13: + the README's per-start folders runtime/logs/k13-*/ named by step (the Measure A/B STEPS 4-7 = m-a1 / m-b1 / m-a2 / m-b2, the
#  profiler X8, the boot-sequence / boot-screen A/Bs), cache/gxp/'s listing (the shader cache's file names and sizes), and the kit #13
#  lines -- K13 defaults (the table), [k13] (bootc's clip 2 / crossfade / Press X, walkc, basec, looks, speed), [gl] gxp cache (miss / verify /
#  hit; a refused program keeps an empty slot: its FALLBACK line says so))
# (kit #13 fix: + the VRAM pool reading at CP500: free <= total, kit13-fix.md section 6)
# (kit #11: + ux0:data/shepherd-probes/ (the hardware probes' result files: plugin-check.txt, helper-core.txt, gpu-exactness.txt +
#  gpu-exactness-gxp/, framebuffer-fetch.txt (+ any framebuffer-fetch-*.rgba), cram-bench.txt, venezia.txt when it comes) with their
#  RESULT / PASS / FAIL lines; the kit #11 lines -- K11 device defaults / K11 boot screen emblem (device), the walk's '<tag> cheap:' C heap
#  census and the shared pool's K10 POOL lines (walk: the pool is the play apps' default now), [k11] Verify Files window (device), [k11] gpu1
#  totals / pass counters (gpu1 / gpu2, only when an env file asked) -- and the README's per-start folders runtime/logs/k11-step*/ / k11-x*/)
# (kit #10: + the kit #10 lines -- K10 MEM / POOL / LADDER (memory), H8 K10 aot / K10 ilz / K10 learn (aot), [k10] io (io), [k10] learning /
#  Verify Files / Cache rows (cache), K10 boot screen / K10 IL bundle / K10 the splash's drain / K10 video / K10 BOOT anatomy (boot), K10 FP
#  (fidelity) -- the README's per-start log folders runtime/logs/k10-step*/ (each launcher start of STEPS 1-2 writes its own engine log),
#  THE BOOT TIME of the first vs the second start (STEPS 1 / 2), the learning-cache files (cache/k10index.tsv, k10-ilz-verified.tsv,
#  il/k10-ilb.ok), every aot-learn.tsv (the next build's learned list), runtime/k10-avc-refeed.off)
# (kit #9: + the kit #9 lines -- K9 GC / PIN sgen worker (lever 32), J2 kit #9 (JIT round 2), K9 unbox / K9 fast TLS (probe) / H8 fast TLS
#  survey (runtime), FP (fidelity), the physics heartbeat part / END physics workers, the title press's PASS M1, runtime/k9-avc-drain.off
#  (device) -- every cache/jit-learn*.tsv, and THE JIT A/B: each A/B start writes its engine logs to its own runtime/logs/play-ab-<n>-<arm>/
#  (README-KIT9 STEPS 2-7); the pull that holds them runs vita/jit/ab/logic_ab.py on their prof.tsv files: game logic per arm, render flat)
#
# On the Vita: VitaShell -> START -> USB, cable in. Then on the Mac:
#     ${SHEPHERD_WORK:-$HOME/shepherd-work}/kit14/kit/read-logs.sh          (waits up to 60 min for the card; "read-logs.sh 120" waits 120)
#
# It copies into ${SHEPHERD_WORK:-$HOME/shepherd-work}/devicelogs/<date-time>/:
#   - every .txt file in ux0:data/shepherd/ (kit #8: menu_gl-measure.txt, menu-aot.txt, play.txt, play-mt.txt, play-gaot.txt and the launcher
#     apps' play-mt-launcher.txt / play-gaot-launcher.txt; kit #7's too; older
#     kits' logs too, e.g. kit #5's menu_gl-measure-llvm.txt / play-mt-llvm.txt; their .prev.txt, pad.txt, env files, kit #6's
#     vita-settings.txt, kit #7's device-profile.txt and the optional JIT probe's jitprobe.txt + its jitprobe.faults / .state / .count)
#   - the folder ux0:data/shepherd/runtime/logs/ with its sub-folders: each app keeps its engine logs in its own runtime/logs/<app>/
#     (kit #6: menu_gl-measure, menu-aot, play, play-mt, play-gaot: engine.log, simstats, the TSVs,
#     audio-events.tsv ...; kit #8: the JIT app's runtime/logs/play/shepjit-traces.tsv / shepjit-aborts.tsv), so one run of read-logs.sh at
#     the end of the session collects every app's; plus ux0:data/shepherd/shots/ if any
#   - (kit #8) ux0:data/shepherd/save-backups/ (the play apps' copies of each save file before the game replaced it, + pending-restore/: a
#     backup chosen in the Restore row, kept until the next start restores it) and cache/jit-learn.tsv (the JIT app's learning cache)
#   - recent crash dumps: ux0:data/psp2core-*.psp2dmp changed in the last 3 days (into coredumps/)
#   - card-manifest.txt: every file under ux0:data/shepherd/ with its size and time (a listing only, nothing read; it includes cache/: the
#     shader cache and the hook list the apps write) + the free space
# then prints the result lines of each app's log (kit #6: the Derived DLL each app loaded, flagged when not loaded or not the kit's,
# step 5b; kit #5: the H8 runtime line, H1 stacks / H2 IL pool, the STK stack-watch lines, the TOUCH
# lines; engine: [gl] gxp cache, [jsonbake] catalog bake, [Icall] hook list, [blackgc], the boot GC, [sim] startup, the long frames after
# the Main Menu = Settings open / close, Credits, New Game; revision 2: Credits from the HOST log -- its opening time and what happened
# after circle closed it -- because STEP 4's second start overwrites the Credits start's engine log), and adds this pull's runs to the
# version-by-version numbers in the repo
# (vita/tools/perf_history.py add -> vita/perf-history.tsv + .md; it reads the copied folder on the Mac, never the card) with a short
# "vs last version" comparison. It NEVER ejects the card and NEVER writes, deletes or changes anything on it: it only reads.
# Like push-kit.sh it uses only the MEMORY CARD (VitaShell/ + app/ + data/ at its root, no gc/); a mounted game card (cartridge) is named
# and ignored (revision 2: a cartridge is any volume with app/ and no VitaShell/ that also has gc/ or license/ OR an app/<TITLE ID>
# folder such as app/PCSE00089 -- before, one showing only app/ was ignored without a word).
# (Template: vita/tools/read-logs.sh in the repo = device kit #8's script (kit #5's + kit #6's + kit #7's + kit #8's run order and lines); copy
#  it into each new kit and update its kit lines. SHEPHERD_REPO = the repo checkout, default ${SHEPHERD_REPO:-$HOME/src/shepherd}.)
# (kit #8: the perf-history step adds EVERY pull folder of the devicelogs parent, not only this one -- the same run is never counted twice --
#  so a pull that was copied by hand, renamed or whose perf step failed (kit #7's extras pull) is counted at the next pull.)
set -u
WAIT_MIN=${1:-60}
O=${SHEPHERD_DEVICELOGS:-${SHEPHERD_WORK:-$HOME/shepherd-work}/devicelogs}/$(date +%Y%m%d-%H%M%S)
is_card() { [[ -d $1/VitaShell && -d $1/app && -d $1/data && ! -e $1/gc ]]; }
is_cart() { [[ ! -d $1/VitaShell && -d $1/app ]] || return 1; [[ -d $1/gc || -d $1/license ]] && return 0
  local t=($1/app/[A-Z][A-Z][A-Z][A-Z][0-9][0-9][0-9][0-9][0-9](N/)); (( ${#t} )); }
echo "read-logs.sh (Shepherd device kit #13): waiting up to $WAIT_MIN min for the Vita's MEMORY CARD (VitaShell: START -> USB)"
end=$(( $(date +%s) + WAIT_MIN * 60 )); V=; typeset -A told
while [[ $(date +%s) -lt $end ]]; do
  cands=()
  for d in /Volumes/*(N/); do
    if is_card "$d"; then cands+=("$d")
    elif is_cart "$d"; then
      (( ${+told[$d]} )) || { told[$d]=1
        echo "   NOT the memory card: $d looks like a Vita GAME CARD (cartridge: $(ls "$d/app" 2>/dev/null | head -3 | tr '\n' ' ')in app/, no VitaShell/). Nothing is read from it."
        echo "   On the Vita: VitaShell -> START -> Settings -> USB device -> \"Memory Card\", then START -> USB again. (Still waiting.)"; }
    fi
  done
  if (( ${#cands} == 1 )); then V=${cands[1]}; break; fi
  if (( ${#cands} > 1 )); then echo "STOP: more than one volume looks like a Vita memory card: ${cands[*]}"; exit 1; fi
  sleep 2
done
[[ -n $V ]] || { echo "STOP: no Vita memory card within $WAIT_MIN min"; exit 1; }
D=$V/data/shepherd
[[ -d $D ]] || { echo "STOP: $V has no data/shepherd folder"; exit 1; }
mkdir -p "$O"
echo "card at $V -> $O"

# 1. every top-level .txt of ux0:data/shepherd (the apps' logs, .prev logs, state and env files)
n=0; for f in "$D"/*.txt(N); do [[ ${f:t} == ._* ]] && continue; cp -p "$f" "$O/" && n=$((n + 1)); done
echo "   $n .txt file(s) from ux0:data/shepherd/"
# (kit #7) the optional JIT probe's side files (jitprobe.txt is one of the .txt above): the tests a launch died in (faults), the last test
#  entered (state), the launch counter (count)
for f in "$D"/jitprobe.{faults,state,count}(N); do cp -p "$f" "$O/" && echo "   ${f:t} (kit #7: the JIT probe's)"; done
# 2. runtime/logs (engine.log, simstats, TSVs, icall lists ...) and screenshots if any were asked for
[[ -d $D/runtime/logs ]] && { mkdir -p "$O/runtime"; rsync -rt --exclude='._*' "$D/runtime/logs" "$O/runtime/" && echo "   runtime/logs/: $(find "$O/runtime/logs" -type f | wc -l | tr -d ' ') file(s) (per app: $(cd "$O/runtime/logs" && for a in *(N/); do echo -n "$a "; done))"; }
[[ -d $D/shots ]] && { rsync -rt --exclude='._*' "$D/shots" "$O/" && echo "   shots/: $(find "$O/shots" -type f | wc -l | tr -d ' ') file(s)"; }
# (kit #7) the measurement app's device probes write their storage results here (the device profile, device-profile.txt, is one of the .txt above)
[[ -d $D/probes ]] && { rsync -rt --exclude='._*' "$D/probes" "$O/" && echo "   probes/: $(find "$O/probes" -type f | wc -l | tr -d ' ') file(s) (kit #7: the storage read test)"; }
# (kit #8, integration review) save-backups/: the play apps' backups of each save file (read only, like probes/; before, the listing in 5e
#  looked for a folder nothing copied); cache/jit-learn.tsv: the JIT app's learning cache (which hot loops it compiled at once on the 2nd start)
[[ -d $D/save-backups ]] && { rsync -rt --exclude='._*' "$D/save-backups" "$O/" && echo "   save-backups/: $(find "$O/save-backups" -type f | wc -l | tr -d ' ') file(s) (kit #8: the 5 newest per save file + pending-restore/)"; }
# (kit #9) every JIT learning list: jit-learn.tsv (kit #8's name) and the A/B arms' / lockstep start's own (jit-learn-k9.tsv, -k8, -k9d0, -lockstep)
for jl in "$D"/cache/jit-learn*.tsv(N); do [[ ${jl:t} == ._* ]] && continue; mkdir -p "$O/cache"; cp -p "$jl" "$O/cache/" && echo "   cache/${jl:t} (the JIT app's learning cache, $(grep -vc '^#' "$O/cache/${jl:t}") row(s))"; done
# (kit #10) the learning caches' small text files: the index (what each entry is, its size and last use), the compressed-IL stamps (every
#  managed-ilz/ DLL checked against its original once), the IL bundle's .ok (the bundle verified on this card), the boot screen's length
for kf in cache/k10index.tsv cache/k10-ilz-verified.tsv cache/il/k10-ilb.ok cache/boot/k10-bootscreen.txt; do
  [[ -f $D/$kf ]] || continue; mkdir -p "$O/${kf:h}"; cp -p "$D/$kf" "$O/$kf" && echo "   $kf (kit #10: $(grep -vc '^#' "$O/$kf") line(s))"
done
# (kit #13) the shader cache's folder: the listing only (the .gxpc files are the console's own compiled shaders: not copied)
if [[ -d $D/cache/gxp ]]; then
  mkdir -p "$O/cache/gxp"; ls -l "$D/cache/gxp" > "$O/cache/gxp/LISTING.txt" 2>/dev/null
  echo "   cache/gxp/: $(ls "$D/cache/gxp" | grep -c '\.gxpc$') program set(s) cached (kit #13: listing only)"
fi
# (kit #11) the hardware probes' result files: ux0:data/shepherd-probes/ (outside ux0:data/shepherd/: each probe VPK writes only there)
P2=$V/data/shepherd-probes
[[ -d $P2 ]] && { rsync -rt --exclude='._*' "$P2" "$O/" && echo "   shepherd-probes/: $(find "$O/shepherd-probes" -type f | wc -l | tr -d ' ') file(s) (kit #11: the hardware probes: $(cd "$O/shepherd-probes" && for f in *.txt(N); do echo -n "${f:r} "; done))"; } || echo "   ux0:data/shepherd-probes/: not on the card (no probe run yet)"
# 3. recent crash dumps (the Vita writes them to ux0:data/)
cores=("$V"/data/psp2core-*.psp2dmp(N.m-3))
if (( ${#cores} )); then mkdir -p "$O/coredumps"; for c in $cores; do cp -p "$c" "$O/coredumps/"; done; echo "   coredumps/: ${#cores} crash dump(s) from the last 3 days"
else echo "   no crash dumps from the last 3 days"; fi
# 4. what is on the card now (listing only)
{ echo "# ux0:data/shepherd on $(date '+%Y-%m-%d %H:%M:%S'): size<TAB>mtime<TAB>path"; df -k "$V" | tail -1 | awk '{print "# card free: " int($4/1024) " MiB of " int($2/1024) " MiB"}'
  (cd "$D" && find . -type f ! -name '._*' -print0 | xargs -0 stat -f '%z%t%Sm%t%N' -t '%Y-%m-%d %H:%M:%S' | sed 's#\./##' | sort -t$'\t' -k3); } > "$O/card-manifest.txt"
echo "   card-manifest.txt: $(grep -vc '^#' "$O/card-manifest.txt") files listed; $(sed -n 2p "$O/card-manifest.txt" | sed 's/^# //')"
echo "   cache/ on the card (kit #5: the catalog bake, the shader cache, the hook list): $(awk -F'\t' '$3 ~ /^cache\// {print $3 " (" $1 " B)"}' "$O/card-manifest.txt" | tr '\n' ' ')"

[[ -f $O/vita-settings.txt ]] && echo "   vita-settings.txt (kit #6: the PS Vita Settings rows' saved choices): $(grep -v '^#' "$O/vita-settings.txt" | tr -d '\r' | tr '\n' ' ')"

# 5. the result lines
echo
echo "== result lines (full logs in $O)"
show() { local f=$O/$1; shift; [[ -f $f ]] || return; echo "--- ${f:t} ($(wc -l < "$f" | tr -d ' ') lines, $(stat -f '%Sm' -t '%m-%d %H:%M' "$f"))"; grep -E "$@" "$f" | cut -c1-260 | tail -${SHOW_N:-12}; }
show probe.txt '^(CLK|GPU vglInit|GPU individual|GPU batched|SUMMARY|DONE|FAIL)'
# (kit #7, OPTIONAL X3) the JIT probe, SHPD00040: every launch's header, the owner's go / decline, each test's verdict line, done / STOPPED
SHOW_N=60 show jitprobe.txt '^(=== |WAITING|owner |console:|4th core|block:|second block|nested open|exec while open|\[|NOTE|STOPPED|TIMEOUT)'
show gldiag.txt '^(===|RUN variant|vglInitExtended ->|PASS variant|FAIL|STALL|END variant)'
show hello-diag.txt '^(BEGIN|CLK|M99|PASS|FAIL|STALL nothing)'
# (kit #5: H8 runtime = the AOT->interpreter call-info cache (lever 20) ON / OFF; H1 stacks + H2 IL pool = the memory work (thread stacks,
#  the 4 MiB IL pool = newlib room); STK = the stack watch: the Mono thread's deepest use at the GL programs / CP0 / the end;
#  kit #6: H1 stacks = the sizes from kit #5's STK lines (IL pool 10 MiB), H1 frame clock = the Devolver splash's re-base of the scripted
#  frames (+376 on the frame clock, the measurement apps), H1 engine arguments (the default, re-based) = boot 1836)
K5H='H8 runtime|H1 stacks|H1 frame clock|H1 engine arguments \(the default|H2 partition|H2 IL pool|STK (watch|gl-programs|cp0)|STK end|K7 (BOOT|black box (NOT )?written|first-call trace|sampler|TEST)'
# (kit #7 measure: K7 BOOT = the boot numbers of that start -- time to splash, the splash, work left after the splash, total; K7 black
#  box written = a FAIL END / STALL / fatal wrote runtime/logs/<app>/blackbox.txt (NOT written = that dump was skipped: the line says why);
#  K7 first-call trace (H11 / FAIL END) / sampler = the opt-in profiler)
SHOW_N=16; for x in menu.txt menu-aot.txt menu-diag.txt; do show $x "^(BEGIN|CLK|PHASE #17|PASS|FAIL|WARN LIMIT|STALL|OOM|$K5H)"; done; SHOW_N=12
for x in menu_gl.txt menu_gl_audio.txt; do show $x '^(BEGIN|CLK|G0|G1 |FAIL|WARN LIMIT|STALL|PASS M1|PASS END|FAIL END|A0|A1)'; done
# the measurement app (kit #6: LLVM by default; kit #5's A/B partner SHPD00191 is not part of kit #6, its log is shown if present)
SHOW_N=20; for x in menu_gl-measure.txt menu_gl-measure-llvm.txt; do show $x "^(BEGIN|CLK start|T0|G1 vgl|FAIL|WARN LIMIT|STALL|PASS M1|PASS END|FAIL END|$K5H)"; done; SHOW_N=12
# (kit #3 revision 2: FAIL MEM = the memory guard ended the session cleanly; PAD = what the firmware's pad buffer gives + latched taps;
#  WARN newlib / WARN MT = the newlib watch and the MT end guard)
# (kit #4: the game-AOT play app SHPD00095, play-gaot.txt: its H7 line says whether the game modules were registered; H1 env = what
#  env_play.txt set (kit #5: should be none); C3 = the 4th core open or not; TAI = the owner's taiHEN plugins by name; GCG = the pause-menu
#  GC governor)
# (kit #5: TOUCH = the front touch panel: its set-up, what sceTouchPeek returns, the first contacts / latched taps, the TOUCH end line;
#  play-mt-llvm.txt = kit #5's LLVM A/B app SHPD00192 (not in kit #6); play-mt.prev.txt = STEP 4's first start (Credits); kit #6:
#  play-gaot.prev.txt = STEP 5's first start (the PS Vita rows changed))
# (kit #6 toggles: CLK k6 = Settings > Graphics > CPU Speed asked for a clock, with the clock read back; C3 k6 + PIN ... (k6: 4th CPU Core
#  On|Off) = the 4th CPU Core row moved the latency-tolerant workers)
PLAYLOGS=(play.prev.txt play.txt play-mt.prev.txt play-mt.txt play-gaot.prev.txt play-gaot.txt play-mt-launcher.prev.txt play-mt-launcher.txt play-gaot-launcher.prev.txt play-gaot-launcher.txt play-mt-llvm.txt)
SHOW_N=64; for x in $PLAYLOGS; do show $x "^(BEGIN|CLK start|CLK k6|T0|H1 multicore|H1 memory guard|H1 env|H7 game AOT|C3|TAI|PIN|GCG|G1 vgl|A0|A1|PAD read|TOUCH (front|off|read|end|sceTouchPeek|tap)|FAIL|WARN LIMIT|WARN newlib|WARN MT|STALL|PASS M1|PASS END|FAIL END|END audio|$K5H)"; done; SHOW_N=12
for x in $PLAYLOGS; do [[ -f $O/$x ]] && { echo "--- ${x}: the last heartbeat (frame time, newlib slope, fixed steps, audio clock)"; grep '^P f=' "$O/$x" | tail -1 | cut -c1-760; }; done
# (kit #12 compare audit, 2026-11-04) WHICH SCREEN each start's [sim] window (frames 1301-1400) covered -- kit #11's X2 window was the title
#  screen and STEP 7's the menu buttons, and the "+11 % menu render" between them was the screen. One line per run: title / menu / mixed /
#  other, the selected button's index, the draws, the menu watch's presses near the window, the clock at the window, the env switches, and
#  the mean without the press / GC frames. Compare two windows ONLY when both say the same screen at the same clock
#  (vita/tools/perf_history.py ab <A> <B> does it, and finds the same-screen frames two runs share when their windows differ).
PHW=${SHEPHERD_REPO:-${SHEPHERD_REPO:-$HOME/src/shepherd}}/vita/tools/perf_history.py
[[ -f $PHW ]] && { echo "--- the [sim] windows' screens (perf_history.py window):"; python3 "$PHW" window "$O" 2>/dev/null | cut -c1-400; }
# (kit #5 revision 2) Credits, from the HOST log of every play start that opened it (STEP 4's first start = play-mt.prev.txt, or play-mt.txt
#  when read-logs.sh ran between STEP 4's two starts): the engine log of that start is overwritten by the next start of the same app, so the
#  host log is where its numbers are. "opening" = the host clock from the last host line before the press to the menu's answer
#  ('Credits' -> 'Scrollbar'): the Credits load plus the few normal frames before the press (the frames are printed); the frames right
#  after the answer can still be slow (vlx 00098: 3 frames, 2.1 s), as in kit #4's ~28-29 s, which were taken the same way. "after circle" = the
#  menu's answer to circle ('Scrollbar' -> 'Credits'), then where the log goes: on to its END line, or it just stops (kit #4 on the device:
#  both Play starts that opened Credits stopped there, between the circle press and ~1 s after the menu came back; cause not known).
credits() { local f=$O/$1; [[ -f $f ]] && grep -q "'Credits' -> 'Scrollbar'" "$f" || return 0
  echo "--- $1: Credits (host clock)"
  awk -v op="'Credits' -> 'Scrollbar'" -v cl="'Scrollbar' -> 'Credits'" '
    function after(s, key) { if (!match(s, key "[0-9.]+")) return -1; return substr(s, RSTART + length(key), RLENGTH - length(key)) + 0 }
    /^(P|M1|CP[0-9a-z]+) f=[0-9]+ wall=[0-9.]+s/ { f = after($0, "f="); w = after($0, "wall="); clocked = 1 }
    !/^(P|M1|CP[0-9a-z]+) f=[0-9]+ wall=[0-9.]+s/ { clocked = 0 }
    $1 == "M1" && index($0, op) { printf "   opening (press -> the menu answer, taken as kit #4 ~28-29 s were): about %.1f s (host line f%d %.1f s -> answer f%d %.1f s, %d frame(s))\n", w - lw, lf, lw, f, w, f - lf; opened++ }
    $1 == "M1" && index($0, cl) { printf "   after circle: the menu answered at f%d, %.1f s\n", f, w; closed++; cw = w }
    /^(PASS|FAIL) END/ { endl = substr($0, 1, 120) }
    clocked { lf = f; lw = w }
    END {
      if (!opened) exit
      if (!closed) printf "   after circle: no answer to circle in the host log (Credits not closed, or the log stopped first); last host clock f%d, %.1f s\n", lf, lw
      else printf "   the log goes on to f%d, %.1f s (%.1f s after the answer to circle)\n", lf, lw, lw - cw
      if (endl != "") print "   END line: " endl
      else print "   NO END line: the log just stops (the app closed by itself, a freeze, or the PS button -- the owner knows which)"
    }' "$f"
}
for x in play.txt play-mt.prev.txt play-mt.txt play-gaot.txt play-mt-launcher.txt play-mt-llvm.txt; do credits $x; done
# the engine logs: kit #8's run order (README-KIT8.txt) names each folder's STEP (the engine log is the app's LAST start since the last pull:
# an extra, when the owner ran one, replaces the main step's -- its host log then is the .prev.txt). In the PLAY apps the [sim] window is frames 1301-1400
# of the session, wherever the owner was then (the README's 2 idle minutes cover it); compare their ms/frame with 00099's only together
# with the fixed steps per frame ([time] wall clock line, P lines' "fixed:"), the play clock runs ~4x more FixedUpdates.
# (kit #5: [gl] gxp cache = the shader cache: STEP 1 "miss ... written", STEP 3 "verify -- 8 of 8 ... byte-identical", from STEP 4 "hit";
#  [jsonbake] = the catalog bake ("the catalog came from the bake"); [Icall] hook list = the hook-list cache; [blackgc] = the black-frame
#  GC at the Main Menu transition (mode scene); the long frames = every frame over 1 s after the Main Menu arrived (simstats-frames.tsv):
#  Settings open / close, Credits open, the New Game load)
for a in ${${(f)"$(cd $O/runtime/logs 2>/dev/null && print -l k15-*(N/) k144-*(N/) k143-*(N/) k142-*(N/) k141-*(N/) k14-*(N/) k13-*(N/) k12-*(N/) k11-step*(N/) k11-x*(N/) k10-step*(N/))"}} menu_gl-measure menu-aot play play-mt play-gaot play-mt-launcher play-gaot-launcher ${${(f)"$(cd $O/runtime/logs 2>/dev/null && print -l play-ab-*(N/))"}} menu_gl-measure-llvm play-mt-llvm play-gaot-readahead; do
  e=$O/runtime/logs/$a/engine.log; [[ -f $e ]] || continue
  case $a in
    k15-step0*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 0 (REQUIRED, first), Play MT (00098): JIT eviction's stress arm in LOCKSTEP (evict EV4L: every trace checked against the interpreter, eviction forced every 100 frames; Spine in its exact order) -- 5k7 prints J2's MISMATCHES / on a first run";;
    k15-walk1*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 1, THE WALK on Play MT (00098) with every kit 15 default (+ the profiler's windows; a Settings visit at the Main Menu: memdive MD1)";;
    k15-walk2*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 2, the same walk with every kit 15 row OFF (= kit 14.4 on this build; the JIT on), to the fight room: the A/B of every kit 15 row";;
    k15-walk3*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 3, the walk with JIT eviction OFF (SHEPHERD_JIT_EVICT=0; evict EV2): the block's use against STEP 1's";;
    k15-boot5a*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 5a, the MT launcher (00193) boot with the logos row OFF (SHEPHERD_K15_LOGOS=0 = kit 14.4's order)";;
    k15-boot5b*) echo "--- runtime/logs/$a/engine.log = kit 15 STEP 5b, the MT launcher (00193) boot with the engine's boot during the logos (the kit 15 default): K7 BOOT TOTAL against 5a";;
    k15-x*) echo "--- runtime/logs/$a/engine.log = kit 15 optional extra ${a#k15-} (README-KIT15.txt)";;
    k15-*) echo "--- runtime/logs/$a/engine.log = kit 15 step / arm ${a#k15-} (README-KIT15.txt)";;
    k144-walk1*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 1, THE WALK on Play MT (00098) with every kit 14.4 default (+ the profiler's windows): the native drawing prep, the dispatch lists, the trigger step, the heartbeat at the render join, the lit decisions kept, the post path, Spine on the game's own schedule, the object diet, run-once code let go, the boot rows, the route read ahead, the sphere / menu text fixes, the clip's pace";;
    k144-walk2*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 2, the same walk with every kit 14.4 row OFF (= kit 14.3 on this build) to the fight room: the A/B of every 14.4 row in the same windows";;
    k144-m-a*|k144-m-b*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 3 ${a#k144-}: THE IDLE-MENU FPS CHECK on Measure (00099; a = the kit 14.4 defaults, b = every kit 14.4 switch off = kit 14.3): the [sim] window 1677-1776";;
    k144-settings3c*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 3c, game AOT (00095) Settings x3 with every kit 14.4 default: six profiler windows (three opens, three closes) against 14.3's 5a; the menu text fix's re-check line";;
    k144-boot4a*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 4a, the MT launcher (00193) boot + New Game with the kit 14.4 boot and load rows OFF (SHEPHERD_K144_BOOT=0 SHEPHERD_K144_RUNONCE=0)";;
    k144-boot4b*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 4b, the MT launcher (00193) boot + New Game with the kit 14.4 boot and load rows ON: K7 BOOT TOTAL and the intro's load against 4a";;
    k144-walk5a*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 5a, the walk with game code (the IL pool) in cached video memory (SHEPHERD_K10_IL_VRAM_MB): the A arm of the owner's A/B (5k6 prints the pair)";;
    k144-walk5b*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 5b, the same walk with the IL pool in main memory (as shipped): the B arm (5k6 prints the pair)";;
    k144-clip6*) echo "--- runtime/logs/$a/engine.log = kit 14.4 STEP 6 ${a#k144-}: the clip test on Play MT (a = kit 14.3's player + a 1 s long frame at the logo's frame 40 + the decoder test; b = kit 14.4's pace, the same long frame): the host log's K144 clip / CLIPTEST lines decide";;
    k144-x*) echo "--- runtime/logs/$a/engine.log = kit 14.4 optional / if-asked extra ${a#k144-} (README-KIT14-4.txt)";;
    k144-if-asked*) echo "--- runtime/logs/$a/engine.log = kit 14.4 if-asked arm: every kit 14.4 switch off (only run when asked)";;
    k144-*) echo "--- runtime/logs/$a/engine.log = kit 14.4 step / arm ${a#k144-} (README-KIT14-4.txt)";;
    k143-walk1*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 1, THE WALK on Play MT (00098) with every kit 14.3 default (aligned picture copies, the crown clip's memory taken early, the dialogue icons, the IL text let go, the Start pass, the render prep on the spare cores, Spine on the spare cores in the original order, the catalog file) + kit 14.2's profiler windows (the Pause Menu at the altar, the intro room, the fight room)";;
    k143-walk2*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 2, the same walk with every kit 14.3 row OFF (= kit 14.2 on this build) to the fight room: the A/B of every 14.3 row in the same windows";;
    k143-walk3*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 3, the walk with the render prep's CHECK on the real cores (SHEPHERD_K143_PREP=check, the workers in every chunk) + the lit zone's split rows: the [k143] render prep check line (N compared, 0 differ wanted)";;
    k143-boot4a*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 4a, the MT launcher (00193) boot with the kit 14.3 boot rows OFF (SHEPHERD_K143_BOOT=0: the catalog built here, kit 14.2's launcher order)";;
    k143-boot4b*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 4b, the MT launcher (00193) boot with the kit 14.3 boot rows ON (the catalog file, the engine behind the logos): against 4a";;
    k143-settings5b*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 5b, game AOT (00095) Settings x3 with the kit 14.3 ui rows OFF (SHEPHERD_K143_UI=0): the [k12] parts and the windows against 5a";;
    k143-settings5*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 5a, game AOT (00095) Settings x3 with every kit 14.3 default (the PS Vita tab's ordered walks): six profiler windows (three opens, three closes)";;
    k143-m-a*|k143-m-b*) echo "--- runtime/logs/$a/engine.log = kit 14.3 STEP 6 ${a#k143-}: THE IDLE-MENU FPS CHECK on Measure (00099; a = the kit 14.3 defaults, b = every kit 14.3 switch off = kit 14.2): the [sim] window 1677-1776";;
    k143-x*) echo "--- runtime/logs/$a/engine.log = kit 14.3 optional / if-asked extra ${a#k143-} (README-KIT14-3.txt)";;
    k143-if-asked*) echo "--- runtime/logs/$a/engine.log = kit 14.3 if-asked arm: every kit 14.3 switch off (only run when asked)";;
    k143-*) echo "--- runtime/logs/$a/engine.log = kit 14.3 step / arm ${a#k143-} (README-KIT14-3.txt)";;
    k142-walk1*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 1, THE WALK on Play MT (00098) with every kit 14.2 default (the chunked pack, the bake, the scene clip, the lit draws on the render thread, Rewired, the picture fence ...) + the profiler's anchored windows (the Pause Menu at the altar, the intro room, the fight room): New Game -> the intro -> the deal -> the scene clip -> the rebirth -> the first fight (stand still ~20 s first); the FIRST GL start after the install (the shader cache's per-program reuse)";;
    k142-walk2*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 2, the same walk with every kit 14.2 row OFF (= kit 14.1's walk on this build; the shader cache per program stays: warm) to the fight room's arrival: the A/B for the picture fence, the lit draws, Rewired / the trigger step / the clock lines, the chunked pack, the bake, the scene clip";;
    k142-boot3a*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 3a, the MT launcher (00193) boot with the kit 14.2 boot rows OFF by their own switches (SHEPHERD_K142_OVERLAP=0 SHEPHERD_K10_PACK=0 SHEPHERD_K142_CATALOG=0); the shader cache's one check of the new program lands here (its [gl] line's ms: subtract it)";;
    k142-boot3b*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 3b, the MT launcher (00193) boot with the kit 14.2 boot rows ON (the partition behind the logos, the chunked pack, the catalog worker), warm: K142 boot steps, K7 BOOT TOTAL against 3a";;
    k142-settings4b*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 4b, game AOT (00095) Settings x3 with the multiply-blend row OFF (SHEPHERD_K142_MODGRAB=0): the screenshots against STEP 4's";;
    k142-settings4*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 4, game AOT (00095) Settings x3 with screenshots, the multiply blend's self-test (auto) and the open / close profiled (press:Cross#2 / press:Circle windows)";;
    k142-m-a*|k142-m-b*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 5 ${a#k142-}: THE IDLE-MENU FPS CHECK on Measure (00099; a = the kit 14.2 defaults, b = every kit 14.2 switch off = kit 14.1): the [sim] window 1677-1776";;
    k142-pics1*) echo "--- runtime/logs/$a/engine.log = kit 14.2 STEP 6b, the picture self-test on Play MT (00098: SHEPHERD_K142_PICTEST=150,quit): the '[k142] pictest' lines, the probes, END vgl xfer / swaps";;
    k142-x*) echo "--- runtime/logs/$a/engine.log = kit 14.2 optional extra ${a#k142-} (README-KIT14-2.txt)";;
    k142-if-asked*) echo "--- runtime/logs/$a/engine.log = kit 14.2 if-asked arm: every kit 14.2 switch off (only run when asked)";;
    k142-*) echo "--- runtime/logs/$a/engine.log = kit 14.2 step / arm ${a#k142-} (README-KIT14-2.txt)";;
    k141-walk1*) echo "--- runtime/logs/$a/engine.log = kit 14.1 STEP 1, THE WALK on Play MT (00098) with every kit 14.1 default (+ the profiler's intro-room window): New Game -> the intro -> the deal -> the rebirth -> the first fight";;
    k141-walk2*) echo "--- runtime/logs/$a/engine.log = kit 14.1 STEP 2, the same walk on Play MT (00098) with the kit 14.1 walk rows OFF: memory (TEXMEM, RTMEM, SPINE_ONCE) AND render (RENDER) = kit 14's walk; vgl spill logging stays on (expected red around the rebirth's load, as P1)";;
    k141-boot3*) echo "--- runtime/logs/$a/engine.log = kit 14.1 STEP 3, the boot look on the MT launcher (00193): the logo clip first, then Devolver (the clip lines are in play-mt-launcher.txt)";;
    k141-menu4*) echo "--- runtime/logs/$a/engine.log = kit 14.1 STEP 4, the Main Menu + Settings look on game AOT (00095): the see-through backdrop and its ink edge";;
    k141-m-a*|k141-m-b*) echo "--- runtime/logs/$a/engine.log = kit 14.1 STEP 5 ${a#k141-}: THE IDLE-MENU FPS CHECK on Measure (00099; a = the kit 14.1 defaults, b = every kit 14.1 switch off = kit 14): the [sim] window 1677-1776";;
    k141-x1*) echo "--- runtime/logs/$a/engine.log = kit 14.1 X1, the MT launcher (00193) with the boot rows OFF (SHEPHERD_K141_BOOT=0 = kit 14's boot: Devolver first, the old red clear)";;
    k141-x2*) echo "--- runtime/logs/$a/engine.log = kit 14.1 X2, game AOT (00095) with the looks rows OFF (kit 14's Settings panel and crowd)";;
    k141-m-p1*|k141-m-p2*) echo "--- runtime/logs/$a/engine.log = kit 14.1 X3 / X4 ${a#k141-}: the menu PROFILE on Measure (00099), p1 = drawing rows on, p2 = SHEPHERD_K141_RENDER=0";;
    k141-if-asked*|k141-off*) echo "--- runtime/logs/$a/engine.log = kit 14.1 if-asked arm: every kit 14.1 switch off (only run when asked)";;
    k141-*) echo "--- runtime/logs/$a/engine.log = kit 14.1 optional / arm ${a#k141-} (README-KIT14-1.txt)";;
    k14-walk1*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 1, THE WALK on Play MT (00098) as shipped (IL in video memory off): the owner plays New Game -> the intro -> the altar -> the deal -> the rebirth -> the first fight";;
    k14-walk2*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 2, the walk on game AOT (00095) as shipped (VLX: memory runs out between the death scene and the rebirth)";;
    k14-walk3*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 3, the walk on the MT launcher (00193) as shipped (VLX: 2 of 3 end in the fight)";;
    k14-walk4*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 4, the walk on the game-AOT launcher (00194) as shipped (VLX: ends before the fight)";;
    k14-walk5*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 5, THE CACHED-IL ARM: the walk on game AOT (00095) with 8 MiB of IL in video memory (VLX: passes; the video memory decides)";;
    k14-off6*) echo "--- runtime/logs/$a/engine.log = kit #14 STEP 6, THE OFF ARM on Play MT (00098): every kit 14 env switch off = kit 13.1's way (expected: a red END at the intro's load)";;
    k14-m-a*|k14-m-b*) echo "--- runtime/logs/$a/engine.log = kit #14 STEPS 7-8 / X3-X4 ${a#k14-}: THE IDLE-MENU FPS CHECK on Measure (00099; a = as shipped, b = every kit 14 env switch off): the [sim] window 1677-1776";;
    k14-*) echo "--- runtime/logs/$a/engine.log = kit #14 optional / arm ${a#k14-} (README-KIT14.txt)";;
    k13-step01*) echo "--- runtime/logs/$a/engine.log = kit #13 STEP 1, the MT launcher (00193), the FIRST start after the kit: the boot sequence (clip 2), the crossfade, Press X (touch + rear swallowed), New Game; the 19-program gxp miss";;
    k13-step02*) echo "--- runtime/logs/$a/engine.log = kit #13 STEP 2, Play MT (00098): Press X on an eboot app, the Main Menu look, Settings + Verify Files (MASKFIX); the gxp verify";;
    k13-step03*) echo "--- runtime/logs/$a/engine.log = kit #13 STEP 3, Play MT (00098) with SHEPHERD_K13_SDF=1: the owner's small-text LOOK (its own program set: a gxp miss)";;
    k13-m-a*|k13-m-b*) echo "--- runtime/logs/$a/engine.log = kit #13 STEPS 4-7 ${a#k13-}: THE IDLE-MENU A/B on Measure (00099; a = as shipped, b = every kit #13 switch off): the [sim] window 1677-1776";;
    k13-m-prof*) echo "--- runtime/logs/$a/engine.log = kit #13 optional X8, Measure profiled (SHEPHERD_K7_PROF window 1677:1776): read with vita/tools/k13_idle_profile.py";;
    k13-ab-bootseq-*) echo "--- runtime/logs/$a/engine.log = kit #13 STEPS 8-11 A/B boot sequence ${a#k13-ab-bootseq-} (00193; a = as shipped, b = SHEPHERD_K12_BOOTSEQ=0; the pad ab-menu, ends at m+700): compare K7 TOTAL + phases";;
    k13-ab-bootscreen-*) echo "--- runtime/logs/$a/engine.log = kit #13 STEPS 12-15 A/B boot screen ${a#k13-ab-bootscreen-} (00095; a = the loading screen + crossfade, b = SHEPHERD_K10_BOOTSCREEN=0; the pad ab-menu): compare K7 TOTAL + phases";;
    k13-step16*) echo "--- runtime/logs/$a/engine.log = kit #13 STEP 16, the JIT app (00097) as shipped: its MEM start line (the 320..321 straddle)";;
    k13-*) echo "--- runtime/logs/$a/engine.log = kit #13 optional / arm ${a#k13-} (README-KIT13.txt)";;
    k12-step01*|k12-step21*) echo "--- runtime/logs/$a/engine.log = kit #12 ${a#k12-}: Measure (00099) as shipped, the session control (STEP 1 first, STEP 21 last)";;
    k12-step02*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 2, the MT launcher (00193), the FIRST start after the kit: the boot sequence, the loading screen look, Press X, New Game";;
    k12-step07*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 7, game AOT (00095): the PS Vita tab, Verify Files at its new place";;
    k12-step12*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 12, Play MT (00098) as shipped, New Game (before the cleanup A/B)";;
    k12-step19*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 19, the JIT app (00097) as shipped";;
    k12-step20*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 20, the game AOT launcher (00194), New Game (the boot sequence)";;
    k12-ab-bootseq-*) echo "--- runtime/logs/$a/engine.log = kit #12 A/B boot sequence ${a#k12-ab-bootseq-} (00193; a = as shipped, b = SHEPHERD_K12_BOOTSEQ=0; the pad ab-menu, ends at m+700): compare K7 TOTAL + phases";;
    k12-ab-vpkilz-*) echo "--- runtime/logs/$a/engine.log = kit #12 A/B compressed code ${a#k12-ab-vpkilz-} (00095; a = as shipped, b = SHEPHERD_K12_VPKILZ=0; the pad ab-menu): compare K7 TOTAL + phases, newlib";;
    k12-ab-cleanup-*) echo "--- runtime/logs/$a/engine.log = kit #12 A/B scene-change cleanup ${a#k12-ab-cleanup-} (00098; a = as shipped, b = SHEPHERD_K12_INTRO=0; the pad ab-newgame): the [k12] scene change lines, GC heap at the quotes";;
    k12-m-*) echo "--- runtime/logs/$a/engine.log = kit #12 STEP 17 / 18 ${a#k12-}: Measure (00099), the B part (A = STEPS 1 + 21: k12-step01-measure / k12-step21-measure)";;
    k12-x*|k12-if-*) echo "--- runtime/logs/$a/engine.log = kit #12 optional ${a#k12-} (README-KIT12.txt)";;
    k11-step1*) echo "--- runtime/logs/$a/engine.log = kit #11 STEP 1, Play MT launcher (00193), the FIRST start after the kit: the logos, the boot loading screen (one emblem of the card's set, drawn at random), New Game";;
    k11-step2*) echo "--- runtime/logs/$a/engine.log = kit #11 STEP 2, Play MT launcher (00193), the SECOND start (the learning caches in use), New Game";;
    k11-step4*) echo "--- runtime/logs/$a/engine.log = kit #11 STEP 4, the JIT app (00097) with the white-panels fix (SHEPHERD_K11_WATERCOLOR=1): Verify Files";;
    k11-step6*) echo "--- runtime/logs/$a/engine.log = kit #11 STEP 6, Play MT (00098), the PLAYER BUILD (B; STEP 5 = A = runtime/logs/play-mt/)";;
    k11-x*) echo "--- runtime/logs/$a/engine.log = kit #11 optional extra ${a#k11-} (README-KIT11.txt)";;
    k10-step1*) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 1, Play MT launcher (00193), the FIRST start after the kit: the logos (188 / 188), the boot loading screen, the PS Vita rows + Verify Files, New Game (the learning caches fill)";;
    k10-step2*) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 2, Play MT launcher (00193), the SECOND start: the boot with the bundle, the compressed-IL stamps and the learned prefetches, New Game";;
    k10-step8*) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 8, Measure (00099) with the PC's float rules + the float bench (STEP F (b); STEP 3 = runtime/logs/menu_gl-measure/)";;
    k10-x*) echo "--- runtime/logs/$a/engine.log = kit #10 optional extra ${a#k10-} (README-KIT10.txt)";;
    menu_gl-measure) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 3, Measure (00099) as shipped (press nothing; the history's idle number; STEP F (a))";;
    menu-aot) echo "--- runtime/logs/$a/engine.log = Menu engine AOT (00011; not in kit #10's run order)";;
    play) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 4, Play (00097, THE JIT APP): the title press + the menu move, the idle minute";;
    play-mt) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 5, Play MT (00098, 500 MHz with the owner's profile): idle + Settings + New Game ([sim] = frames 1301-1400) -- or the extras X1 / X2 / X4 when run after it";;
    play-gaot) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 6, Play game AOT (00095): the title press only, the idle minute -- or X3 (the learned AOT app)";;
    play-mt-launcher) echo "--- runtime/logs/$a/engine.log = Play MT launcher (00193) WITHOUT a STEP 1 / 2 file (STEPS 1-2 write runtime/logs/k10-step*/)";;
    play-gaot-launcher) echo "--- runtime/logs/$a/engine.log = kit #10 STEP 7, Play game AOT launcher (00194): both logos, the menu move, New Game";;
    play-ab-*) echo "--- runtime/logs/$a/engine.log = a kit #9 JIT A/B start ${a#play-ab-} (00097; kit #9's README STEPS 2-7)";;
    menu_gl-measure-llvm|play-mt-llvm) echo "--- runtime/logs/$a/engine.log = kit #5's LLVM A/B app (not part of kit #6 / #7 / #8: never start it with the new DLLs on the card)";;
    play-gaot-readahead) echo "--- runtime/logs/$a/engine.log = kit #4's STEP 6 (the card read-ahead start; not part of kit #8)";;
  esac
  grep -E '\[vitamem\] boot GC' "$e" | sed 's/^\[ *[0-9]*\] *//' | cut -c1-260 | head -1   # (kit #4 r2: the boot GC -- "-> ~42 MiB" in every start)
  grep -E '\[gl\] gxp cache|\[gl\] [0-9]+ programs|\[jsonbake\]|\[Icall\] hook list|\[gl\] leaf state|icalls: rows from' "$e" | sed 's/^\[ *[0-9]*\] *//' | cut -c1-260 | head -6
  grep -E '\[blackgc\] (f[0-9]+|UnloadUnusedAssets:)' "$e" | sed 's/^\[ *[0-9]*\] *//' | cut -c1-200 | head -3
  grep -E '\[k6\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-240 | head -16   # (kit #6: Settings > Graphics > PS Vita Settings -- the saved choices at boot, the one 500 MHz check, rows added, changes, the first fps readout; FullScreen Mode greyed / a saved Windowed shown as FullScreen / a refused change; the video lengths table)
  grep -E '\[k7\] (BOOT|P3|performance overlay)|\[spineclip\] totals|\[spinelazy\] (lazy Spine skins|.*totals)|\[strict\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-260 | head -12   # (kit #7: the boot numbers, P3's suspensions left out, the overlay's end line, Spine's clipping / lazy-skin totals)
  grep -E '\[sim\] +(window|frame wall|render part|logic part|GC pauses|startup)|\[scenestop\]|\[display\]|\[time\] (clock|wall clock)|\[audio\] .*real time|\[audio\] output|\[audio\] sa_vita_out_start|\[audio\] sa_init_opts|cannot start IO thread|\[mt\] (multicore|the render thread)|\[pad\] the host ends' "$e" | sed 's/^\[ *[0-9]*\] *//' | cut -c1-260 | tail -12
  t=${e:h}/simstats-frames.tsv; mf=$(grep -oE 'Main Menu scene present at frame [0-9]+' "$e" | head -1 | grep -oE '[0-9]+$')
  [[ -f $t && -n $mf ]] && echo "   long frames after the Main Menu (f$mf), > 1 s (kit #6: the GC's own stop-the-world pause in it): $(awk -F'\t' -v m=$mf 'NR == 1 {for (i = 1; i <= NF; i++) if ($i == "gc_pause_ms") g = i} NR > 1 && $1 + 0 > m && $2 + 0 > 1000 {printf "f%d %.1f s%s; ", $1, $2 / 1000, g ? sprintf(" (GC %.1f s)", $g / 1000) : ""}' "$t" | cut -c1-400)"
done

# 5a. (kit #7 measure) the black box, the profiler's files and the boot history of each app's runtime/logs/<app>/ folder: blackbox.txt =
#     the last seconds before a FAIL END / STALL / runtime fatal error (written then), blackbox-live.txt = the last state written every
#     5 s (after a crash: the crash's evidence; .prev = the start before), prof.tsv / prof-calls.tsv / trace-*.json = SHEPHERD_K7_PROF /
#     _TRACE runs (rank: python3 <repo>/vita/tools/prof_rank.py prof.tsv; open the trace in chrome://tracing), boot-history.tsv = one
#     row per boot (time to splash, total, work left after the splash)
echo "--- kit #7: black box / profiler / boot history per app (runtime/logs/<app>/)"
for d in $O/runtime/logs/*(N/); do
  # (blackbox-live.txt.tmp: the periodic write is a temp file renamed over the old one; a .tmp left = the app died during that write -- with a
  #  blackbox-live.txt next to it the .txt is the last complete one, alone it is complete; the next start of that app sorts it out)
  fs=(); for f in blackbox.txt blackbox.prev.txt blackbox-live.txt blackbox-live.txt.tmp blackbox-live.prev.txt prof.tsv prof-calls.tsv boot-history.tsv; do [[ -f $d/$f ]] && fs+=($f); done
  fs+=($d/trace-*.json(N:t)); (( ${#fs} )) || continue
  echo "   ${d:t}: ${fs[*]}"
  [[ -f $d/blackbox.txt ]] && echo "      blackbox.txt: $(head -1 $d/blackbox.txt | cut -c1-200)"
  [[ -f $d/boot-history.tsv ]] && echo "      the last boot: $(tail -1 $d/boot-history.tsv | awk -F'\t' '{printf "time to splash %s s, total %s s, work left after the splash %s s (%s clock, %s)", $2, $8, $7, $10, $1}')"
done

# 5b. (kit #6, gpulight review) the owner-local render code: managed/Shepherd.Engine.Derived.dll on the card. Every app logs one
#     '[derived] render' line when it first draws: 'provider api N' = loaded (N = the DLL's render contract; the kit's own DLL reports
#     DERIVED_API below), any other line (WRN / ERR, no DLL, SHEPHERD_DERIVED=off) = NOT loaded: that app ran unlit, ungraded and without
#     the Stylizer pass (a WRN / ERR one: since kit #6 also a
#     host line 'FAIL derived: ...' and a red FAIL END). An older api that the engine still loads (3 = kit #5's DLL) runs, but means the
#     card's DLL is not the kit's (push-kit.sh step 5 checks it). The derived-AOT apps refuse a foreign DLL at start instead: 'Failed to
#     load AOT module 'Shepherd.Engine.Derived' ... doesn't match assembly' + 'FAIL runtime fatal error' in their host log.
DERIVED_API=${SHEPHERD_DERIVED_API:-7}   # the render contract of the kit's Derived DLL (engine/Shepherd.Engine/Render/DerivedRender.cs Api): kit #6-#10 4, kit #11-#12 5 (gpu2's LUT blend fields), kit #13-14 6 (looks' world programs), kit 14.1 7 (looks' ramp panel); a kit 14 card's logs: SHEPHERD_DERIVED_API=6
echo "--- the owner-local Derived DLL each app loaded ('[derived] render'; the kit's DLL: api $DERIVED_API)"
dbad=0
for e in $O/runtime/logs/*/engine.log(N); do
  a=${e:h:t}; l=$(grep -E '\[derived\] render' "$e" | sed 's/^\[ *[0-9]*\] *//' | head -1 | cut -c1-220)
  if [[ -z $l ]]; then echo "   $a: (no [derived] render line)"
  elif [[ $l =~ '^\[derived\] render: provider api ([0-9]+) ' ]]; then
    if [[ ${match[1]} != $DERIVED_API ]]; then dbad=$((dbad + 1)); echo "   !! $a: an api-${match[1]} Derived DLL, not the kit's (api $DERIVED_API) -- $l"
    else echo "   $a: $l"; fi
  else dbad=$((dbad + 1)); echo "   !! $a: NOT LOADED (unlit, ungraded, no Stylizer pass) -- $l"; fi   # WRN / ERR, absent, SHEPHERD_DERIVED=off
done
for f in $O/*.txt(N); do
  [[ ${f:t} == card-manifest.txt ]] && continue
  l=$(grep -hE '^FAIL derived|AOT module .?Shepherd\.Engine\.Derived|(WRN|ERR) \[derived\] render' "$f" | head -1 | cut -c1-220)
  [[ -n $l ]] && { dbad=$((dbad + 1)); echo "   !! ${f:t}: $l"; }
done
(( dbad )) && echo "   !! $dbad Derived DLL problem line(s) above: the apps named did not run the owner-local lighting / grading / Stylizer as the kit's DLL" \
  || echo "   ok: no Derived DLL problem in any log"

# 5b2. (kit #13 fix, vita/notes/kit13-fix.md section 6) THE VRAM READING: STEP 1 passing the press only shows the corrupted chunk was not picked on that route; this line can show the
#     corruption is gone. Every play-app log with kit #8's black frame reads more free VRAM than the pool holds, from before f121 on, on every kit #8-#13 start (DEVICE: 93 logs; the 104 logs
#     without a black frame read sane) -- the mspace's stats stop answering once the GPU has written the free chunk at f3 (INFERRED: the mechanism is not shown). With the kit #13 fix's
#     hold CP500 must read free <= total (ESTIMATE); SHEPHERD_K13_TARGETHOLD=0 (the negative control) must bring the broken figure back. An app with no black frame proves nothing either way.
echo "--- the VRAM pool reading at CP500 (kit #13 fix: free <= total; 'more free than the total' = the pool was corrupted at f3)"
vbad=0; vchk=0
for f in $O/*.txt(N); do
  [[ ${f:t} == *.prev.txt || ${f:t} == card-manifest.txt ]] && continue
  l=$(grep -m1 -E '^CP500 vgl pools free/total KiB: vram [0-9]+/[0-9]+' "$f"); [[ -z $l ]] && continue
  [[ $l =~ 'vram ([0-9]+)/([0-9]+)' ]] || continue
  vf=${match[1]} vt=${match[2]}
  grep -qm1 'one black frame presented' "$f" && vblack=1 || vblack=0
  grep -qm1 -E '^H1 env SHEPHERD_K13_TARGETHOLD=0 ' "$f" && voff=1 || voff=0
  vb=$(grep -m1 -E '^BEGIN ' "$f" | sed -E 's/.* build ([^ ]+).*/\1/' | cut -c1-15)
  if (( ! vblack )); then
    (( vf > vt )) && { vbad=$((vbad + 1)); echo "   !! ${f:t}: VRAM free $vf of $vt KiB with NO black frame: a kind of log no kit has produced -- read this one by hand (build $vb)"; } \
      || echo "   ${f:t}: VRAM free $vf of $vt KiB (no black frame: proves nothing about the hold)"
    continue
  fi
  vchk=$((vchk + 1))
  if (( voff )); then
    (( vf > vt )) && echo "   ${f:t}: VRAM free $vf of $vt KiB: broken, as the negative control SHEPHERD_K13_TARGETHOLD=0 wants (build $vb)" \
      || { vbad=$((vbad + 1)); echo "   !! ${f:t}: VRAM free $vf of $vt KiB with SHEPHERD_K13_TARGETHOLD=0: the negative control did NOT bring the broken figure back (build $vb): the reading is not what kit13-fix.md says it is"; }
  elif (( vf > vt )); then
    vbad=$((vbad + 1)); echo "   !! ${f:t}: VRAM free $vf of $vt KiB: impossible. Kit #13 as shipped reads this; on the rebuilt kit it means the pool is STILL corrupted, or the reading has another cause, even if the press passed (build $vb)"
  else echo "   ${f:t}: VRAM free $vf of $vt KiB: sane (build $vb)"; fi
done
(( vbad )) && echo "   !! $vbad VRAM reading line(s) above" || { (( vchk )) && echo "   ok: every black-frame app read sane, or broken only as the negative control" || echo "   NOT checked: no log with a black frame and a CP500 line"; }

# 5k. (kit #14) THE WALK: how far each start got and how it ended, and VIDEO MEMORY IN THE FIGHT (vita/notes/kit14-integration.md R5: the model says the fight needs ~108-110 MiB of
#     a 96 MiB pool on 00098 -- ESTIMATE; what does not fit goes to vitaGL's other pools, then to newlib, the GC's room). The walk steps log a checkpoint every 500 frames (their env
#     line SHEPHERD_CHECKPOINTS): the lowest 'vram' free and the highest newlib sbrk among them are the device's own answer. Reads only the copied folder.
echo "--- kit #14: THE WALK (each start: how far, how it ended; video memory and newlib at the checkpoints)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
for f in sorted(glob.glob(os.path.join(O, 'play*.txt'))):
    s = rd(f)
    if 'K14 NEWLIB flags' not in s and 'SHEPHERD_STOP_SCENE=0' not in s: continue
    b = re.search(r'^BEGIN ([^\[]*)\[(SHPD\d+)\] build (\S+)', s, re.M)
    env = re.findall(r'^H1 env (SHEPHERD_[A-Z0-9_]+)=(\S*)', s, re.M); ev = dict(env)
    fl = re.search(r'K14 NEWLIB flags (0x[0-9a-f]+) over (\d+)', s)
    end = re.findall(r'^(PASS|FAIL) END frame (\d+)[^\n]*', s, re.M)
    fm = re.findall(r'^FAIL MEM[^\n]*', s, re.M)
    vr = [(int(m[0]), int(m[1]), int(m[2])) for m in re.findall(r'^CP(\d+) vgl pools free/total KiB: vram (\d+)/(\d+)', s, re.M)]
    nl = [(int(m[0]), int(m[1])) for m in re.findall(r'^CP(\d+) ram: [^\n]*?newlib heap used \d+ KiB, sbrk (\d+)', s, re.M)]
    oth = re.findall(r'^CP(\d+) vgl pools free/total KiB: vram \d+/\d+, ([^|]*)\|', s, re.M)
    oom = re.findall(r'OutOfMemoryException: (\d+)', s)
    print(f"   {os.path.basename(f)}: {b[1].strip() if b else '?'} [{b[2] if b else '?'}] build {b[3][:15] if b else '?'}; flags {fl[1] + ' over ' + fl[2] if fl else '-'}; IL in VRAM {ev.get('SHEPHERD_K10_IL_VRAM_MB', 'off')}; "
          f"stop scene {'0 (the walk)' if ev.get('SHEPHERD_STOP_SCENE') == '0' else 'default (ends at the intro load)'}; K14 off {'SMALL=0 ' if ev.get('SHEPHERD_K14_SMALL') == '0' else ''}{'NEWLIB=0' if ev.get('SHEPHERD_K14_NEWLIB') == '0' else ''}")
    print(f"      end: {(end[-1][0] + ' END frame ' + end[-1][1]) if end else 'NO END LINE (a crash or the PS button: see coredumps/)'}" + (f" | {fm[-1][:170]}" if fm else '') + (f" | OutOfMemoryException {oom[-1]}" if oom else ''))
    if vr:
        lo = min(vr, key=lambda x: x[1]); last = vr[-1]
        print(f"      video memory: {len(vr)} checkpoints to CP{last[0]}; vram free lowest {lo[1]} of {lo[2]} KiB at CP{lo[0]}, last {last[1]} KiB" + (f"; other pools at CP{oth[-1][0]}: {oth[-1][1].strip()[:120]}" if oth else ''))
    if nl:
        hi = max(nl, key=lambda x: x[1])
        print(f"      newlib: highest sbrk {hi[1]} KiB at CP{hi[0]} (the guard's rule ends the session within 4 MiB of the cap)")
    sp = [(int(m[0]), int(m[1])) for m in re.findall(r'^CP(\d+) vgl spill: vitaGL holds (\d+) KiB', s, re.M)]
    spo = re.search(r'^CP\d+ vgl spill: not counted[^\n]*', s, re.M)
    if sp:
        hs = max(sp, key=lambda x: x[1])
        print(f"      vgl spill (kit 14.1: vitaGL's GPU memory in newlib): {len(sp)} checkpoints; highest 'now' {hs[1]} KiB at CP{hs[0]}, last {sp[-1][1]} KiB at CP{sp[-1][0]}"
              + ("  !! not 0 with the texture row ON: report it" if hs[1] > 0 and ev.get('SHEPHERD_K141_TEXMEM') != '0' else ''))
    elif spo: print(f"      vgl spill: {spo[0][:160]}")
    rt = re.search(r'^K141 RTMEM rows (0x[0-9a-f]+)[^\n]*', s, re.M)
    ilz = re.findall(r'^CP(\d+) k141 ilz:([^\n]*)', s, re.M)
    if rt or ilz:
        print(f"      kit 14.1 runtime rows: {rt[0][:120] if rt else 'no K141 RTMEM line (a kit 14 app?)'}" + (f"; last CP{ilz[-1][0]} k141 ilz:{ilz[-1][1][:200]}" if ilz else ''))
    k141env = ' '.join(f'{k}={v}' for k, v in env if k.startswith(('SHEPHERD_K141_', 'SHEPHERD_SPINE_ONCE', 'SHEPHERD_K7_PROF', 'SHEPHERD_K142_SPINE')))
    if k141env: print(f"      kit 14.1 env lines: {k141env}")
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k14-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'k141-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'k142-*', 'engine.log'))):
    s = rd(e); n = os.path.basename(os.path.dirname(e))
    fr = lambda pat: (re.search(r'^\[\s*(\d+)\][^\n]*' + pat, s, re.M) or [None, '-'])[1]
    last = re.findall(r'^\[\s*(\d+)\]', s, re.M)
    print(f"   {n}: last frame {last[-1] if last else '-'} | the intro load f{fr('Game Biome Intro')} | rebirth: sword f{fr('WEAPON SET Sword')}, HUD f{fr('Spawn Dungeon Single Player HUD')} | "
          f"Square seen {len(re.findall(r'\[pad\] Square', s))}, hit-stops {len(re.findall(r'HitStopRoutine[^\n]*Coroutines\.Start\)', s))}, the Lamb hit {len(re.findall(r'UIDodgePromptTutorial\.Play < Health\.DealDamage', s))}, "
          f"enemy deaths (sound) first f{fr('enemy/enemy_death_small')} | MISSING from pack {s.count('MISSING from pack')}")
    for pat in (r'\[spineonce\][^\n]*(copies the parse|parses its own)[^\n]*', r"\[spineonce\][^\n]*'Follower'[^\n]*parsed:[^\n]*", r'\[spineonce\] totals:[^\n]*',
                r"\[spinebake\][^\n]*('Follower'|'Player')[^\n]*(built from the bake|parses \(the live read\)|left to read once)[^\n]*", r'\[spinebake\] (totals|[^\n]*(bake file|made for this pack|differed from its hash))[^\n]*',   # kit 14.2 spine: pre-parsed Spine data
                r'\[k141\] render rows:[^\n]*', r'\[k141\] texmem at the end[^\n]*', r"\[k7\] profile: scene 'BufferScene'[^\n]*"):
        for m in re.finditer(r'^\[\s*(\d+)\][^\n]*?(' + pat + ')', s, re.M):
            print(f"      f{m[1]} {m[2][:230]}")
PYEOF

# 5k2. (kit 14.2 integration, vita/notes/kit14-2-integration.md) THE WALK, the kit 14.2 lines of each walk start (host log + its k142-* engine log): the picture
#     mitigation's counters ('END vgl xfer' / 'vgl swaps': the fence's DXT uploads, refusals, the data pool's overflow frames, the collector's pending rounds; pics), the
#     scene clip and its video memory through the intro room (apps D1: the largest P-line vram / phycont used from the intro's load on, the smallest checkpoint vram /
#     phycont free, the run's largest spill; the K142 / K9 / K8 / K10 'Intro' lines), the profiler's anchored windows ('[k7] window ...': where each landed; menu / world),
#     the lit draws' line and the render thread's float rules (world), the texture verifier / picture self-test lines when an env file asked (pics), and THE FIGHT's
#     enemy check in GAME time (gate: E = 'Are we in dungeon to start with? True', P = the first dodge prompt from a hit after it; G = the sum over simstats rows E..P-1 of
#     min(ms + 3.6, 333.3) ms; expected ~12.5-13.5 s, under ~20 s = the enemies attack a still Lamb; the rows stop at frame 8,192 on the Vita: then it says so).
echo "--- kit 14.2: THE WALK's 14.2 lines (pictures, the scene clip's video memory, the profiler windows, the lit draws, the fight's enemy check in game time)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
for f in sorted(glob.glob(os.path.join(O, 'play*.txt'))):
    s = rd(f)
    if not re.search(r'^H1 env SHEPHERD_LOG_DIR=\S*/k14[23]-', s, re.M) and 'K142 ' not in s: continue
    ld = re.search(r'^H1 env SHEPHERD_LOG_DIR=(\S+)', s, re.M)
    print(f"   {os.path.basename(f)} ({ld[1].rsplit('/', 1)[-1] if ld else 'no log dir line'}):")
    for pat in (r'K142 pics:[^\n]*', r'END vgl xfer[^\n]*', r'END vgl swaps[^\n]*', r'CP\d+ vgl xfer refusals[^\n]*', r'K142 scene clip[^\n]*', r'K9 video reserve[^\n]*',
                r'G1 vgl pools[^\n]*', r"K(8|9|10) video 'Intro'[^\n]*"):
        ms = re.findall(r'^(' + pat + ')', s, re.M)
        for m in (ms if len(ms) <= 4 else ms[:2] + ms[-2:]):
            m = m if isinstance(m, str) else m[0]
            print(f"      {m[:240]}" + ('  !!' if re.search(r'refus|WARN|timeout', m) and not re.search(r' 0 refus|refusals 0|0 timeouts', m) else ''))
    pl = [(int(a), float(v), float(r), float(p)) for a, v, r, p in re.findall(r'^P f=(\d+)[^\n]*?vgl vram ([\d.]+)/[\d.]+ ram ([\d.]+)/[\d.]+ phycont ([\d.]+)/[\d.]+ MiB', s, re.M)]
    eng = rd(os.path.join(O, 'runtime', 'logs', ld[1].rsplit('/', 1)[-1], 'engine.log')) if ld else ''
    il = re.search(r'^\[\s*(\d+)\][^\n]*Game Biome Intro', eng, re.M); i0 = int(il[1]) if il else 0
    pli = [x for x in pl if x[0] >= i0]
    if pli:
        va = max(pli, key=lambda x: x[1]); pa = max(pli, key=lambda x: x[3])
        print(f"      video memory from the intro's load (f{i0}) on, P lines (1 in 50 frames): vram used peak {va[1]:.1f} of 96 MiB at f{va[0]}{'  !! >= 95.5' if va[1] >= 95.5 else ''}; "
              f"phycont used peak {pa[3]:.1f} MiB at f{pa[0]}{'  !! > 12 (textures in PHYCONT: the margin is gone)' if pa[3] > 12 and pa[3] < 20 else ''}")
    cp = [(int(a), int(v), int(p), int(pt)) for a, v, p, pt in re.findall(r'^CP(\d+) vgl pools free/total KiB: vram (\d+)/\d+, ram \d+/\d+, phycont (\d+)/(\d+)', s, re.M)]
    if cp:
        lv = min(cp, key=lambda x: x[1]); lp = min(cp, key=lambda x: x[2])
        print(f"      checkpoints: vram free lowest {lv[1]} KiB at CP{lv[0]}; phycont free lowest {lp[2]} of {lp[3]} KiB at CP{lp[0]}{'  !! under 8000 (apps D1 finding 1)' if lp[3] == 20480 and lp[2] < 8000 else ''}")
    sp = [(int(a), int(k)) for a, k in re.findall(r'^CP(\d+) vgl spill: vitaGL holds (\d+) KiB', s, re.M)]
    if sp:
        hs = max(sp, key=lambda x: x[1]); print(f"      vgl spill: the run's largest 'now' {hs[1]} KiB at CP{hs[0]}{'  !! not 0: report it' if hs[1] else ''}")
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k142-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'k143-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'k144-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'k15-*', 'engine.log'))):   # (kit 15: + its folders) (kit 14.3: + its folders)
    s = rd(e); d = os.path.dirname(e); n = os.path.basename(d)
    print(f"   {n}/engine.log:")
    for pat in (r'\[k7\] window[^\n]*', r'\[k142\] menu rows:[^\n]*', r'\[k142\] window f[^\n]*', r'\[k142\] lit draws on the render thread:[^\n]*', r'\[k142\] float rules[^\n]*',
                r"\[k8\] video 'Intro'[^\n]*", r'\[k142\] texverify[^\n]*', r'\[k142\] pictest[^\n]*'):
        ms = [(m[0], m[1]) for m in re.findall(r'^\[\s*(\d+)\][^\n]*?(' + pat + ')', s, re.M)]
        for fr, m in (ms if len(ms) <= 12 else ms[:6] + ms[-6:]):
            print(f"      f{fr} {m[:250]}" + ('  !!' if re.search(r'never came|NO rows|NOT the main|NOT their pack|FAIL|FINDING|WRN', m) else ''))
    E = re.search(r'^\[\s*(\d+)\][^\n]*Are we in dungeon to start with\? True', s, re.M)
    if not E: continue
    e0 = int(E[1]); hits = [int(x) for x in re.findall(r'^\[\s*(\d+)\][^\n]*UIDodgePromptTutorial\.Play < Health\.DealDamage < HealthPlayer\.DealDamage', s, re.M) if int(x) > e0]
    rows = {}
    for l in rd(os.path.join(d, 'simstats-frames.tsv')).splitlines()[1:]:
        c = l.split('\t')
        try: rows[int(c[0])] = float(c[1])
        except (ValueError, IndexError): pass
    last = max(rows) if rows else 0
    P = hits[0] if hits else None
    if last and last < e0:
        print(f"      THE FIGHT (gate check): E = f{e0}, {'the first dodge prompt from a hit P = f' + str(hits[0]) if hits else 'NO dodge prompt from a hit after it'}; game time NOT computed: simstats-frames.tsv stops at f{last}"
              + (" (the Vita's 8,192-row cap)" if last >= 8191 else '') + ", before E -- the owner's count of seconds stands")
    elif P is None:
        span = [f for f in range(e0, last + 1) if f in rows]
        g = sum(min(rows[f] + 3.6, 333.3) for f in span) / 1000
        print(f"      THE FIGHT (gate check): E = f{e0}; NO dodge prompt from a hit after it  !! (the rows f{e0}-f{last}: {g:.1f} s of game time with no prompt"
              + (" -- the rows stop at frame 8,192: the owner's count of seconds stands" if last >= 8191 else '') + ')')
    else:
        span = [f for f in range(e0, P) if f in rows]
        g = sum(min(rows[f] + 3.6, 333.3) for f in span) / 1000
        cut = P - 1 > last
        print(f"      THE FIGHT (gate check): E = f{e0}, the first dodge prompt from a hit P = f{P}: G = {g:.1f} s of game time" + (" (the rows stop before P: NOT computed -- the owner's count stands)" if cut else '')
              + ('' if cut else ('  (PASS: under ~20 s)' if g < 20 else '  !! over 20 s')))
    oh = len([x for x in re.findall(r'^\[\s*(\d+)\][^\n]*PlayerWeapon\.OnHit', s, re.M) if int(x) > e0]); sw = len([x for x in re.findall(r'^\[\s*(\d+)\][^\n]*Releasing gameobject InstanceSwipe', s, re.M) if int(x) > e0])
    pt = rd(os.path.join(d, 'prof.tsv'))
    ec = re.findall(r'^((?:\[window [^\]]*\] )?Game Biome Intro)\t\d+\t\w+\tEnemySwordsman\.<(EnableDamageCollider|WaitForTarget)>[^\t]*\t(\d+)', pt, re.M)
    print(f"      after E: {len(hits)} dodge prompt(s) from hits, {oh} PlayerWeapon.OnHit line(s), {sw} 'Releasing gameobject InstanceSwipe' line(s); prof.tsv: "
          + ('; '.join(f'{sc}: EnemySwordsman.<{a}> {b} steps' for sc, a, b in ec) if ec else 'no EnemySwordsman rows (no prof.tsv, no profiler, or its last write failed)'))
PYEOF

# 5k3. (kit 14.3 pics, vita/notes/kit14-3-pics.md) THE DXT COPIES: kit 14.2's device run found 43 copies per walk REFUSED by the transfer unit (sources not aligned:
#     those textures drew as nothing (alpha 0) or as stale blocks). Per host log with kit 14.3 lines: 'K143 xfer align' (the staging ON / =cpu / off), the 'K143 xfer
#     staging pool' lines (each pool's memory kind as the device reports it: uncached expected), every 'K143 xfer REFUSED' (rc, the GL texture, its size, the source's
#     offset, how it ended -- the target is NONE; one that ends 'written on the CPU instead' drew right but says the unit refuses the staging blocks too), the first 'K143
#     xfer staged' / 'swizzled on the CPU' lines, the last 'vgl xfer' line's kit 14.3 part (sources that broke their format's rule, moved to an aligned block, refused there,
#     written on the CPU and why, not moved; the collector waits; the time); per engine log the '[k143] xfer' lines (the ASSET names of the moved / refused textures, for
#     the kit note's device check) and its END line (a 'NOT NAMED' count = copies made outside the engine's DXT creates).
echo "--- kit 14.3: THE DXT COPIES (the transfer unit's alignment rule: refused copies, the copies moved to an aligned block, the textures by name)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
for f in sorted(glob.glob(os.path.join(O, 'play*.txt')) + glob.glob(os.path.join(O, 'menu*.txt'))):
    s = rd(f)
    if 'K143 xfer' not in s: continue
    ld = re.search(r'^H1 env SHEPHERD_LOG_DIR=(\S+)', s, re.M)
    print(f"   {os.path.basename(f)} ({ld[1].rsplit('/', 1)[-1] if ld else 'no log dir line'}):")
    for m in re.findall(r'^(K143 xfer align:[^\n]*)', s, re.M)[:1]: print(f"      {m[:240]}")
    for m in re.findall(r'^(K143 xfer staging pool[^\n]*)', s, re.M)[:4]: print(f"      {m[:240]}" + ('  !!' if 'CACHED' in m else ''))
    ref = re.findall(r'^(K143 xfer REFUSED[^\n]*)', s, re.M)
    rcpu = [m for m in ref if 'written on the CPU instead' in m]; ref = [m for m in ref if m not in rcpu]
    print(f"      refused copies: {len(ref)}" + ('  !! the target is 0: each line names the GL texture (the engine lines below name the asset)' if ref else ' (the target)'))
    for m in ref[:24]: print(f"      !! {m[:260]}")
    if rcpu:
        print(f"      refused from the aligned block too, then written on the CPU (the pictures exact; the unit does not take the staging blocks -- report it): {len(rcpu)}  !")
        for m in rcpu[:6]: print(f"      !  {m[:260]}")
    for m in re.findall(r'^(K143 xfer (?:staged|swizzled on the CPU)[^\n]*)', s, re.M)[:4]: print(f"      {m[:240]}")
    xs = re.findall(r'^((?:CP\w+|END) vgl xfer: [^\n]*)', s, re.M)
    if xs:
        x = xs[-1]; i = x.find('kit 14.3')
        print(f"      {x.split(':')[0]}: {x[x.find(':') + 2:x.find(';') if x.find(';') > 0 else 120][:150]} ... {x[i:] if i >= 0 else '(no kit 14.3 part: an older host)'}"
              + ('  !!' if re.search(r'refused [1-9]|[1-9]\d* over 100 ms|cached pools skipped [1-9]', x) else ''))
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', '*', 'engine.log'))):
    s = rd(e)
    ms = re.findall(r'^\[\s*(\d+)\][^\n]*?(\[k143\] xfer[^\n]*)', s, re.M)
    if not ms: continue
    n = os.path.basename(os.path.dirname(e))
    end = [m for m in ms if m[1].startswith('[k143] xfer END')]; ms = [m for m in ms if m not in end]   # (the END line counts; it is not a texture)
    rf = [m for m in ms if 'REFUSED by' in m[1]]                    # (refused: the texture keeps what its memory held)
    rc = [m for m in ms if 'REFUSED the copy' in m[1]]              # (refused from the aligned block too, then written on the CPU: exact)
    print(f"   {n}/engine.log: {len(ms)} [k143] xfer texture lines, {len(rf)} REFUSED" + ('  !!' if rf else '') + (f", {len(rc)} refused then written on the CPU (exact)  !" if rc else ''))
    for fr, m in (rf[:30] + rc[:6] + [x for x in ms if x not in rf and x not in rc][:12] if len(ms) > 48 else ms):
        print(f"      f{fr} {m[:250]}" + ('  !!' if 'REFUSED by' in m else '  !' if 'REFUSED the copy' in m else ''))
    for fr, m in end[-1:]:
        print(f"      f{fr} {m[:250]}" + ('  !!' if rf or 'NOT NAMED' in m else '  !' if re.search(r'saw REFUSED [1-9]', m) else ''))
PYEOF

# 5k4. (kit 14.3 integration, vita/notes/kit14-3-integration.md) THE WALK, the kit 14.3 lines of each start (host log + its k143-* engine log) that the other 14.3
#     sections do not print: the crown clip's decoder memory (vram: 'K143 clip memory' at boot / at the clip / given back, the valve, any 'WARN K8 video' or 'WARN K143'
#     = !!, the vgl pools / spill at CP4000-5000 against kit 14.2 STEP 1's 23,402 / 12,649 / 11,533 KiB vram free), the IL text let go (ilmem: 'K143 ILMEM', every
#     'k143 il window' line = the IL card reads / unpacks after each load, 'K143 il (CPend)', row C's 'CPend k141 ilz'), EVERY 'STK end' line with !! over half its
#     stack (mem D1), the memory's room at the end ('MEM end' largest free + gap, 'K10 MEM end' ladder / refusals, 'K13 SHORT', the ARENA FAIL count: jit's lesson --
#     0 heap-cap refusals alone is not a fit); per engine log the late-binding atlases (ui: requested / registered, !! 'wasn't listened to' / 'not in its map' > 0 /
#     '[SpriteAtlasLoader] Failed to load'), the Settings parts ('[k12] ... [k143 parts' and the first-use type tables), the render prep and the Start pass (prep: the
#     ON line, the float rules, the guard's exit line, the =check line 'N compared, 0 differ', !! any 'FAIL [k143]'), the lit row's line; and per profiler window of
#     prof.tsv the 14.3 rows a frame: 'Start calls' (self ms) + its parked count, the walk + the prep chunks, the prep workers' blocks, the lit zone's split.
echo "--- kit 14.3: THE WALK's 14.3 lines (the crown clip's memory, the IL text, the stacks, the room at the end, the atlases, Settings, the render prep, the windows)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
def show(s, pat, n=4, bad=None, ok=None):
    ms = re.findall(r'^(' + pat + ')', s, re.M)
    ms = [m if isinstance(m, str) else m[0] for m in ms]
    for m in (ms if len(ms) <= n else ms[:n // 2] + ms[-(n - n // 2):]):
        flag = bad and re.search(bad, m) and not (ok and re.search(ok, m))
        print(f"      {'!! ' if flag else ''}{m[:300]}")
    return ms
for f in sorted(glob.glob(os.path.join(O, 'play*.txt')) + glob.glob(os.path.join(O, 'menu*.txt'))):
    s = rd(f)
    if 'K143 ' not in s: continue
    ld = re.search(r'^H1 env SHEPHERD_LOG_DIR=(\S+)', s, re.M)
    print(f"   {os.path.basename(f)} ({ld[1].rsplit('/', 1)[-1] if ld else 'no log dir line'}):")
    show(s, r'(?:WARN )?K143 clip memory[^\n]*', 10, r'^WARN|NOT ARMED|drawn black')
    show(s, r"K8 video 'Intro'[^\n]*", 4)
    show(s, r'WARN K8 video[^\n]*', 4, r'.')
    for c in ('CP4000', 'CP4500', 'CP5000'):
        show(s, c + r' vgl (?:pools|spill)[^\n]*', 2, r'holds [1-9]')
    show(s, r'K143 ILMEM[^\n]*', 2, r'off \(no k143-ilbody')
    w = show(s, r'k143 il window[^\n]*', 12)
    show(s, r'K143 il \(CPend\)[^\n]*', 3, r' [1-9]\d* error|[1-9]\d* still held')
    show(s, r'CPend k141 ilz[^\n]*', 1, r'[1-9]\d* FAILED|[1-9]\d* bad bytes')
    show(s, r'(?:WARN K143 il|FAIL K141 ilz)[^\n]*', 4, r'.')
    show(s, r'H1 stacks[^\n]*', 1); show(s, r'H2 partition[^\n]*', 1)
    for m in re.findall(r'^(STK end: [^\n]*)', s, re.M):
        st = re.search(r'stack (\d+) KiB, deepest use (\d+) KiB', m)
        over = st and int(st[2]) * 2 > int(st[1])
        print(f"      {'!! over half its stack: ' if over else ''}{m[:200]}")
    show(s, r'MEM end:[^\n]*', 1)
    mem = re.search(r'^MEM end:[^\n]*largest free (\d+) KiB[^\n]*gap (\d+) KiB', s, re.M)
    if mem: print(f"      the room at the end: largest free {mem[1]} KiB, gap {mem[2]} KiB" + ('  !! gap 0 / under 512 KiB largest free (jit\'s verify round: not a fit)' if int(mem[2]) == 0 or int(mem[1]) < 512 else ''))
    show(s, r'K10 MEM end[^\n]*', 1, r'[1-9]\d* takes refused|[1-9]\d* guard refusals')
    sh = re.findall(r'^(K13 SHORT[^\n]*)', s, re.M)
    if sh: print(f"      {sh[-1][:300]}")
    af = len(re.findall(r'ARENA FAIL', s))
    print(f"      ARENA FAIL lines: {af}" + ('  !! (halved block requests: the arena ran short)' if af else ''))
    show(s, r'PIN shepherd-prep[^\n]*', 2, r'NOT PINNED|differs')
    show(s, r'(?:PASS|FAIL) END frame[^\n]*', 1, r'^FAIL')
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k143-*', 'engine.log'))):
    s = rd(e); d = os.path.dirname(e)
    print(f"   {os.path.basename(d)}/engine.log:")
    def eng(pat, n=4, bad=None, ok=None):
        ms = [(a, b) for a, b in re.findall(r'^\[\s*(\d+)\][^\n]*?(' + pat + ')', s, re.M)]
        for fr, m in (ms if len(ms) <= n else ms[:n // 2] + ms[-(n - n // 2):]):
            flag = bad and re.search(bad, m) and not (ok and re.search(ok, m))
            print(f"      {'!! ' if flag else ''}f{fr} {m[:300]}")
        return ms
    eng(r'\[k143\] late-binding sprite atlases[^\n]*', 1, r' OFF|off \(', r'SHEPHERD_K143_(?:ATLAS|UI)=0\)')
    a = eng(r"\[k143\] f\d+: atlas '[^\n]*", 8)
    for bad in (r"wasn't listened to[^\n]*", r'not in its map[^\n]*', r'\[SpriteAtlasLoader\] Failed to load[^\n]*'):
        eng(bad, 4, r"listened|Failed|[1-9]\d* not in its map", r' 0 not in its map')
    eng(r'\[k12\] Settings: the PS Vita tab added[^\n]*', 6)
    eng(r'\[k143\] f\d+ first-use type tables[^\n]*', 3)
    eng(r'\[k143\] render prep[^\n]*', 4, r'off \(|[1-9]\d* job faults|[1-9]\d* differ|WRN', r'off \(SHEPHERD_K143_PREP=0\)')
    eng(r'\[k143\] float rules[^\n]*', 4, r'NOT|differ')
    eng(r'FAIL \[k143\][^\n]*', 6, r'.')
    eng(r"\[k143\] the Start pass's queue[^\n]*", 2)
    eng(r'\[k143\] lit[^\n]*', 2)
    pt = rd(os.path.join(d, 'prof.tsv'))
    rows = {}
    for l in pt.splitlines():
        c = l.split('\t')
        if len(c) < 6 or not c[0].startswith('[window'): continue
        w = c[0][8:c[0].index(']')]
        try: fr = int(c[1])
        except ValueError: continue
        if fr <= 0: continue
        if re.match(r'(Start calls|render: world: renderer walk|render: world: prep chunks|world: prep blocks|world: render prep chunks|world: the main thread\'s wait for prep|world: lit zone|render: world: lit draws|world: lit draws)', c[3]):
            try: v = float(c[4]) / fr if c[2] == 'count' else float(c[5]) / fr
            except ValueError: continue
            rows.setdefault(w, []).append(f"{c[3][:70]} {v:.3f}{' /f' if c[2] == 'count' else ' ms/f'}")
    for w, rs in rows.items():
        print(f"      [{w}]")
        for r in rs[:14]: print(f"         {r}")
PYEOF

# 5k5. (kit 14.4 cprep, vita/notes/kit14-4-cprep.md) THE WORLD WALK PER RECORD: the native drawing prep's engine lines ('[k144] native drawing prep' ON / off /
#     the exit line, !! any 'FAIL [k144]' or '[k144] native prep check' / 'native sort check' WRN line) and, per profiler window of every prof.tsv in this pull, the
#     walk row ('render: world: renderer walk + mask + cull + items', incl.: kit 14.3's prep chunks are inside it) in ms a frame AND per record: us per renderer
#     walked, us per draw item, the share the C code took, us per record inside the native calls (+ their reference fix-ups), us per record left to managed
#     code, the sort. The owner's hand-played starts anchor their windows at different moments, so two steps' windows hold different content (kit 14.3:
#     STEP 1 intro 2,028 renderers / 814 items a frame against STEP 2's 2,304 / 447; fight 2,897 against 5,773): compare the walk between two starts PER
#     RECORD, never in ms a frame, and only call a gain when the two windows' content matches -- renderers a frame within ~15 % AND draw items a frame within
#     ~25 % (kit 14.3's STEP 1 / STEP 2 pairs match in neither window: the line says so for every window against those references).
#     Kit 14.3's DEVICE references (us per renderer walked): its chunks (STEP 1) 16.4 intro / 11.1 fight; the managed walk (STEP 2) 12.6 / 6.3.
echo "--- kit 14.4 cprep: the world walk per record (the native drawing prep's lines; per profiler window: ms a frame, us per renderer walked / per draw item, the C share)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
REF = {'scene:Game Biome Intro': (16.36, 12.61, 2028, 2304, 814, 447), 'log:Spawn Dungeon': (11.11, 6.29, 2897, 5773, 290, 660)}   # kit 14.3 DEVICE: (STEP 1 chunks, STEP 2 managed) us per renderer; renderers, draw items a frame
seen = 0
for d in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', '*'))):
    s = rd(os.path.join(d, 'engine.log')); pt = rd(os.path.join(d, 'prof.tsv'))
    if '[k144] native' not in s and 'FAIL [k144]' not in s and 'render: world: renderer walk' not in pt: continue
    seen += 1
    print(f"   {os.path.basename(d)}:")
    for pat, n in ((r'\[k144\] native drawing prep (?:ON|off)[^\n]*', 1), (r'FAIL \[k144\][^\n]*', 4), (r'\[k144\] native drawing prep: [^\n]*', 1), (r'\[k144\] native (?:prep|sort) check[^\n]*', 4), (r'\[k143\] render prep (?:ON|off)[^\n]*', 1)):
        for fr, m in re.findall(r'^\[\s*(\d+)\][^\n]*?(' + pat + ')', s, re.M)[:n]:
            bad = m.startswith('FAIL') or 'check:' in m[:30] or re.search(r'check: \d+ answers compared, [1-9]|[1-9]\d* permutations differ', m)
            print(f"      {'!! ' if bad else ''}f{fr} {m[:420]}")
    win = {}
    for l in pt.splitlines():
        c = l.split('\t')
        if len(c) < 7 or not c[0].startswith('[window'): continue
        w = c[0][8:c[0].index(']')]
        try: fr = int(c[1]); n5 = float(c[4]); incl = float(c[5])
        except ValueError: continue
        if fr <= 0: continue
        r = win.setdefault(w, {'f': fr}); nm = c[3]
        if c[2] == 'scene': r['span'] = nm
        elif nm.startswith('render: world: renderer walk'): r['walk'] = incl
        elif nm == 'render: world: sort': r['sort'] = incl
        elif nm.startswith('world: renderers walked'): r['rec'] = n5
        elif nm == 'world: draw items': r['items'] = n5
        elif nm.startswith('world: records the native prep read and applied in C'): r['inc'] = n5
        elif nm.startswith("world: time in the native prep's calls"): r['cus'] = n5
        elif nm.startswith('world: native prep calls'): r['calls'] = n5
        elif nm.startswith('world: time in the native sort'): r['sus'] = n5
    for w, r in win.items():
        if 'walk' not in r or not r.get('rec'): continue
        f = r['f']; rec = r['rec']; it = r.get('items', 0); up = r['walk'] * 1000 / rec
        line = (f"[{w}] {r.get('span', '')} {f} frames: walk {r['walk'] / f:.2f} ms a frame = {up:.2f} us per renderer walked ({rec / f:.0f} a frame)"
                + (f", {r['walk'] * 1000 / it:.1f} us per draw item ({it / f:.0f} a frame)" if it else ''))
        if r.get('inc'):
            ic = r['inc']; cus = r.get('cus', 0); left = rec - ic
            line += (f"; C took {100 * ic / rec:.1f} % ({ic / f:.0f} a frame in {r.get('calls', 0) / f:.0f} calls): {cus / ic:.2f} us per record in the native calls + fix-ups"
                     + (f", the rest of the zone {(r['walk'] * 1000 - cus) / left:.2f} us per record left to managed code" if left > 0 else ''))
        if 'sort' in r: line += f"; sort {r['sort'] / f:.2f} ms a frame" + (f" ({r['sort'] * 1000 / it:.2f} us per draw item{'; C ' + format(r['sus'] / f / 1000, '.2f') + ' ms' if r.get('sus') else ''})" if it else '')
        print(f"      {line}")
        for k, (u1, u2, n1, n2, i1, i2) in REF.items():
            if w.startswith(k):
                rf, itf = rec / f, it / f; near = [x for x, nn, ii in (('STEP 1 (chunks)', n1, i1), ('STEP 2 (managed walk)', n2, i2)) if abs(rf / nn - 1) <= 0.15 and abs(itf / ii - 1) <= 0.25]
                print(f"         kit 14.3 DEVICE in this window: STEP 1 (chunks) {u1} / STEP 2 (managed walk) {u2} us per renderer walked ({n1} / {n2} renderers, {i1} / {i2} draw items a frame); "
                      + (f"the content matches {', '.join(near)} (renderers within 15 %, items within 25 %)" if near else f"!! {rf:.0f} renderers / {itf:.0f} items a frame match neither (renderers within 15 % AND items within 25 %): a content difference, not a verdict"))
if not seen: print("   (no runtime/logs/*/ folder in this pull with a world walk row or a [k144] line)")
PYEOF

# 5k6. (kit 14.4 integration, vita/notes/kit14-4-integration.md) THE KIT 14.4 STEPS: per host log (its H1 SHEPHERD_LOG_DIR names the step), the 14.4 host lines
#     the other 14.4 sections do not print -- runonce ('K144 RUNONCE', every 'K144 sweep' with !! over 60 ms, 'k144 runonce:' at the checkpoints, 'K144 runonce
#     (CPend)'), clip ('K144 clip', 'K8 video ... closed', !! 'WARN K8 video' / 'WARN K144' / 'THE CLIP HELD ITS PICTURE', the nine 'K144 CLIPTEST' lines with !! a
#     STALL in rhythms 1-4 or 8), the JIT ('J1' / 'J2' when the app has it), the boot ('K7 BOOT TOTAL'), the room at the end ('MEM end' largest free + gap, 'K10
#     MEM end' ladder / refusals, 'K13 SHORT', the ARENA FAIL count: 0 heap-cap refusals alone is not a fit); per k144-* engine log the 14.4 lines 5k5 / 5n4 / 5n5
#     do not print (mem: the id table, the memos, the pack index, the child lists -- !! the shared empty list not 0; cdispatch: the dispatch line; render: the lit
#     decisions kept, the post path; spine: the schedule's exit line; ahead: the ON / end lines; fixes: the end line whole; !! any 'FAIL [k144]' / 'FAIL k144');
#     per prof.tsv window the main thread's ms a frame (the sum of self) and the 14.4 rows against kit 14.3 STEP 1's DEVICE numbers (intro / fight: the walk
#     zone 33.2 / 32.2 with the prep chunks, the sort 2.19 / 0.99, lit draws 46.5 / 16.8, post + Stylizer 8.51 / 6.32, 'Update loop' self 14.25 / 11.83,
#     Triggers2D.Step 6.42 / 13.7, diagnostics after the frame 2.46 / 1.11; the whole frame 189.2 / 165.7: the sum of self of every zone, type, coroutine and scene row); and THE IL-IN-VIDEO-MEMORY PAIR (k144-walk5a-il-vram
#     against k144-walk5b-il-main) side by side: K7 BOOT TOTAL, K13 SHORT spare, the GC heap at CPend against its cap, newlib's top, the intro and fight ms a frame,
#     the transfer refusals, any WARN K8 video -- the owner's A/B for kit 15's default.
echo "--- kit 14.4: THE STEPS' 14.4 lines (runonce, clip, the JIT, the room at the end, the engine rows, the windows against 14.3, the IL-in-video-memory pair)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
def show(s, pat, n=4, bad=None, ok=None):
    ms = re.findall(r'^(' + pat + ')', s, re.M)
    ms = [m if isinstance(m, str) else m[0] for m in ms]
    for m in (ms if len(ms) <= n else ms[:n // 2] + ms[-(n - n // 2):]):
        flag = bad and re.search(bad, m) and not (ok and re.search(ok, m))
        print(f"      {'!! ' if flag else ''}{m[:330]}")
    return ms
host = {}
for f in sorted(glob.glob(os.path.join(O, 'play*.txt')) + glob.glob(os.path.join(O, 'menu*.txt'))):
    s = rd(f)
    if not re.search(r'^(?:WARN |FAIL )?K144 ', s, re.M): continue
    ld = re.search(r'^H1 env SHEPHERD_LOG_DIR=(\S+)', s, re.M); step = ld[1].rsplit('/', 1)[-1] if ld else '(no SHEPHERD_LOG_DIR line: a plain start or a test start)'
    host[step] = s
    print(f"   {os.path.basename(f)} ({step}):")
    show(s, r'K7 BOOT[^\n]*TOTAL[^\n]*', 1)
    show(s, r'K144 RUNONCE[^\n]*', 1)
    for m in re.findall(r'^(K144 sweep[^\n]*)', s, re.M)[:12]:
        ms = re.search(r'([\d.]+) ms in all', m); print(f"      {'!! over 60 ms: ' if ms and float(ms[1]) > 60 else ''}{m[:260]}")
    show(s, r'K144 runonce \(CPend\)[^\n]*', 1)
    show(s, r"(?:K144 clip|K8 video 'Intro' closed|K8 video 'Devolver[^']*' closed)[^\n]*", 8, r'HELD ITS PICTURE|restarts [1-9]')
    for m in re.findall(r'^(K144 CLIPTEST[^\n]*)', s, re.M):
        r = re.search(r'rhythm (\d)', m); bad = 'STALL' in m and r and r[1] in '12348'
        print(f"      {'!! ' if bad else ''}{m[:300]}")
    show(s, r'(?:WARN K8 video|WARN K144|FAIL K144)[^\n]*', 6, r'.')
    show(s, r'J[12] [^\n]*', 4, r'block full [1-9]|MISMATCHES [1-9]')
    mem = re.search(r'^MEM end:[^\n]*largest free (\d+) KiB[^\n]*gap (\d+) KiB', s, re.M)
    if mem: print(f"      the room at the end: largest free {mem[1]} KiB, gap {mem[2]} KiB" + ('  !! gap 0 / under 1,024 KiB largest free' if int(mem[2]) == 0 or int(mem[1]) < 1024 else ''))
    show(s, r'K10 MEM end[^\n]*', 1, r'[1-9]\d* takes refused|[1-9]\d* guard refusals')
    sh = re.findall(r'^(K13 SHORT[^\n]*)', s, re.M)
    if sh: print(f"      {sh[-1][:300]}")
    af = len(re.findall(r'^[^\n]*ARENA FAIL', s, re.M)); print(f"      ARENA FAIL lines: {af}" + ('  !!' if af else ''))
    show(s, r'(?:PASS|FAIL) END frame[^\n]*', 1, r'^FAIL')
ENG = r'\[k144\] (?:id table|transform memos|the pack\'s object index|child lists|dispatch|lit decisions|the post path|ahead|clip|spine)[^\n]*|\[k144 fixes\][^\n]*|\[k143\] spine[^\n]*kit 14\.4[^\n]*|FAIL \[k144\][^\n]*|FAIL k144[^\n]*'
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k144-*', 'engine.log'))):
    s = rd(e); d = os.path.basename(os.path.dirname(e)); print(f"   {d}/engine.log:")
    for m in re.findall(r'^\[\s*(\d+)\]\s+(' + ENG + ')', s, re.M)[:24]:
        t = m[1]; bad = t.startswith('FAIL') or re.search(r'shared empty list holds [1-9]|capacity [1-9]', t)
        print(f"      {'!! ' if bad else ''}f{m[0]} {t[:420]}")
REF = {'scene:Game Biome Intro': dict(frame=189.2, walk=33.2, sort=2.19, lit=46.5, post=8.51, upd=14.25, trig=6.42, diag=2.46),
       'log:Spawn Dungeon Single Player HUD': dict(frame=165.7, walk=32.2, sort=0.99, lit=16.8, post=6.32, upd=11.83, trig=13.7, diag=1.11)}
ROWS = [('walk', r'^render: world: (?:renderer walk|prep chunks)'), ('sort', r'^render: world: sort'), ('lit', r'^render: world: lit draws'), ('post', r'^render: post \+ Stylizer'),
        ('upd', r'^Update loop$'), ('late', r'^LateUpdate loop$'), ('fixed', r'^FixedUpdate loop$'), ('trig', r'^Triggers2D\.Step$'), ('diag', r'^diagnostics after the frame'),
        ('sync', r'^render: main thread\'s wait at sync points')]
wins = {}
for p in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k144-*', 'prof.tsv'))):
    d = os.path.basename(os.path.dirname(p)); W = {}
    for l in open(p, errors='replace'):
        c = l.rstrip('\n').split('\t')
        if len(c) < 7 or not c[0].startswith('[window '): continue
        w = c[0][8:c[0].index(']')]; r = W.setdefault(w, dict(f=int(c[1]) if c[1].isdigit() else 0, tot=0.0))
        try: sf = float(c[6])
        except ValueError: continue
        if c[2] in ('zone', 'type', 'coro', 'scene'): r['tot'] += sf   # (every kind but the counts: the main thread's frame = the sum of self)
        for k, pat in ROWS:
            if c[2] == 'zone' and re.search(pat, c[3]): r[k] = r.get(k, 0.0) + sf
    wins[d] = W
    for w, r in W.items():
        if not r['f']: continue
        f = r['f']; ref = next((v for k, v in REF.items() if w.startswith(k)), None)
        parts = [f"{k} {r[k] / f:.2f}" + (f" ({ref[k]})" if ref and k in ref else '') for k, _ in ROWS if k in r]
        print(f"   {d} [{w}] {f} frames: the main thread {r['tot'] / f:.1f} ms a frame" + (f" (kit 14.3 STEP 1 DEVICE {ref['frame']})" if ref else '') + '; ' + ', '.join(parts))
A, B = 'k144-walk5a-il-vram', 'k144-walk5b-il-main'
if A in host or B in host or A in wins or B in wins:
    print(f"   THE IL-IN-VIDEO-MEMORY PAIR: {A} (ON) vs {B} (OFF)")
    def hv(s, pat):
        m = re.findall(pat, s or '', re.M); return m[-1] if m else '-'
    for lab, pat in (('K7 BOOT TOTAL s', r'^K7 BOOT[^\n]*TOTAL ([\d.]+) s'), ('K13 SHORT', r'^K13 SHORT[^\n]*?((?:spare|SHORT) [\d.]+ MiB)'),
                     ('GC heap at CPend KiB', r'^CPend[^\n]*gc heap(?:@gc)? (\d+) KiB'), ('the GC cap MiB', r'cap (\d+) MiB'),
                     ('newlib top (sbrk peak) KiB', r'^MEM end:[^\n]*peak (\d+)'), ('transfers refused', r'^END vgl xfer:[^\n]*refused (\d+)'),
                     ('WARN K8 video', r'^(WARN K8 video[^\n]{0,80})'), ('IL pool line', r'^(H2 IL pool[^\n]{0,120})')):
        print(f"      {lab}: ON {hv(host.get(A), pat)} | OFF {hv(host.get(B), pat)}")
    for w in ('scene:Game Biome Intro+20:240', 'log:Spawn Dungeon Single Player HUD+30:330'):
        a = wins.get(A, {}).get(w); b = wins.get(B, {}).get(w)
        fa = f"{a['tot'] / a['f']:.1f}" if a and a['f'] else '-'; fb = f"{b['tot'] / b['f']:.1f}" if b and b['f'] else '-'
        print(f"      [{w}] the main thread ms a frame: ON {fa} | OFF {fb}")
PYEOF
# 5k7. (kit 15 integration, vita/notes/kit15-integration.md) THE KIT 15 STEPS: per host log (its H1 SHEPHERD_LOG_DIR names the step) the kit 15 host lines --
#     evict ('J1 evict', every 'J3 evict' pass with its EVICTED / left alone / ms, !! 'WARN J3', the END's 'J2 kit 15 evict' / 'J2 kit 15 block' and the J2
#     lockstep line: !! MISMATCHES or 'on a first run' above 0 (STEP 0's decision, kit15-evict.md section 9), the FAIL END's J2 lines), interp ('K15 INTERP rows':
#     !! rows 0x0 without the OFF arm's line), engine ('K15 CORE' census: the main thread's preemptions; CPend's threads), memdive ('K15 end reports', !! a 'NOTE
#     K15'), mem ('K15 mem defaults'), fixes ('K15 fixes defaults', 'K15 DMR'), route ('K15 plain start' / '[scenestop]'), tools ('K15 SPROF'), aot ('K10 learn
#     (CPend)'), the room at the end ('K13 SHORT', 'MEM end', 'K10 MEM end', ARENA FAIL count) and 'K7 BOOT TOTAL'; per k15-* engine log the engine's [k15 ...]
#     lines (dead references / loose objects, quick native calls, churn, the loading holds and the packed index, the guard band, the quote zoom, the order row,
#     !! '[k15] end report NOT MADE', !! a '300 %' / '317 % drawn on top' scene-change line = mem's fix missing).
echo "--- kit 15: THE STEPS' kit 15 lines (eviction, the interpreter rows, the core census, the end reports, mem, fixes, the plain start, the room at the end)"
python3 -I - "$O" <<'PYEOF'
import glob, os, re, sys
O = sys.argv[1]
def rd(p):
    try: return open(p, errors='replace').read()
    except OSError: return ''
def show(s, pat, n=4, bad=None):
    ms = [m if isinstance(m, str) else m[0] for m in re.findall(r'^(' + pat + ')', s, re.M)]
    for m in (ms if len(ms) <= n else ms[:n // 2] + ms[-(n - n // 2):]):
        print(f"      {'!! ' if bad and re.search(bad, m) else ''}{m[:330]}")
    return ms
for f in sorted(glob.glob(os.path.join(O, 'play*.txt')) + glob.glob(os.path.join(O, 'menu*.txt'))):
    s = rd(f)
    if not re.search(r'^(?:WARN |NOTE |FAIL )?K15[ T]|^J1 evict', s, re.M): continue
    ld = re.search(r'^H1 env SHEPHERD_LOG_DIR=(\S+)', s, re.M); step = ld[1].rsplit('/', 1)[-1] if ld else '(no SHEPHERD_LOG_DIR line: a plain start or a test start)'
    print(f"   {os.path.basename(f)} ({step}):")
    show(s, r'K7 BOOT[^\n]*TOTAL[^\n]*', 1)
    show(s, r'K15 plain start[^\n]*', 1)
    show(s, r'K15 INTERP rows[^\n]*', 1, r'rows 0x0' if 'SHEPHERD_K15_INTERP=0' not in s else None)
    show(s, r'K15 (?:mem defaults|fixes defaults|DMR)[^\n]*', 3)
    show(s, r'J1 evict[^\n]*', 1)
    j3 = re.findall(r'^((?:WARN )?J3 evict[^\n]*)', s, re.M)
    if j3:
        print(f"      J3 evict passes: {len(j3)} line(s); first / last:")
        for m in j3[:2] + (j3[-2:] if len(j3) > 4 else j3[2:]): print(f"      {'!! ' if m.startswith('WARN') else ''}{m[:300]}")
    for m in re.findall(r'^(WARN J3[^\n]*)', s, re.M)[:4]: print(f"      !! {m[:300]}")
    show(s, r'J2 kit 15 (?:evict|block)[^\n]*', 2)
    for m in re.findall(r'^(J2 [^\n]*lockstep runs[^\n]*)', s, re.M)[:2]:
        mm = re.search(r'MISMATCHES (\d+)', m); fr = re.search(r'on a first run (\d+)', m)
        bad = (mm and int(mm[1]) > 0) or (fr and int(fr[1]) > 0)
        print(f"      {'!! (STEP 0 decision: kit15-evict.md section 9) ' if bad else ''}{m[:330]}")
    show(s, r'\[shepjit\] LOCKSTEP RACE[^\n]*', 4, r'.')
    show(s, r'J2 (?:baseline JIT at the FAIL END|\(FAIL END\))[^\n]*', 4)
    show(s, r'K15 CORE (?:ON|CPend|CP\d+)[^\n]*', 3)
    show(s, r'K15 end reports[^\n]*', 1, r'[1-9]\d* OutOfMemory')
    show(s, r'NOTE K15[^\n]*', 4, r'.')
    show(s, r'K15 SPROF[^\n]*', 3, r'WARN')
    show(s, r'K10 learn \(CPend\)[^\n]*', 1)
    show(s, r'K13 SHORT[^\n]*', 2)
    show(s, r'MEM end[^\n]*', 1)
    show(s, r'K10 MEM end[^\n]*', 1)
    af = len(re.findall(r'ARENA FAIL', s))
    if af: print(f"      !! ARENA FAIL lines: {af}")
for e in sorted(glob.glob(os.path.join(O, 'runtime', 'logs', 'k15-*', 'engine.log')) + glob.glob(os.path.join(O, 'runtime', 'logs', 'play-mt', 'engine.log'))):
    s = rd(e)
    if '[k15' not in s: continue
    print(f"   {os.path.relpath(e, O)}:")
    lines = re.findall(r'^\[ *(\d+)\] *((?:FAIL |WRN )?\[k15[^\]]*\][^\n]*)', s, re.M)
    seen = {}
    for fr, m in lines:
        key = re.match(r'\[k15[^\]]*\]\s*(?:f\d+\s+)?[^\s(]+\s*[^\s(]*', m)[0]
        seen[key] = seen.get(key, 0) + 1
        if seen[key] <= 2: print(f"      {'!! ' if 'NOT MADE' in m or m.startswith('FAIL') else ''}f{fr} {m[:300]}")
    for fr, m in re.findall(r'^\[ *(\d+)\] *(\[k12\] scene change[^\n]*(?:300 %|317 %)[^\n]*)', s, re.M)[:3]:
        print(f"      !! (mem's fix missing on this path) f{fr} {m[:260]}")
    show(s, r'\[scenestop\][^\n]*', 2)
PYEOF
# 5c. (kit #7, track probes) the Devolver splash: kit #6's device run had no splash time (data/video-lengths.tsv was not on the card:
#     every engine log said VIDEO(0 clip lengths), the measurement apps' H1 line "not re-based"). Per app: the host's H1 frame-clock line
#     (frame-clock apps: "re-based by 376" = the table was read), the engine's Devolver clip line (its length: 6.267 s from the table, or 0 s),
#     and the dark screen it gave: the frames from the clip's Play to its end and their wall time from simstats-frames.tsv (on the play clock
#     the logo's 6.27 s of real time; on the frame clock 376 frames at the measurement app's rate).
echo "--- the Devolver splash (kit #7 check: the table on the card, the H1 re-base line, the dark-screen time)"
sbad=0
for f in $O/*.txt(N); do
  l=$(grep -h '^H1 frame clock' "$f" 2>/dev/null | head -1 | cut -c1-120); [[ -z $l ]] && continue
  w=$(grep -h '^WARN DP .*video-lengths' "$f" | head -1 | cut -c1-140)
  case $l in *"re-based by 376"*) echo "   ${f:t}: $l";; *"play clock"*|*"not re-based: 0 frames ()"*) echo "   ${f:t}: (play clock: no frame re-base) ${w:+-- !! $w}"; [[ -n $w ]] && sbad=$((sbad + 1));;
    *) [[ ${f:t} == *.prev.txt ]] && echo "   ${f:t}: $l" || { sbad=$((sbad + 1)); echo "   !! ${f:t}: $l -- the frame clock was NOT re-based: data/video-lengths.tsv missing or without the Devolver row"; };; esac
done
for e in $O/runtime/logs/*/engine.log(N); do
  a=${e:h:t}; pl=$(grep -h "VideoPlayer.Play 'Devolver" "$e" | head -1); [[ -z $pl ]] && continue
  pf=$(print -r -- "$pl" | sed -E 's/^\[ *([0-9]+)\].*/\1/'); len=$(print -r -- "$pl" | grep -oE 'Unity timing: [0-9.]+ s[^)]*' | head -1)
  ef=$(grep -h "'Devolver[^']*' reached its end" "$e" | head -1 | sed -E 's/^\[ *([0-9]+)\].*/\1/')
  t=${e:h}/simstats-frames.tsv; dark=
  [[ -n $ef && -f $t ]] && dark=$(awk -F'\t' -v a=$pf -v b=$ef 'NR > 1 && $1 + 0 > a && $1 + 0 <= b {s += $2} END {printf "%.2f", s / 1000}' "$t")
  case $len in *"from the length table"*) echo "   $a: Devolver logo f$pf -> f${ef:-?} ($(( ${ef:-$pf} - pf )) frames)${dark:+, the dark screen ${dark} s of wall time}; $len";;
    *) sbad=$((sbad + 1)); echo "   !! $a: Devolver logo $len -- NOT from the table (0 s): data/video-lengths.tsv was not read (the [k6] video lengths line below)"; grep -h '\[k6\] video lengths\|VIDEO(' "$e" | sed 's/^\[ *[0-9]*\] */      /' | cut -c1-200 | head -2;; esac
done
(( sbad )) && echo "   !! $sbad splash problem line(s): copy the kit's data/shepherd/data/video-lengths.tsv to ux0:data/shepherd/data/ (push-kit.sh does it and checks it, step 5b)" \
  || echo "   ok: the splash table was read wherever a log says"

# 5d. (kit #7, track probes) the host's kit #7 lines: the device profile (DP), the clocks (CLK keep = a plugin's launch clock above 444 kept;
#     CLK change = a clock the app did not set, seen by the watchdog; CLK readout = the CPU Clock row's value changed; CLK measured = the ARM
#     clock timed by a 64-add loop -- it shows a clock PSVshell set outside scePower; CLK resume = after a suspension), P3 (SUSP = a PS-button
#     suspend / standby left out of the play clock) and the measurement app's device probes (PRB: memory budget, big pages, storage, NGS, GPU)
echo "--- kit #7 host lines (device profile, clocks, suspend / resume, the measurement app's probes)"
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE '^(DP|WARN DP|CLK (keep|change|measured|readout|resume)|SUSP|PRB)' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(DP|WARN DP|CLK (keep|change|measured|readout|resume)|SUSP|PRB|WARN PRB)' "$f" | cut -c1-330 | sed 's/^/      /' | head -${SHOW_PRB:-40}
done
[[ -f $O/device-profile.txt ]] && { echo "   device-profile.txt (written at every start of a GL app):"; grep -vE '^#' "$O/device-profile.txt" | tr -d '\r' | cut -c1-200 | sed 's/^/      /' | head -24; }
[[ -f $O/probes/storage.txt ]] && { echo "   probes/storage.txt:"; grep -E '^(speed|measured)' "$O/probes/storage.txt" | tr -d '\r' | cut -c1-240 | sed 's/^/      /'; }

# 5e. (kit #8, track play; vita/notes/kit8-play.md) the host's lines: TOUCH rear = the rear panel's corners as L2 / R2 / L3 / R3 (set-up, the
#     first presses, the end line); SAVE backup / SAVE verify = a save file kept in save-backups/ before the game replaced it, and every save
#     write read back + checked; CLK readout ... MEASURED = the CPU Clock row showed the measured clock (a PSVshellPlus profile). The engine's
#     [k8] lines: the PC-only links hidden, the game's graphics settings, the late input latch (how much fresher the controls were read), the
#     frame-time histogram (play clock; with Frame Pacing on also the locked areas), the kit #8 rows' changes, a restore at the start.
echo "--- kit #8 lines (rear touch, save backups, the measured clock; engine: links, latch, frame times, rows)"
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE '^(TOUCH rear|N> SAVE|SAVE (backup|verify))|CLK readout .*MEASURED' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(TOUCH rear|N> SAVE|SAVE (backup|verify))|CLK readout .*MEASURED' "$f" | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K8:-30}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k8\]|\[pad\] native (L2|R2|L3|R3)' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[k8\]|\[pad\] native (L2|R2|L3|R3)' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K8:-30}
done
[[ -d $O/save-backups ]] && { echo "   save-backups/ (the 5 newest per save file; pending-restore/ = a backup chosen for the next start):"; (cd "$O/save-backups" && find . -type f ! -name '._*' | sed 's#^\./##' | LC_ALL=C sort | while read -r f; do echo "      $(stat -f %z "$f") B  $f"; done) | head -40; }

# 5f. (kit #8, tracks jit / boot / physics) the host's lines -- JIT (the JIT app 00097): J1 = the 2 MiB code block taken before the partition
#     and the ForVM probe (the largest ADDITIONAL block: how much code memory the Vita grants), WARN J1 = the block refused / the probe's memory
#     not all back, C3 / PIN jit-compiler = the compiler thread on the 4th core (or USER_2, and why), J2 = the end (entry points, traces, code
#     KiB used of 2,048, publishing windows and their time), LOCKSTEP RACE = the optional lockstep start's logged races (must be 0 on a first run);
#     boot (the launcher apps 00193 / 00194; device-profile.txt in every app): K8 L / K8 BOOT = the launcher's splash (TIME TO SPLASH, the
#     module read behind the logo), MEM start / MEM k8-released / H2 partition = the memory the engine got (the 314 / 315 question), K8 video =
#     the game's own clips played by the video decoder, K8 boot = the model check / clean boot screen; physics (the play apps): PHYS = the level
#     and the pool block, WARN PHYS = the settings file missing (level 0), END physics = the pool / Box2D high water
echo "--- kit #8 lines (JIT, boot / launcher / real video, physics)"
K8X='^(J1|WARN J1|J2|C3 jit-compiler|PIN jit-compiler|K8 |MEM (start|k8-released|before-gl|after-gl)|H2 partition|PHYS|WARN PHYS|END physics|WARN K8|K9 |WARN K9)|LOCKSTEP RACE|shepgl_tex_data'   # (kit #9 device: K9 / WARN K9 = the decoder's output delay, its library before vitaGL, the track's switches; MEM before-gl / after-gl = what vitaGL got)
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K8X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K8X" "$f" | cut -c1-330 | sed 's/^/      /' | head -${SHOW_K8X:-40}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[phys\] bound|\[physics2d\]|\[k8\] (preload|fixed steps)|\[shepjit\]|LOCKSTEP RACE|\[k9\]' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[phys\] bound|\[physics2d\]|\[k8\] (preload|fixed steps)|\[shepjit\]|LOCKSTEP RACE|\[k9\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K8X:-24}
done
for t in $O/runtime/logs/*/shepjit-traces.tsv(N) $O/runtime/logs/*/shepjit-aborts.tsv(N) $O/cache/jit-learn.tsv(N); do echo "   ${t#$O/}: $(grep -vc '^#' "$t") row(s) (the JIT's traces / aborts / learning cache)"; done
[[ -f $O/device-profile.txt ]] && { echo "   device-profile.txt (kit #8: the hardware model check and the real firmware):"; grep -E '^(model|firmware)' "$O/device-profile.txt" | tr -d '\r' | cut -c1-220 | sed 's/^/      /'; }

# 5g. (kit #9) the host's kit #9 lines -- lever 32 (the gc track: K9 GC = the configuration, the majors in order as cs / cf pairs instead of long
#     serial s pauses, the worker waits, the end line's pauses; PIN sgen worker = the concurrent marker on USER_2); JIT round 2 (J2 kit #9: the
#     trap sites, recompiles, calls, decay); the runtime (K9 unbox: trimmed CoreLib methods reached -- a count near 1024 trampolines is the one
#     to report; K9 fast TLS probe = STEP 0's "0 foreign values in N reads", a WARN line = SHEPHERD_FAST_TLS=0 in the env files; H8 fast TLS
#     survey); fidelity (FP: every Mono thread's float rules, FZ 0 DN 0 expected); physics (END physics workers: only with workers on); the
#     device track (K9 the splash's decoder: output delay N = both launcher steps; K9 video reserve / K9 video: the engine's own logo; the
#     title press = PASS M1 "(nothing selected: the title press, kit #9)"; SUSP lines are in 5d)
echo "--- kit #9 lines (lever 32 GC, JIT round 2, runtime, float rules, physics workers, the logos' decoder, the title press)"
K9X='^(K9 |WARN K9|PIN sgen|J2 kit #9|H8 fast TLS|FP |WARN FP|END physics workers)|^PASS M1 .*title press'
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K9X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K9X" "$f" | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K9:-48}
  ph=$(grep '^P f=' "$f" | tail -1 | grep -oE '\| phys [^|]*' | head -1); [[ -n $ph ]] && echo "      the last heartbeat's physics part: $ph"
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k9\]' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[k9\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K9:-16}
done
if grep -qE $'\truntime/k9-avc-drain\\.(off|marker)$' "$O/card-manifest.txt" 2>/dev/null; then
  echo "   !! runtime/k9-avc-drain.off / .marker is on the card: the decoder's end-of-stream call crashed or hung once and is now skipped (README-KIT9.txt: send the logs; delete the file to try again)"
else echo "   runtime/k9-avc-drain.off: not on the card (the decoder's end-of-stream call never failed)"; fi
for f in $O/env*.txt(N) $O/args*.txt(N); do echo "   (on the card) ${f:t}: $(grep -v '^#' "$f" | tr -d '\r' | tr '\n' ' ' | cut -c1-200)"; done
# 5h. (kit #9, track jit) THE JIT A/B -- game-logic time per arm (README-KIT9 STEPS 2-7, X6): each start's prof.tsv in its own folder
#     runtime/logs/play-ab-<n>-<arm>/ (the arm's env file sets SHEPHERD_LOG_DIR), read by vita/jit/ab/logic_ab.py: GAME LOGIC per arm (median /
#     range), each arm against A (the JIT off); RENDER is the control (it must stay flat -- a start whose render moved > 0.5 ms is flagged)
LA=${SHEPHERD_REPO:-${SHEPHERD_REPO:-$HOME/src/shepherd}}/vita/jit/ab/logic_ab.py
typeset -A abf; abf=()
for pt in $O/runtime/logs/play-ab-*/prof.tsv(N); do arm=${${pt:h:t}##*-}; abf[$arm]+="${abf[$arm]:+,}$pt"; done
if (( ${#abf} )); then
  echo "--- the JIT A/B (00097, game logic vs render): $(for k in ${(ok)abf}; do echo -n "$k: $(print -r -- ${abf[$k]} | tr ',' '\n' | wc -l | tr -d ' ') start(s)  "; done)"
  if [[ -f $LA && -n ${abf[A]:-} ]]; then
    args=(A=${abf[A]}); for k in ${(ok)abf}; do [[ $k == A ]] || args+=($k=${abf[$k]}); done
    python3 "$LA" $args 2>&1 | sed 's/^/   /' || echo "   (logic_ab.py stopped; later: python3 $LA $args)"
  else echo "   (logic_ab.py not found at $LA or no arm A yet: set SHEPHERD_REPO; the prof.tsv files are copied)"; fi
fi

# 5i. (kit #10) the host's and the engines' kit #10 lines -- memory (K10 MEM: the slot sizes / the ladder; K10 POOL: the shared pool when an env
#     file turned it on, its "vitaGL" line is the device question; K10 MEM end: the ladder's steps and what each gave back), aot (H8 K10 aot,
#     K10 ilz: the compressed-IL DLLs checked once / by stamp, K10 learn: the learning record), io ([k10] io / io end: the chunked pack, the
#     decode-ahead worker, the lanes; Verify Files' read rate = the card's real MiB/s), cache ([k10] learning: the maps / predictions / Continue
#     manifests; the PS Vita rows), boot (K10 boot screen, K10 IL bundle VERIFY / ON, K10 the splash's drain + K10 video: the logos 188 of 188 and
#     whether the time stamps proved it, K10 BOOT anatomy), fidelity (K10 FP: the float rules, the bench)
echo "--- kit #10 lines (memory, compressed IL, the chunked pack, the learning caches, the boot screen, the IL bundle, the logos' drain, float rules)"
K10X='^(K10 |WARN K10|FAIL K10|H8 K10|H2 partition \(kit #10)'
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K10X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K10X" "$f" | cut -c1-330 | sed 's/^/      /' | head -${SHOW_K10:-60}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k10\]' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[k10\] (io|learning|Verify Files|Cache|memory ladder|load|preload)|\[k8\] preload' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K10:-40}
done
# the boot time, the first start vs the second (README-KIT10 STEPS 1 / 2: the same launcher app twice; the host's K7 BOOT line = the time to
# the game's splash, the work left after it, TOTAL = the Main Menu scene)
bt() { grep -h '^K7 BOOT' "$1" 2>/dev/null | head -1 | grep -oE 'TOTAL [0-9.]+ ?s|total [0-9.]+ ?s' | head -1; }
for app in play-mt-launcher play-gaot-launcher play-mt menu_gl-measure; do
  [[ -f $O/$app.prev.txt && -f $O/$app.txt ]] || continue
  echo "   boot, $app: the start before (.prev.txt) $(bt $O/$app.prev.txt) -> the last start $(bt $O/$app.txt)   [$(grep -h '^K7 BOOT' "$O/$app.txt" | head -1 | cut -c1-200)]"
done
for t in $O/runtime/logs/*/aot-learn.tsv(N); do echo "   ${t#$O/}: $(grep -vc '^#' "$t") method(s) the AOT code missed (kit #10 aot: python3 vita/tools/k10_learn.py merge -> the next build's learned list)"; done
for t in $O/runtime/logs/*/assemblies.txt(N); do echo "   ${t#$O/}: $(grep -vc '^#' "$t") assemblies in boot order (the IL bundle's order: vita/tools/il_bundle.py)"; done
[[ -f $O/cache/il/k10-ilb.ok ]] && echo "   cache/il/k10-ilb.ok on the card: the IL bundle is verified on this card ($(head -1 $O/cache/il/k10-ilb.ok))" || echo "   cache/il/k10-ilb.ok: NOT on the card (the bundle stayed in its compare start: K10 IL bundle lines above)"
[[ -f $O/cache/k10-ilz-verified.tsv ]] && echo "   cache/k10-ilz-verified.tsv: $(grep -vc '^#' $O/cache/k10-ilz-verified.tsv) compressed-IL DLL(s) checked against their originals"
if grep -qE $'\truntime/k10-avc-refeed\\.(off|marker)$' "$O/card-manifest.txt" 2>/dev/null; then
  echo "   !! runtime/k10-avc-refeed.off / .marker is on the card: the logos' drain did not come back once and is now skipped (send the logs; delete the file to try again)"
else echo "   runtime/k10-avc-refeed.off: not on the card (the logos' drain never failed)"; fi

# 5j. (kit #11) the host's and the engines' kit #11 lines -- device (K11 device defaults: the logging diet / DMA copies / the player build per
#     app; K11 boot screen emblem: which emblem of the card's set this start drew), walk ('<tag> cheap:' = the C heap census; K10 POOL / H2
#     partition: the shared pool, the play apps' default), [k11] Verify Files window (the short line), [k11] gpu1 / pass counters (opt-in) --
#     and the hardware probes' answers (RESULT / PASS / FAIL lines of ux0:data/shepherd-probes/*.txt)
echo "--- kit #11 lines (device defaults, the boot screen's emblem, the shared pool, the C heap census, Verify Files, the GPU rows asked for)"
K11X='^(K11 |WARN K11|FAIL K11|K10 POOL|H2 partition)| cheap: '
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K11X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K11X" "$f" | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K11:-24}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k11\]' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[k11\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-260 | sed 's/^/      /' | head -${SHOW_K11:-16}
done
# 5k. (kit #12) the host's and the engines' kit #12 lines -- the defaults table (K12 defaults: which rows are on, which the env file set),
#     the boot rows (K12 boot sequence / plugins), walkb (K12 WALKB, K12 vpkilz), walka (the GC params, objects marked in place), the engine's
#     [k12] lines (the scene-change cleanup: GC heap in use old scene -> unloaded -> collected, textures, the pause; the boot sequence; the
#     plugin handoff; the PS Vita tab)
echo "--- kit #12 lines (the defaults table, the boot sequence, plugins, the compressed code, the scene-change cleanup)"
K12X='^(K12 |WARN K12|FAIL K12)'
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K12X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K12X" "$f" | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K12:-24}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k12\]' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[k12\]' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-260 | sed 's/^/      /' | head -${SHOW_K12:-16}
done
# 5l. (kit #13) the host's and the engines' kit #13 lines -- the defaults table (K13 defaults), the shader cache's lines ([gl] gxp cache: miss /
#     verify / hit; a refused program's empty slot), the engine's [k13] lines (bootc: clip 2's decoder work area, the
#     crossfade, Press X's swallowed touches; walkc / basec / looks / speed end lines) and cache/gxp/'s file list
echo "--- kit #13 lines (the defaults table, the shader cache, bootc / walkc / basec / looks / speed)"
K13X='^(K13 |WARN K13|FAIL K13|K8 L launcher: K13)'
for f in $O/*.txt(N); do
  [[ ${f:t} == (card-manifest|device-profile|vita-settings|pad).txt ]] && continue
  n=$(grep -cE "$K13X" "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE "$K13X" "$f" | cut -c1-300 | sed 's/^/      /' | head -${SHOW_K13:-24}
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k13\]|\[gl\] gxp cache' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"; grep -hE '\[gl\] gxp cache|\[k13\] (FALLBACK|Press X|clip|K13 clip|crossfade)' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-260 | sed 's/^/      /' | head -${SHOW_K13:-16}
done
[[ -f $O/cache/gxp/LISTING.txt ]] && echo "   cache/gxp/: $(grep -c 'gxpc' $O/cache/gxp/LISTING.txt) program set file(s)"
grep -hE 'gxp cache|FALLBACK: the shader compiler rejected' $O/runtime/logs/*/engine.log(N) 2>/dev/null | grep -E 'empty slot|rejected' | sort -u | cut -c1-220 | sed 's/^/   REFUSED: /' | head -8
# 5n. (kit 14.1 boot, vita/notes/kit14-1-boot.md) the launchers' clip lines in their host logs: the order (the logo clip first, the game's), the first clip's decoder
#     work area (on a 1 MiB boundary: which way the console took is device evidence), clip 2 on the re-created decoder, the luma-red clear's time (ESTIMATE ~6-10 ms
#     a picture; kit 13.1 DEVICE 52 ms), the boot's TIME TO SPLASH / release, and any K141 fallback line.
echo "--- kit 14.1 boot lines (the launchers' host logs)"
for f in $O/play-*launcher*.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE 'kit 14\.1|K141' "$f" 2>/dev/null); (( n )) || { echo "   ${f:t}: no kit 14.1 line (a kit 14 launcher's log?)"; continue; }
  echo "   ${f:t}:"; grep -hE 'K8 L launcher: kit #12 boot sequence|K13 clip [12]:|K141|K8 BOOT|K12 boot sequence' "$f" | cut -c1-240 | sed 's/^/      /' | head -${SHOW_K141B:-14}
done
# 5n1. (kit 14.2 boot, vita/notes/kit14-2-boot.md) the host's K142 lines -- every app: "K142 boot steps" (the process time of each host step: where the
#      boot goes); the launchers: "K142 launcher boot" (the order this start took) and "K142 the partition behind the logos" (a WARN = the launcher gave
#      back a whole MiB or more of user memory at its release: report it). The engine: a refused shepherd.pk2 ("not used": the version-1 file was read) and
#      the chunked pack's decoded-hash checks (any BAD = report it; "N on the reading thread, X ms" = what the first-decode check cost that start).
echo "--- kit 14.2 boot lines (the host's K142 lines; the chunked pack's refusal / hash checks)"
for f in $O/*.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE '^(WARN )?K142 ' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(WARN )?K142 ' "$f" | cut -c1-300 | awk '/^WARN/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K142:-8}
done
# 5n1b. (kit 14.3 boot, vita/notes/kit14-3-boot.md) the launchers' "K143 launcher boot" (did the engine start behind the logos this start?), "K143 the engine's
#      start behind the logos" (the user memory the early threads took, vitaGL's threshold, where vitaGL's malloc (1) came from: a WARN = report it), "K143
#      the fast-TLS survey at the gate" (a WARN = a slot set after the runtime chose its slots: report it) and "K143 boot steps"; the engine's "[k143] catalog"
#      lines (loaded from pack/shepherd.catbake or built here, with the reason; the calls into the game; any "not used" / "refused" / "CHECK ... FAIL" = report
#      it) beside kit 14's "kept compact ... (built | loaded from the pre-built file in N ms)".
echo "--- kit 14.3 boot lines (the engine's start behind the logos; the catalog from its pre-built file)"
for f in $O/*.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE '^(WARN )?K143 (launcher boot|the engine|boot steps|the early|the fast-TLS)' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(WARN )?K143 (launcher boot|the engine|boot steps|the early|the fast-TLS)' "$f" | cut -c1-420 | awk '/^WARN/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K143:-6}
done
for e in $O/runtime/logs/*/engine.log(N); do
  grep -hoE '\[k14\] catalog .*kept compact.*|\[k143\] catalog.*' "$e" 2>/dev/null | awk '/not used|refused|FAIL|were not used/ { print "!! " $0; next } { print }' | cut -c1-560 | sed "s|^|   ${e:h:t}: |" | head -4
done
for e in $O/runtime/logs/*/engine.log(N); do
  grep -hoE 'shepherd\.pk2 not used: .{0,160}|decoded-hash checks \(mode [0-9]\) [^;]*' "$e" 2>/dev/null | awk '/not used| [1-9][0-9]* BAD/ { print "!! " $0; next } { print }' | cut -c1-240 | sed "s|^|   ${e:h:t}: |" | head -4
done
# 5n5. (kit 14.4 boot, vita/notes/kit14-4-boot.md) the host's "K144 match" (the card's engine file is the one this app was built with; "FAIL K144" = the app and
#      the engine file come from different kits: install all seven apps of the kit), "K144 vpkilz" (the VPK's own pairs taken by the build's record: the first
#      start after an install reads none of them whole) beside "K12 vpkilz" (pairs checked in full / by stamp); the engine's "[k144] catalog file" (the
#      identity taken by the stamp of an earlier check, or why not), "[k144] icall table" (replayed from its file / made here, and why) and the registry's time.
echo "--- kit 14.4 boot lines (one kit's apps + engine file; the VPK pairs by the build's record; the catalog identity's stamp; the icall table)"
for f in $O/*.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE '^(WARN |FAIL )?K144 |^K12 vpkilz' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(WARN |FAIL )?K144 |^K12 vpkilz' "$f" | cut -c1-420 | awk '/^(WARN|FAIL)/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K144:-8}
done
for e in $O/runtime/logs/*/engine.log(N); do
  grep -hoE '\[k144\] (catalog|icall).*|icalls: rows from .*registry up in .*' "$e" 2>/dev/null | awk '/FAIL|DIFFERS|not written|refused|damaged/ { print "!! " $0; next } { print }' | cut -c1-400 | sed "s|^|   ${e:h:t}: |" | head -6
done
# 5n6. (kit 15 boot, vita/notes/kit15-boot.md) the launchers' "K15 boot work during the logos" (ON: the engine's boot behind the logos -- where the hold was
#      answered, how long the GL gate waited; the second K15 line: the boot's seconds behind the logos / while vitaGL came up, the hold's wait, newlib's allocator
#      held, and the start's own saving against kit 14.4's order (DERIVED in the line); OFF: kit 14.4's order and the K143 steps line's park), the "K15 logos"
#      line (BOTH arms: each clip's pictures, late pictures, slowest decode, span, and its sound's gaps / ms behind its own clock -- 5a vs 5b: the same counts = the logos
#      whole), the K143 pin verdict beside it (a WARN = the pin missed), the registry's stop note, and every app's K15T lines (the interpreter's transform
#      counters at each checkpoint and at the Main Menu: each transforming thread's own clock summed, the two passes of the optimized tier only).
echo "--- kit 15 boot lines (the engine's boot during the logos; the logos' pacing; the interpreter's transform counters)"
for f in $O/*.txt(N); do
  n=$(grep -cE '^(WARN )?K15 |K15T |^(WARN )?K143 (boot steps|the engine)' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}:"; grep -hE '^(WARN )?K15 |^(WARN )?K143 (boot steps|the engine)|^(CP0|K7 BOOT|CPend|H11) K15T ' "$f" | cut -c1-720 | awk '/^WARN|NOT seen to end/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K15B:-14}
done
for e in $O/runtime/logs/*/engine.log(N); do
  grep -hoE 'registry up in .*stopped at kit 15 boot.s checkpoint.*' "$e" 2>/dev/null | cut -c1-300 | sed "s|^|   ${e:h:t}: |" | head -2
done
# 5m. (kit 14.1 looks, vita/notes/kit14-1-looks.md) the engine's [k141] looks lines -- the menus' backdrop by its own program
#     (SHEPHERD_K141_BACKDROP): a count line at the 1st, 10th, 100th, ... panel ("N panel(s) by its program, M handed back (provider P, black
#     hold H, no triangle T)"), the first panel of each hand-back reason, the provider's own reason line (it says the panel was "drawn as before" by the ramp rule: a
#     refused program, the GPU-mesh path off, a refused draw, a keyword / blend it does not draw); the world sprites' pass blend
#     (SHEPHERD_K141_WORLDBLEND): the first changed sprite of each shader. With the row ON and the menu's Settings opened, no count line =
#     the row never ran; "provider P" > 0 or a "drawn as before" line = the panel fell back to kit 14's (a !! line).
echo "--- kit 14.1 looks lines (the menus' backdrop by its program, the world sprites' pass blend)"
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k141\] (backdrop|worldblend)' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"
  grep -hE '\[k141\] (backdrop|worldblend)' "$e" | grep -v 'backdrop probe' | sed 's/^\[ *\([0-9]*\)\] *//' | cut -c1-260 | awk '/drawn as before|provider [1-9]|declined it/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K141:-12}
done
# 5n2. (kit 14.2 logic, vita/notes/kit14-2-logic.md) the measured CPU clock every 5 s (the host logs' "CLK at <s> s (engine frame ~N): measured ~M MHz
#     (T timed, best of a / b / c / d)" lines: the clock the walk really ran at; the whole-run "CLK every 5 s" summary), Rewired without the keyboard
#     ("[k142] rewired": the set-up line at boot, the summary at the end -- "keyboard stays enabled" = the row stood down: the pad as keys or
#     SHEPHERD_PRESS; "!! a Rewired.Glyphs component" = a glyph that reads the keyboard's state was on screen), and the trigger step's split
#     ("[phys] k142 trigger step": the dispatch a step = the game's handlers + the engine's part; the sync Exits' handlers outside the step apart).
#     The CLK lines are the watchdog's own (no activity, not in the black box's ring): a silent load of > 120 s still gets its STALL? line.
echo "--- kit 14.2 logic: the measured clock every 5 s, Rewired without the keyboard, the trigger step's dispatch split"
for f in $O/play*.txt(N) $O/menu_gl-measure.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE '^CLK at [0-9.]+ s \(engine frame' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}: $n CLK line(s) every 5 s ($(grep -c '^STALL? ' "$f") STALL? line(s) in this log); the measured step by engine frame (first, then one in every ${SHOW_CLK_EVERY:-12}):"
  grep -hE '^CLK at [0-9.]+ s \(engine frame' "$f" | awk -v k=${SHOW_CLK_EVERY:-12} 'NR == 1 || NR % k == 0 { print "      " substr($0, 1, 200) }'
  grep -hE '^CLK every 5 s' "$f" | cut -c1-240 | sed 's/^/      /'
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k142\] rewired|\[phys\] k142 trigger step' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"
  grep -hE '\[k142\] rewired|\[phys\] k142 trigger step' "$e" | sed 's/^\[ *\([0-9]*\)\] *//' | cut -c1-440 | awk '/stays enabled|no ConfigVars|!! / { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K142:-8}
done
# 5n4. (kit 14.4 logic, vita/notes/kit14-4-logic.md) the trigger step's dispatch ("[phys] k144 trigger step": the attached-body walks and their component
#     visits a step, the asks the pairs answered, the listener masks read by the byte; =check's verdict -- a FAIL is a kept answer the walk did not
#     give: !!) and our own diagnostics ("K144 diagnostics" in the host log: the mode and why -- a plain start = quiet; "[k144] diagnostics" in the
#     engine log: heartbeats at the render join / after the frame, full / quiet, the menu watch's stop; CPend's quiet count). Then the HEARTBEAT
#     FRAMES in each black box's frame ring (the last 120 frames): each frame at a multiple of 50 against the mean of its neighbours (+-5, no GC,
#     not themselves heartbeats) -- kit 14.3 paid +70..141 ms there on Play MT (the drain) and +16..18 on Measure. With the row a heartbeat at the
#     join makes no sync point (no drain); what it still costs is in the engine line's [full N: ... each | quiet N: ... each, the host's part]
#     -- the device's own reading of each kind (kit 14.3's counters put a Play MT heartbeat's non-drain part at >= ~30-38 ms; a quiet one's cost
#     is not known before the device reads it). The ring is noisy (+-tens of ms a frame): read the engine line first. A quiet start's last P
#     line can be up to 499 frames before the end: the end's memory is CPend's (printed below for each quiet start).
echo "--- kit 14.4 logic: the trigger step's dispatch, our own diagnostics, the heartbeat frames in the black box"
for f in $O/play*.txt(N); do
  [[ $f == *.prev.txt ]] && continue
  n=$(grep -cE '^K144 diagnostics' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}: $(grep -cE '^P f=' "$f") P line(s), $(grep -cE '^CP[0-9]+ f=' "$f") checkpoint(s)"
  grep -hE '^K144 diagnostics' "$f" | cut -c1-300 | sed 's/^/      /'
  if grep -qE '^K144 diagnostics: QUIET' "$f"; then   # (a quiet start: the last P line is not the end's memory)
    echo "      a quiet start: the last P line is $(grep -E '^P f=' "$f" | tail -1 | grep -oE '^P f=[0-9]+' | sed 's/^P //'), the end $(grep -E '^CPend f=' "$f" | tail -1 | grep -oE '^CPend f=[0-9]+' | sed 's/^CPend //') -- the end's memory:"
    grep -E '^CPend (ram|gc):' "$f" | tail -2 | cut -c1-300 | sed 's/^/        /'
  fi
done
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[phys\] k144 trigger step|\[k144\] diagnostics|FAIL k144' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"
  grep -hE '\[phys\] k144 trigger step|\[k144\] diagnostics|FAIL k144' "$e" | sed 's/^\[ *\([0-9]*\)\] *//' | cut -c1-820 | awk '/-- FAIL|FAIL k144/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K144:-12}
done
for b in $O/runtime/logs/*/blackbox-live.txt(N); do
  awk '/^f[0-9]+\t/ { sub("f", "", $1); fr[NR] = $1; w[NR] = $2; g[NR] = $3 }
       END { for (i in fr) if (fr[i] % 50 == 0) { s = 0; c = 0; for (j = i - 5; j <= i + 5; j++) if (j != i && (j in fr) && g[j] == 0 && fr[j] % 50 != 0) { s += w[j]; c++ }
             if (c > 0) printf "%d\t%.1f\t%.1f\t%.1f\t%.1f\n", fr[i], w[i], g[i], s / c, w[i] - s / c } }' "$b" | sort -n > $O/.k144hb.tsv
  [[ -s $O/.k144hb.tsv ]] || { rm -f $O/.k144hb.tsv; continue; }
  echo "   ${b:h:t}/blackbox-live.txt, the heartbeat frames (frame, wall ms, its GC pause, the neighbours' mean, extra ms):"
  awk -F'\t' '{ printf "      f%s %s ms (GC %s) vs %s: %+.1f ms%s\n", $1, $2, $3, $4, $5, ($1 % 500 == 0 ? " (a 500 mark)" : "") }' $O/.k144hb.tsv
  rm -f $O/.k144hb.tsv
done
if [[ -d $O/shepherd-probes ]]; then
  echo "--- the hardware probes (ux0:data/shepherd-probes/)"
  for f in $O/shepherd-probes/*.txt(N); do
    echo "   ${f:t}: $(grep -cE '^RESULT' "$f") RESULT line(s); last line: $(tail -1 "$f" | tr -d '\r' | cut -c1-120)"
    grep -hE '^RESULT' "$f" | tr -d '\r' | cut -c1-220 | sed 's/^/      /' | head -${SHOW_PROBES:-12}
  done
  [[ -d $O/shepherd-probes/gpu-exactness-gxp ]] && echo "   gpu-exactness-gxp/: $(find $O/shepherd-probes/gpu-exactness-gxp -type f | wc -l | tr -d ' ') compiled shader file(s)"
fi
# 5o. (kit 14.2 gpu, vita/notes/kit14-2-gpu.md) the multiply blend: the engine's [k142] modgrab lines (SHEPHERD_K142_MODGRAB: 1 = auto -- the
#     self-test's verdict on this GPU: "the blend unit multiplies" (exact, or N px within 1 level) / "the blend unit is wrong: the grab path" /
#     undecided, with each try's ms; 2 = the grab path forced; the running counts of MOD mesh draws by each; the grab path's two targets made /
#     released with vitaGL's pools on the Vita) and the two kit 14.2 probes in full: gpu-blend.txt (the Shepherd Blend Probe,
#     SHPP00007: every GlBackend.SetBlend mode read back on vitaGL, the MOD grab path) and dmr-probe.txt (the Shepherd DMR Probe, SHPP00008:
#     sceAppMgrGrowMemory through DMR, the OFF arm "DMR absent" before the install). A !! line = the multiply is wrong on this GPU, the check
#     could not decide (undecided after its tries), the readback was not usable, the composite program was refused, a stencil-writing MOD draw
#     was kept on the blend unit, or a probe answer that is not the expected one. Each log's verdict is printed first (the self-test line that
#     decided: "VERDICT ..." comes right after the try number, so the cut never hides it), then every [k142] line in order.
echo "--- kit 14.2 gpu lines (the multiply blend's self-test and counts; the blend probe; the DMR probe)"
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k142\] (modgrab|FALLBACK)' "$e" 2>/dev/null); (( n )) || continue
  v=$(grep -hE '\[k142\] modgrab self-test try [0-9]+: VERDICT' "$e" | tail -1 | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-200)
  echo "   ${e:h:t}/engine.log: ${v:-no verdict line (SHEPHERD_K142_MODGRAB=2 forced, or no MOD draw was tested)}"
  grep -hE '\[k142\] (modgrab|FALLBACK)' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-520 | awk '/WRONG|not usable|VERDICT undecided|verdict undecided|tries -- the blend|rejected|no composite|has no u_xform|stencil state writes/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K142:-16}
done
for pf in gpu-blend dmr-probe; do
  f=$O/shepherd-probes/$pf.txt; [[ -f $f ]] || { echo "   shepherd-probes/$pf.txt: not on the card (that probe has not run)"; continue; }
  echo "   shepherd-probes/$pf.txt: $(grep -cE '^RESULT' "$f") RESULT line(s); last line: $(tail -1 "$f" | tr -d '\r' | cut -c1-120)"
  grep -hE '^RESULT' "$f" | tr -d '\r' | cut -c1-260 | awk '/=WRONG|=BAD|=MISSED|=NOT_BUILT|=CHECK|unit=unclear/ { print "      !! " $0; next } { print "      " $0 }'
done

# 5s3. (kit 14.3 spine, vita/notes/kit14-3-spine.md) the skeleton jobs on the spare cores: each walk's "[k143] spine" lines (the bind -- the frame, the
#     game's thread let go and how long it took, pinned or not -- the job kind, the exit line: jobs, busy time per thread, jobs run alone, exceptions,
#     the frames whose LateUpdate phase began with a job unfinished and how far into it the last job ran = an upper bound of the main thread's
#     wait), the host log's PIN lines of the shepherd-spine threads, the per-thread CPU line's spine / Dispatch Thread entries and their stack
#     lines, and per profiler window the LOD updaters' ms a frame + the "spine:" count rows (per frame; the batch schedule's joins: how many, the
#     main thread's time in them, the jobs it ran itself). A !! line = the row stood down (bind failed / never bound / an engine thread did not
#     start: the game's thread untouched), the game's thread took more than 2 s to leave, a job threw, a job of an unknown kind ran, a spine
#     thread was not pinned, an updater type of a shape the check does not know, or (batch schedule) a LateUpdate phase began with a job
#     unfinished (a job handed by code outside the joined places: the schedule's completeness, must be 0) or an engine callback was entered
#     inside a run with a job unfinished (the updater check missed a path: must be 0). (verify round) The exit line also gives, per spine
#     thread, how long the joins waited for a job that thread held (thread 1 = the 4th core when the C3 probe passed).
echo "--- kit 14.3 spine: the skeleton jobs on the spare cores (the bind, the exit line, the threads, the profiler windows)"
for e in $O/runtime/logs/*/engine.log(N); do
  n=$(grep -cE '\[k143\] spine' "$e" 2>/dev/null); (( n )) || continue
  echo "   ${e:h:t}/engine.log:"
  grep -hE '\[k143\] spine' "$e" | sed 's/^\[ *\([0-9]*\)\] */f\1 /' | cut -c1-1600 | awk '/not active|bind failed|did NOT leave|did not start|could not be|still draining|!!|threw|not pinned|keeps its affinity|not a shape this code can check|NEGATIVE|[1-9][0-9]* of an unknown kind|[1-9][0-9]* exception|job unfinished: [1-9][0-9]* of .*schedule batch|inside a run with a job unfinished: [1-9]/ { print "      !! " $0; next } { print "      " $0 }' | head -${SHOW_K143S:-8}
  pt=${e:h}/prof.tsv
  if [[ -f $pt ]]; then
    awk -F'\t' '$1 ~ /^\[window/ && ($4 ~ /^SkeletonAnimationLODManager\.(Update|LateUpdate)/ || $4 ~ /^spine: /) { w = $1; sub(/^\[window /, "", w); sub(/\].*/, "", w); f = $2 + 0; if (f <= 0) next;
        v = ($3 == "count") ? $5 / f : $6 / f; u = ($3 == "count") ? (($4 ~ /\(us/) ? " us/f" : " /f") : " ms/f"; printf "      [%s] %-60s %10.3f%s\n", w, substr($4, 1, 60), v, u }' "$pt" | head -${SHOW_K143P:-24}
  fi
done
for f in $O/play*.txt(N); do
  [[ $f == *.prev.txt ]] && g=" (the previous start)" || g=""
  n=$(grep -cE '^PIN shepherd-spine|^H11 K7 CPU time per thread' "$f" 2>/dev/null); (( n )) || continue
  echo "   ${f:t}$g:"
  grep -hE '^PIN shepherd-spine' "$f" | cut -c1-220 | awk '/NOT PINNED|differs/ { print "      !! " $0; next } { print "      " $0 }'
  grep -hE '^H11 K7 CPU time per thread' "$f" | grep -oE '(Main|Dispatch Thread|shepherd-spine-[0-9]) [0-9.]+' | tr '\n' ';' | sed 's/^/      CPU s: /; s/;$/\n/'
  grep -hE '^STK end: (Dispatch Thread|shepherd-spine)' "$f" | cut -c1-160 | sed 's/^/      /'
done

# 6. the numbers, version by version (owner request 2026-10-13): this pull's runs -> vita/perf-history.tsv + .md in the repo, then
#    "vs last version" (idle Main Menu ms / fps, boot, memory, GC). Reads $O only. The two files are left for a commit after a look.
#    (kit #8: every pull folder of the devicelogs parent -- this one and any earlier pull of the session, e.g. the main session's when this is
#    the extras' -- is added; a run already in the table is never counted twice.)
PH=${SHEPHERD_REPO:-${SHEPHERD_REPO:-$HOME/src/shepherd}}/vita/tools/perf_history.py
echo
if [[ -f $PH ]]; then
  echo "== perf history (vita/perf-history.md; the story per version: vita/CHANGELOG.md)"
  python3 "$PH" add "${O:h}" || echo "   (perf history: the tool stopped; the logs are all copied -- later: python3 $PH add ${O:h})"
else
  echo "== perf history: $PH not found (set SHEPHERD_REPO); later: python3 <repo>/vita/tools/perf_history.py add ${O:h}"
fi
echo
echo "DONE: logs in $O (the card is still mounted; nothing on it was changed)"
