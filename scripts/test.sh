#!/usr/bin/env bash
# scripts/test.sh [unit|integration|e2e|all]: runs the tests on this machine. A local run, not a Meridian verdict.
set -uo pipefail
cd "$(dirname "$0")/.."
declare -A P=([unit]=UnitTests [integration]=IntegrationTests [e2e]=EndToEndTests)
[ "${1:-all}" = all ] && set -- unit integration e2e
dotnet build Foyer.slnx --nologo -v q || exit 1
# Feeding's rules are tested through its API, so it has two tiers under names of its own.
declare -A F=([integration]=Feeding.Module.Tests [e2e]=Feeding.Module.EndToEndTests)
code=0; for t in "$@"; do for tests in {Foyer,Mise,Potager,Prospera,Tablinum}."${P[$t]:?unknown tier $t}" ${F[$t]:-}; do
  # By far the longest, so it runs as six processes side by side.
  if [ "$tests" = Prospera.IntegrationTests ]; then scripts/test-side-by-side.sh "tests/$tests" 6 3 || code=1
  elif [[ $tests == *.EndToEndTests ]]; then scripts/browser-suite.sh "tests/$tests" -v q || code=1
  else dotnet test "tests/$tests" --no-build --nologo -v q || code=1; fi
done; done; exit $code
