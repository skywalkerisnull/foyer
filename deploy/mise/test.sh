#!/usr/bin/env bash
# Checks bring-to-foyer.sh with invented rows in Mise's real tables, in a PostgreSQL of its own. Needs Docker and dotnet. Touches no
# other container or database.
set -euo pipefail
cd "$(dirname "$0")/../.."; T="$(mktemp -d)"; N="mise-move-test-$$"
trap 'docker rm -fv "$N-pg" "$N-mise" "$N-foyer" >/dev/null 2>&1 || true; rm -rf "$T"' EXIT
ok() { echo "ok   $1"; }; bad() { echo "FAIL $1"; [ ! -e "$T/out" ] || cat "$T/out"; exit 1; }
PERSON=0197c9d4-0000-7000-8000-000000000001
LAST=20261225054423_IngredientPickOne   # today's Mise's newest migration

dotnet tool restore >/dev/null; dotnet build src/Modules/Mise --nologo -v q >/dev/null || bad "the build"
# One migration's own SQL has no semicolon at its end, which EF doesn't mind and psql does.
script() { dotnet ef migrations script "$@" --project src/Modules/Mise --no-build | sed 's/^INSERT INTO mise."__EFMigrationsHistory"/;&/'; }
script 0 "$LAST" >"$T/then.sql"; script "$LAST" >"$T/since.sql"
grep -q NotificationsAreFoyers "$T/since.sql" || bad "Foyer's own migrations"

image="${MISE_MOVE_TEST_IMAGE:-postgres:17}"
docker run -d --name "$N-pg" --network none -e POSTGRES_PASSWORD=test "$image" -c fsync=off >/dev/null
for app in mise foyer; do docker create --name "$N-$app" --network none "$image" sleep 600 >/dev/null; done
sql() { docker exec -i "$N-pg" psql -U "${AS:-postgres}" -X -q -At -v ON_ERROR_STOP=1 "$@"; }
for _ in $(seq 60); do docker logs "$N-pg" 2>&1 | grep -q 'init process complete' && sql -c 'SELECT 1' >/dev/null 2>&1 && break; sleep 1; done

rows() { # rows <word> <how many recipes>: invented, and the word shows whether any of it is ever printed
  cat <<S
INSERT INTO recipes (id, title, description, servings, prep_minutes, cook_minutes, source_url, tags, created_at, updated_at)
  SELECT gen_random_uuid(), '$1 stew ' || n, E'Two lines\n; COMMIT; \\\\. and a ''quote''', 4, 5, 6, '', '{$1}', now(), now() FROM generate_series(1, $2) n;
INSERT INTO people (id, name, name_key, role, portion, allergies, dislikes, avatar_colour, subject, subject_name, claimable_by_name, created_at, updated_at)
  VALUES (gen_random_uuid(), '$1', lower('$1'), 1, 1, '{}', '{}', 1, 'sub-$1', '$1', true, now(), now());
INSERT INTO pantry_items (id, name, key, location, note, in_season, updated_at) VALUES (gen_random_uuid(), '$1', lower('$1'), 1, '', false, now());
S
}
sql -c "CREATE ROLE mise LOGIN" -c "CREATE ROLE foyer LOGIN" -c "CREATE DATABASE mise OWNER mise" -c "CREATE DATABASE foyer OWNER foyer"
# Today's: in "public", with its notification tables in use.
{ echo 'CREATE SCHEMA mise; SET search_path = mise;'; cat "$T/then.sql"; rows Quandong 7
  echo "INSERT INTO vapid_keys VALUES (1, 'Quandong', 'Quandong', now()); INSERT INTO push_subscriptions (id, person_id, endpoint, p256dh, auth, created_at) SELECT gen_random_uuid(), id, 'https://push.example', 'a', 'b', now() FROM people;"
  echo 'DROP SCHEMA public; ALTER SCHEMA mise RENAME TO public;'; } | AS=mise sql -d mise >/dev/null
# Foyer: older rows, further on, beside another part with an extension.
sql -d foyer -c "ALTER SCHEMA public OWNER TO foyer" -c "CREATE EXTENSION btree_gist"
{ echo 'CREATE SCHEMA mise; SET search_path = mise;'; cat "$T/then.sql" "$T/since.sql"; rows Bunya 3
  echo "CREATE SCHEMA home; CREATE TABLE home.people (id uuid PRIMARY KEY, name text); INSERT INTO home.people VALUES ('$PERSON', 'Bunya');"; } | AS=foyer sql -d foyer >/dev/null

export MISE_MOVE_POSTGRES="$N-pg" MISE_MOVE_MISE="$N-mise" MISE_MOVE_FOYER="$N-foyer" MISE_MOVE_KEPT="$T/kept" MISE_MOVE_MEMORY="$T"
run() { local code=0; bash deploy/mise/bring-to-foyer.sh "$@" >"$T/out" 2>&1 </dev/null || code=$?; ! grep -qiE 'quandong|bunya' "$T/out" || bad "it printed a record: $*"; return $code; }
refused() { local why="$1"; shift; if run "$@"; then bad "it went on: $why"; fi; grep -q "$why" "$T/out" || bad "it didn't say \"$why\""; }
# The note of when it was replaced differs each time, and is looked at by itself.
# Brackets in a table's rules don't count: PostgreSQL leaves out those it doesn't need when it reads them back, (a AND b) AND c.
all() { docker exec "$N-pg" pg_dump -U postgres --no-comments "$1" | grep -vE '^\\(un)?restrict ' | sed -E '/^ +CONSTRAINT .* CHECK /s/[()]//g'; }
replaced() { sql -d foyer -c "SELECT obj_description('mise'::regnamespace, 'pg_namespace')"; }
titles() { sql -d foyer -c "SELECT string_agg(title, ',' ORDER BY title) FROM mise.recipes"; }
all mise >"$T/mise.before"; all foyer >"$T/foyer.before"
same() { all "$1" | diff "$T/$1.before" - >"$T/out" || { head -40 "$T/out" >"$T/out.short"; mv "$T/out.short" "$T/out"; return 1; }; }

run check || bad "a check"
grep -q "every table had the same rows" "$T/out" && grep -qE '^ +recipes +3 +7$' "$T/out" && grep -qE '^ +vapid_keys +- +1$' "$T/out" || bad "what a check says"
same mise && same foyer || bad "a check changed something"
[ -z "$(ls -d "$T"/mise-move.* 2>/dev/null)" ] && [ -z "$(docker ps -aq --filter 'name=^mise-move-[0-9]+$')" ] || bad "a check left its copies"
docker start "$N-mise" "$N-foyer" >/dev/null; run check || bad "a check while both run"; [ -z "$(replaced)" ] || bad "a check left its note"; ok "a check changes nothing, leaves nothing, and says how many"

refused '"'"$N-mise"'" is running' move --yes; docker stop -t 0 "$N-mise" >/dev/null
refused '"'"$N-foyer"'" is running' move --yes; docker stop -t 0 "$N-foyer" >/dev/null

# A copy can't say who owns the real one.
sql -d foyer -c "ALTER TABLE mise.recipes OWNER TO postgres"
for how in check "move --yes"; do refused "may not: replace mise.recipes" $how; done
sql -d foyer -c "ALTER TABLE mise.recipes OWNER TO foyer" -c "ALTER DATABASE foyer OWNER TO postgres"; refused "may not: make a schema" check
sql -c "ALTER DATABASE foyer OWNER TO foyer" -c "ALTER ROLE foyer NOLOGIN"; refused "can't reach its database" check; sql -c "ALTER ROLE foyer LOGIN"
same foyer || bad "asking what Foyer may do changed something"; ok "a check asks the real database whether Foyer may"

for db in mise foyer; do
  docker exec -d "$N-pg" psql -U postgres -d $db -c 'SELECT pg_sleep(600)'; sleep 1
  refused "still connected to the database" move --yes
  sql -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$db'" >/dev/null; sleep 1
done
refused "Nobody is here to say yes" move
refused "No move is kept" undo --yes
same foyer && same mise || bad "a refusal changed something"; ok "refuses while either runs, while anything is connected, and without a yes"

rm -rf "$T/kept"
sql -d mise -c "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20990101000000_Later', '1')"
refused "20990101000000_Later" move --yes; refused "20990101000000_Later" check
sql -d mise -c "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '2099%'"
AS=foyer sql -d foyer -c "CREATE VIEW home.dinners AS SELECT id FROM mise.recipes"
refused "Nothing real was\|as it was\|Nothing was changed\|errors.txt" move --yes
[ "$(sql -d foyer -c 'SELECT count(*) FROM home.dinners')" = 3 ] || bad "it took another part's view away"
AS=foyer sql -d foyer -c "DROP VIEW home.dinners" -c "CREATE TABLE home.cooks (id uuid REFERENCES mise.people)"
refused "errors.txt" move --yes
grep -qh "outside \"mise\" refers to it: home.cooks" "$T"/kept/*/errors.txt || bad "it refused a link into it for some other reason"
rm -rf "$T/kept"; refused "$T/kept/check-errors-.*may hold records" check
[ "$(ls "$T/kept")" = "$(basename "$T"/kept/check-errors-*.txt)" ] && [ "$(stat -c %a "$T"/kept/check-errors-*.txt)" = 600 ] || bad "what a check that failed keeps"
grep -q "refers to it: home.cooks" "$T"/kept/check-errors-*.txt || bad "why the check failed"
[ -z "$(ls -d "$T"/mise-move.* 2>/dev/null)" ] || bad "a check that failed left its copies"
AS=foyer sql -d foyer -c "DROP TABLE home.cooks"
same foyer && same mise || bad "a refusal changed something"; ok "refuses a newer Mise, and anything outside that depends on Foyer's"

run move --yes || bad "a move"
[[ "$(titles)" == "Quandong stew 1,"* ]] && [ "$(sql -d foyer -c 'SELECT count(*) FROM mise.recipes')" = 7 ] || bad "the rows"
[ "$(sql -d foyer -c "SELECT string_agg(DISTINCT tableowner, ',') FROM pg_tables WHERE schemaname = 'mise'")" = foyer ] || bad "whose they are"
[ "$(sql -d foyer -c 'SELECT name FROM home.people')" = Bunya ] || bad "Foyer's own people"
same mise || bad "today's Mise changed"
[[ "$(replaced)" =~ ^Replaced\ 20[0-9-]+T[0-9:]+\.[0-9]{3}Z$ ]] || bad "no note of when, for what phones kept from before"
kept="$(ls -d "$T"/kept/*/moved)"; kept="${kept%/moved}"
[ "$(stat -c %a "$kept/foyer.dump")" = 600 ] && [ "$(stat -c %a "$kept")" = 700 ] || bad "others can read the backups"
[ -z "$(docker ps -aq --filter 'name=^mise-move-[0-9]+$')" ] || bad "it left its copies"; ok "moves every row, as Foyer's own, and nothing else"

# As Foyer does when it starts.
{ echo 'SET search_path = mise;'; cat "$T/since.sql"; } | AS=foyer sql -d foyer >/dev/null || bad "Foyer's migrations don't go on top"
[ "$(sql -d foyer -c "SELECT count(*) FROM pg_tables WHERE schemaname = 'mise' AND tablename IN ('vapid_keys', 'push_subscriptions', 'notifications_sent', 'notification_preferences')")" = 0 ] || bad "the four tables"
[ "$(sql -d foyer -c 'SELECT count(*) FROM mise.recipes')" = 7 ] || bad "rows after Foyer's migrations"; ok "Foyer's own migrations go on top of it"

[ "$(gunzip -c "$kept/mise-in.sql.gz" | sed -n '/^COPY/q;p' | grep -c 'lock_timeout')" = 1 ] || bad "its limit on waiting is undone"
# The last try stopped before changing anything, so it isn't clear which is meant.
sleep 1; refused "Nobody is here to say yes" move; refused "name it: .* undo $kept" undo --yes
sleep 1; run undo --yes "$kept" || bad "undoing it"
same foyer || bad "undoing it didn't bring back what was there"; same mise || bad "undoing changed today's Mise"
ls "$T"/kept/*-undo/foyer.dump >/dev/null || bad "no backup before undoing"
sleep 1; run move --yes && [ "$(sql -d foyer -c 'SELECT count(*) FROM mise.recipes')" = 7 ] || bad "a second move"
sleep 1; run undo --yes "$kept" && same foyer || bad "undoing the one asked for"; ok "goes back to exactly what was there, and can be done again"

# The connection drops just as it's done: the script is killed before it can say so.
mkdir "$T/bin"; cat >"$T/bin/docker" <<S
#!/usr/bin/env bash
"$(command -v docker)" "\$@"; code=\$?
case " \$* " in *" -At "*) ;; *" psql -U foyer -d foyer "*) kill -9 0 ;; esac
exit \$code
S
chmod +x "$T/bin/docker"
sleep 1; PATH="$T/bin:$PATH" setsid bash deploy/mise/bring-to-foyer.sh move --yes >"$T/out" 2>&1 </dev/null & pid=$!
wait "$pid" 2>/dev/null && bad "it wasn't killed"
[ "$(sql -d foyer -c 'SELECT count(*) FROM mise.recipes')" = 7 ] || bad "it was killed too soon"
grep -q "to go back: .* undo $T/kept/" "$T/out" || bad "it didn't say how to go back before it began"
[ "$(docker inspect -f '{{.HostConfig.AutoRemove}} {{len .Mounts}}' "mise-move-$pid")" = "true 0" ] || bad "the copies would be left behind"
docker rm -f "mise-move-$pid" >/dev/null
sleep 1; run undo --yes || bad "undoing one that was cut off"
grep -q "It was cut off" "$T/out" && same foyer || bad "what undoing one that was cut off leaves"; ok "undoes a move cut off before it could say it was done"

# As many rows, but one of them changed.
last="$(ls -d "$T"/kept/*/was | tail -1)"; last="${last%/was}"; cp "$last/mise-back.sql.gz" "$T/whole.gz"
gunzip -c "$T/whole.gz" | sed 's/Bunya stew 1/Bunya stew 9/' | gzip >"$last/mise-back.sql.gz"
sleep 1; refused "It was refused, and Foyer is as it was" undo --yes "$last"
grep -qh "recipes has rows that differ" "$T"/kept/*-undo/errors.txt && same foyer || bad "a changed row"
cp "$T/whole.gz" "$last/mise-back.sql.gz"; ok "one changed row is refused, though none is missing"

# With Mise's people linked to Foyer's own (docs/adr/0014), whichever of the two came first. The link is Mise's, so it's no reason to refuse.
link="ALTER TABLE mise.people ADD person_id uuid UNIQUE REFERENCES home.people ON DELETE RESTRICT"
linked() { sql -d foyer -c "SELECT count(*) FROM pg_constraint WHERE conrelid = 'mise.people'::regclass AND confrelid = 'home.people'::regclass"; }
AS=foyer sql -d foyer -c "$link" -c "UPDATE mise.people SET person_id = '$PERSON'"; all foyer >"$T/foyer.linked"
run check || bad "a check with people linked"
sleep 1; run move --yes || bad "a move with people linked"
[ "$(linked)" = 0 ] && [ "$(sql -d foyer -c 'SELECT count(*) FROM mise.recipes')" = 7 ] || bad "what a move leaves with people linked"
{ echo 'SET search_path = mise;'; cat "$T/since.sql"; echo "$link;"; } | AS=foyer sql -d foyer >/dev/null || bad "the link doesn't go on after a move"
[ "$(linked)" = 1 ] || bad "the link after a move"
sleep 1; run undo --yes && all foyer | cmp -s - "$T/foyer.linked" || bad "undoing it didn't bring the links back"
AS=foyer sql -d foyer -c "ALTER TABLE mise.people DROP COLUMN person_id"; ok "links from Mise to Foyer's people are no obstacle, before or after"
all foyer >"$T/foyer.before"

# Cut short on the way in: nothing is kept of it.
head -c 3000 <(gunzip -c "$kept/mise-in.sql.gz") | gzip >"$T/half.gz"; cp "$T/half.gz" "$kept/mise-back.sql.gz"
refused "isn't whole" undo --yes "$kept"; same foyer || bad "half a file changed something"
AS=foyer sql -d foyer <<<"$(gunzip -c "$T/half.gz")" >/dev/null 2>&1 || true; same foyer || bad "half a file, put in all the same, changed something"; ok "half a file changes nothing"
echo "All of it is as it should be."
