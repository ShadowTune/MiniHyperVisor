#!/usr/bin/env bash
# Checks quotas and ownership against a real libvirt. Start the API with two users of role
# "user", "ann" and "ben", each limited to: 1 machine, 2 vCPUs, 512 MiB, 5 GiB.
# Also an admin "boss". All three use TEST_PASSWORD. Creates and deletes VMs called quota-a and quota-b.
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

for who in ann ben boss; do
    check 200 "$who signs in" -c "$work/$who" \
        -d "{\"username\":\"$who\",\"password\":\"$TEST_PASSWORD\"}" "$base/rest/login"
done
ann=(-b "$work/ann"); ben=(-b "$work/ben"); boss=(-b "$work/boss")
log_has() {  # person action: is there such an event by boss on quota-a in their log?
    curl -s -b "$work/$1" "$base/rest/history" |
        grep -q "\"user\":\"boss\",\"action\":\"$2\",\"machine\":\"quota-a\""
}
expect() { if "${@:2}"; then echo "ok   $1"; else echo "FAIL $1"; failed=1; fi; }
check 403 "too much memory"         "${ann[@]}" -d "$(vm quota-a 1024 1)" "$base/rest/machines"
check 403 "too much disk"           "${ann[@]}" -d "$(vm quota-a 256 6)" "$base/rest/machines"
check 400 "negative size"           "${ann[@]}" -d "$(vm quota-a -5 1)" "$base/rest/machines"
check 201 "ann creates"             "${ann[@]}" -d "$(vm quota-a 256 1)" "$base/rest/machines"
check 403 "over the machine limit"  "${ann[@]}" -d "$(vm quota-b 256 1)" "$base/rest/machines"
check 404 "ben cannot start it"     "${ben[@]}" -X POST "$base/rest/machines/quota-a/start"
check 404 "ben cannot delete it"    "${ben[@]}" -X DELETE "$base/rest/machines/quota-a"
if curl -s "${ben[@]}" "$base/rest/machines" | grep -q quota-a; then
    echo "FAIL ben can see ann's machine"; failed=1; else echo "ok   ben cannot see it"; fi
check 204 "ann starts it"           "${ann[@]}" -X POST "$base/rest/machines/quota-a/start"
check 204 "admin forces it off"     "${boss[@]}" -X POST "$base/rest/machines/quota-a/stop?force=true"
expect "ann sees the admin's action on her machine" log_has ann "force off"
expect "ben does not see it" eval '! log_has ben "force off"'
check 204 "ann deletes it"          "${ann[@]}" -X DELETE "$base/rest/machines/quota-a"
check 201 "name and disk are free"  "${ben[@]}" -d "$(vm quota-a 256 1)" "$base/rest/machines"
check 404 "ann has no access to it" "${ann[@]}" -X POST "$base/rest/machines/quota-a/start"
check 204 "ben deletes it"          "${ben[@]}" -X DELETE "$base/rest/machines/quota-a"
exit $failed
