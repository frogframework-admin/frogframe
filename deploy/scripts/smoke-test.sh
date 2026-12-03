#!/usr/bin/env bash
# ==============================================================================
# FrogFrame smoke test: checks a running instance after a deployment.
#
#   smoke-test.sh <base-url> [user] [password]
#
# Always:
#  1. GET /health/live answers 200 (waits up to SMOKE_TIMEOUT seconds, default 300, for the app to start)
#  2. GET /health/ready answers 200 (database and storage reachable, migrations applied)
#  3. GET /login answers 200 (the UI is served)
#  4. The API refuses anonymous callers: GET /api/auth/me without a token answers 401
#
# With user and password (arguments 2 and 3, or SMOKE_USER / SMOKE_PASSWORD):
#  5. POST /api/auth/login returns an access token, and GET /api/auth/me answers 200 with it
#
# Business flows (opt-in, see docs/guides/release.md#business-flow-smoke-tests). Run them against a dedicated
# smoke-test tenant: they create documents. "{run}" in a JSON payload is replaced by a unique id for this run.
#  6. DocType CRUD         SMOKE_DOCTYPE, SMOKE_CREATE_JSON, [SMOKE_UPDATE_JSON], [SMOKE_CRUD_DELETE=1]
#     create -> read -> list -> update (If-Match) -> stale update rejected (409) -> delete -> read answers 404
#  7. Workflow transition  SMOKE_WORKFLOW_DOCTYPE, SMOKE_WORKFLOW_CREATE_JSON, SMOKE_WORKFLOW_ACTION,
#                          [SMOKE_WORKFLOW_EXPECT_STATE], [SMOKE_WORKFLOW_CLEANUP_ACTION]
#     create -> action moves workflow_state (to the expected state) -> audit trail records it -> unknown action is a 4xx
#  8. Tenant boundary      SMOKE_OTHER_USER, SMOKE_OTHER_PASSWORD (an account in ANOTHER tenant; needs step 6)
#     the other tenant cannot read, list, change or delete the step-6 document, also not with X-Tenant-ID set to the
#     first tenant, and the document is unchanged afterwards
#
# Exit code 0 = all checks passed. Needs curl and python3.
# ==============================================================================
set -euo pipefail

BASE_URL="${1:?Usage: smoke-test.sh <base-url> [user] [password]}"
BASE_URL="${BASE_URL%/}"
USER_NAME="${2:-${SMOKE_USER:-}}"
PASSWORD="${3:-${SMOKE_PASSWORD:-}}"
TIMEOUT="${SMOKE_TIMEOUT:-300}"
RUN_ID="${SMOKE_RUN_ID:-$(date -u +%Y%m%d%H%M%S)-$$}"

DOCTYPE="${SMOKE_DOCTYPE:-}"
CREATE_JSON="${SMOKE_CREATE_JSON:-}"
UPDATE_JSON="${SMOKE_UPDATE_JSON:-}"
CRUD_DELETE="${SMOKE_CRUD_DELETE:-1}"
WF_DOCTYPE="${SMOKE_WORKFLOW_DOCTYPE:-}"
WF_CREATE_JSON="${SMOKE_WORKFLOW_CREATE_JSON:-}"
WF_ACTION="${SMOKE_WORKFLOW_ACTION:-}"
WF_EXPECT_STATE="${SMOKE_WORKFLOW_EXPECT_STATE:-}"
WF_CLEANUP_ACTION="${SMOKE_WORKFLOW_CLEANUP_ACTION:-}"
OTHER_USER="${SMOKE_OTHER_USER:-}"
OTHER_PASSWORD="${SMOKE_OTHER_PASSWORD:-}"

TMP="$(mktemp -d)"
TOKEN=""
CRUD_NAME=""      # set while the CRUD document exists (cleanup on failure)
WF_NAME=""        # set while the workflow document exists

log() { echo "[smoke] $*"; }
fail() { echo "[smoke] FAILED: $*" >&2; exit 1; }
status() { local code; code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 "$@") || true; echo "${code:-000}"; }

# api METHOD PATH [TOKEN] [JSON_BODY] [extra curl args...] -> prints the status code; the body is in $TMP/body
api() {
  local method="$1" path="$2" token="${3:-}" data="${4:-}"
  if [ $# -ge 4 ]; then shift 4; else shift $#; fi
  local args=(-s -o "$TMP/body" -w '%{http_code}' --max-time 20 -X "$method" "$BASE_URL$path")
  [ -n "$token" ] && args+=(-H "Authorization: Bearer $token")
  [ -n "$data" ] && args+=(-H 'Content-Type: application/json' --data-binary "$data")
  args+=("$@")
  local code
  code=$(curl "${args[@]}") || code=000
  echo "${code:-000}"
}
body() { head -c 300 "$TMP/body" 2>/dev/null || true; }

# field NAME: prints a top-level field of the JSON response body ("" when missing or not JSON).
field() {
  python3 -c 'import json,sys
try:
    v = json.load(open(sys.argv[1])).get(sys.argv[2])
    print("" if v is None else (json.dumps(v) if isinstance(v, (dict, list)) else str(v).lower() if isinstance(v, bool) else v))
except Exception:
    print("")' "$TMP/body" "$1"
}
json_str() { python3 -c 'import json,sys;print(json.dumps(sys.argv[1]))' "$1"; }
urlenc() { python3 -c 'import sys,urllib.parse;print(urllib.parse.quote(sys.argv[1], safe=""))' "$1"; }
# render JSON: replaces {run} and checks the result is a JSON object.
render() {
  python3 -c 'import json,sys
text = sys.argv[1].replace("{run}", sys.argv[2])
obj = json.loads(text)
assert isinstance(obj, dict), "payload must be a JSON object"
print(json.dumps(obj))' "$1" "$RUN_ID" || fail "invalid JSON payload: $1"
}

login() {
  local user="$1" pass="$2" resp token
  resp=$(curl -s --max-time 15 -X POST "$BASE_URL/api/auth/login" -H 'Content-Type: application/json' \
    -d "{\"userName\":$(json_str "$user"),\"password\":$(json_str "$pass")}") || fail "login request for $user failed"
  token=$(printf '%s' "$resp" | python3 -c 'import json,sys
try: print(json.load(sys.stdin).get("accessToken",""))
except Exception: print("")')
  [ -n "$token" ] || fail "login of $user did not return an access token (response: ${resp:0:200})"
  echo "$token"
}

# me TOKEN: prints the tenant id of the signed-in account.
tenant_of() {
  local code
  code=$(api GET /api/auth/me "$1")
  [ "$code" = 200 ] || fail "/api/auth/me answered $code"
  field tenantId
}

# Removes documents left behind when a check failed half-way (best effort, never fails the run).
cleanup() {
  local rc=$?
  set +e
  if [ -n "$TOKEN" ]; then
    for pair in "$DOCTYPE:$CRUD_NAME" "$WF_DOCTYPE:$WF_NAME"; do
      local dt="${pair%%:*}" nm="${pair#*:}"
      [ -n "$dt" ] && [ -n "$nm" ] || continue
      local path="/api/data/$(urlenc "$dt")/$(urlenc "$nm")"
      if [ "$(api GET "$path" "$TOKEN")" = 200 ]; then
        local v; v=$(field version)
        local code; code=$(api DELETE "$path" "$TOKEN" "" -H "If-Match: \"$v\"")
        if [ "$code" = 204 ]; then log "cleanup: deleted $dt $nm"; else log "cleanup: $dt $nm left in place (DELETE answered $code)"; fi
      fi
    done
  fi
  rm -rf "$TMP"
  exit $rc
}
trap cleanup EXIT

wait_for() {
  local path="$1" deadline=$((SECONDS + TIMEOUT)) code
  while true; do
    code=$(status "$BASE_URL$path")
    [ "$code" = 200 ] && { log "$path: 200"; return 0; }
    [ $SECONDS -ge $deadline ] && fail "$path answered $code for ${TIMEOUT}s"
    sleep 3
  done
}

# ---------- 1-4: health, UI, anonymous access ----------
wait_for /health/live
wait_for /health/ready

code=$(status "$BASE_URL/login")
[ "$code" = 200 ] || fail "/login answered $code"
log "/login: 200"

code=$(api GET /api/auth/me)
[ "$code" = 401 ] || fail "anonymous GET /api/auth/me answered $code, expected 401"
log "anonymous /api/auth/me: 401"

# ---------- 5: sign-in ----------
if [ -z "$USER_NAME" ]; then
  if [ -n "$DOCTYPE$WF_DOCTYPE$OTHER_USER" ]; then fail "business-flow checks need a user and password (arguments 2 and 3 or SMOKE_USER / SMOKE_PASSWORD)"; fi
  log "all checks passed for $BASE_URL (no user given: sign-in and business flows skipped)"
  exit 0
fi

TOKEN=$(login "$USER_NAME" "$PASSWORD")
log "login: token received"
TENANT=$(tenant_of "$TOKEN")
log "/api/auth/me: 200 (tenant ${TENANT:-?})"

# ---------- 6: DocType CRUD ----------
if [ -n "$DOCTYPE" ]; then
  [ -n "$CREATE_JSON" ] || fail "SMOKE_DOCTYPE is set but SMOKE_CREATE_JSON is empty"
  DT=$(urlenc "$DOCTYPE")

  code=$(api GET "/api/data/$DT")
  [ "$code" = 401 ] || fail "anonymous GET /api/data/$DOCTYPE answered $code, expected 401"

  code=$(api POST "/api/data/$DT" "$TOKEN" "$(render "$CREATE_JSON")")
  [ "$code" = 201 ] || fail "create $DOCTYPE answered $code: $(body)"
  CRUD_NAME=$(field name); VERSION=$(field version)
  [ -n "$CRUD_NAME" ] || fail "create $DOCTYPE returned no name: $(body)"
  DOC="/api/data/$DT/$(urlenc "$CRUD_NAME")"
  log "crud: created $DOCTYPE $CRUD_NAME (version $VERSION)"

  code=$(api GET "$DOC" "$TOKEN")
  [ "$code" = 200 ] || fail "read $DOCTYPE $CRUD_NAME answered $code: $(body)"
  [ "$(field name)" = "$CRUD_NAME" ] || fail "read returned another document: $(body)"
  log "crud: read 200"

  filters=$(python3 -c 'import json,sys;print(json.dumps([["name","=",sys.argv[1]]]))' "$CRUD_NAME")
  code=$(api GET "/api/data/$DT?filters=$(urlenc "$filters")" "$TOKEN")
  [ "$code" = 200 ] || fail "list $DOCTYPE answered $code: $(body)"
  python3 -c 'import json,sys
items = json.load(open(sys.argv[1])).get("items", [])
sys.exit(0 if any(i.get("name") == sys.argv[2] for i in items) else 1)' "$TMP/body" "$CRUD_NAME" \
    || fail "list $DOCTYPE does not contain $CRUD_NAME: $(body)"
  log "crud: list contains the document"

  if [ -n "$UPDATE_JSON" ]; then
    update=$(render "$UPDATE_JSON")
    code=$(api PATCH "$DOC" "$TOKEN" "$update" -H "If-Match: \"$VERSION\"")
    [ "$code" = 200 ] || fail "update $DOCTYPE $CRUD_NAME answered $code: $(body)"
    NEW_VERSION=$(field version)
    [ "$NEW_VERSION" -gt "$VERSION" ] 2>/dev/null || fail "update did not raise the version ($VERSION -> $NEW_VERSION)"
    python3 -c 'import json,sys
doc = json.load(open(sys.argv[1])); want = json.loads(sys.argv[2])
bad = [k for k, v in want.items() if doc.get(k) != v]
sys.exit("fields not updated: " + ", ".join(bad) if bad else 0)' "$TMP/body" "$update" || fail "update response does not show the new values: $(body)"
    log "crud: update 200 (version $VERSION -> $NEW_VERSION)"

    code=$(api PATCH "$DOC" "$TOKEN" "$update" -H "If-Match: \"$VERSION\"")
    [ "$code" = 409 ] || fail "update with a stale If-Match answered $code, expected 409: $(body)"
    log "crud: stale update rejected (409)"
    VERSION="$NEW_VERSION"
  fi
fi

# ---------- 8: tenant boundary (uses the step-6 document) ----------
if [ -n "$OTHER_USER" ]; then
  [ -n "$CRUD_NAME" ] || fail "SMOKE_OTHER_USER needs the CRUD check (SMOKE_DOCTYPE, SMOKE_CREATE_JSON) to have a document to probe"
  OTHER_TOKEN=$(login "$OTHER_USER" "$OTHER_PASSWORD")
  OTHER_TENANT=$(tenant_of "$OTHER_TOKEN")
  [ -n "$TENANT" ] && [ -n "$OTHER_TENANT" ] || fail "could not read the tenants of the two smoke accounts"
  [ "$TENANT" != "$OTHER_TENANT" ] || fail "SMOKE_OTHER_USER is in the same tenant ($TENANT): use an account of another tenant"
  log "tenant: second account signed in (tenant $OTHER_TENANT)"

  denied() { [ "$1" = 403 ] || [ "$1" = 404 ]; }
  code=$(api GET "$DOC" "$OTHER_TOKEN");                                  denied "$code" || fail "tenant $OTHER_TENANT read $DOCTYPE $CRUD_NAME of tenant $TENANT (HTTP $code)"
  code=$(api GET "$DOC" "$OTHER_TOKEN" "" -H "X-Tenant-ID: $TENANT");      denied "$code" || fail "X-Tenant-ID header let tenant $OTHER_TENANT read tenant $TENANT's document (HTTP $code)"
  probe_body="${update:-}"; [ -n "$probe_body" ] || probe_body='{}'
  code=$(api PATCH "$DOC" "$OTHER_TOKEN" "$probe_body" -H "If-Match: \"$VERSION\"");  denied "$code" || fail "tenant $OTHER_TENANT could update tenant $TENANT's document (HTTP $code)"
  code=$(api DELETE "$DOC" "$OTHER_TOKEN" "" -H "If-Match: \"$VERSION\""); denied "$code" || fail "tenant $OTHER_TENANT could delete tenant $TENANT's document (HTTP $code)"
  code=$(api GET "/api/data/$DT?filters=$(urlenc "$filters")" "$OTHER_TOKEN")
  if [ "$code" = 200 ]; then
    python3 -c 'import json,sys
items = json.load(open(sys.argv[1])).get("items", [])
sys.exit(1 if any(i.get("name") == sys.argv[2] for i in items) else 0)' "$TMP/body" "$CRUD_NAME" \
      || fail "tenant $OTHER_TENANT sees $CRUD_NAME in its $DOCTYPE list"
  else
    denied "$code" || fail "list for tenant $OTHER_TENANT answered $code: $(body)"
  fi

  code=$(api GET "$DOC" "$TOKEN")
  [ "$code" = 200 ] && [ "$(field version)" = "$VERSION" ] || fail "document changed or vanished after the cross-tenant attempts (HTTP $code, version $(field version), expected $VERSION)"
  log "tenant: cross-tenant read, list, update and delete refused; document unchanged"
fi

if [ -n "$CRUD_NAME" ]; then
  if [ "$CRUD_DELETE" = 1 ]; then
    code=$(api DELETE "$DOC" "$TOKEN" "" -H "If-Match: \"$VERSION\"")
    [ "$code" = 204 ] || fail "delete $DOCTYPE $CRUD_NAME answered $code: $(body)"
    code=$(api GET "$DOC" "$TOKEN")
    [ "$code" = 404 ] || fail "deleted $DOCTYPE $CRUD_NAME still answers $code"
    log "crud: delete 204, read afterwards 404"
    CRUD_NAME=""
  else
    log "crud: delete skipped (SMOKE_CRUD_DELETE=$CRUD_DELETE); $DOCTYPE $CRUD_NAME stays in the smoke-test tenant"
    CRUD_NAME=""
  fi
fi

# ---------- 7: workflow transition ----------
if [ -n "$WF_DOCTYPE" ]; then
  [ -n "$WF_CREATE_JSON" ] && [ -n "$WF_ACTION" ] || fail "SMOKE_WORKFLOW_DOCTYPE needs SMOKE_WORKFLOW_CREATE_JSON and SMOKE_WORKFLOW_ACTION"
  WDT=$(urlenc "$WF_DOCTYPE")
  code=$(api POST "/api/data/$WDT" "$TOKEN" "$(render "$WF_CREATE_JSON")")
  [ "$code" = 201 ] || fail "create $WF_DOCTYPE answered $code: $(body)"
  WF_NAME=$(field name); WF_VERSION=$(field version); FROM_STATE=$(field workflow_state)
  [ -n "$WF_NAME" ] || fail "create $WF_DOCTYPE returned no name: $(body)"
  [ -n "$FROM_STATE" ] || fail "$WF_DOCTYPE $WF_NAME has no workflow_state: is a workflow attached to the DocType?"
  WDOC="/api/data/$WDT/$(urlenc "$WF_NAME")"
  log "workflow: created $WF_DOCTYPE $WF_NAME in state '$FROM_STATE'"

  code=$(api POST "$WDOC/actions/$(urlenc "__smoke_unknown_action__")" "$TOKEN" '{"comment":"smoke test"}' -H "If-Match: \"$WF_VERSION\"")
  case "$code" in 4??) log "workflow: unknown action refused ($code)" ;; *) fail "unknown workflow action answered $code, expected 4xx: $(body)" ;; esac

  code=$(api POST "$WDOC/actions/$(urlenc "$WF_ACTION")" "$TOKEN" "{\"comment\":$(json_str "smoke test $RUN_ID")}" -H "If-Match: \"$WF_VERSION\"")
  [ "$code" = 200 ] || fail "action '$WF_ACTION' on $WF_DOCTYPE $WF_NAME answered $code: $(body)"
  TO_STATE=$(field workflow_state); WF_VERSION=$(field version)
  if [ -n "$WF_EXPECT_STATE" ]; then
    [ "$TO_STATE" = "$WF_EXPECT_STATE" ] || fail "action '$WF_ACTION' moved $WF_NAME to '$TO_STATE', expected '$WF_EXPECT_STATE'"
  else
    [ "$TO_STATE" != "$FROM_STATE" ] || fail "action '$WF_ACTION' did not change the workflow state ('$FROM_STATE')"
  fi
  log "workflow: '$WF_ACTION' moved '$FROM_STATE' -> '$TO_STATE'"

  code=$(api GET "$WDOC/audit" "$TOKEN")
  [ "$code" = 200 ] || fail "audit of $WF_DOCTYPE $WF_NAME answered $code"
  python3 -c 'import json,sys
entries = json.load(open(sys.argv[1]))
entries = entries if isinstance(entries, list) else entries.get("items", [])
sys.exit(0 if any((e.get("toState") or e.get("to_state")) == sys.argv[2] for e in entries) else 1)' "$TMP/body" "$TO_STATE" \
    || fail "audit trail of $WF_NAME has no entry for the transition to '$TO_STATE': $(body)"
  log "workflow: audit trail records the transition"

  if [ -n "$WF_CLEANUP_ACTION" ]; then
    code=$(api POST "$WDOC/actions/$(urlenc "$WF_CLEANUP_ACTION")" "$TOKEN" '{"comment":"smoke test cleanup"}' -H "If-Match: \"$WF_VERSION\"")
    if [ "$code" = 200 ]; then log "workflow: cleanup action '$WF_CLEANUP_ACTION' -> '$(field workflow_state)'"; else log "workflow: cleanup action '$WF_CLEANUP_ACTION' answered $code (ignored)"; fi
  fi
  # The EXIT trap deletes it when the DocType allows deletion through the API; otherwise it stays in the smoke tenant.
fi

log "all checks passed for $BASE_URL"
