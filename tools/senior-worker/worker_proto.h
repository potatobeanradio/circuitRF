/*
 * worker_proto.h -- the device-worker protocol, shared by the workers in this folder.
 *
 * senior_worker.c and centry_worker.c host two different kinds of compiled model library and reach
 * them in different ways, but they answer circuitRF over ONE wire protocol. This is that protocol's
 * half that does not depend on the library: the framing, the error frame, the request loop and the
 * JSON reading. Two copies of it would be two implementations to keep in step, which is the failure
 * the senior worker's header comment warns about. Header-only, so each worker stays one compile.
 *
 * Framing, both directions:
 *
 *     [ uint32 jsonLen ][ uint32 binLen ][ jsonLen bytes of JSON ][ binLen bytes of raw doubles ]
 *
 * JSON carries the control plane; bulk numbers ride as raw little-endian doubles. stdout carries
 * frames only: diagnostics go to stderr.
 */
#ifndef CRF_WORKER_PROTO_H
#define CRF_WORKER_PROTO_H

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>

#ifdef _WIN32
#  include <io.h>
#  include <fcntl.h>
#  define WP_READ(buf, n)  _read(0, (buf), (unsigned int)(n))
#  define WP_WRITE(buf, n) _write(1, (buf), (unsigned int)(n))
#else
#  include <unistd.h>
#  define WP_READ(buf, n)  read(0, (buf), (n))
#  define WP_WRITE(buf, n) write(1, (buf), (n))
#endif

/* Windows stdio defaults to TEXT mode and would turn 0x0A into 0x0D 0x0A inside a payload of raw
 * doubles -- wrong numbers that read as a wrong model rather than a transport fault. Call before
 * the first frame crosses. Nothing to do elsewhere. */
static inline void wp_binary_stdio(void) {
#ifdef _WIN32
    _setmode(_fileno(stdout), _O_BINARY);
    _setmode(_fileno(stdin),  _O_BINARY);
#endif
}

/* ================================================================= JSON (only what requests need)
 * A pointer and a length describe an object: the request itself, or one found inside it. */
static inline const char* json_skip(const char* p, const char* e) {
    while (p < e && (*p == ' ' || *p == '\t' || *p == '\n' || *p == '\r')) p++;
    return p;
}
/* Find "key" at the top level of the object starting at js and return a pointer just past its
 * colon. The length may run past the object's end: keys after it are at another depth. */
static inline const char* json_find(const char* js, size_t len, const char* key) {
    const char* e = js + len;
    int depth = 0, instr = 0;
    size_t klen = strlen(key);
    for (const char* p = js; p < e; p++) {
        if (instr) {
            if (*p == '\\') { p++; continue; }
            if (*p == '"') instr = 0;
            continue;
        }
        if (*p == '"') {
            if (depth == 1 && (size_t)(e - p) > klen + 1 &&
                !strncmp(p + 1, key, klen) && p[1 + klen] == '"') {
                const char* q = json_skip(p + 2 + klen, e);
                if (q < e && *q == ':') return json_skip(q + 1, e);
            }
            instr = 1; continue;
        }
        if (*p == '{' || *p == '[') depth++;
        else if (*p == '}' || *p == ']') depth--;
    }
    return NULL;
}
/* The object that is the value of "key", as a pointer and a length running to the buffer's end. */
/* The object under key and its length, to its own closing brace: a search inside it never reaches a key that
 * follows it (a later model's, in a map file). */
static inline const char* json_object(const char* js, size_t len, const char* key, size_t* olen) {
    const char* p = json_find(js, len, key);
    if (!p || *p != '{') return NULL;
    const char* e = js + len;
    int depth = 0, instr = 0;
    for (const char* q = p; q < e; q++) {
        if (instr) {
            if (*q == '\\') { q++; continue; }
            if (*q == '"') instr = 0;
            continue;
        }
        if (*q == '"') instr = 1;
        else if (*q == '{' || *q == '[') depth++;
        else if ((*q == '}' || *q == ']') && --depth == 0) { *olen = (size_t)(q + 1 - p); return p; }
    }
    *olen = (size_t)(e - p);
    return p;
}
static inline int json_str(const char* js, size_t len, const char* key, char* out, size_t osz) {
    const char* p = json_find(js, len, key);
    const char* e = js + len;
    if (!p || *p != '"' || osz == 0) return 0;
    p++; size_t n = 0;
    while (p < e && *p != '"' && n + 1 < osz) {
        if (*p == '\\' && p + 1 < e) p++;
        out[n++] = *p++;
    }
    out[n] = '\0';
    return 1;
}
static inline int json_num(const char* js, size_t len, const char* key, double* out) {
    const char* p = json_find(js, len, key);
    if (!p) return 0;
    if (*p == 't') { *out = 1; return 1; }
    if (*p == 'f') { *out = 0; return 1; }
    char* end = NULL;
    double d = strtod(p, &end);
    if (end == p) return 0;
    *out = d; return 1;
}
/* Whether the array that is the value of "key" holds the string `name`. */
static inline int json_array_has(const char* js, size_t len, const char* key, const char* name) {
    const char* p = json_find(js, len, key);
    const char* e = js + len;
    if (!p || *p != '[') return 0;
    size_t nlen = strlen(name);
    for (p++; p < e && *p != ']'; ) {
        /* The closing bracket is tested AFTER the skip too: whitespace before it would otherwise step past it
         * and go on matching strings that follow the array -- a key named like a listed entry included. */
        p = json_skip(p, e);
        if (p >= e || *p == ']') break;
        if (*p == '"') {
            const char* q = p + 1;
            while (q < e && *q != '"') { if (*q == '\\' && q + 1 < e) q++; q++; }
            if ((size_t)(q - p - 1) == nlen && !strncmp(p + 1, name, nlen)) return 1;
            p = q + 1;
        } else p++;
    }
    return 0;
}

/* ================================================================= framing */
static inline int read_exact(void* buf, size_t n) {
    unsigned char* p = buf; size_t got = 0;
    while (got < n) {
        long r = (long)WP_READ(p + got, n - got > (1u << 30) ? (1u << 30) : n - got);
        if (r <= 0) return 0;
        got += (size_t)r;
    }
    return 1;
}
static inline void write_exact(const void* buf, size_t n) {
    const unsigned char* p = buf; size_t put = 0;
    while (put < n) {
        long w = (long)WP_WRITE(p + put, n - put > (1u << 30) ? (1u << 30) : n - put);
        if (w <= 0) return;
        put += (size_t)w;
    }
}
static inline void send_frame(const char* json, const void* bin, uint32_t binLen) {
    uint32_t jl = (uint32_t)strlen(json);
    uint32_t hdr[2] = { jl, binLen };
    write_exact(hdr, sizeof(hdr));
    write_exact(json, jl);
    if (binLen) write_exact(bin, binLen);
}
/* The message is escaped: a refusal quoting a name, a path or a model's own text must still arrive
 * as JSON, or the client reports a broken worker instead of the reason. */
static inline void send_err(const char* msg) {
    char buf[1024]; size_t o = 0;
    o += (size_t)snprintf(buf, sizeof buf, "{\"ok\":false,\"error\":\"");
    for (const char* s = msg ? msg : ""; *s && o + 8 < sizeof buf; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"' || c == '\\') { buf[o++] = '\\'; buf[o++] = (char)c; }
        else if (c < 0x20) o += (size_t)snprintf(buf + o, sizeof buf - o, "\\u%04x", c);
        else buf[o++] = (char)c;
    }
    snprintf(buf + o, sizeof buf - o, "\"}");
    send_frame(buf, NULL, 0);
}

/* ================================================================= the request loop
 * Reads frames until stdin closes or "shutdown" arrives. Every other command goes to `dispatch`,
 * which answers with exactly one frame and returns nonzero -- or returns 0 for a command it does
 * not know, and the loop answers that. */
typedef int (*wp_dispatch_fn)(const char* cmd, const char* js, size_t jl,
                              const unsigned char* bin, uint32_t binLen);

static inline void wp_serve(wp_dispatch_fn dispatch) {
    for (;;) {
        uint32_t hdr[2];
        if (!read_exact(hdr, sizeof(hdr))) break;
        uint32_t jl = hdr[0], bl = hdr[1];
        if (jl > (1u << 20) || bl > (1u << 28)) { send_err("frame too large"); break; }
        char* js = malloc(jl + 1);
        unsigned char* bin = bl ? malloc(bl) : NULL;
        if (!js || (bl && !bin)) { send_err("out of memory"); free(js); free(bin); break; }
        if (!read_exact(js, jl) || (bl && !read_exact(bin, bl))) { free(js); free(bin); break; }
        js[jl] = '\0';

        char cmd[32];
        int stop = 0;
        if (!json_str(js, jl, "cmd", cmd, sizeof(cmd))) send_err("missing cmd");
        else if (!strcmp(cmd, "shutdown")) { send_frame("{\"ok\":true}", NULL, 0); stop = 1; }
        else if (!dispatch(cmd, js, jl, bin, bl)) send_err("unknown cmd");

        free(js); free(bin);
        if (stop) break;
    }
}

#endif /* CRF_WORKER_PROTO_H */
