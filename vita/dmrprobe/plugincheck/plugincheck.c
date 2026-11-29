/*
 * plugincheck.c - see plugincheck.h for the API and plugin-check/NOTES.md for
 * the research behind each check. Our own code; no third-party sources copied.
 *
 * Layout:
 *   1. helpers                      5. checks (files, modules, duplicates)
 *   2. the plugin table             6. plugin verdicts + pc_check()
 *   3. taiHEN config parser         7. report writer
 *   4. SELF reader + zlib inflate   8. Vita backend (pc_default_ops)
 */
#include "plugincheck.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* ======================================================================== */
/* 1. helpers                                                               */
/* ======================================================================== */

static void pc_copy(char *dst, size_t n, const char *src)
{
    size_t i = 0;
    if (n == 0) return;
    if (src) {
        for (; i + 1 < n && src[i]; i++) dst[i] = src[i];
    }
    dst[i] = '\0';
}

static void pc_appendf(char *buf, size_t n, const char *fmt, ...)
{
    size_t len = strlen(buf);
    va_list ap;
    if (len + 1 >= n) return;
    va_start(ap, fmt);
    vsnprintf(buf + len, n - len, fmt, ap);
    va_end(ap);
}

static int pc_lower(int c) { return (c >= 'A' && c <= 'Z') ? c + 32 : c; }

/* The Vita's file systems are case-insensitive, so file names compare that way. */
static int pc_strieq(const char *a, const char *b)
{
    while (*a && *b) {
        if (pc_lower((unsigned char)*a) != pc_lower((unsigned char)*b)) return 0;
        a++;
        b++;
    }
    return *a == *b;
}

static const char *pc_basename(const char *p)
{
    const char *b = p;
    for (; *p; p++)
        if (*p == '/' || *p == ':') b = p + 1;
    return b;
}

static int pc_ends_with_i(const char *s, const char *suffix)
{
    size_t ls = strlen(s), lx = strlen(suffix);
    return ls >= lx && pc_strieq(s + ls - lx, suffix);
}

/* Lower-case, drop '/' right after "dev0:", collapse "//", drop a trailing '/'.
 * "UX0:/tai//X.skprx" and "ux0:tai/x.skprx" compare equal. */
static void pc_normalize(const char *in, char *out, size_t n)
{
    size_t o = 0;
    int after_colon = 0;
    char prev = 0;
    if (n == 0) return;
    for (; *in && o + 1 < n; in++) {
        char c = (char)pc_lower((unsigned char)*in);
        if (c == '/' && (after_colon || prev == '/')) continue;
        after_colon = (c == ':');
        out[o++] = c;
        prev = c;
    }
    while (o > 0 && out[o - 1] == '/') o--;
    out[o] = '\0';
}

static int pc_isspace(int c)
{
    /* taihen-parser uses isspace() in the "C" locale */
    return c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '\f' || c == '\r';
}

static int pc_is_kernel_ext(const char *p) { return pc_ends_with_i(p, ".skprx"); }
static int pc_is_user_ext(const char *p) { return pc_ends_with_i(p, ".suprx"); }

const char *pc_tri_name(pc_tri t)
{
    return t == PC_YES ? "YES" : t == PC_NO ? "NO" : "UNKNOWN";
}

const char *pc_state_name(pc_state s)
{
    switch (s) {
    case PC_STATE_NOT_INSTALLED: return "NOT_INSTALLED";
    case PC_STATE_PARTIAL: return "PARTIAL";
    case PC_STATE_INSTALLED: return "INSTALLED";
    case PC_STATE_INSTALLED_NOT_RUNNING: return "INSTALLED_NOT_RUNNING";
    case PC_STATE_RUNNING: return "RUNNING";
    case PC_STATE_RUNNING_NOT_LISTED: return "RUNNING_NOT_LISTED";
    default: return "UNKNOWN";
    }
}

const char *pc_section_kind_name(pc_section_kind k)
{
    switch (k) {
    case PC_SEC_KERNEL: return "kernel";
    case PC_SEC_ALL: return "all";
    case PC_SEC_MAIN: return "shell";
    case PC_SEC_TITLE: return "title";
    default: return "other";
    }
}

static const struct { uint32_t bit; const char *name; } pc_flag_names[] = {
    { PC_F_MISSING_FILE, "MISSING_FILE" },
    { PC_F_APPLEDOUBLE, "APPLEDOUBLE" },
    { PC_F_DUPLICATE, "DUPLICATE" },
    { PC_F_DUP_NAME, "DUPLICATE_NAME" },
    { PC_F_DUP_ALL, "DUPLICATE_ALL" },
    { PC_F_WRONG_SECTION, "WRONG_SECTION" },
    { PC_F_UNKNOWN_SECTION, "UNKNOWN_SECTION" },
    { PC_F_INLINE_HASH, "INLINE_HASH" },
    { PC_F_NO_DEVICE, "NO_DEVICE" },
    { PC_F_NOT_MODULE, "NOT_A_MODULE" },
    { PC_F_BAD_EXT, "BAD_EXTENSION" },
    { PC_F_NEVER_LOADED, "NEVER_LOADED" },
    { PC_F_ENCRYPTED, "ENCRYPTED" },
    { PC_F_AFTER_LONG_LINE, "AFTER_LONG_LINE" },
    { PC_F_NO_SECTION, "NO_SECTION" },
    { PC_F_HALTED, "HALTED" },
};

const char *pc_flags_str(uint32_t flags, char *buf, size_t len)
{
    size_t i;
    if (len == 0) return buf;
    buf[0] = '\0';
    for (i = 0; i < sizeof(pc_flag_names) / sizeof(pc_flag_names[0]); i++) {
        if (flags & pc_flag_names[i].bit) {
            if (buf[0]) pc_appendf(buf, len, ",");
            pc_appendf(buf, len, "%s", pc_flag_names[i].name);
        }
    }
    if (!buf[0]) pc_copy(buf, len, "-");
    return buf;
}

/* ======================================================================== */
/* 2. the plugins of interest                                               */
/* ======================================================================== */

/* File and module names come from each plugin's own source (NOTES.md). */
const pc_plugin_def pc_plugins[PC_PLUGIN_COUNT] = {
    { "PSVshellPlus", "overclock", 1, 2, {
        { "PSVshellPlus_Kernel.skprx", "PSVshellPlus_Kernel", 1, "KERNEL" },
        { "PSVshellPlus_Shell.suprx", "PSVshellPlus_Shell", 0, "main" } } },
    { "CapUnlocker", "4th CPU core for games", 1, 1, {
        { "CapUnlocker.skprx", "CapUnlocker", 1, "KERNEL" } } },
    { "WiFiTurbo", "online play", 1, 2, {
        { "wifiturbo_kernel.skprx", NULL, 1, "KERNEL" },
        { "wifiturbo.suprx", NULL, 0, NULL } } },
    { "VVNZRunner", "Venezia media cores", 0, 1, {
        { "VVNZRunner.skprx", "VVNZRunner", 1, "KERNEL" } } },
};

/* Other overclock plugins that conflict with PSVshellPlus (both hook scePower). */
static const char *const pc_other_overclockers[] = { "PSVshell.skprx", NULL };

/* ======================================================================== */
/* 3. taiHEN config parser                                                  */
/* ======================================================================== */
/*
 * Mirrors taihen-parser (DaveeFTW, commit 6d817fd, the one taiHEN pins):
 *  - lines end at '\r' or '\n'; a NUL ends the whole text (strlen);
 *  - a line of 256+ characters is a lexer error: parsing stops there;
 *  - leading whitespace skipped; empty or '#'-first lines are comments;
 *    '#' anywhere else is an ordinary path character;
 *  - trailing whitespace trimmed; '*' starts a section, optional '!' (halt)
 *    after it, whitespace allowed around the '!';
 *  - paths before the first section are ignored by the loader.
 */

#define PC_TAIHEN_MAX_LINE 256

static pc_section_kind pc_classify(const char *name)
{
    size_t i;
    if (strcmp(name, "KERNEL") == 0) return PC_SEC_KERNEL;
    if (strcmp(name, "ALL") == 0) return PC_SEC_ALL;
    if (strcmp(name, "main") == 0) return PC_SEC_MAIN;
    if (strlen(name) == 9) {
        for (i = 0; i < 4; i++)
            if (name[i] < 'A' || name[i] > 'Z') return PC_SEC_OTHER;
        for (i = 4; i < 9; i++)
            if (name[i] < '0' || name[i] > '9') return PC_SEC_OTHER;
        return PC_SEC_TITLE;
    }
    return PC_SEC_OTHER;
}

/* Exact replica of taihen-parser's check_utf8(), including its inverted
 * continuation-byte test: it returns 0 for any string starting with an ASCII
 * byte. taiHEN then treats validate() == 0 as success, so the two inversions
 * cancel. We need the replica only to know when taiHEN REJECTS a file. */
static int pc_taihen_check_utf8(const char *str)
{
    static const struct { unsigned char mask, lead, cont; } lut[4] = {
        { 0x80, 0x00, 0 }, { 0xE0, 0xC0, 1 }, { 0xF0, 0xE0, 2 }, { 0xF8, 0xF0, 3 },
    };
    const char *end = str + strlen(str);
    while (str < end) {
        int i;
        for (i = 0; i < 4; ++i) {
            if (((unsigned char)*str & lut[i].mask) == lut[i].lead) {
                int k, cont_ok = (end - (str + 1)) >= lut[i].cont;
                for (k = 0; cont_ok && k < lut[i].cont; k++)
                    if (((unsigned char)str[1 + k] & 0xC0) != 0x80) cont_ok = 0;
                if (cont_ok) return 0;      /* sic: "valid" sequence -> invalid */
                str += lut[i].cont + 1;
                break;
            }
        }
        if (i == 4) return 0;
    }
    return 1;
}

static void pc_entry_static_flags(pc_entry *e)
{
    const char *base = pc_basename(e->path);
    int kmod = pc_is_kernel_ext(e->path), umod = pc_is_user_ext(e->path);
    if (strchr(e->path, '#')) e->flags |= PC_F_INLINE_HASH;
    if (!strchr(e->path, ':')) e->flags |= PC_F_NO_DEVICE;
    if (base[0] == '.' && base[1] == '_') e->flags |= PC_F_APPLEDOUBLE;
    if (!kmod && !umod) e->flags |= PC_F_BAD_EXT;
    if (e->section_index >= 0) {
        if (e->kind == PC_SEC_OTHER) e->flags |= PC_F_UNKNOWN_SECTION;
        else if ((e->kind == PC_SEC_KERNEL && umod) || (e->kind != PC_SEC_KERNEL && kmod))
            e->flags |= PC_F_WRONG_SECTION;
    }
}

void pc_parse_config(pc_report *r, int which, const char *text, int len)
{
    pc_config_info *c = &r->cfg[which];
    char buf[PC_TAIHEN_MAX_LINE];
    int end = len, pos = 0, line = 1, i;
    int stopped = 0, any_token = 0, early_zero = 0, have_section = 0;
    int cur_section = -1;

    c->first_entry = r->entry_count;
    c->entry_count = 0;
    c->section_count = 0;
    c->nul_offset = -1;
    c->has_bom = 0;
    c->crlf = 0;
    c->stop_line = 0;
    c->lines = 0;
    c->accepted = 0;

    for (i = 0; i < len; i++) {
        if (text[i] == '\0') {
            c->nul_offset = i;
            end = i;
            break;
        }
    }
    if (end >= 3 && (unsigned char)text[0] == 0xEF && (unsigned char)text[1] == 0xBB &&
        (unsigned char)text[2] == 0xBF)
        c->has_bom = 1;

    while (pos < end) {
        int le = pos, linelen, this_line = line;
        char *p, *e;

        while (le < end && text[le] != '\r' && text[le] != '\n') le++;
        if (le < end) {
            if (text[le] == '\n') {
                line++;
            } else if (le + 1 < end && text[le + 1] == '\n') {
                c->crlf = 1; /* the '\n' that follows counts the line */
            } else {
                line++;
            }
        }
        linelen = le - pos;
        if (linelen >= PC_TAIHEN_MAX_LINE) {
            /* taiHEN's lexer errors out here and reads nothing further. We
             * keep listing (truncated) so the owner sees what got cut off. */
            if (!stopped) {
                stopped = 1;
                c->stop_line = this_line;
            }
            linelen = PC_TAIHEN_MAX_LINE - 1;
        }
        memcpy(buf, text + pos, (size_t)linelen);
        buf[linelen] = '\0';
        pos = le + 1;
        if (this_line > c->lines) c->lines = this_line;

        p = buf;
        while (pc_isspace((unsigned char)*p)) p++;
        if (*p == '\0' || *p == '#') continue;
        e = p + strlen(p) - 1;
        while (e > p && pc_isspace((unsigned char)*e)) *e-- = '\0';

        /* A BOM glued to the first line: taiHEN sees "\xEF\xBB\xBF..." as a path
         * before any section. If that line was a header, its plugins are lost. */
        if (this_line == 1 && c->has_bom && p == buf) {
            char *q = p + 3;
            while (pc_isspace((unsigned char)*q)) q++;
            if (*q == '\0' || *q == '#') {
                if (!stopped) {
                    any_token = 1;
                    early_zero = 1; /* path before section */
                }
                continue; /* harmless: a comment taiHEN ignores either way */
            }
        }

        if (*p == '*') {
            char *q = p + 1;
            int halt = 0;
            while (pc_isspace((unsigned char)*q)) q++;
            if (*q == '!') {
                halt = 1;
                q++;
                while (pc_isspace((unsigned char)*q)) q++;
            }
            if (!stopped) {
                any_token = 1;
                if (strlen(q) == 0 || !pc_taihen_check_utf8(q)) early_zero = 1;
                have_section = 1;
            }
            if (c->section_count < PC_MAX_SECTIONS) {
                pc_section *s = &c->sections[c->section_count];
                pc_copy(s->name, sizeof(s->name), q);
                s->halt = halt;
                s->line = this_line;
                s->after_stop = stopped;
                s->kind = pc_classify(s->name);
                cur_section = c->section_count++;
            } else {
                cur_section = -1;
            }
        } else {
            pc_entry *en;
            if (!stopped) {
                any_token = 1;
                if (!have_section || !pc_taihen_check_utf8(p)) early_zero = 1;
            }
            if (r->entry_count >= PC_MAX_ENTRIES) {
                r->entries_dropped++;
                continue;
            }
            en = &r->entries[r->entry_count++];
            memset(en, 0, sizeof(*en));
            en->cfg = which;
            en->line = this_line;
            en->section_index = cur_section;
            en->known_plugin = -1;
            en->file_present = PC_UNKNOWN;
            en->twin_present = PC_UNKNOWN;
            en->loaded = PC_UNKNOWN;
            pc_copy(en->path, sizeof(en->path), p);
            if (cur_section >= 0) {
                pc_copy(en->section, sizeof(en->section), c->sections[cur_section].name);
                en->kind = c->sections[cur_section].kind;
            } else {
                pc_copy(en->section, sizeof(en->section), "");
                en->kind = PC_SEC_OTHER;
                en->flags |= PC_F_NO_SECTION | PC_F_NEVER_LOADED;
            }
            if (stopped) en->flags |= PC_F_AFTER_LONG_LINE | PC_F_NEVER_LOADED;
            pc_entry_static_flags(en);
            c->entry_count++;
        }
    }
    (void)any_token;
    /* taihen_config_validate() == 0 means "accepted" to taiHEN (plugin.c). */
    {
        int validate = (!early_zero && !stopped) ? 1 : 0;
        c->accepted = (validate == 0);
    }
}

/* Does taiHEN's parse for `target` reach each entry? Sets `bit` in marks[]. */
static void pc_sim_target(const pc_report *r, int which, const char *target, unsigned char *marks,
                          unsigned char bit)
{
    const pc_config_info *c = &r->cfg[which];
    int rec = 0, halt = 0, s, i;
    for (s = 0; s < c->section_count; s++) {
        const pc_section *sec = &c->sections[s];
        if (sec->after_stop) break;
        if (rec && halt) break;          /* taihen_config_parse: halt point reached */
        halt = sec->halt;
        rec = (strcmp(sec->name, "ALL") == 0 && strcmp(target, "KERNEL") != 0) ||
              strcmp(target, sec->name) == 0;
        if (!rec) continue;
        for (i = c->first_entry; i < c->first_entry + c->entry_count; i++) {
            const pc_entry *e = &r->entries[i];
            if (e->section_index == s && !(e->flags & PC_F_AFTER_LONG_LINE))
                marks[i] |= bit;
        }
    }
}

void pc_simulate_loads(pc_report *r, int which, const char *title_id)
{
    unsigned char marks[PC_MAX_ENTRIES];
    pc_config_info *c = &r->cfg[which];
    int i;

    memset(marks, 0, sizeof(marks));
    pc_sim_target(r, which, "KERNEL", marks, 1);
    pc_sim_target(r, which, "main", marks, 2);
    if (title_id && title_id[0]) pc_sim_target(r, which, title_id, marks, 4);
    for (i = c->first_entry; i < c->first_entry + c->entry_count; i++) {
        pc_entry *e = &r->entries[i];
        e->loads_kernel = (marks[i] & 1) != 0;
        e->loads_shell = (marks[i] & 2) != 0;
        e->loads_self = (marks[i] & 4) != 0;
    }

    /* Is each entry reachable for its own section's target at all? */
    for (i = c->first_entry; i < c->first_entry + c->entry_count; i++) {
        pc_entry *e = &r->entries[i];
        unsigned char m[PC_MAX_ENTRIES];
        const char *target;
        if (e->section_index < 0 || e->kind == PC_SEC_OTHER) {
            e->flags |= PC_F_NEVER_LOADED;
            continue;
        }
        if (e->flags & PC_F_AFTER_LONG_LINE) continue;
        /* a name no section uses, so only *ALL matches */
        target = (e->kind == PC_SEC_ALL) ? "\x01pc-any-title" : e->section;
        memset(m, 0, sizeof(m));
        pc_sim_target(r, which, target, m, 1);
        if (!(m[i] & 1)) e->flags |= PC_F_HALTED | PC_F_NEVER_LOADED;
    }
}

/* ======================================================================== */
/* 4. SELF reader and zlib inflate                                          */
/* ======================================================================== */

static uint16_t pc_rd16(const uint8_t *p) { return (uint16_t)(p[0] | (p[1] << 8)); }
static uint32_t pc_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}
static uint64_t pc_rd64(const uint8_t *p) { return (uint64_t)pc_rd32(p) | ((uint64_t)pc_rd32(p + 4) << 32); }

/* --- inflate (RFC 1951), written from the RFC; stops once `out` is full --- */

#define PC_INF_FULL 1

typedef struct {
    const uint8_t *in;
    size_t inlen, inpos;
    uint32_t bitbuf;
    int bitcnt;
    uint8_t *out;
    size_t outlen, outpos;
} pc_inf;

typedef struct {
    short count[16];  /* number of codes of each length */
    short symbol[288];
} pc_huff;

static int pc_bits(pc_inf *s, int need)
{
    uint32_t val = s->bitbuf;
    while (s->bitcnt < need) {
        if (s->inpos >= s->inlen) return -1;
        val |= (uint32_t)s->in[s->inpos++] << s->bitcnt;
        s->bitcnt += 8;
    }
    s->bitbuf = need >= 32 ? 0 : (val >> need);
    s->bitcnt -= need;
    return (int)(val & ((need >= 32) ? 0xFFFFFFFFu : ((1u << need) - 1u)));
}

static int pc_stored(pc_inf *s)
{
    unsigned len, nlen;
    s->bitbuf = 0;   /* go to a byte boundary */
    s->bitcnt = 0;
    if (s->inpos + 4 > s->inlen) return -1;
    len = s->in[s->inpos] | (s->in[s->inpos + 1] << 8);
    nlen = s->in[s->inpos + 2] | (s->in[s->inpos + 3] << 8);
    s->inpos += 4;
    if (len != (~nlen & 0xFFFFu)) return -2;
    if (s->inpos + len > s->inlen) return -1;
    while (len--) {
        if (s->outpos >= s->outlen) return PC_INF_FULL;
        s->out[s->outpos++] = s->in[s->inpos++];
    }
    return 0;
}

/* Canonical Huffman table from code lengths. Returns 0 if complete, > 0 if
 * incomplete, < 0 if over-subscribed. */
static int pc_construct(pc_huff *h, const short *length, int n)
{
    short offs[16];
    int len, sym, left;
    for (len = 0; len < 16; len++) h->count[len] = 0;
    for (sym = 0; sym < n; sym++) h->count[length[sym]]++;
    if (h->count[0] == n) return 0;
    left = 1;
    for (len = 1; len < 16; len++) {
        left <<= 1;
        left -= h->count[len];
        if (left < 0) return left;
    }
    offs[1] = 0;
    for (len = 1; len < 15; len++) offs[len + 1] = (short)(offs[len] + h->count[len]);
    for (sym = 0; sym < n; sym++)
        if (length[sym] != 0) h->symbol[offs[length[sym]]++] = (short)sym;
    return left;
}

static int pc_decode(pc_inf *s, const pc_huff *h)
{
    int code = 0, first = 0, index = 0, len;
    for (len = 1; len < 16; len++) {
        int b = pc_bits(s, 1), count;
        if (b < 0) return -1;
        code |= b;
        count = h->count[len];
        if (code - count < first) return h->symbol[index + (code - first)];
        index += count;
        first += count;
        first <<= 1;
        code <<= 1;
    }
    return -10;
}

static int pc_codes(pc_inf *s, const pc_huff *lencode, const pc_huff *distcode)
{
    static const short lbase[29] = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31,
                                     35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
    static const short lext[29] = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2,
                                    3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
    static const short dbase[30] = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129,
                                     193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097,
                                     6145, 8193, 12289, 16385, 24577 };
    static const short dext[30] = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6,
                                    7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
    for (;;) {
        int sym = pc_decode(s, lencode);
        if (sym < 0) return sym;
        if (sym < 256) {
            if (s->outpos >= s->outlen) return PC_INF_FULL;
            s->out[s->outpos++] = (uint8_t)sym;
        } else if (sym == 256) {
            return 0;
        } else {
            int e, len, dsym;
            size_t dist;
            sym -= 257;
            if (sym >= 29) return -10;
            e = pc_bits(s, lext[sym]);
            if (e < 0) return -1;
            len = lbase[sym] + e;
            dsym = pc_decode(s, distcode);
            if (dsym < 0) return dsym;
            if (dsym >= 30) return -10;
            e = pc_bits(s, dext[dsym]);
            if (e < 0) return -1;
            dist = (size_t)dbase[dsym] + (size_t)e;
            if (dist > s->outpos) return -11;
            while (len--) {
                if (s->outpos >= s->outlen) return PC_INF_FULL;
                s->out[s->outpos] = s->out[s->outpos - dist];
                s->outpos++;
            }
        }
    }
}

static int pc_fixed(pc_inf *s)
{
    pc_huff lencode, distcode;
    short lengths[288];
    int i;
    for (i = 0; i < 144; i++) lengths[i] = 8;
    for (; i < 256; i++) lengths[i] = 9;
    for (; i < 280; i++) lengths[i] = 7;
    for (; i < 288; i++) lengths[i] = 8;
    pc_construct(&lencode, lengths, 288);
    for (i = 0; i < 30; i++) lengths[i] = 5;
    pc_construct(&distcode, lengths, 30);
    return pc_codes(s, &lencode, &distcode);
}

static int pc_dynamic(pc_inf *s)
{
    static const short order[19] = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
    pc_huff lencode, distcode;
    short lengths[320];
    int nlen, ndist, ncode, index, err, v;

    if ((v = pc_bits(s, 5)) < 0) return -1;
    nlen = v + 257;
    if ((v = pc_bits(s, 5)) < 0) return -1;
    ndist = v + 1;
    if ((v = pc_bits(s, 4)) < 0) return -1;
    ncode = v + 4;
    if (nlen > 286 || ndist > 30) return -3;

    for (index = 0; index < ncode; index++) {
        if ((v = pc_bits(s, 3)) < 0) return -1;
        lengths[order[index]] = (short)v;
    }
    for (; index < 19; index++) lengths[order[index]] = 0;
    if (pc_construct(&lencode, lengths, 19) != 0) return -4;

    index = 0;
    while (index < nlen + ndist) {
        int sym = pc_decode(s, &lencode), len = 0, rep;
        if (sym < 0) return sym;
        if (sym < 16) {
            lengths[index++] = (short)sym;
            continue;
        }
        if (sym == 16) {
            if (index == 0) return -5;
            len = lengths[index - 1];
            if ((v = pc_bits(s, 2)) < 0) return -1;
            rep = 3 + v;
        } else if (sym == 17) {
            if ((v = pc_bits(s, 3)) < 0) return -1;
            rep = 3 + v;
        } else {
            if ((v = pc_bits(s, 7)) < 0) return -1;
            rep = 11 + v;
        }
        if (index + rep > nlen + ndist) return -6;
        while (rep--) lengths[index++] = (short)len;
    }
    if (lengths[256] == 0) return -9;

    err = pc_construct(&lencode, lengths, nlen);
    if (err < 0 || (err > 0 && nlen - lencode.count[0] != 1)) return -7;
    err = pc_construct(&distcode, lengths + nlen, ndist);
    if (err < 0 || (err > 0 && ndist - distcode.count[0] != 1)) return -8;
    return pc_codes(s, &lencode, &distcode);
}

long pc_inflate_zlib(const uint8_t *in, size_t in_len, uint8_t *out, size_t out_len)
{
    pc_inf s;
    int last, type, err;
    if (in_len < 2) return -1;
    if ((in[0] & 0x0F) != 8 || (in[0] >> 4) > 7 || (((unsigned)in[0] << 8) | in[1]) % 31 != 0 ||
        (in[1] & 0x20))
        return -2; /* not zlib, or needs a preset dictionary */
    memset(&s, 0, sizeof(s));
    s.in = in + 2;
    s.inlen = in_len - 2;
    s.out = out;
    s.outlen = out_len;
    do {
        if ((last = pc_bits(&s, 1)) < 0) return -1;
        if ((type = pc_bits(&s, 2)) < 0) return -1;
        if (type == 0) err = pc_stored(&s);
        else if (type == 1) err = pc_fixed(&s);
        else if (type == 2) err = pc_dynamic(&s);
        else err = -3;
        if (err == PC_INF_FULL) return (long)s.outpos;
        if (err != 0) return err < 0 ? err : -12;
    } while (!last);
    return (long)s.outpos;
}

/* --- SELF / ELF module name ---
 * fSELF layout (vita-toolchain src/self.h): "SCE\0" header with elf_offset at
 * 0x40, phdr_offset at 0x48, section_info_offset at 0x58; one 32-byte
 * segment_info {offset, length, compression (2 = zlib), encryption (1 = yes)}
 * per program header. The module_info's place is encoded in e_entry: segment
 * index in the top 2 bits, offset inside that segment in the rest
 * (vita-toolchain sce-elf.c). module_info: u16 attr, u16 version, char name[27]. */

#define PC_SELF_HDR_READ 0x1000
#define PC_SELF_HDR_MAX  0x10000
#define PC_MAX_SEGMENT   (16u * 1024u * 1024u)

int pc_module_name_from_file(const pc_ops *ops, const char *path, char out[PC_MAX_MODNAME])
{
    uint8_t *hdr = NULL, *cbuf = NULL, *obuf = NULL;
    uint8_t mi[32];
    uint64_t elf_off = 0, phdr_off = 0, sinfo_off = 0;
    uint32_t e_entry, e_phoff, mi_off, p_offset, p_filesz, need;
    unsigned seg, e_phentsize, e_phnum;
    int n, is_self = 0, rc = PC_ERR_FORMAT, i;
    const uint8_t *eh, *ph;

    out[0] = '\0';
    if (!ops || !ops->read_at) return PC_ERR_IO;
    hdr = (uint8_t *)malloc(PC_SELF_HDR_READ);
    if (!hdr) return PC_ERR_NOMEM;
    n = ops->read_at(ops->ctx, path, 0, hdr, PC_SELF_HDR_READ);
    if (n < 0) { rc = PC_ERR_IO; goto done; }
    if (n < 0x40) goto done;

    if (hdr[0] == 'S' && hdr[1] == 'C' && hdr[2] == 'E' && hdr[3] == 0) {
        uint64_t header_len;
        if (n < 0x80) goto done;
        is_self = 1;
        header_len = pc_rd64(hdr + 0x10);
        if (header_len > (uint64_t)n && n == PC_SELF_HDR_READ && header_len <= PC_SELF_HDR_MAX) {
            /* bigger header (e.g. Sony-tool-built modules): read all of it */
            uint8_t *big = (uint8_t *)realloc(hdr, (size_t)header_len);
            if (!big) { rc = PC_ERR_NOMEM; goto done; }
            hdr = big;
            n = ops->read_at(ops->ctx, path, 0, hdr, (int)header_len);
            if (n < 0x80) { rc = n < 0 ? PC_ERR_IO : PC_ERR_FORMAT; goto done; }
        }
        elf_off = pc_rd64(hdr + 0x40);
        phdr_off = pc_rd64(hdr + 0x48);
        sinfo_off = pc_rd64(hdr + 0x58);
    } else if (!(hdr[0] == 0x7F && hdr[1] == 'E' && hdr[2] == 'L' && hdr[3] == 'F')) {
        goto done;
    }
    if (elf_off + 0x34 > (uint64_t)n) goto done;
    eh = hdr + elf_off;
    if (!(eh[0] == 0x7F && eh[1] == 'E' && eh[2] == 'L' && eh[3] == 'F') || eh[4] != 1 || eh[5] != 1)
        goto done;
    e_entry = pc_rd32(eh + 0x18);
    e_phoff = pc_rd32(eh + 0x1C);
    e_phentsize = pc_rd16(eh + 0x2A);
    e_phnum = pc_rd16(eh + 0x2C);
    if (!is_self) phdr_off = e_phoff;
    if (e_phentsize < 32 || e_phnum == 0 || e_phnum > 16) goto done;
    seg = e_entry >> 30;
    mi_off = e_entry & 0x3FFFFFFFu;
    if (seg >= e_phnum) goto done;
    if (phdr_off + (uint64_t)(seg + 1) * e_phentsize > (uint64_t)n) goto done;
    ph = hdr + phdr_off + (uint64_t)seg * e_phentsize;
    p_offset = pc_rd32(ph + 4);
    p_filesz = pc_rd32(ph + 16);
    need = mi_off + 32;
    if (mi_off > PC_MAX_SEGMENT || need > p_filesz) goto done;

    if (is_self) {
        const uint8_t *si;
        uint64_t s_off, s_len, comp, enc;
        if (sinfo_off + (uint64_t)(seg + 1) * 32 > (uint64_t)n) goto done;
        si = hdr + sinfo_off + (uint64_t)seg * 32;
        s_off = pc_rd64(si);
        s_len = pc_rd64(si + 8);
        comp = pc_rd64(si + 16);
        enc = pc_rd64(si + 24);
        if (enc == 1) { rc = PC_ERR_ENCRYPTED; goto done; }
        if (comp == 2) {
            long got;
            if (s_len < 2 || s_len > PC_MAX_SEGMENT) goto done;
            cbuf = (uint8_t *)malloc((size_t)s_len);
            obuf = (uint8_t *)malloc(need);
            if (!cbuf || !obuf) { rc = PC_ERR_NOMEM; goto done; }
            if (ops->read_at(ops->ctx, path, s_off, cbuf, (int)s_len) != (int)s_len) { rc = PC_ERR_IO; goto done; }
            got = pc_inflate_zlib(cbuf, (size_t)s_len, obuf, need);
            if (got < (long)need) { rc = PC_ERR_INFLATE; goto done; }
            memcpy(mi, obuf + mi_off, 32);
        } else {
            if (ops->read_at(ops->ctx, path, s_off + mi_off, mi, 32) != 32) { rc = PC_ERR_IO; goto done; }
        }
    } else {
        if (ops->read_at(ops->ctx, path, (uint64_t)p_offset + mi_off, mi, 32) != 32) { rc = PC_ERR_IO; goto done; }
    }

    for (i = 0; i < 27 && mi[4 + i]; i++) {
        if (mi[4 + i] < 0x20 || mi[4 + i] > 0x7E) goto done; /* not a name: wrong guess */
        out[i] = (char)mi[4 + i];
    }
    out[i] = '\0';
    rc = (i > 0) ? 0 : PC_ERR_FORMAT;
    if (rc != 0) out[0] = '\0';

done:
    free(hdr);
    free(cbuf);
    free(obuf);
    return rc;
}

/* ======================================================================== */
/* 5. checks                                                                */
/* ======================================================================== */

static int pc_exists(const pc_ops *ops, const char *path, int64_t *size)
{
    if (size) *size = -1;
    return ops->exists ? ops->exists(ops->ctx, path, size) : 0;
}

static int pc_own_has(const pc_report *r, const char *modname, const char *path)
{
    int i;
    char a[PC_MAX_PATH], b[PC_MAX_PATH];
    if (path) pc_normalize(path, a, sizeof(a));
    for (i = 0; i < r->own_module_count; i++) {
        if (modname && modname[0] && strcmp(r->own_modules[i].name, modname) == 0) return 1;
        if (path && path[0]) {
            pc_normalize(r->own_modules[i].path, b, sizeof(b));
            if (b[0] && strcmp(a, b) == 0) return 1;
        }
    }
    return 0;
}

/* Kernel module search: PC_YES/PC_NO when the API proved usable, else UNKNOWN. */
static pc_tri pc_kernel_loaded(pc_report *r, const pc_ops *ops, const char *modname, int *raw)
{
    int rc;
    *raw = 0;
    if (!modname || !modname[0] || !ops->kernel_module_search) return PC_UNKNOWN;
    rc = ops->kernel_module_search(ops->ctx, modname);
    *raw = rc;
    if (r->search_usable != PC_YES) return PC_UNKNOWN;
    return rc >= 0 ? PC_YES : PC_NO;
}

static void pc_check_entries(pc_report *r, const pc_ops *ops, unsigned flags)
{
    int i, j;
    for (i = 0; i < r->entry_count; i++) {
        pc_entry *e = &r->entries[i];
        int64_t sz;
        if (!ops->exists) {
            e->file_present = PC_UNKNOWN;
        } else if (pc_exists(ops, e->path, &sz)) {
            e->file_present = PC_YES;
        } else {
            e->file_present = PC_NO;
            e->flags |= PC_F_MISSING_FILE;
        }
        if ((e->flags & PC_F_APPLEDOUBLE) && ops->exists) {
            char twin[PC_MAX_PATH];
            const char *base = pc_basename(e->path);
            size_t dirlen = (size_t)(base - e->path);
            if (dirlen < sizeof(twin)) {
                memcpy(twin, e->path, dirlen);
                pc_copy(twin + dirlen, sizeof(twin) - dirlen, base + 2);
                e->twin_present = pc_exists(ops, twin, NULL) ? PC_YES : PC_NO;
            }
        }
        if (e->file_present == PC_YES && !(e->flags & PC_F_BAD_EXT)) {
            int rc = pc_module_name_from_file(ops, e->path, e->module_name);
            if (rc == PC_ERR_ENCRYPTED) e->flags |= PC_F_ENCRYPTED;
            else if (rc < 0) e->flags |= PC_F_NOT_MODULE;
        }
        /* loaded? */
        if (pc_is_kernel_ext(e->path) && e->module_name[0]) {
            e->loaded = pc_kernel_loaded(r, ops, e->module_name, &e->search_result);
        } else if (pc_is_user_ext(e->path)) {
            if (r->own_module_count >= 0 && pc_own_has(r, e->module_name, e->path)) {
                e->loaded = PC_YES;
            } else if (r->own_module_count >= 0 && e->loads_self && e->cfg == r->effective_cfg) {
                e->loaded = PC_NO; /* should be in this process and isn't */
            } else {
                e->loaded = PC_UNKNOWN; /* lives in SceShell or another app */
            }
            if ((flags & PC_CHECK_SEARCH_ALL) && e->module_name[0] && ops->kernel_module_search)
                e->search_result = ops->kernel_module_search(ops->ctx, e->module_name);
        }
    }

    /* duplicates, within one file */
    for (i = 0; i < r->entry_count; i++) {
        pc_entry *e = &r->entries[i];
        char ni[PC_MAX_PATH], nj[PC_MAX_PATH];
        if (e->section_index < 0) continue;
        pc_normalize(e->path, ni, sizeof(ni));
        for (j = 0; j < r->entry_count; j++) {
            const pc_entry *o = &r->entries[j];
            if (j == i || o->cfg != e->cfg || o->section_index < 0) continue;
            pc_normalize(o->path, nj, sizeof(nj));
            if (j < i && strcmp(o->section, e->section) == 0) {
                if (strcmp(ni, nj) == 0) e->flags |= PC_F_DUPLICATE;
                else if (pc_strieq(pc_basename(e->path), pc_basename(o->path))) e->flags |= PC_F_DUP_NAME;
            }
            if (e->kind == PC_SEC_TITLE && o->kind == PC_SEC_ALL && strcmp(ni, nj) == 0)
                e->flags |= PC_F_DUP_ALL;
        }
    }
}

/* --- directory scan --- */

typedef struct {
    pc_report *r;
    const char *dir;
} pc_dir_ctx;

static void pc_dir_cb(void *u, const char *name, int is_dir)
{
    pc_dir_ctx *d = (pc_dir_ctx *)u;
    pc_report *r = d->r;
    int kind = 0, i;
    if (is_dir || r->dir_note_count >= PC_MAX_DIR_NOTES) return;
    if (name[0] == '.' && name[1] == '_') {
        kind = 2;
    } else if (pc_is_kernel_ext(name) || pc_is_user_ext(name)) {
        char full[PC_MAX_PATH], nf[PC_MAX_PATH], ne[PC_MAX_PATH];
        pc_copy(full, sizeof(full), d->dir);
        pc_appendf(full, sizeof(full), "/%s", name);
        pc_normalize(full, nf, sizeof(nf));
        kind = 1;
        if (r->effective_cfg >= 0) {
            const pc_config_info *c = &r->cfg[r->effective_cfg];
            for (i = c->first_entry; i < c->first_entry + c->entry_count; i++) {
                pc_normalize(r->entries[i].path, ne, sizeof(ne));
                if (strcmp(nf, ne) == 0) { kind = 0; break; }
            }
        }
    }
    if (kind) {
        pc_dir_note *n = &r->dir_notes[r->dir_note_count++];
        pc_copy(n->dir, sizeof(n->dir), d->dir);
        pc_copy(n->name, sizeof(n->name), name);
        n->kind = kind;
    }
}

/* ======================================================================== */
/* 6. plugin verdicts and pc_check()                                        */
/* ======================================================================== */

static int pc_part_entry_ok(const pc_part_def *pd, const pc_entry *e)
{
    if (e->flags & PC_F_NEVER_LOADED) return 0;
    if (pd->kernel) return e->loads_kernel;
    if (pd->section_hint && strcmp(pd->section_hint, "main") == 0) return e->loads_shell;
    /* any user section that loads somewhere */
    return e->loads_shell || e->loads_self || e->kind == PC_SEC_TITLE || e->kind == PC_SEC_ALL;
}

static void pc_eval_plugin(pc_report *r, const pc_ops *ops, int p)
{
    const pc_plugin_def *def = &pc_plugins[p];
    pc_plugin_status *st = &r->plugins[p];
    int k, i, n_ok = 0, n_listed = 0, n_kernel = 0, n_kernel_no = 0;
    pc_tri running = PC_UNKNOWN;

    memset(st, 0, sizeof(*st));
    for (k = 0; k < def->part_count; k++) {
        const pc_part_def *pd = &def->parts[k];
        pc_part_status *ps = &st->parts[k];
        int best = -1, best_score = -1;

        ps->entry_index = -1;
        ps->listed = r->effective_cfg >= 0 ? PC_NO : PC_UNKNOWN;
        ps->listed_ok = ps->listed;
        ps->file_present = PC_UNKNOWN;
        ps->loaded = PC_UNKNOWN;

        if (r->effective_cfg >= 0 && r->cfg[r->effective_cfg].accepted) {
            const pc_config_info *c = &r->cfg[r->effective_cfg];
            for (i = c->first_entry; i < c->first_entry + c->entry_count; i++) {
                pc_entry *e = &r->entries[i];
                int score;
                if (!pc_strieq(pc_basename(e->path), pd->file)) continue;
                e->known_plugin = p;
                score = pc_part_entry_ok(pd, e) * 2 + (e->file_present == PC_YES);
                if (score > best_score) { best = i; best_score = score; }
            }
        } else if (r->effective_cfg >= 0) {
            ps->listed = ps->listed_ok = PC_NO; /* taiHEN rejected the file */
        }

        if (best >= 0) {
            pc_entry *e = &r->entries[best];
            ps->entry_index = best;
            ps->listed = PC_YES;
            ps->listed_ok = pc_part_entry_ok(pd, e) ? PC_YES : PC_NO;
            ps->file_present = e->file_present;
            pc_copy(ps->found_path, sizeof(ps->found_path), e->path);
            pc_copy(ps->module_name, sizeof(ps->module_name), e->module_name[0] ? e->module_name : (pd->module ? pd->module : ""));
            ps->loaded = e->loaded;
            ps->search_result = e->search_result;
        } else {
            static const char *const dirs[] = { "ur0:tai/", "ux0:tai/" };
            int d;
            for (d = 0; d < 2; d++) {
                char path[PC_MAX_PATH];
                snprintf(path, sizeof(path), "%s%s", dirs[d], pd->file);
                if (ops->exists && pc_exists(ops, path, NULL)) {
                    ps->file_present = PC_YES;
                    pc_copy(ps->found_path, sizeof(ps->found_path), path);
                    pc_module_name_from_file(ops, path, ps->module_name);
                    break;
                }
            }
            if (ops->exists && ps->file_present != PC_YES) ps->file_present = PC_NO;
            if (!ps->module_name[0] && pd->module) pc_copy(ps->module_name, sizeof(ps->module_name), pd->module);
        }

        /* loaded state when the entry didn't settle it */
        if (ps->loaded == PC_UNKNOWN) {
            if (pd->kernel) {
                ps->loaded = pc_kernel_loaded(r, ops, ps->module_name, &ps->search_result);
            } else if (r->own_module_count >= 0 && pc_own_has(r, ps->module_name, ps->found_path)) {
                ps->loaded = PC_YES;
            }
        }
        if (pd->module && ps->module_name[0] && strcmp(pd->module, ps->module_name) != 0)
            pc_appendf(st->note, sizeof(st->note), "%s%s has module name '%s', source says '%s'.",
                       st->note[0] ? " " : "", pd->file, ps->module_name, pd->module);

        if (ps->listed == PC_YES) n_listed++;
        if (ps->listed_ok == PC_YES && ps->file_present != PC_NO) n_ok++;
        if (pd->kernel) {
            n_kernel++;
            if (ps->loaded == PC_NO) n_kernel_no++;
        }
        if (ps->loaded == PC_YES) running = PC_YES;

        /* evidence text */
        pc_appendf(st->evidence, sizeof(st->evidence), "%s%s: ", k ? "; " : "", pd->file);
        if (ps->loaded == PC_YES)
            pc_appendf(st->evidence, sizeof(st->evidence), "%s '%s' loaded",
                       pd->kernel ? "kernel module" : "module", ps->module_name);
        else if (ps->loaded == PC_NO)
            pc_appendf(st->evidence, sizeof(st->evidence), "%s '%s' not loaded",
                       pd->kernel ? "kernel module" : "module", ps->module_name);
        else if (ps->listed != PC_YES && ps->file_present != PC_YES)
            pc_appendf(st->evidence, sizeof(st->evidence), "not listed, no file");
        else if (!pd->kernel)
            pc_appendf(st->evidence, sizeof(st->evidence), "loads into SceShell or other apps, not visible from here");
        else if (!ps->module_name[0])
            pc_appendf(st->evidence, sizeof(st->evidence), "module name unknown (file unreadable)");
        else
            pc_appendf(st->evidence, sizeof(st->evidence), "kernel search unusable");
    }
    if (running != PC_YES && n_kernel > 0 && n_kernel_no == n_kernel) running = PC_NO;

    /* effects, used when the module query can't settle it */
    if (p == PC_PLUGIN_PSVSHELLPLUS) {
        int rep = r->clocks[0], meas = r->cpu_measured_mhz;
        if (meas > 0 && rep > 0 && meas * 100 > rep * 108) {
            pc_appendf(st->evidence, sizeof(st->evidence), "; CPU measured %d MHz vs %d reported", meas, rep);
            if (running == PC_UNKNOWN) running = PC_YES;
        }
        for (i = 0; pc_other_overclockers[i]; i++) {
            int j;
            if (r->effective_cfg < 0) break;
            for (j = r->cfg[r->effective_cfg].first_entry;
                 j < r->cfg[r->effective_cfg].first_entry + r->cfg[r->effective_cfg].entry_count; j++) {
                if (pc_strieq(pc_basename(r->entries[j].path), pc_other_overclockers[i]) &&
                    r->entries[j].loads_kernel) {
                    pc_appendf(st->note, sizeof(st->note), "%s%s also configured (conflicts).",
                               st->note[0] ? " " : "", pc_other_overclockers[i]);
                    break;
                }
            }
        }
    } else if (p == PC_PLUGIN_CAPUNLOCKER && running == PC_UNKNOWN && r->core3_allowed != PC_UNKNOWN) {
        running = r->core3_allowed;
        pc_appendf(st->evidence, sizeof(st->evidence), "; 4th-core thread %s",
                   r->core3_allowed == PC_YES ? "allowed" : "refused");
    }

    st->running = running;
    st->installed = (n_ok == def->part_count) ? PC_YES : PC_NO;
    if (r->effective_cfg < 0) st->installed = PC_NO;

    if (running == PC_YES) {
        if (n_listed == 0) st->state = PC_STATE_RUNNING_NOT_LISTED;
        else if (n_ok == def->part_count) st->state = PC_STATE_RUNNING;
        else st->state = PC_STATE_PARTIAL;
    } else if (n_ok == def->part_count) {
        st->state = (running == PC_NO) ? PC_STATE_INSTALLED_NOT_RUNNING : PC_STATE_INSTALLED;
    } else if (n_listed == 0) {
        st->state = PC_STATE_NOT_INSTALLED;
    } else {
        st->state = PC_STATE_PARTIAL;
    }
}

static const char *const pc_cfg_paths[PC_CFG_COUNT] = { "ux0:tai/config.txt", "ur0:tai/config.txt" };

int pc_check(pc_report *r, const pc_ops *ops_in, unsigned flags)
{
    pc_ops defops;
    const pc_ops *ops = ops_in;
    char *buf;
    int which, i;

    if (!ops) {
        pc_default_ops(&defops);
        ops = &defops;
    }
    memset(r, 0, sizeof(*r));
    r->effective_cfg = -1;
    r->cpu_measured_mhz = -1;
    r->core3_allowed = PC_UNKNOWN;
    r->search_usable = PC_UNKNOWN;
    r->own_module_count = -1;
    for (which = 0; which < PC_CFG_COUNT; which++) {
        r->cfg[which].path = pc_cfg_paths[which];
        r->cfg[which].nul_offset = -1;
    }

    if (ops->get_title_id && ops->get_title_id(ops->ctx, r->title_id, sizeof(r->title_id)) < 0)
        r->title_id[0] = '\0';
    if (ops->read_clocks && ops->read_clocks(ops->ctx, r->clocks) >= 0) {
        r->clocks_read = 1;
        r->clocks_above_stock = r->clocks[0] > PC_STOCK_MAX_CPU || r->clocks[1] > PC_STOCK_MAX_BUS ||
                                r->clocks[2] > PC_STOCK_MAX_GPU || r->clocks[3] > PC_STOCK_MAX_XBAR;
    }

    /* 1. config files: read-only */
    buf = (char *)malloc(PC_CONFIG_MAX_BYTES);
    for (which = 0; which < PC_CFG_COUNT && buf; which++) {
        pc_config_info *c = &r->cfg[which];
        int64_t sz = -1;
        int n;
        c->exists = pc_exists(ops, c->path, &sz);
        if (!c->exists || !ops->read_at) {
            c->first_entry = r->entry_count;
            continue;
        }
        n = ops->read_at(ops->ctx, c->path, 0, buf, PC_CONFIG_MAX_BYTES);
        if (n < 0) {
            c->first_entry = r->entry_count;
            continue;
        }
        c->read_ok = 1;
        c->bytes = sz >= 0 ? (int)sz : n;
        c->truncated = sz > PC_CONFIG_MAX_BYTES;
        pc_parse_config(r, which, buf, n);
        c->size_4k_multiple = c->bytes > 0 && (c->bytes % 4096) == 0;
    }
    free(buf);
    /* taiHEN opens ux0 first and uses it if the open succeeds (plugin.c) */
    if (r->cfg[PC_CFG_UX0].exists) r->effective_cfg = PC_CFG_UX0;
    else if (r->cfg[PC_CFG_UR0].exists) r->effective_cfg = PC_CFG_UR0;
    if (r->effective_cfg >= 0) r->cfg[r->effective_cfg].effective = 1;
    for (which = 0; which < PC_CFG_COUNT; which++)
        if (r->cfg[which].read_ok) pc_simulate_loads(r, which, r->title_id);

    /* 2. what's loaded: kernel search controls, then this process's modules */
    if (ops->kernel_module_search) {
        r->search_taihen = ops->kernel_module_search(ops->ctx, "taihen");
        r->search_henkaku = ops->kernel_module_search(ops->ctx, "HENkaku");
        r->search_bogus = ops->kernel_module_search(ops->ctx, "ShepherdNoSuchModule");
        /* controls: taiHEN's and HENkaku's own kernel modules must be visible
         * (any homebrew app runs under them), a made-up name must not */
        r->search_usable = ((r->search_taihen >= 0 || r->search_henkaku >= 0) && r->search_bogus < 0)
                               ? PC_YES : PC_UNKNOWN;
    }
    if (ops->list_own_modules) {
        r->own_module_count = ops->list_own_modules(ops->ctx, r->own_modules, PC_MAX_OWN_MODULES);
        if (r->own_module_count < 0) r->own_module_count = -1;
    }

    /* 3. effects */
    if ((flags & PC_CHECK_CORE3) && ops->try_core3_thread) {
        r->core3_result = ops->try_core3_thread(ops->ctx);
        r->core3_allowed = r->core3_result >= 0 ? PC_YES : PC_NO;
    }
    if ((flags & PC_CHECK_MEASURE_CPU) && ops->measure_cpu_mhz)
        r->cpu_measured_mhz = ops->measure_cpu_mhz(ops->ctx);

    /* 4. per-line checks, then directories, then verdicts */
    pc_check_entries(r, ops, flags);
    if ((flags & PC_CHECK_SCAN_DIRS) && ops->list_dir) {
        static const char *const dirs[] = { "ur0:tai", "ux0:tai" };
        for (i = 0; i < 2; i++) {
            pc_dir_ctx d;
            d.r = r;
            d.dir = dirs[i];
            ops->list_dir(ops->ctx, dirs[i], pc_dir_cb, &d);
        }
    }
    for (i = 0; i < PC_PLUGIN_COUNT; i++) pc_eval_plugin(r, ops, i);

    return (r->effective_cfg >= 0 && r->cfg[r->effective_cfg].read_ok) ? 0 : -1;
}

unsigned pc_recommended_missing(const pc_report *r)
{
    unsigned mask = 0;
    int i;
    for (i = 0; i < PC_PLUGIN_COUNT; i++) {
        pc_state s = r->plugins[i].state;
        if (!pc_plugins[i].recommended) continue;
        if (s == PC_STATE_RUNNING || s == PC_STATE_RUNNING_NOT_LISTED || s == PC_STATE_INSTALLED) continue;
        mask |= 1u << i;
    }
    return mask;
}

/* ======================================================================== */
/* 7. report writer                                                         */
/* ======================================================================== */

/* Paths go out in double quotes; '"', '\\' and non-printables as \xNN. */
static const char *pc_esc(const char *in, char *out, size_t n)
{
    size_t o = 0;
    for (; *in && o + 5 < n; in++) {
        unsigned char ch = (unsigned char)*in;
        if (ch < 0x20 || ch > 0x7E || ch == '"' || ch == '\\') {
            snprintf(out + o, n - o, "\\x%02X", ch);
            o += 4;
        } else {
            out[o++] = (char)ch;
        }
    }
    out[o] = '\0';
    return out;
}

static const char *pc_cfg_tag(int which) { return which == PC_CFG_UX0 ? "ux0" : "ur0"; }

void pc_write_report(const pc_report *r, void (*emit)(void *u, const char *line), void *u)
{
    char line[1600], esc[1100], fl[300];
    int i, k;

#define PC_EMIT(...) do { snprintf(line, sizeof(line), __VA_ARGS__); emit(u, line); } while (0)

    PC_EMIT("RESULT title_id=%s", r->title_id[0] ? r->title_id : "?");
    if (r->clocks_read)
        PC_EMIT("RESULT clocks_reported cpu=%d bus=%d gpu=%d xbar=%d above_stock=%d",
                r->clocks[0], r->clocks[1], r->clocks[2], r->clocks[3], r->clocks_above_stock);
    else
        PC_EMIT("RESULT clocks_reported unavailable");
    if (r->cpu_measured_mhz > 0 && r->clocks[0] > 0)
        PC_EMIT("RESULT cpu_measured mhz=%d reported=%d ratio=%d.%02d", r->cpu_measured_mhz, r->clocks[0],
                r->cpu_measured_mhz / r->clocks[0], (r->cpu_measured_mhz * 100 / r->clocks[0]) % 100);
    else
        PC_EMIT("RESULT cpu_measured not_measured");

    for (i = 0; i < PC_CFG_COUNT; i++) {
        const pc_config_info *c = &r->cfg[i];
        PC_EMIT("RESULT config file=%s exists=%d read=%d effective=%d accepted=%d bytes=%d lines=%d "
                "sections=%d entries=%d bom=%d crlf=%d nul_at=%d stop_line=%d size_4k_multiple=%d truncated=%d",
                c->path, c->exists, c->read_ok, c->effective, c->read_ok ? c->accepted : 0, c->bytes, c->lines,
                c->section_count, c->entry_count, c->has_bom, c->crlf, c->nul_offset, c->stop_line,
                c->size_4k_multiple, c->truncated);
    }
    if (r->entries_dropped) PC_EMIT("RESULT entries_dropped=%d", r->entries_dropped);

    PC_EMIT("RESULT module_search usable=%s taihen=0x%08X henkaku=0x%08X bogus=0x%08X",
            pc_tri_name(r->search_usable), (unsigned)r->search_taihen, (unsigned)r->search_henkaku,
            (unsigned)r->search_bogus);
    PC_EMIT("RESULT own_modules count=%d", r->own_module_count);
    for (i = 0; i < r->own_module_count; i++)
        PC_EMIT("RESULT own_module name=%s path=\"%s\"", r->own_modules[i].name[0] ? r->own_modules[i].name : "?",
                pc_esc(r->own_modules[i].path, esc, sizeof(esc)));
    if (r->core3_allowed != PC_UNKNOWN)
        PC_EMIT("RESULT core3_thread result=0x%08X allowed=%s", (unsigned)r->core3_result, pc_tri_name(r->core3_allowed));
    else
        PC_EMIT("RESULT core3_thread not_tested");

    for (i = 0; i < r->entry_count; i++) {
        const pc_entry *e = &r->entries[i];
        char loads[32] = "";
        if (e->loads_kernel) pc_appendf(loads, sizeof(loads), "%skernel", loads[0] ? "+" : "");
        if (e->loads_shell) pc_appendf(loads, sizeof(loads), "%sshell", loads[0] ? "+" : "");
        if (e->loads_self) pc_appendf(loads, sizeof(loads), "%sself", loads[0] ? "+" : "");
        if (!loads[0]) pc_copy(loads, sizeof(loads), "-");
        PC_EMIT("RESULT entry cfg=%s line=%d section=%s%s kind=%s path=\"%s\" file=%s module=%s loads=%s "
                "loaded=%s search=0x%08X plugin=%s flags=%s",
                pc_cfg_tag(e->cfg), e->line, (e->section_index >= 0 && r->cfg[e->cfg].sections[e->section_index].halt) ? "!" : "",
                e->section_index >= 0 ? e->section : "(none)", pc_section_kind_name(e->kind),
                pc_esc(e->path, esc, sizeof(esc)), pc_tri_name(e->file_present),
                e->module_name[0] ? e->module_name : "?", loads, pc_tri_name(e->loaded),
                (unsigned)e->search_result, e->known_plugin >= 0 ? pc_plugins[e->known_plugin].name : "-",
                pc_flags_str(e->flags, fl, sizeof(fl)));
    }
    /* one line per problem, so they're easy to find */
    for (i = 0; i < r->entry_count; i++) {
        const pc_entry *e = &r->entries[i];
        size_t f;
        for (f = 0; f < sizeof(pc_flag_names) / sizeof(pc_flag_names[0]); f++) {
            if (!(e->flags & pc_flag_names[f].bit)) continue;
            if (pc_flag_names[f].bit == PC_F_APPLEDOUBLE)
                PC_EMIT("RESULT flag %s cfg=%s line=%d path=\"%s\" real_file_present=%s", pc_flag_names[f].name,
                        pc_cfg_tag(e->cfg), e->line, pc_esc(e->path, esc, sizeof(esc)), pc_tri_name(e->twin_present));
            else
                PC_EMIT("RESULT flag %s cfg=%s line=%d path=\"%s\"", pc_flag_names[f].name, pc_cfg_tag(e->cfg),
                        e->line, pc_esc(e->path, esc, sizeof(esc)));
        }
    }
    for (i = 0; i < PC_CFG_COUNT; i++) {
        const pc_config_info *c = &r->cfg[i];
        if (!c->read_ok) continue;
        if (!c->accepted)
            PC_EMIT("RESULT flag CONFIG_REJECTED cfg=%s (no section or plugin lines: taiHEN loads nothing from it)", pc_cfg_tag(i));
        if (c->has_bom) PC_EMIT("RESULT flag CONFIG_BOM cfg=%s", pc_cfg_tag(i));
        if (c->stop_line) PC_EMIT("RESULT flag CONFIG_LONG_LINE cfg=%s line=%d (taiHEN stops reading here)", pc_cfg_tag(i), c->stop_line);
        if (c->nul_offset >= 0) PC_EMIT("RESULT flag CONFIG_NUL cfg=%s offset=%d (taiHEN stops reading here)", pc_cfg_tag(i), c->nul_offset);
        if (c->size_4k_multiple) PC_EMIT("RESULT flag CONFIG_SIZE_4K cfg=%s bytes=%d", pc_cfg_tag(i), c->bytes);
        if (c->truncated) PC_EMIT("RESULT flag CONFIG_TRUNCATED cfg=%s (only the first %d bytes checked)", pc_cfg_tag(i), PC_CONFIG_MAX_BYTES);
        for (k = 0; k < c->section_count; k++)
            if (c->sections[k].kind == PC_SEC_OTHER)
                PC_EMIT("RESULT flag UNKNOWN_SECTION_NAME cfg=%s line=%d section=\"%s\"", pc_cfg_tag(i),
                        c->sections[k].line, pc_esc(c->sections[k].name, esc, sizeof(esc)));
        if (!c->effective && c->exists && r->effective_cfg == PC_CFG_UX0 && i == PC_CFG_UR0)
            PC_EMIT("RESULT note ur0_config_ignored (ux0:tai/config.txt exists, so taiHEN never reads ur0:tai/config.txt)");
    }
    for (i = 0; i < r->dir_note_count; i++) {
        const pc_dir_note *n = &r->dir_notes[i];
        PC_EMIT("RESULT %s path=\"%s/%s\"", n->kind == 2 ? "appledouble_file" : "unlisted_plugin_file", n->dir,
                pc_esc(n->name, esc, sizeof(esc)));
    }

    for (i = 0; i < PC_PLUGIN_COUNT; i++) {
        const pc_plugin_status *st = &r->plugins[i];
        const pc_plugin_def *def = &pc_plugins[i];
        PC_EMIT("RESULT plugin name=%s state=%s installed=%s running=%s recommended=%d evidence=\"%s\"%s%s%s",
                def->name, pc_state_name(st->state), pc_tri_name(st->installed), pc_tri_name(st->running),
                def->recommended, pc_esc(st->evidence, esc, sizeof(esc)), st->note[0] ? " note=\"" : "",
                st->note[0] ? st->note : "", st->note[0] ? "\"" : "");
        for (k = 0; k < def->part_count; k++) {
            const pc_part_status *ps = &st->parts[k];
            const pc_entry *e = ps->entry_index >= 0 ? &r->entries[ps->entry_index] : NULL;
            PC_EMIT("RESULT plugin_part plugin=%s file=%s listed=%s listed_ok=%s section=%s line=%d path=\"%s\" "
                    "file_present=%s module=%s loaded=%s search=0x%08X",
                    def->name, def->parts[k].file, pc_tri_name(ps->listed), pc_tri_name(ps->listed_ok),
                    e ? (e->section_index >= 0 ? e->section : "(none)") : "-", e ? e->line : 0,
                    pc_esc(ps->found_path, esc, sizeof(esc)), pc_tri_name(ps->file_present),
                    ps->module_name[0] ? ps->module_name : "?", pc_tri_name(ps->loaded), (unsigned)ps->search_result);
        }
    }
    {
        unsigned m = pc_recommended_missing(r);
        char names[128] = "";
        for (i = 0; i < PC_PLUGIN_COUNT; i++)
            if (m & (1u << i)) pc_appendf(names, sizeof(names), "%s%s", names[0] ? "," : "", pc_plugins[i].name);
        PC_EMIT("RESULT recommended_missing=%s", names[0] ? names : "none");
    }
#undef PC_EMIT
}

/* ======================================================================== */
/* 8. Vita backend                                                          */
/* ======================================================================== */

#if defined(__vita__)

#include <psp2/appmgr.h>
#include <psp2/io/dirent.h>
#include <psp2/io/fcntl.h>
#include <psp2/io/stat.h>
#include <psp2/kernel/cpu.h>
#include <psp2/kernel/modulemgr.h>
#include <psp2/kernel/processmgr.h>
#include <psp2/kernel/threadmgr.h>
#include <psp2/power.h>
#include <psp2/vshbridge.h>

static int pcv_read_at(void *ctx, const char *path, uint64_t off, void *buf, int len)
{
    SceUID fd;
    int total = 0;
    (void)ctx;
    fd = sceIoOpen(path, SCE_O_RDONLY, 0); /* read-only, always */
    if (fd < 0) return fd;
    if (off) {
        SceOff pos = sceIoLseek(fd, (SceOff)off, SCE_SEEK_SET);
        if (pos < 0) {
            sceIoClose(fd);
            return (int)pos;
        }
    }
    while (total < len) {
        int n = sceIoRead(fd, (char *)buf + total, (SceSize)(len - total));
        if (n < 0) {
            sceIoClose(fd);
            return n;
        }
        if (n == 0) break;
        total += n;
    }
    sceIoClose(fd);
    return total;
}

static int pcv_exists(void *ctx, const char *path, int64_t *size_out)
{
    SceIoStat st;
    (void)ctx;
    memset(&st, 0, sizeof(st));
    if (sceIoGetstat(path, &st) < 0) return 0;
    if (size_out) *size_out = (int64_t)st.st_size;
    return 1;
}

static int pcv_list_dir(void *ctx, const char *dir, void (*cb)(void *u, const char *name, int is_dir), void *u)
{
    SceUID d;
    SceIoDirent ent;
    (void)ctx;
    d = sceIoDopen(dir);
    if (d < 0) return d;
    memset(&ent, 0, sizeof(ent));
    while (sceIoDread(d, &ent) > 0) {
        cb(u, ent.d_name, SCE_S_ISDIR(ent.d_stat.st_mode));
        memset(&ent, 0, sizeof(ent));
    }
    sceIoDclose(d);
    return 0;
}

static int pcv_kernel_search(void *ctx, const char *name)
{
    int buf[2] = { 0, 0 }; /* 8-byte out buffer, per vitasdk's vshbridge.h */
    (void)ctx;
    return _vshKernelSearchModuleByName(name, buf);
}

static int pcv_own_modules(void *ctx, pc_module *out, int max)
{
    SceUID ids[128];
    SceSize num = 128, i;
    int n = 0, rc;
    (void)ctx;
    rc = sceKernelGetModuleList(0xFF, ids, &num);
    if (rc < 0) return rc;
    for (i = 0; i < num && n < max; i++) {
        SceKernelModuleInfo info;
        memset(&info, 0, sizeof(info));
        info.size = sizeof(info);
        if (sceKernelGetModuleInfo(ids[i], &info) < 0) continue;
        pc_copy(out[n].name, sizeof(out[n].name), info.module_name);
        pc_copy(out[n].path, sizeof(out[n].path), info.path);
        n++;
    }
    return n;
}

static int pcv_title_id(void *ctx, char *out, int len)
{
    (void)ctx;
    memset(out, 0, (size_t)len);
    return sceAppMgrAppParamGetString(0, 12, out, (SceSize)len); /* 12 = title id */
}

static int pcv_read_clocks(void *ctx, int out[4])
{
    (void)ctx;
    out[0] = scePowerGetArmClockFrequency();
    out[1] = scePowerGetBusClockFrequency();
    out[2] = scePowerGetGpuClockFrequency();
    out[3] = scePowerGetGpuXbarClockFrequency();
    return 0;
}

/* 128 dependent ADDs per iteration: one cycle each on the Cortex-A9, so the
 * loop runs at ~128 cycles per iteration whatever scePower says. */
static uint64_t pcv_spin(uint32_t iters)
{
    uint32_t acc = 0;
    uint64_t t0 = sceKernelGetProcessTimeWide(), t1;
    __asm__ volatile(
        "1:\n\t"
        ".rept 128\n\t"
        "add %1, %1, #1\n\t"
        ".endr\n\t"
        "subs %0, %0, #1\n\t"
        "bne 1b\n\t"
        : "+r"(iters), "+r"(acc)
        :
        : "cc");
    t1 = sceKernelGetProcessTimeWide();
    return t1 - t0;
}

static int pcv_measure_cpu(void *ctx)
{
    const uint32_t iters = 40000; /* 5.12 M cycles: ~15 ms at 333 MHz */
    uint64_t best = 0;
    int i;
    (void)ctx;
    pcv_spin(1000); /* warm up the instruction cache */
    for (i = 0; i < 7; i++) {
        uint64_t us = pcv_spin(iters);
        if (us > 0 && (best == 0 || us < best)) best = us; /* fastest run had the fewest interruptions */
    }
    if (best == 0) return -1;
    return (int)(((uint64_t)iters * 128u + best / 2) / best);
}

static int pcv_core3_entry(SceSize args, void *argp)
{
    (void)args;
    (void)argp;
    return 0;
}

static int pcv_core3(void *ctx)
{
    SceUID th;
    (void)ctx;
    /* created, never started, deleted at once */
    th = sceKernelCreateThread("pc_core3", pcv_core3_entry, 0x10000100, 0x4000, 0, SCE_KERNEL_CPU_MASK_SYSTEM, NULL);
    if (th < 0) return th;
    sceKernelDeleteThread(th);
    return 0;
}

void pc_default_ops(pc_ops *ops)
{
    memset(ops, 0, sizeof(*ops));
    ops->read_at = pcv_read_at;
    ops->exists = pcv_exists;
    ops->list_dir = pcv_list_dir;
    ops->kernel_module_search = pcv_kernel_search;
    ops->list_own_modules = pcv_own_modules;
    ops->get_title_id = pcv_title_id;
    ops->read_clocks = pcv_read_clocks;
    ops->measure_cpu_mhz = pcv_measure_cpu;
    ops->try_core3_thread = pcv_core3;
}

#else

void pc_default_ops(pc_ops *ops)
{
    memset(ops, 0, sizeof(*ops));
}

#endif
