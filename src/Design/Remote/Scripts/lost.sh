# circuitRF: a run whose supervisor is gone. Stops what it left running and removes its folder.   sh lost.sh <run folder>
J=$1
[ -f "$J/job.conf" ] || exit 0
. "$J/lib.sh"
ours "$J" || { echo 'not a folder circuitRF made'; exit 1; }
if held "$J/alive"; then
  echo stop >> "$J/orders"
  i=0; while [ $i -lt 120 ]; do case "$(cat "$J/state" 2>/dev/null)" in stopped|ended) break ;; esac; sleep 0.1; i=$((i + 1)); done
  kill "$(cat "$J/pid")" 2>/dev/null
  i=0; while [ $i -lt 30 ] && held "$J/alive"; do sleep 0.1; i=$((i + 1)); done
fi
if [ "$(cat "$J/boot" 2>/dev/null)" = "$(boot_id)" ]; then
  for s in "$J"/steps/*/; do [ -f "$s/group" ] && [ ! -f "$s/code" ] && stop_group "$(cat "$s/group")"; done
fi
rm -rf "$J"
