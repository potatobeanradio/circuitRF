# circuitRF on a remote host: what every script here shares. Read with `.`; constant text, never spliced with a value.
# Needs sh, awk, ps, flock, setsid, df and free: all part of an ordinary Linux installation. A Mac has no flock, setsid, free or
# nproc, so mac_tools below gives it small ones, made of what every Mac has (perl, sysctl, vm_stat).
ETC="${CIRCUITRF_ETC:-/etc/circuitrf}"
SHARED="${CIRCUITRF_QUEUE:-/var/lib/circuitrf/queue}"
MINE="$HOME/.config/circuitrf/host.conf"
OWN="$HOME/.circuitrf"

now() { date +%s; }

# mac_tools: four programs in a folder of circuitRF's own, first on this script's PATH. Every script here is given them the same way,
# and so is whatever it starts.
mac_tools() {
  mt="$OWN/mac-1"
  if [ ! -f "$mt/made" ]; then
    mn="$mt.$$"; rm -rf "$mn"; mkdir -p "$mn" || return
    cat > "$mn/flock" <<'PERL'
#!/usr/bin/perl
# flock [-n] <descriptor>
use Fcntl ':flock';
my $op = LOCK_EX;
while (@ARGV && $ARGV[0] =~ /^-/) { my $a = shift; $op |= LOCK_NB if $a eq '-n'; $op = LOCK_UN if $a eq '-u'; }
my $fd = shift;
open(my $f, '>&=', $fd) or open($f, '<&=', $fd) or exit 66;
exit(flock($f, $op) ? 0 : 1);
PERL
    cat > "$mn/setsid" <<'PERL'
#!/usr/bin/perl
# setsid <program> [arguments]
use POSIX;
if (POSIX::setsid() < 0) { my $p = fork(); if ($p) { waitpid($p, 0); exit($? >> 8); } POSIX::setsid(); }
exec { $ARGV[0] } @ARGV;
exit 127;
PERL
    cat > "$mn/free" <<'SH'
#!/bin/sh
# free -b: the total, and what programs can have without anything being swapped out (free, and cached files not in use).
t=$(/usr/sbin/sysctl -n hw.memsize)
vm_stat | awk -v t="$t" '
  /page size of/ { for (i = 1; i < NF; i++) if ($i == "of") p = $(i + 1) }
  /^Pages (free|inactive|speculative|purgeable):/ { gsub(/[^0-9]/, "", $NF); a += $NF }
  END { a *= p; if (a > t) a = t
        printf "               total        used        free      shared  buff/cache   available\n"
        printf "Mem:    %.0f %.0f %.0f 0 0 %.0f\n", t, t - a, a, a }'
SH
    printf '#!/bin/sh\nexec /usr/sbin/sysctl -n hw.logicalcpu\n' > "$mn/nproc"
    chmod 755 "$mn"/* && : > "$mn/made"
    mv "$mn" "$mt" 2>/dev/null || rm -rf "$mn"
  fi
  PATH="$mt:$PATH"; export PATH
}
MAC=0
[ "$(uname -s)" = Darwin ] && { MAC=1; mac_tools; }

# put <file> <text>: the whole file at once, so a reader never sees half of it.
put() { printf '%s\n' "$2" > "$1.tmp$$" && mv -f "$1.tmp$$" "$1"; }

# conf_raw <key>: the administrator's value, else the user's, else nothing.
conf_raw() {
  for cf in "$ETC/host.conf" "$MINE"; do
    [ -r "$cf" ] || continue
    cv=$(awk -v k="$1" '/^[ \t]*#/ { next }
      { i = index($0, "="); if (!i) next
        n = substr($0, 1, i - 1); x = substr($0, i + 1)
        gsub(/^[ \t]+|[ \t\r]+$/, "", n); gsub(/^[ \t]+|[ \t\r]+$/, "", x)
        if (n == k) r = x }
      END { print r }' "$cf")
    [ -n "$cv" ] && { printf '%s\n' "$cv"; return; }
  done
}

# conf <key> <default>: a number; anything else is the default.
conf() {
  cn=$(conf_raw "$1")
  case "$cn" in ''|*[!0-9.]*|*.*.*|.) cn=$2 ;; esac
  printf '%s\n' "$cn"
}

# Memory in KB: the total, and what is available now (other people's programs count).
mem_total() { free -b | awk '/^Mem:/ { printf "%d\n", $2 / 1024 }'; }
mem_avail() { free -b | awk '/^Mem:/ { printf "%d\n", (NF >= 7 ? $7 : $4) / 1024 }'; }
gb_kb() { awk -v g="$1" 'BEGIN { printf "%d\n", g * 976562.5 }'; }
int() { awk -v g="$1" 'BEGIN { printf "%d\n", g }'; }

# What is always left for the person at that computer.
reserve_kb() {
  r=$(conf memory_reserve_gb -)
  if [ "$r" = - ]; then awk -v t="$(mem_total)" 'BEGIN { r = t / 10; if (r < 1953125) r = 1953125; printf "%d\n", r }'
  else gb_kb "$r"; fi
}

# The most all jobs together may use.
cap_kb() {
  t=$(mem_total); c=$((t - $(reserve_kb)))
  m=$(conf max_memory_gb -)
  if [ "$m" != - ]; then m=$(gb_kb "$m"); [ "$m" -lt "$c" ] && c=$m; fi
  [ "$c" -lt 0 ] && c=0
  printf '%s\n' "$c"
}

# The queue's folder: one an administrator made for everybody, else this account's own.
QSHARED=0
if [ -d "$SHARED" ] && [ -w "$SHARED" ]; then Q=$SHARED; QSHARED=1
else Q="$OWN/queue"; [ -d "$Q" ] || mkdir -p "$Q"; fi
[ -e "$Q/.lock" ] || : > "$Q/.lock"

# with the queue locked: q_lock ... q_unlock. A shared queue's files belong to others, so they are opened for reading only.
q_lock()   { if [ $QSHARED = 1 ]; then exec 9<"$Q/.lock"; else exec 9>>"$Q/.lock"; fi; flock 9; }
q_unlock() { exec 9>&-; }

# held <file>: whether a living supervisor holds that lock file. The system lets go of it when the process ends, however it ends.
held() {
  [ -e "$1" ] || return 1
  if [ -w "$1" ]; then ! ( flock -n 5 ) 5>>"$1"; else ! ( flock -n 5 ) 5<"$1"; fi
}

# tickets: one line each, in the queue's order: number state mem used cores secs started left kind mine
tickets() {
  for t in "$Q"/*.ticket; do
    [ -e "$t" ] || continue
    n=${t##*/}; n=${n%.ticket}
    if ! held "$Q/$n.lock"; then rm -f "$t" "$Q/$n.lock" 2>/dev/null; continue; fi
    m=0; [ -O "$t" ] && m=1
    printf '%s %s %s\n' "$n" "$(cat "$t" 2>/dev/null)" "$m"
  done
}

# The session's keyword: sid on Linux. A Mac's ps does not say, so there the process group stands in for it.
if ps -Ao sid= >/dev/null 2>&1; then SID=sid; else SID=pgid; fi
# members <group>: the living processes of a solver's group and session, and everything they started: an MPI launcher puts each rank in
# a group of its own.
members() {
  ps -Ao pid=,pgid=,$SID=,rss=,ppid=,stat= | awk -v g="$1" '
    $6 !~ /^Z/ { id[++n] = $1; mem[$1] = $4; up[$1] = $5; if ($2 == g || $3 == g) in_[$1] = 1 }
    END { do { more = 0; for (i = 1; i <= n; i++) if (!(id[i] in in_) && (up[id[i]] in in_)) { in_[id[i]] = 1; more = 1 } } while (more)
          for (i = 1; i <= n; i++) if (id[i] in in_) print id[i], mem[id[i]] }'
}
used_kb() { members "$1" | awk '{ s += $2 } END { printf "%d\n", s }'; }

stop_group() {
  case "$1" in ''|0|1|*[!0-9]*) return ;; esac
  sg=$(members "$1" | awk '{ print $1 }')      # known before they lose the parent that says whose they are
  kill -s TERM -- "-$1" 2>/dev/null           # not "kill -TERM --": dash, the sh of Debian and Ubuntu, reads that as a bad option
  i=0
  while [ $i -lt 20 ] && for p in $sg; do kill -0 "$p" 2>/dev/null && break; done; do sleep 0.25; i=$((i + 1)); done
  for p in $sg $(members "$1" | awk '{ print $1 }'); do kill -KILL "$p" 2>/dev/null; done
}

# detach <name> <log> <program> [arguments]: starts a program that outlives this login. Where the account's services do, it is one.
detach() {
  dn=$1 dl=$2; shift 2
  if command -v systemd-run >/dev/null 2>&1 && [ "$(loginctl show-user "$(id -un)" -p Linger --value 2>/dev/null)" = yes ]; then
    [ -n "$XDG_RUNTIME_DIR" ] || export XDG_RUNTIME_DIR="/run/user/$(id -u)"
    systemd-run --user --collect --quiet --unit="circuitrf-$dn" "$@" >/dev/null 2>&1 && return
  fi
  # Every stream of the whole background command is turned away: one left open would hold the connection open with it.
  { setsid "$@"; } </dev/null >"$dl" 2>&1 &
}

# This start of the machine, so a process number from before a restart is never signalled.
boot_id() { if [ $MAC = 1 ]; then /usr/sbin/sysctl -n kern.bootsessionuuid; else cat /proc/sys/kernel/random/boot_id 2>/dev/null || echo -; fi; }

# ours <folder>: whether a folder is one circuitRF made for a run, which is asked before anything is deleted.
ours() { case "${1##*/}" in *[!0-9a-f]*|'') return 1 ;; esac; [ -f "$1/job.conf" ]; }
