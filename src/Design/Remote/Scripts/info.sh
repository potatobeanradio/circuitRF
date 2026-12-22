# circuitRF: one look at the host, as `name value` lines.   sh info.sh
echo "home $HOME"
echo "user $(id -un)"
echo "system $(uname -s) $(uname -m)"
for t in flock setsid free awk tar df ps mkfifo; do command -v $t >/dev/null 2>&1 || echo "missing $t"; done
grep -E '^(physical id|core id|processor)' /proc/cpuinfo 2>/dev/null | sed 's/^/cpu /'
[ $MAC = 1 ] && echo "physical $(/usr/sbin/sysctl -n hw.physicalcpu)"
echo "logical $(nproc 2>/dev/null)"
for f in "$ETC/host.conf" "$MINE"; do
  w=user; [ "$f" = "$MINE" ] || w=admin
  echo "file $w $f"
  [ -r "$f" ] && sed "s/^/$w /" "$f"
done
if command -v free >/dev/null 2>&1; then
  echo "memory $(mem_total) $(mem_avail) $(cap_kb) $(reserve_kb)"
fi
w=$(conf_raw work_folder); [ -n "$w" ] || w='~/.circuitrf/runs'
case "$w" in '~'|'~/'*) w="$HOME${w#?}" ;; esac
echo "work $w"
mkdir -p "$w" 2>/dev/null && chmod 700 "$w" 2>/dev/null
if [ -d "$w" ] && ( : > "$w/.try$$" ) 2>/dev/null; then rm -f "$w/.try$$"; echo 'writable 1'; else echo 'writable 0'; fi
df -Pk "$w" 2>/dev/null | awk 'NR == 2 { print "disk", $2, $4 }'
echo "linger $(loginctl show-user "$(id -un)" -p Linger --value 2>/dev/null)"
echo "queue $QSHARED $Q"
echo "clock $(now)"
if command -v flock >/dev/null 2>&1; then
  q_lock; tickets | sed 's/^/ticket /'; q_unlock
fi
tail -n 200 "$OWN/history" 2>/dev/null | sed 's/^/past /'
