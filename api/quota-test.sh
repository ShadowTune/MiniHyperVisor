#!/usr/bin/env bash
# Checks quotas and ownership against a real libvirt. Start the API with two users of role
# "user", "ann" and "ben", each limited to: 1 machine, 2 vCPUs, 512 MiB, 5 GiB.
# Both use TEST_PASSWORD. Creates and deletes VMs called quota-a and quota-b.
set -u
: "${TEST_PASSWORD:?set TEST_PASSWORD first}"
base=${1:-http://localhost:5090}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failed=0
json=(-H 'Content-Type: application/json' -H 'X-Requested-With: dashboard')

check() {  # expected-status description curl-arguments...
    local want=$1 what=$2; shift 2
    local got
    got=$(curl -s -o "$work/body" -w '%{http_code}' "${json[@]}" "$@")
    if [ "$got" = "$want" ]; then echo "ok   $what ($got)"
    else echo "FAIL $what: expected $want, got $got: $(cat "$work/body")"; failed=1; fi
}
vm() { echo "{\"name\":\"$1\",\"vcpus\":1,\"memoryMiB\":$2,\"diskGiB\":$3}"; }

for who in ann ben; do
    check 200 "$who signs in" -c "$work/$who" \
        -d "{\"username\":\"$who\",\"password\":\"$TEST_PASSWORD\"}" "$base/api/login"
done
ann=(-b "$work/ann"); ben=(-b "$work/ben")
check 403 "too much memory"         "${ann[@]}" -d "$(vm quota-a 1024 1)" "$base/api/machines"
check 403 "too much disk"           "${ann[@]}" -d "$(vm quota-a 256 6)" "$base/api/machines"
check 400 "negative size"           "${ann[@]}" -d "$(vm quota-a -5 1)" "$base/api/machines"
check 201 "ann creates"             "${ann[@]}" -d "$(vm quota-a 256 1)" "$base/api/machines"
check 403 "over the machine limit"  "${ann[@]}" -d "$(vm quota-b 256 1)" "$base/api/machines"
check 404 "ben cannot start it"     "${ben[@]}" -X POST "$base/api/machines/quota-a/start"
check 404 "ben cannot delete it"    "${ben[@]}" -X DELETE "$base/api/machines/quota-a"
if curl -s "${ben[@]}" "$base/api/machines" | grep -q quota-a; then
    echo "FAIL ben can see ann's machine"; failed=1; else echo "ok   ben cannot see it"; fi
check 204 "ann starts it"           "${ann[@]}" -X POST "$base/api/machines/quota-a/start"
check 204 "ann forces it off"       "${ann[@]}" -X POST "$base/api/machines/quota-a/stop?force=true"
check 204 "ann deletes it"          "${ann[@]}" -X DELETE "$base/api/machines/quota-a"
check 201 "name and disk are free"  "${ben[@]}" -d "$(vm quota-a 256 1)" "$base/api/machines"
check 404 "ann has no access to it" "${ann[@]}" -X POST "$base/api/machines/quota-a/start"
check 204 "ben deletes it"          "${ben[@]}" -X DELETE "$base/api/machines/quota-a"
exit $failed
