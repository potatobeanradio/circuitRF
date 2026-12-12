/* centry_worker.c -- circuitRF's device worker for compiled model libraries of the C-ENTRY kind.
 *
 * A library of this kind exports ONE C entry point. Called once, it returns a table of the models it
 * serves (each with its own entry function, terminal signature and parameter table) and hands over
 * groups of host-callback slots that bind BY NAME. Each model's entry function, run against a
 * per-instance host context, declares its parameters, registers a parameter function and an
 * evaluation function, and declares its nonlinear branches: for each, the two terminals it flows
 * between, whether it is a current or a charge, and the terminal pairs whose voltages control it.
 * The evaluation function, given those control voltages, writes every branch's value and its
 * derivative with respect to every control. A model may also declare NOISE outputs, each a current
 * noise source between two terminals: the evaluation writes its single-sided density, A^2/Hz, into a
 * row of the state's result block, and the worker serves it through the protocol's noise commands.
 * The map may add THERMAL noise to a model that declares none (a passive one, such as a switch): 4kT
 * times the symmetric part of its conductance at the bias, at the device temperature.
 *
 * This worker hosts exactly that and serves the result over circuitRF's device-worker protocol
 * (describe / create / eval / noise / noise_batch / defaults / destroy / shutdown; see tools/DeviceWorkerExample/README.md): each
 * model is a device with one pin per terminal, and the worker turns branch values into the per-pin
 * currents, charges and Jacobians the protocol carries. Nothing about any model is compiled in --
 * the terminals, branches, controls and parameters all come from the model's own entry.
 *
 * Two things are not in the library and are supplied in a MAP FILE beside the user's kit (format in
 * README.md): the name of the entry point, and which neutral implementation serves each named
 * callback slot. A slot the map does not name is bound to a trap that fails the evaluation naming
 * the slot; nothing is ever silently stubbed.
 *
 *   centry_worker <model-library.dll> <map.json>
 *
 * Builds: x86-64 Windows, where the system loads the library; and x86-64 macOS (under Rosetta on
 * Apple silicon) and x86-64 Linux, which load the same Windows DLL with pe_image.c. build.sh makes
 * all three. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <stdarg.h>
#include <math.h>
#ifdef _WIN32
#include <windows.h>
#include <io.h>
#include <fcntl.h>
#else
#include "pe_image.h"
#include <signal.h>
#include <setjmp.h>
#include <unistd.h>
#include <sys/mman.h>
#endif

#define MSABI __attribute__((ms_abi))

/* ================================================================ diagnostics */
static FILE* g_log;
static int   g_verbose;
#define LOGF(...) do { if (g_log) { fprintf(g_log, "centry-worker: " __VA_ARGS__); fflush(g_log); } } while (0)

/* ================================================================ faults
 * A model that faults fails the call it faulted in -- an evaluation, a parameter set-up -- and the
 * worker carries on. Elsewhere a fault is a signal; pe_image.c raises SIGILL for an unbound import or
 * an attempted unwind. On Windows a fault the model does not handle itself reaches the unhandled-
 * exception filter, which resumes the thread in fault_landing; that jumps back without unwinding. */
static volatile int  g_armed;
static volatile long g_signal;
static const char*   g_trap_slot;   /* set when a callback slot the map does not bind is called */
#ifdef _WIN32
/* A jump back that does NOT unwind. The C library's longjmp unwinds, through frames of the model's
 * and of the trampoline below, which has no unwind data; __builtin_setjmp on this target saves a
 * frame address the resuming code does not use, so the resumed function reads its locals from the
 * wrong place. This pair saves and restores every callee-saved register (rbx rbp rdi rsi r12-r15,
 * xmm6-xmm15), the floating-point control words, the stack and the return address. */
int  crf_setjmp(uint64_t* buf) __attribute__((returns_twice));
void crf_longjmp(uint64_t* buf, int value) __attribute__((noreturn));
__asm__(
    ".text\n"
    ".globl crf_setjmp\n"
    "crf_setjmp:\n"
    ".intel_syntax noprefix\n"
    "  mov [rcx+0x00], rbx\n  mov [rcx+0x08], rbp\n  mov [rcx+0x10], rdi\n  mov [rcx+0x18], rsi\n"
    "  mov [rcx+0x20], r12\n  mov [rcx+0x28], r13\n  mov [rcx+0x30], r14\n  mov [rcx+0x38], r15\n"
    "  lea rdx, [rsp+8]\n  mov [rcx+0x40], rdx\n  mov rdx, [rsp]\n  mov [rcx+0x48], rdx\n"
    "  movdqu [rcx+0x50], xmm6\n  movdqu [rcx+0x60], xmm7\n  movdqu [rcx+0x70], xmm8\n  movdqu [rcx+0x80], xmm9\n"
    "  movdqu [rcx+0x90], xmm10\n movdqu [rcx+0xa0], xmm11\n movdqu [rcx+0xb0], xmm12\n movdqu [rcx+0xc0], xmm13\n"
    "  movdqu [rcx+0xd0], xmm14\n movdqu [rcx+0xe0], xmm15\n"
    "  stmxcsr [rcx+0xf0]\n  fnstcw [rcx+0xf4]\n"
    "  xor eax, eax\n  ret\n"
    ".globl crf_longjmp\n"
    "crf_longjmp:\n"
    "  mov rbx, [rcx+0x00]\n  mov rbp, [rcx+0x08]\n  mov rdi, [rcx+0x10]\n  mov rsi, [rcx+0x18]\n"
    "  mov r12, [rcx+0x20]\n  mov r13, [rcx+0x28]\n  mov r14, [rcx+0x30]\n  mov r15, [rcx+0x38]\n"
    "  movdqu xmm6, [rcx+0x50]\n  movdqu xmm7, [rcx+0x60]\n  movdqu xmm8, [rcx+0x70]\n  movdqu xmm9, [rcx+0x80]\n"
    "  movdqu xmm10, [rcx+0x90]\n movdqu xmm11, [rcx+0xa0]\n movdqu xmm12, [rcx+0xb0]\n movdqu xmm13, [rcx+0xc0]\n"
    "  movdqu xmm14, [rcx+0xd0]\n movdqu xmm15, [rcx+0xe0]\n"
    "  ldmxcsr [rcx+0xf0]\n  fnclex\n  fldcw [rcx+0xf4]\n"
    "  mov eax, edx\n  mov rsp, [rcx+0x40]\n  jmp qword ptr [rcx+0x48]\n"
    ".att_syntax prefix\n");
static uint64_t g_jmp[32];
static const char* volatile pe_unbound_called;   /* nothing is unbound: Windows binds the imports */
static __attribute__((noinline, noreturn)) void fault_landing(void) { g_armed = 0; crf_longjmp(g_jmp, 1); }
static LONG WINAPI on_fault(EXCEPTION_POINTERS* x) {
    if (!g_armed) return EXCEPTION_CONTINUE_SEARCH;
    g_signal = (long)x->ExceptionRecord->ExceptionCode;
    x->ContextRecord->Rip = (DWORD64)(uintptr_t)fault_landing;
    x->ContextRecord->Rsp = (x->ContextRecord->Rsp & ~(DWORD64)15) - 8;   /* as if just called */
    return EXCEPTION_CONTINUE_EXECUTION;
}
static void install_fault_handlers(void) { SetUnhandledExceptionFilter(on_fault); }
static void fail_now(void) { if (g_armed) fault_landing(); abort(); }
#define GUARDED(ok, call) do { g_trap_slot = NULL; pe_unbound_called = NULL; \
    if (crf_setjmp(g_jmp) == 0) { g_armed = 1; call; g_armed = 0; ok = 1; } else { ok = 0; } } while (0)
#define FAULT_WORD "exception 0x%lx"
#else
static sigjmp_buf    g_jmp;
static void on_fault(int s) {
    if (!g_armed) { signal(s, SIG_DFL); raise(s); return; }
    g_signal = s; g_armed = 0; siglongjmp(g_jmp, 1);
}
static void install_fault_handlers(void) {
    struct sigaction sa; memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_fault; sigemptyset(&sa.sa_mask); sa.sa_flags = SA_NODEFER;
    sigaction(SIGSEGV, &sa, NULL); sigaction(SIGBUS, &sa, NULL);
    sigaction(SIGILL, &sa, NULL);  sigaction(SIGFPE, &sa, NULL);
}
static void fail_now(void) { raise(SIGILL); }
#define GUARDED(ok, call) do { g_trap_slot = NULL; pe_unbound_called = NULL; \
    if (sigsetjmp(g_jmp, 1) == 0) { g_armed = 1; call; g_armed = 0; ok = 1; } else { ok = 0; } } while (0)
#define FAULT_WORD "signal %ld"
#endif
static const char* fault_text(void) {
    static char b[256];
    if (g_trap_slot) snprintf(b, sizeof b, "the model called the host callback '%s', which the map file does not bind", g_trap_slot);
    else if (pe_unbound_called) snprintf(b, sizeof b, "the model called %s, which this worker does not provide", pe_unbound_called);
    else snprintf(b, sizeof b, "the model faulted (" FAULT_WORD ")", (long)g_signal);
    return b;
}

static uint8_t* exec_page(size_t n) {
#ifdef _WIN32
    return VirtualAlloc(NULL, n, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
#else
    void* p = mmap(NULL, n, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
    return p == MAP_FAILED ? NULL : p;
#endif
}

/* ================================================================ trampoline
 * Every host-context slot and every unbound callback slot is a 24-byte stub
 * `mov eax, id ; movabs r11, crf_cm_common ; jmp r11`. crf_cm_common saves the four register
 * arguments (integer and floating), calls crf_cm_dispatch(id, frame, stack) with the Windows x64
 * convention, and returns frame[8] in rax and frame[9] in xmm0. stack points at the caller's
 * home area, so the fifth argument is stack[4]. */
#ifdef __APPLE__
#define SYM(x) "_" #x
#else
#define SYM(x) #x
#endif
__asm__(
    ".text\n"
    ".globl " SYM(crf_cm_common) "\n"
    SYM(crf_cm_common) ":\n"
    ".intel_syntax noprefix\n"
    "  push rbp\n"
    "  mov rbp, rsp\n"
    "  sub rsp, 0xa0\n"
    "  and rsp, -16\n"
    "  mov [rsp+0x20], rcx\n"
    "  mov [rsp+0x28], rdx\n"
    "  mov [rsp+0x30], r8\n"
    "  mov [rsp+0x38], r9\n"
    "  movsd [rsp+0x40], xmm0\n"
    "  movsd [rsp+0x48], xmm1\n"
    "  movsd [rsp+0x50], xmm2\n"
    "  movsd [rsp+0x58], xmm3\n"
    "  mov qword ptr [rsp+0x60], 0\n"
    "  mov qword ptr [rsp+0x68], 0\n"
    "  mov ecx, eax\n"
    "  lea rdx, [rsp+0x20]\n"
    "  lea r8, [rbp+16]\n"
    "  call " SYM(crf_cm_dispatch) "\n"
    "  mov rax, [rsp+0x60]\n"
    "  movsd xmm0, [rsp+0x68]\n"
    "  mov rsp, rbp\n"
    "  pop rbp\n"
    "  ret\n"
    ".att_syntax prefix\n");
extern void crf_cm_common(void);

static uint8_t* g_stub_pool; static size_t g_stub_used;
/* Initialised, writable and NOT static, so it lands in .data. Without one, .bss is the only thing in
 * the last writable load segment, which then has no file bytes, and the x86-64 emulation Docker uses on
 * Apple silicon crashes such a program before main. A static here is folded into a constant. */
size_t crf_stub_pool_size = 1 << 16;
static void* stub(int id) {
    if (!g_stub_pool || g_stub_used + 24 > crf_stub_pool_size) {
        g_stub_pool = exec_page(crf_stub_pool_size);
        if (!g_stub_pool) return NULL;
        g_stub_used = 0;
    }
    uint8_t* p = g_stub_pool + g_stub_used; g_stub_used += 24;
    void* c = (void*)crf_cm_common;
    p[0] = 0xB8; memcpy(p + 1, &id, 4); p[5] = 0x49; p[6] = 0xBB; memcpy(p + 7, &c, 8);
    p[15] = 0x41; p[16] = 0xFF; p[17] = 0xE3;
    return p;
}

/* ================================================================ neutral callbacks
 * What a map file may bind a slot to. Each has one unambiguous signature. */
static MSABI double n_exp(double x)   { return exp(x); }
static MSABI double n_log(double x)   { return log(x); }
static MSABI double n_log10(double x) { return log10(x); }
static MSABI double n_sqrt(double x)  { return sqrt(x); }
static MSABI double n_sqr(double x)   { return x * x; }
static MSABI double n_sin(double x)   { return sin(x); }
static MSABI double n_cos(double x)   { return cos(x); }
static MSABI double n_tan(double x)   { return tan(x); }
static MSABI double n_sinh(double x)  { return sinh(x); }
static MSABI double n_cosh(double x)  { return cosh(x); }
static MSABI double n_tanh(double x)  { return tanh(x); }
static MSABI double n_abs(double x)   { return fabs(x); }
static MSABI double n_pow(double x, double y)   { return pow(x, y); }
static MSABI double n_atan2(double y, double x) { return atan2(y, x); }
static MSABI double n_max(double x, double y)   { return x > y ? x : y; }
static MSABI double n_min(double x, double y)   { return x < y ? x : y; }
static MSABI int    n_message(const char* s, ...) { if (s) LOGF("model says: %s\n", s); return 0; }
static const struct { const char* name; void* fn; } g_neutral[] = {
    {"exp", (void*)n_exp}, {"log", (void*)n_log}, {"log10", (void*)n_log10}, {"sqrt", (void*)n_sqrt},
    {"sqr", (void*)n_sqr}, {"sin", (void*)n_sin}, {"cos", (void*)n_cos}, {"tan", (void*)n_tan},
    {"sinh", (void*)n_sinh}, {"cosh", (void*)n_cosh}, {"tanh", (void*)n_tanh}, {"abs", (void*)n_abs},
    {"pow", (void*)n_pow}, {"atan2", (void*)n_atan2}, {"max", (void*)n_max}, {"min", (void*)n_min},
    {"message", (void*)n_message},
};

/* ================================================================ protocol
 * Framing, the error frame, the request loop and the JSON reading are shared with senior_worker.c:
 * one wire protocol, one implementation of it. */
#include "worker_proto.h"

/* ================================================================ the map file
 * {
 *   "entry":     "<the library's exported entry point>",
 *   "callbacks": { "<slot name>": "<neutral callback>", ... },
 *   "models": {                                  (and the same three keys at the top level, for all)
 *     "<typeId>": {
 *       "defaults":    { "<parameter>": number, ... },  the model's defaults; the library has none
 *       "arguments":   { "<argument>": "<parameter>" },  a parameter-function argument whose name
 *                                                       differs from the parameter it takes
 *       "temperature": [ "<argument>", ... ]            arguments that take the device temperature
 *                                                       in kelvin, unless the instance sets them
 *       "celsius":     [ "<argument>", ... ]            arguments in degrees Celsius: a kelvin value
 *                                                       they take (the device temperature, or an
 *                                                       "arguments" parameter) is converted; their
 *                                                       own map default is written in Celsius
 *       "thermalNoise": [ [a, b], ... ] or "all"        terminal pairs (0-based, as describe numbers
 *       "thermalLoops": [ [s, d, ohms], ... ]           them) served as thermal noise sources: 4kT g,
 *       "thermalSkip":  [ t, ... ]                      g = -(G[a][b] + G[b][a])/2 at the bias (0 when
 *     } } }                                             negative), T the device temperature. "all":
 *                                                       every pair the model's current branches couple,
 *                                                       none touching a "thermalSkip" terminal (a heat
 *                                                       port): 4kT (G + G^T)/2, the noise of a passive
 *                                                       model. "thermalLoops": a wrapper element that
 *                                                       sets terminal d's voltage to -ohms times the
 *                                                       current into terminal s (a delayed controlled
 *                                                       source), closed before g is read, its pins
 *                                                       left out. Per model only. A model given thermal
 *                                                       noise also takes the instance parameter
 *                                                       thermalNoise (1, its default; 0 serves zero). */
static const char* g_map; static size_t g_mlen;

/* A model's own section of the map, or NULL. */
static const char* map_model(const char* typeId, size_t* len) {
    size_t ml; const char* models = json_object(g_map, g_mlen, "models", &ml);
    return models ? json_object(models, ml, typeId, len) : NULL;
}
static int map_default(const char* typeId, const char* name, double* out) {
    size_t ml, dl; const char* m = map_model(typeId, &ml);
    const char* d = m ? json_object(m, ml, "defaults", &dl) : NULL;
    if (d && json_num(d, dl, name, out)) return 1;
    d = json_object(g_map, g_mlen, "defaults", &dl);
    return d && json_num(d, dl, name, out);
}
static int map_argument(const char* typeId, const char* arg, char* out, size_t osz) {
    size_t ml, al; const char* m = map_model(typeId, &ml);
    const char* a = m ? json_object(m, ml, "arguments", &al) : NULL;
    if (a && json_str(a, al, arg, out, osz)) return 1;
    a = json_object(g_map, g_mlen, "arguments", &al);
    return a && json_str(a, al, arg, out, osz);
}
static int map_celsius(const char* typeId, const char* name) {
    size_t ml; const char* m = map_model(typeId, &ml);
    return (m && json_array_has(m, ml, "celsius", name)) || json_array_has(g_map, g_mlen, "celsius", name);
}
static int map_temperature(const char* typeId, const char* name) {
    size_t ml; const char* m = map_model(typeId, &ml);
    return (m && json_array_has(m, ml, "temperature", name)) || json_array_has(g_map, g_mlen, "temperature", name);
}
/* A model's list of numeric tuples under key, each `width` numbers (width 1: a plain list of numbers): their count, 0
 * when the key is absent, or -1 when it is not an array of such tuples. */
static int map_tuples(const char* typeId, const char* key, int width, double* out, int max) {
    size_t ml; const char* m = map_model(typeId, &ml);
    const char* p = m ? json_find(m, ml, key) : NULL;
    if (!p) return 0;
    const char* e = m + ml;
    if (*p != '[') return -1;
    int n = 0;
    for (p++;;) {
        p = json_skip(p, e);
        if (p >= e) return -1;
        if (*p == ']') return n;
        if (*p == ',') { p++; continue; }
        if (n >= max) return -1;
        if (width == 1) {
            char* q; double v = strtod(p, &q);
            if (q == p || !isfinite(v)) return -1;
            out[n++] = v; p = q;
            continue;
        }
        if (*p != '[') return -1;
        for (int k = 0; k < width; k++) {
            p = json_skip(p + 1, e);
            char* q; double v = strtod(p, &q);
            if (q == p || !isfinite(v)) return -1;
            out[n * width + k] = v;
            p = json_skip(q, e);
            if (p >= e || *p != (k == width - 1 ? ']' : ',')) return -1;
        }
        p++; n++;
    }
}

/* ================================================================ the library */
typedef int  (MSABI *init_fn)(char**, int*, int*, int*, int*, int*, void**, int*, int*, char**, int*, void**);
typedef long (MSABI *entry_fn)(void* ctx);
typedef long (MSABI *model_fn)(void* state);

#define MAX_MODELS 256
#define MAX_PARAMS 128
#define MAX_NOISE  32
#define MAX_THERMAL 1024
#define MAX_LOOPS   8
#define MAXPINS_MODEL 128
/* A noise source: a current noise between terminals np and nn (1-based; 0 is the ground reference),
 * whose density is the value of its noise output, at (row, col) of the evaluation's result block. */
typedef struct { void* out; char name[64]; int np, nn; int row, col; } NoiseSrc;

typedef struct {
    const char* name;
    entry_fn    entry;
    int         pins;                    /* the terminal signature's length */
    int         nparams;
    const char* param[MAX_PARAMS];
    /* the noise sources its entry declares, found once at describe: -1 until then, -2 when the entry failed */
    int nnoise;
    NoiseSrc noise[MAX_NOISE];
    /* the map's thermal pairs (0-based terminals), served after the entry's own sources; -1 when the map's list is
     * malformed. thermalAll: the pairs are every pair the model's current branches couple, found with its noise. */
    int nthermal, thermalAll;
    int thermal[MAX_THERMAL][2];
    /* the map's "thermalLoops": a wrapper element that sets terminal drive's voltage to -ohms times the current into
     * terminal sense (a delayed controlled source, closed at the frequency its noise is taken at: zero). The thermal
     * pairs are read off G with each loop closed, so a conductance the model routes through one is seen. */
    int nloop;
    int loopPin[MAX_LOOPS][2];
    double loopOhms[MAX_LOOPS];
    int nskip;                           /* "thermalSkip": terminals no "all" pair touches */
    int skip[MAXPINS_MODEL];
} Model;
static Model g_model[MAX_MODELS];
static int   g_nmodel;

/* ================================================================ the host context
 * A model's entry function receives a context whose 8-byte slots are host functions. The slots this
 * worker interprets (byte offsets):
 *   0x0c0  read a parameter:      (ctx, name, default)            -> the instance's value, as a double
 *   0x110  a node handle:         (ctx, terminal number)          -> an opaque handle
 *   0x180  declare a function or an output: (ctx, name, index, fn, ...). Index 0 declares a
 *          function, whose argument count and names follow; any other declares an output, whose
 *          kind (current, charge, noise) and port number follow.
 *   0x100  a handle on element k: (ctx, k, ...)                   -> an object standing for element k
 *   0x128  declare a branch:      (a handle on its element, -, -, name, n+, n-, ncontrols, then
 *          (c+, c-) per control)
 *   0x138  declare a noise source:  (a handle on its element, -, -, name, n+, n-, its noise output, then
 *          keyword/value settings this worker does not read). The source's density is the output's
 *          value, which the evaluation writes into the result block (see the evaluation state).
 *   0x1b8  bind an output to an element: (ctx, output, a handle on the element). The branch of that
 *          element then carries the output: its value is the output's port in the evaluation's
 *          current or charge vector, its derivatives that port's row.
 *   0x1d0  look up an optional host function by name               -> none
 * Every other slot returns a fresh, zeroed object, which is all an entry needs of it. An evaluation's
 * state block carries a message function at 0x110. */
#define CTX_SLOTS   0x100
#define S_PARAM     (0x0c0 / 8)
#define S_HANDLE    (0x100 / 8)
#define S_NODE      (0x110 / 8)
#define S_BRANCH    (0x128 / 8)
#define S_NOISE     (0x138 / 8)
#define S_DECLARE   (0x180 / 8)
#define S_BIND      (0x1b8 / 8)
#define S_LOOKUP    (0x1d0 / 8)
#define NODE_TAG    0x1000
#define STATE_MSG   0x2000             /* stub id of the evaluation state's message function */
#define TRAP_BASE   0x4000             /* stub ids of unbound callback slots */

/* Output kinds, as an output declaration states them. */
#define KIND_CURRENT 0x245
#define KIND_CHARGE  0x0a6
#define KIND_NOISE   0x386

#define MAX_DECL   256
#define MAX_BRANCH 128
#define MAX_CTRL   64
#define MAX_PORT   128
#define MAXPINS    128
/* row: for a noise output, the row of the state's result block its value is written to; port is the column. */
typedef struct { void* obj; char name[64]; model_fn fn; int kind, port, row; int nargs; const char* arg[MAX_PARAMS]; } Decl;
typedef struct { void* obj; char name[64]; int np, nn; int nctrl; int cp[MAX_CTRL], cn[MAX_CTRL]; int elem; int iport, qport; } Branch;

typedef struct {
    int used;
    Model* m;
    /* what the entry declared */
    Decl   decl[MAX_DECL];    int ndecl;
    Branch br[MAX_BRANCH];    int nbr;
    NoiseSrc ns[MAX_NOISE];   int nns;
    model_fn calc, eval;
    int    calc_decl;
    int    nctrl; int cp[MAX_CTRL], cn[MAX_CTRL];
    void*  objs[4096];        int nobj;
    void*  hobj[MAX_BRANCH * 4]; int hidx[MAX_BRANCH * 4]; int nh;   /* branch handles */
    /* parameters */
    int    nset; char setname[MAX_PARAMS][64]; double setval[MAX_PARAMS];
    double temperatureK;      /* from create; 0 if absent */
    double deviceK;           /* the device temperature its thermal noise is at, kelvin */
    int    thermalOff;        /* the instance's thermalNoise=0: the map's thermal sources serve zero */
    /* the parameter function's results: row 1, 1-based */
    double* result;
    double  args[MAX_PARAMS];   /* the parameter function's arguments, as given */
    char   source[MAX_PARAMS];  /* per argument: 'i' instance, 'm' map default, 't' temperature, 'c' a kelvin value in Celsius */
} Instance;
#define MAX_INST 64
static Instance* g_inst[MAX_INST];   /* allocated at create: an instance is large */
static Instance* g_hosting;          /* the instance whose entry is running */

static void* fresh(Instance* in) {
    void* p = calloc(1, 4096);
    if (in && in->nobj < (int)(sizeof in->objs / sizeof in->objs[0])) in->objs[in->nobj++] = p;
    return p;
}
static const char* cstr(uint64_t v) { return v ? (const char*)(uintptr_t)v : ""; }
static int node_of(uint64_t h) { return (h >= NODE_TAG && h < NODE_TAG + MAXPINS) ? (int)(h - NODE_TAG) : -1; }

static const char* g_trap_name[4096];

/* A value for a name: the instance's, else -- for a temperature argument -- the device temperature,
 * else the map file's default. Returns the source ('i', 't', 'm') or 0 when nothing gives one. */
static char resolve(const Instance* in, const char* name, double* v) {
    for (int k = 0; k < in->nset; k++) if (!strcmp(in->setname[k], name)) { *v = in->setval[k]; return 'i'; }
    if (map_temperature(in->m->name, name)) {
        if (in->temperatureK > 0) { *v = in->temperatureK; return 't'; }
        if (map_default(in->m->name, name, v)) return 'm';
        *v = 300.15; return 't';
    }
    if (map_default(in->m->name, name, v)) return 'm';
    return 0;
}

MSABI void crf_cm_dispatch(int id, uint64_t* f, uint64_t* stk) {
    double x[4]; memcpy(x, f + 4, sizeof x);
    f[8] = 0; memcpy(&f[9], &x[0], 8);

    if (id >= TRAP_BASE) {                      /* an unbound callback slot */
        g_trap_slot = g_trap_name[id - TRAP_BASE];
        fail_now();
        return;
    }
    if (id == STATE_MSG) {                      /* the evaluation's message function */
        LOGF("model message: %s\n", f[1] ? cstr(f[1]) : "");
        return;
    }
    Instance* in = g_hosting;
    if (!in) return;

    switch (id) {
    case S_PARAM: {
        const char* name = cstr(f[1]);
        double v;
        if (!resolve(in, name, &v)) v = x[2];  /* the entry's own fallback */
        memcpy(&f[9], &v, 8);
        return;
    }
    case S_NODE:
        f[8] = NODE_TAG + (f[1] & 0xffff);
        return;
    case S_LOOKUP:
        return;                                 /* no optional functions */
    case S_DECLARE: {
        void* obj = fresh(in); f[8] = (uint64_t)(uintptr_t)obj;
        if (in->ndecl >= MAX_DECL) return;
        Decl* d = &in->decl[in->ndecl++];
        memset(d, 0, sizeof *d);
        d->obj = obj; snprintf(d->name, sizeof d->name, "%s", cstr(f[1]));
        d->fn = (model_fn)(uintptr_t)f[3];
        d->kind = -1; d->port = -1;
        if (f[2] == 0) {                        /* a function: its arguments' count, then names */
            int n = (int)(stk[6] & 0xffffffff);
            if (d->fn && n > 0 && n <= MAX_PARAMS) {
                d->nargs = n;
                for (int a = 0; a < n; a++) d->arg[a] = cstr(stk[7 + a]);   /* the model's own strings */
            }
            return;
        }
        /* An output: a count n, then -- when it names its evaluation function -- n (name, object)
         * pairs naming what that function reads, then the kind, then the port three words on. Each
         * is a 32-bit integer in a 64-bit slot; the high half is whatever the caller left there. */
        int n = (int)(uint32_t)stk[6];
        int at = 7 + (d->fn && n > 0 && n < 8 ? 2 * n : 0);
        int k = (int)(uint32_t)stk[at];
        if (k == KIND_CURRENT || k == KIND_CHARGE || k == KIND_NOISE) {
            d->kind = k;
            d->port = (int)(uint32_t)stk[at + 3];
            /* A noise output names the result-block row its value goes to two words on, its column three on. */
            if (k == KIND_NOISE) d->row = (int)(uint32_t)stk[at + 2];
        }
        return;
    }
    case S_HANDLE: {
        void* obj = fresh(in); f[8] = (uint64_t)(uintptr_t)obj;
        if (in->nh < (int)(sizeof in->hobj / sizeof in->hobj[0])) { in->hobj[in->nh] = obj; in->hidx[in->nh++] = (int)(f[1] & 0xffffffff); }
        return;
    }
    case S_BRANCH: {
        void* obj = fresh(in); f[8] = (uint64_t)(uintptr_t)obj;
        if (in->nbr >= MAX_BRANCH) return;
        Branch* b = &in->br[in->nbr++];
        memset(b, 0, sizeof *b);
        b->obj = obj; snprintf(b->name, sizeof b->name, "%s", cstr(f[3]));
        b->np = node_of(stk[4]); b->nn = node_of(stk[5]);
        int n = (int)(stk[6] & 0xffffffff);
        if (n < 0 || n > MAX_CTRL) n = 0;
        b->nctrl = n;
        for (int c = 0; c < n; c++) { b->cp[c] = node_of(stk[7 + 2 * c]); b->cn[c] = node_of(stk[8 + 2 * c]); }
        b->elem = -1;
        for (int k = 0; k < in->nh; k++) if ((uint64_t)(uintptr_t)in->hobj[k] == f[0]) b->elem = in->hidx[k];
        return;
    }
    case S_NOISE: {
        void* obj = fresh(in); f[8] = (uint64_t)(uintptr_t)obj;
        if (in->nns >= MAX_NOISE) { in->nns++; return; }   /* counted, so build refuses the excess */
        NoiseSrc* z = &in->ns[in->nns++];
        memset(z, 0, sizeof *z);
        snprintf(z->name, sizeof z->name, "%s", cstr(f[3]));
        z->np = node_of(stk[4]); z->nn = node_of(stk[5]);
        z->out = (void*)(uintptr_t)stk[6];
        return;
    }
    case S_BIND: {
        f[8] = (uint64_t)(uintptr_t)fresh(in);
        Decl* d = NULL; int elem = -1;
        for (int k = 0; k < in->ndecl; k++) if ((uint64_t)(uintptr_t)in->decl[k].obj == f[1]) d = &in->decl[k];
        for (int k = 0; k < in->nh; k++) if ((uint64_t)(uintptr_t)in->hobj[k] == f[2]) elem = in->hidx[k];
        if (!d || elem < 0) return;
        for (int k = 0; k < in->nbr; k++) {
            Branch* b = &in->br[k];
            if (b->elem != elem) continue;
            if (d->kind == KIND_CURRENT) b->iport = d->port;
            else if (d->kind == KIND_CHARGE) b->qport = d->port;
        }
        return;
    }
    default:
        f[8] = (uint64_t)(uintptr_t)fresh(in);
        return;
    }
}

static void* g_ctx_stub[CTX_SLOTS];

/* ================================================================ the evaluation state
 * The block a parameter or evaluation function receives (byte offsets):
 *   0x08 / 0x10  instance / model name           0x48  double* controls (0-based)
 *   0x90 / 0x98  double** dI / dQ rows: [port][control], both 1-based
 *   0xa0 / 0xa8  double*  I / Q by port, 1-based  0xb0  double** result rows (row 1 = the results, 1-based;
 *                a noise output's value goes to the row and column its declaration names)
 *   0xd0 int nargs   0xe0 int* present[k]   0xe8 double** argument k (1-based)   0x110 message function
 * A function-valued argument is passed as a pointer to its first element. */
#define STATE_BYTES 0x400
typedef struct {
    uint8_t  b[STATE_BYTES];
    int      present[MAX_PARAMS + 2];
    double*  vals[MAX_PARAMS + 2];
    double*  dIrow[MAX_PORT + 1]; double* dQrow[MAX_PORT + 1]; double* resrow[4];
    double   dI[MAX_PORT + 1][MAX_CTRL + 1], dQ[MAX_PORT + 1][MAX_CTRL + 1];
    double   I[MAX_PORT + 1], Q[MAX_PORT + 1];
    double   res[4][MAX_PARAMS + 2];
} State;
#define FLD(s, off, T) (*(T*)((s)->b + (off)))

static void state_init(State* s, Instance* in, int nargs, double** args, double* ctrls) {
    memset(s, 0, sizeof *s);
    for (int k = 1; k <= nargs; k++) { s->present[k] = 1; s->vals[k] = args[k - 1]; }
    for (int r = 0; r <= MAX_PORT; r++) { s->dIrow[r] = s->dI[r]; s->dQrow[r] = s->dQ[r]; }
    for (int r = 0; r < 4; r++) s->resrow[r] = s->res[r];
    FLD(s, 0x08, const char*) = "instance"; FLD(s, 0x10, const char*) = in->m->name;
    FLD(s, 0x48, double*) = ctrls;
    FLD(s, 0x90, double**) = s->dIrow; FLD(s, 0x98, double**) = s->dQrow;
    FLD(s, 0xa0, double*) = s->I;      FLD(s, 0xa8, double*) = s->Q;
    FLD(s, 0xb0, double**) = s->resrow;
    FLD(s, 0xd0, int) = nargs; FLD(s, 0xe0, int*) = s->present; FLD(s, 0xe8, double**) = s->vals;
    FLD(s, 0x110, void*) = stub(STATE_MSG);
}

/* ================================================================ create */
static void release(Instance* in) {
    for (int k = 0; k < in->nobj; k++) free(in->objs[k]);
    free(in->result);
    free(in);
}
static void free_instance(int h) {
    if (!g_inst[h]) return;
    release(g_inst[h]);
    g_inst[h] = NULL;
}

/* The model's entry, against a recording context: what it declares lands in the instance. */
static const char* run_entry(Instance* in) {
    static char why[512];
    uint8_t* ctx = calloc(1, CTX_SLOTS * 8 + 0x400);
    if (!ctx) return "out of memory";
    for (int k = 0; k < CTX_SLOTS; k++) memcpy(ctx + 8 * k, &g_ctx_stub[k], 8);
    memset(ctx + 0x70, 0, 16);
    void* self = fresh(in); memcpy(ctx + 0x10, &self, 8);
    int ok; long rc = -1;
    g_hosting = in;
    GUARDED(ok, rc = in->m->entry(ctx));
    g_hosting = NULL;
    free(ctx);
    if (!ok) { snprintf(why, sizeof why, "setting up %s: %s", in->m->name, fault_text()); return why; }
    if (rc != 0) { snprintf(why, sizeof why, "%s's entry function refused the instance (returned %ld)", in->m->name, rc); return why; }
    return NULL;
}

/* Ties every declared noise source to its noise output's place in the result block. A source that names
 * no noise output, or a place outside the block, or a terminal the model does not have, is a refusal:
 * dropping it would make the device quieter than its model with nothing to say so. */
static const char* resolve_noise(Instance* in) {
    static char why[512];
    if (in->nns > MAX_NOISE) { snprintf(why, sizeof why, "%s declares %d noise sources; this worker serves at most %d", in->m->name, in->nns, MAX_NOISE); return why; }
    for (int k = 0; k < in->nns; k++) {
        NoiseSrc* z = &in->ns[k];
        const Decl* d = NULL;
        for (int j = 0; j < in->ndecl; j++) if (in->decl[j].obj == z->out && in->decl[j].kind == KIND_NOISE) d = &in->decl[j];
        if (!d) { snprintf(why, sizeof why, "%s: noise source %s names no noise output", in->m->name, z->name); return why; }
        if (d->row < 1 || d->row > 3 || d->port < 1 || d->port > MAX_PARAMS + 1) { snprintf(why, sizeof why, "%s: noise output %s is written at row %d, column %d of the result block, outside it", in->m->name, d->name, d->row, d->port); return why; }
        if (z->np < 0 || z->np > in->m->pins || z->nn < 0 || z->nn > in->m->pins || z->np == z->nn) { snprintf(why, sizeof why, "%s: noise source %s joins terminals %d and %d of %d", in->m->name, z->name, z->np, z->nn, in->m->pins); return why; }
        z->row = d->row; z->col = d->port;
    }
    return NULL;
}

static void learn_noise(Model* m);
static const char* build(Instance* in) {
    static char why[512];
    learn_noise(in->m);                     /* the model's own sources and its thermal pairs, once */
    const char* bad = run_entry(in);
    if (bad) return bad;
    if ((bad = resolve_noise(in))) return bad;
    int ok; long rc = 0;
    /* the parameter function: the declaration whose arguments are named */
    in->calc_decl = -1;
    for (int k = 0; k < in->ndecl; k++) if (in->decl[k].nargs > 0) { in->calc_decl = k; in->calc = in->decl[k].fn; break; }
    for (int k = 0; k < in->ndecl; k++) if (in->decl[k].kind >= 0 && in->decl[k].fn) { in->eval = in->decl[k].fn; break; }
    if (!in->calc) { snprintf(why, sizeof why, "%s declared no parameter function", in->m->name); return why; }
    if (!in->eval) { snprintf(why, sizeof why, "%s declared no evaluation function", in->m->name); return why; }

    /* the branches: every one must be bound to an output and share one control list */
    for (int k = 0; k < in->ndecl; k++) {
        Decl* d = &in->decl[k];
        if (d->kind != KIND_CURRENT && d->kind != KIND_CHARGE) continue;
        int carried = 0;
        for (int j = 0; j < in->nbr; j++) if ((d->kind == KIND_CURRENT ? in->br[j].iport : in->br[j].qport) == d->port) carried = 1;
        if (!carried) { snprintf(why, sizeof why, "%s: output %s is bound to no branch", in->m->name, d->name); return why; }
        if (d->port < 1 || d->port > MAX_PORT) { snprintf(why, sizeof why, "%s: output %s has port %d", in->m->name, d->name, d->port); return why; }
    }
    int nb = 0;
    for (int k = 0; k < in->nbr; k++) {
        Branch* b = &in->br[k];
        if (!b->iport && !b->qport) continue;   /* a noise-only branch */
        if (b->np < 1 || b->np > in->m->pins || b->nn < 1 || b->nn > in->m->pins) { snprintf(why, sizeof why, "%s: branch %s joins terminals %d and %d of %d", in->m->name, b->name, b->np, b->nn, in->m->pins); return why; }
        if (nb == 0) {
            in->nctrl = b->nctrl;
            memcpy(in->cp, b->cp, sizeof in->cp); memcpy(in->cn, b->cn, sizeof in->cn);
        } else if (b->nctrl != in->nctrl || memcmp(b->cp, in->cp, sizeof(int) * (size_t)b->nctrl) || memcmp(b->cn, in->cn, sizeof(int) * (size_t)b->nctrl)) {
            snprintf(why, sizeof why, "%s: branch %s is controlled by different terminals than the others, which this worker does not support", in->m->name, b->name); return why;
        }
        for (int c = 0; c < b->nctrl; c++)
            if (b->cp[c] < 1 || b->cp[c] > in->m->pins || b->cn[c] < 1 || b->cn[c] > in->m->pins) { snprintf(why, sizeof why, "%s: branch %s's control %d is not between two terminals", in->m->name, b->name, c + 1); return why; }
        nb++;
    }
    if (nb == 0) { snprintf(why, sizeof why, "%s declared no current or charge branch", in->m->name); return why; }

    /* the parameter function, once: the instance's values in its declared argument order */
    Decl* cd = &in->decl[in->calc_decl];
    double vals[MAX_PARAMS]; double* args[MAX_PARAMS];
    for (int a = 0; a < cd->nargs; a++) {
        double v = 0;
        char src = resolve(in, cd->arg[a], &v);
        int kelvin = src == 't';                /* the value is a temperature in kelvin */
        char param[64] = "";
        if (!src && map_argument(in->m->name, cd->arg[a], param, sizeof param)) { src = resolve(in, param, &v); kelvin = 1; }
        if (!src) {
            snprintf(why, sizeof why, "%s's parameter function takes '%s', and neither the instance nor the map file gives it a value", in->m->name, cd->arg[a]);
            return why;
        }
        if (kelvin && map_celsius(in->m->name, cd->arg[a])) { v -= 273.15; src = 'c'; }
        in->source[a] = src; in->args[a] = v;
        vals[a] = v; args[a] = &vals[a];
        /* The device temperature: the argument the map lists as one, directly or through "arguments". */
        if (!in->deviceK && (map_temperature(in->m->name, cd->arg[a]) || (kelvin && map_temperature(in->m->name, param))))
            in->deviceK = src == 'c' ? v + 273.15 : v;
    }
    if (!in->deviceK) in->deviceK = in->temperatureK;
    if (in->m->nthermal < 0) {
        snprintf(why, sizeof why, "%s: the map's \"thermalNoise\", \"thermalLoops\" or \"thermalSkip\" does not fit its %d terminals (0-based)", in->m->name, in->m->pins);
        return why;
    }
    if (in->m->nthermal > 0 && !(in->deviceK > 0)) {
        snprintf(why, sizeof why, "%s: the map serves thermal noise, and no device temperature reaches the model (list its temperature argument under \"temperature\")", in->m->name);
        return why;
    }
    State* s = calloc(1, sizeof *s);
    if (!s) return "out of memory";
    state_init(s, in, cd->nargs, args, NULL);
    GUARDED(ok, rc = in->calc(s));
    (void)rc;
    if (!ok) { free(s); snprintf(why, sizeof why, "%s's parameter function: %s", in->m->name, fault_text()); return why; }
    in->result = calloc(MAX_PARAMS + 2, sizeof(double));
    memcpy(in->result, s->res[1], sizeof(double) * (MAX_PARAMS + 2));
    free(s);
    return NULL;
}

/* ================================================================ eval */
static double g_I[MAXPINS], g_Q[MAXPINS], g_G[MAXPINS][MAXPINS], g_C[MAXPINS][MAXPINS];
static double g_N[MAX_NOISE + MAX_THERMAL]; /* the noise sources' densities, A^2/Hz, of the last evaluation */

static int eval_one(Instance* in, const double* v) {
    int n = in->m->pins;
    for (int i = 0; i < n; i++) { g_I[i] = g_Q[i] = 0; memset(g_G[i], 0, sizeof(double) * (size_t)n); memset(g_C[i], 0, sizeof(double) * (size_t)n); }
    double ctrl[MAX_CTRL];
    for (int c = 0; c < in->nctrl; c++) ctrl[c] = v[in->cp[c] - 1] - v[in->cn[c] - 1];
    static State s;
    double* arg = in->result + 1;            /* the parameter function's results, as one vector */
    state_init(&s, in, 1, &arg, ctrl);
    int ok; long rc = 0;
    GUARDED(ok, rc = in->eval(&s));
    if (!ok) { LOGF("%s: evaluation failed: %s\n", in->m->name, fault_text()); return 0; }
    (void)rc;
    for (int k = 0; k < in->nns; k++) g_N[k] = s.res[in->ns[k].row][in->ns[k].col];
    for (int k = 0; k < in->nbr; k++) {
        const Branch* b = &in->br[k];
        for (int cur = 1; cur >= 0; cur--) {
        int port = cur ? b->iport : b->qport;
        if (!port) continue;
        int p = b->np - 1, q = b->nn - 1;
        double val = cur ? s.I[port] : s.Q[port];
        const double* d = cur ? s.dI[port] : s.dQ[port];
        double* out = cur ? g_I : g_Q;
        double (*J)[MAXPINS] = cur ? g_G : g_C;
        if (!isfinite(val)) { LOGF("%s: branch %s's %s is not finite\n", in->m->name, b->name, cur ? "current" : "charge"); return 0; }
        /* A branch's value flows INTO its first terminal and out of its second. */
        out[p] += val; out[q] -= val;
        for (int c = 0; c < in->nctrl; c++) {
            double dv = d[c + 1];
            if (dv == 0) continue;
            if (!isfinite(dv)) return 0;
            int a = in->cp[c] - 1, z = in->cn[c] - 1;
            J[p][a] += dv; J[p][z] -= dv;
            J[q][a] -= dv; J[q][z] += dv;
        }
        }
    }
    /* Thermal pairs: 4kT g, g = -(G[a][b] + G[b][a])/2, the pair's weight in the symmetric part of G, served as 0
     * when negative. Over every pair the model couples, that is 4kT (G + G^T)/2: the noise of a passive model at
     * the operating point, exact while no weight is negative. Each of the map's loops is closed first: V(d) = V(s) = -R I(s), so
     * G'[k][j] = G[k][j] - R (G[k][s] + G[k][d]) G[s][j] / (1 + R (G[s][s] + G[s][d])). */
    const Model* m = in->m;
    double (*G)[MAXPINS] = g_G;
    if (m->nthermal > 0 && m->nloop > 0) {
        static double Gl[MAXPINS][MAXPINS];
        int n = m->pins;
        for (int i = 0; i < n; i++) memcpy(Gl[i], g_G[i], sizeof(double) * (size_t)n);
        for (int l = 0; l < m->nloop; l++) {
            int s = m->loopPin[l][0], d = m->loopPin[l][1];
            double R = m->loopOhms[l], den = 1 + R * (Gl[s][s] + Gl[s][d]);
            if (!(fabs(den) > 1e-300)) { LOGF("%s: thermal loop %d-%d is singular at this bias\n", m->name, s, d); return 0; }
            double col[MAXPINS], row[MAXPINS];
            for (int k = 0; k < n; k++) { col[k] = Gl[k][s] + Gl[k][d]; row[k] = Gl[s][k]; }
            for (int k = 0; k < n; k++)
                for (int j = 0; j < n; j++) Gl[k][j] -= R * col[k] * row[j] / den;
        }
        G = Gl;
    }
    for (int k = 0; k < m->nthermal; k++) {
        int a = m->thermal[k][0], b = m->thermal[k][1];
        double g = -0.5 * (G[a][b] + G[b][a]);
        g_N[in->nns + k] = g > 0 && !in->thermalOff ? 4.0 * 1.380649e-23 * in->deviceK * g : 0.0;
    }
    return 1;
}

/* ================================================================ commands */
/* A model's noise sources, from one run of its entry with no parameters set: what describe reports. */
static void learn_noise(Model* m) {
    if (m->nnoise != -1) return;
    Instance* in = calloc(1, sizeof *in);
    if (!in) { m->nnoise = -2; return; }
    in->m = m;
    const char* why = run_entry(in);
    if (!why) why = resolve_noise(in);
    if (why) { LOGF("describe %s: %s; it is listed with no noise sources\n", m->name, why); m->nnoise = -2; }
    else { m->nnoise = in->nns; memcpy(m->noise, in->ns, sizeof(NoiseSrc) * (size_t)in->nns); }
    if (!why && m->thermalAll && m->nthermal == 0) {
        /* Every (row, column) a current branch writes into G -- its two terminals by its controls' terminals -- with the
         * loops' fill-in; a pair is served when either of its entries can be written and it touches no loop's pin
         * and no terminal the map lists under "thermalSkip" (a heat port, which carries power, not current). */
        static unsigned char P[MAXPINS][MAXPINS];
        int n = m->pins;
        memset(P, 0, sizeof P);
        for (int k = 0; k < in->nbr; k++) {
            const Branch* b = &in->br[k];
            if (!b->iport) continue;
            int rows[2] = { b->np - 1, b->nn - 1 };
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < b->nctrl; c++) {
                    int cols[2] = { b->cp[c] - 1, b->cn[c] - 1 };
                    for (int s = 0; s < 2; s++)
                        if (rows[r] >= 0 && cols[s] >= 0 && rows[r] < n && cols[s] < n) P[rows[r]][cols[s]] = 1;
                }
        }
        unsigned char onLoop[MAXPINS] = { 0 };
        for (int k = 0; k < m->nskip; k++) onLoop[m->skip[k]] = 1;
        for (int l = 0; l < m->nloop; l++) {
            int s = m->loopPin[l][0], d = m->loopPin[l][1];
            onLoop[s] = onLoop[d] = 1;
            for (int k = 0; k < n; k++)
                if (P[k][s] || P[k][d])
                    for (int j = 0; j < n; j++) if (P[s][j]) P[k][j] = 1;
        }
        m->nthermal = 0;
        for (int a = 0; a < n && m->nthermal >= 0; a++)
            for (int b = a + 1; b < n; b++) {
                if (!(P[a][b] || P[b][a]) || onLoop[a] || onLoop[b]) continue;
                if (m->nthermal >= MAX_THERMAL) { LOGF("%s: more than %d thermal pairs\n", m->name, MAX_THERMAL); m->nthermal = -1; break; }
                m->thermal[m->nthermal][0] = a; m->thermal[m->nthermal][1] = b; m->nthermal++;
            }
        if (m->nthermal >= 0) LOGF("describe %s: %d thermal pairs from its branches\n", m->name, m->nthermal);
    }
    release(in);
}

/* The instance parameter that switches the map's thermal noise, declared for a model the map gives thermal noise
 * (unless the model has a parameter of that name). 1, its default, serves it; 0 serves zero in its place, so the part
 * reproduces a host that gives the model only the noise it declares. */
static const char THERMAL_PARAM[] = "thermalNoise";
static int has_thermal_param(Model* m) {
    learn_noise(m);
    if (m->nthermal <= 0) return 0;
    for (int p = 0; p < m->nparams; p++) if (!strcmp(m->param[p], THERMAL_PARAM)) return 0;
    return 1;
}

static void cmd_describe(void) {
    size_t cap = 1 << 16, o = 0; char* out = malloc(cap);
    if (!out) { send_err("out of memory"); return; }
    #define PUT(...) do { int w = snprintf(out + o, cap - o, __VA_ARGS__); if (w > 0) o += (size_t)w; if (o + 512 > cap) { cap *= 2; char* nb = realloc(out, cap); if (!nb) { free(out); send_err("out of memory"); return; } out = nb; } } while (0)
    /* statelessInstances: an instance evaluates from the voltages it is given alone (eval_one keeps nothing between
       calls), so the host may keep a released instance for the next create with the same parameters and run this
       worker as several processes. */
    PUT("{\"ok\":true,\"protocol\":1,\"statelessInstances\":true,\"types\":[");
    for (int i = 0; i < g_nmodel; i++) {
        Model* m = &g_model[i];
        PUT("%s{\"typeId\":\"%s\",\"displayName\":\"%s\",\"externalPinCount\":%d,\"internalNodeCount\":0,"
            "\"nonlinear\":true,\"linear\":false,\"params\":[", i ? "," : "", m->name, m->name, m->pins);
        for (int p = 0; p < m->nparams; p++) PUT("%s{\"name\":\"%s\",\"kind\":\"double\"}", p ? "," : "", m->param[p]);
        if (has_thermal_param(m)) PUT("%s{\"name\":\"%s\",\"kind\":\"double\"}", m->nparams ? "," : "", THERMAL_PARAM);
        PUT("],\"nodes\":[");
        for (int n = 0; n < m->pins; n++) PUT("%s{\"index\":%d,\"external\":true,\"slavedTo\":null}", n ? "," : "", n);
        PUT("],\"noise\":[");
        learn_noise(m);
        /* Terminal t is node t-1; 0, the ground reference, is -1. */
        for (int k = 0; k < m->nnoise; k++)
            PUT("%s{\"name\":\"%s\",\"nodes\":[%d,%d]}", k ? "," : "", m->noise[k].name, m->noise[k].np - 1, m->noise[k].nn - 1);
        for (int k = 0; k < m->nthermal; k++)
            PUT("%s{\"name\":\"thermal_%d_%d\",\"nodes\":[%d,%d]}", (m->nnoise > 0 || k) ? "," : "",
                m->thermal[k][0], m->thermal[k][1], m->thermal[k][0], m->thermal[k][1]);
        PUT("]}");
    }
    PUT("]}");
    #undef PUT
    send_frame(out, NULL, 0);
    free(out);
}

static void cmd_create(const char* js, size_t jl) {
    char typeId[128];
    if (!json_str(js, jl, "typeId", typeId, sizeof typeId)) { send_err("missing typeId"); return; }
    Model* m = NULL;
    for (int i = 0; i < g_nmodel; i++) if (!strcmp(g_model[i].name, typeId)) m = &g_model[i];
    if (!m) { send_err("unknown typeId"); return; }
    int h = -1;
    for (int i = 0; i < MAX_INST; i++) if (!g_inst[i]) { h = i; break; }
    if (h < 0) { send_err("no free instance handles"); return; }
    Instance* in = g_inst[h] = calloc(1, sizeof *in);
    if (!in) { send_err("out of memory"); return; }
    in->m = m;
    if (!json_num(js, jl, "temperatureK", &in->temperatureK)) in->temperatureK = 0;

    size_t pl; const char* pobj = json_object(js, jl, "params", &pl);
    if (pobj)
        for (int p = 0; p < m->nparams && in->nset < MAX_PARAMS; p++) {
            double d;
            if (json_num(pobj, pl, m->param[p], &d)) { snprintf(in->setname[in->nset], 64, "%s", m->param[p]); in->setval[in->nset++] = d; }
        }

    const char* why = build(in);
    if (!why && pobj && has_thermal_param(m)) {
        double d;
        if (json_num(pobj, pl, THERMAL_PARAM, &d)) in->thermalOff = d == 0;
    }
    if (!why) {
        learn_noise(m);
        int same = m->nnoise == in->nns;
        for (int k = 0; same && k < in->nns; k++)
            same = m->noise[k].np == in->ns[k].np && m->noise[k].nn == in->ns[k].nn && m->noise[k].row == in->ns[k].row && m->noise[k].col == in->ns[k].col;
        static char diff[256];
        if (!same) { snprintf(diff, sizeof diff, "%s declares %d noise source(s) with these parameters and %d at describe; this worker needs one set per model", m->name, in->nns, m->nnoise < 0 ? 0 : m->nnoise); why = diff; }
    }
    if (why) { LOGF("create %s: %s\n", m->name, why); free_instance(h); send_err(why); return; }
    in->used = 1;

    /* One line per create: what the model was given, with defaults marked. */
    {
        char b[4096]; size_t o = 0;
        o += (size_t)snprintf(b, sizeof b, "create %s:", m->name);
        Decl* cd = &in->decl[in->calc_decl];
        for (int a = 0; a < cd->nargs && o + 80 < sizeof b; a++) {
            const char* tag = in->source[a] == 'm' ? "(default)" : in->source[a] == 't' ? "(temperature)" : in->source[a] == 'c' ? "(celsius)" : "";
            o += (size_t)snprintf(b + o, sizeof b - o, " %s=%.6g%s", cd->arg[a], in->args[a], tag);
        }
        LOGF("%s%s; %d branches, %d controls\n", b, in->thermalOff ? " thermalNoise=0" : "", in->nbr, in->nctrl);
    }

    double v0[MAXPINS] = {0};
    int ok = eval_one(in, v0);
    char out[256];
    snprintf(out, sizeof out, "{\"ok\":true,\"handle\":%d,\"pinCount\":%d,\"externalPinCount\":%d,"
             "\"internalNodeCount\":0,\"probeEval\":%s,\"delayPairs\":[]}", h, m->pins, m->pins, ok ? "true" : "false");
    send_frame(out, NULL, 0);
}

static void cmd_eval(const char* js, size_t jl, const double* bin, uint32_t binLen) {
    double dh, dc;
    if (!json_num(js, jl, "handle", &dh) || !json_num(js, jl, "count", &dc)) { send_err("missing handle/count"); return; }
    int h = (int)dh, count = (int)dc;
    if (h < 0 || h >= MAX_INST || !g_inst[h] || !g_inst[h]->used) { send_err("bad handle"); return; }
    if (count <= 0) { send_err("count must be positive"); return; }
    Instance* in = g_inst[h];
    int n = in->m->pins;
    if ((size_t)binLen < (size_t)n * (size_t)count * sizeof(double)) { send_err("short eval payload"); return; }
    size_t per = (size_t)(2 * n + 2 * n * n);
    size_t outLen = ((size_t)count + per * (size_t)count) * sizeof(double);
    double* out = malloc(outLen);
    if (!out) { send_err("out of memory"); return; }
    double* body = out + count;
    for (int k = 0; k < count; k++) {
        out[k] = eval_one(in, bin + (size_t)k * (size_t)n) ? 1.0 : 0.0;
        double* w = body + (size_t)k * per;
        memcpy(w, g_I, sizeof(double) * (size_t)n); w += n;
        memcpy(w, g_Q, sizeof(double) * (size_t)n); w += n;
        for (int i = 0; i < n; i++) { memcpy(w, g_G[i], sizeof(double) * (size_t)n); w += n; }
        for (int i = 0; i < n; i++) { memcpy(w, g_C[i], sizeof(double) * (size_t)n); w += n; }
    }
    char hdr[256];
    snprintf(hdr, sizeof hdr, "{\"ok\":true,\"count\":%d,\"pinCount\":%d,"
             "\"layout\":\"status[count],then per vector I[n],Q[n],G[n*n],C[n*n]\"}", count, n);
    send_frame(hdr, out, (uint32_t)outLen);
    free(out);
}

/* noise / noise_batch: each state evaluated as eval evaluates it, then every source's density at every
 * frequency asked. A model's noise outputs carry no frequency, so a density is the same at each. */
static void noise_reply(const char* js, size_t jl, const double* bin, uint32_t binLen, int batch) {
    double dh, dc = 1, df;
    if (!json_num(js, jl, "handle", &dh) || !json_num(js, jl, "freqCount", &df) || (batch && !json_num(js, jl, "count", &dc))) { send_err(batch ? "missing handle/count/freqCount" : "missing handle/freqCount"); return; }
    int h = (int)dh, count = (int)dc, F = (int)df;
    if (h < 0 || h >= MAX_INST || !g_inst[h] || !g_inst[h]->used) { send_err("bad handle"); return; }
    if (count <= 0 || F < 0) { send_err("count must be positive and freqCount not negative"); return; }
    Instance* in = g_inst[h];
    int n = in->m->pins, S = in->nns + in->m->nthermal;
    if ((size_t)binLen != ((size_t)n * (size_t)count + (size_t)F) * sizeof(double)) { send_err("the noise payload is not count*n voltages then freqCount frequencies"); return; }
    size_t outLen = (size_t)count * (size_t)F * (size_t)S * sizeof(double);
    double* out = malloc(outLen ? outLen : 1);
    if (!out) { send_err("out of memory"); return; }
    for (int t = 0; t < count; t++) {
        if (!eval_one(in, bin + (size_t)t * (size_t)n)) { free(out); send_err("the model's evaluation failed at a noise bias"); return; }
        for (int k = 0; k < S; k++)
            if (!isfinite(g_N[k]) || g_N[k] < 0) {
                static char why[256];
                snprintf(why, sizeof why, "%s: noise source %s's density is %g", in->m->name, k < in->nns ? in->ns[k].name : "thermal", g_N[k]);
                free(out); send_err(why); return;
            }
        for (int f = 0; f < F; f++) memcpy(out + ((size_t)t * (size_t)F + (size_t)f) * (size_t)S, g_N, sizeof(double) * (size_t)S);
    }
    char hdr[160];
    if (batch) snprintf(hdr, sizeof hdr, "{\"ok\":true,\"sourceCount\":%d,\"count\":%d,\"freqCount\":%d}", S, count, F);
    else       snprintf(hdr, sizeof hdr, "{\"ok\":true,\"sourceCount\":%d,\"freqCount\":%d}", S, F);
    send_frame(hdr, out, (uint32_t)outLen);
    free(out);
}

static void cmd_defaults(const char* js, size_t jl) {
    char typeId[128];
    if (!json_str(js, jl, "typeId", typeId, sizeof typeId)) { send_err("missing typeId"); return; }
    Model* m = NULL;
    for (int i = 0; i < g_nmodel; i++) if (!strcmp(g_model[i].name, typeId)) m = &g_model[i];
    if (!m) { send_err("unknown typeId"); return; }
    char out[8192]; size_t o = 0;
    o += (size_t)snprintf(out, sizeof out, "{\"ok\":true,\"params\":[");
    int first = 1;
    for (int p = 0; p < m->nparams && o + 200 < sizeof out; p++) {
        double v;
        if (!map_default(m->name, m->param[p], &v) || !isfinite(v)) continue;
        o += (size_t)snprintf(out + o, sizeof out - o, "%s{\"name\":\"%s\",\"value\":%.17g}", first ? "" : ",", m->param[p], v);
        first = 0;
    }
    if (has_thermal_param(m))
        o += (size_t)snprintf(out + o, sizeof out - o, "%s{\"name\":\"%s\",\"value\":1}", first ? "" : ",", THERMAL_PARAM);
    snprintf(out + o, sizeof out - o, "]}");
    send_frame(out, NULL, 0);
}

static void cmd_destroy(const char* js, size_t jl) {
    double dh;
    if (!json_num(js, jl, "handle", &dh)) { send_err("missing handle"); return; }
    int h = (int)dh;
    if (h < 0 || h >= MAX_INST || !g_inst[h] || !g_inst[h]->used) { send_err("bad handle"); return; }
    free_instance(h);
    send_frame("{\"ok\":true}", NULL, 0);
}

/* Every command but shutdown, which the shared loop answers itself. */
static int dispatch(const char* cmd, const char* js, size_t jl, const unsigned char* bin, uint32_t bl) {
    if      (!strcmp(cmd, "describe")) cmd_describe();
    else if (!strcmp(cmd, "create"))   cmd_create(js, jl);
    else if (!strcmp(cmd, "eval"))     cmd_eval(js, jl, (const double*)bin, bl);
    else if (!strcmp(cmd, "noise"))       noise_reply(js, jl, (const double*)bin, bl, 0);
    else if (!strcmp(cmd, "noise_batch")) noise_reply(js, jl, (const double*)bin, bl, 1);
    else if (!strcmp(cmd, "defaults")) cmd_defaults(js, jl);
    else if (!strcmp(cmd, "destroy"))  cmd_destroy(js, jl);
    else return 0;
    return 1;
}

/* ================================================================ start-up */
static char* slurp(const char* path, size_t* len) {
    FILE* f = fopen(path, "rb");
    if (!f) return NULL;
    fseek(f, 0, SEEK_END); long n = ftell(f); fseek(f, 0, SEEK_SET);
    char* b = n >= 0 ? malloc((size_t)n + 1) : NULL;
    if (!b || fread(b, 1, (size_t)n, f) != (size_t)n) { fclose(f); free(b); return NULL; }
    fclose(f); b[n] = 0; *len = (size_t)n; return b;
}

/* Binds every callback slot the library hands over: by the map's neutral name, else to a trap. */
static int bind_groups(void** groups, int* gsz, int ng) {
    size_t cl; const char* cb = json_object(g_map, g_mlen, "callbacks", &cl);
    int bound = 0, trapped = 0, ntrap = 0;
    for (int g = 0; g < ng; g++) {
        void** sl = (void**)groups[g];
        if (!sl) continue;
        for (int i = 0; i < gsz[g]; i++) {
            if (!sl[i]) continue;
            const char* slot = (const char*)sl[i];
            char neutral[64] = "";
            if (cb) json_str(cb, cl, slot, neutral, sizeof neutral);
            void* fn = NULL;
            if (neutral[0]) {
                for (size_t k = 0; k < sizeof g_neutral / sizeof *g_neutral; k++) if (!strcmp(g_neutral[k].name, neutral)) fn = g_neutral[k].fn;
                if (!fn) {
                    fprintf(stderr, "centry-worker: the map binds slot '%s' to '%s', which is not a neutral callback. Known:", slot, neutral);
                    for (size_t k = 0; k < sizeof g_neutral / sizeof *g_neutral; k++) fprintf(stderr, " %s", g_neutral[k].name);
                    fprintf(stderr, "\n");
                    return 0;
                }
                bound++;
            } else {
                if (ntrap >= (int)(sizeof g_trap_name / sizeof *g_trap_name)) return 0;
                g_trap_name[ntrap] = strdup(slot);
                fn = stub(TRAP_BASE + ntrap++);
                trapped++;
            }
            sl[i] = fn;
        }
    }
    LOGF("callback slots: %d bound by the map, %d trapped\n", bound, trapped);
    return 1;
}

int main(int argc, char** argv) {
    g_log = stderr;
    g_verbose = getenv("CRF_WORKER_LOG") != NULL;
    if (argc < 3) { fprintf(stderr, "usage: %s <model-library> <map.json>\n", argc ? argv[0] : "centry_worker"); return 2; }

    size_t mlen = 0; char* map = slurp(argv[2], &mlen);
    if (!map) { fprintf(stderr, "centry-worker: cannot read the map file %s\n", argv[2]); return 1; }
    g_map = map; g_mlen = mlen;
    char entryName[128];
    if (!json_str(map, mlen, "entry", entryName, sizeof entryName)) { fprintf(stderr, "centry-worker: the map file %s names no \"entry\"\n", argv[2]); return 1; }

    wp_binary_stdio();
    install_fault_handlers();
    for (int k = 0; k < CTX_SLOTS; k++) g_ctx_stub[k] = stub(k);

#ifdef _WIN32
    wchar_t wpath[4096];
    if (!MultiByteToWideChar(CP_UTF8, 0, argv[1], -1, wpath, 4096)) { fprintf(stderr, "centry-worker: bad library path\n"); return 1; }
    HMODULE lib = LoadLibraryExW(wpath, NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!lib) { fprintf(stderr, "centry-worker: cannot load %s (error %lu)\n", argv[1], (unsigned long)GetLastError()); return 1; }
    init_fn init = (init_fn)(void*)GetProcAddress(lib, entryName);
#else
    const char* why = NULL;
    pe_image* im = pe_load(argv[1], NULL, &why);
    if (!im) { fprintf(stderr, "centry-worker: %s\n", why); return 1; }
    init_fn init = (init_fn)pe_export(im, entryName);
#endif
    if (!init) { fprintf(stderr, "centry-worker: %s exports no '%s'\n", argv[1], entryName); return 1; }

    char* kind = "model";
    int a = 0, b = 0, c = 0, d = 0, e = 0, ng = 0;
    void* groups[64] = {0}; int gsz[64] = {0}, greq[64] = {0}; char* gname[64] = {0}; void* last = NULL;
    int ok; int rc = 0;
    GUARDED(ok, rc = init(&kind, &a, &b, &c, &d, &e, groups, gsz, greq, gname, &ng, &last));
    if (!ok) { fprintf(stderr, "centry-worker: '%s': %s\n", entryName, fault_text()); return 1; }
    if (ng < 0 || ng > 64) { fprintf(stderr, "centry-worker: '%s' reported %d callback groups\n", entryName, ng); return 1; }
    LOGF("'%s' -> 0x%x, %d callback groups\n", entryName, (unsigned)rc, ng);
    if (!bind_groups(groups, gsz, ng)) return 1;

    /* The model table: 48-byte records {name, entry, terminal signature, -, parameter table, count}. */
    for (const uint8_t* rec = (const uint8_t*)kind; rec && g_nmodel < MAX_MODELS; rec += 48) {
        const char* name; memcpy(&name, rec, 8);
        if (!name) break;
        Model* m = &g_model[g_nmodel];
        memset(m, 0, sizeof *m);
        m->name = name;
        memcpy(&m->entry, rec + 8, 8);
        const char* sig; memcpy(&sig, rec + 16, 8);
        m->pins = sig ? (int)strlen(sig) : 0;
        const uint8_t* pt; memcpy(&pt, rec + 32, 8);
        int np; memcpy(&np, rec + 40, 4);
        if (np < 0 || np > MAX_PARAMS) np = 0;
        for (int p = 0; p < np && pt; p++) { const char* pn; memcpy(&pn, pt + 48 * (size_t)p + 8, 8); if (pn) m->param[m->nparams++] = pn; }
        if (!m->entry || m->pins <= 0 || m->pins > MAXPINS) { LOGF("skipping %s: %d terminals\n", name, m->pins); continue; }
        m->nnoise = -1;
        /* The map's thermal pairs; a malformed list, or a pair the model does not have, refuses every create. */
        { size_t ml; const char* mm = map_model(m->name, &ml); char all[8];
          m->thermalAll = mm && json_str(mm, ml, "thermalNoise", all, sizeof all) && !strcmp(all, "all"); }
        { static double tp[MAX_THERMAL * 2];
          m->nthermal = m->thermalAll ? 0 : map_tuples(m->name, "thermalNoise", 2, tp, MAX_THERMAL);
          for (int k = 0; k < m->nthermal; k++) {
              m->thermal[k][0] = (int)tp[2 * k]; m->thermal[k][1] = (int)tp[2 * k + 1];
              if (tp[2 * k] != m->thermal[k][0] || tp[2 * k + 1] != m->thermal[k][1]
                  || m->thermal[k][0] < 0 || m->thermal[k][0] >= m->pins || m->thermal[k][1] < 0 || m->thermal[k][1] >= m->pins
                  || m->thermal[k][0] == m->thermal[k][1]) { m->nthermal = -1; break; }
          }
          double lp[MAX_LOOPS * 3];
          m->nloop = map_tuples(m->name, "thermalLoops", 3, lp, MAX_LOOPS);
          for (int l = 0; l < m->nloop; l++) {
              m->loopPin[l][0] = (int)lp[3 * l]; m->loopPin[l][1] = (int)lp[3 * l + 1]; m->loopOhms[l] = lp[3 * l + 2];
              if (lp[3 * l] != m->loopPin[l][0] || lp[3 * l + 1] != m->loopPin[l][1] || !(lp[3 * l + 2] > 0)
                  || m->loopPin[l][0] < 0 || m->loopPin[l][0] >= m->pins || m->loopPin[l][1] < 0 || m->loopPin[l][1] >= m->pins
                  || m->loopPin[l][0] == m->loopPin[l][1]) { m->nloop = -1; break; }
          }
          double sk[MAXPINS_MODEL];
          m->nskip = map_tuples(m->name, "thermalSkip", 1, sk, MAXPINS_MODEL);
          for (int k = 0; k < m->nskip; k++) {
              m->skip[k] = (int)sk[k];
              if (sk[k] != m->skip[k] || m->skip[k] < 0 || m->skip[k] >= m->pins) { m->nskip = -1; break; }
          }
          if (m->nskip < 0) { m->nthermal = -1; LOGF("%s: the map's \"thermalSkip\" is not a list of terminals of its %d terminals; every create is refused\n", m->name, m->pins); }
          if (m->nloop < 0) { m->nthermal = -1; LOGF("%s: the map's \"thermalLoops\" is not a list of [sense, drive, ohms] of its %d terminals; every create is refused\n", m->name, m->pins); }
        }
        if (m->nthermal < 0) LOGF("%s: the map's \"thermalNoise\" is not a list of [a, b] pairs of its %d terminals (0-based); every create is refused\n", m->name, m->pins);
        g_nmodel++;
    }
    LOGF("worker ready: %d models, model=%s\n", g_nmodel, argv[1]);

    wp_serve(dispatch);
    return 0;
}
