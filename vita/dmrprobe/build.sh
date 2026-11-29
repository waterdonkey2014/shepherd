#!/bin/zsh
# Builds the "Shepherd DMR Probe" VPK (SHPP00008). usage: ./build.sh   outputs: out/shepherd_dmrprobe.vpk (+ out/build.txt)
# Needs ~/vitasdk, cmake, ninja; the build dir is DMRPROBE_WORK (default ${SHEPHERD_WORK:-$HOME/shepherd-work}/dmrprobe). No downloads; the DMR plugin is
# never fetched, built or put in the VPK (no licence: the owner installs it himself).
set -euo pipefail
HERE="${0:a:h}"; cd "$HERE"; REPO="${HERE:h:h}"
export VITASDK="${VITASDK:-$HOME/vitasdk}" PATH="$HOME/vitasdk/bin:$PATH"
W=${DMRPROBE_WORK:-${SHEPHERD_WORK:-$HOME/shepherd-work}/dmrprobe}; BUILD="$W/build-vita"; mkdir -p "$BUILD" out sce_sys
export TMPDIR=${TMPDIR:-$W/tmp}; mkdir -p "$TMPDIR"
STAMP="$(date -u +%Y%m%d-%H%M%S)-$(cd "$REPO" && git rev-parse --short HEAD)"
# the LiveArea icon: 128x128 8-bit indexed PNG made here (the installer takes only 8-bit palette PNGs: playbook)
[[ -f sce_sys/icon0.png ]] || python3 - <<'PY'
import struct, zlib
W = H = 128
pal = bytes([20, 24, 30,  90, 170, 230,  235, 235, 225,  230, 150, 40])
rows = b''
for y in range(H):
    row = bytearray([0])
    for x in range(W):
        # a memory chip: a body with pins, a bar "growing" inside
        body = 28 <= x <= 100 and 34 <= y <= 94
        pin = ((20 <= x < 28) or (100 < x <= 108)) and (y - 38) % 10 < 5 and 38 <= y <= 90
        bar = 40 <= x <= 40 + (y - 46) and 46 <= y <= 82 and x <= 88
        row.append(3 if bar and body else (1 if body else (2 if pin else 0)))
    rows += bytes(row)
def chunk(t, d): return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', W, H, 8, 3, 0, 0, 0)) + chunk(b'PLTE', pal) + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b'')
open('sce_sys/icon0.png', 'wb').write(png)
PY
cmake -S "$HERE" -B "$BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDMRPROBE_BUILD="$STAMP" >/dev/null
cmake --build "$BUILD"
cp "$BUILD/shepherd_dmrprobe.vpk" out/
arm-vita-eabi-nm -u "$BUILD/shepherd_dmrprobe" | grep -v "^ *w " | sed 's/^ *U //' > out/undefined.txt || true
unzip -l out/shepherd_dmrprobe.vpk | tee out/vpk-contents.txt
{ echo "build $STAMP"; shasum -a 256 out/shepherd_dmrprobe.vpk; arm-vita-eabi-size "$BUILD/shepherd_dmrprobe"; } | tee out/build.txt
