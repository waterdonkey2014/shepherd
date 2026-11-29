/* Kit 14.4 clip (vita/notes/kit14-4-clip.md): the pace of the engine's video player after a long frame (vita/shepherd/k144_clip.h, used by
 * k8_boot.inc.c's shepherd_vita_video_decode) and the test hitch's parser -- checked without a decoder, a clock or a thread:
 *  - the count: a clip starts with one picture; it fills as the clip's clock moves (rate / the clip's rate per clip frame) and never holds
 *    more than `burst`; rate 0 = no pace; the same frames asked for give the same answers (no other clock is read);
 *  - THE PROPERTY the row rests on, over simulated runs (a clip at 30 pictures a second, engine frames of 5 to 100 ms, long frames of 0.3 to
 *    3 s anywhere): no call ever brings more than `burst` pictures, and no stretch of the clip's time more than burst + rate x time;
 *  - THE IDENTITY: while the engine asks for at most `burst` new pictures a call (frames of 100 ms or less at the defaults) and the picture
 *    is not behind, NO call is held back -- the row on brings exactly the pictures the row off brings;
 *  - ITS TWO CONDITIONS (review, finding 5), checked as the header states them: a first call that asks for picture k > 0 brings ONE picture
 *    (the clip starts k behind), and a clip that is behind catches up only while the clock moves fewer than `burst` pictures a call -- at
 *    exactly `burst` a call (100 ms frames) the lag stays what it was, never shrinking, never growing; over it the lag grows;
 *  - what a long frame costs: the picture is back on the clock within about H x 30 / (rate - 30) seconds (engine frames of 33 ms or less;
 *    with longer frames the count runs into its cap between two calls and the way back is longer: 4.5 s after a 3 s frame at 50 ms frames);
 *  - the parser takes "<frame>:<ms>" and "<frame>:<ms>:skip" and nothing else.
 * Build + run (exit 0 = PASS):
 *   cc -O2 -Wall -Wextra -I vita/shepherd -o $TMPDIR/test_k144_clip vita/shepherd/mac-check/test_k144_clip.c && $TMPDIR/test_k144_clip */
#include <stdio.h>
#include <string.h>
#include "k144_clip.h"

static int fails, checks;
#define CHECK(c, ...) do { checks++; if (!(c)) { fails++; printf ("FAIL %s:%d: ", __FILE__, __LINE__); printf (__VA_ARGS__); printf ("\n"); } } while (0)

/* one simulated clip (30 pictures a second, its clock the real time): engine frames of frame_us, one long frame of hitch_us before call
 * number hitch_at (0 = none); returns the time (us) the picture needed to be back on the clock after the long frame (0 = never behind), and
 * checks the property on the way. identity: no call may be held back (steady frames) */
static unsigned long long run (unsigned rate, unsigned burst, unsigned frame_us, unsigned hitch_at, unsigned hitch_us, unsigned clip_frames, int identity)
{
	K144cPace p;
	unsigned long long now = 0, back = 0, hitch_end = 0;
	k144c_pace_init (&p, rate, burst, 30, 1);
	int last = -1;                    /* the picture the decoder is at */
	static int at [200000];           /* the clip frame (the clock) at which each picture was brought */
	unsigned n_at = 0, call = 0, held = 0;
	while (last + 1 < (int) clip_frames && call < 100000u) {
		call++;
		if (hitch_at && call == hitch_at) { now += hitch_us; hitch_end = now; }
		int want = (int) (now * 30u / 1000000u);
		if (want >= (int) clip_frames) want = (int) clip_frames - 1;
		if (want > last) {
			unsigned need = (unsigned) (want - last), allow = k144c_pace_take (&p, want, need);
			CHECK (allow <= need, "allow %u > need %u", allow, need);
			CHECK (rate == 0 || allow <= burst, "a call brought %u pictures, more than burst %u (rate %u, frame %u us)", allow, burst, rate, frame_us);
			for (unsigned k = 0; k < allow && n_at < 200000u; k++) at [n_at++] = want;
			last += (int) allow;
			if (allow < need) held++;
			if (hitch_end && !back && last == want) back = now - hitch_end + 1u;
		} else if (hitch_end && !back && last == want)
			back = now - hitch_end + 1u;
		now += frame_us;
	}
	if (rate) {   /* any stretch of the clip's time: at most burst + rate x time pictures (every pair of brought pictures up to 4 s of clock apart) */
		for (unsigned i = 0; i < n_at; i++)
			for (unsigned j = i; j < n_at && at [j] - at [i] <= 120; j++) {
				unsigned long long max = burst + (unsigned long long) (at [j] - at [i]) * rate / 30u + 1u;
				if (j - i + 1u > max) { CHECK (0, "%u pictures in %d clip frames, more than burst %u + rate %u x time (frame %u us)", j - i + 1u, at [j] - at [i], burst, rate, frame_us); i = n_at; break; }
			}
	}
	if (identity)
		CHECK (held == 0, "frames of %u us with rate %u burst %u: %u call(s) were held back (expected none: the row on = the row off)", frame_us, rate, burst, held);
	return back;
}

/* the identity's limits (finding 5): a clip (30 a second, defaults) whose clock starts at t0_us -- its first call asks for picture
 * t0_us x 30 / 1e6 -- with engine frames of frame_us and one long frame of hitch_us before call hitch_at (0 = none), up to the call at
 * which the clock reaches the clip's last picture (the engine closes the clip at its end). The lag = the clock's picture - the picture
 * brought. Returns the lag at that last call; *first = the lag after the first call, *after = the lag right after the long frame's call,
 * *max_lag = the largest lag after the long frame (or after the first call), *min_lag = the smallest lag from there -- both before the last
 * call (the clock stops at the clip's end, so that call may take up to `burst` pictures while the clock moved one or none) */
static int lagrun (unsigned frame_us, unsigned long long t0_us, unsigned hitch_at, unsigned hitch_us, int clip_frames, int *first, int *after, int *max_lag, int *min_lag)
{
	K144cPace p;
	k144c_pace_init (&p, K144C_RATE_DEFAULT, K144C_BURST_DEFAULT, 30, 1);
	unsigned long long now = t0_us;
	int last = -1, lag = 0, track = 0;
	unsigned call = 0;
	*first = *after = -1; *max_lag = -1; *min_lag = 1 << 30;
	while (call < 100000u) {
		call++;
		if (hitch_at && call == hitch_at) now += hitch_us;
		int want = (int) (now * 30u / 1000000u);
		if (want >= clip_frames) want = clip_frames - 1;
		if (want > last)
			last += (int) k144c_pace_take (&p, want, (unsigned) (want - last));
		lag = want - last;
		if (call == 1) { *first = lag; track = !hitch_at; }
		if (hitch_at && call == hitch_at) { *after = lag; track = 1; }
		if (track && want < clip_frames - 1) {   /* (not the last call: there the clock stops at the clip's end and moves less than a frame's worth) */
			if (lag > *max_lag) *max_lag = lag;
			if (lag < *min_lag) *min_lag = lag;
		}
		if (want == clip_frames - 1)
			break;
		now += frame_us;
	}
	return lag;
}

int main (void)
{
	K144cPace p;
	k144c_pace_init (&p, 60, 3, 30, 1);
	CHECK (p.per_frame == 2000, "60 a second on a 30 a second clip: two pictures per clip frame (%u)", p.per_frame);
	CHECK (k144c_pace_take (&p, 0, 5) == 1, "a clip starts with one picture");
	CHECK (k144c_pace_take (&p, 0, 5) == 0, "then none until the clip's clock moves");
	CHECK (k144c_pace_take (&p, 1, 5) == 2, "one clip frame on: two");
	CHECK (k144c_pace_take (&p, 400, 50) == 3, "a long jump fills the count to burst (3), no more");
	CHECK (k144c_pace_take (&p, 401, 1) == 1, "one asked, one taken");
	CHECK (k144c_pace_take (&p, 401, 9) == 1, "... and the clip frame had brought two: one left");
	CHECK (k144c_pace_take (&p, 300, 9) == 0 && k144c_pace_take (&p, 301, 9) == 2, "a clock that went back gains nothing, then counts from there");
	k144c_pace_init (&p, 0, 3, 30, 1);
	CHECK (k144c_pace_take (&p, 0, 42) == 42 && k144c_pace_take (&p, 0, 42) == 42, "rate 0 = no pace");
	k144c_pace_init (&p, 60, 0, 30, 1);
	CHECK (p.burst == 1, "burst 0 is taken as 1");
	k144c_pace_init (&p, 1000, 64, 30000, 1001);
	CHECK (p.per_frame == 33366, "1000 a second on a 29.97 clip (%u)", p.per_frame);
	CHECK (k144c_pace_take (&p, 0, 1) == 1 && k144c_pace_take (&p, 0x7FFFFFFF, 1000) == 64, "a huge clock step does not overflow (64 = burst)");
	k144c_pace_init (&p, 60, 3, 0, 0);
	CHECK (p.per_frame == 0 && k144c_pace_take (&p, 0, 7) == 7, "a clip without a rate: no pace");
	{   /* the same frames asked for give the same answers */
		K144cPace a, b; unsigned same = 1;
		k144c_pace_init (&a, 60, 3, 30, 1); k144c_pace_init (&b, 60, 3, 30, 1);
		static const int fr [] = { 0, 0, 1, 1, 2, 40, 41, 41, 42, 44, 47, 47, 48, 90, 91 };
		int la = -1, lb = -1;
		for (unsigned k = 0; k < sizeof fr / sizeof fr [0]; k++) {
			if (fr [k] > la) la += (int) k144c_pace_take (&a, fr [k], (unsigned) (fr [k] - la));
			if (fr [k] > lb) lb += (int) k144c_pace_take (&b, fr [k], (unsigned) (fr [k] - lb));
			same &= la == lb;
		}
		CHECK (same && la == lb, "two runs over the same frames differ");
	}

	/* steady frames: nothing is ever held back for frames up to 100 ms at the defaults (THE IDENTITY) */
	static const unsigned frames_us [] = { 5000, 9500, 10000, 14000, 16667, 19000, 20000, 33333, 37000, 50000, 66667, 77000, 80000, 100000 };
	for (unsigned k = 0; k < sizeof frames_us / sizeof frames_us [0]; k++)
		run (K144C_RATE_DEFAULT, K144C_BURST_DEFAULT, frames_us [k], 0, 0, 390, 1);
	/* THE IDENTITY'S TWO CONDITIONS (finding 5). (1) a first call that asks for picture k > 0 brings one picture: the clip starts k behind */
	{
		static const unsigned long long t0s [] = { 33334u, 66667u };   /* (first calls asking for picture 1, 2) */
		for (unsigned t = 0; t < 2; t++) {
			int first, after, mx, mn, end;
			/* engine frames well under 100 ms: the lag goes, the clip ends on its clock */
			static const unsigned fast [] = { 5000, 16667, 33333, 50000, 66667, 77000, 80000 };
			for (unsigned k = 0; k < sizeof fast / sizeof fast [0]; k++) {
				end = lagrun (fast [k], t0s [t], 0, 0, 390, &first, &after, &mx, &mn);
				CHECK (first == (int) t + 1, "a first call asking for picture %u: lag %d after it (expected %u: one picture brought)", t + 1, first, t + 1);
				CHECK (end == 0, "frames of %u us, a first call %u behind: the lag at the clip's end %d (expected 0: caught up)", fast [k], t + 1, end);
			}
			/* (2) exactly `burst` pictures a call (100 ms frames): the lag stays what the first call left -- never shrinks, never grows */
			end = lagrun (100000, t0s [t], 0, 0, 390, &first, &after, &mx, &mn);
			CHECK (mx == (int) t + 1 && mn == (int) t + 1 && end <= (int) t + 1, "frames of 100 ms, a first call %u behind: lag min %d max %d up to the clip's last call, %d at it (expected %u "
			       "throughout, at most that at the last call)", t + 1, mn, mx, end, t + 1);
			/* over `burst` a call (120 ms frames: 3.6 pictures): the lag grows */
			end = lagrun (120000, t0s [t], 0, 0, 390, &first, &after, &mx, &mn);
			CHECK (end > (int) t + 1, "frames of 120 ms: the lag %d at the end, not more than the first call's %u (expected it to grow)", end, t + 1);
		}
		/* a long frame at 100 ms frames: the lag it leaves stays to the clip's end; at 66.7 ms it goes */
		int first, after, mx, mn, end = lagrun (100000, 0, 20, 1000000, 390, &first, &after, &mx, &mn);
		CHECK (first == 0 && after > 3 && mx == after && mn == after && end >= after - 3, "100 ms frames, a 1 s frame: lag %d after it, min %d max %d up to the clip's last call, %d at it "
		       "(expected it to stay; the last call at most 3 back)", after, mn, mx, end);
		end = lagrun (66667, 0, 20, 1000000, 390, &first, &after, &mx, &mn);
		CHECK (after > 0 && end == 0, "66.7 ms frames, a 1 s frame: lag %d after it, %d at the end (expected 0)", after, end);
	}
	/* long frames: the property holds, and the picture is back on the clock in about H x 30 / (rate - 30) (+ a few frames) */
	static const unsigned hitch_us [] = { 300000, 570000, 750000, 1000000, 1300000, 3000000 };
	unsigned long long worst = 0;
	for (unsigned k = 0; k < sizeof frames_us / sizeof frames_us [0]; k++)
		for (unsigned j = 0; j < sizeof hitch_us / sizeof hitch_us [0]; j++)
			for (unsigned at = 3; at < 60; at += 19) {
				unsigned long long back = run (K144C_RATE_DEFAULT, K144C_BURST_DEFAULT, frames_us [k], at, hitch_us [j], 3000, 0);
				unsigned long long bound = (unsigned long long) hitch_us [j] * 30u / (K144C_RATE_DEFAULT - 30u) + 4u * frames_us [k] + 100000u;
				if (frames_us [k] <= 33333u)   /* (at most one clip frame a call: the count is never over its cap while the picture is behind -- the full rate) */
					CHECK (back && back <= bound, "a long frame of %u us at frames of %u us: back on the clock after %llu us (bound %llu)", hitch_us [j], frames_us [k], back, bound);
				if (frames_us [k] <= 33333u && back > worst) worst = back;
			}
	/* other settings keep the property too */
	for (unsigned rate = 30; rate <= 240; rate += 30)
		for (unsigned burst = 1; burst <= 8; burst++)
			run (rate, burst, 16667, 20, 1000000, 600, 0);
	run (0, 3, 16667, 20, 1000000, 600, 0);

	unsigned f = 9, ms = 9; int skip = 9;
	CHECK (k144c_hitch_parse ("40:1000", &f, &ms, &skip) && f == 40 && ms == 1000 && skip == 0, "40:1000");
	CHECK (k144c_hitch_parse ("0:300:skip", &f, &ms, &skip) && f == 0 && ms == 300 && skip == 1, "0:300:skip");
	CHECK (!k144c_hitch_parse ("", &f, &ms, &skip) && !k144c_hitch_parse (0, &f, &ms, &skip), "empty");
	CHECK (!k144c_hitch_parse ("40", &f, &ms, &skip) && !k144c_hitch_parse ("40:", &f, &ms, &skip) && !k144c_hitch_parse (":40", &f, &ms, &skip), "half");
	CHECK (!k144c_hitch_parse ("40:0", &f, &ms, &skip) && !k144c_hitch_parse ("40:10001", &f, &ms, &skip), "ms out of 1..10000");
	CHECK (!k144c_hitch_parse ("40:1000:skipx", &f, &ms, &skip) && !k144c_hitch_parse ("40:1000:", &f, &ms, &skip) && !k144c_hitch_parse ("40:1000x", &f, &ms, &skip)
	       && !k144c_hitch_parse ("x40:1000", &f, &ms, &skip), "tails");

	printf ("%s test_k144_clip: %d checks, %d failed (engine frames of 33 ms or less: the longest way back to the clock after a long frame %.2f s, after a 3 s one)\n", fails ? "FAIL" : "PASS", checks, fails, worst / 1e6);
	return fails ? 1 : 0;
}
