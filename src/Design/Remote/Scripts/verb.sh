# circuitRF: one command of the host's circuitRF, its printed result kept apart from what it says as it goes.
#   sh verb.sh <file for the result> <program> [arguments]
# This step's output is what the command says while it runs (its standard error).
O=$1; shift
exec "$@" > "$O" < /dev/null
