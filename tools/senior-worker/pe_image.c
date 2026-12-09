/* pe_image.c -- a minimal loader for x86-64 Windows DLLs, built into an x86-64 macOS (Rosetta) or
 * x86-64 Linux executable.
 *
 * It does what the Windows loader would do for a self-contained model library and nothing more:
 * maps the sections, applies base relocations, binds the C runtime and KERNEL32 imports to local
 * implementations that use the Windows x64 calling convention, gives the library one static TLS
 * block, rewrites its thread-block reads, and runs DllMain. A library that imports anything else
 * gets a trap in that slot: the first call names the import and fails the evaluation, rather than
 * the worker calling into nothing.
 *
 * Single-threaded by design: the worker serves one request at a time. */
#include "pe_image.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <signal.h>
#include <sys/mman.h>
#include <unistd.h>
#include <time.h>
#include <pthread.h>

#define MSABI __attribute__((ms_abi))

const char* volatile pe_unbound_called = NULL;

/* ------------------------------------------------------------------ C runtime / KERNEL32 */
typedef void (MSABI *pvfv)(void);
typedef int  (MSABI *pifv)(void);
static MSABI void*  w_memset(void* d, int c, size_t n)             { return memset(d, c, n); }
static MSABI void*  w_memcpy(void* d, const void* s, size_t n)     { return memcpy(d, s, n); }
static MSABI void*  w_memmove(void* d, const void* s, size_t n)    { return memmove(d, s, n); }
static MSABI int    w_memcmp(const void* a, const void* b, size_t n) { return memcmp(a, b, n); }
static MSABI size_t w_strlen(const char* s)                       { return strlen(s); }
static MSABI int    w_strcmp(const char* a, const char* b)         { return strcmp(a, b); }
static MSABI int    w_strncmp(const char* a, const char* b, size_t n) { return strncmp(a, b, n); }
static MSABI char*  w_strcpy(char* d, const char* s)               { return strcpy(d, s); }
static MSABI char*  w_strncpy(char* d, const char* s, size_t n)    { return strncpy(d, s, n); }
static MSABI char*  w_strchr(const char* s, int c)                 { return strchr(s, c); }
static MSABI void   w_initterm(pvfv* a, pvfv* b)    { for (; a < b; a++) if (*a) (*a)(); }
static MSABI int    w_initterm_e(pifv* a, pifv* b)  { for (; a < b; a++) if (*a) { int r = (*a)(); if (r) return r; } return 0; }
static MSABI int    w_zero(void)  { return 0; }
static MSABI int    w_one(void)   { return 1; }
static MSABI void   w_nop(void)   { }
static MSABI uint32_t w_getpid(void) { return (uint32_t)getpid(); }
static MSABI uint32_t w_gettid(void) { return (uint32_t)(uintptr_t)pthread_self(); }
static MSABI void   w_systime(uint64_t* ft) { *ft = 116444736000000000ULL + (uint64_t)time(NULL) * 10000000ULL; }
static MSABI int    w_qpc(int64_t* c) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); *c = (int64_t)t.tv_sec * 1000000000LL + t.tv_nsec; return 1; }
static MSABI void   w_slist(void* h) { memset(h, 0, 16); }
static MSABI int    w_procfeature(uint32_t f) { (void)f; return 0; }
static MSABI void*  w_malloc(size_t n)            { return malloc(n); }
static MSABI void*  w_calloc(size_t a, size_t b)  { return calloc(a, b); }
static MSABI void*  w_realloc(void* p, size_t n)  { return realloc(p, n); }
static MSABI void   w_free(void* p)               { free(p); }
/* Anything that would unwind or terminate becomes a fault the worker catches and reports. */
static MSABI void   w_fail_abort(void)   { pe_unbound_called = "abort"; raise(SIGILL); }
static MSABI int    w_fail_seh(void* a, void* b, void* c, void* d) { (void)a; (void)b; (void)c; (void)d; pe_unbound_called = "a structured exception"; raise(SIGILL); return 0; }
static MSABI void   w_fail_unwind(void)  { pe_unbound_called = "an unwind"; raise(SIGILL); }
#define M1(n) static MSABI double w_##n(double x) { return n(x); }
#define M2(n) static MSABI double w_##n(double x, double y) { return n(x, y); }
M1(cos) M1(cosh) M1(exp) M1(log) M1(sin) M1(sinh) M1(sqrt) M1(tanh) M1(log10) M1(asinh) M1(atan)
M1(tan) M1(acos) M1(asin) M1(acosh) M1(atanh) M1(floor) M1(ceil) M1(fabs) M1(log2) M1(exp2) M1(cbrt)
M1(erf) M1(erfc) M1(log1p) M1(expm1)
M2(fmod) M2(pow) M2(atan2) M2(hypot)

typedef struct { const char* name; void* fn; } bind_t;
static const bind_t g_binds[] = {
    {"memset", (void*)w_memset}, {"memcpy", (void*)w_memcpy}, {"memmove", (void*)w_memmove},
    {"memcmp", (void*)w_memcmp}, {"strlen", (void*)w_strlen}, {"strcmp", (void*)w_strcmp},
    {"strncmp", (void*)w_strncmp}, {"strcpy", (void*)w_strcpy}, {"strncpy", (void*)w_strncpy},
    {"strchr", (void*)w_strchr},
    {"__std_type_info_destroy_list", (void*)w_nop}, {"__C_specific_handler", (void*)w_fail_seh},
    {"_seh_filter_dll", (void*)w_zero}, {"_cexit", (void*)w_nop}, {"_execute_onexit_table", (void*)w_zero},
    {"_initterm_e", (void*)w_initterm_e}, {"_initterm", (void*)w_initterm},
    {"_initialize_narrow_environment", (void*)w_zero}, {"_configure_narrow_argv", (void*)w_zero},
    {"_initialize_onexit_table", (void*)w_zero}, {"_register_onexit_function", (void*)w_zero},
    {"_crt_atexit", (void*)w_zero}, {"atexit", (void*)w_zero}, {"terminate", (void*)w_fail_abort},
    {"abort", (void*)w_fail_abort},
    {"malloc", (void*)w_malloc}, {"calloc", (void*)w_calloc}, {"realloc", (void*)w_realloc}, {"free", (void*)w_free},
    {"IsDebuggerPresent", (void*)w_zero}, {"GetCurrentProcessId", (void*)w_getpid},
    {"GetCurrentThreadId", (void*)w_gettid}, {"GetSystemTimeAsFileTime", (void*)w_systime},
    {"DisableThreadLibraryCalls", (void*)w_one}, {"IsProcessorFeaturePresent", (void*)w_procfeature},
    {"SetUnhandledExceptionFilter", (void*)w_zero}, {"UnhandledExceptionFilter", (void*)w_zero},
    {"QueryPerformanceCounter", (void*)w_qpc}, {"RtlVirtualUnwind", (void*)w_fail_unwind},
    {"RtlLookupFunctionEntry", (void*)w_zero}, {"RtlCaptureContext", (void*)w_nop},
    {"InitializeSListHead", (void*)w_slist},
    {"cos", (void*)w_cos}, {"cosh", (void*)w_cosh}, {"exp", (void*)w_exp}, {"log", (void*)w_log},
    {"sin", (void*)w_sin}, {"sinh", (void*)w_sinh}, {"sqrt", (void*)w_sqrt}, {"tanh", (void*)w_tanh},
    {"log10", (void*)w_log10}, {"asinh", (void*)w_asinh}, {"atan", (void*)w_atan}, {"tan", (void*)w_tan},
    {"acos", (void*)w_acos}, {"asin", (void*)w_asin}, {"acosh", (void*)w_acosh}, {"atanh", (void*)w_atanh},
    {"floor", (void*)w_floor}, {"ceil", (void*)w_ceil}, {"fabs", (void*)w_fabs}, {"log2", (void*)w_log2},
    {"exp2", (void*)w_exp2}, {"cbrt", (void*)w_cbrt}, {"erf", (void*)w_erf}, {"erfc", (void*)w_erfc},
    {"log1p", (void*)w_log1p}, {"expm1", (void*)w_expm1},
    {"fmod", (void*)w_fmod}, {"pow", (void*)w_pow}, {"atan2", (void*)w_atan2}, {"hypot", (void*)w_hypot},
};

/* An import nothing binds: a per-slot stub `mov ecx, idx ; movabs rax, unbound_hit ; jmp rax`. */
#define MAX_UNBOUND 1024
static const char* g_unbound[MAX_UNBOUND];
static int g_nunbound;
static MSABI void unbound_hit(int idx) { pe_unbound_called = g_unbound[idx]; raise(SIGILL); }

static uint8_t* exec_alloc(size_t n) {
    static uint8_t* pool; static size_t used, cap;
    if (!pool || used + n > cap) {
        cap = 1 << 16;
        pool = mmap(NULL, cap, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
        if (pool == MAP_FAILED) { pool = NULL; return NULL; }
        used = 0;
    }
    uint8_t* p = pool + used; used += (n + 15) & ~(size_t)15;
    return p;
}

static void* unbound_stub(const char* name) {
    if (g_nunbound >= MAX_UNBOUND) return NULL;
    int idx = g_nunbound++;
    g_unbound[idx] = strdup(name);
    uint8_t* p = exec_alloc(32);
    if (!p) return NULL;
    void* f = (void*)unbound_hit;
    p[0] = 0xB9; memcpy(p + 1, &idx, 4);
    p[5] = 0x48; p[6] = 0xB8; memcpy(p + 7, &f, 8);
    p[15] = 0xFF; p[16] = 0xE0;
    return p;
}

static uint32_t rd32(const uint8_t* p) { uint32_t v; memcpy(&v, p, 4); return v; }
static uint16_t rd16(const uint8_t* p) { uint16_t v; memcpy(&v, p, 2); return v; }

/* ------------------------------------------------------------------ the thread block
 * Windows code reads its thread block through gs:. Nothing on macOS or Linux provides one there, so
 * each `mov r64, gs:[disp32]` (9 bytes) in an EXECUTABLE section is rewritten as `call stub` plus
 * four nops, the stub loading the value a single-threaded thread block holds. The stub must be within
 * ±2 GB of the call, hence a pool mapped just past the image. */
static uint8_t g_teb[0x2000];

static uint8_t* near_pool(uint8_t* img, uint32_t imgsz) {
    for (uint64_t off = 0x10000000; off < 0x70000000; off += 0x10000000) {
        uint8_t* want = img + imgsz + off;
        uint8_t* p = mmap(want, 1 << 16, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
        if (p == MAP_FAILED) continue;
        int64_t d = p - img;
        if (d > -0x70000000LL && d < 0x70000000LL) return p;
        munmap(p, 1 << 16);
    }
    return NULL;
}

static int patch_gs(uint8_t* img, uint32_t imgsz, const uint8_t* sec, int nsec, const char** why) {
    uint64_t self = (uint64_t)(uintptr_t)g_teb;
    memcpy(g_teb + 0x30, &self, 8);                                   /* NtTib.Self */
    uint64_t sb = (uint64_t)(uintptr_t)g_teb + 0x1000; memcpy(g_teb + 0x08, &sb, 8); /* StackBase: a token */
    uint64_t sl = 0; memcpy(g_teb + 0x10, &sl, 8);                    /* StackLimit 0: stack probes never fire */
    uint8_t* pool = NULL; size_t used = 0;
    for (int s = 0; s < nsec; s++, sec += 40) {
        if (!(rd32(sec + 36) & 0x20000000)) continue;                  /* IMAGE_SCN_MEM_EXECUTE */
        uint32_t va = rd32(sec + 12), vsz = rd32(sec + 8);
        if (va >= imgsz) continue;
        if (vsz > imgsz - va) vsz = imgsz - va;
        for (uint32_t i = va; i + 9 <= va + vsz; i++) {
            uint8_t* q = img + i;
            if (q[0] != 0x65 || (q[1] & 0xF8) != 0x48 || q[2] != 0x8B || (q[3] & 0xC7) != 0x04 || q[4] != 0x25) continue;
            uint32_t disp; memcpy(&disp, q + 5, 4);
            if (disp >= sizeof g_teb - 8) continue;
            int reg = ((q[3] >> 3) & 7) | ((q[1] & 4) ? 8 : 0);
            if (!pool) pool = near_pool(img, imgsz);
            if (!pool || used + 16 > (1 << 16)) { *why = "no room for thread-block stubs near the image"; return -1; }
            uint8_t* t = pool + used; used += 16;
            uint64_t val; memcpy(&val, g_teb + disp, 8);
            t[0] = 0x48 | (reg >= 8 ? 1 : 0); t[1] = (uint8_t)(0xB8 + (reg & 7)); memcpy(t + 2, &val, 8); t[10] = 0xC3;
            int32_t rel = (int32_t)(t - (q + 5));
            q[0] = 0xE8; memcpy(q + 1, &rel, 4); q[5] = q[6] = q[7] = q[8] = 0x90;
            i += 8;
        }
    }
    return 0;
}

/* ------------------------------------------------------------------ load */
pe_image* pe_load(const char* path, pe_resolver_fn resolver, const char** why) {
    static char msg[512];
    *why = msg;
    FILE* fp = fopen(path, "rb");
    if (!fp) { snprintf(msg, sizeof msg, "cannot open %s", path); return NULL; }
    fseek(fp, 0, SEEK_END); long sz = ftell(fp); fseek(fp, 0, SEEK_SET);
    uint8_t* f = sz > 0x40 ? malloc((size_t)sz) : NULL;
    if (!f || fread(f, 1, (size_t)sz, fp) != (size_t)sz) { fclose(fp); free(f); snprintf(msg, sizeof msg, "cannot read %s", path); return NULL; }
    fclose(fp);

    uint32_t pe = rd32(f + 0x3c);
    if (f[0] != 'M' || f[1] != 'Z' || pe + 24 > (uint32_t)sz || memcmp(f + pe, "PE\0\0", 4)) {
        snprintf(msg, sizeof msg, "%s is not a Windows DLL", path); free(f); return NULL;
    }
    uint16_t machine = rd16(f + pe + 4), nsec = rd16(f + pe + 6), optsz = rd16(f + pe + 20);
    if (machine != 0x8664) { snprintf(msg, sizeof msg, "%s is not an x86-64 DLL (machine 0x%x)", path, machine); free(f); return NULL; }
    const uint8_t* opt = f + pe + 24;
    uint32_t entry = rd32(opt + 16);
    uint64_t prefbase; memcpy(&prefbase, opt + 24, 8);
    uint32_t imgsz = rd32(opt + 56), hdrsz = rd32(opt + 60);
    const uint8_t* dd = opt + 112;

    uint8_t* img = mmap(NULL, imgsz, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (img == MAP_FAILED) { snprintf(msg, sizeof msg, "cannot map %u bytes for %s", imgsz, path); free(f); return NULL; }
    memcpy(img, f, hdrsz);
    const uint8_t* sec0 = opt + optsz;
    const uint8_t* sec = sec0;
    for (int i = 0; i < nsec; i++, sec += 40) {
        uint32_t vsz = rd32(sec + 8), va = rd32(sec + 12), rsz = rd32(sec + 16), raw = rd32(sec + 20);
        uint32_t n = (rsz < vsz || vsz == 0) ? rsz : vsz;
        if (va + n > imgsz || raw + n > (uint32_t)sz) { snprintf(msg, sizeof msg, "%s has a section outside its image", path); free(f); return NULL; }
        memcpy(img + va, f + raw, n);
    }

    /* base relocations */
    int64_t delta = (int64_t)((uint64_t)(uintptr_t)img - prefbase);
    uint32_t rrva = rd32(dd + 5 * 8), rsize = rd32(dd + 5 * 8 + 4), off = 0;
    while (off + 8 <= rsize) {
        uint32_t page = rd32(img + rrva + off), bsz = rd32(img + rrva + off + 4);
        if (bsz < 8) break;
        for (uint32_t k = 8; k < bsz; k += 2) {
            uint16_t e = rd16(img + rrva + off + k);
            if ((e >> 12) == 10) { uint64_t v; memcpy(&v, img + page + (e & 0xfff), 8); v += (uint64_t)delta; memcpy(img + page + (e & 0xfff), &v, 8); }
            else if ((e >> 12) != 0) { snprintf(msg, sizeof msg, "%s uses relocation type %d", path, e >> 12); free(f); return NULL; }
        }
        off += bsz;
    }

    /* imports */
    uint32_t irva = rd32(dd + 1 * 8);
    if (irva)
        for (const uint8_t* d = img + irva; rd32(d + 12); d += 20) {
            const char* dll = (const char*)img + rd32(d + 12);
            uint32_t ilt = rd32(d) ? rd32(d) : rd32(d + 16), iat = rd32(d + 16);
            for (int k = 0;; k++) {
                uint64_t ent; memcpy(&ent, img + ilt + 8 * (uint32_t)k, 8);
                if (!ent) break;
                const char* nm = (ent >> 63) ? "(by ordinal)" : (const char*)img + (uint32_t)ent + 2;
                void* fn = NULL;
                for (size_t b = 0; b < sizeof g_binds / sizeof *g_binds; b++)
                    if (!strcmp(g_binds[b].name, nm)) { fn = g_binds[b].fn; break; }
                if (!fn && resolver) fn = resolver(dll, nm);
                if (!fn) fn = unbound_stub(nm);
                if (!fn) { snprintf(msg, sizeof msg, "too many unbound imports in %s", path); free(f); return NULL; }
                memcpy(img + iat + 8 * (uint32_t)k, &fn, 8);
            }
        }

    /* static TLS: one block for the one thread, index 0, reached through the thread block's +0x58.
     * The directory's start/end/index fields are VAs, already relocated above. */
    uint32_t tlsrva = rd32(dd + 9 * 8);
    if (tlsrva) {
        uint64_t st, en, idx; memcpy(&st, img + tlsrva, 8); memcpy(&en, img + tlsrva + 8, 8); memcpy(&idx, img + tlsrva + 16, 8);
        uint32_t zf = rd32(img + tlsrva + 32);
        size_t n = (size_t)(en - st);
        uint8_t* blk = calloc(1, n + zf + 64);
        if (!blk) { snprintf(msg, sizeof msg, "out of memory"); free(f); return NULL; }
        memcpy(blk, (void*)(uintptr_t)st, n);
        static void* tlsarr[64]; tlsarr[0] = blk;
        uint64_t arr = (uint64_t)(uintptr_t)tlsarr; memcpy(g_teb + 0x58, &arr, 8);
        uint32_t zero = 0; memcpy((void*)(uintptr_t)idx, &zero, 4);
    }

    if (patch_gs(img, imgsz, sec0, nsec, why) < 0) { free(f); return NULL; }

    pe_image* im = calloc(1, sizeof *im);
    if (!im) { snprintf(msg, sizeof msg, "out of memory"); free(f); return NULL; }
    im->base = img; im->size = imgsz; im->entry = entry; im->export_rva = rd32(dd);
    free(f);
    if (entry) {
        typedef int (MSABI *dllmain_t)(void*, uint32_t, void*);
        if (!((dllmain_t)(void*)(img + entry))(img, 1, NULL)) { snprintf(msg, sizeof msg, "%s refused to load (DllMain returned 0)", path); return NULL; }
    }
    *why = NULL;
    return im;
}

void* pe_export(const pe_image* im, const char* name) {
    if (!im->export_rva) return NULL;
    const uint8_t* e = im->base + im->export_rva;
    uint32_t nnames = rd32(e + 24), funcs = rd32(e + 28), names = rd32(e + 32), ords = rd32(e + 36);
    for (uint32_t i = 0; i < nnames; i++)
        if (!strcmp((const char*)im->base + rd32(im->base + names + 4 * i), name)) {
            uint16_t o = rd16(im->base + ords + 2 * i);
            return im->base + rd32(im->base + funcs + 4 * (uint32_t)o);
        }
    return NULL;
}
