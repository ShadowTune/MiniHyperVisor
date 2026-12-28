#!/usr/bin/env bash
# Checks sign-in and roles. Start the API with users "boss" (admin) and "guest" (viewer),
# both with the password in TEST_PASSWORD, and with MH_PUBLIC_VIEW=false.
set -u
: "${TEST_PASSWORD:?set TEST_PASSWORD first}"
base=${1:-http://localhost:5090}
jar=$(mktemp -d)
trap 'rm -rf "$jar"' EXIT
failed=0

check() {  # expected-status description curl-arguments...
    local want=$1 what=$2; shift 2
    local got
    got=$(curl -s -o /dev/null -w '%{http_code}' "$@")
    if [ "$got" = "$want" ]; then echo "ok   $what ($got)"
    else echo "FAIL $what: expected $want, got $got"; failed=1; fi
}
json=(-H 'Content-Type: application/json')
page=(-H 'X-Requested-With: dashboard')
login() { echo "{\"username\":\"$1\",\"password\":\"$2\"}"; }
bad='{"name":"--uri"}'

check 401 "not signed in"          "$base/rest/machines"
check 401 "hub without sign-in"    -X POST "$base/hubs/machines/negotiate?negotiateVersion=1"
check 401 "wrong password"         "${json[@]}" "${page[@]}" -d "$(login boss wrong-password)" "$base/rest/login"
check 403 "login from elsewhere"   "${json[@]}" -d "$(login boss "$TEST_PASSWORD")" "$base/rest/login"
check 200 "admin signs in"         "${json[@]}" "${page[@]}" -c "$jar/admin" -d "$(login boss "$TEST_PASSWORD")" "$base/rest/login"
check 200 "viewer signs in"        "${json[@]}" "${page[@]}" -c "$jar/viewer" -d "$(login guest "$TEST_PASSWORD")" "$base/rest/login"
check 403 "viewer cannot create"   -b "$jar/viewer" "${json[@]}" "${page[@]}" -d "$bad" "$base/rest/machines"
check 403 "viewer cannot delete"   -b "$jar/viewer" "${page[@]}" -X DELETE "$base/rest/machines/x"
check 403 "viewer cannot read log"  -b "$jar/viewer" "$base/rest/history"
check 200 "admin reads log"         -b "$jar/admin" "$base/rest/history"
check 400 "admin reaches create"   -b "$jar/admin" "${json[@]}" "${page[@]}" -d "$bad" "$base/rest/machines"
check 403 "cookie without header"  -b "$jar/admin" "${json[@]}" -d "$bad" "$base/rest/machines"
check 204 "sign out"               -b "$jar/admin" -c "$jar/admin" "${page[@]}" -X POST "$base/rest/logout"
check 401 "signed out"             -b "$jar/admin" "$base/rest/me"
for _ in $(seq 10); do curl -s -o /dev/null "${json[@]}" "${page[@]}" -d "$(login boss guess)" "$base/rest/login"; done
check 429 "too many attempts"      "${json[@]}" "${page[@]}" -d "$(login boss guess)" "$base/rest/login"
exit $failed
