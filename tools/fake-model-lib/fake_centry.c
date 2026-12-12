/* fake_centry.c -- a test-only model library of the C-ENTRY kind, for the C-entry worker
 * (tools/senior-worker/centry_worker.c) to load on a machine with no vendor kit on it.
 *
 * Written from the ABI, not shared with the worker: it references no project in this repository and
 * links no C runtime, so the DLL it builds has no imports at all and a failure is the worker's.
 *
 * One exported entry point, crf_fake_centry_init. It returns a table of three models and one group of
 * named callback slots, each slot holding its own name until the host replaces it:
 *   crf_fake_exp     -- the map file binds it to the neutral "exp"
 *   crf_fake_unbound -- nothing binds it; calling it must fail the evaluation, naming it
 *
 * CRF_CENTRY_DIODE, terminals (a, k, d), parameters Is, N, Cj, Gm, Go. Controls v1 = V(a)-V(k) and
 * v2 = V(d)-V(k).
 *   current branch a->k:  Is*(exp(v1/(N*Vt)) - 1)            (exp through the bound callback)
 *   charge  branch a->k:  Cj*v1
 *   current branch d->k:  Gm*v1 + Go*v2                      (depends on BOTH controls)
 *   noise source  d->k:   4*k*300*Go       A^2/Hz              (thermal, at 300 K)
 *   noise source  a->k:   2*q*|I(a->k)|    A^2/Hz              (shot: depends on the bias)
 * Each noise density is a NOISE output the evaluation writes into row 3 of the result block, as
 * a library of this kind does, and a noise source (context slot 0x138) ties it to two terminals.
 * CRF_CENTRY_TRAP: the same, but its evaluation calls crf_fake_unbound.
 * CRF_CENTRY_CHANNEL, terminals (x, y, s, s0, d, d0), the same parameters. Controls v1 = V(x)-V(y) and
 * v2 = V(d)-V(d0); no charge, no noise. A channel driven through a wrapper loop, as a delayed one is:
 *   current branch x->y:   Gm*v2                            (the channel, driven from d)
 *   current branch s->s0:  Go*v1                            (its sense)
 *
 * Build: build.sh centry  ->  build/fake_centry.dll  (x86-64 Windows, zig cc). */
#include <stdint.h>

#define MSABI __attribute__((ms_abi))
#define EXPORT __attribute__((dllexport))

typedef double (MSABI *param_fn)(void* ctx, const char* name, double fallback);
typedef void*  (MSABI *obj_fn)(void* ctx, ...);
typedef double (MSABI *math_fn)(double);

/* ---- host context slots (byte offsets) */
#define C_PARAM   0x0c0
#define C_HANDLE  0x100
#define C_NODE    0x110
#define C_BRANCH  0x128
#define C_NOISE   0x138
#define C_DECLARE 0x180
#define C_BIND    0x1b8
#define SLOT(ctx, off) (*(void**)((char*)(ctx) + (off)))

/* ---- output kinds */
#define K_CURRENT 0x245LL
#define K_CHARGE  0x0a6LL
#define K_NOISE   0x386LL
#define JUNK      0x7ff8000000000000LL

/* ---- evaluation state (byte offsets) */
#define S_CTRL  0x48
#define S_DI    0x90
#define S_DQ    0x98
#define S_I     0xa0
#define S_Q     0xa8
#define S_RES   0xb0
#define S_NARGS 0xd0
#define S_VALS  0xe8
#define F(s, off, T) (*(T*)((char*)(s) + (off)))

/* ---- the callback group */
static void* g_slots[2] = { (void*)"crf_fake_exp", (void*)"crf_fake_unbound" };

/* ---- parameter function: Is N Cj Gm Go in, the same out, with N*Vt in place of N */
static const char* const g_args[5] = { "Cj", "Go", "Gm", "Is", "N" };   /* declared order */
static MSABI long calc(void* s) {
    double** vals = F(s, S_VALS, double**);
    double*  res  = F(s, S_RES, double**)[1];
    if (F(s, S_NARGS, int) != 5) return 1;
    for (int k = 1; k <= 5; k++) res[k] = *vals[k];
    res[5] = *vals[5] * 0.025852;                 /* N*Vt at 300 K */
    return 0;
}

static long eval_common(void* s, int trap) {
    const double* p = F(s, S_VALS, double**)[1];  /* the results, p[0] = the first */
    double Cj = p[0], Go = p[1], Gm = p[2], Is = p[3], NVt = p[4];
    const double* c = F(s, S_CTRL, double*);
    double v1 = c[0], v2 = c[1];
    double e = ((math_fn)g_slots[0])(v1 / NVt);
    if (trap) e += ((math_fn)g_slots[1])(0.0);
    double*  I  = F(s, S_I, double*);
    double*  Q  = F(s, S_Q, double*);
    double** dI = F(s, S_DI, double**);
    double** dQ = F(s, S_DQ, double**);
    I[1] = Is * (e - 1);   dI[1][1] = Is * e / NVt;
    I[2] = Gm * v1 + Go * v2; dI[2][1] = Gm; dI[2][2] = Go;
    Q[1] = Cj * v1;        dQ[1][1] = Cj;
    double* noise = F(s, S_RES, double**)[3];
    double i1 = I[1] < 0 ? -I[1] : I[1];
    noise[1] = 4 * 1.380649e-23 * 300 * Go;
    noise[2] = 2 * 1.602176634e-19 * i1;
    return 0;
}
static MSABI long eval_diode(void* s) { return eval_common(s, 0); }
static MSABI long eval_channel(void* s) {
    const double* p = F(s, S_VALS, double**)[1];
    double Go = p[1], Gm = p[2];
    const double* c = F(s, S_CTRL, double*);
    double*  I  = F(s, S_I, double*);
    double** dI = F(s, S_DI, double**);
    I[1] = Gm * c[1]; dI[1][1] = 0;  dI[1][2] = Gm;
    I[2] = Go * c[0]; dI[2][1] = Go; dI[2][2] = 0;
    return 0;
}
static MSABI long eval_trap(void* s)  { return eval_common(s, 1); }

/* ---- entry: declare everything against the host context */
static long entry_common(void* ctx, void* evalfn) {
    param_fn rd = (param_fn)SLOT(ctx, C_PARAM);
    for (int a = 0; a < 5; a++) rd(ctx, g_args[a], 0.0);

    obj_fn declare = (obj_fn)SLOT(ctx, C_DECLARE);
    void* cp = declare(ctx, "crf_fake_params", 0LL, (void*)calc, 0LL, 0LL, 5LL,
            g_args[0], g_args[1], g_args[2], g_args[3], g_args[4]);
    /* An output: a count, then -- with its evaluation function -- (name, object) pairs naming what that
     * function reads, then its kind, then its port three words on. The high halves are junk on
     * purpose: a 32-bit argument in a 64-bit slot carries whatever was there. */
    void* oi1 = declare(ctx, "out_i1", 1LL, evalfn, 0LL, 0LL, JUNK | 1, "crf_fake_params", cp,
                        JUNK | K_CURRENT, JUNK, JUNK, JUNK | 1);
    void* oi2 = declare(ctx, "out_i2", 2LL, (void*)0, 0LL, 0LL, JUNK | 1, JUNK | K_CURRENT, JUNK, JUNK, JUNK | 2);
    void* oq1 = declare(ctx, "out_q1", 3LL, (void*)0, 0LL, 0LL, JUNK | 1, JUNK | K_CHARGE,  JUNK, JUNK, JUNK | 1);
    /* A noise output names its result-block row two words after its kind and its column three after. */
    void* on1 = declare(ctx, "out_n1", 4LL, (void*)0, 0LL, 0LL, JUNK | 1, JUNK | K_NOISE, JUNK, JUNK | 3, JUNK | 1);
    void* on2 = declare(ctx, "out_n2", 5LL, (void*)0, 0LL, 0LL, JUNK | 1, JUNK | K_NOISE, JUNK, JUNK | 3, JUNK | 2);

    obj_fn node = (obj_fn)SLOT(ctx, C_NODE);
    void* a = node(ctx, 1LL, 0LL); void* k = node(ctx, 2LL, 0LL); void* d = node(ctx, 3LL, 0LL);

    obj_fn handle = (obj_fn)SLOT(ctx, C_HANDLE), branch = (obj_fn)SLOT(ctx, C_BRANCH), bind = (obj_fn)SLOT(ctx, C_BIND);
    struct { const char* name; void* p; void* n; void* out; long long elem; } b[3] = {
        { "I1", a, k, oi1, 1 }, { "I2", d, k, oi2, 2 }, { "Q1", a, k, oq1, 3 } };
    for (int i = 0; i < 3; i++) {
        void* owner = handle(ctx, b[i].elem, ctx);
        branch(owner, (void*)0, 0LL, b[i].name, b[i].p, b[i].n, 2LL, a, k, d, k);
        bind(ctx, b[i].out, handle(ctx, b[i].elem, (void*)0));
    }
    /* Noise sources: (element, -, -, name, n+, n-, its noise output, then settings the host does not need). */
    obj_fn noise = (obj_fn)SLOT(ctx, C_NOISE);
    noise(handle(ctx, 4LL, ctx), (void*)0, 0LL, "N_thermal", d, k, on1, 0x98bLL, 0LL);
    noise(handle(ctx, 5LL, ctx), (void*)0, 0LL, "N_shot", a, k, on2, 0x98bLL, 0LL);
    return 0;
}
static MSABI long entry_diode(void* ctx) { return entry_common(ctx, (void*)eval_diode); }
static MSABI long entry_channel(void* ctx) {
    param_fn rd = (param_fn)SLOT(ctx, C_PARAM);
    for (int a = 0; a < 5; a++) rd(ctx, g_args[a], 0.0);
    obj_fn declare = (obj_fn)SLOT(ctx, C_DECLARE);
    void* cp = declare(ctx, "crf_fake_params", 0LL, (void*)calc, 0LL, 0LL, 5LL,
            g_args[0], g_args[1], g_args[2], g_args[3], g_args[4]);
    void* oi1 = declare(ctx, "out_i1", 1LL, (void*)eval_channel, 0LL, 0LL, JUNK | 1, "crf_fake_params", cp,
                        JUNK | K_CURRENT, JUNK, JUNK, JUNK | 1);
    void* oi2 = declare(ctx, "out_i2", 2LL, (void*)0, 0LL, 0LL, JUNK | 1, JUNK | K_CURRENT, JUNK, JUNK, JUNK | 2);
    obj_fn node = (obj_fn)SLOT(ctx, C_NODE);
    void* n[6];
    for (int i = 0; i < 6; i++) n[i] = node(ctx, (long long)(i + 1), 0LL);
    obj_fn handle = (obj_fn)SLOT(ctx, C_HANDLE), branch = (obj_fn)SLOT(ctx, C_BRANCH), bind = (obj_fn)SLOT(ctx, C_BIND);
    struct { const char* name; void* p; void* q; void* out; long long elem; } b[2] = {
        { "I1", n[0], n[1], oi1, 1 }, { "I2", n[2], n[3], oi2, 2 } };
    for (int i = 0; i < 2; i++) {
        void* owner = handle(ctx, b[i].elem, ctx);
        branch(owner, (void*)0, 0LL, b[i].name, b[i].p, b[i].q, 2LL, n[0], n[1], n[4], n[5]);
        bind(ctx, b[i].out, handle(ctx, b[i].elem, (void*)0));
    }
    return 0;
}
static MSABI long entry_trap(void* ctx)  { return entry_common(ctx, (void*)eval_trap); }

/* ---- the model table: 48-byte records {name, entry, terminals, flags, parameter table, count} */
typedef struct { int64_t kind; const char* name; int64_t pad[4]; } ParamRec;
static ParamRec g_params[6] = {
    { 1, "Is", {0} }, { 1, "N", {0} }, { 1, "Cj", {0} }, { 1, "Gm", {0} }, { 1, "Go", {0} }, { 1, 0, {0} } };
typedef struct { const char* name; void* entry; const char* sig; int64_t flags; void* params; int64_t count; } ModelRec;
static ModelRec g_models[4] = {
    { "CRF_CENTRY_DIODE", (void*)entry_diode, "NNN", 1, g_params, 6 },
    { "CRF_CENTRY_TRAP",  (void*)entry_trap,  "NNN", 1, g_params, 6 },
    { "CRF_CENTRY_CHANNEL", (void*)entry_channel, "NNNNNN", 1, g_params, 6 },
    { 0, 0, 0, 0, 0, 0 } };

EXPORT MSABI int crf_fake_centry_init(char** kind, int* a, int* b, int* c, int* d, int* e,
                                      void** groups, int* gsz, int* greq, char** gname, int* ng, void** last) {
    (void)a; (void)b; (void)c; (void)d; (void)e; (void)last;
    *kind = (char*)g_models;
    groups[0] = g_slots; gsz[0] = 2; greq[0] = 0; gname[0] = (char*)"FAKE"; *ng = 1;
    return 0x10000;
}

/* No C runtime: the DLL's own entry point. */
MSABI int DllMainCRTStartup(void* h, unsigned reason, void* r) { (void)h; (void)reason; (void)r; return 1; }
