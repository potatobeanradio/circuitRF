# circuitRF: what is on the host for one run.   sh peek.sh <run folder>
J=$1
[ -f "$J/job.conf" ] || { echo none; exit 0; }
cd "$J" || exit 1
. "$J/lib.sh"
put contact "$(now)"
echo "print $(cat print 2>/dev/null)"
if held "$J/alive"; then echo 'alive 1'; else echo 'alive 0'; fi
if [ "$(cat boot 2>/dev/null)" = "$(boot_id)" ]; then echo 'boot 1'; else echo 'boot 0'; fi
echo "state $(cat state 2>/dev/null)"
for p in files/*/.print; do
  [ -f "$p" ] && { d=${p%/.print}; echo "put ${d##*/} $(cat "$p")"; }
done
for s in steps/*/; do
  [ -f "$s/print" ] || continue
  if [ -f "$s/exit" ]; then w="done $(cat "$s/exit")"; elif [ -f "$s/group" ]; then w=running; elif [ -f "$s/ordered" ]; then w=ordered; else w=staged; fi
  n=${s%/}
  echo "step ${n##*/} $(cat "$s/print") $w"
done
