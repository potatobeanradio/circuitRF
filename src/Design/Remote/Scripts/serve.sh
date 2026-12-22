# circuitRF: one run by the host's own circuitRF, asked through `serve`.   sh serve.sh <requests> <root> <circuitrf> [arguments]
# The requests go in first and then whatever arrives on standard input, which the supervisor keeps open for as long as the run
# is there. Its replies are this step's output, one a line. When the one called "run" has its answer, the server is told that
# nothing more is coming, and ends.
R=$1 ROOT=$2 APP=$3; shift 3
D="${0%/*}/serve.$$"
rm -rf "$D"; mkdir -p "$D" || exit 71
trap 'rm -rf "$D"' EXIT
mkfifo "$D/in"
exec 3<&0
{ cat "$R"; exec cat <&3; } > "$D/in" &
F=$!
{
  "$APP" serve --root "$ROOT" "$@" < "$D/in" 2> "$D/err"
  echo $? > "$D/code"
} | {
  ok=1
  while IFS= read -r line; do
    printf '%s\n' "$line"
    case "$line" in '{"jsonrpc":"2.0","id":"run",'*) ok=0; kill $F 2>/dev/null ;; esac
  done
  kill $F 2>/dev/null
  echo $ok > "$D/ok"
}
wait $F 2>/dev/null
[ "$(cat "$D/ok")" = 0 ] && exit 0
tail -n 20 "$D/err" | sed 's/^/serve: /'
c=$(cat "$D/code" 2>/dev/null); [ "${c:-0}" = 0 ] && c=70
exit "$c"
