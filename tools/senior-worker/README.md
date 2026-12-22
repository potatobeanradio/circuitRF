# senior_worker — evaluating compiled device models

Some device models ship only as a compiled library. circuitRF never loads one itself, for two
reasons that are structural rather than stylistic:

- a compiled model calls back into the process that loaded it for services that process must export
  as **C symbols**, which a managed host cannot do;
- one process can hold exactly **one build of one library**, so several builds means several
  processes.

Both dissolve once the model lives in its own process. That process is this — a small C program
speaking circuitRF's device-worker protocol over stdio.

```
tools/senior-worker/senior_worker.c      the worker — ONE source file, three products
tools/senior-worker/crf-model-host.def   the Windows export list (and the mangled-name alias)
tools/senior-worker/build.sh             cross-compiles it   (build.sh linux | build.sh windows)
tools/senior-worker/ensure-built.sh      keeps it in step with `dotnet build`  (macOS, Linux)
tools/senior-worker/ensure-built.cmd     the same, on Windows
tools/senior-worker/verify-windows.sh    loads a model under Wine and checks what only running can
tools/senior-worker/worker_proto.h       the protocol both workers here share: framing, request loop, JSON
tools/senior-worker/centry_worker.c      the second worker, for C-entry libraries (see the end of this file)
tools/senior-worker/pe_image.c           its loader for a Windows library on macOS and Linux
tools/senior-worker/verify-centry.py     drives it against tools/fake-model-lib/fake_centry.c
```

## Build — it happens on its own

`dotnet build` / `dotnet run --project src/Ui` keeps this in step and copies the products next to
the application. A contributor on **any** platform gets a working worker from a plain `dotnet run`,
so "it works on my machine" does not depend on who built it.

**It can only ever warn.** The worker is optional — circuitRF builds and runs without it, and a
design using no compiled device models never notices — so a missing cross-compiler, no network for a
first image pull, or a compile error prints a message and the build still succeeds. A missing worker
must never be the reason somebody cannot build the application. Skip it with
`-p:CrfSkipDeviceWorker=true`.

The products land beside the assemblies because that is where `DeviceWorkerManifest.ToolsDirectory`
looks; on macOS it is also the directory the VM host shares into the guest, and on Windows it is
where the launcher stub finds `crf-model-host.dll` beside itself.

Whichever of these is present does the cross-compiling:

| | cost |
|---|---|
| `zig cc` | seconds, no daemon, no image pull |
| `docker` / `podman` | pulls a small `gcc` / `mingw-w64` image the first time |
| host compiler | when already on a matching target |

**On macOS the Linux worker runs inside the Linux VM `crf-vmhost` supplies** — nothing on macOS can
load a Linux ELF, and there is no macOS build of these libraries to load instead.

## Seeing what the worker did — `CRF_WORKER_LOG`

The worker writes an account of everything it MEASURES to its error stream: which nodes it found to
be free unknowns, which pins carry a temperature, whether a model's own Jacobian agrees with its
currents, which library and which data files it opened. circuitRF captures it, but only shows it
where something threw — and the failures worth this log rarely throw. A model that faults on every
evaluation, for instance, surfaces as a circuit that will not converge.

```sh
CRF_WORKER_LOG=1                 # into circuitRF's own Messages pane / the CLI's stderr
CRF_WORKER_LOG=/tmp/worker.log   # every line, in order, into a file; nothing in the UI
```

The two differ on purpose. `1` is for reading while you work, so **identical lines are shown once**:
a worker's account is per device instance, and a design placing the same part five times says the
same thing five times. What differs between instances is what is worth reading, and that is exactly
what survives. A file gets everything, uncapped and in order — the form to hand to somebody else.

Unset, nothing is emitted and nothing is measured differently.

## Windows: two products, because a model imports its host by NAME

The tempting assumption is that a Windows worker is a port — swap `dlopen` for `LoadLibrary`, walk
the PE export directory instead of the ELF symbol table. Those parts *are* a port. The part that is
not is visible in the library:

| | how the model finds its host callbacks |
|---|---|
| Linux `.so` | *undefined* symbols, resolved against whatever loaded it. The worker supplies them; that is what `-rdynamic` is for. |
| Windows `.dll` | *imports by name* from a named module (a named host module). |

An executable exporting those symbols does not satisfy an import-by-name from a named module — the
loader looks for a *module*, and an EXE's exports are never consulted. So a DLL under that name must
exist at load time. Hence two products from the one source file:

```
crf-model-host.dll   -DCRF_HOST_DLL    the 15 callbacks, the protocol, and crf_worker_main
senior_worker.exe    -DCRF_HOST_STUB   derive the name, stage the DLL under it, load it, call in
```

**Why the logic lives in the DLL and not the EXE.** The callbacks are not pure — they write worker
state (`g_I`, `g_Q`, `g_G`, `g_C`, `g_curv`, `g_delay`, …). If the callbacks lived in the shim and
the state in the executable, every one of them would need a registration handshake and a forwarding
thunk. Keeping the callbacks and the state they touch in one module makes the handshake disappear.

**Do not fork the source.** Two `#define`s over one file; a forked worker is two implementations of
a wire protocol to keep in step, which is the failure this repo already avoided once by making
`tools/DeviceWorkerExample` reference nothing.

### The three things that are easy to get wrong

1. **The module name is read out of the model, never remembered.** `derive_host_module` parses the
   model library's PE import table and picks the descriptor that imports **our own ABI symbols**.
   Matching a remembered module name would put kit knowledge back in one string at a time and would
   silently serve nothing for a kit that names its host module differently. Nothing in this
   repository is built under a vendor's module name, and nothing is shipped under one: the file
   bearing it is created on the user's machine, from their own kit.

2. **The staged shim is loaded EXPLICITLY, before the model.** `LoadLibraryW(<staged path>)` and
   only then `LoadLibraryW(<model>)`. Windows resolves an import by first checking whether a module
   with that base name is *already loaded*, so the model binds to the shim with no
   `SetDllDirectory`, no `AddDllDirectory` and no `PATH` edit. This is what makes the mechanism
   small; the search-path approaches all work by accident of ordering and fail when something else
   on the machine gets there first.

3. **stdin and stdout go into binary mode before the first frame.** Windows stdio defaults to text
   mode and would translate `\n` to `\r\n` **inside the raw-doubles payload**, corrupting numerics
   in a way that reads as a model producing wrong answers rather than as a transport fault. It does
   not show up in a `describe` round trip — only once real doubles cross.

The staged copy lives in `%LOCALAPPDATA%\circuitRF\hostshim\<hash>\<derived-name>`, refreshed when
the shipped `crf-model-host.dll` is newer. Never the repo, never the install, never the kit: a kit
is read-only and an install may sit under `Program Files`.

### Why this is a separate process on Windows too

On Windows the "a managed host cannot export C symbols" argument genuinely dissolves — the callbacks
come from a named module, so it no longer matters who called `LoadLibrary`, and `circuitRF.exe`
could host the model directly. It is still the wrong choice, for reasons that survive:

- a faulting model library would take the UI and the unsaved workspace with it;
- Windows keys loaded modules by base filename, and a kit ships one library name across **ten**
  build directories — so two kits could not coexist in one process;
- **an x64 worker EXE runs under emulation on ARM64 Windows and loads the x64 DLL**, where a native
  ARM64 host could not load it at all. Process separation is what makes ARM64 Windows work, not what
  costs it.

**Not WSL, either.** Running the Linux worker under WSL needs almost no native work, but makes a
mainstream desktop platform depend on installing WSL and strands ARM64 Windows entirely. Recorded as
a considered alternative, not a fallback to reach for.

## Kit-agnostic by construction

Nothing here names a vendor, a library, a family or an offset.

- **Every entry point is found by walking the library's own symbol/export table** — not from a list
  of names compiled in, which would have to be edited for every library that ever ships and would
  silently serve nothing for one it had not heard of. The library already states what it has;
  `find_boot_symbols` reads it, via `DT_HASH`/`DT_GNU_HASH` on ELF or the export directory on PE
  (skipping forwarder RVAs, which point at a string rather than at code).
- **The host module a Windows model imports from is read out of that model** (above).
- Each entry point's `load_elements` callback hands over its element array, carrying the family
  name, node counts and parameter table.
- Internal node count and the analyze function pointers are read out of the device struct rather
  than from a per-family symbol offset, so it generalises for free.

**The one thing that cannot be derived** is which node a *degenerate* node follows. Probing finds
identically-zero Jacobian rows and so knows **which** nodes are degenerate — but not what each
replicates, and the library does not state it. So it is supplied as data at run time:

```
senior_worker <model-library> [alias-map.json]

    { "FAMILY_NAME": { "6": 5, "7": 4 } }
```

A family with no entry reports `slavedTo = null` and the client refuses to solve rather than
silently produce a dead device. **That failure is loud on purpose** — a device that never conducts,
converging beautifully, is the worst outcome available here.

## Three things that are load-bearing, all found by measurement

1. **`-rdynamic`** (Linux). A compiled model resolves its host services back into whatever process
   loaded it, so those symbols have to be in this executable's *dynamic* table. Without it `dlopen`
   fails outright with `undefined symbol: send_error_to_scn`, naming a function that is plainly
   right there in the file.

2. **Symmetry, not magnitude, discriminates a thermal node.** A conductive path shows a reciprocal
   Jacobian pair; a thermal coupling is strongly one-way. Comparing the two entries separates them
   where comparing either against a threshold cannot.

3. **UCRT is a property of the TOOLCHAIN, not a `#define`.** Adding `-D_UCRT` by hand sends the
   headers down the UCRT path while the link still resolves against msvcrt import libraries, and the
   build fails on `__intrinsic_setjmpex` — confirmed directly on gcc-mingw-w64 13, not reasoned
   about. To get UCRT, use a UCRT-targeting toolchain (MSYS2's `ucrt64` gcc). Running against msvcrt
   is not a hazard on its own, because nothing heap-allocated or `FILE*`-shaped crosses the ABI
   boundary — only `const char*` and `double`. **Do not pass ownership of memory across it.**

## Verified

**Against a compiled model library (Linux):** built from this directory and run against it, every
family the library serves is found from the symbol table alone, with no names compiled in. The worker
reports each family's external and internal node counts and its parameter count, then `worker ready`
with the total — all of it read from the library at run time.

**Against `tools/fake-model-lib` (Linux), a full request/reply exchange:** `describe` reports
`CRF_TEST_V1` with its parameter and node counts, `create` succeeds, `probe` classifies both nodes
as non-degenerate and conductively coupled, and a batched `eval` returns exactly `G·V` with the two
terminal currents equal and opposite.

**On Windows, under Wine (`./verify-windows.sh`):** the whole mechanism runs. An unprivileged user
with a **read-only** install directory gets the host module name read out of `fake_model.dll`'s own
import table (`crf_test_host.dll`), the shim staged under it in `%LOCALAPPDATA%`, the model loaded
with its import bound to that already-loaded module, the family found by the PE export walk, and a
full `describe` → `create` → `eval` exchange whose currents are bit-exact. A second model naming a
different host module stages alongside the first, and a newer shipped shim refreshes the staged copy.

**R-win-7 is proven load-bearing, not assumed.** The same script builds a control with the two
`_setmode` calls neutralised and nothing else changed, and runs the identical payload through it: the
doubles come back corrupted and the stream desyncs. `describe` passes identically in both runs —
which is precisely why this bug is easy to ship and why a `describe`-only test could never catch it.

**What is still NOT proven, and only a real Windows machine with a kit can settle it:**
whether the 15 symbols are *sufficient* (they are demonstrably necessary); a CRT mismatch against a
UCRT-built library; whether a library's own additional exports want anything at load time (they
should be self-contained, but they are the first place to look if a load fails with all 15
satisfied); and the vectored exception handler under a real access violation. Wine is a
reimplementation and the fixture is ours; a PASS there exercises the mechanism, it does not stand in
for a real library.

## The shim is an owner decision, taken knowingly

Authoring a compatibility shim under a vendor's module name is recorded here so the decision is
visible rather than inferred from a filename. We implement all 15 functions ourselves — we already
did, for Linux — redistribute none of their code, and the name functions as an ABI identifier. It is
the ordinary shim pattern.

## Not the second ABI — that is `centry_worker`

A delivery can contain libraries built against a completely different callback set, with its own
entry points. That is a distinct worker on **every** platform, not a variant of this one, and it
lives beside it: `centry_worker`, below.

## centry_worker — libraries that are handed their callbacks

Some compiled model libraries import nothing from their host. They export **one C entry point**,
and calling it returns a table of the models the library serves — each with its own entry
function, terminal signature and parameter table — plus groups of callback **slots** the host fills
in at run time, each slot initially holding its own name. A model's entry function, run against a
host context the worker provides, declares its parameters, a parameter function, an evaluation
function and its nonlinear branches (two terminals, current or charge, and the terminal pairs whose
voltages control it). The evaluation writes every branch's value and its derivative with respect to
every control; the worker turns those into the per-pin currents, charges and Jacobians circuitRF's
protocol carries. Nothing about any model is compiled in.

### Why a second program rather than a mode of the first

The two kinds differ in exactly the part a worker is made of. A senior library resolves its
callbacks against the process that loaded it, by symbol, at load time — which is why Windows needs
the named shim, and why macOS runs a Linux build inside the VM. A C-entry library is handed its
callbacks as pointers, so it needs neither: `centry_worker` runs **natively on all three
platforms**, macOS included, with no VM. What the two share is the protocol, and that is shared as
source — `worker_proto.h` holds the framing, the error frame, the request loop and the JSON
reading, so a protocol fix lands in both.

### Running it

```
centry_worker <model-library> <map.json>
```

A kit names it in its `device-provider.json` like any worker. A bare `centry_worker` resolves to the
copy circuitRF ships (`.exe` added on Windows); the arguments are the kit's own files:

```json
{ "provider": "mykit", "command": "centry_worker", "arguments": ["models.dll", "map.json"] }
```

The manifest may also sit inside a model folder of a model library, beside `part.cpart`, with the library and
map in its `models/`. The part's `.cnl` then places the device as an `ExtDevice` naming that short provider, and
the run is served from that folder's manifest, wherever the library is (`docs/user/src/reference/model-library-format.md`,
"Models a worker evaluates"). The network around the device is ordinary `.cnl` in the same define.

It is **x86-64 everywhere**, because the libraries are: Windows on arm64 and macOS on Apple silicon
run it translated. On macOS and Linux it loads the Windows library itself (`pe_image.c`: maps the
sections, applies relocations, binds the C runtime and maths imports to local implementations, sets
up static TLS, calls the library's own initialiser). An import it has no implementation for is
bound to a stub that fails the call naming the import.

### The map file

Two things are not in the library and are supplied as data beside the kit: the entry point's name,
and which neutral implementation serves each callback slot. The library also carries no parameter
defaults.

```json
{
  "entry": "<the library's exported entry point>",
  "callbacks": { "<slot name>": "<neutral callback>" },
  "models": {
    "<typeId>": {
      "defaults":    { "<parameter>": 1.0 },
      "arguments":   { "<argument>": "<parameter>" },
      "temperature": [ "<argument>" ],
      "celsius":     [ "<argument>" ],
      "thermalNoise": "all",
      "thermalLoops": [ [<sense>, <drive>, <ohms>] ],
      "thermalSkip":  [ <terminal>, ... ]
    }
  }
}
```

- **callbacks** — the neutral set is `exp log log10 sqrt sqr sin cos tan sinh cosh tanh abs pow atan2
  max min message`. A slot the map does not name is bound to a **trap**: the evaluation that reaches
  it fails, naming the slot, and the worker keeps serving. Nothing is silently stubbed.
- **celsius** names arguments the library reads in degrees Celsius: a kelvin value one takes (the
  device temperature, or the parameter an `arguments` entry names) is converted; its own default is
  written in Celsius.
- **defaults / arguments / temperature / celsius** may also appear at the top level, for every model. A
  parameter-function argument takes, in order: the instance's own value; for a `temperature`
  argument, the device temperature in kelvin from `create`; the map's default. With none of these,
  `create` **refuses, naming the argument** — a guessed value would be a different device.
- **thermalNoise / thermalLoops / thermalSkip** (per model only) give a model that declares no noise
  thermal noise; see *Thermal noise* below.
- The create log line tags each argument `(default)`, `(temperature)` or `(celsius)` when it did not come from
  the instance, so `CRF_WORKER_LOG` shows what the model was actually given.

### Protocol

`describe`, `create` (`typeId`, `params`, `temperatureK`), `eval`, `noise` and `noise_batch`
(the forms `tools/osdi-worker/README.md` defines), `defaults` (a model's map defaults by `typeId`),
`destroy`, `shutdown` — the same framing as above. There is no `probe`: the
model declares its own branches, so there is nothing to discover. `create` runs one evaluation at
zero bias before it answers, so a model that cannot evaluate refuses there rather than in the
solver. A fault inside the library — a bad memory access, a trapped slot, a non-finite value — fails
that request and the worker carries on.

**Noise.** A model may declare NOISE outputs (output kind `0x386`) and tie each to two terminals with a
noise-source declaration (context slot `0x138`: its element, two unused words, a name, `n+`, `n-`, the
noise output, then keyword/value settings the worker does not read). The output's declaration names
the result-block row its value is written to two words after the kind and the column three after;
the evaluation writes there the source's single-sided density in A²/Hz, which already includes
`4kT` at the device temperature the model was given. `describe` runs each model's entry once, with
no parameters set, and lists the sources as `"noise": [{"name", "nodes": [a, b]}]` (terminal `t` is
node `t-1`; ground is `-1`); `create` refuses an instance whose sources differ from that list. A
source naming no noise output, a place outside the result block or a terminal the model lacks is
also a refusal: dropping one would leave the device quieter than its model with nothing to say so.
A density carries no frequency, so `noise` returns the same value at each frequency asked. Many
libraries write zeros unless one of their own parameters turns noise on: that parameter's default
goes in the map.

**Thermal noise.** A passive model (a switch) commonly declares no noise outputs. `"thermalNoise"` in its
map section adds sources after its own: a list of terminal pairs `[[a, b], ...]` (0-based, as `describe`
numbers them), or `"all"` for every pair the model's current branches couple (fill-in through the loops
included). Each pair's density is `4kT g`, with `g = -(G[a][b] + G[b][a])/2` from the evaluation's own G at
that bias and T the device temperature (the `temperature` argument's value, else `create`'s). A negative `g`
is served as 0. Over `"all"` pairs this is `4kT (G + G^T)/2`: the thermal noise of a passive model, exact
while no pair weight is negative. `"thermalLoops": [[s, d, ohms], ...]` names an element of the wrapper
that sets terminal `d`'s voltage to `-ohms` times the current into terminal `s` (a delay stand-in: a 1 ohm
input resistor and a controlled source). A conductance the model routes through it shows up in G only
once the loop is closed, so the worker first forms
`G'[k][j] = G[k][j] - R (G[k][s] + G[k][d]) G[s][j] / (1 + R (G[s][s] + G[s][d]))`. The loop's terminals
are left out of the pairs. `"thermalSkip"` lists terminals no `"all"` pair touches: a heat port, and a
loop's references on ground. A malformed list, or a terminal the model lacks, refuses every create.
Such a model's `describe` and `defaults` list one more instance parameter, `thermalNoise` (default 1), unless
the model has a parameter of that name; `create` with `thermalNoise` 0 serves 0 in each added source's place.
It exists to reproduce a host that gives the model only the noise it declares.

### Build and packaging

`dotnet build` builds and stages it with the senior worker (`ensure-built.sh` / `ensure-built.cmd`),
warn-only, each worker reporting its own failure. By hand:

```
./build.sh centry            for this machine
./build.sh centry-macos      x86-64 Mach-O  (clang -arch x86_64, else zig)
./build.sh centry-linux      x86-64 ELF     (zig, docker/podman, or a host cc)
./build.sh centry-windows    x86-64 PE      (zig, docker/podman, or mingw-w64)
```

`centry-macos` and `centry-linux` both write `build/centry_worker`; build the one for the machine
that will run it. Every packaging script refuses a release without it (`CRF_ALLOW_NO_DEVICE_WORKER=1`
is the one escape). macOS reads its architecture back with `lipo`; Linux reads the ELF header and
leaves it out of arm64 packages. On macOS it is signed with the bundle's own entitlements, and it
needs one of them: under the hardened runtime, mapping a library into writable executable memory
requires `com.apple.security.cs.allow-unsigned-executable-memory`, and without it the worker exits
before it answers (measured with an ad-hoc hardened signature).

### Two traps, both found by running it

- **Windows: no `__builtin_setjmp`.** On x86-64 Windows the compiler's own setjmp stores a frame
  pointer offset from the one its landing code uses, so the first recovered fault returned into a
  corrupt frame. The worker carries its own small `crf_setjmp`/`crf_longjmp` in assembly, saving
  exactly the registers the Windows ABI calls non-volatile, `xmm6`–`xmm15` included.
- **Linux under emulation: keep one initialised global.** An x86-64 Linux build whose last
  writable segment holds only zero-initialised data (file size 0) crashed before `main` under the
  x86-64 emulation a container runs on an Apple silicon Mac. `crf_stub_pool_size` is a non-static
  initialised global so that segment is never empty; a `static` one is folded away by the compiler
  and does not help.

### Verified

`verify-centry.py` drives a built worker against `tools/fake-model-lib/fake_centry.c`, an invented
import-free library of the same shape: a diode current, a transconductance on a second branch, a
charge on a third, two noise sources (one thermal, one following the bias), a callback slot the map
binds and one it deliberately does not.

```
python3 verify-centry.py build/centry_worker ../fake-model-lib/build/fake_centry.dll
python3 verify-centry.py build/centry_worker.exe ../fake-model-lib/build/fake_centry.dll --wine wine
```

It checks describe, defaults and create; the values against the fixture's equations; G and C
against finite differences; the noise sources `describe` lists, their densities through `noise` and
`noise_batch` against the fixture's equations, and the refusal of a short noise payload; the thermal
pairs `"all"` finds, their `4kT g` densities with a negative weight served as 0, a listed pair, a loop
closed through `CRF_CENTRY_CHANNEL` (a six-terminal channel driven from a terminal it senses on), and a
malformed thermal key refusing the create, and `thermalNoise` 0 serving zero; that the
trapped slot fails its evaluation, names the slot, and leaves
the worker serving; destroy; and that a missing default refuses the create naming the argument
while an instance value supplies it. It passes on macOS, on x86-64 Linux (in a container) and on
Windows under Wine.

**Not verified: recovery from a hardware fault on Windows.** Wine under Rosetta cannot deliver an
exception to the process at all, so the handler that turns an access violation into a failed
request has run only on macOS and Linux. It needs a real Windows machine.
