#!/bin/sh
# circuitRF's supervisor: holds one run on the host, with or without a connection to it.
#   sh supervisor.sh <run folder>
# It waits its turn in the queue, starts each step of the run as a process group of its own, and writes everything that is said
# to files in the run's folder. It takes its orders from the file `orders`, one a line:
#   step <name>    start the step staged in steps/<name>, after those already ordered
#   say <text>     a line for the solver's standard input
#   abort <name>   write an ABORT file in that step's folder, while it runs
#   kill <name>    stop that step, or take it out of those not started yet; the run is kept
#   later          go to the end of the queue
#   need <memory KB> <cores> <seconds> <size>   what the run needs, now that its mesh is made
#   left <seconds> what the run expects still to need
#   end            no more steps: the run is over
#   stop           stop everything: the run is over
# It ends by itself when nobody has connected for unattended_days, and deletes the folder keep_results_days after the last step.
umask 077
J=$1
[ -f "$J/job.conf" ] || exit 64
cd "$J" || exit 64
. "$J/lib.sh"

exec 6>>"$J/alive"
flock -n 6 || exit 0          # another supervisor already holds this run
put boot "$(boot_id)"
put pid "$$"

job() { awk -v k="$1" '{ i = index($0, "="); if (substr($0, 1, i - 1) == k) { print substr($0, i + 1); exit } }' "$J/job.conf"; }
num() { v=$(job "$1"); case "$v" in ''|*[!0-9]*) v=0 ;; esac; printf '%s\n' "$v"; }

KIND=$(job kind); MEM=$(num mem_kb); CORES=$(num cores); SECS=$(num secs); SIZE=$(num size)
N=                # this run's ticket while it has one
STARTED=0         # when it got its place
USED=0 PEAK=0 LEFT=0 RAN=0
DONE=0            # how many orders were taken
WANT=             # the steps ordered and not started, in order
STOP=0 KILL=0 END=0 LATER=0 WD= CUR=
FD8=0

say_state() { put state "$1"; }

ticket() { # ticket <waiting|running>
  umask 022
  put "$Q/$N.ticket" "$1 $MEM $USED $CORES $SECS $STARTED $LEFT $KIND"
  umask 077
}

take_ticket() { # take_ticket <first|last>
  q_lock
  lo=1000000000 hi=1000000000
  for t in "$Q"/*.ticket; do
    [ -e "$t" ] || continue
    n=${t##*/}; n=${n%.ticket}
    [ "$n" -lt "$lo" ] && lo=$n
    [ "$n" -gt "$hi" ] && hi=$n
  done
  if [ "$1" = first ]; then N=$((lo - 1)); else N=$((hi + 1)); fi
  umask 022; : > "$Q/$N.lock"; umask 077
  exec 7>>"$Q/$N.lock"
  flock 7
  ticket waiting
  q_unlock
}

drop_ticket() {
  [ -n "$N" ] || return
  rm -f "$Q/$N.ticket" "$Q/$N.lock"
  exec 7>&-
  N= STARTED=0
}

read_orders() {
  o=$(wc -l < orders)
  while [ "$DONE" -lt "$o" ]; do
    DONE=$((DONE + 1))
    line=$(sed -n "${DONE}p" orders)
    case "$line" in
      'step '*) want=${line#step } others=
                for other in $WANT; do [ "$other" = "$want" ] || others="$others $other"; done
                WANT="$others $want" ;;
      'say '*)  [ $FD8 = 1 ] && printf '%s\n' "${line#say }" >&8 ;;
      'abort '*) [ -n "$WD" ] && [ "$CUR" = "${line#abort }" ] && : > "$J/$WD/ABORT" ;;
      'kill '*) gone=${line#kill }
                if [ "$CUR" = "$gone" ]; then KILL=1
                else
                  others=
                  for other in $WANT; do [ "$other" = "$gone" ] || others="$others $other"; done
                  WANT=$others; rm -f "$J/steps/$gone/ordered"
                fi ;;
      later)    LATER=1 ;;
      'left '*) LEFT=$(int "${line#left }"); [ "$LEFT" -gt 0 ] && LEFT=$(($(now) + LEFT)); [ -n "$N" ] && [ "$STARTED" != 0 ] && ticket running ;;
      'need '*) set -- $line; MEM=$2 CORES=$3 SECS=$4 SIZE=$5; [ -n "$N" ] && if [ "$STARTED" != 0 ]; then ticket running; else ticket waiting; fi ;;
      end)      END=1 ;;
      stop)     STOP=1 ;;
    esac
  done
}

# may_start: with the queue locked, whether this ticket's turn has come. AHEAD is how many wait before it.
may_start() {
  SMALL=0
  [ "$MEM" -gt 0 ] && [ "$MEM" -lt 1953125 ] && [ "$SECS" -gt 0 ] && [ "$SECS" -le 300 ] && SMALL=1
  set -- $(tickets | awk -v me="$N" -v small=$SMALL '
    { n = $1; st = $2; mem = $3; used = $4; cores = $5; secs = $6
      sm = (mem > 0 && mem < 1953125 && secs > 0 && secs <= 300)
      if (st == "running") { if (sm) rs++; else rl++; d = mem > used ? mem : used; dec += d; grow += d - used; rc += cores; if (mem == 0) unk++ }
      else if (n < me) { ahead++; if (sm) as++ } }
    END { print ahead + 0, as + 0, rl + 0, rs + 0, dec + 0, grow + 0, rc + 0, unk + 0 }')
  AHEAD=$1; small_ahead=$2; large=$3; smalls=$4; declared=$5; growth=$6; cores=$7; unknown=$8
  jobs=$(int "$(conf max_jobs 1)"); [ "$jobs" -lt 1 ] && jobs=1
  place=1
  if [ "$large" -ge "$jobs" ] || [ "$AHEAD" -gt 0 ]; then
    place=0
    if [ $SMALL = 1 ] && [ "$small_ahead" = 0 ] && [ "$smalls" -lt "$(int "$(conf max_small_jobs 2)")" ]; then place=1; fi
  fi
  [ $place = 1 ] || return 1
  busy=$((large + smalls))
  # A run whose memory nobody knows runs alone.
  if [ "$MEM" = 0 ] || [ "$unknown" -gt 0 ]; then [ "$busy" = 0 ]; return; fi
  mc=$(int "$(conf max_cores 0)")
  if [ "$mc" -gt 0 ] && [ "$busy" -gt 0 ] && [ $((cores + CORES)) -gt "$mc" ]; then return 1; fi
  [ $((declared + MEM)) -le "$(cap_kb)" ] || return 1
  [ $((MEM + growth + $(reserve_kb))) -le "$(mem_avail)" ]
}

# wait_turn <first|last>: returns 0 with a place, 1 when the run is over.
wait_turn() {
  take_ticket "$1"
  said=
  while :; do
    read_orders
    if [ $STOP = 1 ] || { [ $END = 1 ] && [ -z "$WANT" ]; }; then drop_ticket; return 1; fi
    if [ $LATER = 1 ]; then LATER=0; drop_ticket; take_ticket last; fi
    q_lock
    if may_start; then
      STARTED=$(now); ticket running
      q_unlock; return 0
    fi
    q_unlock
    [ "$said" = "$AHEAD" ] || { said=$AHEAD; say_state "waiting $AHEAD"; }
    sleep 1
  done
}

finish_step() { # finish_step <code> <why>
  FINISHED=$(now); put finished "$FINISHED"
  put "$S/exit" "$1 $2 $PEAK $((FINISHED - T0)) $FINISHED $3"
  RAN=$((RAN + FINISHED - T0))
}

run_step() {
  S="$J/steps/$1"
  [ -f "$S/cmd.sh" ] || return
  CUR=$1
  WD=$(cat "$S/cwd"); [ -n "$WD" ] || WD=.
  mkdir -p "$J/$WD"
  rm -f "$S/exit" "$S/code" "$S/group" "$S/in" "$J/$WD/ABORT"
  : > "$S/out"
  mkfifo "$S/in"; exec 8<>"$S/in"; FD8=1
  T0=$(now); KILL=0; PEAK=0
  floor=$(mem_total | awk '{ f = $1 / 50; if (f > 1953125) f = 1953125; if (f < 131072) f = 131072; printf "%d\n", f }')
  (
    cd "$J/$WD" || exit
    # A circuitRF among them refuses what is larger, once it has the mesh that says so.
    CIRCUITRF_HOST_MEMORY_KB=$(cap_kb) setsid sh "$S/cmd.sh" <&8 >>"$S/out" 2>&1 5>&- 6>&- 7>&- 8>&- 9>&- &
    p=$!
    put "$S/group" "$p"
    # A Mac left alone goes to sleep, with the solver in it. It stays awake for as long as this one runs.
    [ $MAC = 1 ] && { caffeinate -i -w "$p" </dev/null >/dev/null 2>&1 5>&- 6>&- 7>&- 8>&- 9>&- & }
    exec 6>&- 7>&- 8>&-
    wait "$p"; c=$?
    put "$S/code" "$c"
  ) &
  say_state "running $1"
  why=- k=0 detail=
  while [ ! -f "$S/code" ]; do
    sleep 0.5
    read_orders
    k=$((k + 1))
    if [ $STOP = 1 ]; then why=stop
    elif [ $KILL = 1 ]; then why=kill
    elif [ $((k % 2)) = 0 ]; then
      G=$(cat "$S/group" 2>/dev/null)
      [ -n "$G" ] && USED=$(used_kb "$G") && [ "$USED" -gt "$PEAK" ] && PEAK=$USED
      a=$(mem_avail)
      put used "$USED"
      if [ $((k % 10)) = 0 ]; then ticket running; fi
      if [ "$a" -lt "$floor" ]; then why=memory detail="$a $floor"
      elif m=$(conf max_memory_gb -); [ "$m" != - ] && [ "$USED" -gt "$(gb_kb "$m")" ]; then why=memory detail="$USED $(gb_kb "$m")"; fi
      d=$(df -Pk "$J" | awk 'NR == 2 { f = $2 / 20; if (f > 9765625) f = 9765625; if ($4 < f) printf "%d %d\n", $4, f }')
      [ -n "$d" ] && why=disk detail=$d
      u=$(conf unattended_days 3)
      awk -v u="$u" -v c="$(cat contact 2>/dev/null || echo 0)" -v t="$T0" -v n="$(now)" 'BEGIN { if (t > c) c = t; exit !(u > 0 && n - c > u * 86400) }' && why=unattended
    fi
    if [ "$why" != - ]; then
      i=0; while [ $i -lt 20 ] && [ ! -f "$S/group" ]; do sleep 0.1; i=$((i + 1)); done
      stop_group "$(cat "$S/group" 2>/dev/null)"
      i=0; while [ $i -lt 40 ] && [ ! -f "$S/code" ]; do sleep 0.1; i=$((i + 1)); done
    fi
  done
  exec 8>&-; FD8=0
  rm -f "$S/in"
  finish_step "$(cat "$S/code")" "$why" "$detail"
  USED=0 WD= KILL=0 CUR=
  # A step that failed, or was stopped, leaves nothing for the ones after it.
  if [ "$why" != kill ] && { [ "$why" != - ] || [ "$(cat "$S/code")" != 0 ]; }; then
    for other in $WANT; do rm -f "$J/steps/$other/ordered"; done
    WANT=
  fi
  [ "$why" = unattended ] && STOP=1
  # One line for each finished job: what it was, how big, what it took. No name and no path.
  if [ "$why" = - ] && [ "$(cat "$S/code")" = 0 ] && [ -f "$S/counts" ]; then
    printf '%s %s %s %s %s %s\n' "$FINISHED" "$(job what)" "$SIZE" "$CORES" "$PEAK" "$((FINISHED - T0))" >> "$OWN/history"
  fi
}

# Folders whose supervisor ended with the machine are past keeping when their own time is.
sweep() {
  keep=$(conf keep_results_days 7)
  for d in "${J%/*}"/*; do
    [ "$d" != "$J" ] && ours "$d" && ! held "$d/alive" || continue
    f=$(cat "$d/finished" 2>/dev/null || cat "$d/contact" 2>/dev/null || echo 0)
    awk -v k="$keep" -v f="$f" -v n="$(now)" 'BEGIN { exit !(k > 0 && n - f > k * 86400) }' && rm -rf "$d"
  done
}

[ -f orders ] || : > orders
[ -f contact ] || put contact "$(now)"
mkdir -p "$OWN"
sweep
FINISHED=
say_state idle
FIRST=last
while :; do
  read_orders
  [ $STOP = 1 ] && break
  if [ -n "$WANT" ]; then
    if [ -z "$N" ]; then wait_turn $FIRST || break; FIRST=first; [ -n "$WANT" ] || continue; fi
    set -- $WANT; w=$1; shift; WANT=$*
    LEFT=0
    run_step "$w"
    [ $STOP = 1 ] && break
    say_state idle
    continue
  fi
  [ $END = 1 ] && break
  if [ -n "$N" ]; then
    # The queue moves on once a step is done, and never waits for anybody to collect. The place is kept only for the moment a
    # run still being followed needs to send its next step; one that comes later waits first in line.
    [ $(($(now) - ${FINISHED:-0})) -ge "${CIRCUITRF_HOLD_SECONDS:-10}" ] || [ $((${FINISHED:-0} - $(cat contact))) -gt 5 ] && { drop_ticket; say_state parked; }
    sleep 0.25
  else
    sleep 1
  fi
  [ -n "$FINISHED" ] || FINISHED=$(cat contact)
  c=$(cat contact); [ "$c" -gt "$FINISHED" ] || c=$FINISHED
  awk -v k="$(conf keep_results_days 7)" -v f="$c" -v n="$(now)" 'BEGIN { exit !(k > 0 && n - f > k * 86400) }' && { drop_ticket; ours "$J" && rm -rf "$J"; exit 0; }
done
drop_ticket
if [ $STOP = 1 ]; then say_state stopped; else say_state ended; fi
put finished "$(now)"
# The folder goes after its time even if nobody ever asks for it again.
while ours "$J"; do
  awk -v k="$(conf keep_results_days 7)" -v f="$(cat finished 2>/dev/null || echo 0)" -v n="$(now)" 'BEGIN { exit !(k > 0 && n - f > k * 86400) }' && { rm -rf "$J"; exit 0; }
  [ "$(conf keep_results_days 7)" = 0 ] && exit 0
  # Without the lock: this sleep outlives a supervisor that is killed, and the folder's removal waits for the lock to go.
  sleep "${CIRCUITRF_IDLE_SECONDS:-60}" 6>&- 7>&-
done
