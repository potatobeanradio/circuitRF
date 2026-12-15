# circuitRF: which circuitRF this host has.   sh app.sh <the version asked from>
# Prints `app <version> <path>` for the first that answers, or `named <path>` when the one named in the limits does not.
V=$1
try() {
  [ -n "$1" ] && [ -f "$1" ] && [ -x "$1" ] || return 1
  v=$("$1" --version </dev/null 2>/dev/null | tail -n 1)
  case "$v" in [0-9]*) printf 'app %s %s\n' "$v" "$1"; exit 0 ;; esac
  return 1
}
n=$(conf_raw circuitrf)
case "$n" in '~/'*) n="$HOME${n#?}" ;; esac
if [ -n "$n" ]; then try "$n"; echo "named $n"; exit 0; fi
try "$OWN/app/$V/circuitRF"
try "$OWN/app/$V/circuitRF.app/Contents/MacOS/circuitRF"
try "${XDG_DATA_HOME:-$HOME/.local/share}/circuitRF/current/circuitRF"
try "$HOME/.local/bin/circuitrf"
try "$HOME/Applications/circuitRF.app/Contents/MacOS/circuitRF"
try "$CIRCUITRF_ROOT/usr/bin/circuitrf"
try "$CIRCUITRF_ROOT/opt/circuitrf/circuitRF"
try "$CIRCUITRF_ROOT/Applications/circuitRF.app/Contents/MacOS/circuitRF"
case "$SHELL" in */bash|*/zsh|*/ksh) s=$SHELL ;; *) s=sh ;; esac
try "$("$s" -lc 'command -v circuitrf' </dev/null 2>/dev/null | tail -n 1)"
# The newest first: a version's folder is named after it and holds no line end.
L=$(ls -1t "$OWN/app" 2>/dev/null)
while IFS= read -r a; do
  [ -n "$a" ] || continue
  try "$OWN/app/$a/circuitRF"
  try "$OWN/app/$a/circuitRF.app/Contents/MacOS/circuitRF"
done <<LIST
$L
LIST
exit 0
