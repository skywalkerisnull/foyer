#!/usr/bin/env bash
# scripts/rehearse-deploy.sh [--build-only] [version before]: a deploy of what's checked out here over the version before (origin/main unless said),
# on a made-up household: forward, back a version, forward again. Needs Docker (PostgreSQL, a mock sign-in provider). A local run, not a Meridian verdict.
set -euo pipefail
cd "$(dirname "$0")/.."
only=""; [ "${1:-}" = --build-only ] && { only=1; shift; }
before=$(git rev-parse --verify "${1:-origin/main}^{commit}")
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
mkdir "$work/source"; git archive "$before" | tar -x -C "$work/source"
echo "Before: $(git log -1 --format='%h %s' "$before")"; echo "After:  $(git log -1 --format='%h %s')$(git diff --quiet HEAD || echo ', with changes not committed')"
dotnet publish "$work/source/src/Foyer.Host/Foyer.Host.csproj" -c Release -o "$work/before" --nologo -v q
dotnet publish src/Foyer.Host/Foyer.Host.csproj -c Release -o "$work/after" --nologo -v q
dotnet build tests/Foyer.IntegrationTests --nologo -v q
[ -z "$only" ] || { ls "$work"/{before,after}/Foyer.Host.dll; exit 0; }
FOYER_CHECK="$PWD/deploy/check-people.sql" FOYER_BEFORE="$work/before" FOYER_AFTER="$work/after" dotnet test tests/Foyer.IntegrationTests --no-build --nologo --filter "FullyQualifiedName~DeployRehearsalTests" \
  -- xUnit.Explicit=only RunConfiguration.TreatNoTestsAsError=true
