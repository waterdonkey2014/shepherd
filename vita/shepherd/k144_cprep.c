/* SHEPHERD kit 14.4, track cprep (vita/notes/kit14-4-cprep.md): the world pass's drawing prep in native C.
 *
 * Engine code, game-neutral: it reads the ENGINE's own records (the renderer / GameObject / transform records, the transform memo, the
 * world-pass cache, the sprite / texture / material records, the sorting-group stamps) and writes the pass's draw items. No game method is
 * translated here and nothing in this file knows a scene, a type of the game or an asset.
 *
 * What it replaces: Render/SceneRenderer.cs DrawWorld's walk over one renderer after another, as kit 14.3's SceneRenderer.K143Prep.cs split it
 * (Peek: one record's reads made WITHOUT any write; PrepApply: the walk's own steps with the answer). shepgl_k144_walk does both for a run of
 * consecutive walk-list records and stops at the first record whose reading would write anything (a memo not current, a cache not filled, a
 * lookup, a load, a mesh, a sprite shape = game code): the managed walk reads that record itself, exactly as before, and calls again for the
 * next. Nothing runs between a record's reads and its apply here, so no re-check is needed (kit 14.3 re-checked because it read a whole chunk
 * ahead of game code).
 *
 * How it reads managed records: the caller (Render/SceneRenderer.K144CPrep.cs) measures every field offset on the running runtime (CoreCLR on
 * the Mac, Mono on the Vita: an object reference points at the word that identifies its class, fields at fixed offsets from it), self-tests
 * them, and calls this file through a call WITHOUT a GC transition: the thread stays in the runtime's cooperative state, so no collection
 * can start (and no object can move) until the call returns. Only non-reference fields of managed objects are ever written here (ints and
 * floats: the activeInHierarchy stamps, the transform memo's validation epoch, the sorting groups' first sequence numbers, the draw item's
 * numbers); every reference the pass's items need is stored by the managed caller afterwards (its write barrier), from this file's index list.
 *
 * Float rules (charter rule 13): the frustum test and the sort depth are the managed code's single-precision operations in the same order
 * (SceneRenderer.BoxOutside, Um.SqrDist). Built with -fno-fast-math -ffp-contract=off, no NEON float (the Vita object is checked for FMA / NEON
 * float instructions by the build). Bit-identical answers are tested by SHEPHERD_K144_CPREP=check (every record's answer against the walk's).
 *
 * The sort (shepgl_k144_sort): see the section further down.
 *
 * Exports are named shepgl_k144_*: vita/shepherd/build.sh's static P/Invoke table takes a GL build's shepgl_* symbols as they are (and lets a
 * build without the GL host leave them unanswered: the engine then finds no native prep and walks as before).
 */
#include <stdint.h>
#include <stddef.h>
#include <string.h>

#define SHP_K144_API 4

/* ---- the layout table (ints measured by the managed side; the same order as SceneRenderer.K144CPrep.cs's L* constants) ---- */
enum {
    L_API, L_PTRSIZE,
    L_O_DESTROYED, L_O_PTR, L_O_MANAGED,
    L_C_GO, L_C_AH,
    L_G_COMPONENTS, L_G_ACTIVE, L_G_LAYER, L_G_SCENE,
    L_LIST_ITEMS, L_ARR_DATA, L_ARR_LEN,
    L_R_PROPSVER, L_R_WC,
    L_T_PARENT, L_T_MEMO, L_T_SORTGROUP,
    L_M_VER, L_M_WVSELF, L_M_WVPARENTVER, L_M_WV, L_M_WVEPOCH, L_M_WVPARENT, L_M_LTWKEY, L_M_POSKEY, L_M_LTW, L_M_POS,
    L_W_VER, L_W_VALID, L_W_KIND, L_W_EN, L_W_SPLIVE, L_W_HASCOL, L_W_FX, L_W_FY, L_W_MANAGED, L_W_SV, L_W_SP, L_W_NS, L_W_COL, L_W_SHARED,
    L_W_M0, L_W_MAT, L_W_MATSET, L_W_SHNAME, L_W_BLEND, L_W_ORDER, L_W_LAYER, L_W_LAYFN, L_W_LAYN,
    L_S_TEXTURE, L_S_VERTICES, L_S_UV, L_S_TRIANGLES, L_S_CULLOF, L_S_CULLMIN, L_S_CULLMAX,
    L_X_LOADED, L_MAT_SHADER, L_SH_NAME, L_U_CACHEDPTR, L_LR_MEMO, L_LR_EPOCH,
    L_SG_SEQ, L_SG_STAMP, L_SG_CHAIN,
    L_I_SIZE, L_I_LAYER, L_I_ORDER, L_I_DIST, L_I_SEQ, L_I_MESH, L_I_FX, L_I_FY, L_I_COL, L_I_BLEND, L_I_LW,
    L_I_GROUPS, L_I_R, L_SG_LAYER, L_SG_ORDER, L_SG_DIST, L_W_PASSIDX,
    L_MX,                   /* 12 ints: Matrix4x4's m[row][col] byte offsets, rows 0..2 */
    L_COUNT = L_MX + 12
};

/* ---- the call's context (SceneRenderer.K144CPrep.cs CwCtx: the same fields in the same order) ---- */
typedef struct shp_k144_ctx {
    void **list;            /* the walk list's records (object references; the array is pinned by the caller) */
    const int32_t *pos;     /* each record's place in the registry snapshot */
    uint8_t *items;         /* the pass's draw items (WItem[]: element 0) */
    int32_t *fix;           /* out: 2 ints per item made: the record's walk index, 1 = it sorts inside a SortingGroup */
    int32_t *p2;            /* the active list being built: its snapshot places (int[]) */
    int32_t *addq;          /* out: the walk index of each record added to the active list being built (the caller stores the reference) */
    const float *fp, *fpa;  /* the pass's frustum planes (a, b, c, d) x 6 and their |a|, |b|, |c| */
    void *vt_renderer, *vt_transform, *vt_sprite, *vt_lazyref, *vt_sgroup;   /* the class words of the sealed record classes */
    void *str_default, *str_empty, *layfn;                                  /* "Sprites/Default", "", the sorting-layer function */
    int64_t writes, live_epoch;      /* the transform write counter, the loader's live epoch */
    int64_t ah_hits, ah_walks;       /* in / out: the activeInHierarchy stamp counters */
    int32_t mask, groups, sg_stamp, hier_epoch, layn, flags;
    int32_t b2, n2, cap2;            /* the active list being built: on, its length (in / out), its capacity */
    int32_t in_mask, no_scene, inactive, n, seq, culled, item_cap;   /* in / out: the walk's counters; the items' capacity */
    int32_t nfix, nadd;              /* out */
    int32_t why;                     /* out: why the run stopped before its end */
    float camx, camy, camz;
    int32_t dry;                     /* =check: 1 = nothing is written to any managed object or list (the answer for ONE record) */
    int32_t dry_kind, dry_grp_writes, dry_has_group, dry_stale;   /* out (dry): the record's kind, the group stamps it would set */
    void *dry_ns, *dry_mat, *dry_chain;                           /* out (dry): the item's records, as addresses */
    int64_t st_records, st_handled, st_stamped, st_chain_links;   /* out, added to: the row's counters */
} shp_k144_ctx;

#define F_STAMP 1          /* validate-and-stamp the transform memo's epoch as the getter does (off: read only) */
#define F_SHAPES 2         /* SpriteShapes.On */
#define F_RESOLVE 4
#define F_PREFETCH 16      /* the records a few places ahead are preloaded into the cache (reads and preload hints only: no answer changes) */
#define F_NEG 8            /* Mac negative control: one bit of every 64th item's sort depth flipped (the gates must FAIL) */        /* Conv.ResolveRef != null and no RenderCheck: a LazyRef's memo may answer */

/* why a run stopped (1..15: kit 14.3's reasons, the same numbers) */
enum { W_NONE = 0, W_NOCACHE = 2, W_KIND = 3, W_MESH = 5, W_SHAPE = 7, W_SPRITE = 8, W_TEX = 9, W_GEOM = 10, W_LTW = 11, W_BOUNDS = 12, W_KEPT = 13, W_POS = 14,
       W_ITEMCAP = 16, W_LISTCAP = 17, W_NOTRENDERER = 18, W_STAMP = 19, W_TRANSFORM = 20 };

enum { K_MAIN = 0, K_NOTCOMP = 1, K_NOGO = 2, K_NOSCENE = 3, K_INACTIVE = 4, K_MASK = 5, K_DISABLED = 6, K_OTHER = 7, K_SPRITE = 8 };

#define PTR(o, off) (*(void *const *)((const char *)(o) + (off)))
#define I32(o, off) (*(const int32_t *)((const char *)(o) + (off)))
#define U32(o, off) (*(const uint32_t *)((const char *)(o) + (off)))
#define U16(o, off) (*(const uint16_t *)((const char *)(o) + (off)))
#define I64(o, off) (*(const int64_t *)((const char *)(o) + (off)))
#define U8(o, off) (*(const uint8_t *)((const char *)(o) + (off)))
#define F32(o, off) (*(const float *)((const char *)(o) + (off)))
#define VT(o) (*(void *const *)(o))

typedef struct slot {
    int kind, why, stale, act, culled, fx, fy;
    const void *tr, *ns, *mat, *grp;
    const float *col;        /* 4 floats (the cache's colour, or white) */
    const float *lw;         /* the memo's world matrix (16 floats) */
    uint32_t blend; float slayer, sorder, dist;
} slot;

static const float k_white[4] = { 1.0f, 1.0f, 1.0f, 1.0f };

/* NTransform.PeekStamp: what WorldStamp would return, or -1 when it would make or stamp a memo with a NEW value. With F_STAMP a link found
 * unchanged gets the getter's own validation write (WvEpoch = the write counter: WorldStampFull's last line, the same value). */
static int64_t peek_stamp(const int32_t *L, shp_k144_ctx *c, const void *t)
{
    void *m = PTR(t, L[L_T_MEMO]);
    if (!m) return -1;
    if (I64(m, L[L_M_WVEPOCH]) == c->writes) return I64(m, L[L_M_WV]);
    c->st_chain_links++;
    const void *p = PTR(t, L[L_T_PARENT]); int64_t pv = 0;
    if (p) { pv = peek_stamp(L, c, p); if (pv < 0) return -1; }
    if (I64(m, L[L_M_WVSELF]) != I64(m, L[L_M_VER]) || PTR(m, L[L_M_WVPARENT]) != p || I64(m, L[L_M_WVPARENTVER]) != pv) return -1;
    if ((c->flags & F_STAMP) && !c->dry) { *(int64_t *)((char *)m + L[L_M_WVEPOCH]) = c->writes; c->st_stamped++; }
    return I64(m, L[L_M_WV]);
}

/* SceneRenderer.Bound(n, u): the record is alive and the managed object still points at its block */
static inline int bound(const int32_t *L, const void *n, const void *u)
{
    if (U8(n, L[L_O_DESTROYED])) return 0;
    void *p = PTR(n, L[L_O_PTR]);
    return p != NULL && PTR(u, L[L_U_CACHEDPTR]) == p;
}

/* SceneRenderer.BoxOutside (the HotCfg path): the same single-precision operations in the same order */
static int box_outside(const int32_t *L, const shp_k144_ctx *c, const float *lw, float mnx, float mny, float mnz, float mxx, float mxy, float mxz)
{
    const int32_t *X = L + L_MX;
#define M(r, cc) (*(const float *)((const char *)lw + X[(r) * 4 + (cc)]))
#define ABS0(x) ((x) < 0.0f ? -(x) : (x))
    float cx = (mnx + mxx) * 0.5f, cy = (mny + mxy) * 0.5f, cz = (mnz + mxz) * 0.5f, ex = (mxx - mnx) * 0.5f, ey = (mxy - mny) * 0.5f, ez = (mxz - mnz) * 0.5f;
    float wx = M(0, 0) * cx + M(0, 1) * cy + M(0, 2) * cz + M(0, 3), wy = M(1, 0) * cx + M(1, 1) * cy + M(1, 2) * cz + M(1, 3), wz = M(2, 0) * cx + M(2, 1) * cy + M(2, 2) * cz + M(2, 3);
    float hx = ABS0(M(0, 0)) * ex + ABS0(M(0, 1)) * ey + ABS0(M(0, 2)) * ez, hy = ABS0(M(1, 0)) * ex + ABS0(M(1, 1)) * ey + ABS0(M(1, 2)) * ez, hz = ABS0(M(2, 0)) * ex + ABS0(M(2, 1)) * ey + ABS0(M(2, 2)) * ez;
    const float *fp = c->fp, *fa = c->fpa;
    for (int k = 0, j = 0; k < 24; k += 4, j += 3) {
        float a = fp[k], b = fp[k + 1], cc = fp[k + 2];
        if (a * wx + b * wy + cc * wz + fp[k + 3] + fa[j] * hx + fa[j + 1] * hy + fa[j + 2] * hz < 0.0f) return 1;
    }
    return 0;
#undef M
#undef ABS0
}

/* One record's reads, as the walk makes them, without any write but the memo validation stamp (SceneRenderer.Peek). */
static void peek(const int32_t *L, shp_k144_ctx *c, const void *o, slot *s)
{
    memset(s, 0, sizeof *s);   /* (kind K_MAIN, no reason, not stale, no group) */
    if (!o) { s->kind = K_NOTCOMP; return; }
    if (VT(o) != c->vt_renderer) { s->why = W_NOTRENDERER; return; }   /* (another record class: the managed walk's own type tests) */
    if (U8(o, L[L_O_DESTROYED])) { s->kind = K_NOTCOMP; return; }
    const void *go = PTR(o, L[L_C_GO]);
    if (!go) { s->kind = K_NOGO; return; }
    if (I32(go, L[L_G_SCENE]) == 0) { s->kind = K_NOSCENE; return; }
    /* go.Transform = (NTransform)go.Components[0] */
    const void *comps = PTR(go, L[L_G_COMPONENTS]); const void *arr = comps ? PTR(comps, L[L_LIST_ITEMS]) : NULL;
    const void *tr = arr && I32(arr, L[L_ARR_LEN]) > 0 ? PTR(arr, L[L_ARR_DATA]) : NULL;
    if (!tr || VT(tr) != c->vt_transform) { s->why = W_TRANSFORM; return; }
    s->tr = tr;
    int32_t e = c->hier_epoch, st = I32(tr, L[L_C_AH]); int act;
    if ((st >> 1) == e) act = st & 1;
    else {   /* (a stale stamp: the chain's walk, as ChainActive computes it; the apply stamps it) */
        s->stale = 1; act = 1;
        for (const void *t = tr; t; t = PTR(t, L[L_T_PARENT])) {
            const void *g = PTR(t, L[L_C_GO]);
            if (!g) { s->why = W_TRANSFORM; return; }
            if (!U8(g, L[L_G_ACTIVE])) { act = 0; break; }
        }
    }
    s->act = act;
    if (!act) { s->kind = K_INACTIVE; return; }
    int32_t layer = I32(go, L[L_G_LAYER]);
    if ((c->mask & (int32_t)(1u << (layer & 31))) == 0) { s->kind = K_MASK; return; }
    const void *wc = PTR(o, L[L_R_WC]);
    if (!wc) { s->why = W_NOCACHE; return; }
    /* WCache.PeekKindEnabled */
    uint32_t valid = U16(wc, L[L_W_VALID]);
    if (PTR(wc, L[L_W_MANAGED]) != PTR(o, L[L_O_MANAGED]) || I32(wc, L[L_W_VER]) != I32(o, L[L_R_PROPSVER]) || !(valid & 1)) { s->why = W_KIND; return; }
    if (!U8(wc, L[L_W_EN])) { s->kind = K_DISABLED; return; }
    int kind = U8(wc, L[L_W_KIND]);
    if (kind != 1) {
        if (kind == 0 || (kind == 3 && !(c->flags & F_SHAPES))) s->kind = K_OTHER;
        else s->why = kind == 2 ? W_MESH : W_SHAPE;
        return;
    }
    /* WCache.PeekSprite */
    const void *sp = PTR(wc, L[L_W_SP]), *ns = PTR(wc, L[L_W_NS]), *mat = PTR(wc, L[L_W_MAT]), *sh = PTR(wc, L[L_W_SHARED]);
    const void *m0 = sh && I32(sh, L[L_ARR_LEN]) > 0 ? PTR(sh, L[L_ARR_DATA]) : NULL;
    if ((valid & (2 | 4 | 8 | 16)) != (2 | 4 | 8 | 16)) { s->why = W_SPRITE; return; }
    if (U8(wc, L[L_W_SPLIVE])) {   /* (a LazyRef sprite: its memo when current, LazyRef.Peek) */
        const void *lr = PTR(wc, L[L_W_SV]);
        if (!lr || VT(lr) != c->vt_lazyref || !(c->flags & F_RESOLVE)) { s->why = W_SPRITE; return; }
        const void *u = PTR(lr, L[L_LR_MEMO]);
        if (I64(lr, L[L_LR_EPOCH]) != c->live_epoch || !u || VT(u) != c->vt_sprite) { s->why = W_SPRITE; return; }
        sp = u;
    }
    if (!sp) { s->why = W_SPRITE; return; }
    if (!(ns && PTR(ns, L[L_O_MANAGED]) == sp && bound(L, ns, sp))) { s->why = W_SPRITE; return; }
    if (!(sh && U8(wc, L[L_W_MATSET]) && m0 == PTR(wc, L[L_W_M0]) && (!m0 || (mat && bound(L, mat, m0))))) { s->why = W_SPRITE; return; }
    const void *t = PTR(ns, L[L_S_TEXTURE]); const void *tm;
    if (!(t && U8(t, L[L_X_LOADED]) && (tm = PTR(t, L[L_O_MANAGED])) != NULL && bound(L, t, tm))) { s->why = W_TEX; return; }
    const void *vs = PTR(ns, L[L_S_VERTICES]);
    if (!vs || !PTR(ns, L[L_S_UV]) || !PTR(ns, L[L_S_TRIANGLES])) { s->why = W_GEOM; return; }
    /* NTransform.PeekLocalToWorld */
    int64_t k = peek_stamp(L, c, tr); const void *m = PTR(tr, L[L_T_MEMO]);
    if (k < 0 || I64(m, L[L_M_LTWKEY]) != k) { s->why = W_LTW; return; }
    const float *lw = (const float *)((const char *)m + L[L_M_LTW]);
    int fx = U8(wc, L[L_W_FX]) != 0, fy = U8(wc, L[L_W_FY]) != 0, culled = 0;
    if (I32(vs, L[L_ARR_LEN]) > 0) {   /* SpriteOutside, its bounds memo current */
        if (PTR(ns, L[L_S_CULLOF]) != vs) { s->why = W_BOUNDS; return; }
        float mnx = F32(ns, L[L_S_CULLMIN]), mny = F32(ns, L[L_S_CULLMIN] + 4), mxx = F32(ns, L[L_S_CULLMAX]), mxy = F32(ns, L[L_S_CULLMAX] + 4);
        float x0 = fx ? -mxx : mnx, x1 = fx ? -mnx : mxx, y0 = fy ? -mxy : mny, y1 = fy ? -mny : mxy;
        culled = box_outside(L, c, lw, x0, y0, 0.0f, x1, y1, 0.0f);
    }
    if (!culled) {
        /* WCache.PeekKept */
        const void *shd = mat ? PTR(mat, L[L_MAT_SHADER]) : NULL;
        const void *sn = mat ? (shd ? PTR(shd, L[L_SH_NAME]) : NULL) : c->str_default;   /* mat?.ShaderName ?? "Sprites/Default"; ShaderName = Shader?.ShaderName ?? "" */
        if (mat && !sn) sn = c->str_empty;
        if (!(sn == PTR(wc, L[L_W_SHNAME]) && (valid & (32 | 64)) == (32 | 64) && PTR(wc, L[L_W_LAYFN]) == c->layfn && I32(wc, L[L_W_LAYN]) == c->layn)) { s->why = W_KEPT; return; }
        s->blend = U32(wc, L[L_W_BLEND]); s->slayer = F32(wc, L[L_W_LAYER]); s->sorder = F32(wc, L[L_W_ORDER]);
        /* NTransform.PeekPosition (the same stamp: nothing was written since) */
        if (I64(m, L[L_M_POSKEY]) != k) { s->why = W_POS; return; }
        const float *p = (const float *)((const char *)m + L[L_M_POS]);
        float x = p[0] - c->camx, y = p[1] - c->camy, z = p[2] - c->camz;
        s->dist = x * x + y * y + z * z;   /* Um.SqrDist */
    }
    if (c->groups) {   /* MemberOf(tr) */
        const void *g = PTR(tr, L[L_T_SORTGROUP]);
        s->grp = g && VT(g) == c->vt_sgroup && I32(g, L[L_SG_STAMP]) == c->sg_stamp ? g : NULL;
    }
    s->ns = ns; s->mat = mat; s->col = U8(wc, L[L_W_HASCOL]) ? (const float *)((const char *)wc + L[L_W_COL]) : k_white;
    s->fx = fx; s->fy = fy; s->lw = lw; s->culled = culled;
    s->kind = K_SPRITE;
}

/* The records the walk will read a few places from now, asked into the cache ahead of their turn. A world renderer's reads touch ~20 cache
 * lines spread over ~10 records (the renderer record, its GameObject, the component list and its array, the transform record and its memo,
 * the world-pass cache, the sprite / texture / material records); on the Cortex-A9 (no hardware prefetcher worth the name, a missed line
 * ~270 ns: kit #9's measurement) reading them one after another waits for each in turn. Each record ahead gets one more hop of its chain
 * per step, so the loads here read lines an earlier step already asked for. Only loads of fields the walk itself reads (after the same
 * class-word tests) and preload hints (which never fault and change nothing): the walk's answers cannot depend on it.
 * SHEPHERD_K144_CPREP_PREFETCH=0 = none. */
#define PLD(p) __builtin_prefetch((p), 0, 3)
static inline const void *ahead(const shp_k144_ctx *c, int32_t q, int32_t to) { const void *o = q < to ? c->list[q] : NULL; return o && VT(o) == c->vt_renderer ? o : NULL; }
static inline void prefetch_ahead(const int32_t *L, const shp_k144_ctx *c, int32_t q, int32_t to)
{
    const void *o, *go, *wc, *x, *y;
    if (q + 8 < to && (o = c->list[q + 8]) != NULL) { PLD(o); PLD((const char *)o + 32); }                 /* the renderer record */
    if ((o = ahead(c, q + 7, to)) != NULL) {                                                                 /* its GameObject, its cache */
        if ((go = PTR(o, L[L_C_GO])) != NULL) { PLD(go); PLD((const char *)go + 32); }
        if ((wc = PTR(o, L[L_R_WC])) != NULL) { PLD(wc); PLD((const char *)wc + 32); PLD((const char *)wc + 64); }
    }
    if ((o = ahead(c, q + 6, to)) != NULL) {                                                                 /* the component list; the sprite and material records */
        if ((go = PTR(o, L[L_C_GO])) != NULL && (x = PTR(go, L[L_G_COMPONENTS])) != NULL) PLD(x);
        if ((wc = PTR(o, L[L_R_WC])) != NULL) {
            if ((x = PTR(wc, L[L_W_NS])) != NULL) { PLD(x); PLD((const char *)x + 32); PLD((const char *)x + 64); PLD((const char *)x + 96); }
            if ((x = PTR(wc, L[L_W_MAT])) != NULL) PLD(x);
            if ((x = PTR(wc, L[L_W_SP])) != NULL) PLD(x);
        }
    }
    if ((o = ahead(c, q + 5, to)) != NULL) {                                                                 /* the list's array; the texture record */
        if ((go = PTR(o, L[L_C_GO])) != NULL && (x = PTR(go, L[L_G_COMPONENTS])) != NULL && (y = PTR(x, L[L_LIST_ITEMS])) != NULL) PLD(y);
        if ((wc = PTR(o, L[L_R_WC])) != NULL && (x = PTR(wc, L[L_W_NS])) != NULL && (y = PTR(x, L[L_S_TEXTURE])) != NULL) { PLD(y); PLD((const char *)y + 32); }
    }
    if ((o = ahead(c, q + 4, to)) != NULL) {                                                                 /* the transform record */
        if ((go = PTR(o, L[L_C_GO])) != NULL && (x = PTR(go, L[L_G_COMPONENTS])) != NULL && (y = PTR(x, L[L_LIST_ITEMS])) != NULL && I32(y, L[L_ARR_LEN]) > 0
            && (x = PTR(y, L[L_ARR_DATA])) != NULL) { PLD(x); PLD((const char *)x + 32); PLD((const char *)x + 64); PLD((const char *)x + 96); PLD((const char *)x + 128); }
    }
    if ((o = ahead(c, q + 3, to)) != NULL) {                                                                 /* the transform's memo: its keys, its matrix, its position */
        if ((go = PTR(o, L[L_C_GO])) != NULL && (x = PTR(go, L[L_G_COMPONENTS])) != NULL && (y = PTR(x, L[L_LIST_ITEMS])) != NULL && I32(y, L[L_ARR_LEN]) > 0
            && (x = PTR(y, L[L_ARR_DATA])) != NULL && VT(x) == c->vt_transform && (y = PTR(x, L[L_T_MEMO])) != NULL) {
            PLD(y); PLD((const char *)y + 32); PLD((const char *)y + 64); PLD((const char *)y + L[L_M_LTW]); PLD((const char *)y + L[L_M_LTW] + 32); PLD((const char *)y + L[L_M_POS]);
        }
    }
}

/* NTransform.Compute: this link's answer at epoch e, stamped (the parent's stamp when it has one) */
static int chain_compute(const int32_t *L, shp_k144_ctx *c, void *t, int32_t e)
{
    int v = U8(PTR(t, L[L_C_GO]), L[L_G_ACTIVE]) != 0;
    void *p = PTR(t, L[L_T_PARENT]);
    if (v && p) { int32_t ps = I32(p, L[L_C_AH]); v = (ps >> 1) == e ? (ps & 1) : chain_compute(L, c, p, e); }
    *(int32_t *)((char *)t + L[L_C_AH]) = (int32_t)((uint32_t)e << 1) | (v ? 1 : 0); c->ah_walks++;
    return v;
}

/* The walk's steps for records [from, to) of the list, in order (SceneRenderer.PrepApply with every answer fresh). Returns the index of the
 * first record NOT handled (to = all were): c->why says why -- the managed walk reads that record itself. */
int32_t shepgl_k144_walk(const int32_t *L, shp_k144_ctx *c, int32_t from, int32_t to)
{
    slot s; int32_t q = from;
    c->why = W_NONE; c->nfix = 0; c->nadd = 0;
    if (L[L_API] != SHP_K144_API || L[L_PTRSIZE] != (int32_t)sizeof(void *)) { c->why = -1; return from; }
    int pf = (c->flags & F_PREFETCH) != 0;
    for (; q < to; q++) {
        const void *o = c->list[q];
        if (pf) prefetch_ahead(L, c, q, to);
        peek(L, c, o, &s);
        if (c->dry) { c->dry_kind = s.kind; c->dry_stale = s.stale; }
        if (s.kind == K_MAIN) { c->why = s.why; break; }
        /* (everything that can still refuse the record comes before its first step) */
        int add2 = c->b2 && s.kind != K_NOTCOMP && s.kind != K_NOSCENE && s.kind != K_INACTIVE;
        if (add2 && c->n2 >= c->cap2) { c->why = W_LISTCAP; break; }
        if (s.kind == K_SPRITE && !s.culled && c->n >= c->item_cap) { c->why = W_ITEMCAP; break; }
        c->st_handled++;
        if (s.kind == K_NOTCOMP) continue;
        if (s.kind == K_NOGO) { if (add2) { if (!c->dry) { c->p2[c->n2] = c->pos[q]; c->addq[c->nadd] = q; } c->n2++; c->nadd++; } continue; }
        if (s.kind == K_NOSCENE) { c->no_scene++; continue; }
        if (s.stale) {
            if (!c->dry) {
                int v = chain_compute(L, c, (void *)s.tr, c->hier_epoch);
                if (v != s.act) { c->st_handled--; c->why = W_STAMP; break; }   /* (cannot happen: nothing ran in between; the managed walk then reads it) */
            }
        }
        else c->ah_hits++;
        if (s.kind == K_INACTIVE) { c->inactive++; continue; }
        if (add2) { if (!c->dry) { c->p2[c->n2] = c->pos[q]; c->addq[c->nadd] = q; } c->n2++; c->nadd++; }
        if (s.kind == K_MASK) continue;
        c->in_mask++;
        if (s.kind != K_SPRITE) continue;
        int32_t sq = c->seq++;
        if (s.grp) {   /* Grouped: the first sequence number of every group of the chain */
            const void *chain = PTR(s.grp, L[L_SG_CHAIN]); int32_t n = I32(chain, L[L_ARR_LEN]);
            void *const *g = (void *const *)((const char *)chain + L[L_ARR_DATA]);
            for (int32_t i = 0; i < n; i++)
                if (I32(g[i], L[L_SG_SEQ]) < 0) { if (c->dry) c->dry_grp_writes++; else *(int32_t *)((char *)g[i] + L[L_SG_SEQ]) = sq; }
            if (c->dry) { c->dry_has_group = 1; c->dry_chain = (void *)chain; }
        }
        if (s.culled) { c->culled++; continue; }
        uint8_t *it = c->items + (size_t)c->n * (size_t)L[L_I_SIZE];
        *(uint8_t *)(it + L[L_I_MESH]) = 0; *(uint8_t *)(it + L[L_I_FX]) = (uint8_t)s.fx; *(uint8_t *)(it + L[L_I_FY]) = (uint8_t)s.fy;
        memcpy(it + L[L_I_COL], s.col, 16); memcpy(it + L[L_I_LW], s.lw, 64);
        *(uint32_t *)(it + L[L_I_BLEND]) = s.blend;
        *(float *)(it + L[L_I_LAYER]) = s.slayer; *(float *)(it + L[L_I_ORDER]) = s.sorder; *(float *)(it + L[L_I_DIST]) = s.dist; *(int32_t *)(it + L[L_I_SEQ]) = sq;
        if ((c->flags & F_NEG) && ((sq + 1) & 63) == 0) *(uint32_t *)(it + L[L_I_DIST]) ^= 1u;
        c->fix[c->nfix * 2] = q; c->fix[c->nfix * 2 + 1] = s.grp != NULL; c->nfix++; c->n++;
        if (c->dry) { c->dry_ns = (void *)s.ns; c->dry_mat = (void *)s.mat; }
    }
    c->st_records += q - from;
    return q;
}

/* ---------------------------------------------------------------------------------------------------------------------------------
 * The world pass's sort (Render/SceneRenderer.K9Sort.cs SortWorldK9 with SHEPHERD_K9_SORT + _HOT, the kit's defaults): the camera's last order
 * as the start (Seed), repaired by insertion, the merge sort when the repair would be long -- the same steps, the same comparison (WCmp /
 * KCmp / GCmp: sorting layer and order ascending, camera distance descending, scan index ascending, float.CompareTo's rules, SortingGroups
 * compared unit by unit down their chains). The comparison is a strict total order (the scan index is unique), so the permutation is the one
 * the managed sort returns. The keys are read from the draw items and the SortingGroup records in place.
 * --------------------------------------------------------------------------------------------------------------------------------- */
typedef struct shp_k144_sort {
    uint8_t *items; int32_t *o, *tmp; void **prev; int32_t *seed_at; void *vt_renderer;
    int64_t cmps;                        /* out, added to: comparisons made */
    int32_t n, prev_n, stamp, have_prev;
    int32_t seeded, full, repair_long;   /* out: the K9 counters' steps */
    int32_t pad;
} shp_k144_sort;

typedef struct skey { float layer, order, dist; int32_t seq; const void *groups; } skey;

static inline int fcmp(float a, float b) { return a < b ? -1 : a > b ? 1 : a == b ? 0 : a != a ? (b != b ? 0 : -1) : 1; }   /* float.CompareTo */

static int gcmp(const int32_t *L, const skey *a, const skey *b)
{
    int32_t na = a->groups ? I32(a->groups, L[L_ARR_LEN]) : 0, nb = b->groups ? I32(b->groups, L[L_ARR_LEN]) : 0;
    for (int32_t i = 0;; i++) {
        const void *ga = i < na ? PTR(a->groups, L[L_ARR_DATA] + i * (int32_t)sizeof(void *)) : NULL, *gb = i < nb ? PTR(b->groups, L[L_ARR_DATA] + i * (int32_t)sizeof(void *)) : NULL;
        if (ga != NULL && ga == gb) continue;
        float la = ga ? F32(ga, L[L_SG_LAYER]) : a->layer, lb = gb ? F32(gb, L[L_SG_LAYER]) : b->layer, oa = ga ? F32(ga, L[L_SG_ORDER]) : a->order, ob = gb ? F32(gb, L[L_SG_ORDER]) : b->order;
        float da = ga ? F32(ga, L[L_SG_DIST]) : a->dist, db = gb ? F32(gb, L[L_SG_DIST]) : b->dist;
        int32_t sa = ga ? I32(ga, L[L_SG_SEQ]) : a->seq, sb = gb ? I32(gb, L[L_SG_SEQ]) : b->seq;
        int c = fcmp(la, lb); if (c != 0) return c;
        c = fcmp(oa, ob); if (c != 0) return c;
        c = fcmp(db, da); if (c != 0) return c;
        if (sa != sb) return sa < sb ? -1 : 1;
        if (ga == NULL && gb != NULL) return -1;
        if (gb == NULL && ga != NULL) return 1;
        return a->seq < b->seq ? -1 : a->seq > b->seq ? 1 : 0;
    }
}
static inline int kcmp(const int32_t *L, const skey *k, int32_t x, int32_t y, int64_t *cmps)
{
    const skey *a = &k[x], *b = &k[y]; (*cmps)++;
    if (a->groups || b->groups) return gcmp(L, a, b);
    int c = fcmp(a->layer, b->layer); if (c != 0) return c;
    c = fcmp(a->order, b->order); if (c != 0) return c;
    c = fcmp(b->dist, a->dist); if (c != 0) return c;
    return a->seq < b->seq ? -1 : a->seq > b->seq ? 1 : 0;
}
static void merge_sort(const int32_t *L, const skey *k, int32_t *a, int32_t *tmp, int32_t lo, int32_t hi, int64_t *cmps)
{
    if (hi - lo < 2) return;
    if (hi - lo <= 12) { for (int32_t i = lo + 1; i < hi; i++) { int32_t x = a[i], j = i - 1; while (j >= lo && kcmp(L, k, a[j], x, cmps) > 0) { a[j + 1] = a[j]; j--; } a[j + 1] = x; } return; }
    int32_t mid = (lo + hi) >> 1;
    merge_sort(L, k, a, tmp, lo, mid, cmps); merge_sort(L, k, a, tmp, mid, hi, cmps);
    if (kcmp(L, k, a[mid - 1], a[mid], cmps) <= 0) return;
    int32_t p = lo, q = mid, w = lo;
    while (p < mid && q < hi) tmp[w++] = kcmp(L, k, a[q], a[p], cmps) < 0 ? a[q++] : a[p++];
    while (p < mid) tmp[w++] = a[p++];
    while (q < hi) tmp[w++] = a[q++];
    memcpy(a + lo, tmp + lo, (size_t)(hi - lo) * sizeof(int32_t));
}
/* Seed: the camera's last renderers still in this pass, in their kept order, then this pass's others in scan order */
static int seed(const int32_t *L, shp_k144_sort *s)
{
    int32_t n = s->n, st = s->stamp, *o = s->o, *at = s->seed_at;
    for (int32_t k = 0; k < n; k++) {
        const void *r = PTR(s->items + (size_t)k * (size_t)L[L_I_SIZE], L[L_I_R]);
        if (!r || VT(r) != s->vt_renderer) return 0;
        void *wc = PTR(r, L[L_R_WC]); if (!wc) return 0;
        *(int32_t *)((char *)wc + L[L_W_PASSIDX]) = k;
    }
    int32_t m = 0;
    for (int32_t i = 0; i < s->prev_n; i++) {
        const void *r = s->prev[i];
        if (!r || VT(r) != s->vt_renderer) continue;
        const void *wc = PTR(r, L[L_R_WC]); if (!wc) continue;
        int32_t k = I32(wc, L[L_W_PASSIDX]);
        if ((uint32_t)k < (uint32_t)n && PTR(s->items + (size_t)k * (size_t)L[L_I_SIZE], L[L_I_R]) == r && at[k] != st && m < n) { o[m++] = k; at[k] = st; }
    }
    if (m == 0) return 0;
    for (int32_t k = 0; k < n; k++) if (at[k] != st) { if (m == n) return 0; o[m++] = k; }
    return m == n;
}
/* keys = scratch for n keys (the caller's, 8-aligned). */
void shepgl_k144_sort(const int32_t *L, shp_k144_sort *s, void *keys)
{
    int32_t n = s->n, *o = s->o; skey *k = (skey *)keys; int64_t cmps = 0;
    s->seeded = s->full = s->repair_long = 0;
    for (int32_t i = 0; i < n; i++) {
        const uint8_t *it = s->items + (size_t)i * (size_t)L[L_I_SIZE];
        k[i].layer = F32(it, L[L_I_LAYER]); k[i].order = F32(it, L[L_I_ORDER]); k[i].dist = F32(it, L[L_I_DIST]); k[i].seq = I32(it, L[L_I_SEQ]); k[i].groups = PTR(it, L[L_I_GROUPS]);
    }
    if (s->have_prev && seed(L, s)) {
        int32_t budget = 8 * n + 64;
        for (int32_t i = 1; i < n && budget >= 0; i++) { int32_t x = o[i], j = i - 1; while (j >= 0 && kcmp(L, k, o[j], x, &cmps) > 0) { o[j + 1] = o[j]; j--; budget--; } o[j + 1] = x; }
        if (budget >= 0) s->seeded = 1;
        else { for (int32_t i = 0; i < n; i++) o[i] = i; merge_sort(L, k, o, s->tmp, 0, n, &cmps); s->full = 1; s->repair_long = 1; }
    }
    else { for (int32_t i = 0; i < n; i++) o[i] = i; merge_sort(L, k, o, s->tmp, 0, n, &cmps); if (n > 1) s->full = 1; }
    s->cmps += cmps;
}

/* The host's self-test of the float rules on the calling thread (K142World.FloatBits' two probes: a denormal product, a NaN payload). */
void shepgl_k144_floatbits(uint32_t *out2)
{
    volatile float a = 1e-30f, b = 1e-10f; float d = a * b;
    volatile uint32_t nb = 0x7f800123u; float nn; uint32_t t = nb; memcpy(&nn, &t, 4);
    volatile float one = 1.0f; float r = nn + one;
    memcpy(&out2[0], &d, 4); memcpy(&out2[1], &r, 4);
}

/* The two context structs as the managed side declares them: it fills marked values into fields at both ends and in the middle of each run of
 * one type, and this says whether the C structs see them (0 = every field where the C code reads it). */
int32_t shepgl_k144_structs(const shp_k144_ctx *c, const shp_k144_sort *s)
{
    int32_t bad = 0;
    if (c->list != (void **)(uintptr_t)0x1010 || c->fpa != (const float *)(uintptr_t)0x1080 || c->vt_renderer != (void *)(uintptr_t)0x1090 || c->layfn != (void *)(uintptr_t)0x10f0) bad |= 1;
    if (c->writes != 0x1122334455667788LL || c->ah_walks != 0x2233445566778899LL) bad |= 2;
    if (c->mask != 101 || c->flags != 106 || c->b2 != 107 || c->cap2 != 109 || c->in_mask != 110 || c->item_cap != 116 || c->nfix != 117 || c->why != 119) bad |= 4;
    if (c->camx != 1.5f || c->camz != 3.5f || c->dry != 120 || c->dry_stale != 124) bad |= 8;
    if (c->dry_ns != (void *)(uintptr_t)0x2010 || c->dry_chain != (void *)(uintptr_t)0x2030 || c->st_records != 0x3344556677889900LL || c->st_chain_links != 0x4455667788990011LL) bad |= 16;
    if (s->items != (uint8_t *)(uintptr_t)0x3010 || s->vt_renderer != (void *)(uintptr_t)0x3060 || s->cmps != 0x5566778899001122LL || s->n != 201 || s->have_prev != 204 || s->seeded != 205 || s->pad != 208) bad |= 32;
    return bad;
}

/* out4: the API number, the layout table's length, the two context structs' sizes (the managed side compares them with its own) */
int32_t shepgl_k144_api(int32_t *out4)
{
    out4[0] = SHP_K144_API; out4[1] = L_COUNT; out4[2] = (int32_t)sizeof(shp_k144_ctx); out4[3] = (int32_t)sizeof(shp_k144_sort);
    return SHP_K144_API;
}
