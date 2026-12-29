#!/usr/bin/env bash
# scripts/test-side-by-side.sh PROJECT GROUPS THREADS: runs a built test project as several processes at once, every class in one of them.
# One process only gets so much done at a time, however many tests it is given. Fails if a group fails or a listed test didn't run:
# then every failed test is said at the end with why, and each group's log is kept.
set -uo pipefail
cd "$(dirname "$0")/.."
project=$1; groups=$2; threads=$3
name=$(basename "$project"); work=$(mktemp -d); code=1; trap '[ $code = 0 ] && rm -rf "$work"' EXIT
dotnet test "$project" --no-build --nologo --list-tests > "$work/list" || { cat "$work/list"; exit 1; }

# The longest class first, each to the group with least to do. A test counts as 3 seconds, except in the classes measured to take
# longer (seconds a test). A wrong number only makes the groups uneven.
awk -v n="$groups" -v name="$name" '
  BEGIN { split("DemoDataCatchUpTests 33 DemoDataExtendTests 18 HouseholdMemoryTests 15 StartAgainTests 10 AssistantToolTests 9 ArrangementTests 7 WhatIfFigureTests 6 WhatIfPageTests 5 WhatIfCautionTests 5 SharedSpendingTests 5", w, " ")
          for (i = 1; i in w; i += 2) each[w[i]] = w[i + 1] }
  index($1, name ".") == 1 { split(substr($1, length(name) + 2), part, /[.(]/); c = part[1]; tests[c]++; cost[c] += (c in each) ? each[c] : 3 }
  END { for (;;) { top = ""; for (c in cost) if (top == "" || cost[c] > cost[top]) top = c
                   if (top == "") break
                   g = 1; for (i = 2; i <= n; i++) if (sum[i] + 0 < sum[g] + 0) g = i
                   sum[g] += cost[top]; count[g] += tests[top]; filter[g] = filter[g] (filter[g] ? "|" : "") "FullyQualifiedName~" name "." top "."; delete cost[top] }
        for (g = 1; g <= n; g++) if (filter[g]) print count[g], filter[g] }' "$work/list" > "$work/groups"
listed=$(grep -c "^ *$name\." "$work/list"); shared=$(awk '{ s += $1 } END { print s + 0 }' "$work/groups")
[ "$listed" -gt 0 ] && [ "$listed" = "$shared" ] || { echo "$name: $listed tests listed, but $shared shared out"; exit 1; }

pids=(); counts=()
while read -r count filter; do
  dotnet test "$project" --no-build --nologo -v q --logger "console;verbosity=minimal" --filter "$filter" -- "xUnit.MaxParallelThreads=$threads" > "$work/${#pids[@]}.log" 2>&1 < /dev/null &
  pids+=($!); counts+=("$count")
done < "$work/groups"
code=0
for i in "${!pids[@]}"; do
  wait "${pids[$i]}" || code=1
  grep -E "^(Passed|Failed)! " "$work/$i.log" || cat "$work/$i.log"
  grep -Eq "Total: +${counts[$i]}," "$work/$i.log" || { echo "$name: group $((i + 1)) should have run ${counts[$i]} tests"; code=1; }
done
if [ $code != 0 ]; then
  echo; echo "What failed, by group:"
  # From a test's name to the blank line after its stack. What it wrote besides is in the log.
  for i in "${!pids[@]}"; do awk -v g="$((i + 1))" '/^  Failed /{ on = 1; print "group " g ":" } /^  Standard Output Messages:|^  (Passed|Skipped) |^(Passed|Failed)! /{ on = 0 } on' "$work/$i.log"; done
  echo "The logs are kept in $work"
fi
exit $code
