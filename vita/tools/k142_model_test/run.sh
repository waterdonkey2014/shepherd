#!/bin/zsh
# kit 14.2 pics: on the Mac (clang; nothing of the Vita runs), with vita/shepherd/k142_pics.c compiled against stand-ins:
# (1) the layout model against vitaGL's own swizzle loop (as disassembled from texture_swizzler.o);
# (2) the self-test's probe 3 (sceClibMspace across two threads) on a sound allocator (must PASS) and a broken one (must be a FINDING through both checks);
# (3) kit 14.3: the transfer wrapper against a transfer unit with the device's alignment rule (xferalign_test.c: OFF refused where the rule is broken,
#     every ON arm -- an aligned GPU block, pool blocks 8 past 16, no GPU memory (the CPU), the pool order (RAM / VRAM / CDLG when PHYCONT has no room),
#     the unit refusing the staging block too (the CPU fall-through), PHYCONT's memory read as CPU-cached (skipped), vitaGL's collector idle (waited
#     for before the staging's vglAlloc) and busy (the CPU), =cpu -- 0 refusals returned and the exact destination; a refused staged copy the CPU
#     cannot write comes back refused; the 'vgl xfer' line's worst case fits the host's buffer).
# usage: run.sh [out dir]   (default: $TMPDIR)
set -eu
H=${0:a:h}; O=${1:-${TMPDIR:-/tmp}}
clang -std=gnu11 -O2 -I"$H/inc" -Wno-unused-parameter -Wno-unused-function -o "$O/k142_model_test" "$H/model_test.c"
"$O/k142_model_test"
clang -std=gnu11 -O2 -I"$H/inc" -Wno-unused-parameter -Wno-unused-function -pthread -o "$O/k142_probe3_test" "$H/probe3_test.c"
"$O/k142_probe3_test"
clang -std=gnu11 -O2 -I"$H/inc" -Wno-unused-parameter -Wno-unused-function -o "$O/k143_xferalign_test" "$H/xferalign_test.c"
"$O/k143_xferalign_test"
