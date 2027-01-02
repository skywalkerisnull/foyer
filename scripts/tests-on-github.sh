#!/usr/bin/env bash
# scripts/tests-on-github.sh [suites...]: runs every suite, or only some such as "mise foyer.e2e" (a word or more of their names), on GitHub's machines for the present commit, waits, and says how each went, what failed and
# where to read the rest. It pushes the commit to try/<this branch>, so everybody can read it from then on. A later push to the same
# branch stops this run. FOYER_PRIVATE_WORDS may name a file of words that mustn't get out, a pattern to a line (grep -iE): it then looks
# for them first, in every commit that main doesn't have.
# About twenty jobs go at once for everybody, and what's about to land goes first: a run of only some suites waits here, before it's pushed,
# while two others like it are going or a whole one still has jobs to begin. A whole one never waits.
# Needs gh, signed in. A run there, not a Meridian verdict.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -z "$(git status --porcelain)" ] || { echo "There are changes that aren't committed, and they wouldn't be tested."; exit 1; }
branch=$(git symbolic-ref --short -q HEAD) || { echo "This isn't on a branch."; exit 1; }
commit=$(git rev-parse HEAD); try=try/${branch#try/}
if [ $# -gt 0 ]; then try=$try--$(IFS=+; echo "$*"); fi
repo=$(gh repo view --json nameWithOwner --jq .nameWithOwner)

git fetch -q origin main
if [ -n "${FOYER_PRIVATE_WORDS:-}" ]; then
  # Every commit's own, as what was taken out again is pushed too: its message, the names of its files and what it adds. What's in a file that
  # isn't text is read as if it were, and -a has grep go on past it: without, it stops there and says nothing of the rest.
  words=$(tr -d '\r' < "$FOYER_PRIVATE_WORDS" | grep -v '^[[:space:]]*$') || { echo "Not pushed: there are no words in $FOYER_PRIVATE_WORDS."; exit 1; }
  work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
  { echo "$try"; git log --format=%B "origin/main..$commit"; } > "$work/all"
  git log -p -m -U0 --format= --no-color --no-ext-diff --no-textconv --text --no-renames "origin/main..$commit" > "$work/changes"
  # Nor are the numbers between the two @@ over each change anybody's: git counted them. What comes after is read, and a file's own line begins with + here, whatever it looks like.
  LC_ALL=C sed -E '/^-/d; s/^@@ -[0-9]+(,[0-9]+)? \+[0-9]+(,[0-9]+)? @@/@@/' "$work/changes" >> "$work/all"
  there=$(wc -l < "$work/all"); read=$(LC_ALL=C.UTF-8 grep -ac '' "$work/all" || true)
  [ "$read" = "$there" ] || { echo "Not pushed: only $read of $there lines were read for private words."; exit 1; }
  found=0; LC_ALL=C.UTF-8 grep -aniE -f <(echo "$words") "$work/all" > "$work/found" || found=$?
  # A line that's on main already, letter for letter, can be read there: one from a merge, or one that was moved.
  while [ $found = 0 ] && IFS= read -r line; do
    text=${line#*:}
    [[ $text == +* ]] && grep -qaxF -e "${text#+}" <(git grep -ahF -e "${text#+}" origin/main) && continue
    printf '%s\n' "$line"
  done < "$work/found" > "$work/new"
  [ $found != 0 ] || [ -s "$work/new" ] || found=1
  case $found in
    0) cut -c1-300 "$work/new" | tr -cd '[:print:]\n'; echo "Not pushed: the lines above have words from the private list."; exit 1 ;;
    1) echo "Nothing new with a private word in $there lines of $(git rev-list --count "origin/main..$commit") commits" ;;
    *) echo "Not pushed: the private words couldn't be looked for."; exit 1 ;;
  esac
fi

# What a run of only some suites has to wait for, or nothing.
ahead() {
  local id branch event parts=0
  while read -r id event branch; do
    if [ "$event" = push ] && [[ $branch == *--* ]]; then
      [ "$branch" = "$try" ] || parts=$((parts + 1))
    # Its other jobs are only there once it's built.
    elif [ "$(gh api "repos/$repo/actions/runs/$id/jobs?per_page=100" --jq 'any(.jobs[]; .status == "queued" or (.name == "Build" and .status != "completed")) or .total_count == 0')" = true ]; then
      echo "a whole run, $branch"; return
    fi
  done < <(gh api "repos/$repo/actions/workflows/tests.yml/runs?per_page=50" --jq '.workflow_runs[] | select(.status != "completed") | "\(.id) \(.event) \(.head_branch)"')
  [ $parts -lt 2 ] || echo "$parts others of only some suites"
}
if [ $# -gt 0 ]; then
  said=
  while why=$(ahead); [ -n "$why" ]; do
    [ "$why" = "$said" ] || echo "$(date +%T) waiting for $why"
    said=$why; sleep 30
  done
fi

git push origin "$commit:refs/heads/$try" || { echo "Not pushed. If $try has commits this branch no longer has, delete it there first: git push origin --delete '$try'"; exit 1; }
echo "Pushed ${commit:0:8} to $try"
run=
for _ in {1..30}; do
  run=$(gh run list -R "$repo" --workflow tests.yml --branch "$try" --commit "$commit" --limit 1 --json databaseId --jq '.[0].databaseId // empty')
  [ -z "$run" ] || break
  sleep 4
done
[ -n "$run" ] || { echo "No run began. Is .github/workflows/tests.yml in this commit?"; exit 1; }
address=https://github.com/$repo/actions/runs/$run
echo "$address"

until [ "$(gh run view "$run" -R "$repo" --json status --jq .status 2> /dev/null)" = completed ]; do sleep 20; done
said=$(mktemp -d); trap 'rm -rf "$said" "${work:-}"' EXIT
if gh run download "$run" -R "$repo" --name said --dir "$said" 2> /dev/null; then cat "$said/said.md"; fi
ended=$(gh run view "$run" -R "$repo" --json conclusion --jq .conclusion)
gh run view "$run" -R "$repo" --json jobs --jq '.jobs[] | select(.conclusion != "success") | "\(.name): \(.conclusion)"'
echo "$ended: $address"
[ "$ended" = success ]
