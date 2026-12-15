# circuitRF: a one-resistor circuit, solved by this host's circuitRF.   sh trial.sh <circuitrf>
# The verb is one every release has: an installed program given one it does not know opens its window instead of answering.
# Its result file is this script's output; nothing of it stays here.
D="$OWN/trial-$$"
mkdir -p "$D" || exit 71
trap 'rm -rf "$D"' EXIT
cat > "$D/trial.cnl" <<'CNL'
Vdc:V1 a 0 Vdc=1 V
R:R1 a b R=100 Ohm
R:R2 b 0 R=300 Ohm
analysis DC1 type=dc
CNL
CIRCUITRF_HOSTED=1 "$1" dc "$D/trial.cnl" -o "$D/trial.npy" > "$D/said" 2>&1 </dev/null || { tail -n 5 "$D/said" >&2; exit 1; }
cat "$D/trial.npy"
