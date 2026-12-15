# circuitRF: starts the supervisor of a run so that it outlives this login.   sh launch.sh <run folder>
J=$1
. "$J/lib.sh"
held "$J/alive" && { echo started; exit 0; }
: > "$J/orders"               # a new supervisor takes no order given to an earlier one
rm -f "$J/state" "$J"/steps/*/ordered
command -v flock >/dev/null 2>&1 && command -v setsid >/dev/null 2>&1 || { echo 'missing flock or setsid (the util-linux package)'; exit 1; }
detach "${J##*/}-$$" "$J/supervisor.log" sh "$J/supervisor.sh" "$J"
i=0
while [ $i -lt 50 ]; do
  [ -f "$J/state" ] && held "$J/alive" && { echo started; exit 0; }
  sleep 0.1; i=$((i + 1))
done
echo "the supervisor did not start: $(tail -n 1 "$J/supervisor.log" 2>/dev/null)"
exit 1
