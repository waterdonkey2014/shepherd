/*
 * plugincheck: which taiHEN plugins are installed, and which are running.
 *
 * Standalone C99, no engine dependencies. On the Vita it uses only vitasdk
 * stubs (SceIofilemgr, SceKernelModulemgr, SceVshBridge, ScePower, SceAppMgr,
 * SceKernelThreadMgr). The config parser, SELF reader and report writer are
 * portable and are unit-tested on Linux (tests/).
 *
 * Read-only: every file is opened with SCE_O_RDONLY. Nothing is written,
 * renamed, loaded, unloaded or hooked. The only side effect is creating (and
 * deleting, without starting) one thread for the 4th-core test, which is
 * optional (PC_CHECK_CORE3).
 *
 * Typical use (engine loading screen):
 *
 *     static pc_report rep;              // ~120 KiB, keep it off the stack
 *     pc_check(&rep, NULL, PC_CHECK_DEFAULT);
 *     unsigned missing = pc_recommended_missing(&rep);
 *     if (missing & (1u << PC_PLUGIN_CAPUNLOCKER)) show_hint_capunlocker();
 *
 * See plugin-check/NOTES.md for what each check can and cannot prove.
 */
#ifndef SHEPHERD_PLUGINCHECK_H
#define SHEPHERD_PLUGINCHECK_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define PC_LIB_VERSION "1.0"

#define PC_MAX_ENTRIES      160   /* plugin lines kept, both config files together */
#define PC_MAX_SECTIONS     64    /* per config file */
#define PC_MAX_PATH         256   /* taiHEN's own line limit is 255 chars */
#define PC_MAX_SECTION_NAME 64
#define PC_MAX_MODNAME      28    /* module_info name is 27 chars + NUL */
#define PC_MAX_OWN_MODULES  96
#define PC_MAX_DIR_NOTES    64
#define PC_CONFIG_MAX_BYTES (64 * 1024)

/* Three-valued answer: "can't tell" is a real outcome on the Vita. */
typedef enum { PC_NO = 0, PC_YES = 1, PC_UNKNOWN = -1 } pc_tri;

/* The two config files taiHEN knows. ux0 is tried first; if it opens, it is
 * the only one used (taiHEN plugin.c, plugin_load_config). */
enum { PC_CFG_UX0 = 0, PC_CFG_UR0 = 1, PC_CFG_COUNT = 2 };

typedef enum {
    PC_SEC_KERNEL = 0,  /* *KERNEL: loaded into the kernel at boot */
    PC_SEC_ALL,         /* *ALL: every user process, including SceShell */
    PC_SEC_MAIN,        /* *main: SceShell (LiveArea) */
    PC_SEC_TITLE,       /* *ABCD12345: one app or system app */
    PC_SEC_OTHER        /* anything else: taiHEN never matches it */
} pc_section_kind;

/* Per-line problems (bitmask in pc_entry.flags). */
#define PC_F_MISSING_FILE    (1u << 0)  /* the path does not exist */
#define PC_F_APPLEDOUBLE     (1u << 1)  /* file name starts with "._" (macOS metadata twin) */
#define PC_F_DUPLICATE       (1u << 2)  /* same path listed earlier in the same section */
#define PC_F_DUP_NAME        (1u << 3)  /* same file name listed earlier in the same section, other folder */
#define PC_F_DUP_ALL         (1u << 4)  /* also listed under *ALL, so this title loads it twice */
#define PC_F_WRONG_SECTION   (1u << 5)  /* .skprx outside *KERNEL, or .suprx inside *KERNEL */
#define PC_F_UNKNOWN_SECTION (1u << 6)  /* section name taiHEN never matches (e.g. "*kernel") */
#define PC_F_INLINE_HASH     (1u << 7)  /* '#' after the path: taiHEN keeps it as part of the path */
#define PC_F_NO_DEVICE       (1u << 8)  /* no "dev0:" prefix */
#define PC_F_NOT_MODULE      (1u << 9)  /* file exists but is not a readable SELF/ELF module */
#define PC_F_BAD_EXT         (1u << 10) /* not .skprx / .suprx */
#define PC_F_NEVER_LOADED    (1u << 11) /* taiHEN's parse never loads it (see the other flags for why) */
#define PC_F_ENCRYPTED       (1u << 12) /* SELF segment is encrypted: module name can't be read */
#define PC_F_AFTER_LONG_LINE (1u << 13) /* after a line of 256+ chars: taiHEN stops reading there */
#define PC_F_NO_SECTION      (1u << 14) /* before the first "*SECTION" line (or hidden by a BOM): ignored */
#define PC_F_HALTED          (1u << 15) /* cut off by a "*!" halt section earlier in the file */

typedef struct {
    int cfg;                          /* PC_CFG_UX0 / PC_CFG_UR0 */
    int line;                         /* 1-based, as a text editor counts */
    int section_index;                /* into pc_config_info.sections */
    char section[PC_MAX_SECTION_NAME];
    pc_section_kind kind;
    char path[PC_MAX_PATH];
    uint32_t flags;                   /* PC_F_* */
    /* What taiHEN's own parser would do with this line (only meaningful for
     * the effective config, and only if that file is valid): */
    uint8_t loads_kernel;             /* loaded into the kernel at boot */
    uint8_t loads_shell;              /* loaded into SceShell (*main / *ALL) */
    uint8_t loads_self;               /* loaded into this app (*ALL / *<our title id>) */
    pc_tri file_present;
    pc_tri twin_present;              /* for "._x": does "x" exist next to it? */
    char module_name[PC_MAX_MODNAME]; /* read from the file's module info; "" if unknown */
    pc_tri loaded;                    /* is that module loaded now (see NOTES.md) */
    int search_result;                /* raw result of the query used, 0 if none */
    int known_plugin;                 /* pc_plugin_id, or -1 */
} pc_entry;

typedef struct {
    char name[PC_MAX_SECTION_NAME];
    int halt;                         /* written as "*!NAME" */
    int line;
    int after_stop;                   /* after a line taiHEN can't read: never seen */
    pc_section_kind kind;
} pc_section;

typedef struct {
    const char *path;                 /* "ux0:tai/config.txt" / "ur0:tai/config.txt" */
    int exists;
    int read_ok;
    int bytes;                        /* file size, or bytes read */
    int truncated;                    /* bigger than PC_CONFIG_MAX_BYTES */
    int effective;                    /* this is the file taiHEN uses */
    /* taiHEN's validator (taihen-parser) has an inverted UTF-8 test, and taiHEN
     * inverts its result too, so in practice it accepts any file that has at
     * least one section or plugin line, and rejects one that has none (then no
     * plugins load at all). Mirrored exactly; see NOTES.md. */
    int accepted;
    int stop_line;                    /* line where taiHEN's lexer gives up (256+ chars), 0 if none */
    int has_bom;                      /* UTF-8 BOM at the start: hides the first line from taiHEN */
    int nul_offset;                   /* -1, or offset of a NUL byte (taiHEN stops reading there) */
    int size_4k_multiple;             /* size is a non-zero multiple of 4096: taiHEN's buffer then
                                         has no terminating NUL (it reads past the end) */
    int crlf;                         /* Windows line endings (harmless, reported for info) */
    int lines;
    int first_entry, entry_count;     /* range in pc_report.entries */
    pc_section sections[PC_MAX_SECTIONS];
    int section_count;
} pc_config_info;

/* Plugins the engine cares about. */
typedef enum {
    PC_PLUGIN_PSVSHELLPLUS = 0,  /* overclock, GrapheneCt */
    PC_PLUGIN_CAPUNLOCKER,       /* 4th core etc., GrapheneCt */
    PC_PLUGIN_WIFITURBO,         /* online play; source not found, see NOTES.md */
    PC_PLUGIN_VVNZRUNNER,        /* Venezia, GrapheneCt */
    PC_PLUGIN_COUNT
} pc_plugin_id;

#define PC_MAX_PARTS 2

typedef enum {
    PC_STATE_UNKNOWN = 0,           /* not enough information */
    PC_STATE_NOT_INSTALLED,         /* not listed in the effective config, not loaded */
    PC_STATE_PARTIAL,               /* some parts listed / file missing / wrong section */
    PC_STATE_INSTALLED,             /* listed and present; running could not be determined */
    PC_STATE_INSTALLED_NOT_RUNNING, /* listed and present, but not loaded (reboot? load failed?) */
    PC_STATE_RUNNING,               /* listed and loaded */
    PC_STATE_RUNNING_NOT_LISTED     /* loaded, but not in the effective config (edited since boot?) */
} pc_state;

typedef struct {
    const char *file;           /* expected file name */
    const char *module;         /* module name from the plugin's own source, NULL if unknown */
    int kernel;                 /* 1: belongs under *KERNEL */
    const char *section_hint;   /* "KERNEL", "main", or NULL (any user section) */
} pc_part_def;

typedef struct {
    const char *name;           /* "PSVshellPlus" */
    const char *purpose;        /* one line for the loading screen */
    int recommended;            /* part of kit 12's recommended list */
    int part_count;
    pc_part_def parts[PC_MAX_PARTS];
} pc_plugin_def;

typedef struct {
    pc_tri listed;              /* in the effective config at all */
    pc_tri listed_ok;           /* ...in a section where taiHEN will load it as intended */
    int entry_index;            /* best matching entry, -1 if none */
    pc_tri file_present;
    char found_path[PC_MAX_PATH]; /* where the file is (listed path, or ur0:tai/ux0:tai if unlisted) */
    char module_name[PC_MAX_MODNAME];
    pc_tri loaded;
    int search_result;
} pc_part_status;

typedef struct {
    pc_state state;
    pc_tri installed;
    pc_tri running;
    pc_part_status parts[PC_MAX_PARTS];
    char evidence[256];               /* how running was decided, plain English */
    char note[128];                   /* extra, e.g. "original PSVshell also configured" */
} pc_plugin_status;

typedef struct {
    char name[PC_MAX_MODNAME];
    char path[PC_MAX_PATH];
} pc_module;

typedef struct {
    char dir[16];
    char name[PC_MAX_PATH];
    int kind;                   /* 1 = plugin file not in the effective config, 2 = "._" file */
} pc_dir_note;

/* Device access. pc_check(NULL ops) uses the Vita implementation; tests pass fakes.
 * Every callback is optional except read_at/exists; a NULL one means "can't". */
typedef struct {
    void *ctx;
    /* read up to len bytes at offset off; returns bytes read or < 0 */
    int (*read_at)(void *ctx, const char *path, uint64_t off, void *buf, int len);
    /* 1 if the path exists (file or dir), 0 if not; *size_out gets the size if non-NULL */
    int (*exists)(void *ctx, const char *path, int64_t *size_out);
    /* call cb for each entry in dir; returns < 0 if the dir can't be opened */
    int (*list_dir)(void *ctx, const char *dir,
                    void (*cb)(void *u, const char *name, int is_dir), void *u);
    /* kernel module by module name: >= 0 (UID) if loaded, < 0 otherwise */
    int (*kernel_module_search)(void *ctx, const char *module_name);
    /* modules loaded in this process; returns count or < 0 */
    int (*list_own_modules)(void *ctx, pc_module *out, int max);
    /* our title id, e.g. "SHPP00004"; returns < 0 if unknown */
    int (*get_title_id)(void *ctx, char *out, int len);
    /* scePower read-back in MHz: cpu, bus, gpu (ES4), gpu xbar */
    int (*read_clocks)(void *ctx, int out[4]);
    /* measured ARM clock in MHz by timing a dependent-add loop, < 0 if unavailable */
    int (*measure_cpu_mhz)(void *ctx);
    /* try to create (not start) a thread on the 4th core; returns the raw result */
    int (*try_core3_thread)(void *ctx);
} pc_ops;

typedef struct {
    char title_id[16];
    pc_config_info cfg[PC_CFG_COUNT];
    int effective_cfg;           /* PC_CFG_UX0 / PC_CFG_UR0, or -1 if neither exists */
    pc_entry entries[PC_MAX_ENTRIES];
    int entry_count;
    int entries_dropped;         /* lines beyond PC_MAX_ENTRIES */

    /* Kernel module search (SceVshBridge _vshKernelSearchModuleByName) and its
     * controls: "taihen" or "HENkaku" must be found, a made-up name must not. */
    pc_tri search_usable;
    int search_taihen, search_henkaku, search_bogus;

    pc_module own_modules[PC_MAX_OWN_MODULES];
    int own_module_count;        /* < 0: query failed */

    int clocks[4];               /* cpu, bus, gpu, xbar (MHz), 0 if not read */
    int clocks_read;
    int clocks_above_stock;      /* any read-back above the stock maximum (444/222/222/166) */
    int cpu_measured_mhz;        /* < 0 if not measured */
    int core3_result;            /* raw result of the 4th-core thread test */
    pc_tri core3_allowed;

    pc_dir_note dir_notes[PC_MAX_DIR_NOTES];
    int dir_note_count;

    pc_plugin_status plugins[PC_PLUGIN_COUNT];
} pc_report;

/* pc_check flags */
#define PC_CHECK_MEASURE_CPU (1u << 0)  /* time a loop to get the real ARM clock (~0.1 s) */
#define PC_CHECK_CORE3       (1u << 1)  /* 4th-core thread test (CapUnlocker effect) */
#define PC_CHECK_SCAN_DIRS   (1u << 2)  /* list ur0:tai and ux0:tai for unlisted and "._" files */
#define PC_CHECK_SEARCH_ALL  (1u << 3)  /* also run the kernel search for user plugins (probe only) */
#define PC_CHECK_DEFAULT     (PC_CHECK_MEASURE_CPU | PC_CHECK_CORE3 | PC_CHECK_SCAN_DIRS)

/* Stock clock limits for apps (MHz). */
#define PC_STOCK_MAX_CPU  444
#define PC_STOCK_MAX_BUS  222
#define PC_STOCK_MAX_GPU  222
#define PC_STOCK_MAX_XBAR 166

/* The table of plugins of interest. */
extern const pc_plugin_def pc_plugins[PC_PLUGIN_COUNT];

/* Fill in the Vita implementation (on other platforms every callback is NULL). */
void pc_default_ops(pc_ops *ops);

/* Run every check. ops may be NULL (Vita default). Returns 0, or < 0 if no
 * config file could be read at all. The report is always filled as far as possible. */
int pc_check(pc_report *r, const pc_ops *ops, unsigned flags);

/* Bitmask (1u << pc_plugin_id) of recommended plugins that are not running
 * (state other than RUNNING / RUNNING_NOT_LISTED). A plugin whose running state
 * can't be determined counts as missing only if it isn't installed either. */
unsigned pc_recommended_missing(const pc_report *r);

/* Write the report as text lines ("RESULT ..."), one emit() call per line, no newline. */
void pc_write_report(const pc_report *r, void (*emit)(void *u, const char *line), void *u);

const char *pc_state_name(pc_state s);
const char *pc_tri_name(pc_tri t);
const char *pc_section_kind_name(pc_section_kind k);
/* Space-separated flag names into buf, "-" if none. */
const char *pc_flags_str(uint32_t flags, char *buf, size_t len);

/* ---- Lower-level pieces, exposed for tests and for reuse ---- */

/* Parse one config text exactly as taiHEN's lexer/validator does, appending
 * entries to r->entries. text need not be NUL-terminated. */
void pc_parse_config(pc_report *r, int which, const char *text, int len);

/* Mark loads_kernel / loads_shell / loads_self from taiHEN's section rules. */
void pc_simulate_loads(pc_report *r, int which, const char *title_id);

/* Read the module name from a SELF (fSELF) or ELF module file. Returns 0 on
 * success, PC_ERR_* on failure. */
#define PC_ERR_IO        (-1)
#define PC_ERR_FORMAT    (-2)
#define PC_ERR_ENCRYPTED (-3)
#define PC_ERR_INFLATE   (-4)
#define PC_ERR_NOMEM     (-5)
int pc_module_name_from_file(const pc_ops *ops, const char *path, char out[PC_MAX_MODNAME]);

/* zlib (RFC 1950/1951) decoder that stops after out_len bytes. Returns the
 * number of bytes produced (== out_len, or the whole stream if shorter), or < 0. */
long pc_inflate_zlib(const uint8_t *in, size_t in_len, uint8_t *out, size_t out_len);

#ifdef __cplusplus
}
#endif

#endif /* SHEPHERD_PLUGINCHECK_H */
