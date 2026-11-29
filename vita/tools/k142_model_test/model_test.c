/* kit 14.2 pics: the layout model of vita/shepherd/k142_pics.c (model_xy: squares of min(wb, hb) blocks along the long side, Morton with y in the low bit
 * inside each) against vitaGL's own swizzle loop as disassembled from texture_swizzler.o SwizzleTexData128Bpp (the "masked increment": x walks the odd
 * bits, y the even bits below m*m, both carry into every bit at or above m*m), for every power-of-two shape 1..2048 blocks a side (Mac, clang).
 * It also checks shepgl_k142_compare / _expect against a buffer swizzled by that loop, and a negative control (one block moved). */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
/* the file under test, with the vitaGL / GXM / kernel symbols it uses stubbed (only the model functions run here) */
#define __wrap_sceGxmTransferCopy k142_unused_wrap_xfer
#define __wrap_vglSwapBuffers k142_unused_wrap_swap
#include "k142_stubs.h"
#include "../../shepherd/k142_pics.c"

/* vitaGL's loop (texture_swizzler.o 0x218-0x45a, the one-block-at-a-time branch 0x342-0x3a2): dst index of source block (x, y) */
static uint32_t spread(uint32_t v) { v &= 0xFFFF; v = (v ^ (v << 8)) & 0x00FF00FFu; v = (v ^ (v << 4)) & 0x0F0F0F0Fu; v = (v ^ (v << 2)) & 0x33333333u; v = (v ^ (v << 1)) & 0x55555555u; return v; }
static void vitagl_swizzle(uint8_t *dst, const uint8_t *src, uint32_t wb, uint32_t hb, uint32_t bb)
{
	uint32_t m = wb < hb ? wb : hb, hi = (uint32_t)-(int32_t)(m * m);
	uint32_t xmask = 0xAAAAAAAAu | hi, ymask = 0x55555555u | hi;
	uint32_t yv = spread(0) & 0x55555555u;
	for (uint32_t y = 0; y < hb; y++) {
		uint32_t xv = (spread(0) << 1) & 0xAAAAAAAAu;
		for (uint32_t x = 0; x < wb; x++) {
			memcpy(dst + (size_t)(xv + yv) * bb, src + ((size_t)y * wb + x) * bb, bb);
			xv = (xv - xmask) & xmask;   /* the masked increment */
		}
		yv = (yv - ymask) & ymask;
	}
}
int main(void)
{
	int fails = 0, shapes = 0;
	for (uint32_t lw = 0; lw <= 9; lw++) for (uint32_t lh = 0; lh <= 9; lh++) {   /* 1..512 blocks a side (4..2048 texels) */
		uint32_t wb = 1u << lw, hb = 1u << lh, n = wb * hb;
		for (uint32_t bb = 8; bb <= 16; bb += 8) {
			uint8_t *src = malloc((size_t)n * bb), *dst = calloc((size_t)n, bb);
			for (uint32_t i = 0; i < n * bb; i++) src[i] = (uint8_t)((i * 2654435761u) >> 11);
			vitagl_swizzle(dst, src, wb, hb, bb);
			/* model_xy against the loop, every block */
			int bad = 0;
			for (uint32_t i = 0; i < n; i++) { uint32_t x, y; model_xy(i, wb, hb, &x, &y); if (memcmp(dst + (size_t)i * bb, src + ((size_t)y * wb + x) * bb, bb)) bad++; }
			uint32_t c[4]; int cmp = shepgl_k142_compare(src, dst, wb, hb, bb, c);
			uint32_t e = shepgl_k142_expect(src, wb, hb, bb), hm = shepgl_k142_hash(dst, n * bb);
			int neg = -1;
			if (n >= 2) { uint8_t t[16]; memcpy(t, dst, bb); memcpy(dst, dst + bb, bb); memcpy(dst + bb, t, bb); uint32_t c2[4]; neg = shepgl_k142_compare(src, dst, wb, hb, bb, c2); if (shepgl_k142_hash(dst, n * bb) == e) neg = 0; }
			int ok = bad == 0 && cmp == 0 && e == hm && (n < 2 || neg == 2);
			shapes++; if (!ok) { fails++; printf("FAIL %ux%u blocks of %u B: model %d wrong, compare %d, expect %08x vs memory %08x, negative control %d\n", wb, hb, bb, bad, cmp, e, hm, neg); }
			free(src); free(dst);
		}
	}
	printf("%s: %d shapes (1..512 blocks a side, 8 and 16 B blocks): the model = vitaGL's swizzle loop block for block, expect = the memory's hash, compare = 0; negative control (two blocks swapped) found in every shape of 2+ blocks: %d failures\n",
	       fails ? "FAIL" : "PASS", shapes, fails);
	return fails != 0;
}
