#!/usr/bin/env bash
# scripts/test.sh [unit|integration|e2e|all]: runs the tests on this machine. A local run, not a Meridian verdict.
set -uo pipefail
cd "$(dirname "$0")/.."
declare -A P=([unit]=UnitTests [integration]=IntegrationTests [e2e]=EndToEndTests)
[ "${1:-all}" = all ] && set -- unit integration e2e
dotnet build Foyer.slnx --nologo -v q || exit 1
code=0; for t in "$@"; do for app in Foyer Mise Potager Prospera Tablinum; do dotnet test "tests/$app.${P[$t]:?unknown tier $t}" --no-build --nologo -v q || code=1; done; done; exit $code
