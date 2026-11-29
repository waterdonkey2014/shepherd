#!/bin/zsh
# SHEPHERD kit 14.4 cprep: the engine's native drawing prep (k144_cprep.c) as a Mac test library for the Mac engine (SHEPHERD_K144_LIB=<the dylib>).
# The Vita builds compile the same file into every GL eboot / engine module (build.sh). Strict float: no fast-math, no FMA contraction.
# usage: k144-cprep-mac.sh <out.dylib>
set -eu
HERE=${0:a:h}; OUT=${1:?out.dylib}
clang -O2 -fno-fast-math -ffp-contract=off -fno-strict-aliasing -Wall -Wextra -dynamiclib -o "$OUT" "$HERE/k144_cprep.c"
echo "built $OUT ($(stat -f %z "$OUT") bytes, sha256 $(shasum -a 256 "$OUT" | cut -c1-16))"
