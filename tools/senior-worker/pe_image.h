/* pe_image.h -- a minimal loader for x86-64 Windows DLLs on x86-64 macOS (under Rosetta) and Linux.
 *
 * Used by the C-entry model worker (centry_worker.c) to run a compiled model library that exists only
 * as a Windows DLL on a machine that is not Windows. See README.md, "The C-entry model worker". */
#pragma once
#include <stdint.h>
#include <stddef.h>

typedef struct {
    uint8_t* base;          /* where the image is mapped */
    uint32_t size;          /* SizeOfImage */
    uint32_t entry;         /* AddressOfEntryPoint (DllMain) RVA, 0 if none */
    uint32_t export_rva;    /* export directory RVA, 0 if none */
} pe_image;

/* Called for an import no built-in replacement covers. Return the function (ms_abi) or NULL. */
typedef void* (*pe_resolver_fn)(const char* module, const char* name);

/* Maps, relocates, binds imports, sets up static TLS, patches thread-block reads and runs DllMain.
 * Returns NULL and writes a sentence to *why on failure. */
pe_image* pe_load(const char* path, pe_resolver_fn resolver, const char** why);

/* An exported function by name, or NULL. */
void* pe_export(const pe_image* im, const char* name);

/* The library called an import nothing could bind. Set by the loader before it aborts the call;
 * the worker's fault handler reports it. */
extern const char* volatile pe_unbound_called;
