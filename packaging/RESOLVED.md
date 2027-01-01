# packaging — resolved findings

Findings from packaging work that would otherwise have to be rediscovered. Each entry names the
symptom first, because that is what the next person will have in front of them.

---

## The macOS bundle refused an example's docs page (2027-01-01)

**Symptom:** the macOS script stopped with "A directory name under Contents/MacOS has a dot in it", naming `docs/user/examples/doherty-mmic-3.5-ghz`, after the
Linux and Windows packages were built.

**Cause.** An example page's folder is named after the example, and this was the first example with a dot in its name. The examples themselves are moved to
Contents/Resources, where a dot is allowed; the docs are not. `ExamplePages.Slug` now writes a dash for a dot, and `DocsFactoryTests.NoDocsFolder_HasADotInItsName` holds it.

## The Linux geometry kernel would not start on Ubuntu 24.04: it needed glibc 2.43 (issue 94, 2026-11-29)

**Symptom:** on Ubuntu 24.04 (glibc 2.39), from both the tarball and the AppImage, the log said the
geometry kernel "did not start", with `/lib/x86_64-linux-gnu/libm.so.6: version 'GLIBC_2.43' not found
(required by .../libTKMath.so.8.0)`, and the same for `libTKG2d`, `libTKG3d` and `libTKService`.

**Cause.** 1.9.7's Linux packages were made on a distribution with glibc 2.43 and GCC 15.2, and
`tools/geometry-worker/build.sh` compiles OCCT and the worker with the host compiler. A native ELF needs
the symbol versions of the C library it was LINKED against (here `acosf`, `sqrtf` and `remainder` at
`GLIBC_2.43`, and `fmod` and the C23 `__isoc23_strtol` family at `GLIBC_2.38`), and the loader refuses it
on anything older. Nothing at packaging time noticed, because CliSmoke runs the kernel on the packaging
machine, which has the newer glibc. The gdstk worker needed `GLIBC_2.38` in the same way, so it worked on
24.04 but would not start on 22.04 or Debian 12. Everything else in the publish tree (the .NET runtime,
the NuGet native libraries, the device and OSDI workers) needed `GLIBC_2.34` at most.

**What ships now.** `packaging/linux/baseline/` holds the floor and the image that meets it:
`baseline.env` (`BASELINE_IMAGE=ubuntu:22.04`, `GLIBC_FLOOR=2.35`, `GLIBCXX_FLOOR=3.4.30`,
`CXXABI_FLOOR=1.3.13`, and a CMake binary pinned by SHA-256, because 22.04's own CMake is 3.22 and the gdstk
worker needs 3.26) and a `Dockerfile` with the native and cross g++. With docker or podman present,
`build-linux.sh` compiles both kernels for both architectures in that image. It runs them as the calling
user, with the repository and `~/.circuitRF-build/baseline/<image>/` mounted at their own paths, and the
publish's ensure-built steps read the same caches. A cache built on the host's newer glibc is never reused.
Then, however they were built, **every ELF in each publish tree is read back with `readelf -V`** (the
version NEEDS section only), and the run refuses to package one above a floor. `GLIBC_ABI_DT_RELR` counts
as 2.36. Without an engine, on a host above the floor, the script offers to `apt-get install podman`.
`CRF_ALLOW_NEW_GLIBC=1` packages anyway.

**Disk space.** The first run in the release VM failed with "no space left on device" as podman saved the
image's one big layer. The image is ~1 GB, nearly all of it two GCC toolchains: a minimal package set saved
only 130 MB, so the package set stays as it is. Saving the layer briefly needs about twice its size.
`build-linux.sh` now measures the free space where the engine stores images before it starts, and refuses
with the two commands that usually free enough. It also deletes each OCCT build tree (~0.6 GB per
architecture) from the baseline cache after the build, since only `install/` is read again.

**Verified with Docker on a Mac:** the 1.9.7 x64 worker fails on stock `ubuntu:24.04` with the reported
message. Built in the baseline image, both architectures need at most `GLIBC_2.35`/`GLIBCXX_3.4.30` and
start, answer `--version` and pass `selftest` on stock `ubuntu:22.04` and `ubuntu:24.04`. The floor check
run over the 1.9.7 trees lists the kernel's libraries, its worker and the gdstk worker, and nothing else.

---

## The Windows installer offered no choice of folder, and an upgrade would have ignored one (R-inst, 2026-10-15)

**Symptom:** a first-time Windows user could not tell where circuitRF had installed and asked to choose
the folder. Per-user installs went to `%LOCALAPPDATA%\Programs\circuitRF`, which sits under a hidden
folder, so an Explorer search does not find it.

**Why there was no choice.** `WixUI_FeatureTree` has no destination page. Its only location control is
the feature tree's **Browse...** button, which is enabled only for a `Feature` that declares
`ConfigurableDirectory`, and `MainFeature` did not. The `.wxs` comment claimed an install-location page
that was never there.

**What ships now.** `circuitRF_InstallUI`, a copy of `WixUI_FeatureTree` (WiX v6.0.2; v7.0.0's file is
byte-identical) with `InstallDirDlg` inserted: Welcome, Licence, Destination Folder, Feature tree, Ready,
with Back walking the same path. `MainFeature` carries `ConfigurableDirectory="INSTALLFOLDER"` so the
feature tree's Browse... agrees with the page. Replacing `<ui:WixUI Id="WixUI_FeatureTree"
InstallDirectory="INSTALLFOLDER"/>` loses nothing: WiX's `UICompiler.ParseWixUIElement` turns that
element into exactly a UI reference plus `WIXUI_INSTALLDIR=INSTALLFOLDER`.

**The trap: an upgrade.** `MajorUpgrade` starts `INSTALLFOLDER` at its authored default each time, so the
next `.msi` would have put a user's `D:\Tools\circuitRF` back in the default folder, moving the shortcuts
and leaving the old folder behind. `AppsEntryComp` now writes `InstallFolder` beside `ProductCode` under
`Software\circuitRF\circuitRF` (`$(var.ArpRoot)`: HKCU per-user, HKLM per-machine), and a
`RegistrySearch` seeds `INSTALLFOLDER` from it. AppSearch runs before the old product is removed, so the
value is still there. A version from before this change wrote no value, so its upgrade opens on the
default, which is also where every such install already is.

**Per-user and an unwritable folder: a known-location check, not a probe.** A per-user `.msi` does not
elevate, so `C:\Program Files\...` would fail partway through with a Windows Installer privileges error.
A real writability probe needs a compiled custom action (a native DLL per architecture in the Binary
table) that could not be built or run off Windows. Instead, Next on the page and OK in the Browse dialog
refuse a folder that starts with `ProgramFiles64Folder`, `ProgramFilesFolder` or `WindowsFolder`. They
show `NotUserWritableDlg` and stay on the page. Each test is guarded on its property being set, because
`X << ""` would match every path (`ProgramFiles64Folder` is empty on 32-bit Windows). Any other folder
the account cannot write still reaches the installer's own error. In the per-machine build the condition
is `0`.

**Checked off Windows.** wix 6.0.2 (installed with `--tool-path`, matching the cached UI extension)
compiles and LINKS both scopes once the macOS-only `WIX0389` directory-name errors are sidestepped in a
throwaway copy. It stops at bind for want of `msi.dll`. Linking proves every dialog, binary and UI
reference resolves. Building to a `.wixlib` and reading its `wix-ir.json` showed the ControlEvent rows
in order, with the `~<<` conditions intact (a `<?define?>` holds them unescaped, since a processing
instruction does not decode entities), and the RegLocator root as 1 (HKCU) per-user and 2 (HKLM)
per-machine.

**The updater needed nothing.** `UpdateInstallSite.Detect` derives the layout from
`AppContext.BaseDirectory` and probes writability, so a per-user install in any writable folder updates
itself. `PackagingScriptTests.TheUpdater_HardCodesNoDefaultInstallFolder` keeps it that way. The About box
shows the folder through `InstallLocation`, which reuses `Detect()`'s answer. On macOS it **selects** the
`.app` (`open -R`) rather than going through `FileReveal.Reveal`, which opens a directory, and `open` on a
`.app` launches it.

**Gate:** `PackagingScriptTests.WindowsInstaller_AsksForTheDestinationFolder_BetweenLicenceAndFeatureTree`,
`..._SeedsTheInstallFolderFromWhatTheLastInstallWrote`, `TheUpdater_HardCodesNoDefaultInstallFolder`,
`AboutWindowTests.TheInstallFolderIsShown_AndExists`. Ui.Tests has no Avalonia headless runtime, so the
last one checks `InstallLocation.Folder` exists and scans the dialog's source, as its siblings do.

**Windows gate, owner only (ARM64 VM; x64 and x86 cross-built there). Not yet run:**

| Check | perUser | perMachine |
|---|---|---|
| (a) install to a non-default folder; launch; shortcuts work; `circuitrf` on `PATH` | | |
| (b) a higher version's `.msi` opens on, and installs into, the same folder | | |
| (c) the auto-update stages into `<chosen>\app-<ver>` | | n/a |
| (d) the Apps-list uninstall removes the chosen folder | | |
| per-user only: choosing `C:\Program Files\x` shows the refusal and stays on the page | | n/a |
| per-user only, optional: with the four `NotUserWritable` rows removed, does Next refuse `C:\Program Files\x` on its own? If so, the check is redundant and can go | | n/a |

The check was kept on purpose after review (2026-10-15). It is cheap, and it turns a failure partway
through the install into a sentence on the page. The open question is whether Windows Installer's own
`SetTargetPath` already refuses the folder. Microsoft documents that it blocks a path "not valid to be
written to", but not which account's rights it checks. The optional row above answers that.

---

## The geometry kernel ships: OpenCASCADE in `geometry-kernel/` (EM3D brief 62, 2026-09-27)

**What each script does now.** Before publishing a RID in `recipe.env`'s `KERNEL_RIDS` (D2), each script
runs `tools/geometry-worker/build.sh --strict --rid <rid>` (`build.cmd` on Windows), which builds OCCT
into `~/.circuitRF-build/occt/<version>/<rid>/` the first time (measured here: **4 m 49 s** osx-arm64,
**4 m 53 s** osx-x64 cross-built, M4, 10 cores) and only compiles the worker after that. The publish copies
`geometry-kernel/` whole. After it, the script reads the worker's architecture back out (`lipo` on the
worker and every dylib; the ELF header on Linux; the PE header on Windows), drops the folder for a RID D2
leaves out, passes `--kernel <version>` to `tools/CliSmoke` — which runs the worker's `--version` and
`selftest` out of the tree being packaged — and **fails at the end** when a shipping RID came out without
the kernel. `CRF_ALLOW_NO_KERNEL=1` packages without it on purpose and fetches nothing.

**macOS signing, inside-out.** `bundleForMacOS.sh` signs each of the 25 dylibs and the worker on its own,
after the `--deep` pass and before one non-`--deep` re-seal it now shares with `crf-vmhost`. Verified on a
Developer ID build: both `.app`s pass `codesign --verify --deep --strict`; worker and libraries carry
`flags=0x10000(runtime)` and the team identifier; and the hardened-runtime worker, run from inside the
signed arm64 bundle, passes `selftest`, so library validation accepts the libraries. **Not verified:**
notarisation (no notary profile on the build Mac that run), and the x64 bundle's smoke test (no Rosetta).
The worker carries no entitlements; it needs none.

**harmonicaRF and wBond drop the folder** in their own bundle scripts: all three applications publish into
one shared tree, so without that each would carry ~56 MB of OCCT it never loads, and an LGPL component
without the notices written for it.

**Windows: written, not run.** `build.cmd`, `ensure-built.cmd` and the `build-windows.ps1` changes have
never executed; there is no Windows machine or `pwsh` in the session that wrote them. Points to watch
on the first run: the MSVC runtime is copied app-local from the Visual Studio redistributable folder found
by `vswhere` (the Windows closure is brief 61's owed Q2); `certutil`'s hash output is parsed with its
spaces removed; the generator defaults to the recipe's `Visual Studio 17 2022` (`CRF_CMAKE_GENERATOR`
overrides). **win-x86 is not in `KERNEL_RIDS`** until brief 61's Q13 is answered, and the script prints the
release-notes sentence for it.

**Linux: written, not run.** The recipe's Linux line adds `-DCMAKE_INSTALL_RPATH=$ORIGIN`, which brief 61
did not verify: an ELF's `DT_RUNPATH` covers only that object's own `NEEDED` entries, so the worker's
`$ORIGIN` alone would not let `TKBO` find `TKG2d`. On macOS the libraries bind each other by `@rpath` and
inherit the executable's run path, which is why the macOS recipe needed nothing. linux-arm64 from an x64
machine needs `CRF_OCCT_TOOLCHAIN_FILE`; otherwise build on arm64.

**Nothing of OCCT's is in the working tree.** The archive, source, build tree and install live in the
cache; `tools/geometry-worker/build/<rid>/` (git-ignored) holds only the compiled worker and the staged
copies of the libraries. `tests/Firewall.Tests/OcctBoundaryTests.cs` fails on an OCCT licence header
under `src/` or `tools/`.

---

## No installer through 1.0.0-beta.32 contained a command line (AUT-13, 2026-09-24)

**Symptom:** an agent told to install circuitRF from a release and drive it over MCP had nothing to
drive. All three scripts published `src/Ui` only, `src/Ui` did not reference `src/Cli`, and
`Program.Main` handled no verb — so `circuitRF serve` opened a window, and on Linux the documented
`circuitrf sparam amp.cnl` (through the `.deb`'s `/usr/bin/circuitrf` or `install.sh`'s
`~/.local/bin/circuitrf`, both links to the application) **started the GUI** and handed it `sparam`
as a file to open.

**Why 32 releases did not notice:** every CLI and `serve` gate launches `src/Cli/bin`, and
`PackagingScriptTests` reads script TEXT. Nothing ever ran what an installer holds. That is now
`tools/CliSmoke`, run by all three scripts against their own publish output — `--version` must print
the `VERSION` file exactly, `reference --json` must parse, `serve` must answer `initialize` and
`tools/list` (against `ToolCatalog`, never a count) and exit when stdin closes. On Windows it drives
the launcher stub laid out as a per-user install, because that is the pipe route MCP clients take.

**Not smoke-tested is not passed.** An architecture the build machine cannot execute fails the run at
the end unless `CRF_ALLOW_UNSMOKED=1`. This Mac has no Rosetta, which is how that case was found: the
smoke tool's first version crashed with *Bad CPU type in executable* on the x64 bundle. The scripts
now decide up front — Rosetta (`softwareupdate --install-rosetta`) for x64 on Apple Silicon, qemu's
binfmt handler for the other Linux architecture, and Windows on ARM, which runs all three.

**The Windows stub, and why the per-machine MSI now needs a C compiler too.** The stub gained
`STARTF_USESTDHANDLES` (without it a GUI-subsystem child writes nowhere, however the handles are
inherited) and stopped raising its `MessageBox` when it has a pipe, file or console to write to. The
same source, compiled with `-DCRF_CONSOLE` for the CONSOLE subsystem, is `circuitRF.com` in BOTH
scopes, so it is built for every architecture now, not only when per-user is asked for. A failed
`.com` build still produces the installers, without it, and fails the run at the end — the same
shape the 2026-08-25 zig crash settled for the stub. Both MSIs add the install folder to `PATH`.

**Sizes, measured.** The published executable, before → after, every RID (all are single-file, so
this is the whole of each artifact's payload change; no file was added to any publish tree):

| RID | before | after | growth |
|---|---:|---:|---:|
| osx-arm64 | 141,232,301 | 141,909,949 | +677,648 |
| osx-x64 | 133,904,093 | 134,578,157 | +674,064 |
| linux-x64 | 134,197,064 | 134,865,882 | +668,818 |
| linux-arm64 | 141,681,838 | 142,354,240 | +672,402 |
| win-x64 | 134,153,718 | 134,826,120 | +672,402 |
| win-arm64 | 143,242,764 | 143,915,166 | +672,402 |
| win-x86 | 129,955,318 | 130,627,720 | +672,402 |

That is `CircuitRF.Cli.Verbs.dll` (668,160 bytes then; 670,208 with the update guard) and nothing
else; it compresses to ~240 KB (gzip -9), which is the expected growth of each `.dmg`, `.tar.gz`,
`.zip` and MSI cab. The Windows MSIs add `circuitRF.com` on top: 191,488 (x64), 174,592 (arm64) and
244,224 (x86) bytes as built by zig 0.16.0 — the stub's size, minus its icon, which the `.com` does
not carry because nothing draws it. **Every figure is under the brief's 2 MB threshold.**

**Still to record, at the next release on each platform** — none of it can be produced from one Mac:

- The 15 artifacts' own sizes, before and after (the table above is their payload, measured by
  cross-publishing every RID from macOS; the containers need each platform's own script).
- The Windows smoke run through the stub's pipe route, which is the only verification
  `STARTF_USESTDHANDLES` has — it was built and its PE fields read back here (zig cross-compile, all
  three architectures, both subsystems), never executed.
- The `.com` from a real console, once, by hand: `circuitrf --version` and `circuitrf check <ws>` in
  cmd and in PowerShell, per-user and per-machine. A pipe is the one condition it does not exist for,
  so no scripted check can stand in.
- Double-click, by hand, on each platform: a `.csch` and a `.clay` with circuitRF closed and again with
  it open — both must open in the GUI, the second in the window already open.
- Linux: the smoke run itself. Docker was not running on this machine, so no Linux binary was
  executed; the dispatch is platform-independent code, but the script path is unexercised.

---

## The x86 installer stalls on "Computing space requirements": one UpgradeCode for three architectures (2026-09-10)

**Symptom, as reported:** the 32-bit Windows installer gets stuck on *Computing space requirements*
and eventually times out. x64 installs normally on other machines.

**The package itself is not at fault, and that took ruling out first.** Every table in
`circuitRF-1.0.0-beta.16-x86.msi` is identical to the x64 one apart from the things that must
differ — summary `Template` (`Intel;1033` vs `x64;1033`), `ProgramFiles6432Folder` resolving to
`ProgramFilesFolder` rather than `ProgramFiles64Folder`, and the component 64-bit attribute (0 vs
256). Same 243 components, same 241 files, same single `#cab1.cab`, byte-identical
`InstallUISequence`, `InstallExecuteSequence`, `Directory`, `Registry`, `Feature` and `ActionText`.
No custom actions anywhere. The cab lists and tests the same on all three architectures. **Dumping
the MSI tables is cheap and settles this class of question in minutes** — `msiinfo tables` /
`msiinfo export` from `msitools` reads a `.msi` on macOS with no Windows involved.

**What was wrong is the identity, not the contents.** All three architectures shared one
`UpgradeCode` per scope — `{70CB9791-…}` perMachine, `{1E4F8D22-…}` perUser. That declares x86, x64
and arm64 to be ONE product built for different machines, so running one over another is a **major
upgrade**, and a 32-bit package is asked to remove a 64-bit product's components. Windows Installer
handles that case worst of all, and it does not fail cleanly: it stalls in `InstallValidate`, whose
`ActionText` is *Computing space requirements*, and gives up.

They are not one product. Each carries a different apphost and different native Skia and ANGLE
binaries, and in perMachine scope each installs to a different Program Files.

**Two things make this easy to walk into and worth knowing:**

- **`ActionText` is why the screen names the wrong step.** When the running action has no
  `ActionText` row, the progress dialog keeps showing the PREVIOUS action's text — so "stuck on
  Computing space requirements" is evidence about `InstallValidate` *or anything after it*. The
  only way to name the action is a verbose log: `msiexec /i <pkg>.msi /l*vx %TEMP%\crf.log`, then
  read the last `Action start` line.
- **Every 1.0.0-beta.N has `ProductVersion 1.0.0.0`,** because `packaging/version.ps1` strips the
  prerelease suffix and Windows Installer compares only the first three fields (its own comment says
  so). The `Upgrade` table's two rows are `VersionMax=1.0.0.0` exclusive and `VersionMin=1.0.0.0`
  exclusive, so **one beta matches neither row against another** — beta.16 installs as a second
  product beside beta.15, into the same directory, sharing WiX's auto-generated component GUIDs.
  That is the state in which costing has real per-component work to do instead of none, and it
  accumulates with every beta a machine has seen. Not fixed here; it is the documented consequence
  of the version scheme, and it is worth remembering when a costing stall is reported.

**The fix** is an `UpgradeCode` per scope AND per architecture — six of them, selected by a new
`$(var.Arch)` that `build-windows.ps1` passes alongside wix's own `-arch` (the preprocessor cannot
read `-arch` back). **x64 keeps both of the codes it has already shipped with**: an UpgradeCode is a
product's identity over time, and abandoning one orphans every install carrying it, so the install
base keeps its lineage and x86/arm64 — whose lineage is worth less than the hazard — take new ones.
One residue cannot be helped and is stated in the `.wxs`: an x64 package still shares a code with
x86 and arm64 installs made *before* this change. That is the rarer direction and is exactly what
shipped already. An architecture with no code of its own is now a `<?error?>`, never a silent
fallthrough. Held by `PackagingScriptTests.WindowsUpgradeCodes_AreDistinctPerScopeAndArchitecture`.

**A `.wxs` preprocessor change can be checked without Windows.** `wix` runs on macOS under protest
("only supports Windows... all behavior after this point is undefined") and gets far enough to prove
the directives out: strip the `ui:WixUI` element so no extension is needed, build once per
architecture, and read past the `WIX0389`/`WIX0027` path errors, which are macOS artifacts and
appear on the unmodified file too. An unknown architecture came back as the intended `WIX0250` with
`$(var.Arch)` substituted, which is the half that cannot be verified by reading. Note that wix v7
refuses to run at all until its OSMF EULA is accepted; a `--tool-path` install of v5 answers the
question without touching that.

---

## Every Windows payload shipped the arm64 flat OSDI worker (2026-09-10)

**Symptom:** none visible, which is why it shipped. Found by reading the PE headers of the released
1.0.0-beta.16 `.zip` payloads while investigating something else.

`osdi-worker.exe` — the FLAT copy, as opposed to the `-x64`/`-arm64` pair — was **arm64 in all
three** Windows payloads. `tools/osdi-worker/build.cmd` chose it from `%PROCESSOR_ARCHITECTURE%`,
which is right for a developer build and wrong for every release: **one run of `build-windows.ps1`
publishes x86, x64 and arm64 from a single machine**, and that machine was an ARM box. It was the
last helper decision still made by asking the host rather than by RID — the entry below is the same
mistake on Linux.

**Nothing downstream catches it, by design.** `VerilogAFileResolver` reads each candidate's own PE
header and prefers the arch-suffixed pair, which was correct in every payload, so the `.osdi` route
stays right and silent. The flat copy exists for the OTHER route — a kit's `device-provider.json`
naming the worker by BARE COMMAND — and that route has no model file to read an architecture out of.
So the only symptom is on a user's machine, launching a binary the processor cannot execute.

**Fixed in three places, because two of them alone are inert:**

- `_CrfOsdiArch`/`_CrfOsdiOs` now derive a target for the `win-*` RIDs as well, and
  `_CrfOsdiTargetFlags` is passed to `build.cmd` — deriving a target and not handing it over is
  exactly the shape of the original bug.
- `build.cmd` honours `--arch` for the flat copy (it used to accept and discard it) and swallows
  `--os`. It never narrows what is BUILT: the pair is built whenever the toolchain reaches both.
- `build-windows.ps1` reads the flat worker's PE machine back out of the publish tree before
  packaging, exactly as `build-linux.sh` reads the ELF header. Verified against the shipped
  beta.16 payloads: it rejects x86 and x64, accepts arm64.

**`win-x86` expects the x64 worker, and that is deliberate.** No 32-bit worker is built. The worker
is a separate process, so circuitRF's own architecture never had to match it, and an x86 install is
almost always sitting on 64-bit Windows, where a 32-bit process launches a 64-bit executable
perfectly well. **On genuinely 32-bit Windows no shipped worker can run** — that was equally true of
the arm64 copy this replaces, and closing it means building an `x86-windows-gnu` worker and adding
it to `VerilogAFileResolver`'s candidate names. Not done; recorded so it is a decision rather than
an oversight.

A side effect worth having: setting `_CrfOsdiOs` to `windows` makes `build.sh` say *unsupported
target OS - skipping* when a Mac publishes for Windows. Before, it built the Mac's own worker and
dropped it into the Windows publish tree under the bare name packaging copies verbatim.

---

## The OSDI worker was never built for the machine a Linux package targets (2026-09-04)

**Symptom:** none yet, which is the point. Asked to confirm that the OSDI worker is available on
Linux x64 and arm64, and it was not — on either, except by accident.

**Three separate things had to be true for it to work and none of them were.**

- **`tools/osdi-worker/build.sh` had no cross-compilation off macOS.** Its `--arch` flag was
  documented as *ignored off macOS, where -arch means nothing and there is only ever one target*, and
  it invoked `${CC:-cc}` with no target flags. One compiler, one target: the machine doing the
  building. Its Windows counterpart `build.cmd` has driven `zig cc -target` at both architectures
  since the entry above; that route was simply never applied here.
- **The `.csproj` derived a target for `osx-*` RIDs only.** `_CrfHelperArch` named `osx-arm64` and
  `osx-x64`, so `dotnet publish -r linux-x64` and `-r linux-arm64` passed no flag at all — and per
  the point above it would have been discarded anyway.
- **`packaging/linux/build-linux.sh` never mentioned this worker.** It presence-checks
  `senior_worker` and validates its ELF machine word, and `build-windows.ps1` demands both
  `osdi-worker-*.exe` while `build-macos.sh` runs `lipo -archs` over the bundle. Linux did neither
  for this file, so a package could ship without it, or with the wrong one, in silence.

**What that produced, measured in this tree rather than reasoned about.** `file` on the publish trees
of a routine developer build on an arm64 Mac:

```
src/Ui/bin/Release/net10.0/linux-x64/osdi-worker    Mach-O 64-bit executable arm64
src/Ui/bin/Release/net10.0/linux-x64/senior_worker  ELF 64-bit LSB, x86-64      <- correct
```

A Mach-O binary named `osdi-worker`, in a Linux publish tree, alongside a correct `senior_worker` —
because that one's script always cross-builds for x86-64 Linux and this one had no equivalent. On a
Linux x64 release box the same mechanism puts an x86-64 ELF in the arm64 `.deb` and tarball.

**Nothing downstream catches it, and that is by design elsewhere.** The architecture guard added in
the entry above reads a **PE** header; `PeImports.MachineOf` returns null for an ELF or a Mach-O and
`OsdiWorkerArchitectureTests.AWorkerThatDeclaresNoArchitecture_IsStillUsed` pins that such a worker is
used as-is — correct, since a native POSIX worker has nothing to declare. The consequence is that a
wrong-architecture Linux worker is selected and then fails to exec, on a user's machine, for a file
that is plainly present beside the application.

**Fixed at all three levels**, so the check is the backstop rather than the mechanism:

- `build.sh` now takes `--os` as well as `--arch`, and routes through `zig cc -target
  {x86_64,aarch64}-linux-gnu` (then docker/podman) when the host compiler cannot reach the target.
  **The target OS travels with the architecture because this is the one helper that ships on all
  three platforms** — `crf-vmhost` is macOS-only, so for it an architecture *is* the whole target,
  which is why `_CrfHelperArchFlag` stays as it was and this worker got its own `_CrfOsdiTargetFlags`.
- Output goes to `build/linux-<arch>/`, OS-qualified unlike the macOS `build/<arch>/`, because one
  Mac can hold a Mach-O and an ELF of the same architecture at once.
- `build-linux.sh` reads the ELF **magic as well as** the machine word — unlike the `senior_worker`
  check beside it, which reads bytes 18-19 alone. Those two bytes of a Mach-O are not an architecture
  at all, so magic is what separates "wrong architecture" from "not even an ELF". Missing or rejected
  is a hard `exit 1` on both architectures now (escape hatch `CRF_ALLOW_NO_OSDI_WORKER=1`), not the
  warn-and-continue `senior_worker` gets on arm64 — that warning is right for a worker no toolchain
  can produce, and wrong for one that zig cross-builds from anywhere.

**Verified by publishing, not by reading.** From an arm64 Mac: `linux-x64` → x86-64 ELF,
`linux-arm64` → aarch64 ELF, `osx-x64` → Mach-O x86_64, `osx-arm64` → Mach-O arm64, each in both the
output folder and the publish tree, with `crf-vmhost` unchanged. zig's cross builds need only
GLIBC_2.14 / GLIBC_2.17, so they are more portable than a host `gcc` build, not less. **Not run:** the
built ELFs were never executed — the container engine on this machine was not running.

**Left alone deliberately:** `dotnet publish -r win-x64` **from a Mac or Linux** still drops a host
binary named `osdi-worker` into that publish tree (the POSIX `Exec` is conditioned on the BUILDING
machine, not the target). It reaches no package: `build-windows.ps1` must run on Windows, where that
step never runs, and it demands `osdi-worker-x64.exe` / `-arm64.exe` rather than the bare name.

**Gate:** `PackagingScriptTests.BothLinuxOsdiWorkers_AreTargetedByTheBuildAndDemandedByPackaging` —
the cross targets exist in `build.sh`, both Linux RIDs derive an architecture AND an OS in the
`.csproj`, and `build-linux.sh` reads the magic-plus-machine pair back out of the publish tree.

## A compiled Verilog-A model could never be evaluated on Windows, and the message blamed a compiler (2026-09-04)

**Symptom:** on a packaged Windows arm64 install (beta.10, auto-updated from GitHub), the Component
Parameters dialog refused a compiled Verilog-A model with "circuitRF's own model-hosting helper
('osdi-worker') was not found beside the application ... It is built from tools/osdi-worker and needs
a C compiler". Owner-reported, alongside a reasonable guess that it was an arm64 problem.

**It was not an arm64 problem, and it was not a missing compiler.** There was no Windows build of the
OSDI worker at all, on any architecture. `src/Ui/CircuitRF.Ui.csproj`'s `EnsureDeviceWorker` target
ran `tools/osdi-worker/build.sh` under `Condition="'$(OS)' != 'Windows_NT'"` and there was no `.cmd`
counterpart beside it, unlike `senior-worker`, which has had one all along. So a Windows machine ran
no OSDI build step of any kind however many compilers were installed on it — and
`build-windows.ps1`, which refuses to package without `senior_worker.exe`, was never asked about this
one. **Every Windows installer circuitRF has released shipped without it.**

**The message was the second defect, and it is the one that cost the report.** It stated a cause
("needs a C compiler") that was false on the platform it was being read on, and stated it as settled
fact — so the only action it suggested was one that could not have worked. It has been replaced by
two sentences composed from what is actually on disk at the moment of the refusal: nothing beside the
application (naming the running build, e.g. `Windows x64 build on arm64`), or workers present for
some other architecture than the model's. **The second one retires itself.** It is produced by
comparing files, not by a written-down claim about which platforms are supported, so the day a worker
for that architecture ships beside the application the sentence stops appearing with nothing to
remember to delete. `tests/Core.Tests/Devices/External/OsdiWorkerArchitectureTests.cs` asserts exactly
that transition.

**Windows ships BOTH architectures of this worker, which is the opposite of `senior-worker`'s rule
and follows from the same premise.** The match that matters is worker-to-MODEL, never
worker-to-circuitRF: the worker is a separate process, Windows runs either kind, and what constrains
it is that it `LoadLibrary`s the model into itself. `senior-worker` hosts vendor binaries that only
ever ship as x64, so its architecture is known and fixed. This one hosts the user's own build output
— and an arm64 Windows machine routinely runs a translated x64 Verilog-A compiler, whose `.osdi`
files are x64 — so neither can be assumed and both are shipped. `VerilogAFileResolver` reads the
model's PE machine word and picks; `PeImports.MachineOf` is the reader, reusing the PE parser the
worker-stub work already put there.

**Three smaller things fell out of it, all on the same Windows path:**

- **`DeviceWorkerManifest.ResolveCommand` never tried the executable suffix.** A kit's
  `device-provider.json` names the helper by bare command — the documented, gated form — so on
  Windows it resolved nothing, fell through to the system path, found nothing there either, and
  reported a missing program. It now tries `<command>` and `<command>.exe`.
- **The framed pipe needed `_setmode(_O_BINARY)` on both ends.** The header is four raw bytes of a
  `uint32` and the payload is raw doubles, so the CRT's default text translation would rewrite every
  0x0A on the way out and stop at a 0x1A on the way in. A length field whose low byte is 0x0A is
  entirely ordinary, so this would have presented as a desynchronised stream on some later call and
  never on the first.
- **The argument loop in a `.cmd` cannot chain with `&`.** `if COND a & b` runs `b`
  unconditionally in cmd, so an arg loop written that way consumes arguments in pairs whether they
  matched or not. `senior-worker/ensure-built.cmd` has that shape and gets away with it because
  `--dest <dir>` is its only real call; the new script is parenthesised instead.

**Gates:** `PackagingScriptTests.EveryHelper_IsBuiltOnWindowsToo` (a build step conditioned ON
Windows must exist for every helper that has a Windows script) and
`BothWindowsOsdiWorkers_ArePublishedAndDemandedByPackaging` (both architectures published by the
`.csproj` and demanded by `build-windows.ps1`, since building only ever warns and a release must
not).

## The Desktop shortcut the .msi lays down draws the generic Windows icon (2026-09-02)

**Symptom:** install the packaged Windows build from the `.msi`; the shortcut placed on the Desktop
carries the default Windows application icon rather than circuitRF's. Owner-reported.

**The stub had no `.rsrc` section at all.** Windows draws a non-advertised shortcut with the icon
embedded in the PE resources of the file it points at, and `circuitRF.wxs` named neither shortcut's
`Icon`, so both relied on that inheritance. In **perMachine** scope the target is the published
`circuitRF.exe`, which the `.csproj`'s `ApplicationIcon` does embed on a Windows publish, so it
looked right. In **perUser** scope `[INSTALLFOLDER]circuitRF.exe` is not the application at all - it
is the launcher stub, and the application lives under `app-<version>\`. That stub is one C file
compiled by `stub/build-stub.ps1` with **no resource script on any of its five compiler routes**, so
it carried nothing. Read back out of a built stub: seven sections, no `.rsrc`, zero resources.

**The blast radius was wider than the shortcut.** The same stub is what Explorer draws for the
install-root `.exe`, and every file association in the `.wxs` registers `Icon="CircuitRfExe"` - so in
a per-user install every `.cws`, `.csch`, `.cdd` and `.cem` on the machine had a generic document
icon too. One root cause, four visible symptoms.

**Fixed by compiling the icon into the stub**, in both `build-stub.ps1` and `build-stub.sh` (their
headers require the two to agree). Two things about `.rc` files were measured against zig 0.16.0's
resource compiler and neither is guessable:

- **A path in a `.rc` resolves relative to the `.rc` file's OWN directory**, not the working
  directory.
- **An absolute POSIX path is rejected outright** - `FileNotFound`, reported at column 1 rather than
  at the path, so it does not even look like a path problem.

So the `.ico` is **copied next to a generated `.rc` and named with a bare filename** - the one
spelling that needs no include path, no host-specific quoting and no escaping. (A `.rc` string
escapes backslashes, which makes a Windows path written into one a trap in its own right.)

`zig cc` compiles a `.rc` given on the command line, so routes 1-3 need only the extra argument.
`cl.exe` cannot - `rc.exe` compiles the `.rc` to a `.res` and cl forwards that to the linker like any
other input - so routes 4 and 5 run `rc.exe` first and fall back to an icon-less build if it is
absent or refuses.

**Measured, on all three architectures, from the real script:** the stub gains a `.rsrc` section
carrying `RT_ICON` ids 1-7 and `RT_GROUP_ICON` id 1, with the correct machine and subsystem 2 still
read back; and all seven embedded images (16, 24, 32, 48, 64, 128, 256 px) are **byte-identical to
the source artwork**.

**Two rules the fix is built around, both from this repository's own history.**

- **The icon must never cost a stub.** Every zig route compiles the `.rc` alongside the C, so an
  icon this script could not compile would otherwise fail all four routes and produce nothing - and
  a release short of its per-user installer is the exact failure this script was rewritten to
  prevent (see the 2026-08-25 entry below). A fifth route builds **without** the icon as a last
  resort, so the worst case is exactly the stub that shipped before.
- **Never trust a toolchain to have done what it was asked** - the rule the machine and subsystem
  read-backs already existed for, and the icon needs it more: a resource compiler that quietly did
  nothing exits 0 and yields a stub that launches perfectly and draws the wrong icon. Both scripts
  now parse the resource directory of the PE they just built and print `(with icon)` or a warning.
  A missing icon is a **warning, never a rejection**.

**The shortcuts also name their icon explicitly** (`Icon="circuitRFIcon.ico"` on both `Shortcut`
elements). That is belt to the stub's braces: it costs one attribute and keeps the shortcuts right
even when the embed is deliberately skipped - which it is whenever the `.ico` has not been generated
yet, or the only available toolchain cannot compile a resource script.

**Why nothing caught it:** `wix build` is perfectly happy with an icon-less shortcut, and the stub
build was equally happy producing an executable with no resources - no warning, no error, in either
place. The first report comes from a user looking at their Desktop after an install.
`tests/Ui.Tests/PackagingScriptTests.cs` now holds both halves: `WindowsInstallerShortcutsNameTheirIcon`
requires every `Shortcut` to name a declared `Icon`, and `LauncherStubScriptsCompileTheIconIntoTheStub`
requires both stub scripts to find the `.ico`, generate the `.rc`, and actually pass it to the
compiler.

---

## A Windows release shipped 5 of 9 artifacts: the launcher stub "could not be built" for arm64 and x86 (2026-08-25)

**Symptom:** `.\packaging\windows\build-windows.ps1` on a Windows-on-ARM machine builds the x64
stub, then reports for arm64 and for x86 that no C toolchain could build the launcher stub. Which
architectures fail VARIES BETWEEN RUNS, which is the single most important fact in this entry and
the one that took two runs to see. The
per-user `.msi` and the `.zip` update payload are skipped for both, and the run ends
`INCOMPLETE: no launcher stub for arm64, x86.` — five artifacts where a release needs nine, with no
self-updating channel on two of the three architectures.

**Two unrelated causes that look identical in the log.** They have to be separated before either can
be fixed, and the log line that separates them is the one that is *absent*.

### x86: nothing was wrong with the compiler. PowerShell threw away a successful build.

The only output was one line:

```
'-macrofusio' is not a recognized feature for this target (ignoring feature)
```

That is an LLVM **warning**, on stderr, which says in its own text that it is ignoring the feature
and carrying on. zig exited 0. The stub compiled.

`build-stub.ps1` captured the compiler's output the obvious way:

```powershell
$ErrorActionPreference = 'Stop'          # at the top of the script
...
$log = & zig cc ... 2>&1
if ($LASTEXITCODE -ne 0) { ... }
```

**Under Windows PowerShell 5.1 that is not a capture, it is a trap.** Merging a *native* command's
stderr into the success stream while the preference is `'Stop'` turns the first stderr line into a
`NativeCommandError` and **throws**. `$LASTEXITCODE` is never read. The exit code is irrelevant — it
can be 0. So **any warning at all fails the build**, and the more warnings a toolchain emits the
more likely it is to be declared broken.

**How to tell this apart from a real compiler failure, from the log alone:** the script prints its
own line on the exit-code path (`zig cc failed with exit N`). For arm64 that line is present. For
x86 it is **absent** — the single line in the log is the caught exception's `.Message`, because a
`NativeCommandError`'s message *is* the stderr text it objected to. An absent line is the evidence.

**It does not reproduce on a developer's machine.** pwsh 7.3+ dropped this behaviour, so the same
script and the same warning succeed under `pwsh` on macOS or Linux and fail only under the
`powershell.exe` that cuts the release. Verified both ways.

**Fix:** `Invoke-Compiler` in `build-stub.ps1` sets the preference to `'Continue'` for exactly the
duration of the call, then decides from the exit code and the artifact.
`tests/Ui.Tests/PackagingScriptTests.cs`'s `PowerShellScripts_CaptureNativeStderr_OnlyWithErrorActionContinue`
holds it shut — it tracks the preference down each script rather than guessing by line distance, and
it found **four more instances of the same bug** in `build-windows.ps1`'s WiX extension check, where
one incidental line from `wix` would have ended the entire Windows release at its first step.

### arm64 and x86: zig on this machine crashes at random, roughly six times in seven

zig exits `-1073741819` (0xC0000005, an access violation) having printed **nothing at all** — a
crash, not a refusal, so neither the stub source nor the flags are implicated. The machine ran the
correct **native** `zig-aarch64-windows-0.16.0`, so the usual "you are running the x86_64 zig under
emulation" answer did not apply.

**The first theory was wrong, and it is worth recording why**, because it is a good theory that
survives the first run's evidence and dies on the second's. It was: with no explicit `-mcpu`, zig
resolves the CPU natively whenever the target's architecture and OS match the host's, so
`-target aarch64-windows-gnu` on a Windows-on-ARM host is a **native** build down a different code
path while every other architecture is a cross build. That explains why aarch64 alone failed in run
1 — and it **predicts x86 works**, because x86 is a cross build from an ARM host. x86 does not work.

**What actually settles it: the same command gave different answers on different runs.**

```
run 1   x64    native CPU, shared cache        -> BUILT, first attempt
        arm64  native CPU, shared cache        -> crashed
        x86    native CPU, shared cache        -> ran far enough to emit an LLVM warning
run 2   x64    baseline, baseline -O0, then private cache -> BUILT on the third attempt
        arm64  all four routes                 -> crashed
        x86    all four routes                 -> crashed
```

Run 2's fourth route is character for character what built x64 on the **first** attempt in run 1,
and it crashed. The x86 native-CPU command emitted a warning and carried on in run 1 and crashed
silently in run 2. No deterministic fault in a target, a flag, a cache or the source can do that.
**Across 15 attempts, 2 succeeded** — roughly one in seven, spread over every target.

**Fix: retry.** A ladder of four *different* ideas was the wrong shape for a dice roll; at one in
seven it fails more often than not. `build-stub.ps1` now retries each route — 40 attempts per
architecture, which takes the miss rate from 4.6% at twenty attempts to 0.2%. It costs nothing when
it is not needed, because a crash returns instantly and a healthy zig never sees attempt two.

**What counts as a crash is deliberately not one magic number.** Every NTSTATUS exception code has
its top bit set and so arrives as a **negative** exit code — stack overflow `0xC00000FD`, illegal
instruction `0xC000001D`, heap corruption `0xC0000374` are the same event and want the same answer.
Testing for the one code that happened is how the next one gets misread as a compiler refusal and
retried zero times. **No output at all counts too:** a compiler that refuses code says why, on
stderr, always; every crash observed here printed nothing whatsoever. A genuine compile error is
therefore tried once per route and not forty times — verified.

**How often it crashed is reported on success rather than swallowed.** A toolchain that works one
time in seven is a fact about the machine that the operator needs, and a tidy "OK" is how it stays
unfixed.

**The flags were kept anyway, on their own merits** — `-mcpu=baseline` because the stub ships to
other people's machines and building it for whichever CPU cut the release is wrong even when it
works; the private zig cache because a crash part-way through writing `%LOCALAPPDATA%\zig` can leave
a half-written entry, and this machine is producing crashes.

**Still open: why zig crashes at all.** Nothing here diagnoses that — it is worked around. The
`vswhere` route below is the way off zig entirely, and it now reports why it was skipped rather than
not appearing in the log at all.

### Confirmed: retrying works, and the real rate is about one in twelve

The next run built **all 9 artifacts**. x64 succeeded on attempt 1; arm64 on **attempt 13** (12
crashes before it) and x86 on **attempt 11** (10 crashes). So the rate is worse than the one in
seven estimated from the earlier runs, and the 40-attempt budget was the right size — twenty would
have been marginal for arm64 and the release would have been short again.

### `[uint32]` on a negative exit code THROWS, and it hid in the error path

```powershell
'0x{0:X8}' -f [uint32]$Code        # Cannot convert value "-1073741819" to type "System.UInt32"
'0x{0:X8}' -f [uint32]($Code -band 0xFFFFFFFFL)    # 0xC0000005
```

**PowerShell's `[uint32]` cast is checked, not a reinterpret.** With `$ErrorActionPreference =
'Stop'` it ends the script. `diagnose-zig.ps1` died on it at the first crash it existed to measure,
before writing any report at all.

**The identical expression was live in `build-stub.ps1` and survived only by luck:** 0xC0000005 is
matched by an `-eq` test one line above, so the cast was never reached for the one code this machine
happens to produce. A stack overflow (0xC00000FD) or heap corruption (0xC0000374) would have thrown
*inside the error path* and taken the architecture down while reporting a crash.

**A dry run cannot catch this class.** The machine it was rehearsed on never crashed, so the line
never executed — a diagnostic's error path only runs when the fault it exists for occurs. The same
reasoning applies to the report file: it was assembled in memory and saved as the last statement, so
a failure part way through left *no file at all* and everything sections A and B had established was
lost. It is now written line by line as it goes.

### Leading hypothesis, untested: memory

The release box has **8 GB total and was showing 3.5 GB free**. An allocation that fails and is not
checked becomes a null dereference, and a null dereference on Windows is **0xC0000005 exactly** —
silent, random, and specific to a machine under pressure. `diagnose-zig.ps1` now samples free memory
before every invocation and compares the attempts that crashed with the ones that did not, which
settles it either way.

### DIAGNOSED: zig 0.16.0's own aarch64-windows build has a memory-safety fault

`diagnose-zig.ps1`, 102 invocations on the release box. **49 succeeded, 50 crashed.**

**Windows named the faulting module, and it is `zig.exe` itself — not a DLL loaded into it.** That
alone removes anti-malware or EDR injection, which was the other external explanation and the one
no zig version would have fixed.

**Every crash is at essentially one code offset.** Fault offsets `0x910f34`, `0x910f34`, `0x910f34`,
`0x910f2c` — an 8-byte spread — and a **single fault bucket** (1323229458579051044) across all of
them. Scattered corruption produces scattered faults; one site means one instruction dereferencing a
pointer that is intermittently bad.

**Three different exception codes at that one site:**

| code | count | meaning |
|---|---|---|
| `0xC0000005` | 46 | access violation |
| `0xC00000FD` | 2 | **stack overflow** |
| `0xC0000374` | 2 | **heap corruption** |

Heap corruption is detected long after it is caused, and stack overflow at the same site as an
access violation is what stack exhaustion looks like when the guard page is sometimes hit cleanly
and sometimes not. That mixture at a single offset is a memory-safety fault inside the compiler.

**What the sections ruled out, each by measurement rather than argument:**

| ruled out | evidence |
|---|---|
| start-up | `zig version` 10/10, `zig env` 10/10 |
| **memory pressure** | 2169 MB free before a success, 2190 MB before a failure (49 vs 53 samples) — 1%, and the *wrong way round*. This had been the leading hypothesis; it is dead |
| AV / EDR injection | faulting module is `zig.exe`, not an injected DLL |
| the clang front end | `zig build-exe` crashes 6/10 with no C and no clang involved |
| the link stage / mingw / libc | `-c` alone crashes 5/10, before any linking |
| our source, and every flag | no flag correlates; `-Wl,--subsystem,windows` read 0/6 while `-luser32`, which includes it, read 5/6 |
| the shared cache | a private cache crashed 6/6 |
| one bad target | all three crash; x86's 2/10 in section C read 4/10 and 6/10 minutes later in section D |

**The control row did its job.** "bare, must refuse" returned 3 refusals *and* 3 crashes, which is
how we know the harness distinguishes a compiler that rejected the code from one that fell over — if
it had reported those refusals as crashes, nothing else in the report would have been trustworthy.

**Nothing here is fixable in this repository.** `CRF_ZIG` now names a specific zig, as
`build-stub.sh` has always allowed, so a different version can be tried without uninstalling
anything — an older build is the first thing to reach for. Setting it to something unresolvable is a
**hard error**, deliberately: falling back to the zig on PATH would build with the compiler you were
trying to replace and report OK, answering the wrong question. That was caught in testing, where a
bogus path produced a clean green build.

The guidance printed on failure has also been corrected: it used to say that Windows on ARM needs
the windows-aarch64 zig and that the x86_64 one runs emulated and crashes. This machine **is**
running the native windows-aarch64 build, and it crashes anyway.

### Second run: confirmed, and a fourth memory-safety code appeared

A repeat run on the same zig, 102 invocations, 53 succeeded and 45 crashed.

**The fault offsets are identical across runs** — `0x910f34` / `0x910f2c` again, the same 8-byte
site. A fault that reproduces at one address across separate runs on separate days is a fixed place
in the program, not drifting corruption.

**A fourth exception code turned up at that same site: `0xC0000409`, STATUS_STACK_BUFFER_OVERRUN** —
the `/GS` security cookie check firing. With `0xC0000005`, `0xC00000FD` (stack overflow) and
`0xC0000374` (heap corruption), that is **four distinct kinds of memory fault at one code site**.
No reading other than memory corruption inside the compiler survives that combination, and nothing
on the machine or in this repository can produce it.

Memory was refuted a second time and in the same direction: 3263 MB free before an attempt that
worked, 3386 MB before one that did not.

The summary now names every crash code it saw, because a column of hex does not make that argument
on its own and four status codes are four lookups.

### Two bugs in the diagnostic, both found only by running it against a real fault

**`Add-Content` per line hit a sharing violation and blamed the event log.** Several hundred
open-close cycles on one file eventually collide with whatever else has it open for an instant, and
the throw landed *inside section G's `try`* — so the report said `could not read the Application
log` when the log had been read perfectly, and the remaining crash records were lost. Two separate
faults there, each worth naming:

- **The `try` wrapped the printing as well as the read.** A failure while WRITING was reported as a
  failure to READ, naming the wrong subsystem entirely and pointing the next person at event-log
  permissions. The `try` now wraps the read and nothing else.
- **A diagnostic that dies because its own logging failed destroys the evidence it exists to
  collect.** Logging is now one `StreamWriter` with `AutoFlush` — the survives-a-crash property is
  kept, with one handle instead of hundreds — and a write failure is swallowed rather than fatal.

### CLOSED: zig 0.15.1 is clean on the same machine. It is a 0.16.0 regression.

Same box, same tests, `CRF_ZIG` pointed at 0.15.1 (winget replaced 0.16.0 rather than installing
beside it, so the PATH zig became 0.15.1 outright):

| test | 0.16.0, two runs | 0.15.1 |
|---|---|---|
| trivial C, x86_64-windows-gnu | 9/10, 8/10 | **10/10** |
| trivial C, aarch64-windows-gnu | 8/10, 6/10 | **10/10** |
| trivial C, x86-windows-gnu | 2/10, 8/10 | **10/10** |
| `-c` only | 5/10, 4/10 | **10/10** |
| compile and link | 6/10, 5/10 | **10/10** |
| `zig build-exe` | 4/10, 2/10 | **10/10** |
| private cache | 0/6, 0/6 | **6/6** |

**95 crashes across ~200 invocations on 0.16.0; zero out of 102 on 0.15.1.** The control row still
refuses correctly (6/6 `exit 1`), so the harness had not simply stopped noticing. Section G shows no
new crash records — the ones listed are the previous run's, by timestamp.

It is also four to eight times faster, because none of the time is being spent crashing and
retrying: compile-and-link 118 ms against roughly a second.

**So the fault is a regression in zig 0.16.0's aarch64-windows build, and the fix is a version.**
`BUILDING.md` now pins `winget install zig.zig --version 0.15.1` with the reason attached, because
the plain command fetches the latest and walks a fresh machine straight back into three days of
this.

**The build-time notice is triggered by the symptom, not by a version string.** A hard-coded list of
bad versions rots the moment another is released; "this compiler just crashed N times" is true
whenever it prints, and naming a version measured *clean* is useful without asserting anything about
versions nobody has tested. The zig version now appears in the build line too — every report of this
so far had to be followed by "which zig was that?".

**The retry ladder stays.** It costs nothing on a healthy toolchain (attempt 1, every time) and it
is what turned this from a blocked release into a slow one. Being able to ship while the cause was
still unknown is the point of it.

### Also found: `build-stub.sh` had drifted and could not produce a working stub at all

The cross-platform route was left behind when the app name moved to a bare token (2026-08-25). It
still passed `-DCRF_APP_NAME="\"$app\""`, so the name arrived **including the quotes** and the stub
went looking for a file literally called `"circuitRF".exe`. It also still used `-mwindows`, which is
a no-op under `zig cc` and yields a CONSOLE stub. Neither shows up on the machine that cuts a
release, because a release is cut on Windows with the `.ps1`. Both fixed, and it now reads the
machine and subsystem back out of the PE exactly as the `.ps1` does.

---

## `wix build` failed with WIX0091 "duplicate Registry" the moment `.cws` was added (2026-08-23)

**Symptom:** `.\packaging\windows\build-windows.ps1` publishes and harvests fine, then stops with four
errors — `WIX0091: Duplicate Registry with identifier 'regw.…'` and `'regFn.…'` — pointing at the
workspace ProgId's first `<Extension>` and, as "the previous error", at its second. No .msi is
produced.

**Not architecture-specific, and there is no second script to fix.** `build-windows.ps1` takes
`-Arch x64|arm64|x86` and compiles the same single `circuitRF.wxs` for all three; the failure is in
that file, so it failed identically on every architecture.

**Cause: the `<Verb>` was declared twice under one ProgId.** The workspace ProgId claims both
spellings, and each extension carried its own copy of the open verb:

```xml
<ProgId Id="circuitRF.Workspace" ...>
  <Extension Id="crfw" ...><Verb Id="open" Command="Open" .../></Extension>
  <Extension Id="cws"  ...><Verb Id="open" Command="Open" .../></Extension>   <!-- the duplicate -->
</ProgId>
```

A `Verb` is registered against the **ProgId, not the extension it is nested in**. It writes
`HKCR\<ProgId>\shell\open` (the friendly name, from `Command`) and
`HKCR\<ProgId>\shell\open\command` — neither key mentions `crfw` or `cws`. Two verbs under one
ProgId are therefore two *byte-identical* rows, and WiX generates a row's identifier from its
root/key/name, so the ids collide. That is the whole of it, and it explains the count: exactly two
duplicates, one of them prefixed `regFn` — the friendly-name row.

**Verified against the real toolset, not reasoned about.** `wix` warns that it "only supports
Windows", but the compile and link stages are managed and do run on macOS — enough to reproduce
WIX0091 exactly, isolate the cause by bisecting the two candidate attributes, confirm the fix links
clean, and dump the linked output's registry table. (`wix build -o out.wixipl` writes a zip
containing `wix-ir.json`; the `Registry` symbols in it are the rows the .msi will carry. What blocks
a full macOS run is only `Directory/@Name` validation, which mis-fires off-Windows.)

**A first attempt blamed `ContentType` and was wrong.** Both extensions also named the same content
type, which looks like the same kind of collision. It is not: `ContentType` writes
`HKCR\.<ext>\Content Type`, which is keyed by the *extension*, so it may safely repeat. Removing it
changed neither the reported identifiers nor their count — the tell that the diagnosis was wrong,
since a fix that touches the cause always moves at least one of the two. The bisect above confirms
it directly: duplicate content type + single verb links clean; single content type + duplicate verb
fails.

**Fix:** declare the verb under the first extension only —
`<Extension Id="cws" ContentType="application/x-circuitrf-workspace" />`, self-closing. Nothing is
lost, which the linked registry table shows: `.cws` still gets its own `HKCR\.cws` default value
naming `circuitRF.Workspace`, and that ProgId's single `shell\open\command` is what Explorer runs.
The dump also confirms the whole table is otherwise sound — all ten extensions registered, all nine
ProgIds carrying an icon and an open verb, no duplicate row anywhere.

**Guard:** `PackagingScriptTests.WindowsInstallerDeclaresEachProgIdVerbOnlyOnce` parses the `.wxs`
and fails if any ProgId contains the same `Verb` id twice. Verified by re-introducing the duplicate:
it goes red and names the ProgId. It exists because `wix build` is the only other thing that
notices, and it runs on Windows, with the WiX toolset installed, at release time — the furthest
possible point from the edit.

**Linux and macOS were checked at the same time and are clean.** macOS packaged without complaint.
On Linux the shape that is illegal on Windows is the *correct and only* representation: a
shared-mime-info `<mime-type>` is a container of globs, so `*.crfw` and `*.cws` under one type is
how it is meant to be written, and there is no per-extension verb to duplicate — the `.desktop`
entry carries one `Exec=` for all nine types. Checked rather than assumed: the mime xml parses, no
`<mime-type>` element repeats, no glob is claimed by two types, the `.desktop`'s `MimeType=` list
and the declared types are the same set of nine in both directions, and `build-linux.sh`, `postinst`
and `postrm` pass `bash -n`.

## Opening a document by double-click: two things were already wrong before anything was added (2026-08-23)

**Asked for:** every document type (`.csch`, `.clay`, `.cdd`, `.csym`, `.ctech`, and `.cem`) should
open from Finder / Explorer / a Linux file manager, the way `.cws`, `.charm` and `.wBond` already did.
Adding them is three declaration files and a dispatcher case each. Looking at those three files first
turned up two defects in what was already there.

### 1. Windows never registered `.cws` — only `.crfw`

`circuitRF.wxs` had one `<Extension Id="crfw">` for the workspace ProgId. The macOS plist and the
Linux mime file had claimed **both** spellings since R-h8-10, and `App.OpenFiles` has always opened
both, for the reason the plist's own comment gives: a workspace saved into a folder is that folder's
`.cws`, and `.crfw` is the standalone spelling. So on Windows every `.cws` on the machine had no
owner and double-clicking one did nothing at all.

Nothing caught it because the "a declared type must be handled" parity test existed for the plist
only. There are now three — one per platform — plus one asserting the three claim the **same set**,
which is the check that would have caught this: a type registered on one platform and not the others
is a file that opens on the developer's machine and not on the user's.

### 2. `src/Ui/linux/` and `packaging/linux/` were two divergent copies, and the tests read the one that never shipped

`build-linux.sh` installs `packaging/linux/circuitrf.desktop` and `packaging/linux/circuitrf-mime.xml`.
`WBondStandaloneTests` read `src/Ui/linux/` — a second set that nothing referenced anywhere else. They
disagreed on:

| | `src/Ui/linux/` (tested) | `packaging/linux/` (shipped) |
|---|---|---|
| harmonicaRF MIME | `application/x-harmonicarf-document` | `application/x-circuitrf-harmonica` |
| wBond MIME | `application/x-wbond-design` | `application/x-circuitrf-wbond` |
| `Exec=` | `/usr/bin/circuitrf %U` | `/opt/circuitrf/circuitRF %F` |
| `postinst` | `xdg-mime` / `xdg-desktop-menu`, three apps | `ln -sf` + `update-*-database`, one app |
| entries | three (`circuitrf`, `harmonicarf`, `wbond`) | one |

**`packaging/linux/` is now the only copy** and the tests read it. The `x-circuitrf-*` names win
because they are the ones that have actually been installed on a machine, and they match the
`ContentType` attributes in the `.wxs`.

**The two extra `.desktop` entries are gone rather than moved, and that is the honest count**:
`build-linux.sh` does one `dotnet publish` with no `CrfApp` loop, so the `.deb` ships **one**
application. A menu entry for harmonicaRF or wBond would launch a binary that is not in the package.
If the `.deb` ever ships all three, `TheLinuxPackageShipsItsDesktopEntry` is where they come back.

### The declaration, in one place per platform

| | file | what one type costs |
|---|---|---|
| macOS | `src/Ui/Assets/macOS/Info.plist` | one `UTExportedTypeDeclarations` dict + one `CFBundleDocumentTypes` dict |
| Windows | `packaging/windows/circuitRF.wxs` | one `<ProgId>` with an `<Extension>` and an `open` `<Verb>` |
| Linux | `packaging/linux/circuitrf-mime.xml` + `circuitrf.desktop` | one `<mime-type>` + one entry in `MimeType=` |

**No build script, install layout or shipped-file set changed.** The six new types are `Editor` role
on macOS, not `Viewer` — unlike `.charm` and `.wBond`, circuitRF is the only application that opens
them, so there is no exported/imported split to make and no Launch Services arbitration to lose.

All six are JSON, and the Linux entries say so with `<sub-class-of type="application/json"/>`: without
it `shared-mime-info` content-sniffs them as `text/plain`, and the sniffed answer can beat the glob's.

---

## `build-linux.sh` dies at its first step: no `libSkiaSharp.so` on Linux (2026-08-21)

**Reported:** `./packaging/linux/build-linux.sh x64` on Linux arm64, at `🎨 Building icons...`:

```
System.DllNotFoundException: Unable to load shared library 'libSkiaSharp' or one of its dependencies.
  .../tools/IconGen/bin/Debug/net10.0/runtimes/linux-arm64/native/libSkiaSharp.so: cannot open ...
   at Svg.Skia.SKSvgSettings..ctor()
   at Program.<Main>$(String[] args) in .../tools/IconGen/Program.cs:line 57
```

**Cause: SkiaSharp does not ship its Linux natives transitively, and never has.** `tools/IconGen`
referenced only `Svg.Skia` 5.2.1, which resolves `SkiaSharp` **4.148.0**, whose own `.nuspec` lists
exactly two native-asset dependencies for `net6.0`/`net9.0`:

```xml
<dependency id="SkiaSharp.NativeAssets.macOS" version="4.148.0" />
<dependency id="SkiaSharp.NativeAssets.Win32"  version="4.148.0" />
```

There is no Linux entry — by design; SkiaSharp expects a Linux consumer to choose between the
fontconfig-linked build and the standalone one. So the package graph put `libSkiaSharp.so` nowhere,
on any Linux. **This is not arm64-specific**: an x64 Linux machine fails identically with `linux-x64`
in the probed paths. It is invisible on Windows and macOS, where the transitive natives are present
and the tool works — which is why it survived to a first Linux packaging run.

**Fix:** `tools/IconGen/IconGen.csproj` names `SkiaSharp.NativeAssets.Linux.**NoDependencies**`
4.148.0, conditioned on the host being Linux.

**Why `.NoDependencies` and not the plain package — measured, not assumed.** Reproduced and fixed in
a bare `mcr.microsoft.com/dotnet/sdk:10.0` arm64 container (same architecture as the report):

| IconGen references | result in a bare container |
|---|---|
| `Svg.Skia` only | `libSkiaSharp.so: cannot open shared object file` — no `.so` anywhere in the output |
| `+ SkiaSharp.NativeAssets.Linux` | `.so` present, and then **`libfontconfig.so.1: cannot open shared object file`** |
| `+ SkiaSharp.NativeAssets.Linux.NoDependencies` | ✓ all three icon sets rendered, no system packages installed |

The plain package's `libSkiaSharp.so` links `libfontconfig.so.1` (confirmed directly — the string is
in the ELF; the `.NoDependencies` build has no such reference). The three brand SVGs contain **zero**
`<text>` elements, so nothing here needs a font at all, and paying for a system dependency to
rasterise pure paths would only move the failure to whichever build machine lacks it.

**Why the reference is host-conditioned** (`Condition="$([MSBuild]::IsOSPlatform('Linux'))"`): the
package is ~192 MB unpacked across 13 Linux RIDs, and every packaging script runs IconGen locally for
the machine it is on, so a Windows or macOS restore would pay that for nothing. Verified both ways —
`SkiaSharp.NativeAssets.Linux` is absent from the macOS `project.assets.json` (the `HarfBuzzSharp`
Linux natives that appear there are its own transitive dependency, unrelated), and all three icon sets
build on Linux arm64.

Gate: `tests/Ui.Tests/PackagingScriptTests.IconGenNamesALinuxNativeSkiaSharp` — nothing else can
notice this from a macOS or Windows CI run.

### Noted in passing, not changed

`Avalonia.Skia` 12.0.3 depends on the **plain** `SkiaSharp.NativeAssets.Linux`, so the shipped
application's own `libSkiaSharp.so` does want `libfontconfig.so.1` at run time — and the app renders
text, so it genuinely wants system fonts, unlike IconGen. `build-linux.sh` now declares **no**
`--depends` at all (see below). A desktop that can run the app almost certainly has fontconfig already,
so this has never been reported; adding `libfontconfig1` to `--depends` would make it explicit rather
than lucky.

---

## A versioned `libicu` dependency makes the .deb uninstallable on the next distribution (2026-08-21)

`sudo apt install ./circuitRF-1.0.0-beta.1-arm64.deb` refused before unpacking anything:

```
 circuitrf : Depends: libicu76 but it is not installable or
                      libicu74 but it is not installable or  … (down to libicu67)
      but none of the choices are installable:
      [no choices]
```

**`[no choices]` is not "ICU is missing" — it is "none of those package NAMES exists here."** ICU bumps
its SONAME every release and the Debian package name follows it, so an alternatives list can only name
the versions that existed the day it was written. A machine shipping `libicu77`/`libicu78` has perfectly
good ICU and still matches nothing in the list, and dpkg alternatives have no wildcard or
version-range form that could express "any libicu" — so the failure was scheduled, not accidental, and
widening the list only moves the date.

**The pin was never what made ICU work.** The package installs a **self-contained** publish, and .NET's
globalization shim `dlopen()`s `libicuuc.so.<N>` across a wide range of N at start-up; it finds whatever
the machine has, with no help from package metadata. So the dependency was removed outright rather than
extended. What replaces it is a **soft check in `postinst`**: if `ldconfig -p` shows no `libicuuc.so.*`
it prints what to install and names `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, and the install still
succeeds — a machine with no ICU gets an app that starts without culture data, which beats an app that
cannot be installed.

Gate: `tests/Ui.Tests/PackagingScriptTests.DebDeclaresNoVersionedIcuDependency` — it reads the `--depends`
lines of `build-linux.sh` (ignoring comments, which discuss the old list on purpose) and fails on any
`libicu<digits>`, and it requires `postinst` to keep the `libicuuc` check, since with no declared
dependency that check is the only thing left that can tell a user what is wrong. Verified to fail on
reintroduction, not just assumed.

---

## `codesign --deep` strips crf-vmhost's virtualization entitlement (2026-08-22)

**Symptom, and where it hides:** an installed circuitRF refuses every compiled device model with

```
crf-vmhost: the virtual machine configuration was rejected: Invalid virtual machine configuration.
The process doesn't have the "com.apple.security.virtualization" entitlement.
```

while the *same* `crf-vmhost`, run out of `tools/macos-vmhost/build/`, starts a VM perfectly. So
`dotnet run` worked throughout development, and **every `.dmg` ever produced shipped a VM host that
could not start** — on both architectures. Found only by running the binary out of the packaged
`.app` rather than out of the build tree.

**Cause.** `bundleFor*MacOS.sh` ended with

```sh
codesign --force --deep --sign "-" --entitlements "$ENTITLEMENTS" --timestamp=none "$BUNDLE_DIR"
```

`--deep` re-signs **every nested executable with the entitlements given on that command line**, and
`$ENTITLEMENTS` is circuitRF's (`com.apple.security.files.user-selected.read-write`). So the deep
pass overwrote the entitlement `tools/macos-vmhost/build.sh` had correctly applied minutes earlier.
Measured, not inferred:

```
$ codesign -d --entitlements - --xml .../build/arm64/crf-vmhost   → com.apple.security.virtualization
$ codesign -d --entitlements - --xml .../circuitRF.app/.../crf-vmhost
                                                  → com.apple.security.files.user-selected.read-write
```

Nothing warns. `codesign` was asked to do exactly this and did it.

**Fix — inside-out, and the ORDER is the whole of it.** After the deep pass: re-sign `crf-vmhost`
with `tools/macos-vmhost/crf-vmhost.entitlements`, then **re-seal the bundle without `--deep`**.

- The re-seal is not optional bookkeeping: the outer signature records each nested binary's cdhash,
  so a bundle whose inner binary changed afterwards fails `codesign --verify --deep --strict`.
- The re-seal must **not** be `--deep`, or it strips the entitlement straight back off — which is
  the same bug wearing a hat.

Verified after the fix: the entitlement is present, `codesign --verify --deep --strict` says *valid
on disk* and *satisfies its Designated Requirement*, and the packaged binary boots the guest and
reaches `CRF-GUEST-READY`.

`PackagingScriptTests.MacBundleScripts_ReSignTheVmHostWithItsOwnEntitlements` holds both halves shut
for all three bundle scripts.

---

## The Intel guest image needs the x86-64 glibc runtime too (2026-08-22)

**Would have been the first Intel build's failure, caught before it shipped.**
`tools/macos-vmimage/build-image.sh` carried the Ubuntu x86-64 glibc runtime into the initramfs
under `if [ "$arch" = aarch64 ]`, and `sources.lock` explained why: *"Only needed on Apple Silicon;
an Intel host runs x86-64 natively against its own guest userland."*

**The second half of that sentence is false.** The guest userland is **Alpine, which is musl** —
on *both* architectures. `senior_worker` and every vendor model library it loads are built against
**glibc** and name `/lib64/ld-linux-x86-64.so.2` as their ELF interpreter:

```
$ file tools/senior-worker/build/senior_worker
ELF 64-bit LSB executable, x86-64, ..., interpreter /lib64/ld-linux-x86-64.so.2
```

Alpine has no such file. On Apple Silicon the runtime went in for Rosetta's sake and the loader came
with it; on Intel nothing would have put it there, and the worker would have died at the dynamic
loader before running a line — a failure naming a loader, not a model.

The two hosts need it for different reasons and **both need it**: Rosetta translates *instructions*
and supplies no libraries (and the native userland is arm64 besides); an Intel guest runs the program
natively, but musl is still not glibc. The guard is gone and both lists in
`tools/macos-vmhost/ensure-built.sh` now include the Ubuntu tarball — listing it for arm64 only made
an Intel machine look cached when it was one download short.

**Adjacent, same shape:** the kernel is per-architecture in FORM as well as content. An aarch64
`Image` is unwrapped from its EFI *zboot* container because `VZLinuxBootLoader` runs no EFI stub; an
x86-64 `bzImage` is handed over **unchanged**, because its self-decompressing stub is part of the x86
boot protocol that boot loader implements. The old single "does this look like a kernel" check
warned about missing arm64 magic on a perfectly good bzImage; it is per-architecture now
(`ARM\x64` at offset 56, `HdrS` at 0x202), and `build-macos.sh` re-checks the same magic in the
finished bundle, because `lipo` knows nothing about a Linux kernel.

---

## "It never used to ask" — Gatekeeper, and what did and did not change (2026-08-22)

**Reported:** after the Intel-packaging work, macOS blocks the app on first launch and the user has
to go to System Settings to allow it. It is believed not to have done that before.

**The signing change was NOT the cause, and that was measured rather than argued.** Two copies of
the same bundle, one signed with the pre-change sequence (a single `codesign --deep` pass) and one
with the new sequence, compared:

```
                    old.app                      new.app
Format              app bundle, Mach-O (arm64)   app bundle, Mach-O (arm64)
CodeDirectory       flags=0x2(adhoc)             flags=0x2(adhoc)
Signature           adhoc                        adhoc
TeamIdentifier      not set                      not set
spctl --assess      rejected                     rejected
```

Identical in every respect Gatekeeper reads. Only the CDHash differs, as it must — the nested
`crf-vmhost` changed.

**What actually decides it.** An ad-hoc signature (`codesign --sign "-"`) has no identity behind it,
so Gatekeeper cannot trust it *however the bundle is formed*. Every build this repository has ever
produced is refused once the file carries `com.apple.quarantine`. The two things that plausibly
changed for the reporter:

1. **macOS 15 (Sequoia) removed the Control-click ▸ Open bypass.** The blocked-launch-then-System
   Settings ▸ Privacy & Security ▸ Open Anyway flow is what replaced it. Everything in this repo
   told users to Control-click, which had quietly become wrong.
2. **Quarantine only attaches to a file that was downloaded.** An app run from `bin/` or copied by
   hand has no quarantine attribute and is never assessed. The first install from a real `.dmg` is
   the first time Gatekeeper is involved at all.

**`LSFileQuarantineEnabled` has nothing to do with any of this**, though the comment beside it in all
three `Info.plist`s claimed it "suppresses the quarantine 'damaged app' dialog for ad-hoc signed
builds". It governs whether files the app *creates or downloads* are quarantined — the flag a browser
opts into. The comment is corrected in place; believing it costs an afternoon.

**The only fix is Developer ID + notarisation**, and it is now a no-edit path: `CRF_SIGN_IDENTITY`
selects the certificate (default `-`, ad-hoc, unchanged), and `CRF_NOTARY_PROFILE` names a
`notarytool store-credentials` keychain profile, at which point `build-macos.sh` signs the disk image,
notarises it and staples the ticket. Setting an identity also turns on the hardened runtime and a
secure timestamp, both of which notarisation requires.

**Two traps found while wiring that up:**

- **A signed-but-unnotarised build is still refused.** The script says so explicitly rather than
  reporting success, because "I signed it and it still asks" is the obvious next report.
- **`--` is illegal inside an XML comment, `plutil -lint` accepts it anyway, and `codesign` does
  not.** Writing `--options runtime` in a comment in `Entitlements.plist` produced
  `Failed to parse entitlements: AMFIUnserializeXML: syntax error near line 19` — a line number and
  no cause. The natural thing to write in a comment about signing is a codesign flag, so this is
  easy to walk into; spell the flags out in prose.
  `PackagingScriptTests.MacPlists_HaveNoDoubleHyphenInsideAComment` holds it. It immediately found
  three dormant instances of the same thing in the `*-Info.plist`s, which survive only because
  nothing hands those files to the strict parser.

**Entitlements the hardened runtime forces.** `Assets/macOS/Entitlements.plist` now declares
`allow-jit` and `allow-unsigned-executable-memory` (.NET's JIT writes and then executes memory),
`disable-library-validation` (`osdi-worker` `dlopen()`s a vendor kit's compiled model, which carries
nobody's signature but its author's) and `allow-dyld-environment-variables`. They are inert in an
ad-hoc build. Declared now rather than at notarisation time because the failure they prevent —
notarises cleanly, then dies at launch or at the first device model — costs a round trip through
Apple's notary service to discover.

**Verified 2026-08-22, once a Developer ID Application certificate existed** (the entitlement set
above was written before one did, so this was the pass that could have found it wrong and did not):
the bundle signs with `flags=0x10000(runtime)` and a secure timestamp, all four .NET entitlements
survive into the signature, `crf-vmhost` keeps `com.apple.security.virtualization` through the
re-sign and re-seal with a real identity, `codesign --verify --deep --strict` passes, the app
launches (so the JIT entitlements are right), and the packaged `crf-vmhost` boots a guest to
`CRF-GUEST-READY`. `spctl -a` then reports exactly the expected remaining gap:

```
rejected
source=Unnotarized Developer ID
```

which is the plainest possible statement that signing alone does not remove the prompt.

**Still not verified here:** the notary service round trip itself (submit / staple), which needs
working credentials.

---

## Do the bundled helper programs need approving separately? No — but a KIT's model library does (2026-08-22)

Asked while fixing the Gatekeeper story, and answered by measurement rather than reasoning, because
every wrong answer here is silent.

**What is actually in `Contents/MacOS/` that macOS could execute:**

| File | Kind | Gatekeeper's involvement |
|---|---|---|
| `circuitRF` / `harmonicaRF` / `wBond` | Mach-O | the app itself |
| `crf-vmhost`, `osdi-worker`, the `.dylib`s | Mach-O | executed/loaded by macOS |
| `senior_worker` | **Linux ELF** | **none, ever** |

`senior_worker` is worth stating plainly: macOS never executes it. It is copied into a directory
shared into the Linux guest and run by Linux, so macOS code signing and quarantine are irrelevant to
it. It carries a quarantine attribute after a download like everything else, and that attribute is
inert.

**A quarantined Mach-O helper is SIGKILLed, silently.** Not prompted, not refused with a message —
exit 137 and nothing on stderr:

```
$ xattr -w com.apple.quarantine '0081;…' ./crf-vmhost && ./crf-vmhost --help
$ echo $?
137
```

**But the gate is the BUNDLE's own quarantine attribute, not each file's.** Measured on clean copies
taken from a quarantined `.dmg`, with the exec order varied to rule out an assessment cache:

| Bundle state | nested `crf-vmhost` |
|---|---|
| quarantined, unapproved | killed (137) |
| bundle's own attribute deleted (what Open Anyway does) | **runs** |
| bundle's attribute kept, `USER_APPROVED` bit (0x0040) set | **runs** |
| `xattr -dr` over the whole bundle | **runs** |

In the middle two cases every helper still carries its own quarantine attribute and runs anyway. So
**one approval of circuitRF covers all of them** — there is no second dialog, and notarising removes
even the first.

**The one case approval does NOT cover: a vendor kit's own native model library.** It is not inside
our bundle, so nothing about signing circuitRF reaches it. If the user downloaded the kit, its
`.osdi` is quarantined and `dlopen` is refused outright:

```
dlopen(…/model.osdi): code signature not valid for use in process:
                      library load disallowed by system policy
```

Two things worth knowing about that refusal:

- **`com.apple.security.cs.disable-library-validation` does not help.** That entitlement relaxes the
  *Team ID* check; this is the quarantine policy, which is separate. Demonstrated with a test binary
  carrying neither the hardened runtime nor library validation — still refused.
- **Both workers print the full `dlerror`**, so the reason does reach stderr rather than becoming a
  bare "model would not load". The remedy is `xattr -dr com.apple.quarantine <kit dir>`, or a kit the
  vendor notarised.

---

## Quarantine and the artwork generators; and the cache that makes this trap easy to mis-measure (2026-08-22)

**Do the Python PCell/artwork generators need the same handling?** Partly, and the split is sharp:

| What a kit ships | Quarantined, on macOS |
|---|---|
| a `.py` generator script | **runs fine** — a script is DATA the interpreter reads; macOS never assesses it |
| a compiled Python extension the script imports | **blocked** — that import is a `dlopen`, and it hits the same wall a compiled device model does |

So `WorkerOutputDiagnosis` is wired into `PCellWorkerProvider.Failed` as well. dyld's refusal arrives
verbatim inside the Python traceback, so the same phrase match works with nothing new to teach it.

**THE CACHING TRAP, which is why this was nearly recorded backwards.** A first measurement appeared
to show that a properly signed loader (python.org's `python3`, Developer ID, notarised) could load a
quarantined library while an ad-hoc one could not — a tidy result, and wrong. The policy decision is
**cached per file**:

```
fresh library, CLEAN, first load      -> allowed
same file, quarantine set afterwards  -> STILL allowed      <- the cache, not a rule about loaders
fresh library, quarantined before use -> BLOCKED
same file, Apple-signed python3       -> BLOCKED
```

The first experiment had loaded the library clean before quarantining it, so it was reading a cached
allow. Re-run with a library quarantined *before its first load*, everything is blocked — ad-hoc
loader, hardened-runtime loader, `disable-library-validation` loader and Apple's own `python3` alike.

**Two lessons worth keeping.** The block is a property of the LIBRARY, not of who loads it: no amount
of signing or notarising circuitRF will make a downloaded kit load, which is exactly why the message
tells the user to clear the kit's attribute rather than implying a better-signed build would help.
And any test of this must use a file that has never been loaded — `cp` on macOS preserves extended
attributes, so "copy a clean one" does not give you a clean one either.

---

## Signing with a paid Apple account: the certificate a paid account does NOT give you (2026-08-22)

`build-macos.sh` now signs if the machine can and builds unsigned if it cannot, resolving the identity
itself instead of requiring one to be typed. The interesting part is what it refuses.

**A paid membership issues "Apple Development" certificates automatically. They are not the ones.**
They appear in the same `security find-identity -v -p codesigning` list as the certificate you need,
and signing a release with one is **worse than ad-hoc**: the bundle looks signed, Gatekeeper still
refuses it, and the notary service rejects it outright. Only a **`Developer ID Application`**
certificate distributes, and it has to be created deliberately (Xcode ▸ Settings ▸ Accounts ▸ Manage
Certificates ▸ + ▸ Developer ID Application). The resolver greps for that exact prefix and treats
anything else as no certificate at all — then says so, naming the trap, because "you have a paid
account and two certificates and it still built unsigned" is otherwise a baffling result.

Resolution order, all of it non-fatal: `CRF_SIGN=never` → ad-hoc; `CRF_SIGN_IDENTITY` → verbatim;
otherwise one Developer ID certificate is used automatically, several are offered as a numbered
choice when the shell is interactive, and **several with no TTY refuses to guess** — the wrong pick
is a release signed by the wrong entity, which is not a thing to decide by sort order.

Notary credentials are handled the same way: the profile (`circuitrf-notary` by default) is looked
for in the keychain, and if it is missing an interactive run offers to create it by handing off to
`xcrun notarytool store-credentials`, which does its own secure prompting. **This script never reads,
holds or echoes a password**, and none of it reaches shell history. The credential is an
APP-SPECIFIC password from appleid.apple.com, never the account password.

---

## notarytool's 401, and the Team ID that is not the Team ID (2026-08-22)

**Reported:** `Error: HTTP status code: 401. Invalid credentials. Username or password is incorrect.
Use the app-specific password generated at appleid.apple.com.` — with the operator unsure what the
"Developer Apple ID" was and confident the Team ID was the easy part.

**The Team ID was the least safe of the three.** `security find-identity -v -p codesigning` shows

```
Apple Development: someone@example.com (5K57RC984E)
```

and the bracketed value is **not** a Team ID on an *Apple Development* certificate — it is a
per-certificate identifier. The Team ID is the certificate's **`OU`** field, which is a different
string entirely:

```
/UID=PW66EES55M/CN=Apple Development: someone@example.com (5K57RC984E)/OU=74Y39278RS/O=Someone/C=US
                                                          ^^^^^^^^^^ not this        ^^^^^^^^^^ this
```

On a **Developer ID Application** certificate the two ARE the same string, which is precisely why
this is easy to get wrong and hard to doubt: every example anyone has seen agrees with the wrong rule.

**All three values are now read off the machine and printed** at the point they are asked for
(`crf_apple_team_hints` / `crf_apple_id_hints` in `build-macos.sh`), filtered to unexpired certificates
— an expired one names a team the account may no longer be in, so suggesting it would be worse than
suggesting nothing. On this machine that resolves to two real teams (an individual and an LLC), which
is itself worth seeing: with two teams, "the Team ID" is not even a single answer.

**The 401 itself is almost always the password's KIND, not its content.** It must be an APP-SPECIFIC
password from appleid.apple.com (Sign-In and Security), available only once the account has
two-factor authentication; the Apple ID account password returns this 401 forever and the message
never says so. The failure path now names that first, then the two runner-up causes (an
app-specific password made on a *different* Apple ID; a mistyped or revoked one), and gives the
standalone `store-credentials` command so credentials can be iterated on without paying for a build
each time.

---

## An installed app rendered no PDK artwork: two independent defects (2026-08-22)

**Symptom.** A signed, notarized, downloaded and installed `/Applications/circuitRF.app`: create a
workspace, add a PDK (IHP `ihp-sg13g2`), and every one of the kit's 34 layout cells draws as a
placeholder. The kit itself imported perfectly — 110 placeable parts, 110 symbols, "34 parametric
layout cell(s)", technology read, 4 compiled models found. Only the artwork was missing. The same
workspace under `dotnet run` is fine, which is the tell that this is a packaging-shaped bug and not a
kit-shaped one.

Two separate causes, either of which alone is fatal to generated artwork.

### 1. circuitRF's own Python package was never shipped

The Messages panel carried the whole answer:

```
The PCell generator '…/kit_entry.py': The PCell generator closed its output before sending a reply.
--- generator output ---
  File "…/kit_entry.py", line 7, in <module>
    import circuitrf_pcell as crf
ModuleNotFoundError: No module named 'circuitrf_pcell'
```

`PCellPythonPackage.Locate()` looks for the package **beside the executable** and, failing that,
walks up for a `tools/pcell-python` source tree. Nothing ever copied it into the build output, so
**only the second branch had ever run** — and it always succeeds in a development tree and can never
succeed in an installed app. `find /Applications/circuitRF.app -iname '*pcell*'` returned one thing:
a documentation page.

This is the same class of bug as `CrfPublishHelperPrograms` in `src/Ui/CircuitRF.Ui.csproj`, whose
own comment already describes it ("a kit that evaluates fine under `dotnet run` and refuses on an
installed copy"), and it is fixed the same way: an item group that copies
`tools/pcell-python/**/*.py` to `pcell-python/` in the output and the publish tree.

Two details in that item are load-bearing:

- **The glob is rooted at `pcell-python/`, not at each package.** `%(RecursiveDir)` begins *after*
  the `**`, so a per-package `Include` flattens `circuitrf_pcell/__init__.py` to `__init__.py` — a
  directory of loose modules, which is not an importable package and would fail identically.
- **`*.py` only**, which is also what leaves `__pycache__` behind.

**No packaging script needed changing, and this was checked rather than assumed** — all three
packagers take the whole publish tree: `bundleForMacOS.sh` does `cp -R "${PUBLISH_DIR}/."`,
`build-linux.sh` hands fpm `"${PUBLISH}/=/opt/circuitrf/"`, and `build-windows.ps1`'s `Add-Directory`
harvester recurses subdirectories generically into `Files.wxs`.

The gate is `PCellVendorBridgeTests.ThePythonPackageIsShippedBesideTheExecutable_NotFoundBySourceTreeWalkUp`,
which asserts `PCellPythonPackage.RootDirectory` **equals** `AppContext.BaseDirectory/pcell-python`.
The pre-existing test beside it (`CircuitRfFindsItsOwnPythonPackage`) passes under either branch,
which is exactly how this shipped.

### 2. A bundled macOS app resolves `python3` to Apple's frozen 3.9 stub

Fixing (1) alone would have moved the failure, not removed it. `PythonInterpreterDiscovery` tries
PATH first, documented as "it is what the user's own shell would run". **In an application launched
from the Finder that premise is false**: the process inherits `/usr/bin:/bin:/usr/sbin:/sbin` and
nothing of the login shell, so `python3` means `/usr/bin/python3` — Apple's Command Line Tools stub,
frozen at 3.9.6 — and never the 3.13 the same machine has in `/usr/local/bin`. The log recorded the
choice plainly: `Using Python 3.9.6 for generated artwork (found on PATH: python3)`.

3.9 clears the discovery floor (which is what circuitRF's *own* package needs) and then cannot
**parse** a kit that uses anything newer. Measured on sg13g2: its cells use `match`, so under 3.9.6
registration returns `Could not import 'sg13g2_pycell_lib.ihp': invalid syntax (res_base_code.py,
line 61)` and **zero** generators; under 3.13.1, **34** generators and one unrelated vendor-side
problem (`inductors` has no `model` attribute).

That message is also precisely the failure mode `MinimumMinor`'s own comment says the version floor
exists to prevent — "refused by version rather than allowed to fail later on syntax, which reads as a
broken kit". The floor was doing its job; the candidate ORDER was not.

**Fix: the stub is demoted to last resort, and only when it is an IMPLICIT choice.**
`IsImplicitlyAppleCommandLineToolsPython` is true only for a *bare name* that PATH resolves to
`/usr/bin/python3`, so:

- a kit manifest's `interpreter`, or a `.cws` recording the absolute path, is a deliberate statement
  and is honoured;
- a virtual environment is untouched — its `python3` is in the environment's own `bin`;
- on a machine that has nothing else, `/usr/bin/python3` is still reached, as the last candidate.

**The recorded choice is demoted by the same rule**, and that half matters as much as the candidate
list: the `.cws` here already said `"PythonInterpreter": "python3"`, written by a session with a full
PATH. Replaying a *name* is only sound while the name means the same thing, so a bare record that
would now land on the stub is re-derived. Without this the workspace stays broken after the app is
fixed.

PATH is threaded through `Find`/`Candidates` as an optional `pathVariable` rather than read only from
the environment — the Finder case is then testable without mutating the process environment out from
under a parallel test run.

### 3. A `SyntaxError` from a kit now names the interpreter that parsed it

`cni/bridge.py`'s `_interpreter_note` appends the running version and `sys.executable` to a
`SyntaxError` only. "invalid syntax (res_base_code.py, line 61)" reads as a broken kit and sends the
reader to the vendor; the same line ending "parsed by Python 3.9.6
(/Library/Developer/CommandLineTools/usr/bin/python3)" names the actual problem. Stated as a fact
about which interpreter ran, not as a diagnosis — a genuine syntax error in a kit is still possible,
and the version is the piece the reader cannot otherwise see.

**Still true, and not a bug:** a machine whose only Python is Apple's 3.9 stub cannot generate this
kit's artwork. circuitRF bundles no interpreter and installs no packages. What changed is that the
message now says so.


## The Windows harvest must run with `-Force`, or dotfiles do not install (2026-09-15)

`build-windows.ps1`'s `Add-Directory` walks the publish tree into `Files.wxs`. Both of its
`Get-ChildItem` calls now pass `-Force`.

A workspace's manifest is a dotfile named literally `.cws`, and so is the `.ccell` beside every
cell. Windows does not infer the HIDDEN ATTRIBUTE from a leading dot, so in the ordinary case those
files harvest fine — but anything that has ever touched them with a tool that does set it (some git
shells, an extracted archive, a synced folder) leaves the attribute on, and `Get-ChildItem` without
`-Force` then skips them in silence. The installer would ship every example workspace's cells and
none of its manifests, and Tools ▸ Examples would be empty on the installed copy only, with nothing
anywhere saying why.

That is the same shape as `tools/pcell-python` shipping without its package: correct under
`dotnet run`, absent from every packaged build, and the symptom an entire install later. Held by
`PackagingScriptTests.EveryPackagerCarriesTheExampleWorkspaces`, which also pins the other two
platforms — macOS copies `${PUBLISH_DIR}/.` wholesale into `Contents/MacOS`, and the Debian package
maps `${PUBLISH}/` to `/opt/circuitrf/` — so all three carry the examples without listing them.

Checked rather than assumed: `dotnet publish -r osx-arm64` puts 62 example files in the publish
tree, and the harvester's generated ids are counters (`dir3`, `cmp17`), not derived from the folder
name, so the spaces in "Harmonic Balance" and "Patch Antenna" are not a WiX identifier problem.

---

## "bundle format unrecognized": a DIRECTORY NAME with a dot in it, under `Contents/MacOS` (2026-09-16)

**Symptom, as reported:** `packaging/macos/build-macos.sh` got as far as signing and stopped.

```
./bin/Release/net10.0/osx-arm64/circuitRF.app: replacing existing signature
./bin/Release/net10.0/osx-arm64/circuitRF.app: bundle format unrecognized, invalid, or unsuitable
In subcomponent: .../circuitRF.app/Contents/MacOS/examples/PDK PCells/.generated-cells
❌ Code signing failed.
```

**The directory's CONTENTS are irrelevant. Its NAME is the whole of it.** `codesign` reads every
directory under `Contents/MacOS` as code, and a dot in a directory's name makes it read that
directory as a nested bundle; it then looks for an `Info.plist`, does not find one, and rejects the
entire `.app`. The message names the offending path and neither the rule nor the remedy, which is
why the first three guesses are all about what is inside.

Each half was measured separately against a throwaway `.app`, because each one rules out a different
plausible theory:

| shape                                                 | signs? |
|-------------------------------------------------------|--------|
| `Contents/MacOS/examples/.generated-cells/…` (`--deep`) | no     |
| the same, with **no** `--deep`                         | no     |
| an **empty** directory called `.foo`                    | no     |
| `plain.dir`, `a.b`, `.hidden-thing`                     | no     |
| a directory called `results`                            | yes    |
| the identical tree under `Contents/**Resources**`       | yes    |

So: not `--deep` (the rule is the LOCATION, not the flag — dropping `--deep` fails the same way and
additionally breaks the seal); not the `.ccell`/`.clay` files inside; not the leading dot
specifically (any dot in a directory name does it); and not a general prohibition on dotfiles —
`.cws`, `.ccell`, `.gitignore` and every other dot **file** the example workspaces carry sign
without comment. Only directories are read as bundles, and only in the code area.

**What put a dotted directory there.** `src/Ui/CircuitRF.Ui.csproj` copies `examples/**/*.*` into
the app output. `examples/` is a tree the owner OPENS and edits in place, so running circuitRF
leaves machine-local state in it, and the copy took all of it: `.generated-cells/` (the rebuildable
PCell layout cache), `.cwsuser` (one person's dock layout, tab set and 1920×996 screen geometry) and
the `.crf-*` session bookkeeping. Each example's own `.gitignore` already lists exactly these, and
`WorkspaceArchive` already prunes them — this one copy did not. **What shipped therefore depended on
whether the person building had ever opened an example**, which is also why it had never happened
before. The item group now excludes all of them, so a release built on a working machine is the
release built from a clean clone.

**Windows and Linux never fail on this; they SHIP it.** A dotted directory is an ordinary directory
to both. `build-windows.ps1`'s harvester enumerates with `-Force` (see the entry above, which is
there for the opposite reason) and would have written it into `Files.wxs` as a normal `<Directory>`;
`build-linux.sh` tars and `fpm`s whatever is staged. The defect on those two platforms was the
payload, not the build, and the `.csproj` exclusion is the fix for all three at once — which is why
it belongs there and not in a bundle script.

**The refusal in the three `bundleFor*MacOS.sh` scripts stays anyway**, for two reasons that outlive
this particular directory:

- **The macOS publish tree is never cleaned.** `build-linux.sh` does `rm -rf "$PUBLISH"` and
  `build-windows.ps1` does `Remove-Item $publish -Recurse -Force`; the macOS path publishes into
  `src/Ui/bin/Release/net10.0/<rid>/publish` and leaves stale files alone. An exclusion added to the
  `.csproj` today does **not** remove the copy already sitting there from yesterday's build, so the
  refusal's message says so and prints the `rm -rf`.
- **`codesign`'s own message cannot be acted on.** The check runs immediately after the copy, before
  `codesign`, lists every offending path relative to `Contents/MacOS`, and says that the name rather
  than the contents is at fault.

Verified end to end: with the exclusion, `bundleForMacOS.sh` signs (exit 0) and all six examples and
their 18 `.cws`/`.ccell` files are present in the bundle; with a `.generated-cells` planted back in
the publish tree, the script refuses at the new check with exit 1 and never reaches `codesign`.

Held by `PackagingScriptTests.MacBundleScripts_RefuseADottedDirectoryUnderContentsMacOS` (all three
scripts: the scan exists, it exits non-zero, and it runs before `codesign`) and
`ExampleWorkspacesTests.TheItemGroupDoesNotShipMachineLocalState`.

## The Linux AppImage: a third kind in build-linux.sh (brief APPIMG, 2026-10-30)

GitHub issue #29 asked for an AppImage and supplied a working proof-of-concept script; the idea is
that script's. What ships is a third kind in `build-linux.sh` rather than a second script, so the
no-argument form builds all six Linux files (`.deb`, `.tar.gz`, `.AppImage`, each for x64 and arm64)
and the end-of-run count says 6. It adds a kind and replaces nothing: the tarball stays the self-updating
install and the update payload, the `.deb` stays notify-only.

**1. One publish, three layouts.** The AppImage is the same `${PUBLISH}` tree under
`usr/lib/circuitrf/`, chmodded exactly as the tarball is, so nothing is published or built twice and
the tree has already passed CliSmoke. `AppRun` is three lines and `exec`s the program with `"$@"`:
the installed executable is the CLI (AUT-13). The desktop entry is `circuitrf.desktop` with only
`Exec=` rewritten (`Exec=circuitRF %F`, because the image puts nothing on PATH), so the MIME list
and categories cannot drift between kinds; the MIME XML and the 512 px icon go where the `.deb`
puts them, plus the root `circuitrf.png` and `.DirIcon` the format requires.

**2. Pinned tools, both architectures.** `packaging/linux/appimage.env` pins `appimagetool` 1.9.1
(one per BUILD-machine architecture) and the type-2 static runtime 20251108 (one per TARGET), by
release URL and SHA-256. Both projects publish fixed releases beside their moving `continuous`
one, so there was nothing to ask about. The four hashes were read from the GitHub release API and
confirmed by downloading each file and hashing it; both runtimes are `static-pie` ELFs, which is
what makes the image run with no `libfuse2`. The downloads are cached under
`~/.circuitRF-build/appimage/<sha256>/` (`CRF_APPIMAGE_CACHE` overrides), and the hash is checked
on every use, not only after a download; a mismatch is a refusal, never a quiet re-fetch. The host's
tool is run with `--runtime-file` set to the target's runtime and `ARCH` set to the target, which
is what cross-packs one architecture on the other. `APPIMAGE_EXTRACT_AND_RUN=1` means packing needs
no FUSE. The tools are fetched before the first publish, so a missing download costs seconds.
The issue's `-Xbcj x86` filter does not appear: zstd has no BCJ filter, so one setting serves both
architectures.

**AppImage compression: zstd.** Measured once, on a linux-x64 publish tree (290 MB unpacked,
without the geometry kernel or the gdstk worker, which this Mac could not build), with
`mksquashfs -root-owned -noappend`:

| `-comp` | image | pack | full unpack |
|---|---|---|---|
| zstd (default level) | 111.0 MB | 2.4 s | 0.24 s |
| zstd, level 19 | 109.8 MB | 6.4 s | 0.17 s |
| xz | 102.9 MB | 4.2 s | 0.43 s |
| xz, `-Xbcj x86` | 102.4 MB | 8.0 s | 0.43 s |

xz is 7% smaller and takes about 1.8 times as long to decompress. A launch reads the assemblies it
loads through the runtime's on-demand decompression, so that ratio is a start-up cost on every
launch, while the 8 MB is paid once per download. 7% is not "clearly smaller", so the setting is
zstd (`APPIMAGE_COMPRESSION` in `appimage.env`). **Launch time was not measured.** It needs a
Linux machine to run the image, and this shell has none, so it stays an owner check (`--version`,
cold and warm, for both images).

**3. The AppImage file itself is smoke-tested.** After packing, CliSmoke runs against the
`.AppImage` with the same arguments the publish tree got. Checks 1-3 run the image through
`AppRun` with `APPIMAGE_EXTRACT_AND_RUN=1`, which is what proves the argument pass-through. Checks 4
and 5 find the workers relative to the executable and cannot see inside a packed image, so for an
`.AppImage` CliSmoke unpacks it with the runtime's own `--appimage-extract` (again no FUSE) and
looks in `squashfs-root/usr/lib/circuitrf/`. A failing image is deleted and the run exits 1. The
other architecture is smoke-tested only through qemu binfmt; one this machine cannot execute is
already counted as NOT SMOKE-TESTED by the publish-tree check, and that still fails the run unless
`CRF_ALLOW_UNSMOKED=1`.

**The signed manifest covers it with no change.** `tools/ReleaseSigner manifest` writes a
`{name, url, size, sha256}` entry for every file in `dist/` except the manifest and signature
themselves (`Directory.GetFiles(dir)`, no extension filter), so each AppImage gets a SHA-256 under
the release key once `sign-release.sh` runs. Checked in the source; it was not assumed.

Held by `PackagingScriptTests`: `TheAppImageNameTheLinuxScriptBuilds_IsWhatTheUpdaterMatches`,
`TheLinuxScriptsDefaultKinds_IncludeTheAppImage_AndAFullRunIsSix`,
`AppImageTools_ArePinnedByHash_AndNoMovingBuildIsNamed`, `TheAppImageDesktopEntry_IsDerivedFromTheDebs`.

## AppImageUpdate: update information in every AppImage, a .zsync beside it (2026-11-02)

The AppImage project's catalog found the AppImages on this repository's releases and listed them (an automated
discovery commit, pending review), and its maintainers asked for update information plus a published `.zsync`.
`build-linux.sh` now passes appimagetool `-u "gh-releases-zsync|<owner>|<repo>|<tag>|circuitRF-*-linux-<arch>.AppImage.zsync"`
(owner/repository from `APPIMAGE_UPDATE_GITHUB` in `appimage.env`; tag `latest`, or `latest-all` for a prerelease
`VERSION`, because GitHub's `latest` never considers a prerelease) and writes `${OUT}.zsync` itself.

**Three traps in appimagetool 1.9.1, read from its source:**
- **A missing `zsyncmake` is a WARNING, not an error.** The image is packed with update information pointing at a
  `.zsync` nobody wrote. The script refuses up front instead (`CRF_ALLOW_NO_ZSYNC=1` packs with no update information).
- **Given `-u`, it runs `zsyncmake` with no output path**, so its `.zsync` lands in the WORKING directory. The tool
  runs from `$TMPROOT` and that copy is discarded; the shipped one is written after the smoke test with `-o`, from
  the file that ships.
- **Nothing checks the string reached the image.** The script counts it in the image's first 4 MB with `grep -c`.
  Not `grep -q`: it stops at the first match, `head` dies of SIGPIPE, and under `pipefail` a found string reads as
  missing.

The `.zsync` files are ordinary assets: `sign-release.sh` uploads everything in `dist/` and hashes them into the
manifest, and the updater matches the AppImage by exact name, so it ignores them. A release is now 19 files
(`EXPECTED_FILES`). Not run end to end here: the packing runs only on Linux. Gate:
`PackagingScriptTests.TheAppImage_CarriesUpdateInformation_ThatFindsTheNextReleasesZsync`.

---

## `wix build` failed about half the time on a file under `wix-ir\` (2026-11-10)

**Symptom:** a Windows run stopped at `throw 'wix build failed.'` after wix named a path like
`%TEMP%\<random>\WixToolset.UI.wixext_<hash>\wix-ir\bannrbmp.bmp`; re-running the script, with
nothing changed, succeeded. It was reported on the ARM64 VM with nothing else running on the guest
(the host was signing and notarizing the macOS build at the time).

**Why it is not ours to fix in the inputs:** every `wix build` unpacks the UI extension's embedded
bitmaps into a fresh random folder under `%TEMP%` and reads them straight back. The read that fails is
of a file wix itself wrote moments earlier, in a folder no other process knows the name of, so no
input of this script is involved. The most likely holder is an on-access scan of the newly written
file, which is slower when the VM's host is busy; that was not confirmed.

**Fix:** `build-windows.ps1` captures wix's output (under `'Continue'`, per the stderr rule above)
and retries up to three attempts **only** when a failed run's output contains `\wix-ir\`. Every other
failure (WIX0091, a missing published file) is deterministic and still stops on the first attempt.
Checked off Windows against a fake `wix`: the flaky case builds on its second call, a WIX0091 throws
after one, and a clean build runs once.

## Cutting the release from one Mac through UTM (2026-11-29)

`packaging/release-from-mac.sh` runs the three platform scripts unchanged: `build-linux.sh` and
`build-windows.ps1` over SSH in the UTM VMs, `build-macos.sh` on the Mac, then `sign-release.sh`.
Docker plus Wine was ruled out for Windows. WiX stops at bind without Windows' `msi.dll`. The only
maintained WiX-under-Wine image is amd64 and stays on WiX 5.0.2 because of the licence terms of later
versions. Wine under emulation had already failed here. And the SDK embeds the apphost icon only when
publishing on Windows.

Traps found while building it:

- **`utmctl stop` is a power-off by default.** Only `--request` asks the guest to shut down. A guest
  still booting ignores the request, so the script repeats it every 30 s.
- **`utmctl --hide` fails with OSStatus -10004** from a shell, but the command it accompanies still
  runs. The script does not use `--hide`. utmctl also prints `Error from event:` lines on success;
  the script filters them out.
- **`utmctl ip-address` and `exec` need the QEMU guest agent in the guest.** Without it they print
  "The QEMU guest agent is not running". UTM's Shared network leases appear in
  `/var/db/dhcpd_leases` by MAC address, which helped during setup but is not used by the script.
- **`git -c core.autocrlf=true archive` converts text files to CRLF**, as a Git for Windows clone
  would. Every `.cmd` in the repo is stored with LF, and there is no `.gitattributes`.
- **Plain `tar` on Windows can be GNU tar** from Git for Windows' `usr\bin`, which reads `C:\...` as a
  remote host. The script runs `%SystemRoot%\System32\tar.exe` by path.
- **A failing `grep` inside `$(...)` ends a `set -euo pipefail` script** before its own message
  prints. Each such call needs `|| true`.
- **`ThereAreExactlyThreeBuildScripts_OnePerPlatform`** counts `packaging/**/build-*`. The orchestrator
  is named `release-from-mac.sh` so that rule still means one build script per platform.

## The first full run from the Mac stopped silently after the Linux build (2026-11-30)

- **`build-linux.sh` builds all 8 packages, then fails at the end** when an architecture was not smoke-tested — and the
  arm64 Linux VM could not run the x64 build: no qemu binfmt handler and no x64 C library. The VM held every package; the
  Mac's `dist/` got none, because the guest's `dist.tar` is made only after the script succeeds. That is the gate working.
- **What was wrong was the silence.** Under `set -e` the orchestrator ended on the VM's last line with nothing of its own,
  and the exit trap's "VM 'Linux' is stopped" read as the run moving on. A failed leg now prints which script failed and
  that nothing from it was copied (`leg_failed`).
- **`qemu-user-static` does not exist on Ubuntu 26.04**; `qemu-user-binfmt` registers the handler. And the handler alone
  is not enough for a dynamically linked build: the x64 apphost needs `/lib64/ld-linux-x86-64.so.2`, and without it the
  smoke test FAILS (a hard stop before packaging) rather than being skipped. The x64 build needs `libc6`, `libgcc-s1`,
  `libstdc++6`, ICU (`libicu78` on 26.04, loaded at startup), `libfontconfig1` (SkiaSharp) and OpenSSL (`libssl3t64`), all
  `:amd64`; OpenCASCADE ships inside the package. BUILDING.md lists the commands. **OpenSSL was missed at first** because
  the list was read off the binaries' `NEEDED` entries, and .NET `dlopen()`s both ICU and OpenSSL at startup: no `NEEDED`
  names either. Without it the x64 command line aborts ("No usable version of libssl was found", qemu signal 6) and the
  smoke gate stops the run.
- **Then the x64 smoke still failed under qemu**: `reference --json` aborted with "Process terminated. UnhandledException"
  from `System.Runtime.EH.DispatchEx` inside a compiled Regex, qemu signal 6, while `--version` and `serve` passed. Not
  SIMD (`DOTNET_EnableHWIntrinsic=0` still failed), not tiering, not the new exception handling
  (`DOTNET_LegacyExceptionHandling=1` still failed): it is .NET's **W^X double mapping** of code generated at run time,
  which qemu's user-mode emulation does not follow. With `DOTNET_EnableWriteXorExecute=0` every check passed. build-linux.sh
  sets it for the EMULATED check only (`SMOKE_ENV`, other architecture than the host), for the processes that check runs;
  the package is unchanged, and a machine of its own architecture checks it as shipped.
- **And then the x64 AppImage could not be started at all** ("Exec format error", Win32Exception 8, from CliSmoke's
  Process.Start). qemu's binfmt pattern for x86-64 (`magic 7f454c46020101000000000000000000…`, mask `…ffffffffffffffff…`
  over bytes 8-15) requires the ELF header's padding to be zero, and an AppImage writes its own magic there (`41 49 02`,
  "AI" type 2). So the kernel refuses the file before qemu sees it; the publish tree's `circuitRF` (plain ELF) ran fine.
  A machine of the image's own architecture execs it natively and never consults a pattern. The emulated AppImage check
  now starts the SAME file through the handler's own qemu (read off its `interpreter` line) by a two-line wrapper that keeps
  the `.AppImage` name CliSmoke keys extraction on; the runtime, extract-and-run, AppRun and argument pass-through are what
  is tested, as before.
- **The Windows leg ran the VM's disk out** ("There is not enough space on the disk" in CreateAppHost) on a 63 GB disk
  that builds fine by hand. The hand build runs in its own checkout and overwrites its own outputs; the orchestrator built
  a SECOND fresh tree beside it and never removed it, so the VM held two build trees. Now each leg removes the previous
  copy before the new source arrives, deletes `src.tar` once unpacked, removes the whole copy when the leg ends (passed or
  failed; a failed clean is reported, not fatal), and checks free disk first (`CRF_LINUX_MIN_FREE_GB`,
  `CRF_WINDOWS_MIN_FREE_GB`, default 6), stopping with how to make room instead of failing mid-publish. Clearing Windows
  Update's download cache freed far less than its measured size: most of it is hard links into the component store.
- **This Windows VM ignores `utmctl stop --request`** (minutes, every time), so after its leg it stayed up, 8 GB, through
  the macOS build. Once the script has reached Windows over SSH, `stop_vm` also runs `shutdown /s /t 0` there - the same
  clean shutdown; it stopped in about a minute.

## 1.10.1 and 1.10.2 shipped signed but NOT notarised; 1.10.0 was notarised (2026-12-05)

**Symptom:** the published `.dmg`s for 1.10.1 and 1.10.2 had no stapled ticket (`xcrun stapler validate`:
"does not have a ticket stapled to it"; `spctl`: "Unnotarized Developer ID"), so macOS refused them on
first launch. 1.10.0, built two days earlier by the same scripts, was notarised. The macOS leg's log said
"No Keychain password item found for profile: circuitrf-notary", and the build went on.

**Cause.** The profile was stored and correct the whole time; `notarytool history` later listed 1.10.0's
accepted submissions under it. Both bad releases were cut with `release-from-mac.sh` overnight. Its Linux
and Windows legs take about an hour before the macOS leg, far past the 20-minute display sleep, so the
screen locked. The profile lives in the data-protection keychain, which is unreadable while the session
is locked, and notarytool reports that exactly as it reports a profile that does not exist. Run
non-interactively, `build-macos.sh` then built signed images and only WARNED, and the warning sat in a
long log. `caffeinate` was started only in the notarising pass, after the profile had already been read.

**Fix.** Three refusals, each at a point where the cause can still be acted on:
- `build-macos.sh` refuses a signed build it cannot notarise (`CRF_NOTARIZE=never` is the opt-out), and
  names the locked screen as the first thing to check.
- `release-from-mac.sh` runs `CRF_PREFLIGHT=1 build-macos.sh` before the VM legs (it resolves the
  identity and the notary profile, and builds nothing), then holds the display awake with
  `caffeinate -di -w $$` for the whole run.
- `sign-release.sh` uploads no `.dmg` without a stapled ticket (`CRF_ALLOW_UNNOTARISED=1` overrides).

Held by `PackagingScriptTests.AnUnnotarisedDiskImage_IsRefusedAtTheBuildThePreflightAndTheUpload`.
A notarised file is accepted by Gatekeeper online even without its ticket stapled, so `notarytool
submit` on an already-published image also helps; only stapling makes it work offline, and stapling
changes the bytes the update manifest hashes.

## Notarising with the screen locked: an App Store Connect API key (2026-12-05)

The keychain profile lives in the data-protection keychain, which is unreadable while the screen is
locked, so a release had to keep the display awake for its whole ~2.5 h. `build-macos.sh` now prefers
an API key when one is installed (`~/.appstoreconnect/private_keys/AuthKey_<id>.p8`, issuer ID in
`~/.appstoreconnect/issuer_id`, or `CRF_NOTARY_KEY`/`_KEY_ID`/`_ISSUER`). Every notarytool call takes
one argument list, `NOTARY_AUTH`, so the probe, the submissions and the log hint cannot disagree.

- **Signing needs nothing more.** The Developer ID identity is in the login keychain, which the
  screen lock leaves unlocked (it locks on its own timeout or on sleep; this one has neither).
- **A key needs its issuer ID**, which is not in the `.p8`. Without it notarytool answers a plain
  401, the same as a wrong key. An installed key with no issuer is skipped with a warning and the
  profile used, so installing the file alone never breaks a working setup; a key Apple refuses is a
  refusal, never a fallback, because the profile it would fall back to is the thing that fails when
  the screen locks.
- **`release-from-mac.sh` reads the preflight's sentence** ("notarising with the API key …") to
  choose `caffeinate -i` over `-di`. With a key the display may sleep and lock; the machine must
  not, or the VM legs stop.
