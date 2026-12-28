#!/usr/bin/env bash
# End-to-end check of a running API. Creates and deletes a VM called "smoke".
set -u
: "${MH_API_KEY:?set MH_API_KEY first}"
base=${1:-http://localhost:5090}/rest/machines
failed=0

check() {  # expected-status description curl-arguments...
    local want=$1 what=$2; shift 2
    local got
    got=$(curl -s -o /dev/null -w '%{http_code}' -H "X-Api-Key: $MH_API_KEY" "$@")
    if [ "$got" = "$want" ]; then echo "ok   $what ($got)"
    else echo "FAIL $what: expected $want, got $got"; failed=1; fi
}
json=(-H 'Content-Type: application/json')
vm='{"name":"smoke","vcpus":1,"memoryMiB":256,"diskGiB":1}'

# Demo mode has no key, so there is nothing to reject.
if [ "${MH_DEMO:-}" != true ]; then
    got=$(curl -s -o /dev/null -w '%{http_code}' -H 'X-Api-Key: wrong' -X POST "$base/smoke/start")
    if [ "$got" = 401 ]; then echo "ok   wrong key (401)"; else echo "FAIL wrong key: got $got"; failed=1; fi
fi
check 200 "list"               "$base"
check 400 "bad name"           "${json[@]}" -d '{"name":"--uri"}' "$base"
check 400 "path as ISO"        "${json[@]}" -d '{"name":"x","iso":"../etc/passwd"}' "$base"
check 404 "unknown machine"    -X POST "$base/missing/start"
check 201 "create"             "${json[@]}" -d "$vm" "$base"
check 409 "create again"       "${json[@]}" -d "$vm" "$base"
check 204 "start"              -X POST "$base/smoke/start"
check 409 "start again"        -X POST "$base/smoke/start"
check 409 "delete while running" -X DELETE "$base/smoke"
check 204 "restart"            -X POST "$base/smoke/restart"
check 204 "forced stop"        -X POST "$base/smoke/stop?force=true"
check 204 "delete with disk"   -X DELETE "$base/smoke?deleteDisk=true"
exit $failed
