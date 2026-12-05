#!/usr/bin/env bash
# P4.5 HTTP proofs against a running WebApi (single node is enough for these;
# double-complete still exercises CAS). Multi-node: set BASE_A and BASE_B.
set -euo pipefail

BASE="${BASE:-http://localhost:5073}"
BASE_A="${BASE_A:-$BASE}"
BASE_B="${BASE_B:-$BASE}"

PASS=0
FAIL=0

ok() { echo "  PASS: $*"; PASS=$((PASS + 1)); }
bad() { echo "  FAIL: $*"; FAIL=$((FAIL + 1)); }

need_jq() {
  if ! command -v jq >/dev/null 2>&1; then
    echo "jq is required (brew install jq / apt install jq)"
    exit 1
  fi
}

need_jq

echo "=== D16 Happy path (${BASE_A}) ==="
INIT=$(curl -sf -X POST "$BASE_A/api/uploads/initiate" \
  -F "fileName=proof-happy.bin" \
  -F "totalSize=12" \
  -F "chunkSize=8")
UPLOAD_ID=$(echo "$INIT" | jq -r .uploadId)
TOTAL=$(echo "$INIT" | jq -r .totalChunks)
echo "  uploadId=$UPLOAD_ID totalChunks=$TOTAL"

# two chunks: 8 + 4 bytes
printf '12345678' | curl -sf -X PUT "$BASE_A/api/uploads/$UPLOAD_ID/chunk/0" -H 'Content-Type: application/octet-stream' --data-binary @- >/dev/null
printf 'ABCD' | curl -sf -X PUT "$BASE_A/api/uploads/$UPLOAD_ID/chunk/1" -H 'Content-Type: application/octet-stream' --data-binary @- >/dev/null

STATUS=$(curl -sf "$BASE_A/api/uploads/$UPLOAD_ID/status")
RC=$(echo "$STATUS" | jq -r .receivedCount)
if [[ "$RC" == "2" ]]; then ok "status receivedCount=2"; else bad "status receivedCount=$RC expected 2"; fi

wait_for_completed() {
  local id="$1" status
  for ((attempt=0; attempt<80; attempt++)); do
    status=$(curl -sf "$BASE_B/api/uploads/$id/status" | jq -r .status)
    [[ "$status" == "Completed" ]] && return 0
    [[ "$status" == "Failed" || "$status" == "Expired" ]] && break
    sleep 0.25
  done
  echo "  last status=$status for $id"
  return 1
}

curl -sf -X POST "$BASE_A/api/uploads/$UPLOAD_ID/complete" >/dev/null
if wait_for_completed "$UPLOAD_ID"; then
  ok "completed on A and visible on B"
else
  bad "completion did not reach B"
fi

echo "=== D10 Idempotent PUT ==="
INIT2=$(curl -sf -X POST "$BASE_A/api/uploads/initiate" \
  -F "fileName=proof-idemp.bin" \
  -F "totalSize=4" \
  -F "chunkSize=4")
ID2=$(echo "$INIT2" | jq -r .uploadId)
printf 'WXYZ' | curl -sf -X PUT "$BASE_A/api/uploads/$ID2/chunk/0" -H 'Content-Type: application/octet-stream' --data-binary @- >/dev/null
R1=$(curl -sf -X PUT "$BASE_A/api/uploads/$ID2/chunk/0" -H 'Content-Type: application/octet-stream' --data-binary @<(printf 'WXYZ'))
IDEMP=$(echo "$R1" | jq -r .idempotent)
if [[ "$IDEMP" == "true" ]]; then ok "second PUT idempotent=true"; else bad "idempotent=$IDEMP body=$R1"; fi
curl -sf -X POST "$BASE_A/api/uploads/$ID2/complete" >/dev/null
if wait_for_completed "$ID2"; then ok "idempotent session completed"; else bad "idempotent session did not complete"; fi

echo "=== D17 Double complete (parallel against A and B) ==="
INIT3=$(curl -sf -X POST "$BASE_A/api/uploads/initiate" \
  -F "fileName=proof-double.bin" \
  -F "totalSize=4" \
  -F "chunkSize=4")
ID3=$(echo "$INIT3" | jq -r .uploadId)
printf 'ZZZZ' | curl -sf -X PUT "$BASE_A/api/uploads/$ID3/chunk/0" -H 'Content-Type: application/octet-stream' --data-binary @- >/dev/null

# One request must acquire the complete lease. A concurrent caller can see 202 or 200.
PROOF_TMP=$(mktemp -d)
trap 'rm -rf "$PROOF_TMP"' EXIT
curl -s -o "$PROOF_TMP/a.json" -w "%{http_code}" -X POST "$BASE_A/api/uploads/$ID3/complete" >"$PROOF_TMP/a.code" &
PID_A=$!
curl -s -o "$PROOF_TMP/b.json" -w "%{http_code}" -X POST "$BASE_B/api/uploads/$ID3/complete" >"$PROOF_TMP/b.code" &
PID_B=$!
wait "$PID_A" "$PID_B"
CODE_A=$(cat "$PROOF_TMP/a.code")
CODE_B=$(cat "$PROOF_TMP/b.code")
case "$CODE_A:$CODE_B" in
  202:202|202:200|200:202) ok "concurrent complete returned $CODE_A and $CODE_B" ;;
  *) bad "unexpected complete responses $CODE_A and $CODE_B" ;;
esac
if wait_for_completed "$ID3"; then ok "parallel complete settled"; else bad "parallel complete did not settle"; fi

echo "=== D14 Health readiness ==="
LIVE=$(curl -sf "$BASE_A/health/live" | jq -r .status)
READY=$(curl -sf "$BASE_A/health/ready" | jq -r .status)
if [[ "$LIVE" == "Healthy" ]]; then ok "/health/live Healthy"; else bad "live=$LIVE"; fi
if [[ "$READY" == "Healthy" ]]; then ok "/health/ready Healthy"; else bad "ready=$READY"; fi

echo ""
echo "Results: PASS=$PASS FAIL=$FAIL"
if [[ "$FAIL" -gt 0 ]]; then exit 1; fi
