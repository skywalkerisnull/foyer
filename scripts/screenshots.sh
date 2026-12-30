#!/usr/bin/env bash
# scripts/screenshots.sh [name...]: takes the pictures in docs/screenshots again, or only those named (part of a name will do), of a Foyer of its own with an invented household in it.
# It's always 5:40 pm on Thursday 22 October 2026 there, so little changes from one time to the next. Nothing outside this machine is asked: the weather, the calendars and Lumen's model are made up.
# With HOLD=1 it goes on running afterwards, at http://localhost:5630, to look round in: any name signs in.
# Needs Docker (PostgreSQL, a mock sign-in provider, a browser), the .NET SDK and a C compiler, on Linux.
set -euo pipefail
cd "$(dirname "$0")/.."
out="$PWD/docs/screenshots"; work=$(mktemp -d); export SIGN_IN="$work/sign-in.json"
C="docker compose -f tools/Foyer.Pictures/compose.yml"
trap '$C down -v >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
dotnet build tools/Foyer.Pictures --nologo -v q
cc -shared -fPIC -O2 -o "$work/clock.so" tools/Foyer.Pictures/clock.c -ldl
# The provider's clock stands still a while before, so what it signs is good for all of it.
sed 's/"httpServer"/"tokenProvider": { "systemTime": "2026-10-22T05:00:00Z" }, "httpServer"/' deploy/try/sign-in.json > "$SIGN_IN"
chmod 755 "$work"; chmod 644 "$SIGN_IN"
$C up -d --wait --quiet-pull
mkdir -p "$out" "$work/keys"
PICTURES_NOW=$(date -ud 2026-10-22T06:45:00Z +%s) PICTURES_CLOCK="$work/clock.so" LD_PRELOAD="$work/clock.so" \
  dotnet tools/Foyer.Pictures/bin/Debug/net11.0/Foyer.Pictures.dll "$out" "$work/keys" "$@"
