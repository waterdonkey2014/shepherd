#!/bin/zsh
# kit 15 tools (vita/notes/kit15-tools.md): the Mac proof of the Vita sampling profiler (vita/shepherd/k15_sprof.inc.c) -- MEASURED-M.
# Builds the test host (k15t_host.c: the sampler source the eboots compile + a Mono embedding) against Microsoft's osx-arm64 Mono (the v6
# publish, libcoreclr.dylib = Mono 8.0.29) and the workload (K15T.cs), runs it with full cooperative suspend (MONO_THREADS_SUSPEND=coop, the
# Vita's only policy) in the interpreter (as the Vita's game code) and with the JIT (compiled frames), and checks the samples against the
# times the workload measured itself (check.py): SpinA / SpinB (managed) by self, SpinB's caller Middle by inclusive count, the native spin
# as "native running", the native wait as "native waiting", every share within the tolerance.
#   run.sh <out dir> [seconds] [tolerance, points]      env: K15T_PUB (the publish), K15T_SPROF (the sampler's settings; default hz=1000,seg=2)
# then (review) the FAIL END path: the workload ends through k15t_fail_now (no GC transition, a raw sleep: end_run_now from a runtime hook), in
# both modes; check.py fail-* wants the sampler's END lines, no WARN, the ask served by the sampled thread itself; and the "nt" runs (INFO).
set -euo pipefail
HERE=${0:a:h}; S=${HERE:h:h}/shepherd
OUT=${1:?out dir}; SECS=${2:-10}; TOL=${3:-3}
PUB=${K15T_PUB:-${SHEPHERD_WORK:-$HOME/shepherd-work}/v6/pubmono}; R=${SHEPHERD_RUNTIME:-${SHEPHERD_WORK:-$HOME/shepherd-work}/runtime}
export DOTNET_ROOT=$HOME/.dotnet PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
mkdir -p $OUT/bin $OUT/obj
osascript -e 'set volume output muted true' 2>/dev/null || true
cp $HERE/K15T.cs $HERE/K15T.csproj $OUT/obj/
dotnet build $OUT/obj/K15T.csproj -c Release -o $OUT/bin --nologo -v q > $OUT/dotnet-build.log 2>&1 || { tail -20 $OUT/dotnet-build.log; exit 1; }
clang -O1 -g -Wall -Wextra -Wno-unused-parameter -Wno-unused-function -I"$R/src/native/public" -I"$S" -o $OUT/k15t_host $HERE/k15t_host.c \
  -L"$PUB" -lcoreclr -Wl,-rpath,"$PUB" -Wl,-export_dynamic > $OUT/cc.log 2>&1 || { cat $OUT/cc.log; exit 1; }
rc=0
for mode in interp jit; do
  mkdir -p $OUT/$mode
  MONO_THREADS_SUSPEND=coop nice -n 10 $OUT/k15t_host $PUB $OUT/bin/K15T.dll $OUT/$mode $mode $SECS > $OUT/$mode/stdout.txt 2>&1 || { echo "$mode: host rc $?"; tail -5 $OUT/$mode/stdout.txt; rc=1; continue; }
  python3 -I $HERE/check.py $OUT/$mode $mode $TOL || rc=1
done
# (review) the FAIL END path from GC-unsafe code (the host's end_run_now from a runtime hook): the run must end with the sampler's END lines
for mode in interp jit; do
  mkdir -p $OUT/fail-$mode
  frc=0; MONO_THREADS_SUSPEND=coop nice -n 10 $OUT/k15t_host $PUB $OUT/bin/K15T.dll $OUT/fail-$mode $mode 4 fail > $OUT/fail-$mode/stdout.txt 2>&1 || frc=$?
  (( frc == 3 )) || { echo "fail-$mode: host rc $frc (want 3: the test's own exit)"; rc=1; }
  python3 -I $HERE/check.py $OUT/fail-$mode fail-$mode || rc=1
done
# (review) native C called WITHOUT a GC transition (kit 14.4 cprep's VitaWalk / VitaSort form): where its time lands -- INFO, never a gate
for mode in interp jit; do
  mkdir -p $OUT/nt-$mode
  MONO_THREADS_SUSPEND=coop nice -n 10 $OUT/k15t_host $PUB $OUT/bin/K15T.dll $OUT/nt-$mode $mode $SECS nt > $OUT/nt-$mode/stdout.txt 2>&1 || { echo "nt-$mode: host rc $?"; rc=1; continue; }
  python3 -I $HERE/check.py $OUT/nt-$mode nt-$mode $TOL || true
done
osascript -e 'set volume output muted true' 2>/dev/null || true
exit $rc
