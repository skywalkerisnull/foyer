#!/usr/bin/env bash
# Builds one image and starts it both ways, whole and split, then stops a part and starts it again.
set -uo pipefail
cd "$(dirname "$0")/.."; C="docker compose -f deploy/smoke.yml"; failed=0
docker build -q --build-arg STANDINS=true -t foyer:smoke . >/dev/null || exit 1
trap '$C down -v --remove-orphans >/dev/null 2>&1' EXIT
$C up -d --quiet-pull >/dev/null 2>&1 || { $C logs --tail 20; exit 1; }
# ask <server> <path> [adult|child]: the status, and the answer in $T
T="$(mktemp)"
ask() { docker run --rm --network foyer-smoke_default --entrypoint sh curlimages/curl:8.11.1 -c '
  t=""; [ -z "$3" ] || t=$(curl -s -d "grant_type=client_credentials&client_id=smoke&client_secret=x&scope=openid $3" http://auth:8080/foyer/token | tr -d "\n" | sed "s/.*\"access_token\" *: *\"\([^\"]*\)\".*/\1/")
  curl -s -m 10 -w "\n%{http_code}" ${t:+-H "Authorization: Bearer $t"} "http://$1:8080$2"' _ "$1" "$2" "${3:-}" >"$T"; tail -1 "$T"; }
is() { local got; got="$(ask "$2" "$3" "${4:-}")"; if [ "$got" = "$1" ]; then echo "ok    $2$3 ${4:-} $got"; else echo "FAIL  $2$3 ${4:-}: $got, not $1"; failed=1; fi; }
for s in whole front; do for _ in $(seq 40); do [ "$(ask $s /health/ready)" = 200 ] && break; sleep 1; done; done
sleep 2
for s in whole front; do
  is 200 $s /health/ready; is 302 $s /; is 302 $s /alpha/plan; is 401 $s /alpha/v1/meals
  is 200 $s /alpha/v1/meals parent; is 200 $s /beta/v1/costs parent; is 404 $s /beta/v1/costs child; is 200 $s /alpha/_assets/alpha.css; is 200 $s /v1/people child
done
$C stop -t 5 beta >/dev/null 2>&1; sleep 2
is 200 front /alpha/v1/meals parent; is 502 front /beta/v1/costs parent; is 404 front /beta/v1/costs child
$C start beta >/dev/null 2>&1; for _ in $(seq 20); do [ "$(ask front /beta/v1/costs parent)" = 200 ] && break; sleep 1; done
is 200 front /beta/v1/costs parent
rm -f "$T"; [ $failed = 0 ] && echo "Both arrangements work." || { $C logs --tail 15; exit 1; }
