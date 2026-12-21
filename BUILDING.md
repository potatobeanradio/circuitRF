# Packaging circuitRF

How to turn a source checkout into the installers users download: **`.msi`** for Windows,
**`.dmg`** for macOS, **`.deb`** for Linux. For plain building and running from source, see
[README ▸ Getting started](README.md#getting-started).

Every script here is run **from the repository root** and writes its installer to `dist/`.

> **Each platform's installer must be built on that platform.** Cross-publishing the binaries works,
> but WiX only runs on Windows, `hdiutil`/`codesign` only on macOS, and the Windows executable only
> gets its embedded icon when the publish itself happens on Windows.
>
> **Architectures are a different matter, and all three platforms cross-build across them.** On
> macOS that includes the native helper programs and the Linux VM image, so one run of
> `build-macos.sh` produces both the Apple Silicon and the Intel disk image from either kind of Mac —
> see *macOS ▸ `.dmg`* below for how, and for what is checked before either one is written.

---

## The version number

**`VERSION` at the repository root is the only place circuitRF's version is written** — one line,
e.g. `1.0.0-beta.2`, `1.0` or `1.0.1`:

```bash
echo "1.0.0" > VERSION       # that is the whole procedure
```

Everything else *reads* it — nothing is generated, so there is no version script to run and no
packaging file to update:

| Reader | What it gets |
|---|---|
| `Directory.Build.props` | `Version` / `InformationalVersion` on every assembly → the in-app **About** box |
| `packaging/version.sh` | the macOS bundle scripts (stamped into the `.app`'s `Info.plist`) and the `.dmg` / `.deb` names |
| `packaging/version.ps1` | the `.msi`'s ProductVersion and file name |

Two derived forms exist because some fields must be purely numeric: `1.0.0-beta.2` becomes **`1.0.0`**
for `AssemblyVersion`, `CFBundleVersion` and the MSI ProductVersion, and **`1.0.0~beta.2`** for the
Debian package (dpkg sorts `~beta` *before* the release, while a plain `-beta` sorts *after* it).

The version strings inside `src/Ui/Assets/macOS/*.plist` are placeholders — the bundle scripts
overwrite them at bundle time. For a one-off build without touching the file, set `CRF_VERSION=1.2.3`
in the environment (macOS/Linux) or pass `-Version 1.2.3` (Windows).

---

## App icons

Icons are generated from the committed brand SVGs in `src/Ui/Assets/artwork/` — the repository
tracks the artwork, never the icon binaries:

```bash
dotnet run --project tools/IconGen           # all three apps; or: -- circuitrf
```

It writes `src/Ui/Assets/circuitRFIcon.icns` (macOS), `…/circuitRFIcon.ico` (Windows) and
`packaging/linux/icons/circuitrf.png` (Linux). **The packaging scripts below run it for you** — you
only need this command directly after changing the artwork.

---

## Helper programs — the one prerequisite beyond the .NET SDK

<a id="helper-programs"></a>

circuitRF ships a few small programs beside its assemblies. It never loads a vendor's compiled
device model itself: it starts a **device worker** that does, in its own process. On macOS that
worker is a Linux binary run inside the small **VM host** circuitRF ships, with its own kernel and
initramfs. All of them are **build products** — nothing binary is committed — built by
`tools/senior-worker/`, `tools/osdi-worker/` and `tools/macos-vmhost/`, which `dotnet build` runs
for you.

**Those build steps only ever warn.** Nobody should be unable to build circuitRF for want of a C
compiler, so a missing toolchain prints a line and the build succeeds. That is right for a build and
wrong for a release, so **the packaging scripts refuse instead** — an installer missing the worker
produces an application that reads a kit, describes it correctly, and refuses at Run naming a
program the user never installed and had no way to install.

So a C compiler must be on PATH when you package. **zig** is the cheapest — one archive, no
installer, no daemon, and it cross-compiles the x86-64 Windows worker from an ARM machine:

```powershell
winget install zig.zig --version 0.15.1     # Windows  (or: scoop install zig)
```

> **Not the latest zig on Windows, and the version is not incidental.** zig **0.16.0**'s
> aarch64-windows build has a memory-safety fault of its own: measured over two runs on a
> Windows-on-ARM machine it crashed **95 times in ~200 invocations**, at one code offset inside
> `zig.exe`, with four different exception codes — access violation, stack overflow, heap corruption
> and a `/GS` stack-cookie failure. **0.15.1 on the same machine, same tests: 0 crashes out of 102.**
> A plain `winget install zig.zig` fetches the latest and walks straight into it. The packaging
> scripts survive a bad zig by retrying, so a release is still produced either way — but it is slow
> and it looks broken. See `packaging/RESOLVED.md` for the full measurement, and
> `packaging\windows\stub\diagnose-zig.ps1` to check a toolchain on any machine.
>
> Other hosts are unaffected as far as has been measured; the same 0.16.0 is clean on macOS/arm64.
```bash
brew install zig                            # macOS
sudo snap install zig --classic --beta      # Linux    (or your package manager, or ziglang.org/download)
```

Then `dotnet build` picks it up by itself. To build the helpers without a full build:

```bash
tools/senior-worker/ensure-built.sh                       # macOS / Linux
tools/osdi-worker/build.sh                                # macOS / Linux, this machine
tools/osdi-worker/build.sh --os linux --arch arm64        # ...or any target, given zig
tools/macos-vmhost/ensure-built.sh --with-image           # macOS only — the ~330 MB, once
tools/macos-vmhost/ensure-built.sh --with-image --arch x86_64   # ...and the other architecture
```
```powershell
tools\senior-worker\ensure-built.cmd                      # Windows
tools\osdi-worker\build.cmd                               # Windows, both architectures
```

zig is not the only route:

| Platform | Alternatives to zig | Also needed |
|---|---|---|
| Windows | x86-64 MSYS2/MinGW `gcc`, or Docker/Podman plus a `bash` | for the OSDI worker, zig only — see the second note below |
| macOS | Docker/Podman | Xcode command line tools, and a network for the VM image |
| Linux | host `gcc` (x86-64), or Docker/Podman | for the OSDI worker on the architecture you are NOT on, zig — see the third note below |

Some things worth knowing before they surprise you:

- **The Windows *device* worker is built for x86-64 even on an ARM machine, deliberately.** It
  exists to load vendor model libraries, those ship as x64, and a process holds exactly one
  instruction set — Windows runs the pair under its own translation. A native ARM worker would start
  and then fail to load a single model, so a `gcc` that builds for arm64 is refused rather than used.
- **The Windows *OSDI* worker is built for BOTH, and that is the same rule reaching a different
  answer.** It loads a model the user compiled themselves, so its architecture must match *that
  file's* — and an arm64 Windows machine routinely runs a translated x64 Verilog-A compiler, whose
  output is x64. Neither architecture can be assumed, so `osdi-worker-x64.exe` and
  `osdi-worker-arm64.exe` both ship in every Windows package and circuitRF reads the model's own PE
  header to pick. **This is why zig is named on its own for Windows below:** a single-target compiler
  builds only the architecture it runs on, which is half of what ships.
- **There is no 64-bit ARM Linux build of the *device* worker** — the same x86-64-always rule as the
  first note, for the same reason. `build-linux.sh arm64` says so and packages without it; everything
  else in that package is unaffected.
- **The *OSDI* worker, by the same split, ships for BOTH Linux architectures** — it hosts the user’s
  own build output, so it must match the package. `tools/osdi-worker/build.sh` cross-compiles either
  one with `zig cc -target`, and takes `--os` as well as `--arch` because it is the one helper that
  ships on all three platforms: naming an architecture alone leaves a Mach-O and an ELF
  indistinguishable. Both flags come from the RID, so `dotnet publish -r linux-arm64` is enough.
  Without zig, a machine can only build for itself, and `build-linux.sh` refuses to package the
  other architecture rather than shipping this machine’s binary under the name the package expects.
- **The macOS VM image is per-architecture and costs ~330 MB the first time for each.** Packaging
  both disk images therefore downloads both guest images once — Alpine aarch64 and Alpine x86-64 —
  plus a small x86-64 glibc runtime that **both** need: the guest userland is Alpine, which is musl,
  while the worker and every vendor model library it loads are glibc-linked and name
  `/lib64/ld-linux-x86-64.so.2` as their ELF interpreter. All of it is pinned by exact version and
  SHA-256 in `tools/macos-vmimage/sources.lock`, and cached in `tools/macos-vmimage/.work/`
  afterwards.

To package deliberately without them, set `CRF_ALLOW_NO_DEVICE_WORKER=1`.

<a id="geometry-kernel"></a>

### The geometry kernel — OpenCASCADE, built once per machine and architecture

Booleans, fillets, chamfers and STEP import and export run in `tools/geometry-worker`, a small C++
program linked against **Open CASCADE Technology** (LGPL-2.1 with the Open CASCADE Exception — see
`THIRD-PARTY-NOTICES.md`). It ships in every installer as one folder, `geometry-kernel/`, beside the
application. **No OCCT file is ever in this repository**: the recipe in
`tools/geometry-worker/occt/` fetches upstream's archive, checks its SHA-256, and builds it into a
per-user cache outside the working tree:

```bash
tools/geometry-worker/build.sh                   # macOS / Linux, this machine's architecture
tools/geometry-worker/build.sh --rid osx-x64     # macOS builds either architecture
```
```powershell
tools\geometry-worker\build.cmd                  # Windows (--rid win-arm64 / win-x86 for the others)
```

It needs CMake and a C++ compiler (Xcode's command line tools; `build-essential`; on Windows,
llvm-mingw and Ninja — no Visual Studio, and `build-windows.ps1` offers to install them with winget), about **5 minutes per architecture** the first time on a 10-core
machine (brief 61 measured 4 m 54 s on an M4), and ~1.5 GB of build tree you may delete afterwards.
The cache is `~/.circuitRF-build/occt/<version>/<rid>/` (`%LOCALAPPDATA%\circuitRF-build\...` on
Windows; `CRF_OCCT_CACHE` moves it; no space in the path).

- **`dotnet build` never builds OCCT.** It compiles the worker against the cache (seconds) and copies
  it into `bin/`; with an empty cache it prints one warning and succeeds, and circuitRF runs with the
  kernel reported absent. It never downloads anything. Skip it with `-p:CrfSkipGeometryWorker=true`.
- **The packaging scripts build it** for every architecture they ship, with `--strict`, and **fail at
  the end** when an architecture listed in `recipe.env`'s `KERNEL_RIDS` came out without it. Set
  `CRF_ALLOW_NO_KERNEL=1` to package without it knowingly (nothing is fetched then).
- **Windows x86 does not ship it** until brief 61's Q13 is answered; `build-windows.ps1` prints the
  sentence for that installer's release notes.
- **On Linux, packaging builds it in a container** (`packaging/linux/baseline/`, Ubuntu 22.04), so it
  starts on every distribution from glibc 2.35 up rather than only on the packaging machine's; see the
  Linux section below. Its cache is then `~/.circuitRF-build/baseline/<image>/`.
- **The other Linux architecture** is cross-built with the distribution's cross g++
  (`crossbuild-essential-amd64` on an arm64 machine, `-arm64` on an x64 one), which `build-linux.sh`
  offers to install with `apt-get` along with anything else the kernel needs. `CRF_OCCT_TOOLCHAIN_FILE`
  names a CMake toolchain file of your own instead.
- **It is built once per architecture per machine.** Every later run finds OCCT in the cache and skips
  it; the worker recompiles only when it is stale, in seconds.

`tools/geometry-worker/README.md` has the protocol, the recipe and the licence position.

<a id="gdstk-worker"></a>

### The gdstk worker — OASIS, and a second GDSII route

OASIS import and export, and the **GDSII (gdstk)** import and export beside circuitRF's own GDSII, run in
`tools/gdstk-worker`: one small C++ program with **gdstk**, **Qhull** and **zlib** linked into it
statically (all permissively licensed — see `THIRD-PARTY-NOTICES.md`). It ships in every installer as one
file, `gdstk-kernel/gdstk-worker[.exe]`, beside the application. **No source of theirs is in this
repository**: `tools/gdstk-worker/recipe.env` names each archive and its SHA-256, and `build.sh` fetches,
checks and builds them into a per-user cache:

```bash
tools/gdstk-worker/build.sh                      # macOS / Linux, this machine's architecture
tools/gdstk-worker/build.sh --rid osx-x64        # macOS builds either architecture
```
```powershell
tools\gdstk-worker\build.cmd                     # Windows (--rid win-arm64 / win-x86 for the others)
```

It needs what the geometry kernel needs (CMake and a C++ compiler; on Windows llvm-mingw, CMake and
Ninja) and takes **well under a minute** per architecture. The cache is `~/.circuitRF-build/gdstk/<version>/<rid>/`
(`%LOCALAPPDATA%\circuitRF-build\gdstk\...` on Windows; `CRF_GDSTK_CACHE` moves it; no space in the path).

- **`dotnet build` never fetches anything for it.** It compiles the worker against the cache (seconds) and
  copies it into `bin/`; with an empty cache it prints one warning and succeeds, and circuitRF runs with the
  (gdstk) commands disabled. Skip it with `-p:CrfSkipGdstkWorker=true`.
- **The packaging scripts build it** for every architecture they ship, with `--strict`, and **fail at the
  end** when an architecture listed in its `recipe.env`'s `KERNEL_RIDS` came out without it. Set
  `CRF_ALLOW_NO_GDSTK=1` to package without it knowingly.

`tools/gdstk-worker/README.md` has the protocol and the recipe.

## The command line is run out of every build

The installed `circuitRF` executable is also the command line (`circuitrf check .`,
`circuitrf serve --root <dir>`), and **every packaging script runs it out of the tree it is about to
package** — `tools/CliSmoke`, built once per run. It checks that `--version` prints the `VERSION`
file, that `reference --json` parses, and that `serve` answers `initialize` and `tools/list` with every
tool in the catalogue and exits when stdin closes. A failure stops the build; 1.0.0-beta.1 through
beta.32 shipped with no command line at all because nothing ever did this.

It can only run a build the machine can EXECUTE, and an architecture it could not run fails the run at
the end as **NOT SMOKE-TESTED**:

- **macOS:** the Intel image needs Rosetta on Apple Silicon — `softwareupdate --install-rosetta`.
- **Linux:** the other architecture needs qemu's binfmt handler AND that architecture's own C
  libraries, since the build is dynamically linked. On an arm64 Ubuntu machine checking the x64 build:

  ```bash
  sudo apt install qemu-user-binfmt          # qemu-user-static on releases before 26.04
  sudo dpkg --add-architecture amd64
  sudo apt update
  sudo apt install libc6:amd64 libgcc-s1:amd64 libstdc++6:amd64 libicu78:amd64 libfontconfig1:amd64 libssl3t64:amd64
  ```

  (`libicu78` is 26.04's ICU; take the `libicuNN` your release lists. `libssl3t64` is `libssl3` before
  24.04. ICU and OpenSSL are loaded at startup, not linked, so no binary's `NEEDED` list names them; without
  OpenSSL the x64 command line aborts with "No usable version of libssl was found". On an x64 machine checking
  arm64, the same with `arm64` in place of `amd64`.) The binfmt handler alone is not enough: the x64
  program then fails for want of `/lib64/ld-linux-x86-64.so.2`, and that is a smoke FAILURE, which
  stops the run, not a skip.
- **Windows:** an x64 machine cannot run arm64 at all; Windows on ARM runs all three.

Set `CRF_ALLOW_UNSMOKED=1` to accept an unchecked architecture knowingly. On Windows the check goes
through the per-user launcher stub, which is the route an MCP client's pipes take; `circuitRF.com`,
the console twin a typed `circuitrf` reaches, cannot be checked through a pipe — run
`circuitrf --version` from a real cmd and PowerShell once per release (the matrix below).

---

## Windows — `.msi`, `-user.msi` and the update `.zip` (x64, arm64, x86)

**One-time setup**, in PowerShell:

```powershell
dotnet tool install --global wix
```

That is the whole WiX setup (see *Helper programs* above for the C toolchain). **Do not add the `WixToolset.UI.wixext` extension by hand** — the build
script installs it, pinned to the `wix` actually on your PATH. The WiX extension cache is keyed by
wix version, so an extension added once and a `dotnet tool update --global wix` later stop seeing
each other, and the symptom is

```
wix.exe : error WIX0144: The extension 'WixToolset.UI.wixext' could not be found.
```

which reads like a missing install and is really a version mismatch.

**Build** (run each line for the architecture you want):

```powershell
.\packaging\windows\build-windows.ps1        # everything Windows ships: 9 files
```

That is all three architectures in both install scopes, plus the `.zip` the updater fetches. Narrow
it only when you mean to:

```powershell
.\packaging\windows\build-windows.ps1 -Arch x64
.\packaging\windows\build-windows.ps1 -Scope perUser
.\packaging\windows\build-windows.ps1 -Arch arm64 -Scope perMachine
```

The installer offers a license page, a changeable install directory, a Start Menu entry and an
optional desktop shortcut, and registers every type circuitRF opens — the workspace (`.crfw` /
`.cws`), the documents (`.csch`, `.clay`, `.csym`, `.cdd`, `.ctech`, `.cem`), and `.charm` /
`.wBond` — so double-clicking one opens circuitRF. The same set is declared on macOS in
`src/Ui/Assets/macOS/Info.plist` and on Linux in `packaging/linux/circuitrf-mime.xml`; the three must
agree, and `tests/Ui.Tests/WBondStandaloneTests.cs` fails the build if they do not, or if a type is
registered that `App.OpenFiles` has no case for. The installed program is **`circuitRF.exe`** — see
*The executable name* below.

> **PowerShell:** either `powershell.exe` (5.1, the Windows default) or `pwsh` (7.x) works, from the
> repository root. If you edit a script under `packaging/`, keep it **pure ASCII** — the reason is in
> the header of `build-windows.ps1`, and `tests/Ui.Tests/PackagingScriptTests.cs` enforces it.

The MSI is unsigned, so SmartScreen warns on first run. To sign it you need a code-signing
certificate:

```powershell
signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 dist\circuitRF-1.0.0-beta.2-x64.msi
```

---

## macOS — `.dmg` (Apple Silicon and Intel)

No setup beyond the .NET SDK and the toolchain in *Helper programs* above — everything else ships
with macOS.

```bash
./packaging/macos/build-macos.sh                # BOTH: dist/circuitRF-1.0.0-beta.2-{arm64,x64}.dmg
./packaging/macos/build-macos.sh circuitrf arm64   # Apple Silicon only
./packaging/macos/build-macos.sh circuitrf x64     # Intel only
```

**Both architectures build from whichever Mac you are on**, and the default with no architecture
argument is both — a release needs the pair, and the failure mode of a one-at-a-time default is
silent: you ship whichever architecture you were sitting at and the other one simply does not exist.
Name one explicitly when you are iterating and do not want to pay for the other.

This is the one place macOS is *easier* than the rule at the top of this file suggests. Every piece
of the bundle cross-builds:

| Piece | How |
|---|---|
| the .NET application | `dotnet publish -r osx-arm64` / `-r osx-x64`, either way round |
| `crf-vmhost` | `swift build --arch` — Apple's toolchain targets both slices, and Virtualization.framework is in the SDK for both |
| `osdi-worker` | `cc -arch` |
| the Linux VM image | pure download-and-repack (`curl`, `tar`, `cpio`, `gzip`, `python3`) — no compiler produces either guest kernel |
| `senior_worker` | one file for both: it is an **x86-64 Linux** binary either way, because that is what vendor model libraries are |

The helper programs follow the RID rather than the machine, because `src/Ui/CircuitRF.Ui.csproj`
derives `--arch` from `$(RuntimeIdentifier)` and hands it to each helper's build script — so
`dotnet publish -r osx-x64` on an Apple Silicon machine gets x86-64 helpers on its own, with nothing
to remember. They land under `tools/macos-vmhost/build/<arch>/` and `tools/osdi-worker/build/<arch>/`.

**Nothing is trusted to have done that correctly.** Before writing each disk image the script reads
the architecture back out of the built bundle: `lipo -archs` for the Mach-O programs, and the kernel
image's own magic (`ARM\x64` at offset 56, `HdrS` at 0x202) for the Linux guest kernel, which `lipo`
knows nothing about. A helper that quietly fell back to the host, or a stale `tools/*/build`
directory, is caught rather than shipped — the failure it prevents is an application that launches,
reads a kit, describes it correctly and then cannot evaluate a single compiled device model.

Both architectures need macOS 13 (Ventura) or later, which is what .NET 10 requires; that rules out
Intel Macs older than roughly 2017.

Each disk image contains `circuitRF.app` and a drop link to `/Applications`.

### Gatekeeper: what users see, and how to stop them seeing it

**By default the build is ad-hoc signed, and Gatekeeper refuses an ad-hoc signed app** — there is no
identity behind the signature for it to trust, so `spctl --assess` rejects it however well the bundle
is formed. **Since macOS 15 (Sequoia) the old Control-click ▸ Open bypass is gone**: the user gets a
blocked launch, then has to go to **System Settings ▸ Privacy & Security** and press **Open Anyway**.

No entitlement, `Info.plist` key or `codesign` flag changes this. In particular
`LSFileQuarantineEnabled` does not — it governs files the app *creates*, not the app itself.

Locally, clearing the quarantine attribute skips the whole thing:

```bash
xattr -dr com.apple.quarantine /Applications/circuitRF.app
```

#### Signing with a paid Apple Developer account

`build-macos.sh` **signs if this machine can and builds unsigned if it cannot** — it never fails for
want of a certificate, and it never signs silently without saying so.

**You need a "Developer ID Application" certificate, and a paid membership does not give you one
automatically.** What it does give you automatically is **"Apple Development"** certificates, which
appear in the very same list and are for running your builds on your own machines. Signing a release
with one is *worse* than ad-hoc: it looks signed, Gatekeeper still refuses it, and the notary service
rejects it outright. The script therefore accepts nothing but a `Developer ID Application` identity
and says so when it finds only the other kind.

Create one, once:

> **Xcode ▸ Settings ▸ Accounts ▸ (your Apple ID) ▸ Manage Certificates ▸ + ▸ Developer ID
> Application** — or at [developer.apple.com/account/resources/certificates](https://developer.apple.com/account/resources/certificates).
> You must be the Account Holder of the team. `security find-identity -v -p codesigning` lists what
> you have.

After that, **just run the build**. It finds the certificate, uses it, and — the first time — offers
to store your notary credentials:

```bash
./packaging/macos/build-macos.sh
```

It asks for your **Apple ID**, your **Team ID**, and an **app-specific password** — created at
[appleid.apple.com](https://appleid.apple.com) ▸ Sign-In and Security ▸ App-Specific Passwords, and
**not** your account password. `xcrun notarytool store-credentials` does that prompting itself and
puts them in the keychain, so this script never reads, holds or echoes a password, and nothing lands
in your shell history. It is a one-time step; later builds notarise without asking.

A signed build that cannot notarise is **refused**, not built with a warning; set `CRF_NOTARIZE=never`
to build one anyway. If the credentials are stored and the build still says *"No Keychain password item
found"*, the screen is locked: the keychain item can't be read until it is unlocked.
`release-from-mac.sh` keeps the display awake for this reason, and `sign-release.sh` will not upload a
`.dmg` with no stapled ticket.

##### The three values, and the two that go wrong

`notarytool` asks for an Apple ID, a Team ID and a password, and returns the same unhelpful 401 —
*"Invalid credentials. Username or password is incorrect"* — for several quite different mistakes.
The build script prints the first two off your own certificates; these are what they mean.

| Value | What it is | How it goes wrong |
|---|---|---|
| **Apple ID** | the email you sign in to the developer account with | a *different* Apple ID from the one that owns the team |
| **Team ID** | ten characters — the certificate's **`OU`** field | reading the value in **brackets** in the identity list instead |
| **Password** | an **app-specific password** | using the Apple ID account password |

**The Team ID trap is worth spelling out.** In `security find-identity -v -p codesigning` you see
something like `Apple Development: you@example.com (5K57RC984E)`. For a **Developer ID** certificate
the bracketed value *is* the Team ID — but for an **Apple Development** certificate it is a
per-certificate identifier and the Team ID is something else entirely. Read the real one out of the
certificate:

```bash
security find-certificate -a -c "Apple D" -p | \
  while openssl x509 -noout -subject 2>/dev/null; do :; done
#   … /CN=Apple Development: you@example.com (5K57RC984E)/OU=74Y39278RS/O=Your Name/…
#                                             ^^^^^^^^^^ not this   ^^^^^^^^^^ this
```

The build script prints them for you, filtered to unexpired certificates, when it offers to store
credentials.

**The password must be app-specific.** Make one at
[appleid.apple.com](https://appleid.apple.com) ▸ Sign-In and Security ▸ App-Specific Passwords — it
looks like `abcd-efgh-ijkl-mnop`, and the option only appears once the account has two-factor
authentication. Your Apple ID password will always return a 401 here, and the message will not tell
you that is why.

**The name Apple asks you for when creating it is a label for you and nothing else** — it is never
sent anywhere and is matched against nothing. Do not confuse it with the keychain profile name
(`circuitrf-notary`), which is unrelated and *is* looked up. Name it after the **tool**, not the
product: one app-specific password notarises everything you sign with that Apple ID, so
`notarytool` ages better than `circuitRF`, which would imply you need a second one for wBond.

> **"…to sign in to an app or service not provided by Apple." Yes, use it anyway.** That sentence on
> appleid.apple.com is consumer-facing and predates `notarytool`; it is not a rule that excludes
> Apple's own tools. `notarytool`'s man page says the opposite in as many words — create one *"by
> following the instructions on 'Using app-specific passwords'"*, and *"any developer that has
> accepted the relevant agreements can use app-specific passwords with the Apple notary Service."*
>
> The reason it is needed has nothing to do with who wrote the app. Your Apple ID has two-factor
> authentication, and `notarytool` is a non-interactive command-line client that cannot show you a
> 2FA prompt. An app-specific password is the credential that stands in for that flow. Your account
> password would have to be paired with a 2FA code that nothing here can ask you for — which is why
> it returns a 401 rather than a challenge.
>
> **The alternative, if the wording still grates:** an **App Store Connect API key**, which is a key
> file rather than a password and is the better choice for CI (it does not break when the account
> password changes, and it is revocable on its own). `store-credentials` takes it instead:
>
> ```bash
> xcrun notarytool store-credentials circuitrf-notary \
>       --key AuthKey_XXXXXXXXXX.p8 --key-id XXXXXXXXXX --issuer <issuer-uuid>
> ```
>
> Create it in App Store Connect ▸ Users and Access ▸ Integrations ▸ Keys. Either credential produces
> the same stored profile, and the build script does not care which you used.

To iterate on credentials without running a build:

```bash
xcrun notarytool store-credentials circuitrf-notary \
      --apple-id you@example.com --team-id 74Y39278RS
```

It prompts for the password, validates against Apple before saving, and only writes the keychain
entry when the three agree. Once it succeeds, builds notarise without asking again.

**With the keychain profile, don't lock the screen while a build is notarising.** notarytool can only
read its stored profile while the Mac is unlocked, and every submission reads it again. The script
keeps the display awake (`caffeinate`) so the screen can't lock on its own, but locking it yourself
stops the next submission with "No Keychain password item found". Unlock the Mac and run the build
again.

**To build with the screen locked, notarise with an App Store Connect API key instead.** A key is a
file, not a keychain item, so a locked screen can't stop it, and signing reads the login keychain,
which stays unlocked while the screen is locked. Set it up once:

1. In App Store Connect, **Users and Access ▸ Integrations ▸ App Store Connect API ▸ Team Keys**,
   generate a key with the **Developer** role and download it (`AuthKey_<KEY ID>.p8`; Apple lets
   you download it only once).
2. Put it where Apple's tools look, readable only by you:

   ```bash
   mkdir -p ~/.appstoreconnect/private_keys
   mv ~/Downloads/AuthKey_*.p8 ~/.appstoreconnect/private_keys/
   chmod 600 ~/.appstoreconnect/private_keys/AuthKey_*.p8
   ```

3. Save the **Issuer ID** shown above the key list (a UUID, not a secret):

   ```bash
   echo <ISSUER ID> > ~/.appstoreconnect/issuer_id
   ```

4. Check it: `CRF_PREFLIGHT=1 packaging/macos/build-macos.sh` should end "notarising with the API key
   AuthKey_….p8".

From then on the build uses the key whenever it is installed, and only keeps the Mac from sleeping,
not the display. A key that is installed but has no issuer ID is skipped with a warning and the
keychain profile is used; a key that Apple refuses stops the build. Setting `CRF_NOTARY_PROFILE`
chooses the profile even when a key is installed.

**Notarising is not optional if you want the prompt gone.** A Developer ID signature *without*
notarisation is still refused on first launch, so a signed-but-unnotarised build reports that plainly
rather than implying the job is done.

Overrides, for CI and for when you want the other behaviour:

| Variable | Effect |
|---|---|
| `CRF_SIGN_IDENTITY="Developer ID Application: NAME (TEAMID)"` | use this identity, ask nothing |
| `CRF_SIGN=never` | ad-hoc build even on a machine that could sign |
| `CRF_NOTARY_PROFILE=<name>` | use this notarytool keychain profile (default `circuitrf-notary`) |
| `CRF_NOTARY_KEY=<path.p8>` | notarise with this API key; `CRF_NOTARY_KEY_ID` (read off an `AuthKey_<id>.p8` name when unset) and `CRF_NOTARY_ISSUER` (default `~/.appstoreconnect/issuer_id`) go with it |
| `CRF_NOTARIZE=never` | sign, but skip notarisation |

Nothing prompts unless the shell is interactive: a scripted run with several certificates installed
and no `CRF_SIGN_IDENTITY` refuses to guess between them and builds unsigned instead.

#### What changes when a real identity is used

- **the hardened runtime** (`--options runtime`) goes on, because notarisation requires it. That in
  turn is why `Assets/macOS/Entitlements.plist` declares `allow-jit`,
  `allow-unsigned-executable-memory`, `disable-library-validation` and
  `allow-dyld-environment-variables` — .NET's JIT does not run without the first two, and the third
  is what lets `osdi-worker` `dlopen()` a vendor kit's compiled model, which nobody signed with your
  certificate. Those keys are inert in an ad-hoc build.
- **a secure timestamp** (`--timestamp`, which needs the network) replaces `--timestamp=none`.
  Notarisation rejects a signature without one.
- **the `.dmg` itself is signed**, then notarised, then **stapled**. The staple is what makes the
  first launch work offline: without it the Mac must reach Apple to check, so a user on a poor
  connection still meets a prompt for an app that is genuinely notarised.

`crf-vmhost` is signed separately either way, with its own `com.apple.security.virtualization`
entitlement — see `packaging/RESOLVED.md` for why that has to happen after the `--deep` pass and be
followed by a re-seal.

#### What signing does NOT fix: a downloaded kit

Approving or notarising circuitRF covers everything inside its bundle — including `crf-vmhost` and
`osdi-worker`, which need no separate approval of their own. It does **not** cover a PDK the user
installed separately. A downloaded kit's compiled model library is quarantined, and `dlopen` refuses
it with no prompt and no System Settings entry, on **every** loader — this is a property of the
library, not of who is loading it. circuitRF recognises that refusal and prints the remedy
(`xattr -dr com.apple.quarantine <kit folder>`); see `tools/osdi-worker/README.md`.

**A `.app` without a disk image** is what the bundle scripts alone produce. They take the RID from
`CRF_RID` — which `build-macos.sh` sets for each pass — and fall back to `uname -m`:

```bash
cd src/Ui && ./bundleForMacOS.sh                       # this machine's architecture
cd src/Ui && CRF_RID=osx-x64 ./bundleForMacOS.sh       # → bin/Release/net10.0/osx-x64/circuitRF.app
```

---

## Linux — `.deb`, `.tar.gz` and `.AppImage` (x64, arm64)

**One-time setup** — [fpm](https://fpm.readthedocs.io) (the `dotnet-deb` tool targets .NET 9 and
does not work here):

```bash
sudo apt-get install ruby-dev build-essential
sudo gem install fpm
```

**And docker or podman** (`sudo apt-get install podman`). The geometry kernel and the gdstk worker are
the only programs in the package compiled on the packaging machine, and a native program needs at least
the glibc it was linked against. So `build-linux.sh` compiles them inside the image in
`packaging/linux/baseline/` (Ubuntu 22.04: glibc 2.35), building that image the first time. Then it reads
every ELF in each publish tree with `readelf` and **refuses to package one that needs a newer glibc,
libstdc++ or C++ ABI than `baseline.env`'s floors**, however it was built. A package made on a newer
distribution without this would run on that distribution and on nothing older (issue 94: 1.9.7's kernel
needed glibc 2.43). With no container engine, on a machine above the floor, the script offers to install
podman. `CRF_ALLOW_NEW_GLIBC=1` packages anyway.

**Build:**

```bash
./packaging/linux/build-linux.sh                # everything Linux ships: 6 packages + 2 .zsync
```

That is both architectures as a `.deb`, a `.tar.gz` **and** an `.AppImage`. Narrow it only when you
mean to. `fpm` is needed only for the `.deb`, so a run without it works if it builds no `.deb`:

```bash
./packaging/linux/build-linux.sh x64             # all three kinds, x64 only
./packaging/linux/build-linux.sh both tarball    # both architectures, tarballs only
./packaging/linux/build-linux.sh both appimage   # both architectures, AppImages only
./packaging/linux/build-linux.sh arm64 deb
```

**The AppImage** is the same publish tree packed into one executable file. Its tools are pinned in
`packaging/linux/appimage.env`: `appimagetool` for the build machine and the type-2 static runtime
for each target, each by a fixed release URL and its SHA-256. The script downloads them once into
`~/.circuitRF-build/appimage/` (or `CRF_APPIMAGE_CACHE`), checks the hash every time it uses them,
and refuses to pack on a mismatch. Adopting newer tools is an edit to that file only. **Building
needs no FUSE**, because the tool runs with `APPIMAGE_EXTRACT_AND_RUN=1`, so a container or CI
runner can pack. The image is cross-packed the same way the rest is (the host's tool, the target's
runtime), and its command line is smoke-tested against the `.AppImage` file itself. It must be packed
on Linux.

**Every AppImage carries update information for AppImageUpdate**, and a `.zsync` file is written
beside each one: `circuitRF-<ver>-linux-<arch>.AppImage.zsync`. Upload both `.zsync` files with the
release (`sign-release.sh` uploads everything in `dist/`, so this happens on its own). The update
information names this repository's GitHub releases (`APPIMAGE_UPDATE_GITHUB` in `appimage.env`),
the `.zsync` of the same architecture, and a tag that follows `VERSION`: `latest` for a stable
version, `latest-all` for a prerelease. It needs **`zsyncmake`** on the build machine
(`sudo apt-get install zsync`). Without it the script refuses before building anything, because an
AppImage whose `.zsync` is missing from the release cannot be updated and nothing says so.
`CRF_ALLOW_NO_ZSYNC=1` packs AppImages with no update information instead.

The package installs to `/opt/circuitrf/`, puts `circuitrf` on `PATH`, and registers the icon, the
application-menu entry and the `.crfw` / `.cws`, `.charm` and `.wBond` file types.

```bash
sudo apt install ./dist/circuitRF-1.0.0-beta.2-x64.deb
sudo apt remove circuitrf
```

Cross-building is fine — an `arm64` package builds on an x64 machine.

**The package declares no dependencies, on purpose.** It used to declare
`Depends: libicu76 | libicu74 | …`, and that is an install failure waiting for the next
distribution — ICU's package name carries its SONAME, so on a machine shipping a newer ICU apt finds
none of the listed names and refuses the package outright ("none of the choices are installable").
The build is self-contained and .NET locates whatever `libicuuc.so.<N>` the system has, so the pin
bought nothing; `postinst` prints a note — without failing — when the system has no ICU at all, and
`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` runs the app without culture data on such a machine.

---

## harmonicaRF and wBond

They are the same assembly with a different entry point (`-p:CrfApp=harmonica` / `-p:CrfApp=wbond`),
and today they ship as macOS bundles only:

```bash
./packaging/macos/build-macos.sh harmonica      # both: harmonicaRF-1.0.0-beta.2-{arm64,x64}.dmg
./packaging/macos/build-macos.sh wbond          # both: wBond-1.0.0-beta.2-{arm64,x64}.dmg
./packaging/macos/build-macos.sh wbond x64      # Intel only
```

The architecture argument works exactly as it does for circuitRF, and defaults to both the same way.

For Windows or Linux they publish as plain self-contained binaries — no installer exists yet:

```bash
dotnet publish src/Ui/CircuitRF.Ui.csproj -c Release -r win-x64 --self-contained -p:CrfApp=wbond
#   -> wBond.exe   (harmonica -> harmonicaRF.exe, circuitrf -> circuitRF.exe)
```

---

## The executable name

**What ships is named after the application, never after the assembly:** `circuitRF.exe`,
`harmonicaRF.exe`, `wBond.exe` on Windows, and the same names without the extension elsewhere —
`/opt/circuitrf/circuitRF` on Linux, `circuitRF.app/Contents/MacOS/circuitRF` on macOS.

The *assembly* is still `CircuitRF.Ui`, and cannot be renamed: RfCore grants it
`InternalsVisibleTo`, and all three applications are one assembly with different `Main`s. .NET names
the published native host after the assembly and offers no property to separate the two, so
`src/Ui/CircuitRF.Ui.csproj`'s **`CrfRenameApphost`** target renames the host after publish. It is a
publish-time step only — a plain `dotnet build` / `dotnet run` still produces `CircuitRF.Ui`, so
nothing that launches the build output had to change.

Five files carry the shipped name as a literal string and must agree with that target — the WiX
source and its build script, the Debian `postinst` and `.desktop`, the three macOS bundle scripts and
their `Info.plist`s. `tests/Ui.Tests/PackagingScriptTests.cs` checks all of them, because a drift
there builds cleanly and ships a shortcut to a file that does not exist.

---

## Automatic updates — the two user-local channels

circuitRF, harmonicaRF and wBond check GitHub for a newer release, download it in the background and
swap it in at the next launch. **A silent update requires an install location the running user can
write**, which `%ProgramFiles%` and `/opt` are not — so the machine-wide `.msi` and the `.deb` are
notify-only, and two additional artifacts exist for the installs that do update themselves. **One run
of each platform's script produces every row below**; the flags in the sections that follow only
narrow it. The full reasoning is in `docs/design/auto-update.md`; what a release has to produce is
here.

| Artifact | Built by | Installs to | Updates itself |
|---|---|---|---|
| `circuitRF-<ver>-<arch>.msi` | `build-windows.ps1` | `%ProgramFiles%\circuitRF` by default | notify only |
| `circuitRF-<ver>-win-<arch>-user.msi` | `build-windows.ps1` | `%LOCALAPPDATA%\Programs\circuitRF` by default | **yes** |
| `circuitRF-<ver>-win-<arch>.zip` | `build-windows.ps1` | — (the update payload) | — |
| `circuitRF-<ver>-<arch>.dmg` | `build-macos.sh` | `/Applications` | **yes**, for an admin user |
| `circuitRF-<ver>-<arch>.deb` | `build-linux.sh` | `/opt/circuitrf` | notify only |
| `circuitRF-<ver>-linux-<arch>.tar.gz` | `build-linux.sh` | `~/.local/share/circuitRF` | **yes** |
| `circuitRF-<ver>-linux-<arch>.AppImage` | `build-linux.sh` | — (one file, run where it is) | no — offers a **Download** beside it; AppImageUpdate can update it |
| `circuitRF-<ver>-linux-<arch>.AppImage.zsync` | `build-linux.sh` | — (what AppImageUpdate reads) | — |

**Both Windows installers ask for the folder** on a Destination Folder page, between the licence
and the feature tree. The defaults are the ones in the table. The chosen folder is written to
`Software\circuitRF\circuitRF\InstallFolder` (HKCU per-user, HKLM per-machine) and read back by the
next `.msi`, so an upgrade lands in the folder already in use instead of the default. A per-user
install refuses a folder under Program Files or Windows on that page, because a per-user `.msi` does
not elevate. The updater finds its own folder, so a per-user install anywhere this account can write
still updates itself. The About box shows the install folder.

**These names are a contract, not a convention.** `src/Ui/Updates/UpdateAssetNames.cs` parses exactly
these spellings. Rename an artifact and updates stop — with no error anywhere, no log line and no user
report, because a user who is not being offered an update has nothing to notice.
`tests/Ui.Tests/Updates/UpdateAssetNamingConventionTests.cs` asserts the scripts still construct them.

### Windows, per-user

Built by the ordinary run above; `-Scope perUser` narrows to just this channel.

It builds a small native **launcher stub** first (`packaging\windows\stub\build-stub.ps1`, needing
`zig` or MSVC's `cl.exe`), then publishes, then emits both the `-user.msi` and the `.zip`. The stub is
the one file that never changes: shortcuts and file associations point at it, and it starts whatever
version the `current` file names. That is what makes an update a pointer flip rather than an overwrite
of a file that is currently in use — which matters, because you cannot overwrite a running `.exe`.

**Authenticode signing is a prerequisite for the per-user channel, exactly as Developer ID is on
macOS.** R-AU-25's third step compares the staged payload's publisher against the **running**
application's, and an unsigned build has no publisher to compare against — so `PayloadVerifier`
refuses, and the install falls back to notify-only. The symptom is not an error: a writable per-user
install simply says a new version is available and declines to install it. Sign the published
`circuitRF.exe` with `signtool` before packaging, or the `.msi` and the `.zip` will ship an
installation that can never update itself.

The updater verifies **every** `.exe` and `.dll` in the staged tree, not just the apphost — a payload can
otherwise carry a genuine signed `circuitRF.exe` beside anything at all. `PublishSingleFile` makes that
one file today; if it is ever turned off, every third-party assembly in the tree needs signing too or
updates stop. Design §9.1.

### Linux, user-local

Built by the ordinary run above; `both tarball` narrows to just this channel.

No `fpm` and no root. The archive contains `app-<version>/` plus an `install.sh` that lays down
`~/.local/share/circuitRF/current -> app-<version>`, a launcher at `~/.local/bin/circuitrf` and the
`.desktop` entry — both pointing at the stable `current/` path, so an update re-registers nothing.

### macOS

**No additional artifact.** The updater consumes the existing `.dmg` (`hdiutil attach`, `ditto` the
`.app` out, `hdiutil detach`), so the mac release gains nothing that could drift out of step with what
users download by hand.

**Developer ID signing and notarization are a hard prerequisite, not a nicety.** Since Ventura, a
process that modifies another application's bundle needs "App Management" permission unless it is
signed with the **same Team ID** as the bundle it is modifying. An ad-hoc build has no Team ID, so it
cannot silently self-update even in principle — and the failure mode is a TCC prompt, not an error.
Measured on macOS 26.5.2, 2026-08-25:

- a Developer ID-signed app with Team `L6234MFQ5Z` modifying `/Applications/circuitRF.app`
  (same team) — **allowed, no prompt**;
- the same app modifying a different vendor's bundle — **denied**, `EPERM`;
- the identical app re-signed **ad-hoc** — **denied on both**.

`build-macos.sh` now notarizes and staples the `.app` as well as the `.dmg`, in that order. A staple is
attached to one artifact and does not travel with a bundle copied out of a stapled image (verified:
`stapler validate` on an extracted bundle reports no ticket), so without the extra pass the installed
application has no ticket and every Gatekeeper assessment of it has to reach Apple.

---

## The manual acceptance matrix

**Run this at every release that changes signing, packaging layout, or the updater.** No test can cover
any of it — the outcomes are dialogs that either appear or do not.

| Platform | Check | Result |
|---|---|---|
| macOS | An updated build launches with **no** Gatekeeper dialog and **no** App Management prompt | |
| macOS | The released `.dmg` itself is signed and stapled — the updater verifies the **image** before it mounts it, so an unsigned image is refused and the update never happens (design §9.2) | |
| Windows | A per-user install **installs** an update rather than only announcing one — the release key is what makes that possible on an unsigned build (design §15.5.1), so this is the row that catches a release published without a valid signature | |
| Windows | *Only if you have started Authenticode-signing:* **all six** PEs in the update `.zip` carry your certificate — `circuitRF.exe`, `senior_worker.exe`, `crf-model-host.dll`, `av_libglesv2.dll`, `libSkiaSharp.dll`, `libHarfBuzzSharp.dll`. Signing only the first fails the identity match, silently (design §9.1's Correction) | |
| Windows | A per-user install updates with **no** UAC prompt and **no** SmartScreen warning | |
| Linux | A `~/.local` install updates and the `.desktop` entry still launches afterwards | |
| Windows | Per-user and per-machine: install to a **non-default** folder, launch, check the Start Menu and Desktop shortcuts and that `circuitrf` is on `PATH`; then run a **higher** version's `.msi`, which must open on and install into the same folder; per-user only, the auto-update stages into `<chosen>\app-<ver>`; and the Apps-list uninstall removes the chosen folder | |
| Windows | `circuitrf --version` and `circuitrf check <workspace>` typed in **cmd and in PowerShell**, per-user and per-machine: output appears, and the prompt waits for it (that is `circuitRF.com`; a pipe cannot test it) | |
| All | Double-click a `.csch` and a `.clay` with circuitRF closed, then again with it open: both open in the GUI, the second in the window already open — the executable being the CLI must not have changed this | |
| All | A read-only install (`.msi` / `.deb` / standard-user macOS) is notify-only and writes nothing | |

**And one thing that is not a build step.** Design §15.5's signed manifest now exists and the key is
compiled in, so the GitHub release is **no longer** a signing key: a release is accepted only when a
manifest signed by a key that is on no host names the payload and its SHA-256. What still matters is the
key itself — two-factor on the account, no long-lived release tokens, and the same care over the private
key as over the Developer ID certificate. Design §9.1 has the full table.

How to drive one without waiting for a real release: install the previous version, publish the new one
as a GitHub prerelease, check **Settings ▸ Security & Permissions ▸ Include beta releases** is still
ticked (it is the default), then
**Help ▸ Check for Updates…** (which ignores the 24-hour throttle). The Message Panel says when it has
staged. Quit and relaunch — that relaunch is what the matrix is actually testing.

---

## One command from macOS (UTM)

<a id="release-from-mac"></a>

`packaging/release-from-mac.sh` cuts the whole release from one Mac. It runs each platform script on
the machine it must run on: `build-linux.sh` in a UTM VM named **Linux**, `build-windows.ps1` in a UTM
VM named **Windows**, and `build-macos.sh` on the Mac. It collects all nineteen files in the Mac's
`dist/`, then runs `sign-release.sh`.

```bash
./packaging/release-from-mac.sh                     # everything, then sign-release.sh
./packaging/release-from-mac.sh --check             # start each VM, reach it over SSH, stop it
./packaging/release-from-mac.sh --only windows --no-sign
```

**It builds nothing itself.** Each platform script runs unchanged, with no arguments, exactly as when
run by hand on that machine, so a change to how a platform is built is made in that script alone.
`PackagingScriptTests` holds that.

- **What is built is the committed HEAD.** Each VM gets a `git archive` of it (Windows' copy with
  `core.autocrlf=true`, as a Git for Windows clone checks out), unpacked into a fresh
  `~/crf-release/src` that is deleted and re-created on every run. A dirty tree is refused, because the
  VMs would not see the change and the Mac would. The OpenCASCADE and gdstk caches live outside that
  folder and are kept.
- **One VM at a time.** A VM the script started is shut down cleanly (never powered off) before the
  next one starts; the Windows VM alone takes 8 GB.
- **No flags are needed.** With no arguments it ends where the three scripts run by hand and
  `sign-release.sh` end: nineteen files, plus `update-manifest.json` and its `.sig`, in `dist/`.
- **A full run moves an earlier `dist/` aside**, to `dist.previous-<date>-<time>/` (git-ignored),
  never deleted: `sign-release.sh` signs and uploads everything in `dist/`, so a previous release's
  files must not still be in it. A run narrowed with `--only` adds to `dist/` instead, so a leg that
  failed can be run again on its own: `--only windows`, then `./packaging/sign-release.sh`.
- **`CRF_ALLOW_*` and `CRF_VERSION`**, when you set them on the Mac, are passed through to every
  platform script as if set there. The script sets none of them itself.

**One-time setup in each VM.** First, the platform script must already work there when run by hand.
Then:

| VM | SSH server | Address |
|---|---|---|
| Linux | `sudo apt install openssh-server` | `sudo apt install qemu-guest-agent` |
| Windows | Settings ▸ System ▸ Optional features ▸ **OpenSSH Server**, then `Start-Service sshd; Set-Service sshd -StartupType Automatic` (admin PowerShell) | the QEMU guest agent from UTM's Windows guest tools |

Put this Mac's public key in the VM: `~/.ssh/authorized_keys` on Linux. On Windows it goes in
`%USERPROFILE%\.ssh\authorized_keys`, or in `C:\ProgramData\ssh\administrators_authorized_keys` for an
administrator account. The script never types a password. Without the guest agent, give the address
yourself: `CRF_LINUX_SSH=me@192.168.64.10`, `CRF_WINDOWS_SSH=me@192.168.64.8` (or a `~/.ssh/config`
alias). The user defaults to the Mac's own; `CRF_LINUX_USER` and `CRF_WINDOWS_USER` change it. Run
`--check` once to confirm both VMs answer.

## Release checklist

1. `dotnet test` is green (see the root `CLAUDE.md` for what the default test gate covers). Then
   **run the mesh replay** over whatever field boards you hold, against last release's output, and
   read what changed: see "Before a release: the mesh replay" below.
2. Bump the repo-root `VERSION` file — that is the only place, and it feeds the About box, every
   installer and all their file names.
3. Run **one script on each platform**, with no arguments — each builds everything that platform
   ships, and 1.0.0-beta.2 is what happens when they do not:

   ```
   Windows   .\packaging\windows\build-windows.ps1     9 files
   macOS     ./packaging/macos/build-macos.sh           2 files
   Linux     ./packaging/linux/build-linux.sh           8 files
   ```

   Each prints what it produced and warns if the count is short. Nineteen files in `dist/` is a
   complete release; anything less ships a platform that cannot update itself.

   From a Mac with the UTM VMs set up, `./packaging/release-from-mac.sh` runs all three and step 7
   in one go (see [One command from macOS](#release-from-mac)).
4. Install each one on a clean machine; confirm the icon appears in the file manager, **Help ▸ About**
   shows the version you set, and double-clicking a workspace (`.crfw` / `.cws`) opens it. Check a
   document type too (a `.csch` is the quickest): it should open as an orphan tab, and with circuitRF
   already running it should open in the RUNNING copy rather than starting a second one.
5. **Run the manual acceptance matrix above** if this release touched signing, packaging or the
   updater.
6. **Walk one shipped example end to end, in the window.** Its commands are executed by tests and
   its numbers are asserted against live runs, but *that a person can follow it* is not something a
   test can claim. **File &rsaquo; New &rsaquo; Examples &rsaquo; Layout versus schematic** is the one to use:
   open it, run LVS on `Attenuator` and read **matches**, run it on `Attenuator broken` and read the
   six findings, click one and watch the layout zoom to it. Then read the workspace's own
   `README.md` beside the report and check the two agree. It exercises the example browser, a
   technology resolve, both editors, a tool panel and cross-probing in about two minutes.
7. **Collect all nineteen files from all three machines into one `dist/`, then sign and upload:**

   ```bash
   ./packaging/sign-release.sh
   ```

   Push your commits first — `--target main` means the tag is created at whatever `origin/main`
   points at, so an unpushed `VERSION` bump tags a commit that does not contain it. The script warns
   if your HEAD is not `origin/main`, or if the tree is dirty.

   That is the whole step. It prompts for the private key (default `~/keys/circuitrf-release.pem`),
   builds `update-manifest.json` from `dist/`, signs it, **verifies the signature against the public
   key compiled into this very build**, and then says in as many words whether users will receive
   this release as an automatic update. Then it offers to create a **draft** GitHub release with
   empty notes and upload every file, reporting each one as it goes and checking name and byte size
   against `dist/` afterwards.

   **It sets the channel for you, from the `VERSION` string.** A version with a `-` suffix is created
   as a GitHub **pre-release**; one without is a stable release. That flag is the entire channel
   mechanism (see *Publishing the GitHub release*), so it is derived rather than asked for.

   ```
   [ 1/17] circuitRF-1.0.0-beta.4-arm64.deb            55.7 MiB  OK 41s
   ...
     All 17 verified on the release, name and byte size.
   ```

   **It never fails for a key problem.** A missing, declined or wrong key leaves `dist/` with nothing
   uploadable in it and prints what that means — a wrong key's manifest is renamed `*.rejected` so it
   cannot be attached by accident. That is the point: a release published without a valid signature is
   offered to **nobody**, on every platform, and says so nowhere.

   **If an upload fails, just run it again.** The script resumes its own **draft**, re-uploading with
   `--clobber` so each asset is replaced rather than duplicated — which also repairs an upload that
   reported success and truncated, the one failure the byte-size check exists to catch. A release that
   is already **published** is refused instead, because re-uploading over it would swap assets under
   clients being offered it right now.

   Environment overrides, for scripting: `CRF_RELEASE_KEY` (a path, or `skip`), `CRF_PUBLISH=1` to
   upload without asking and `0` to never upload, `CRF_RELEASE_BASE_URL` if the release tag is not the
   `VERSION` string, `CRF_RELEASE_TITLE` for the release title. With no terminal and no
   `CRF_RELEASE_KEY`, it signs nothing rather than blocking.

   *Doing it by hand* is still three commands — `ReleaseSigner manifest`, `sign`, then `verify` — but
   prefer the script: the `verify` step against the compiled-in key is the one people leave out, and
   it is the only one that answers the question that matters.

   **Why signing is not in the three build scripts.** A release carries exactly one manifest covering
   every asset, and the three scripts run on three different machines that each see only their own
   share — nine files, two, four. Three partial manifests cannot be combined, and doing it per-platform
   would put the private key on three machines instead of one. What the build scripts *do* is end by
   stating whether a release key is compiled in and therefore whether these artifacts can auto-update
   at all; `tests/Ui.Tests/PackagingScriptTests.cs` holds all three to it.
8. **The OCCT archive for this version is retained for the written offer.** Every release that
   ships the geometry kernel makes the offer in `THIRD-PARTY-NOTICES.md` (LGPL-2.1 §6(c)): the exact
   archive the recipe names — `OCCT-<tag>.tar.gz` in the kernel cache, whose SHA-256 is in
   `tools/geometry-worker/occt/recipe.env` — is kept **outside this repository** for at least three
   years after the last release that includes that version. It is never attached to a release and
   never committed.
9. Update the download table in `README.md` to the new version.
10. Add the release notes and publish it. **One command, the same for either channel:**

   ```bash
   gh release edit <version> --draft=false
   ```

   **The channel is already set and this does not disturb it.** `gh release edit` builds its API call
   from the flags you actually passed — every bool is a `NilBoolFlag`, so one you omit is left out of
   the request rather than sent as `false`. `--draft=false` therefore changes `draft` and nothing else,
   and the `prerelease` flag step 6 set at creation survives untouched.

   Check it rather than trusting it, since being wrong here is silent either way:

   ```bash
   gh release view <version> --json isDraft,isPrerelease
   ```

   `--latest` is cosmetic and optional. circuitRF orders releases by SemVer itself and ignores the
   badge entirely (see below), GitHub already awards it to the newest non-pre-release by itself, and it
   cannot be given to a pre-release at all.

   See **Publishing the GitHub release** below for what the tag and the flag decide. The draft is
   invisible to the updater until this runs, which is why step 6 uploads into one — a published
   release whose assets are still arriving offers some platforms a version whose file does not exist
   yet.

---

## Before a release: the mesh replay

Imported boards fail at the mesh, the one step a dry run does not reach, and most of what has stopped
them was one piece of geometry on one board. `tools/MeshReplay` meshes every 3D setup under a folder:

```
dotnet build src/Cli -c Release
dotnet run --project tools/MeshReplay -c Release -- <folder> --out replay.json --previous last-replay.json
```

It finds every `.cem` under the folder, copies each workspace to a temporary directory so nothing it
is pointed at is written, and runs `em --mesh-only` there with a time limit and a memory ceiling
(`--time`, 300 s; `--memory`, 12 GB). One row per setup: **meshed** (elements, against the estimate,
and Gmsh's warnings), **refused** (the first sentence), **failed** (Gmsh's words), **timed-out**. A
row marked "named before the mesh" is a failure the dry run's geometry check had already said.

With `--previous` it prints only what changed. That is the part to read: a refusal that is a correct
answer to a setup's state, such as a port outside its solve region, is not a failure, and it stays
quiet until it changes. The tool holds no data, is not in `circuitRF.slnx` and is not a test: nothing
in the repo depends on the folder existing. Keep the folder and `replay.json` out of the repo.

## The release signing key (design §15.5)

> **The key already exists.** It was generated on 2026-08-27 and its public half is compiled into
> `src/Ui/Updates/ReleaseKeys.cs`. **Do not run `keygen` again.** A new key pair replaces the constant
> every shipped client is holding, and from that moment every one of them refuses every release you
> publish — silently, with no way back but a hand reinstall by every user. The `keygen` command below is
> recorded for how the key was made and for a future re-key you have decided on deliberately; it is not
> a step in cutting a release. Signing a release is step 6, and it is one command.

**This was a one-time decision, and it was one-way.**

Before a key existed, an update's integrity rested on the platform's own code signing: everything on
macOS, only the PEs on Windows — so **not** `pcell-python/**/*.py`, which circuitRF executes — and
nothing at all on Linux. Whoever could publish a release to the repository therefore had code execution
on two of the three platforms. The release key removed that: a release is accepted only when a manifest
signed by a key that is on no host names the payload and its SHA-256.

**On Windows the key is also what makes auto-update work at all** (design §15.5.1). circuitRF's Windows
builds are not Authenticode signed, and an unsigned build has no publisher for the updater to compare a
payload against — so without a key it is notify-only forever, and the user is told to download the
release by hand. With one, the manifest's signature is the anchor instead and updates install normally.
This does **not** remove SmartScreen's warning on a browser download of the `.msi`; only a certificate
does that, and it never applied to updates in the first place (§5).

```bash
dotnet run --project tools/ReleaseSigner -- keygen ~/keys/circuitrf-release.pem
```

It prints the public half, which was pasted into `ReleaseKeys.PublicKeySpkiBase64` and committed — a
*public* key belongs in version control, because it is the thing being trusted and should be reviewable,
diffable and attributable to the commit that introduced it.

**What that changed, and what is now true of every build:**

- The build carrying the key, and every build after it, **refuses any release without a validly signed
  manifest**. Clients older than it are unaffected and keep updating normally, so this was a forward
  migration rather than a flag day — but there is no going back for a client that has the key.
- **On Windows, one cohort updates by hand once.** 1.0.0-beta.3 and earlier carry neither a key nor a
  certificate, so they are notify-only and cannot install the first keyed release however it is signed.
  They reinstall from the README table once; every release after that installs itself. macOS and Linux
  are unaffected — their older clients are unkeyed, so they demand no manifest and update normally.
- Every release from then on must carry `update-manifest.json` and `update-manifest.json.sig`. Step 6 of
  the checklist above.
- A signed manifest may name the payload on **any** `https` host, so the compiled-in host allow-list
  stops constraining a keyed build. That is what makes moving off GitHub, or mirroring, possible for
  clients already in the field (design §15.4, §15.6).

**Where the key is used, and where it is not.** Not in `dotnet build`, not in `dotnet run`, and not in
any of the three packaging scripts — nothing about building circuitRF touches it, and you are never
prompted for it while building. It is used once, by `packaging/sign-release.sh`, after all nineteen
artifacts exist. Day to day it sits in your password manager and nowhere else.

**The plugin list is signed with the same key, before its PR is merged.** A change to `plugins/index.json` (a plugin
version added to the vetted list) is signed with `dotnet run --project tools/ReleaseSigner -- sign-index
plugins/index.json <private-key.pem>`, and the `plugins/index.json.sig` it writes is committed in the same PR. Settings ▸
Plugins ▸ Refresh List uses the list on `main` only when that signature verifies; an unsigned or stale `.sig` makes
every client keep the list its release was built with. The snp2le plugin's own `tools/release.sh`, in its repository beside this one, does all of
this with its release and commits both files here; push them, and release circuitRF, afterwards.

**Letting someone else cut a release without giving them the key.** Signing is not part of the build:
the thing that gets signed is `update-manifest.json`, a few kilobytes of file names and SHA-256s. So a
contributor can build the nineteen artifacts, upload them to a **draft** release, run the `manifest` step
themselves and send you only that one small file; you run `sign` on your own machine and send back
`update-manifest.json.sig`, which they attach before publishing. The private key never leaves your
machine, and nobody waits on you for more than a moment.

**Test the backup before you need it.** A copy in a password-manager note is text, and a mangled line
break is invisible until it is the only copy left. Paste it back out into `/tmp/restored-key.pem` and
check it still signs — three commands, once, now:

```bash
# 1. any folder will do as the probe; the manifest's contents do not matter, only its bytes
dotnet run --project tools/ReleaseSigner -- manifest . -o /tmp/probe-manifest.json
# 2. sign it with the RESTORED copy of the key
dotnet run --project tools/ReleaseSigner -- sign /tmp/probe-manifest.json /tmp/restored-key.pem
# 3. and check that signature against the key every client carries
dotnet run --project tools/ReleaseSigner -- verify \
    /tmp/probe-manifest.json /tmp/probe-manifest.json.sig "<the public key from ReleaseKeys.cs>"
```

`OK  the signature is valid.` means the backup is usable — it is the same check step 6 makes, so a
backup that passes it can cut a release. Then `rm /tmp/restored-key.pem`.

This is worth preferring over handing out copies. A contributor who builds releases could always put
something in a build — but without the key it **cannot be auto-installed onto machines in the field**,
which is the difference that matters. Every extra copy of the key is another way it leaks, there is no
record of who signed what, and taking it back from one person means re-keying for everyone (a new build,
signed with the OLD key, that anyone declining to update never receives).

**The private key.** Off this repository, off the build machine if you can manage it, owner-read-only
(`keygen` sets that), and **backed up somewhere you will still have in five years**. Losing it strands
every installed copy that carries the matching public key: they will refuse every release you publish
after that, silently, and the only way back is a hand reinstall by every user. Treat it exactly as you
treat the Developer ID certificate — it is the same kind of object and, on Linux, a more powerful one.

---

## Publishing the GitHub release

Four things on the release page decide who gets the update. Nothing else does.

| | |
|---|---|
| **Tag** | The repo-root `VERSION` string, **with no `v` prefix** — `1.1.0`, `1.1.0-beta.1`. |
| **Pre-release** | Ticked for a beta, clear for a stable release. This is the whole channel mechanism. |
| **Draft** | Never, once published. A draft is offered on neither channel — which is what makes it the right place to *upload* into. |
| **Assets** | Straight from `dist/`, names unchanged. |

`packaging/sign-release.sh` sets all four **from the `VERSION` file alone**, so this table is what it
is doing and what to check afterwards rather than a list to apply by hand. Changing `VERSION` from
`1.1.0` to `1.1.0-beta.1` — or back — is the whole of switching channel: the `-` suffix decides the
pre-release flag, and publishing the draft in step 8 preserves it. Any suffix counts, not only `beta`,
which matches how `SemanticVersion` reads the same string.

**No `v` on the tag, and this one is not cosmetic.** The manifest's asset URLs are built as
`…/releases/download/<tag>/<file>`, so a tag spelled `v1.1.0` against a manifest written for `1.1.0`
gives every client a URL that 404s — which presents as an update that never arrives, not as an error
anyone sees. Every release so far is tagged bare, the README's download table is built the same way,
and the script derives both from the same `VERSION` string. If you ever do need a tag that is not the
`VERSION` string, pass `CRF_RELEASE_BASE_URL` so the manifest is written to match it.

**A beta needs the suffix in the tag as well as the flag.** The flag alone keeps it off the stable
channel today, but it burns the version: tag a beta `v1.1.0` and your testers are running `1.1.0`, so
when the real 1.1.0 ships it is not *greater* than what they have and they are never offered it. They
sit on a beta that calls itself the release until you ship 1.1.1.

**Number betas `beta.1`, `beta.2`, `beta.10`** — dot-separated, so they compare numerically. Written
`beta1`/`beta2`/`beta10` they compare as text, `beta10` sorts before `beta2`, and a tester on beta.2 is
never offered beta.10.

**Do not rename an asset.** Matching is by exact name against the tag's spelling
(`circuitRF-1.1.0-beta.1-arm64.dmg`), and a mismatch means the release is silently never offered — a
user who is not offered an update has nothing to notice.

**The "Latest" badge is ignored.** circuitRF reads the release list and orders it by SemVer itself, so
*Set as the latest release* cannot hold users on a version or roll them back. To withhold a bad release,
draft it or delete it and ship the next one.

**What ticking Pre-release actually costs, and why it is still right.** Betas are **on** by default
(*Settings ▸ Security & Permissions ▸ Include beta releases*, ticked) while circuitRF itself ships as a
beta — the releases that exist to be run are the pre-releases, and the earlier default left an ordinary
user on a channel with nothing on it. A user who unticks the box waits for the next stable release and
is not stranded, because `1.1.0-beta.4 < 1.1.0`: the stable release is strictly greater than every beta
that preceded it and is offered to all of them at once. The alternative — publishing betas as stable
releases — makes that checkbox inert, and leaves no way to opt out at all. When the default flips back
at 1.0 stable, say so in the release notes and in the README so testers know to tick the box.

---

## Notes for contributors

- **There is no Makefile, and none is needed.** Each installer is built by the one tool its platform
  requires, on that platform; a Makefile would only wrap a single script per OS.
- `dist/`, `publish/`, the generated icons and `packaging/windows/Files.wxs` are all build products
  and are git-ignored. Nothing produced by this document should ever be committed.
- The Windows file list is **harvested** from the publish output at build time rather than listed by
  hand — circuitRF ships its user documentation as loose files beside the executable, and a
  hand-written list goes stale the moment that set changes.
