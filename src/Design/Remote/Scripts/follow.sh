# circuitRF: what a run on the host says, as it says it.
#   sh follow.sh <run folder> <step> [<file> <bytes already read>]...
# Each file is named from the run's folder. Printed, over and over:
#   H <time> <used KB> <state>     the run is there, and what it is doing
#   D <file number> <bytes>        then exactly that many bytes of the file
#   X <code> <why> <peak KB> <seconds> <time> <detail>   the step ended, after its last bytes
#   L                              no supervisor holds the run any more
J=$1 STEP=$2
shift 2
cd "$J" 2>/dev/null || { echo G; exit 0; }
. "$J/lib.sh"
n=0
while [ $# -gt 1 ]; do
  n=$((n + 1)); eval "f$n=\$1 o$n=\$2"; shift 2
done
quiet=0 last= missing=0
while :; do
  put contact "$(now)" 2>/dev/null || { echo G; exit 0; }
  # Asked before the files are read, so a step that has ended has said everything that is read below.
  over=; [ -f "steps/$STEP/exit" ] && over=$(cat "steps/$STEP/exit")
  i=1
  while [ $i -le $n ]; do
    eval "f=\$f$i o=\$o$i"
    size=0; [ -f "$f" ] && size=$(wc -c < "$f")
    while [ "$size" -gt "$o" ]; do
      b=$((size - o)); [ $b -gt 1048576 ] && b=1048576
      echo "D $i $b"
      tail -c "+$((o + 1))" "$f" | head -c "$b"
      o=$((o + b)); quiet=0
    done
    eval "o$i=$((o + 0))"
    i=$((i + 1))
  done
  [ -n "$over" ] && { echo "X $over"; exit 0; }
  st=$(cat state 2>/dev/null)
  if [ "$st" != "$last" ] || [ $quiet -ge 4 ]; then echo "H $(now) $(cat used 2>/dev/null || echo 0) $st"; last=$st quiet=0; fi
  quiet=$((quiet + 1))
  if held "$J/alive"; then missing=0; else missing=$((missing + 1)); [ $missing -ge 4 ] && { echo L; exit 0; }; fi
  sleep 0.5
done
