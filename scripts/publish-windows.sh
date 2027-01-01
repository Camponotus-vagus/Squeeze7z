#!/usr/bin/env bash
# Publishes the Windows update of a release: waits for the installer that the Windows workflow uploads to the
# GitHub release, signs it for the updater, then adds it to appcast-windows.xml and pushes main.
#
# Usage: scripts/publish-windows.sh VERSION NOTES.md
#   Run on the Mac that has the EdDSA private key in the login Keychain (account "squeeze7z"), after the
#   release v VERSION exists (scripts/release.sh calls it). It can be run again for the same version.

set -euo pipefail

readonly REPO="Camponotus-vagus/Squeeze7z"
readonly KEY_ACCOUNT="squeeze7z"
readonly WORKFLOW="windows.yml"
readonly APPCAST="appcast-windows.xml"
readonly WAIT_SECONDS=3600
readonly POLL_SECONDS=30
if [[ $# -ne 2 ]]; then
    sed -n '2,7p' "${BASH_SOURCE[0]}"
    exit 2
fi
readonly VERSION="$1"
NOTES="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
readonly NOTES
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly REPO_ROOT
cd "${REPO_ROOT}"

log() { echo "==> $*"; }
fail() { echo "error: $*" >&2; exit 1; }

[[ -f "${NOTES}" ]] || fail "no notes file ${NOTES}"
grep -q "^readonly VERSION=\"\${SQUEEZE7Z_VERSION:-${VERSION}}\"" scripts/build-app.sh \
    || fail "scripts/build-app.sh does not have VERSION ${VERSION}"
[[ "$(git branch --show-current)" == "main" ]] || fail "not on main"
[[ -z "$(git status --porcelain)" ]] || fail "the working tree has changes"
git fetch -q origin
[[ "$(git rev-parse HEAD)" == "$(git rev-parse origin/main)" ]] || fail "main and origin/main differ: push first"
gh release view "v${VERSION}" --repo "${REPO}" >/dev/null 2>&1 || fail "no release v${VERSION}"

swift package resolve >/dev/null
readonly SIGN_UPDATE="${REPO_ROOT}/.build/artifacts/sparkle/Sparkle/bin/sign_update"
[[ -x "${SIGN_UPDATE}" ]] || fail "missing ${SIGN_UPDATE}"

WORK="$(mktemp -d -t squeeze7z-windows)"
readonly WORK
trap 'rm -rf "${WORK}"' EXIT

readonly NAME="Squeeze7z-${VERSION}-Setup.exe"

# "SIZE DIGEST" of the installer once it is fully uploaded, nothing before that.
asset_info() {
    gh api "repos/${REPO}/releases/tags/v${VERSION}" \
        --jq ".assets[] | select(.name == \"${NAME}\" and .state == \"uploaded\") | \"\\(.size) \\(.digest)\""
}

# Succeeds when the workflow run of this release failed and no manual run is under way to replace it.
workflow_failed() {
    local release manual
    release="$(gh run list --repo "${REPO}" --workflow "${WORKFLOW}" --event release --limit 20 \
        --json headBranch,status,conclusion,url \
        --jq "[.[] | select(.headBranch == \"v${VERSION}\")][0] // empty | select(.status == \"completed\" and .conclusion != \"success\") | .url")" \
        || return 1
    [[ -n "${release}" ]] || return 1
    manual="$(gh run list --repo "${REPO}" --workflow "${WORKFLOW}" --event workflow_dispatch --limit 10 \
        --json status --jq '[.[] | select(.status != "completed")] | length')" || return 1
    [[ "${manual}" == "0" ]] || return 1
    echo "failed run: ${release}" >&2
}

log "Waiting for ${NAME} in the release v${VERSION}"
start="${SECONDS}"
info=""
while true; do
    info="$(asset_info)" || info=""
    [[ -z "${info}" ]] || break
    if workflow_failed; then
        # The upload may have happened between the two requests.
        info="$(asset_info)" || info=""
        [[ -z "${info}" ]] || break
        fail "the Windows workflow failed for v${VERSION}"
    fi
    elapsed=$((SECONDS - start))
    [[ "${elapsed}" -lt "${WAIT_SECONDS}" ]] || fail "no ${NAME} after $((WAIT_SECONDS / 60)) minutes"
    echo "    not there yet, $((elapsed / 60)) of $((WAIT_SECONDS / 60)) minutes"
    sleep "${POLL_SECONDS}"
done
readonly SIZE="${info%% *}"
readonly DIGEST="${info#* }"

log "Downloading ${NAME}"
gh release download "v${VERSION}" --repo "${REPO}" --pattern "${NAME}" --dir "${WORK}"
readonly SETUP="${WORK}/${NAME}"
[[ -f "${SETUP}" ]] || fail "download of ${NAME} failed"
SHA="$(shasum -a 256 "${SETUP}" | cut -d' ' -f1)"
readonly SHA
[[ "${DIGEST}" == "sha256:${SHA}" ]] || fail "SHA-256 of the download is ${SHA}, GitHub reports ${DIGEST}"

# The wait can be long: take what reached main in the meantime.
git pull -q --ff-only origin main || fail "cannot fast-forward main"
[[ -f "${APPCAST}" ]] || fail "missing ${APPCAST}"

# Nothing to do when the feed already has this version with a signature that fits this file.
listed="$(grep -F "/releases/download/v${VERSION}/${NAME}\"" "${APPCAST}" || true)"
if [[ -n "${listed}" && "${listed}" == *"length=\"${SIZE}\""* ]]; then
    old_signature="$(printf '%s\n' "${listed}" | sed -n 's/.*sparkle:edSignature="\([^"]*\)".*/\1/p')"
    if "${SIGN_UPDATE}" --account "${KEY_ACCOUNT}" --verify "${SETUP}" "${old_signature}" >/dev/null 2>&1; then
        log "Done: ${VERSION} is already in ${APPCAST}"
        exit 0
    fi
fi

log "Signing"
SIGNATURE="$("${SIGN_UPDATE}" --account "${KEY_ACCOUNT}" "${SETUP}")"
readonly SIGNATURE
[[ "${SIGNATURE}" == *"length=\"${SIZE}\""* ]] || fail "unexpected output of sign_update: ${SIGNATURE}"

log "Publishing ${APPCAST}"
python3 -I scripts/appcast.py --windows "${APPCAST}" "${VERSION}" \
    "https://github.com/${REPO}/releases/download/v${VERSION}/${NAME}" "${SIGNATURE}" "${NOTES}"
git add "${APPCAST}"
git commit -q -m "Publish ${VERSION} in the Windows appcast"
if ! git push -q origin main; then
    git reset -q --hard HEAD~1
    fail "push failed; run this script again"
fi
log "Done: Windows update ${VERSION}"
