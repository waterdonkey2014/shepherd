/* SHEPHERD-VITA device kit 14.4, track boot (vita/notes/kit14-4-boot.md): the host's half. Included by host.c right before k12_walkb.inc.c.
 * Every row has an env-file switch back to kit 14.3; SHEPHERD_K144_BOOT=0 = kit 14.3 for all of them (and for the engine's rows of this track).
 *
 *   (d) SHEPHERD_K144_MATCH=0   THE APPS AND THE ENGINE FILE FROM DIFFERENT KITS: A PLAIN MESSAGE INSTEAD OF A CRASH (default ON). The AOT images
 *                               of an app are compiled against the card's owner-local engine file (managed/Shepherd.Engine.Derived.dll) and the
 *                               rewritten Unity DLLs its engine image binds; in aot-only mode Mono stops with a fatal error at an image whose
 *                               assembly has another GUID ("Failed to load AOT module 'Shepherd.Engine.Derived' while running in aot-only mode:
 *                               doesn't match assembly", devicelogs 20261114-k143-crash1: a 14.2 app with 14.3's Derived DLL -- the console's
 *                               crash report C2-12828-1). build.sh writes the GUIDs of the files each eboot was built with into its tables
 *                               (shepherd_k144_card_guids: name, GUID pairs; vita/tools/k144_guids.py = Mono's own rule, the first GUID of the
 *                               #GUID stream). (1) At start, right after the layout check and before the partition (the plain message screen
 *                               still has the display): the card's Derived DLL -- the file that changes with every kit -- read for its GUID (3
 *                               small reads, its first KiB, the metadata root, 16 bytes); another one = one FAIL line ("... install all seven
 *                               apps of this kit ...") on the clean boot screen's plain message, the app ends by itself (no crash report).
 *                               (2) In the preload hook, every listed name (the owner modules' table too while they are registered): the image
 *                               Mono has just opened from memory, before mono_assembly_load_from_full (where the AOT module's check runs) -- a
 *                               mismatch = the FAIL line and the host's clean end (FAIL END, every log kept; vitaGL has the display by then: no
 *                               text). A file that is missing or unreadable is not judged here (Mono's own answer, as before).
 *                               =late (TEST ONLY): skip (1), so the preload check meets the Derived DLL (its negative control).
 *                               =negctl (TEST ONLY, safe on the device): (1) compares with a changed stamp -- the plain message and the app's own end,
 *                               without another kit's file on the card.
 *   (c) SHEPHERD_K144_VPKSTAMP=0 THE VPK'S OWN COMPRESSED-IL PAIRS TAKEN BY THE BUILD'S RECORD (default ON). Kit #12's check of each app0 pair at its
 *                               first use reads both files whole (~5 s on the device's FIRST start after every install: 42 pairs on Play MT,
 *                               5,632 ms in 14.3's STEP 1) and stamps the result in cache/k10-ilz-verified.tsv by the files' size + mtime -- an
 *                               install's mtimes, so nothing made before the install can stand for it. The build now records every pair it
 *                               verified (vita/tools/k10_ilz.py stagevpk -> the VPK's managed-ilz/VERIFIED.tsv, checked against the VPK's own
 *                               bytes by check_vpk.py): the original's size, first-KiB CRC-32 and CRC-32, the ILZ form's size and file CRC-32 --
 *                               the same values the device computes (DEVICE: kit 14.1's stamps hold exactly the build's numbers). A pair with no
 *                               stamp is taken when its sizes, its original's first KiB AND the ILZ header's own record (the original's size and
 *                               CRC-32, its file CRC-32) equal its row; then it is stamped as before. Each app's stamps carry its title id
 *                               ("app0:SHPD00098/<name>"): kit 14.3's "app0/<name>" made every app overwrite the others' lines, so a start after
 *                               another app re-read up to 34 pairs (DEVICE: "pairs checked in full 34 (5057 ms), by stamp 8"). The stamps the
 *                               build's record gives are written once (one file write, before Main and at the end), not one write per pair.
 *                               (fix round) A pair taken by the record is stamped only after the preload hook's own read of its ILZ form (the
 *                               whole file, read anyway before kit 14.1's trim) gives the record's file CRC-32 -- the bytes Mono uses checked as
 *                               kit 14.3's full read checked the file, CPU only, no second card read; another CRC = a WARN line, the buffer
 *                               dropped and the original read instead (kit 14.3's refusal), no stamp. So an ILZ form damaged by the install is
 *                               refused at its first start as in kit 14.3 (VLX negative control: "their bytes ... 1 not").
 *                               =check (TEST): every pair read whole as kit 14.3 does AND compared with its row (the K144 vpkilz line: agree /
 *                               differ). =0: kit 14.3 exactly (the full check, "app0/<name>", one write per pair).
 * Lines: "K144 match: ..." (start), "FAIL K144 ..." (a mismatch), "K144 vpkilz: ..." (end, after K12 vpkilz). */

extern const char *const shepherd_k144_card_guids [] __attribute__ ((weak));    /* build.sh: name, GUID, ..., NULL, NULL */
extern const char *const shepherd_k144_owner_guids [] __attribute__ ((weak));
extern const char shepherd_k144_title [] __attribute__ ((weak));
static void k10_bootscreen_stop (const char *why, int frame);   /* (k10_boot.inc.c, below) */

static int g_k144_master = -1;   /* SHEPHERD_K144_BOOT: -1 not read yet */
static int k144_master_on (void)
{
	if (g_k144_master < 0) {
		const char *v = getenv ("SHEPHERD_K144_BOOT");
		g_k144_master = !(v && (!strcmp (v, "0") || !strcmp (v, "off")));
	}
	return g_k144_master;
}
/* a row's switch: 0 off (kit 14.3), 1 on (the default), 2 check, 3 late (row d's test) */
static int k144_sw (const char *name)
{
	if (!k144_master_on ())
		return 0;
	const char *v = getenv (name);
	if (!v || !*v || !strcmp (v, "1") || !strcmp (v, "on"))
		return 1;
	if (!strcmp (v, "0") || !strcmp (v, "off"))
		return 0;
	if (!strcmp (v, "check"))
		return 2;
	if (!strcmp (v, "late"))
		return 3;
	if (!strcmp (v, "negctl"))
		return 4;
	return 1;
}

/* ---------------------------------------------------------------- (d) the apps and the engine file from the same kit */
static int g_k144_match = -1;   /* the row's switch, read once */
static unsigned g_k144_images_ok, g_k144_images_bad;
static const char *k144_expected (const char *const *t, const char *name)
{
	for (; t && t [0]; t += 2)
		if (!strcmp (t [0], name))
			return t [1];
	return NULL;
}
static int k144_rd (SceUID fd, unsigned at, void *buf, unsigned n)
{
	return sceIoLseek (fd, (SceOff) at, SCE_SEEK_SET) == (SceOff) at && sceIoRead (fd, buf, n) == (int) n;
}
#define K144_LE16(b, o) ((unsigned) (b) [o] | (unsigned) (b) [(o) + 1] << 8)
#define K144_LE32(b, o) ((unsigned) (b) [o] | (unsigned) (b) [(o) + 1] << 8 | (unsigned) (b) [(o) + 2] << 16 | (unsigned) (b) [(o) + 3] << 24)
/* Mono's image GUID of a DLL on the card (metadata/image.c: the first 16 bytes of #GUID, spelt as mono_guid_to_string) -> out [37]; NULL = read,
 * else why not. Every offset is checked against what was read (a damaged file is "not judged", never read past a buffer). The one bound fed by a raw
 * 32-bit value of the file is written "pe > cap - 24" (fix round: as "pe + 24 > cap", an e_lfanew of 0xFFFFFFE8 or more wrapped past it); the others take
 * 16-bit counts or offsets already bounded by the buffers, which cannot reach 2^32. */
static const char *k144_file_guid (const char *path, char *out)
{
	SceUID fd = sceIoOpen (path, SCE_O_RDONLY, 0);
	if (fd < 0)
		return "cannot be opened";
	unsigned char h [1024], m [512], g [16];
	const char *why = NULL;
	unsigned pe, coff, nsec, optsz, opt, magic, dirs, cli_rva, so, cli_off = 0, md_off = 0, md_size = 0;
	if (!k144_rd (fd, 0, h, sizeof h))
		why = "shorter than its headers";
	else if (h [0] != 'M' || h [1] != 'Z' || (pe = K144_LE32 (h, 0x3c)) > sizeof h - 24 || memcmp (h + pe, "PE\0\0", 4))
		why = "not a PE file";
	else {
		coff = pe + 4; nsec = K144_LE16 (h, coff + 2); optsz = K144_LE16 (h, coff + 16); opt = coff + 20;
		magic = opt + 2 <= sizeof h ? K144_LE16 (h, opt) : 0;
		dirs = magic == 0x10b ? opt + 96 : magic == 0x20b ? opt + 112 : 0;
		so = opt + optsz;
		if (!dirs || dirs + 15 * 8 > sizeof h || so + 40 * nsec > sizeof h)
			why = "headers past its first KiB";
		else {
			cli_rva = K144_LE32 (h, dirs + 14 * 8);
			/* RVA -> file offset through the section table (as the PE loader and k144_guids.py) */
			unsigned want [2] = { cli_rva, 0 };
			for (int pass = 0; pass < 2 && !why; pass++) {
				unsigned rva = want [pass], off = 0;
				int found = 0;
				for (unsigned i = 0; i < nsec; i++) {
					unsigned char *e = h + so + 40 * i;
					unsigned vs = K144_LE32 (e, 8), va = K144_LE32 (e, 12), rs = K144_LE32 (e, 16), rp = K144_LE32 (e, 20), n = vs > rs ? vs : rs;
					if (rva >= va && rva - va < n) { off = rp + (rva - va); found = 1; break; }
				}
				if (!found) { why = pass ? "its metadata in no section" : "its CLI header in no section"; break; }
				if (pass == 0) {
					unsigned char c [16];
					if (!k144_rd (fd, off, c, sizeof c)) { why = "its CLI header unreadable"; break; }
					cli_off = off;
					want [1] = K144_LE32 (c, 8);
					md_size = K144_LE32 (c, 12);
				} else
					md_off = off;
			}
			if (!why) {
				unsigned n = md_size < sizeof m ? md_size : (unsigned) sizeof m;
				if (n < 32 || !k144_rd (fd, md_off, m, n) || K144_LE32 (m, 0) != 0x424A5342u)
					why = "no metadata root (BSJB)";
				else {
					unsigned vlen = K144_LE32 (m, 12), p = 16 + vlen, ns, gso = 0, gss = 0;
					if (vlen > 256 || p + 4 > n)
						why = "a malformed metadata root";
					else {
						ns = K144_LE16 (m, p + 2);
						p += 4;
						for (unsigned i = 0; i < ns && !why; i++) {
							if (p + 8 >= n) { why = "its stream headers past the read"; break; }
							unsigned s_o = K144_LE32 (m, p), s_s = K144_LE32 (m, p + 4), q = p + 8, e = q;
							while (e < n && m [e]) e++;
							if (e >= n) { why = "its stream headers past the read"; break; }
							if (e - q == 5 && !memcmp (m + q, "#GUID", 5)) { gso = s_o; gss = s_s; break; }
							p = q + ((e - q + 1 + 3) & ~3u);
						}
						if (!why && gss < 16)
							why = "no #GUID stream";
						else if (!why && (gso > md_size || md_size - gso < 16 || !k144_rd (fd, md_off + gso, g, sizeof g)))
							why = "its #GUID stream unreadable";
					}
				}
			}
		}
	}
	sceIoClose (fd);
	(void) cli_off;
	if (why)
		return why;
	snprintf (out, 37, "%02X%02X%02X%02X-%02X%02X-%02X%02X-%02X%02X-%02X%02X%02X%02X%02X%02X", g [3], g [2], g [1], g [0], g [5], g [4], g [7], g [6],
		  g [8], g [9], g [10], g [11], g [12], g [13], g [14], g [15]);
	return NULL;
}

/* (1) at start (main, after check_layout): 1 = go on; 0 = the FAIL line is out, the caller ends the start (fail_and_wait: the plain message) */
static int k144_match_early (void)
{
	g_k144_match = k144_sw ("SHEPHERD_K144_MATCH");
	const char *exp = &shepherd_k144_card_guids != NULL ? k144_expected (shepherd_k144_card_guids, "Shepherd.Engine.Derived") : NULL;
	int ncard = 0;
	for (const char *const *t = &shepherd_k144_card_guids != NULL ? shepherd_k144_card_guids : NULL; t && t [0]; t += 2)
		ncard++;
	if (!g_k144_match) {
		LOG ("K144 match: off (%s: kit 14.3 -- a card file from another kit than this app is Mono's fatal error, a crash)",
		     k144_master_on () ? "SHEPHERD_K144_MATCH=0" : "SHEPHERD_K144_BOOT=0");
		return 1;
	}
	if (!exp) {
		LOG ("K144 match: this app has no AOT image of the engine file (Shepherd.Engine.Derived: it runs interpreted, its api is the engine's check); "
		     "%d other card file(s) checked as Mono opens them", ncard);
		return 1;
	}
	const char *d = getenv ("SHEPHERD_DERIVED");
	if (d && (!strcmp (d, "off") || !strcmp (d, "0"))) {
		LOG ("K144 match: SHEPHERD_DERIVED=%s -- the engine file is not loaded this start: not checked; %d other card file(s) checked as Mono opens them", d, ncard - 1);
		return 1;
	}
	if (g_k144_match == 3) {
		LOG ("K144 match: TEST =late -- the engine file is not checked at start; the preload hook checks %d card file(s) as Mono opens them", ncard);
		return 1;
	}
	const char *path = GAME_MANAGED "/Shepherd.Engine.Derived.dll";
	if (file_size (path, NULL) != 0) {
		LOG ("K144 match: no %s on the card: nothing to check (the engine starts without its owner-local part, as before)", path);
		return 1;
	}
	char g [40];
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	const char *why = k144_file_guid (path, g);
	double ms = (double) (sceKernelGetProcessTimeWide () - t0) / 1000.0;
	if (why) {
		LOG ("WARN K144 match: %s could not be read for its build stamp (%s, %.1f ms): not judged here (Mono's own answer, as before)", path, why, ms);
		return 1;
	}
	if (g_k144_match == 4) {   /* TEST =negctl: the expected stamp taken as another one -- the plain message must show and the app end by itself */
		LOG ("K144 match: TEST =negctl -- the engine file's stamp %s compared with a changed expected stamp (the plain message must follow)", g);
		g [0] = g [0] == '0' ? '1' : '0';
	}
	if (!strcmp (g, exp)) {
		LOG ("K144 match: the engine file %s is the one this app was built with (%s; %.1f ms); %d other card file(s) checked as Mono opens them "
		     "(SHEPHERD_K144_MATCH=0 = kit 14.3)", path, g, ms, ncard - 1);
		return 1;
	}
	g_k144_images_bad++;
	LOG ("FAIL K144 This app and the engine file on the memory card come from different kits: install all seven apps of this kit and copy its managed/ folder.");
	LOG ("K144 match: %s has the build stamp %s, this app was built with %s (%.1f ms) -- Mono would stop with \"doesn't match assembly\" (kit 14.3: a "
	     "crash, devicelogs 20261114-k143-crash1); this start ends here instead, nothing else was changed", path, g, exp, ms);
	return 0;
}

/* (2) the preload hook, the image Mono has just opened from memory and not yet loaded: 1 = it is not the file this app's AOT images were built with
 * (the FAIL line is out; the caller drops the image and ends the run: k144_match_end) */
static int k144_match_image (const char *name, MonoImage *img)
{
	if (g_k144_match < 0)
		g_k144_match = k144_sw ("SHEPHERD_K144_MATCH");
	if (!g_k144_match || !name || !img)
		return 0;
	const char *exp = &shepherd_k144_card_guids != NULL ? k144_expected (shepherd_k144_card_guids, name) : NULL;
#ifdef SHP_GAME_AOT
	if (!exp && g_k9_fpc_owner_bound && &shepherd_k144_owner_guids != NULL)
		exp = k144_expected (shepherd_k144_owner_guids, name);
#endif
	if (!exp)
		return 0;
	const char *g = mono_image_get_guid (img);
	if (g && !strcmp (g, exp)) {
		__atomic_add_fetch (&g_k144_images_ok, 1, __ATOMIC_RELAXED);
		return 0;
	}
	g_k144_images_bad++;
	LOG ("FAIL K144 The card's %s.dll comes from another kit than this app: install all seven apps of this kit and copy its managed/ folder.", name);
	LOG ("K144 match: %s.dll has the build stamp %s, this app's AOT images were built with %s -- Mono would stop with \"doesn't match assembly\" (a crash); "
	     "the run ends here instead", name, g ? g : "(none)", exp);
	return 1;
}
/* after k144_match_image said 1 (the image dropped, load_lock released): the host's clean end. Never returns. */
static void k144_match_end (const char *name)
{
	char what [160];
	snprintf (what, sizeof what, "the card's %s.dll is not the file this app was built with (K144 match: install all seven apps of this kit)", name);
	k10_bootscreen_stop ("a card file from another kit (K144 match)", -1);
	end_run_now (what);
}

/* ---------------------------------------------------------------- (c) the VPK's own pairs taken by the build's record */
#if !defined (SHEPHERD_MAC_CHECK)
#define K144V_RECORD "app0:managed-ilz/VERIFIED.tsv"
static int g_k144v = -1;   /* the row's switch: 0 kit 14.3, 1 on, 2 check */
static char *g_k144v_rec;
static int g_k144v_rec_read;
static unsigned g_k144v_rec_rows;
static unsigned g_k144v_taken, g_k144v_taken_ms, g_k144v_norow, g_k144v_differs, g_k144v_agree, g_k144v_disagree, g_k144v_pending, g_k144v_writes;
static int k144v_mode (void)
{
	if (g_k144v < 0)
		g_k144v = k144_sw ("SHEPHERD_K144_VPKSTAMP") == 2 ? 2 : k144_sw ("SHEPHERD_K144_VPKSTAMP") ? 1 : 0;
	return g_k144v;
}
/* the stamp name of an app0 pair: kit 14.3 "app0/<name>"; on: "app0:<title id>/<name>" (each app keeps its own lines) */
static void k144v_stamp_name (char *o, size_t cap, const char *name)
{
	if (k144v_mode () && &shepherd_k144_title != NULL && shepherd_k144_title [0])
		snprintf (o, cap, "app0:%s/%s", shepherd_k144_title, name);
	else
		snprintf (o, cap, "app0/%s", name);
}
static void k144v_read (void)
{
	if (g_k144v_rec_read)
		return;
	g_k144v_rec_read = 1;
	unsigned n = 0;
	if (file_size (K144V_RECORD, &n) != 0 || n == 0 || n > 256u * 1024u)
		return;
	char *d = malloc (n + 1);
	if (!d)
		return;
	SceUID fd = sceIoOpen (K144V_RECORD, SCE_O_RDONLY, 0);
	int r = fd >= 0 ? sceIoRead (fd, d, n) : -1;
	if (fd >= 0)
		sceIoClose (fd);
	if (r != (int) n) {
		free (d);
		return;
	}
	d [n] = 0;
	g_k144v_rec = d;
	for (const char *p = d; (p = strstr (p, "k144v1\t")) != NULL; p += 7)
		if (p == d || p [-1] == '\n')
			g_k144v_rec_rows++;
}
/* the build's row for `name`: 1 found (the five numbers), 0 none */
static int k144v_row (const char *name, unsigned *osize, unsigned *o1k, unsigned *ocrc, unsigned *zsize, unsigned *zcrc)
{
	k144v_read ();
	if (!g_k144v_rec)
		return 0;
	char key [220];
	snprintf (key, sizeof key, "k144v1\t%s\t", name);
	size_t kl = strlen (key);
	for (const char *p = g_k144v_rec; (p = strstr (p, key)) != NULL; p += kl)
		if (p == g_k144v_rec || p [-1] == '\n')
			return sscanf (p + kl, "%u\t%x\t%x\t%u\t%x", osize, o1k, ocrc, zsize, zcrc) == 5;
	return 0;
}
/* may the app0 pair (orig: its size `os`, its first-KiB CRC `o1k`; the ILZ form `p`, its size `zs`) be taken by the build's record? 1 = yes (the
 * stamp's two CRCs out), 0 = no row (the full check), -1 = a row the files do not match (the full check; counted). Under g_k10a_ilz_lock. */
static int k144v_record (const char *name, unsigned os, unsigned o1k, unsigned zs, const char *p, unsigned *ocrc_out, unsigned *zcrc_out, unsigned *hoff_out)
{
	unsigned r_os, r_o1k, r_ocrc, r_zs, r_zcrc;
	if (!k144v_row (name, &r_os, &r_o1k, &r_ocrc, &r_zs, &r_zcrc)) {
		g_k144v_norow++;
		return 0;
	}
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	unsigned hoff = 0, hsize = 0, hcrc = 0, fcrc = 0, flag = 0;
	int layout = 0;
	int ok = r_os == os && r_o1k == o1k && r_zs == zs && k10a_ilz_hdr (p, &hoff, &hsize, &hcrc, &fcrc, &flag, &layout) && flag == 1 && layout
		 && hsize == r_os && hcrc == r_ocrc && fcrc == r_zcrc;
	g_k144v_taken_ms += (unsigned) ((sceKernelGetProcessTimeWide () - t0) / 1000u);
	if (!ok) {
		g_k144v_differs++;
		LOG ("WARN K144 vpkilz: app0:managed-ilz/%s.dll does not match the build's record (sizes / first KiB / its header): checked in full, as kit 14.3", name);
		return -1;
	}
	*ocrc_out = r_ocrc;
	*zcrc_out = r_zcrc;
	*hoff_out = hoff;
	g_k144v_taken++;
	return 1;
}
/* (fix round) the pairs taken by the record, waiting for the preload hook's read of their bytes: 1 taken, 2 its bytes gave the record's CRC (stamped
 * at the next flush), 3 they did not (the original read; no stamp). A leaf lock: taken under g_k10a_ilz_lock (add, flush) and under load_lock (the
 * check), never while taking another. */
struct k144v_pend { struct k144v_pend *next; char *name, *sname, *line; unsigned zero_at, zcrc, size; int state; };
static struct k144v_pend *g_k144v_pend;
static pthread_mutex_t g_k144v_pend_lock = PTHREAD_MUTEX_INITIALIZER;
static unsigned g_k144v_bytes_ok, g_k144v_bytes_bad, g_k144v_bytes_ms;
static unsigned long long g_k144v_bytes_kib;
static void k144v_pend_add (const char *name, const char *sname, const char *line, unsigned zero_at, unsigned zcrc, unsigned size)
{
	struct k144v_pend *e = calloc (1, sizeof *e);
	if (e) {
		e->name = strdup (name); e->sname = strdup (sname); e->line = strdup (line);
	}
	if (!e || !e->name || !e->sname || !e->line) {   /* (no memory: the pair stays unstamped -- the next start takes the record again) */
		if (e) { free (e->name); free (e->sname); free (e->line); free (e); }
		return;
	}
	e->zero_at = zero_at; e->zcrc = zcrc; e->size = size; e->state = 1;
	pthread_mutex_lock (&g_k144v_pend_lock);
	e->next = g_k144v_pend;
	g_k144v_pend = e;
	pthread_mutex_unlock (&g_k144v_pend_lock);
}
/* the preload hook, right after it read `path` whole (before kit 14.1's trim; the caller is in a GC-safe region): 0 = not a pair the record took
 * this start, 1 = its bytes give the record's file CRC-32 (the 4 bytes at its header's word 56 as zero, k10_ilz.py's rule), -1 = they do not (a
 * WARN line; the caller drops the buffer and reads the original) */
static int k144v_bytes_check (const char *name, const char *path, const void *data, unsigned size)
{
	if (strncmp (path, K12_VPK_ILZ "/", sizeof (K12_VPK_ILZ "/") - 1) != 0)
		return 0;
	struct k144v_pend *e;
	pthread_mutex_lock (&g_k144v_pend_lock);
	for (e = g_k144v_pend; e && !(e->state == 1 && !strcmp (e->name, name)); e = e->next)
		;
	pthread_mutex_unlock (&g_k144v_pend_lock);
	if (!e)
		return 0;
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	if (!g_k10a_crc_tab [1])
		for (unsigned i = 0; i < 256; i++) {
			unsigned c = i;
			for (int k = 0; k < 8; k++)
				c = c & 1 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
			g_k10a_crc_tab [i] = c;
		}
	const unsigned char *b = data;
	unsigned crc = 0xFFFFFFFFu, z = e->zero_at;
	for (unsigned i = 0; i < size; i++) {
		unsigned char c = i - z < 4u ? 0 : b [i];   /* (z = ~0u never zeroes: i - z < 4 needs i >= z) */
		crc = g_k10a_crc_tab [(crc ^ c) & 0xff] ^ (crc >> 8);
	}
	crc ^= 0xFFFFFFFFu;
	int ok = size == e->size && crc == e->zcrc;
	pthread_mutex_lock (&g_k144v_pend_lock);
	e->state = ok ? 2 : 3;
	if (ok) { g_k144v_bytes_ok++; g_k144v_bytes_kib += size / 1024u; } else g_k144v_bytes_bad++;
	g_k144v_bytes_ms += (unsigned) ((sceKernelGetProcessTimeWide () - t0) / 1000u);
	pthread_mutex_unlock (&g_k144v_pend_lock);
	if (!ok)
		LOG ("WARN K144 vpkilz: %s as read (%u B, CRC-32 %08x) is not the file the build verified (%u B, %08x): not used, the original %s/%s.dll is read instead "
		     "(kit 14.3's refusal); no stamp", path, size, crc, e->size, e->zcrc, VPK_MANAGED, name);
	return ok ? 1 : -1;
}
/* =check: the full check's answer against the row (after kit 14.3's check ran; why = its refusal or NULL) */
static void k144v_check_row (const char *name, const char *why, unsigned ocrc, unsigned zcrc)
{
	unsigned r_os, r_o1k, r_ocrc, r_zs, r_zcrc;
	if (!k144v_row (name, &r_os, &r_o1k, &r_ocrc, &r_zs, &r_zcrc)) {
		g_k144v_norow++;
		return;
	}
	if (!why && r_ocrc == ocrc && r_zcrc == zcrc)
		g_k144v_agree++;
	else {
		g_k144v_disagree++;
		LOG ("WARN K144 vpkilz check: app0:managed-ilz/%s.dll -- the full check says %s (CRC-32s %08x / %08x), the build's record %08x / %08x", name,
		     why ? why : "ok", ocrc, zcrc, r_ocrc, r_zcrc);
	}
}
/* a stamp line: kit 14.3 writes it at once; on, the new lines wait in memory and are written once before Main and once at the end (VLX v98on:
 * 18 pairs before Main, 15 loaded later -- written one by one they were 15 card writes inside the first frames; a run that never reaches its end
 * line leaves those to the build's record again at the next start: ~10 ms a pair, no full read) */
static void k144v_stamp (const char *sname, const char *line)
{
	if (!k144v_mode ()) {
		k10a_stamp_add (sname, line);
		g_k144v_writes++;
		return;
	}
	k10a_stamp_add_ex (sname, line, 0);
	g_k144v_pending++;
}
/* the boot's stamps in one write (the Mono thread before Main; the end line). Takes g_k10a_ilz_lock. */
static void k144v_flush (const char *when)
{
	pthread_mutex_lock (&g_k10a_ilz_lock);
	/* (fix round) the record's pairs whose bytes checked: their stamps now (in memory, written below with the rest) */
	pthread_mutex_lock (&g_k144v_pend_lock);
	struct k144v_pend **pp = &g_k144v_pend, *done = NULL;
	while (*pp) {
		struct k144v_pend *e = *pp;
		if (e->state == 1) { pp = &e->next; continue; }   /* (its bytes not read yet: the next flush) */
		*pp = e->next;
		e->next = done;
		done = e;
	}
	pthread_mutex_unlock (&g_k144v_pend_lock);
	while (done) {
		struct k144v_pend *e = done;
		done = e->next;
		if (e->state == 2) {
			k10a_stamp_add_ex (e->sname, e->line, 0);
			g_k144v_pending++;
		}
		free (e->name); free (e->sname); free (e->line); free (e);
	}
	unsigned n = g_k144v_pending;
	if (n) {
		k10a_stamps_write ();
		g_k144v_writes++;
	}
	g_k144v_pending = 0;
	pthread_mutex_unlock (&g_k10a_ilz_lock);
	if (n)
		LOG ("K144 vpkilz: %u new stamp(s) written in one write (%s)", n, when);
}
static void k144v_end (void)
{
	if (!k144v_mode ()) {
		LOG ("K144 vpkilz: off (%s: kit 14.3 -- every pair without a stamp read whole, \"app0/<name>\" stamps, one write each)",
		     k144_master_on () ? "SHEPHERD_K144_VPKSTAMP=0" : "SHEPHERD_K144_BOOT=0");
		return;
	}
	k144v_flush ("at the end");   /* (fix round, VLX x98on: the record's pairs wait in their own list, not in g_k144v_pending -- flushed unconditionally; it writes only when it has stamps) */
	k144v_read ();
	if (g_k144v == 2)
		LOG ("K144 vpkilz check (TEST): every pair read whole AND compared with the build's record (%u rows): %u agree, %u differ, %u without a row",
		     g_k144v_rec_rows, g_k144v_agree, g_k144v_disagree, g_k144v_norow);
	else
		LOG ("K144 vpkilz: %u pair(s) taken by the build's record (" K144V_RECORD ": %u rows; %u ms for their headers), %u without a row, %u not as their "
		     "row (checked in full); their bytes as the loader read them: %u give the record's CRC-32 (%llu KiB, %u ms), %u not (the original read, no stamp); "
		     "the stamps under app0:%s/ (this app's own), %u file write(s) | SHEPHERD_K144_VPKSTAMP=0 = kit 14.3",
		     g_k144v_taken, g_k144v_rec_rows, g_k144v_taken_ms, g_k144v_norow, g_k144v_differs, g_k144v_bytes_ok, g_k144v_bytes_kib, g_k144v_bytes_ms,
		     g_k144v_bytes_bad, &shepherd_k144_title != NULL ? shepherd_k144_title : "?", g_k144v_writes);
}
#else
static void k144v_flush (const char *when) { (void) when; }   /* (the Mac check has no VPK pairs: k12_walkb.inc.c's part is the device's) */
static int k144v_bytes_check (const char *name, const char *path, const void *data, unsigned size) { (void) name; (void) path; (void) data; (void) size; return 0; }
#endif
#undef K144_LE16
#undef K144_LE32
