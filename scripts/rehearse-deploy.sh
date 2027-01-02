#!/usr/bin/env bash
# scripts/rehearse-deploy.sh [--build-only] [version before]: a deploy of what's checked out here over the version before (unless said, origin/main),
# on a made-up household: forward, back a version, forward again. Needs Docker (PostgreSQL, a mock sign-in provider). A local run, not a Meridian verdict.
set -euo pipefail
cd "$(dirname "$0")/.."
# All it starts is in a group of its own, which is ended as this ends, however it does: servers left running by one that was cut off went on for eight hours. Its containers go by themselves once the tests are gone.
if [ -z "${REHEARSAL:-}" ]; then
  # One at a time on a machine. It's held until the last of what one started has gone.
  exec 9>"${TMPDIR:-/tmp}/foyer-rehearsal.lock"; flock -n 9 || { echo "Another rehearsal is running here: waiting for it to end."; flock 9; }
  work=$(mktemp -d)
  # No compiler of ours that somebody else's build might use meanwhile: it would be ended too.
  REHEARSAL=$work UseSharedCompilation=false MSBUILDDISABLENODEREUSE=1 setsid "$PWD/scripts/rehearse-deploy.sh" "$@" & its=$!
  # Outlives this one, as nothing can be done by one that's killed outright.
  setsid bash -c '
    of() { ps -o stat= -p "$1" 2>/dev/null; }
    while s=$(of "$1") && [[ $s != Z* ]]; do sleep 1; done
    kill -TERM -- "-$2" 2>/dev/null && for _ in {1..10}; do kill -0 -- "-$2" 2>/dev/null || break; sleep 1; done
    kill -KILL -- "-$2" 2>/dev/null; rm -rf "$3"' ending "$$" "$its" "$work" </dev/null >/dev/null 2>&1 &
  trap 'exit 130' INT; trap 'exit 143' TERM HUP
  wait "$its"; exit
fi
only=""; [ "${1:-}" = --build-only ] && { only=1; shift; }
before=$(git rev-parse --verify "${1:-origin/main}^{commit}")
# Found by what it says and not by its id, which changes whenever the history is written again.
oldest=$(git log --merges --format=%H --grep='^Merge pull request #100 ' HEAD "$before"); [ "$(grep -c . <<<"$oldest")" = 1 ] || { echo "The merge of #100 (29 December 2026) isn't in this history once, by its subject line, so it can't be told whether $(git log -1 --format=%h "$before") is from before it. Is this a shallow clone?" >&2; exit 1; }
git merge-base --is-ancestor "$oldest" "$before" || { echo "That version is from before #100 (29 December 2026), and nothing from before it can run on the tables any more." >&2; exit 1; }
work=$REHEARSAL
mkdir "$work/source"; git archive "$before" | tar -x -C "$work/source"
echo "Before: $(git log -1 --format='%h %s' "$before")"; echo "After:  $(git log -1 --format='%h %s')$(git diff --quiet HEAD || echo ', with changes not committed')"
dotnet publish "$work/source/src/Foyer.Host/Foyer.Host.csproj" -c Release -o "$work/before" --nologo -v q
dotnet publish src/Foyer.Host/Foyer.Host.csproj -c Release -o "$work/after" --nologo -v q
dotnet build tests/Foyer.IntegrationTests --nologo -v q
[ -z "$only" ] || { ls "$work"/{before,after}/Foyer.Host.dll; exit 0; }
FOYER_CHECK="$PWD/deploy/check-people.sql" FOYER_BEFORE="$work/before" FOYER_AFTER="$work/after" dotnet test tests/Foyer.IntegrationTests --no-build --nologo --filter "FullyQualifiedName~DeployRehearsalTests" \
  -- xUnit.Explicit=only RunConfiguration.TreatNoTestsAsError=true
