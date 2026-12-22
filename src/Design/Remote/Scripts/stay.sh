# circuitRF: whether a program outlives the login that started it.   sh stay.sh begin|look <folder>
# `begin` starts one as a run's supervisor is started; `look`, from a later login, says `stayed` or `ended`, and tidies up.
D=$2
case "$1" in
  begin)
    umask 077
    mkdir -p "$D" && : > "$D/log" || exit 1
    detach "stay-$$" "$D/log" sh -c 'exec 6>>"$1/alive"; flock -n 6; echo $$ > "$1/pid"; exec sleep 120' sh "$D"
    i=0
    while [ $i -lt 50 ]; do [ -f "$D/pid" ] && held "$D/alive" && { echo begun; exit 0; }; sleep 0.1; i=$((i + 1)); done
    echo "a program could not be started: $(tail -n 1 "$D/log")"; exit 1 ;;
  look)
    if held "$D/alive"; then echo stayed; kill "$(cat "$D/pid")" 2>/dev/null; else echo ended; fi
    rm -f "$D/alive" "$D/pid" "$D/log"; rmdir "$D" ;;
esac
