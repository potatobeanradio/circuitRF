# circuitRF: this account's runs on the host, one block each.   sh runs.sh <work folder>
for d in "$1"/*; do
  ours "$d" || continue
  a=0; held "$d/alive" && a=1
  echo "run ${d##*/} $a $(cat "$d/created" 2>/dev/null || echo 0) $(cat "$d/finished" 2>/dev/null || echo 0) $([ "$(cat "$d/boot" 2>/dev/null)" = "$(boot_id)" ] && echo 1 || echo 0)"
  echo "state $(cat "$d/state" 2>/dev/null)"
  sed 's/^/job /' "$d/job.conf"
  for s in "$d"/steps/*/; do [ -f "$s/exit" ] && { n=${s%/}; echo "step ${n##*/} $(cat "$s/exit")"; }; done
done
