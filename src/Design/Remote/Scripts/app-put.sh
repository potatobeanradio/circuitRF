# circuitRF: puts a release's archive, read from standard input, in this account.   sh -c <this> sh <version>
# The computer's own installation is not touched. The two newest of these copies are kept, and any that a run is using.
umask 022
A="$HOME/.circuitrf/app"
P="$A/.part-$$"
mkdir -p "$A" && mkdir "$P" || exit 1
trap 'rm -rf "$P"' EXIT
tar -xzf - -C "$P" || exit 1
for d in "$P"/*/app-*; do D=$d; done
[ -x "$D/circuitRF" ] || { echo "there is no circuitRF in the archive" >&2; exit 1; }
v=$("$D/circuitRF" --version </dev/null 2>"$P/said" | tail -n 1)
[ "$v" = "$1" ] || { echo "it does not start there: $(tail -n 3 "$P/said")" >&2; exit 1; }
rm -rf "$A/$1"
mv "$D" "$A/$1" && touch "$A/$1" || exit 1
n=0
ls -1t "$A" | while IFS= read -r o; do
  n=$((n+1))
  [ $n -le 2 ] && continue
  ps -eo args 2>/dev/null | grep -F "$A/$o/" | grep -qv grep || rm -rf "$A/${o:?}"
done
echo "in $A/$1"
