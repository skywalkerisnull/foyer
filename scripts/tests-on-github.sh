#!/usr/bin/env bash
# scripts/tests-on-github.sh [suites...]: runs every suite, or only some such as "mise foyer.e2e" (a word or more of their names), on GitHub's machines for the present commit, waits, and says how each went, what failed and
# where to read the rest. It pushes the commit to try/<this branch>, so everybody can read it from then on. A later push to the same
# branch stops this run. FOYER_PRIVATE_WORDS may name a file of words that mustn't get out, a pattern to a line (grep -iE): it then looks
# for them first, in every commit that main doesn't have.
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
  # Each commit's own, as one that was taken out again is pushed too: what it adds, its files' names, and its message.
  words=$(grep -v '^[[:space:]]*$' "$FOYER_PRIVATE_WORDS") || { echo "There are no words in $FOYER_PRIVATE_WORDS."; exit 1; }
  if git log -p -m --no-color --no-ext-diff --text --format='+%B' origin/main..HEAD | grep -E '^(\+|[^-+@ ])' | grep -niE -f <(echo "$words"); then
    echo "Not pushed: the lines above have words from the private list."; exit 1
  fi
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
said=$(mktemp -d); trap 'rm -rf "$said"' EXIT
if gh run download "$run" -R "$repo" --name said --dir "$said" 2> /dev/null; then cat "$said/said.md"; fi
ended=$(gh run view "$run" -R "$repo" --json conclusion --jq .conclusion)
gh run view "$run" -R "$repo" --json jobs --jq '.jobs[] | select(.conclusion != "success") | "\(.name): \(.conclusion)"'
echo "$ended: $address"
[ "$ended" = success ]
