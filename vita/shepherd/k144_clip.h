/* SHEPHERD-VITA kit 14.4, track clip (vita/notes/kit14-4-clip.md): the engine's video player after a long frame.
 * Pure C, no libc, no Sce calls (the Mac test: mac-check/test_k144_clip.c). Game-neutral: nothing here knows a clip or a game.
 *
 * THE PACE. The hardware decoder gave no more pictures in the middle of a clip on six device runs (kits 10-14.3), each time in ONE call
 * that had to bring the clip forward over a long frame: 9 to 40 pictures asked for at once, 8 to 26 of them came out, then none for
 * K8_AVC_MAX_DELAY access units. One access unit per call (the clip's own rate) never showed it, on any run, and neither did the launcher's
 * player, which waits for the display between two pictures (60 a second at most). So the player never hands the decoder a long run of
 * access units back to back: a call may bring at most `burst` pictures at once, and over the clip's time at most `rate` pictures a second
 * -- a count of pictures that fills as the CLIP'S CLOCK moves (the frame the engine asks for: `rate` / the clip's own rate per clip frame)
 * and holds at most `burst`. After a long frame the clip's picture is behind its clock and catches up at that rate (twice the clip's by
 * default), then follows the clock again -- while the clock moves FEWER than `burst` pictures a call (engine frames under 100 ms at the
 * defaults): at `burst` or more a call can never bring more than the clock moved, so a clip that is behind stays that far behind (or falls
 * further), and its last pictures are not shown before it ends. The count reads no other clock: with the same frames asked for it gives the
 * same answers (a run on the frame clock is repeatable). THE IDENTITY (the row on = the row off, picture for picture) holds under two
 * conditions, both checked by the Mac test (review, finding 5): (1) the clip's first call asks for picture 0 -- a first call that asks for
 * picture k > 0 brings ONE picture (the start's run, the decoder's delay + one access unit) and the clip starts k behind; (2) the clip is
 * never behind and no call's clock moves more than `burst` pictures -- then no call is held back. rate 0 = no pace (every call may bring
 * what it asks for). */
#ifndef SHEPHERD_K144_CLIP_H
#define SHEPHERD_K144_CLIP_H

#define K144C_RATE_DEFAULT 60u       /* pictures a second of the clip's clock while the clip is behind it (the launcher's player: one per display frame) */
#define K144C_BURST_DEFAULT 3u       /* pictures one call may bring at once */
#define K144C_RESTARTS_DEFAULT 2u    /* decoder restarts per clip before the clip holds its picture */
#define K144C_SAME (-200)            /* the answer "no new picture in this call: the engine keeps the one it shows and asks again" */

typedef struct K144cPace {
	int have, last_frame;            /* the clip frame asked for at the last take */
	unsigned long long milli;        /* pictures available now, in thousandths */
	unsigned per_frame, burst;       /* thousandths of a picture gained per clip frame of clock (0 = no pace) */
} K144cPace;

/* rate: pictures a second; fps_num / fps_den: the clip's own rate */
static inline void k144c_pace_init (K144cPace *p, unsigned rate, unsigned burst, unsigned fps_num, unsigned fps_den)
{
	unsigned long long per = fps_num ? 1000ull * rate * (fps_den ? fps_den : 1u) / fps_num : 0u;
	p->per_frame = !rate || !fps_num ? 0u : per < 1u ? 1u : per > 1000000u ? 1000000u : (unsigned) per;   /* (a clip without a rate: no pace) */
	p->burst = burst ? burst : 1u;
	p->milli = 1000u;   /* a clip (and a decoder made new) starts with ONE picture: its first call feeds the decoder's delay + one access unit back to
	                     * back, the run every device start has taken (5); the count then fills as the clip's clock moves */
	p->have = 0; p->last_frame = 0;
}
/* the engine asks for clip frame `frame`, `need` pictures ahead of the decoder: how many of them this call may bring (0 .. need); spent */
static inline unsigned k144c_pace_take (K144cPace *p, int frame, unsigned need)
{
	if (!p->per_frame) return need;
	unsigned long long cap = (unsigned long long) p->burst * 1000u, adv = p->have && frame > p->last_frame ? (unsigned long long) (frame - p->last_frame) : 0u;
	p->have = 1; p->last_frame = frame;
	if (adv > 100000u) adv = 100000u;   /* (no overflow below) */
	unsigned long long m = p->milli + adv * p->per_frame;
	if (m > cap) m = cap;
	unsigned can = (unsigned) (m / 1000u), take = need < can ? need : can;
	p->milli = m - (unsigned long long) take * 1000u;
	return take;
}

/* an unsigned decimal at *s (advanced past it); 0 = none there */
static inline int k144c_num (const char **s, unsigned *out)
{
	const char *p = *s;
	unsigned v = 0, n = 0;
	while (*p >= '0' && *p <= '9' && n < 9) { v = v * 10u + (unsigned) (*p - '0'); p++; n++; }
	if (!n) return 0;
	*out = v; *s = p;
	return 1;
}
/* THE TEST HITCH (a test switch, never a default): "<clip frame>:<ms>[:skip]" -- when the clip first reaches that frame the player waits
 * <ms> before it decodes (a long frame made to order, at the same place on every start); ":skip" also moves the clip's clock on by the
 * frames that time holds (for a run on the frame clock, where waiting moves no clock). 1 = parsed */
static inline int k144c_hitch_parse (const char *v, unsigned *frame, unsigned *ms, int *skip)
{
	if (!v || !*v) return 0;
	const char *s = v;
	unsigned f = 0, m = 0;
	if (!k144c_num (&s, &f) || *s != ':') return 0;
	s++;
	if (!k144c_num (&s, &m) || !m || m > 10000u) return 0;
	int sk = 0;
	if (*s == ':') {
		if (s [1] != 's' || s [2] != 'k' || s [3] != 'i' || s [4] != 'p' || s [5]) return 0;
		sk = 1;
	} else if (*s) return 0;
	*frame = f; *ms = m; *skip = sk;
	return 1;
}
#endif
