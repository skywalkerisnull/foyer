#!/usr/bin/env bash
# scripts/check-image.sh <image>: starts an image of Prospera on an empty PostgreSQL and waits for /health/ready to
# answer 200, which it does once the migrations have run. It removes everything it started.
set -euo pipefail
IMAGE=${1:?usage: scripts/check-image.sh <image>}
NAME="prospera-check-$$"
cleanup() { docker rm -f "$NAME" "$NAME-db" >/dev/null 2>&1 || true; docker network rm "$NAME" >/dev/null 2>&1 || true; }
trap cleanup EXIT
docker network create "$NAME" >/dev/null
docker run -d --name "$NAME-db" --network "$NAME" -e POSTGRES_USER=prospera -e POSTGRES_PASSWORD=check -e POSTGRES_DB=prospera postgres:17-alpine >/dev/null
# Over TCP: the server PostgreSQL runs while it sets itself up listens on its socket only.
for _ in $(seq 60); do docker exec "$NAME-db" pg_isready -q -h 127.0.0.1 -U prospera && break; sleep 1; done
# Nobody signs in here, so the provider only has to be an address.
docker run -d --name "$NAME" --network "$NAME" -p 127.0.0.1::8080 \
  -e "ConnectionStrings__prospera=Host=$NAME-db;Database=prospera;Username=prospera;Password=check" \
  -e Auth__Authority=https://sign-in.invalid/prospera -e Auth__RequiredScope=access_as_user -e Api__BaseUrl=http://127.0.0.1:8080/ "$IMAGE" >/dev/null
ADDRESS=$(docker port "$NAME" 8080/tcp | head -n 1)
for _ in $(seq 60); do
  code=$(curl -s -m 2 -o /dev/null -w '%{http_code}' "http://$ADDRESS/health/ready" || true)
  if [ "$code" = 200 ]; then echo "$IMAGE is ready on an empty database"; exit 0; fi
  sleep 1
done
echo "$IMAGE never became ready (last answer: $code):" >&2
docker logs --tail 40 "$NAME" >&2
exit 1
