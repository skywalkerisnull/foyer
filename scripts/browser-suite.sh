#!/usr/bin/env bash
# scripts/browser-suite.sh PROJECT [dotnet test's own arguments]: runs a built browser suite once this machine has room for it.
# The browsers don't mind each other, but their tests have time limits, and fail when too much else is going on. So a suite takes one of a
# few places for the whole of its run (one for every ten processors, or BROWSER_SUITES), whichever worktree it's in: measured on twenty,
# where two pass whole and with three Feeding's first pages take longer than they're given. To measure how long
# one takes, set BROWSER_SUITE_LOAD too: it then doesn't start until the load is under that. It says what it's waiting for. One that waits
# holds nothing, so none waits for another that waits. After an hour it gives up, and nothing has been tested.
set -uo pipefail
project=${1:?which project, such as tests/Foyer.EndToEndTests}; shift
most=${BROWSER_SUITE_LOAD:-}; places=${BROWSER_SUITES:-$(( ($(nproc) + 9) / 10 ))}
folder=${TMPDIR:-/tmp}/foyer-browser-suites; mkdir -p "$folder"

# Takes a place, or says in $why what there isn't.
may_start() {
  local load n; load=$(cut -d' ' -f1 /proc/loadavg)
  if [ -n "$most" ] && awk "BEGIN { exit !($load >= $most) }"; then why="the load to come down: it's $load, and has to be under $most"; return 1; fi
  for ((n = 1; n <= places; n++)); do
    exec {place}>> "$folder/$n"
    if flock -n "$place"; then echo "$(date +%T) $(basename "$project") in $PWD" > "$folder/$n"; return 0; fi
    exec {place}>&-
  done
  why="one of $places suites to end: $(for ((n = 1; n <= places; n++)); do cat "$folder/$n"; done | paste -sd';')"; return 1
}

said=-60
until may_start; do
  [ $SECONDS -lt 3600 ] || { echo "$project was NOT run: an hour spent waiting for $why."; exit 1; }
  if [ $((SECONDS - said)) -ge 60 ]; then said=$SECONDS; echo "$(date +%T) $(basename "$project") is waiting for $why"; fi
  sleep 3
done
echo "$(date +%T) $(basename "$project") starts, at a load of $(cut -d' ' -f1 /proc/loadavg)"
# The place is this script's alone: what a run leaves behind, such as a build server, mustn't keep it.
dotnet test "$project" --no-build --nologo "$@" {place}>&-
