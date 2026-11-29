/* Kit 14.3 vram, review fix (vita/notes/kit14-3-vram.md): the clip's pictures held in PIECES (vita/shepherd/k143_pieces.h, used by
 * k8_boot.inc.c's k143_pieces_read / k8v_au) -- checked without threads, without a GPU, without a pool model:
 *  - every clip given on the command line (owner-local .shv files made by vita/tools/splash_pack.py; never in git): the cut the host makes
 *    (the same bytes of the file the host holds: header + index + pictures, the sound after them left out, as shepherd_vita_video_open
 *    reckons it), the pieces filled from the file as the host reads them (piece k = the file's bytes es_off + [lo, hi)), and then EVERY
 *    access unit fetched both ways -- the one block (k8shv_au) and the pieces (k143_pieces_au) -- must have the same size and the same bytes,
 *    lie whole inside its piece, and the two feeds (sizes + bytes in order) must hash the same; the pieces must fit the table, follow each
 *    other with no gap from 0 to the end of the pictures, and none be larger than the piece size used.
 *  - synthetic clips (no file needed): long clips and large access units -- the cut always fits the table (a size from total / piece
 *    alone did not: the first 14.3 build's rule is reported beside the counted one, and one case must show it failing), a clip whose index is
 *    out of file order is refused with that reason, a one-picture clip is one piece.
 * Build + run (exit 0 = PASS):
 *   cc -O2 -Wall -Wextra -I vita/shepherd -o $TMPDIR/test_k143_pieces vita/shepherd/mac-check/test_k143_pieces.c && $TMPDIR/test_k143_pieces [clip.shv ...] */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "k143_pieces.h"

static int fails, checks;
#define CHECK(c, ...) do { checks++; if (!(c)) { fails++; printf ("FAIL %s:%d: ", __FILE__, __LINE__); printf (__VA_ARGS__); printf ("\n"); } } while (0)

static unsigned long long feed_fnv (unsigned long long h, const unsigned char *p, unsigned n)
{
	for (int k = 0; k < 4; k++) { h ^= (n >> (8 * k)) & 0xFFu; h *= 1099511628211ull; }
	for (unsigned i = 0; i < n; i++) { h ^= p [i]; h *= 1099511628211ull; }
	return h;
}

/* the bytes of the file the host holds (shepherd_vita_video_open's `need`: header + index + pictures, the sound after them left out) */
static unsigned host_need (const K8ShvHeader *h, unsigned len)
{
	unsigned need = len;
	if (h->magic == K8SHV_MAGIC && h->header_size == K8SHV_HEADER_SIZE && h->audio_bytes && h->frames <= 100000 && h->index_off <= len && h->es_off <= len
	    && h->es_bytes <= len - h->es_off) {
		unsigned ix_end = h->index_off + h->frames * 8u, es_end = h->es_off + h->es_bytes, end = ix_end > es_end ? ix_end : es_end;
		if (ix_end >= h->index_off && ix_end <= len && end <= h->audio_off && end > K8SHV_HEADER_SIZE)
			need = end;
	}
	return need;
}

/* the first 14.3 build's piece count: its size rule (total / piece only), then the same greedy cut, counted with no table limit */
static unsigned first_build_count (const K8ShvHeader *h, const unsigned *ix, unsigned total, unsigned *piece_out)
{
	unsigned piece = K143_PIECE;
	if (h->max_au > piece) piece = h->max_au;
	while ((total + piece - 1u) / piece + 1u > K143_MAX_PIECES) piece += 64u << 10;
	const char *why = 0;
	*piece_out = piece;
	return k143_pieces_cut_at (ix, h->frames, total, piece, NULL, 0xFFFFFFFFu - 1u, &why);
}

/* one clip in memory (buf, len): the host's cut + the pieces + every access unit both ways. Returns the number of pieces (0 = refused). */
static unsigned check_clip (const char *name, const unsigned char *buf, unsigned len, int expect_ok)
{
	const char *bad = k8shv_check (buf, len);
	CHECK (!bad, "%s: k8shv_check refused it (%s)", name, bad ? bad : "");
	if (bad) return 0;
	const K8ShvHeader *h = (const K8ShvHeader *) buf;
	unsigned need = host_need (h, len), total = need - h->es_off;
	unsigned char *head = malloc (h->es_off);   /* the header + index block (k143_pieces_read: the file's first es_off bytes) */
	memcpy (head, buf, h->es_off);
	const unsigned *ix = (const unsigned *) (head + h->index_off);
	K143Piece pc [K143_MAX_PIECES];
	memset (pc, 0, sizeof pc);
	unsigned piece = 0, fpiece = 0;
	const char *why = 0;
	unsigned n = k143_pieces_cut ((const K8ShvHeader *) head, ix, total, pc, K143_MAX_PIECES, &piece, &why);
	unsigned nfirst = first_build_count (h, ix, total, &fpiece);
	if (!expect_ok) {
		CHECK (n == 0 && why && strstr (why, "file order"), "%s: an index out of file order was not refused with that reason (%u pieces, %s)", name, n, why ? why : "-");
		printf ("%-28s refused as expected: %s\n", name, why ? why : "?");
		free (head);
		return 0;
	}
	CHECK (n >= 1 && n <= K143_MAX_PIECES, "%s: %u pieces (the table holds %u): %s", name, n, K143_MAX_PIECES, why ? why : "");
	if (!n || n > K143_MAX_PIECES) { free (head); return 0; }
	unsigned sum = 0, largest = 0, smallest = 0xFFFFFFFFu;
	for (unsigned i = 0; i < h->frames; i++) sum += ix [2 * i + 1];
	for (unsigned k = 0; k < n; k++) {
		unsigned sz = pc [k].hi - pc [k].lo;
		CHECK (pc [k].hi > pc [k].lo, "%s: piece %u is empty", name, k);
		CHECK (pc [k].lo == (k ? pc [k - 1].hi : 0u), "%s: piece %u starts at %u, not where piece %u ended", name, k, pc [k].lo, k ? k - 1 : 0);
		CHECK (sz <= piece, "%s: piece %u is %u bytes, over the piece size %u", name, k, sz, piece);
		if (sz > largest) largest = sz;
		if (sz < smallest) smallest = sz;
		pc [k].p = malloc (sz);   /* (the host: shepgl_vram_alloc (hi - lo, 256), then sceIoRead of the file at es_off + lo) */
		memcpy (pc [k].p, buf + h->es_off + pc [k].lo, sz);
	}
	CHECK (pc [n - 1].hi == sum, "%s: the pieces end at %u, the pictures at %u", name, pc [n - 1].hi, sum);
	unsigned long long f1 = 14695981039346656037ull, f2 = f1;
	unsigned bad_au = 0;
	for (unsigned i = 0; i < h->frames; i++) {
		unsigned s1 = 0, s2 = 0;
		const unsigned char *a1 = k8shv_au (buf, i, &s1);
		const unsigned char *a2 = k143_pieces_au (head, pc, n, i, &s2);
		int inside = 0;
		for (unsigned k = 0; k < n; k++)
			if (a2 >= pc [k].p && a2 < pc [k].p + (pc [k].hi - pc [k].lo)) inside = (unsigned) (a2 - pc [k].p) + s2 <= pc [k].hi - pc [k].lo;
		if (s1 != s2 || !s2 || !inside || memcmp (a1, a2, s1)) {
			if (bad_au++ < 5) CHECK (0, "%s: access unit %u: one block %u bytes, pieces %u bytes, %s", name, i, s1, s2, !inside ? "not whole inside a piece" : "the bytes differ");
		} else checks++;
		f1 = feed_fnv (f1, a1, s1);
		f2 = feed_fnv (f2, a2, s2);
	}
	CHECK (f1 == f2, "%s: the feeds hash differently (%016llx / %016llx)", name, f1, f2);
	printf ("%-28s %6u frames, pictures %7u KiB (held %u of the file's %u B), largest access unit %4u KiB: %2u pieces of <= %4u KiB (largest %4u KiB, smallest %4u KiB) "
	        "| first 14.3 build's rule: %u KiB -> %u pieces%s | every access unit equal both ways: %s, feed FNV-1a 64 %016llx\n",
	        name, h->frames, total / 1024u, need, len, h->max_au / 1024u, n, piece / 1024u, largest / 1024u, smallest / 1024u, fpiece / 1024u, nfirst,
	        nfirst > K143_MAX_PIECES ? " = MORE THAN THE TABLE (refused there as 'not in file order')" : "", bad_au ? "NO" : "yes", f1);
	for (unsigned k = 0; k < n; k++) free (pc [k].p);
	free (head);
	return nfirst > K143_MAX_PIECES ? 1000u + n : n;   /* (1000+: the first build's rule failed this clip) */
}

/* a synthetic clip: `frames` access units of sizes sz(i) (random bytes, a start code first), no sound */
static unsigned long long g_rng = 0x2545F4914F6CDD1Dull;
static unsigned rnd (void) { g_rng ^= g_rng << 13; g_rng ^= g_rng >> 7; g_rng ^= g_rng << 17; return (unsigned) g_rng; }
static unsigned char *synthetic (unsigned frames, unsigned (*sz) (unsigned i), int swap, unsigned *len)
{
	unsigned es = 0, mx = 0, *szs = malloc (frames * sizeof *szs);   /* (the sizes drawn once: sz () may be random) */
	for (unsigned i = 0; i < frames; i++) { unsigned s = szs [i] = sz (i); es += s; if (s > mx) mx = s; }
	unsigned index_off = K8SHV_HEADER_SIZE, es_off = index_off + 8 * frames, n = es_off + es;
	unsigned char *b = calloc (1, n);
	K8ShvHeader *h = (K8ShvHeader *) b;
	h->magic = K8SHV_MAGIC; h->version = K8SHV_VERSION; h->header_size = K8SHV_HEADER_SIZE;
	h->width = 960; h->height = 544; h->rate_num = 30; h->rate_den = 1; h->frames = frames;
	h->index_off = index_off; h->es_off = es_off; h->es_bytes = es; h->max_au = mx;
	h->src_frames = frames; h->src_rate_num = 30; h->src_rate_den = 1; h->flags = K8SHV_F_NO_BFRAMES;
	h->content_w = 960; h->content_h = 540; h->content_x = 0; h->content_y = 2;
	strcpy (h->clip, "synthetic");
	unsigned *ix = (unsigned *) (b + index_off), at = 0;
	for (unsigned i = 0; i < frames; i++) {
		unsigned s = szs [i];
		ix [2 * i] = at; ix [2 * i + 1] = s;
		unsigned char *a = b + es_off + at;
		for (unsigned j = 0; j < s; j++) a [j] = (unsigned char) rnd ();
		a [0] = a [1] = a [2] = 0; a [3] = 1;
		at += s;
	}
	if (swap && frames > 3) {   /* two index entries swapped: out of file order */
		unsigned t0 = ix [2], t1 = ix [3]; ix [2] = ix [4]; ix [3] = ix [5]; ix [4] = t0; ix [5] = t1;
	}
	free (szs);
	h->index_fnv = k8shv_fnv32 (ix, frames * 8);
	h->checksum = k8shv_fnv32 (h, (unsigned) ((char *) &h->checksum - (char *) h));
	*len = n;
	return b;
}
static unsigned sz_gop (unsigned i) { return i % 30 == 0 ? (180u << 10) + rnd () % (40u << 10) : (8u << 10) + rnd () % (16u << 10); }   /* ~16 MiB at 700: I-frames ~200 KiB, the rest ~16 KiB */
static unsigned sz_260 (unsigned i) { (void) i; return 260u << 10; }                                                               /* access units of 260 KiB */
static unsigned sz_long (unsigned i) { return i % 60 == 0 ? (120u << 10) : (12u << 10) + rnd () % (8u << 10); }                   /* a long clip: ~40 MiB at 2,600 */
static unsigned sz_big (unsigned i) { return i % 10 == 0 ? (700u << 10) : (300u << 10) + rnd () % (100u << 10); }                 /* access units over 512 KiB */
static unsigned sz_one (unsigned i) { (void) i; return 50000u; }

int main (int argc, char **argv)
{
	for (int a = 1; a < argc; a++) {
		FILE *f = fopen (argv [a], "rb");
		if (!f) { printf ("cannot open %s\n", argv [a]); return 2; }
		fseek (f, 0, SEEK_END); unsigned len = (unsigned) ftell (f); fseek (f, 0, SEEK_SET);
		unsigned char *b = malloc (len);
		if (fread (b, 1, len, f) != len) { printf ("short read %s\n", argv [a]); return 2; }
		fclose (f);
		const char *base = strrchr (argv [a], '/');
		unsigned n = check_clip (base ? base + 1 : argv [a], b, len, 1);
		CHECK (n && n < 1000, "%s: the first 14.3 build's rule would have failed this owner clip", argv [a]);
		free (b);
	}
	struct { const char *name; unsigned frames; unsigned (*sz) (unsigned); int swap, ok, first_fails; } syn [] = {
		{ "synthetic-16MiB-gop", 700, sz_gop, 0, 1, -1 },
		{ "synthetic-11MiB-260KiB-units", 43, sz_260, 0, 1, 1 },   /* the first build's rule: 22 + 1 estimated, 43 cut -> refused */
		{ "synthetic-40MiB-long", 2600, sz_long, 0, 1, -1 },
		{ "synthetic-units-over-512KiB", 200, sz_big, 0, 1, -1 },
		{ "synthetic-one-picture", 1, sz_one, 0, 1, 0 },
		{ "synthetic-out-of-order", 100, sz_one, 1, 0, -1 },
	};
	for (unsigned s = 0; s < sizeof syn / sizeof syn [0]; s++) {
		unsigned len;
		unsigned char *b = synthetic (syn [s].frames, syn [s].sz, syn [s].swap, &len);
		unsigned n = check_clip (syn [s].name, b, len, syn [s].ok);
		if (syn [s].first_fails == 1) CHECK (n >= 1000, "%s: meant to show the first build's rule failing, it did not (%u)", syn [s].name, n);
		if (syn [s].first_fails == 0) CHECK (n && n < 1000, "%s: the first build's rule should hold here (%u)", syn [s].name, n);
		free (b);
	}
	printf ("%s: %d checks, %d failed\n", fails ? "FAIL" : "PASS", checks, fails);
	return fails ? 1 : 0;
}
