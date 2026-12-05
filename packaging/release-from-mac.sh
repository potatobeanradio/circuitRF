#!/bin/bash
# -- circuitRF: the whole release, from one Mac --------------------------------
#
#   packaging/release-from-mac.sh
#
# Builds every artifact a release ships, on the platform each must be built on, and leaves them
# together in this checkout's dist/:
#
#   Linux     packaging/linux/build-linux.sh       in the UTM VM named "Linux"     8 files
#   Windows   packaging/windows/build-windows.ps1  in the UTM VM named "Windows"   9 files
#   macOS     packaging/macos/build-macos.sh       on this Mac                     2 files
#
# and then runs packaging/sign-release.sh, which signs the update manifest and offers to upload
# the draft release. Nineteen files is a complete release (BUILDING.md, "Release checklist").
#
# THIS SCRIPT BUILDS NOTHING ITSELF. Every package, installer and check comes from the three
# platform scripts above, run unchanged with no arguments, exactly as they are run by hand. A
# change to how a platform is built is made in that platform's script and nowhere else. This file
# only moves the source in, runs the script, and brings dist/ back.
#
# Narrow a run only when you mean to:
#
#   packaging/release-from-mac.sh                        everything, then sign-release.sh
#   packaging/release-from-mac.sh --only linux,windows   those legs only
#   packaging/release-from-mac.sh --no-sign              stop before sign-release.sh
#   packaging/release-from-mac.sh --check                start each VM, reach it over SSH, stop it
#   packaging/release-from-mac.sh --keep-vms             leave the VMs running afterwards
#
# With no arguments it ends where the three scripts run by hand and sign-release.sh end: 19 files
# plus update-manifest.json and its .sig in dist/. No flag or variable is needed for that.
#
# WHAT IS BUILT. The committed HEAD of this checkout, sent to each VM as `git archive` (the
# Windows copy with core.autocrlf=true, which is what a Git for Windows clone checks out). An
# uncommitted change is therefore NOT in the VM builds, so a dirty tree is a refusal
# (CRF_ALLOW_DIRTY=1 overrides). Each VM builds in a fresh <dir>/src that this script deletes and
# re-creates every run. The per-machine caches (OpenCASCADE, gdstk) live outside it and are kept.
#
# AN EARLIER dist/ IS MOVED ASIDE, never deleted, when all three legs run: sign-release.sh signs
# and uploads everything in dist/, so a previous release's files left there would go out with this
# one. It becomes dist.previous-<date>-<time>/ beside it (git-ignored); delete those when you no
# longer want them. A run narrowed with --only ADDS to dist/ instead, so a leg that failed can be
# run again alone (a file it would produce that dist/ already holds is a refusal).
#
# ONE-TIME SETUP, in each VM (see BUILDING.md, "One command from macOS"):
#   - the platform script already works there when run by hand;
#   - an SSH server, reachable from this Mac with a key (no password prompt);
#   - either the QEMU guest agent, so `utmctl ip-address` can find the VM, or the address given
#     as CRF_LINUX_SSH / CRF_WINDOWS_SSH.
#
# Settings (environment):
#   CRF_LINUX_VM, CRF_WINDOWS_VM     UTM VM names (default Linux, Windows)
#   CRF_LINUX_SSH, CRF_WINDOWS_SSH   SSH destinations, e.g. me@192.168.64.10 or a ~/.ssh/config alias
#                                    (default: <user>@<the address utmctl ip-address reports>)
#   CRF_LINUX_USER, CRF_WINDOWS_USER the user for that default (default: this Mac's $USER)
#   CRF_LINUX_DIR, CRF_WINDOWS_DIR   the work folder in the VM, relative to its home (default crf-release)
#   CRF_UTMCTL                       path to utmctl, if it is not found
#   CRF_VM_BOOT_TIMEOUT              seconds to wait for SSH after a start (default 300)
#   CRF_LINUX_MIN_FREE_GB,           free disk a VM must have, in GB, before the source is copied in
#   CRF_WINDOWS_MIN_FREE_GB          (default 6 each); below it the leg stops and says how to make room
#   CRF_ALLOW_*, CRF_VERSION         passed through to every platform script, as if set there
#
# Run the VMs one at a time: the Windows VM alone takes 8 GB, so this script never starts the next
# VM until the previous one has shut down.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST="${ROOT}/dist"

LINUX_VM="${CRF_LINUX_VM:-Linux}"
WINDOWS_VM="${CRF_WINDOWS_VM:-Windows}"
LINUX_DIR="${CRF_LINUX_DIR:-crf-release}"
WINDOWS_DIR="${CRF_WINDOWS_DIR:-crf-release}"
BOOT_TIMEOUT="${CRF_VM_BOOT_TIMEOUT:-300}"
LINUX_MIN_FREE_GB="${CRF_LINUX_MIN_FREE_GB:-6}"
WINDOWS_MIN_FREE_GB="${CRF_WINDOWS_MIN_FREE_GB:-6}"

ONLY="linux,windows,macos"
SIGN=1
CHECK=0
KEEP_VMS=0

while [ $# -gt 0 ]; do
    case "$1" in
        --only)      ONLY="${2:-}"; shift 2 ;;
        --only=*)    ONLY="${1#--only=}"; shift ;;
        --no-sign)   SIGN=0; shift ;;
        --check)     CHECK=1; shift ;;
        --keep-vms)  KEEP_VMS=1; shift ;;
        -h|--help)   sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "Unknown argument: $1 (see --help)"; exit 2 ;;
    esac
done

wants() { case ",${ONLY}," in *",$1,"*) return 0 ;; *) return 1 ;; esac; }
for leg in $(echo "$ONLY" | tr ',' ' '); do
    case "$leg" in linux|windows|macos) ;; *) echo "--only takes linux, windows and macos; not '$leg'."; exit 2 ;; esac
done

# --- preflight ------------------------------------------------------------------------------------

[ "$(uname -s)" = "Darwin" ] || { echo "This script runs on macOS; on another machine run that platform's script."; exit 1; }

find_utmctl() {
    if [ -n "${CRF_UTMCTL:-}" ]; then echo "$CRF_UTMCTL"; return; fi
    if command -v utmctl >/dev/null 2>&1; then command -v utmctl; return; fi
    local c
    for c in /Applications/UTM.app/Contents/MacOS/utmctl /Volumes/*/Applications/UTM.app/Contents/MacOS/utmctl; do
        [ -x "$c" ] && { echo "$c"; return; }
    done
}

UTMCTL=""
if wants linux || wants windows; then
    UTMCTL="$(find_utmctl)"
    [ -n "$UTMCTL" ] && [ -x "$UTMCTL" ] || { echo "utmctl not found. Install UTM, or set CRF_UTMCTL to its utmctl."; exit 1; }
    command -v ssh >/dev/null && command -v scp >/dev/null || { echo "ssh and scp are needed."; exit 1; }
fi

cd "$ROOT"
if [ -n "$(git status --porcelain --untracked-files=no)" ] && [ "${CRF_ALLOW_DIRTY:-}" != "1" ]; then
    echo "The working tree has uncommitted changes. The VMs build the committed HEAD, so they would"
    echo "not contain them, and this Mac's build would. Commit them, or set CRF_ALLOW_DIRTY=1."
    exit 1
fi
COMMIT="$(git rev-parse --short HEAD)"

# The macOS leg's signing and notary credentials are checked HERE, before the VM legs' hour, by the
# macOS script itself (CRF_PREFLIGHT=1 builds nothing). Finding a missing notary profile at the end
# cost two releases their notarisation; finding it at the start costs a few seconds.
MAC_PREFLIGHT=""
if wants macos; then
    MAC_PREFLIGHT="$(CRF_PREFLIGHT=1 "$ROOT/packaging/macos/build-macos.sh")" || { printf "%s\n" "$MAC_PREFLIGHT"; exit 1; }
    printf "%s\n" "$MAC_PREFLIGHT"
fi

# THE SCREEN MUST NOT LOCK BEFORE THE macOS LEG. The notary profile lives in the data-protection
# keychain, which is unreadable while the session is locked, and the VM legs take about an hour - far
# past the display's sleep. 1.10.1 and 1.10.2 were both built overnight: the screen locked during the
# VM legs, the macOS leg found "no notary profile", and both shipped un-notarised. Holding the display
# awake for the whole run stops an idle lock; build-macos.sh refuses outright if the profile still
# cannot be read.
# AN APP STORE CONNECT API KEY reads no keychain, so when the preflight chose one the screen may lock
# and the run carries on: only the machine itself is kept from sleeping (signing reads the login
# keychain, which a screen lock leaves unlocked).
if wants macos && [ "$CHECK" = "0" ]; then
    if printf "%s" "$MAC_PREFLIGHT" | grep -q "notarising with the API key"; then
        caffeinate -i -w $$ &
    else
        caffeinate -di -w $$ &
    fi
fi

# Only a run of all three legs starts a new dist/. A narrowed run (--only) adds to the existing one,
# so a leg that failed can be run again on its own without losing what the others produced.
FULL_RUN=0; wants linux && wants windows && wants macos && FULL_RUN=1
if [ "$CHECK" = "0" ] && [ "$FULL_RUN" = "1" ] && [ -d "$DIST" ] && [ -n "$(ls -A "$DIST" 2>/dev/null)" ]; then
    aside="${ROOT}/dist.previous-$(date +%Y%m%d-%H%M%S)"
    mv "$DIST" "$aside"
    echo "Moved the earlier dist/ to $(basename "$aside")/, so none of its files go out with this release."
fi
mkdir -p "$DIST"

# The variables a platform script reads that the person running this one may have set.
forwarded_names() { env | grep -Eo '^(CRF_ALLOW_[A-Z0-9_]+|CRF_VERSION)=' | tr -d '=' | sort -u || true; }

WORK="$(mktemp -d "${TMPDIR:-/tmp}/crf-release.XXXXXX")"
STARTED_VMS=""

utm() { "$UTMCTL" "$@" 2>&1 | grep -v '^Error from event:' || true; }   # utmctl's Apple Events noise
vm_status() { utm status "$1" | tail -1; }

# A clean shutdown, never a power-off (utmctl stop's default). The request is repeated, because a
# guest that is still booting ignores it.
# A Windows guest may ignore that request altogether (this one did, for minutes, every time), so when the
# script has reached Windows over SSH it also asks Windows itself to shut down - the same clean shutdown.
WINDOWS_REACHED=""
stop_vm() {
    local vm="$1" i
    echo "  Shutting down VM '$vm' ..."
    if [ "$vm" = "$WINDOWS_VM" ] && [ -n "$WINDOWS_REACHED" ]; then
        ssh "${ssh_opts[@]}" "$WINDOWS_REACHED" "shutdown /s /t 0" >/dev/null 2>&1 || true
    fi
    for i in $(seq 0 59); do
        [ $((i % 10)) -eq 0 ] && utm stop --request "$vm" >/dev/null
        [ "$(vm_status "$vm")" = "stopped" ] && { echo "  VM '$vm' is stopped."; return 0; }
        sleep 3
    done
    echo "  WARNING: VM '$vm' did not shut down within 3 minutes; it is still running."
}

cleanup() {
    local vm
    if [ "$KEEP_VMS" = "0" ]; then
        for vm in $STARTED_VMS; do stop_vm "$vm"; done
    fi
    rm -rf "$WORK"
}
trap cleanup EXIT

# accept-new: a VM's host key is learned on first contact (it is on this Mac's own NAT), and a CHANGED
# one is still refused.
ssh_opts=(-o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=30 -o StrictHostKeyChecking=accept-new)

# Starts the VM when it is not running, and sets DEST once SSH answers there. Called directly, never
# in $(...): STARTED_VMS has to survive it, or the clean-up would leave the VM running.
DEST=""
bring_up() {
    local vm="$1" dest="$2" user="$3" status ip waited=0
    DEST=""
    status="$(vm_status "$vm")"
    case "$status" in
        started) ;;
        stopped|paused|suspended)
            echo "  Starting VM '$vm' ..." >&2
            utm start "$vm" >/dev/null
            STARTED_VMS="$STARTED_VMS $vm" ;;
        *) echo "UTM has no VM named '$vm' (utmctl status said: ${status:-nothing}). Set CRF_${4}_VM." >&2; return 1 ;;
    esac
    while :; do
        if [ -z "$dest" ]; then
            ip="$(utm ip-address "$vm" | grep -Eo '^[0-9]+(\.[0-9]+){3}$' | head -1 || true)"
            [ -n "$ip" ] && dest="${user}@${ip}"
        fi
        if [ -n "$dest" ] && ssh "${ssh_opts[@]}" "$dest" exit 0 >/dev/null 2>&1; then
            DEST="$dest"; return 0
        fi
        if [ "$waited" -ge "$BOOT_TIMEOUT" ]; then
            if [ -z "$dest" ]; then
                echo "No address for VM '$vm': its QEMU guest agent did not answer. Install the agent in the" >&2
                echo "VM, or set CRF_${4}_SSH to user@address." >&2
            else
                echo "SSH to $dest did not answer within ${BOOT_TIMEOUT} s. Check its SSH server and key (BUILDING.md)." >&2
            fi
            return 1
        fi
        sleep 5; waited=$((waited + 5))
    done
}

# A platform script that fails in its VM ends the run, and says so: under set -e the run otherwise
# stopped with the VM's last line on screen and nothing of its own, which read as a run that had
# finished early. build-linux.sh in particular builds every package BEFORE it fails a check, so its
# packages are in the VM and none of them is brought back: a leg that failed is not shipped.
leg_failed() {
    echo
    echo "== ${1} FAILED: ${2} stopped in the VM. Its own lines above say why."
    echo "   Nothing from the ${1} build was copied into dist/. Fix it in the VM, then run this again."
}

# The VM's copy of the build is removed when its leg ends, passed or failed: it is a whole build tree, kept
# nowhere else, and left in place it was the second tree that filled a 63 GB Windows disk already holding a
# checkout built by hand. The per-machine caches live outside it and stay. A failure to clean is reported,
# never fatal: the next run removes the copy before it starts anyway.
linux_clean() {
    ssh "${ssh_opts[@]}" "$1" "cd $(printf %q "$LINUX_DIR") 2>/dev/null && rm -rf src src.tar dist.tar" \
        || echo "  (The Linux VM's work copy was not removed; the next run removes it.)"
}
windows_clean() {
    local q="'" sq="''" c
    c="$(printf '%s' "\$d = '${WINDOWS_DIR//$q/$sq}'; if (-not [IO.Path]::IsPathRooted(\$d)) { \$d = Join-Path \$env:USERPROFILE \$d }; foreach (\$n in 'src','src.tar','dist.tar') { \$p = Join-Path \$d \$n; if (Test-Path \$p) { Remove-Item -Recurse -Force \$p } }" \
        | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
    ssh "${ssh_opts[@]}" "$1" "powershell -NoProfile -EncodedCommand $c" \
        || echo "  (The Windows VM's work copy was not removed; the next run removes it.)"
}

# Unpacks the guest's dist.tar into this checkout's dist/, refusing to overwrite a file.
collect() {
    local tarball="$1" leg="$2" f n=0
    rm -rf "$WORK/collect" && mkdir -p "$WORK/collect"
    tar -xf "$tarball" -C "$WORK/collect"
    [ -d "$WORK/collect/dist" ] || { echo "The $leg build left no dist/."; return 1; }
    for f in "$WORK/collect/dist"/*; do
        [ -f "$f" ] || continue
        [ -e "$DIST/$(basename "$f")" ] && { echo "$leg produced $(basename "$f"), which dist/ already holds."; return 1; }
        mv "$f" "$DIST/"; n=$((n + 1))
    done
    echo "  $leg: $n file(s) copied into dist/."
}

# --- Linux ----------------------------------------------------------------------------------------

linux_leg() {
    echo "== Linux: ${LINUX_VM} =="
    bring_up "$LINUX_VM" "${CRF_LINUX_SSH:-}" "${CRF_LINUX_USER:-$USER}" LINUX
    local dest="$DEST"
    echo "  Reached $dest over SSH."
    if [ "$CHECK" = "1" ]; then ssh "${ssh_opts[@]}" "$dest" uname -sm; return 0; fi

    git archive --format=tar HEAD > "$WORK/src-linux.tar"
    # The last run's copy goes BEFORE this one arrives, and the free space is checked with it gone: a VM
    # that also holds a checkout someone builds in by hand has room for one build tree, not two.
    local prep="set -e; mkdir -p $(printf %q "$LINUX_DIR"); cd $(printf %q "$LINUX_DIR"); rm -rf src src.tar dist.tar;"
    prep="$prep free=\$(df -Pk . | awk 'NR==2 {print int(\$4/1048576)}');"
    prep="$prep if [ \"\$free\" -lt ${LINUX_MIN_FREE_GB} ]; then echo \"The Linux VM has \$free GB free and a build needs ${LINUX_MIN_FREE_GB} GB (CRF_LINUX_MIN_FREE_GB). Free space in the VM, or grow its disk.\"; exit 3; fi"
    ssh "${ssh_opts[@]}" "$dest" "bash -c $(printf %q "$prep")" || { leg_failed Linux "the preparation (above)"; return 1; }
    echo "  Copying the source of ${COMMIT} ..."
    scp -q "${ssh_opts[@]}" "$WORK/src-linux.tar" "${dest}:${LINUX_DIR}/src.tar"

    local envs="" name
    for name in $(forwarded_names); do envs="$envs $name=$(printf %q "${!name}")"; done
    local dir; dir="$(printf %q "$LINUX_DIR")"
    local remote="set -e; cd ~; mkdir -p $dir; cd $dir; base=\$(pwd); rm -rf \"\$base/src\" \"\$base/dist.tar\"; mkdir \"\$base/src\";"
    remote="$remote tar -xf \"\$base/src.tar\" -C \"\$base/src\"; rm -f \"\$base/src.tar\"; cd \"\$base/src\";"
    remote="$remote env$envs bash packaging/linux/build-linux.sh;"
    remote="$remote tar -cf \"\$base/dist.tar\" -C \"\$base/src\" dist"

    echo "  Running packaging/linux/build-linux.sh in the VM ..."
    local tty=(); [ -t 0 ] && tty=(-t)
    ssh "${ssh_opts[@]}" ${tty[@]+"${tty[@]}"} "$dest" "bash -c $(printf %q "$remote")" || { leg_failed Linux build-linux.sh; linux_clean "$dest"; return 1; }
    scp -q "${ssh_opts[@]}" "${dest}:${LINUX_DIR}/dist.tar" "$WORK/dist-linux.tar"
    linux_clean "$dest"
    collect "$WORK/dist-linux.tar" Linux
}

# --- Windows --------------------------------------------------------------------------------------

windows_leg() {
    echo "== Windows: ${WINDOWS_VM} =="
    bring_up "$WINDOWS_VM" "${CRF_WINDOWS_SSH:-}" "${CRF_WINDOWS_USER:-$USER}" WINDOWS
    local dest="$DEST"
    WINDOWS_REACHED="$dest"
    echo "  Reached $dest over SSH."

    # The command goes over as -EncodedCommand (UTF-16LE, base64), so it means the same whether the
    # VM's SSH shell is cmd.exe or PowerShell, and no quote in it is reinterpreted on the way.
    local q="'" sq="''" ps="" name value
    ps+="\$d = '${WINDOWS_DIR//$q/$sq}'"$'\n'
    ps+='$base = if ([IO.Path]::IsPathRooted($d)) { $d } else { Join-Path $env:USERPROFILE $d }'$'\n'
    if [ "$CHECK" = "1" ]; then
        ps+='Write-Host "Windows $([Environment]::OSVersion.Version) $env:PROCESSOR_ARCHITECTURE, work folder $base"'$'\n'
    else
        ps+='$src = Join-Path $base "src"'$'\n'
        # Windows' own tar, by path: a GNU tar earlier on PATH (Git for Windows) reads "C:\..." as a host.
        ps+='$tar = Join-Path $env:SystemRoot "System32\tar.exe"'$'\n'
        ps+='if (Test-Path $src) { Remove-Item -Recurse -Force $src }'$'\n'
        ps+='Remove-Item -Force (Join-Path $base "dist.tar") -ErrorAction SilentlyContinue'$'\n'
        ps+='New-Item -ItemType Directory -Force $src | Out-Null'$'\n'
        ps+='& $tar -xf (Join-Path $base "src.tar") -C $src'$'\n'
        ps+='if ($LASTEXITCODE -ne 0) { Write-Host "Could not unpack the source."; exit 1 }'$'\n'
        ps+='Remove-Item -Force (Join-Path $base "src.tar") -ErrorAction SilentlyContinue'$'\n'
        for name in $(forwarded_names); do
            value="${!name}"
            ps+="\$env:${name} = '${value//$q/$sq}'"$'\n'
        done
        ps+='Set-Location $src'$'\n'
        ps+='& powershell -NoProfile -ExecutionPolicy Bypass -File .\packaging\windows\build-windows.ps1'$'\n'
        ps+='if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }'$'\n'
        ps+='& $tar -cf (Join-Path $base "dist.tar") -C $src dist'$'\n'
        ps+='exit $LASTEXITCODE'$'\n'
    fi
    local encoded; encoded="$(printf '%s' "$ps" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
    local run="powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand $encoded"

    if [ "$CHECK" = "1" ]; then ssh "${ssh_opts[@]}" "$dest" "$run"; return 0; fi

    git -c core.autocrlf=true archive --format=tar HEAD > "$WORK/src-windows.tar"
    # As on Linux: the last run's copy goes first, then the free space is checked with it gone.
    local mk; mk="$(printf '%s' "\$d = '${WINDOWS_DIR//$q/$sq}'; if (-not [IO.Path]::IsPathRooted(\$d)) { \$d = Join-Path \$env:USERPROFILE \$d }; New-Item -ItemType Directory -Force \$d | Out-Null; foreach (\$n in 'src','src.tar','dist.tar') { \$p = Join-Path \$d \$n; if (Test-Path \$p) { Remove-Item -Recurse -Force \$p } }; \$free = [math]::Floor((Get-Item \$d).PSDrive.Free / 1GB); if (\$free -lt ${WINDOWS_MIN_FREE_GB}) { Write-Host \"The Windows VM has \$free GB free and a build needs ${WINDOWS_MIN_FREE_GB} GB (CRF_WINDOWS_MIN_FREE_GB). Free space in the VM, or grow its disk: UTM, Edit, the drive, Resize, then Disk Management, Extend Volume.\"; exit 3 }" \
        | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
    ssh "${ssh_opts[@]}" "$dest" "powershell -NoProfile -EncodedCommand $mk" || { leg_failed Windows "the preparation (above)"; return 1; }
    echo "  Copying the source of ${COMMIT} ..."
    scp -q "${ssh_opts[@]}" "$WORK/src-windows.tar" "${dest}:${WINDOWS_DIR}/src.tar"

    echo "  Running packaging\\windows\\build-windows.ps1 in the VM ..."
    local tty=(); [ -t 0 ] && tty=(-t)
    ssh "${ssh_opts[@]}" ${tty[@]+"${tty[@]}"} "$dest" "$run" || { leg_failed Windows build-windows.ps1; windows_clean "$dest"; return 1; }
    scp -q "${ssh_opts[@]}" "${dest}:${WINDOWS_DIR}/dist.tar" "$WORK/dist-windows.tar"
    windows_clean "$dest"
    collect "$WORK/dist-windows.tar" Windows
}

# --- the legs, one at a time ----------------------------------------------------------------------

# A compiler server left over from an earlier build holds a gigabyte the VM may need.
dotnet build-server shutdown >/dev/null 2>&1 || true

echo "circuitRF release build of ${COMMIT}: ${ONLY}"
# Shuts a VM down after its leg when this script started it, so the next VM has the memory.
done_with() {
    if [ "$KEEP_VMS" = "1" ]; then return 0; fi
    case " $STARTED_VMS " in
        *" $1 "*) stop_vm "$1"; STARTED_VMS="${STARTED_VMS/ $1/}" ;;
    esac
}

if wants linux;   then linux_leg;   done_with "$LINUX_VM";   fi
if wants windows; then windows_leg; done_with "$WINDOWS_VM"; fi

if [ "$CHECK" = "1" ]; then
    echo "Check done: every VM asked for was reached over SSH."
    wants macos && echo "The macOS leg's signing and notary credentials were checked above."
    exit 0
fi

if wants macos; then
    echo "== macOS: this Mac =="
    "$ROOT/packaging/macos/build-macos.sh"
fi

echo
echo "dist/ now holds $(find "$DIST" -maxdepth 1 -type f ! -name '.*' | wc -l | tr -d ' ') file(s); a complete release is 19."
if [ "$SIGN" = "1" ]; then
    "$ROOT/packaging/sign-release.sh"
else
    echo "Not signed (--no-sign). When dist/ is complete: packaging/sign-release.sh"
fi
