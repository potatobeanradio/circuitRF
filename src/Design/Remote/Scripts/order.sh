# circuitRF: gives a run's supervisor one order.   sh order.sh <run folder> <number> <order> [<step>]
# The number makes an order that is sent again, after a lost connection, the same order.
J=$1
[ -f "$J/job.conf" ] || exit 3
# A step started again asks its questions again: the answers its last start was given are forgotten.
case "$3" in 'step '*) grep -v "^say-${3#step }-" "$J/sent" > "$J/sent.tmp" 2>/dev/null; [ -f "$J/sent.tmp" ] && mv -f "$J/sent.tmp" "$J/sent" ;; esac
grep -qx -e "$2" "$J/sent" 2>/dev/null && exit 0
printf '%s\n' "$2" >> "$J/sent"
printf '%s\n' "$3" >> "$J/orders"
[ -z "$4" ] || : > "$J/steps/$4/ordered"
