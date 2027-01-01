#!/usr/bin/env bash
# scripts/version.sh: what this checkout is as a build, for the Dockerfile's FOYER_VERSION: "0.1.170+72585ad9.20270101T0715Z".
# That's the line, how many commits there are since the one the line began at, then the commit and the time now. So main's only ever goes up.
set -euo pipefail
cd "$(dirname "$0")/.."

# To begin a new line, change the two together: its name, and the last commit on main before it, whole. The commit that changes them is then its first, 1.0.1.
# 1.0 is for when Foyer has settled and isn't gaining something every day.
LINE=0.1
SINCE=5b3338e784f68a76420ffa771d3954d8719ae91fbd287a78477d035173116136 # v0.1.0, 31 December 2026

[ "$(git rev-parse --is-shallow-repository)" = false ] || { echo "This checkout doesn't have the whole history, so its commits can't be counted." >&2; exit 1; }
git merge-base --is-ancestor "$SINCE" HEAD 2>/dev/null || { echo "The commit that $LINE began at, $SINCE, isn't in this history." >&2; exit 1; }
echo "$LINE.$(git rev-list --count "$SINCE..HEAD")+$(git rev-parse HEAD | cut -c1-8).$(date -u +%Y%m%dT%H%MZ)"
