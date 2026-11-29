/* Kit 14.3 vram (vita/notes/kit14-3-vram.md): a .shv clip's pictures held in PIECES instead of one block -- the pure part (no system call, no
 * memory of its own): the cut and the place of an access unit. The host (k8_boot.inc.c: k143_pieces_read, k8v_au) reads the file and takes the
 * memory; vita/shepherd/mac-check/test_k143_pieces.c checks this file on real clips (every access unit's bytes and size against the one-block
 * layout) and on synthetic ones (long clips, large access units: the cut always fits the table).
 *
 * The hardware decoder takes ONE access unit per call (pointer + size: k8_avc.h), so a clip's pictures need not be one block. They are cut
 * between access units, in file order, every access unit whole inside one piece; piece k holds the bytes [lo, hi) of the pictures (offsets
 * from the file's es_off), as the file has them.
 *
 * THE CUT (k143_pieces_cut). Greedy: a piece is closed when the next access unit would take it past `piece` bytes. So each piece can be short
 * of `piece` by up to one access unit and the count cannot be told from total / piece alone (a clip of 11 MiB with access units of 260 KiB
 * at 512 KiB a piece: total / piece says 22, the cut makes 43). The cut is therefore COUNTED: the piece size starts where the first 14.3 build
 * set it (K143_PIECE, at least the largest access unit, at least what total / (max - 1) asks: the same pieces as that build whenever that was
 * enough -- the scene clip's 13) and grows by K143_PIECE_STEP until the pieces counted fit the table. It always ends: a piece of `total`
 * bytes holds the whole clip. */
#ifndef SHEPHERD_K143_PIECES_H
#define SHEPHERD_K143_PIECES_H
#include "k8_shv.h"

#define K143_MAX_PIECES 24u            /* the host's table (and its VRAM block table's room: shepgl_vita.c) */
#define K143_PIECE (512u << 10)        /* the piece size to start from */
#define K143_PIECE_STEP (64u << 10)    /* how a piece grows when the counted cut does not fit the table */

typedef struct { unsigned char *p; unsigned lo, hi; } K143Piece;   /* p = the piece's memory (the host's), [lo, hi) of the pictures */

/* one greedy cut of the index at `piece` bytes: the number of pieces (out [0..n) filled when out is not NULL), max + 1 = more pieces than max
 * (out holds the first max), 0 = the access units are not in file order or reach past `total` (*why says it) */
static inline unsigned k143_pieces_cut_at (const unsigned *ix, unsigned frames, unsigned total, unsigned piece, K143Piece *out, unsigned max, const char **why)
{
	unsigned n = 0, lo = 0, at = 0;
	for (unsigned i = 0; i <= frames; i++) {
		unsigned off = i < frames ? ix [2 * i] : at, sz = i < frames ? ix [2 * i + 1] : 0;
		if (off != at || sz > total - at) {
			*why = "the clip's access units are not in file order";
			return 0;
		}
		if (i == frames || at + sz - lo > piece) {   /* the piece [lo, at) is complete */
			if (at > lo) {
				if (n == max)
					return max + 1;
				if (out) { out [n].p = 0; out [n].lo = lo; out [n].hi = at; }
				n++;
			}
			lo = at;
		}
		at += sz;
	}
	return n;
}

/* the cut of a checked clip (k8shv_check: header + index) whose pictures' first `total` bytes are held: 1..max pieces in out [] (p = NULL),
 * *piece_out = the piece size used; 0 = not this way (*why) */
static inline unsigned k143_pieces_cut (const K8ShvHeader *h, const unsigned *ix, unsigned total, K143Piece *out, unsigned max, unsigned *piece_out, const char **why)
{
	if (!h->frames || max < 2) { *why = "no access units / no table"; return 0; }
	unsigned piece = K143_PIECE;
	if (h->max_au > piece) piece = h->max_au;
	while ((total + piece - 1u) / piece + 1u > max) piece += K143_PIECE_STEP;   /* (the first 14.3 build's size: where the count starts) */
	for (;;) {
		unsigned n = k143_pieces_cut_at (ix, h->frames, total, piece, out, max, why);
		if (n <= max) {
			*piece_out = piece;
			return n;   /* (0: *why says why) */
		}
		piece += K143_PIECE_STEP;   /* (counted: more pieces than the table -- larger pieces; piece >= total cuts one) */
	}
}

/* access unit i of a clip held in pieces: its bytes inside the piece that holds it (*size its size), or *size = 0 and the header block (never,
 * for a cut made by k143_pieces_cut: every access unit is inside one piece) */
static inline const unsigned char *k143_pieces_au (const unsigned char *head, const K143Piece *pc, unsigned n, unsigned i, unsigned *size)
{
	const K8ShvHeader *h = (const K8ShvHeader *) head;
	const unsigned *ix = (const unsigned *) (head + h->index_off);
	unsigned off = ix [2 * i];
	*size = ix [2 * i + 1];
	for (unsigned k = 0; k < n; k++)
		if (off >= pc [k].lo && off < pc [k].hi)
			return pc [k].p + (off - pc [k].lo);
	*size = 0;
	return head;
}
#endif
