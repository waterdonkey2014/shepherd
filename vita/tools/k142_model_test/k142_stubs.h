/* stand-ins so that k142_pics.c compiles on the Mac for the model test (nothing here runs) */
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#define _PSP2_GXM_H_ 1
#define _PSP2_KERNEL_THREADMGR_H_ 1
#define _PSP2_KERNEL_PROCESSMGR_H_ 1
#define _PSP2_KERNEL_SYSMEM_H_ 1
#define _PSP2_KERNEL_CLIB_H_ 1
#define _VITAGL_H_ 1
typedef int SceUID; typedef unsigned SceUInt; typedef unsigned SceSize; typedef uint64_t SceUInt64; typedef unsigned char GLboolean; typedef unsigned GLuint; typedef int GLint; typedef unsigned GLenum;
typedef int SceGxmTransferColorKeyMode, SceGxmTransferFormat, SceGxmTransferType; typedef struct SceGxmSyncObject SceGxmSyncObject; typedef struct { int x; } SceGxmNotification;
typedef void *SceClibMspace; typedef int vglMemType;
typedef struct { SceSize size; int currentPriority, currentCpuAffinityMask; } SceKernelThreadInfo;
typedef struct { SceSize size; SceUID semaId; char name[32]; SceUInt attr; int initCount, currentCount, maxCount, numWaitThreads; } SceKernelSemaInfo;
enum { SCE_GXM_TRANSFER_COLORKEY_NONE = 0, SCE_GXM_TRANSFER_LINEAR = 0, SCE_GXM_TRANSFER_SWIZZLED = 0x00800000, GL_TEXTURE_BINDING_2D = 0x8069, GL_TEXTURE_2D = 0x0DE1,
       VGL_MEM_VRAM = 0, VGL_MEM_RAM = 1, VGL_MEM_SLOW = 2, VGL_MEM_BUDGET = 3, SCE_KERNEL_MEMBLOCK_TYPE_USER_RW = 0x0c20d060 };
#ifndef K143_STUB_XFER   /* (xferalign_test.c brings working ones: the transfer unit's alignment rule, vitaGL's pools, the GL binding) */
static inline int sceGxmTransferFinish(void) { return 0; }
#endif
#ifndef K142_STUB_RUNTIME
static inline SceUInt64 sceKernelGetProcessTimeWide(void) { return 0; }
#endif
static inline int sceKernelGetSemaInfo(SceUID s, SceKernelSemaInfo *i) { (void)s; (void)i; return -1; }
typedef struct { SceSize size; void *mappedBase; SceSize mappedSize; int memoryType; unsigned access; unsigned type; } SceKernelMemBlockInfo;
#ifndef K143_STUB_XFER   /* (xferalign_test.c brings working ones: the collector's semaphore, the pools' memory kinds) */
static inline int sceKernelWaitSema(SceUID s, int n, SceUInt *t) { (void)s; (void)n; (void)t; return 0; }
static inline int sceKernelSignalSema(SceUID s, int n) { (void)s; (void)n; return 0; }
static inline int sceKernelGetMemBlockInfoByAddr(void *b, SceKernelMemBlockInfo *i) { (void)b; (void)i; return -1; }
#endif
#ifndef K143_STUB_XFER
static inline void glGetIntegerv(GLenum e, GLint *v) { (void)e; *v = 0; }
#endif
static inline void glBindTexture(GLenum t, GLuint n) { (void)t; (void)n; }
static inline void *vglGetTexDataPointer(GLenum t) { (void)t; return 0; }
#ifndef K143_STUB_XFER
static inline void *vglAlloc(uint32_t s, vglMemType t) { (void)s; (void)t; return 0; }
static inline void vglFree(void *p) { (void)p; }
static inline void *sceClibMemcpy(void *d, const void *s, SceSize n) { return memcpy(d, s, n); }
#endif
static inline size_t vglMemFree(vglMemType t) { (void)t; return 0; }
#ifndef K142_STUB_RUNTIME   /* (probe3_test.c brings working ones: memory blocks, an mspace stand-in, threads, the clock) */
static inline SceUID sceKernelAllocMemBlock(const char *n, int t, SceSize s, void *o) { (void)n; (void)t; (void)s; (void)o; return -1; }
static inline int sceKernelGetMemBlockBase(SceUID b, void **p) { (void)b; (void)p; return -1; }
static inline int sceKernelFreeMemBlock(SceUID b) { (void)b; return 0; }
static inline SceClibMspace sceClibMspaceCreate(void *b, SceSize s) { (void)b; (void)s; return 0; }
static inline void sceClibMspaceDestroy(SceClibMspace m) { (void)m; }
static inline void *sceClibMspaceMalloc(SceClibMspace m, SceSize s) { (void)m; (void)s; return 0; }
static inline void sceClibMspaceFree(SceClibMspace m, void *p) { (void)m; (void)p; }
static inline int sceClibMspaceIsHeapEmpty(SceClibMspace m) { (void)m; return 1; }
static inline SceUID sceKernelCreateThread(const char *n, int (*e)(SceSize, void *), int p, SceSize s, SceUInt a, int c, void *o) { (void)n; (void)e; (void)p; (void)s; (void)a; (void)c; (void)o; return -1; }
static inline int sceKernelStartThread(SceUID t, SceSize n, void *a) { (void)t; (void)n; (void)a; return 0; }
static inline int sceKernelWaitThreadEnd(SceUID t, int *s, SceUInt *o) { (void)t; (void)s; (void)o; return 0; }
static inline int sceKernelDeleteThread(SceUID t) { (void)t; return 0; }
#endif
SceUID gc_mutex[2], gc_thread;
static inline int sceKernelGetThreadInfo(SceUID t, SceKernelThreadInfo *i) { (void)t; (void)i; return -1; }
static inline int sceKernelChangeThreadPriority(SceUID t, int p) { (void)t; (void)p; return 0; } volatile uint32_t frame_elem_purge_idx, vgl_framecount, vgl_circular_idx; void *circular_data_pool[6], *circular_data_pool_ptr[6], *circular_data_pool_limit[6];
int vgl_mem_get_type_by_addr(void *p) { (void)p; return -1; }
size_t vgl_malloc_usable_size(void *p) { (void)p; return 0; }
#ifndef K143_STUB_XFER
int __real_sceGxmTransferCopy(uint32_t a, uint32_t b, uint32_t c, uint32_t d, SceGxmTransferColorKeyMode e, SceGxmTransferFormat f, SceGxmTransferType g, const void *h, uint32_t i, uint32_t j, int32_t k,
                              SceGxmTransferFormat l, SceGxmTransferType m, void *n, uint32_t o, uint32_t p, int32_t q, SceGxmSyncObject *r, uint32_t s, const SceGxmNotification *t) { return 0; }
#endif
void __real_vglSwapBuffers(GLboolean x) { (void)x; }
