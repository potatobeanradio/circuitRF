# --- What every release script shares: the release key, and uploading to GitHub -----------------
#
# Sourced by packaging/sign-release.sh and by a plugin's own release script in its own repository
# (circuitrf-snp2le's tools/release.sh). It builds, signs and publishes nothing by itself.

# The private half of the release key, into KEY: CRF_RELEASE_KEY, else a prompt, else "skip".
crf_ask_release_key() {
    local default_key="${HOME}/keys/circuitrf-release.pem"
    KEY="${CRF_RELEASE_KEY:-}"
    if [ -z "$KEY" ]; then
        if [ -t 0 ]; then
            echo ""
            printf 'Private key [%s, or "skip"]: ' "$default_key"
            # `|| KEY=skip` because `set -e` would otherwise make a Ctrl-D here exit the script silently,
            # mid-run, with no line of output saying why.
            read -r KEY || KEY="skip"
            [ -n "$KEY" ] || KEY="$default_key"
        else
            # Not a terminal and nothing in the environment: prompting would block a script forever.
            KEY="skip"
        fi
    fi
    KEY="${KEY/#\~/$HOME}"
}

# Whether gh can be used, saying why not.
crf_gh_ready() {
    if ! command -v gh >/dev/null 2>&1; then
        echo ""
        echo "  (The GitHub CLI 'gh' is not installed, so the release was not created.)"
        return 1
    fi
    if ! gh auth status >/dev/null 2>&1; then
        echo ""
        echo "  ('gh' is installed but not logged in - run 'gh auth login'. Release not created.)"
        return 1
    fi
}

crf_human_size() {
    awk -v b="$1" 'BEGIN {
        split("B KiB MiB GiB", u, " "); i = 1
        while (b >= 1024 && i < 4) { b /= 1024; i++ }
        printf (i == 1 ? "%d %s" : "%.1f %s"), b, u[i]
    }'
}

# crf_upload_assets <owner/repository> <tag> <file>...
# Uploads each file to that release, then compares what is on the release against what is on disk, by
# name AND byte size. An upload that reported success and truncated is the one failure this catches
# and a count never would. Fails when anything is not there exactly; re-running is safe (--clobber).
crf_upload_assets() {
    local repo="$1" tag="$2"; shift 2
    local total=$# i=0 failed=0 bad=0 f n want got start
    echo ""
    for f in "$@"; do
        i=$((i + 1))
        start=$SECONDS
        printf '[%2d/%d] %-46s %10s  ' "$i" "$total" "$(basename "$f")" "$(crf_human_size "$(wc -c < "$f")")"
        if gh release upload "$tag" "$f" -R "$repo" --clobber >/dev/null 2>&1; then
            printf 'OK %ds\n' "$((SECONDS - start))"
        else
            printf 'FAILED\n'
            failed=$((failed + 1))
        fi
    done

    echo ""
    echo "Uploaded $((total - failed))/${total}."

    for f in "$@"; do
        n="$(basename "$f")"
        want="$(wc -c < "$f" | tr -d ' ')"
        got="$(gh release view "$tag" -R "$repo" --json assets \
               -q ".assets[] | select(.name==\"${n}\") | .size" 2>/dev/null || true)"
        if [ "$got" != "$want" ]; then
            echo "  MISMATCH ${n}: local ${want} bytes, release '${got:-absent}'"
            bad=$((bad + 1))
        fi
    done

    if [ "$failed" -eq 0 ] && [ "$bad" -eq 0 ]; then
        echo "  All ${total} verified on the release, name and byte size."
        return 0
    fi
    echo ""
    echo "  ${failed} upload(s) failed and ${bad} did not match. Re-run to retry;"
    echo "  --clobber replaces an asset rather than duplicating it. DO NOT publish until clean."
    return 1
}
