#!/usr/bin/env bash
# Mise's records, from today's Mise into Foyer. On the machine with the databases, from anywhere (docs/mise/switching-over.md):
#   bring-to-foyer.sh check           the whole move on copies of both databases, beside the real ones. Changes nothing. Both can be running
#   bring-to-foyer.sh move [--yes]    the real one: Foyer's schema "mise" is replaced, all of it or nothing. Both must be stopped
#   bring-to-foyer.sh undo [--yes] [<folder>]
#                                     puts back what Foyer's "mise" held before the last move, or before the one kept in <folder>
# Today's Mise is only ever read. Nothing else in Foyer's database is touched. It prints how many rows, never what's in them.
set -euo pipefail
umask 077; export LC_ALL=C
PG="${MISE_MOVE_POSTGRES:-postgres}"        # the container with both databases
OLD_APP="${MISE_MOVE_MISE:-mise}"           # today's Mise, and Foyer
FOYER_APP="${MISE_MOVE_FOYER:-foyer}"
KEPT="${MISE_MOVE_KEPT:-$HOME/mise-move}"   # where the backups go
HISTORY='__EFMigrationsHistory'

say() { printf '%s\n' "$*"; }
stop() { printf '%s\n' "$*" >&2; exit 1; }
usage() { sed -n '2,7s/^# \{0,1\}//p' "$0" >&2; exit 64; }

mode="${1:-}"; [ $# -eq 0 ] || shift
yes=false; from=""
for a in "$@"; do
    case "$a" in
        --yes) yes=true ;;
        -*) usage ;;
        *) [ "$mode" = undo ] && [ -z "$from" ] || usage; from="$a" ;;
    esac
done
case "$mode" in check | move | undo) ;; *) usage ;; esac
[ "$mode" != check ] || [ "$yes" = false ] || usage

work="mise-move-$$"; dir=""
cleanup() {
    docker rm -fv "$work" >/dev/null 2>&1 || true
    # A check leaves nothing behind: its copies are the family's records.
    [ "$mode" != check ] || [ -z "$dir" ] || rm -rf "$dir"
}
trap cleanup EXIT
# What PostgreSQL says of a failure can have a row in it, so it goes to a file and not the screen.
failed() {
    if [ "$mode" = check ]; then stop "$1 Nothing was changed."; fi
    stop "$1 What PostgreSQL said is in $dir/errors.txt, which may hold records."
}

docker info >/dev/null 2>&1 || stop "Docker isn't answering."
[ "$(docker inspect -f '{{.State.Running}}' "$PG" 2>/dev/null)" = true ] || stop "The container \"$PG\" isn't running."

# ---- Asking PostgreSQL ----

# As whoever runs it, for reading; and as Foyer, for changing its own.
live() { docker exec -i "$PG" sh -c 'exec psql -U "${POSTGRES_USER:-postgres}" -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"' _ "$@"; }
as_foyer() { docker exec -i "$PG" psql -U foyer -d foyer -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"; }
beside() { docker exec -i "$work" psql -U postgres -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"; }
dump() { docker exec "$PG" sh -c 'exec pg_dump -U "${POSTGRES_USER:-postgres}" -Fc --no-password "$0"' "$1"; }

# How many rows each table has: "table 12" a line. counts <asker> <database> <schema>, and others <asker> <database> for every schema but "mise".
ROWS="(xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', schemaname, tablename), false, true, '')))[1]::text"
counts() { "$1" -d "$2" -At -F ' ' -c "SELECT tablename, $ROWS FROM pg_tables WHERE schemaname = '$3' ORDER BY tablename COLLATE \"C\""; }
others() { "$1" -d "$2" -At -F ' ' -c "SELECT schemaname || '.' || tablename, $ROWS FROM pg_tables WHERE schemaname NOT IN ('mise', 'pg_catalog', 'information_schema') ORDER BY 1"; }
rows_in() { awk -v t="$2" '$1 == t { print $2; found = 1 } END { if (!found) print 0 }' <<<"$1"; }
in_short() { say "$(rows_in "$1" recipes) recipes, $(rows_in "$1" meal_entries) meals on the plan, $(rows_in "$1" people) people, $(rows_in "$1" product_links) products, $(rows_in "$1" freezer_batches) in the freezer"; }

nobody_in() {
    local app="$1" database="$2" n
    [ "$(docker inspect -f '{{.State.Running}}' "$app" 2>/dev/null)" != true ] || stop "The container \"$app\" is running. Stop it first."
    # Whatever it's called and wherever it runs: a part of Foyer in a container of its own, or a backup being taken.
    n="$(live -d postgres -At -c "SELECT count(*) FROM pg_stat_activity WHERE datname = '$database' AND backend_type = 'client backend' AND pid <> pg_backend_pid()")"
    [ "$n" = 0 ] || stop "Something is still connected to the database \"$database\" ($n). Stop it first."
}

agreed() {
    [ "$yes" = false ] || return 0
    [ -t 0 ] || stop "Nobody is here to say yes. Add --yes."
    local answer; printf 'Type "%s" to go on: ' "$1"; read -r answer
    [ "$answer" = "$1" ] || stop "Nothing was changed."
}

# ---- Copies, in a PostgreSQL of their own that no network reaches, gone afterwards ----

start_beside() {
    # The same build as the real one, so its files and extensions are read the same way.
    docker run -d --name "$work" --memory 1g --network none -e POSTGRES_HOST_AUTH_METHOD=trust "$(docker inspect -f '{{.Image}}' "$PG")" >/dev/null
    # Ready twice: the image starts once to set itself up.
    for _ in $(seq 90); do
        if docker logs "$work" 2>&1 | grep -q 'init process complete' && beside -d postgres -c 'SELECT 1' >/dev/null 2>&1; then return 0; fi
        sleep 1
    done
    stop "The PostgreSQL for the copies didn't start."
}
restore() { # restore <file> <database>
    beside -d postgres -c "CREATE DATABASE $2" 2>>"$dir/errors.txt" || failed "Couldn't make a place for the copy."
    docker exec -i "$work" pg_restore -U postgres -d "$2" --no-owner --no-acl --exit-on-error <"$1" 2>>"$dir/errors.txt" || failed "The backup $(basename "$1") couldn't be read back."
}

# Only what points into "mise" from outside is refused: replacing it would take that away. A link out of it, to home.people say, is Mise's own.
# It comes and goes with its table: in what's put back, and not in what today's Mise has, until Foyer's own migrations add it as it starts.
# A file that puts a schema "mise" in place of the one there, or stops without having changed anything: written <database beside> <file> <its counts>
write_file() {
    {
        # Its own beginning and end, so a file cut short changes nothing.
        cat <<'S'
BEGIN;
SET LOCAL lock_timeout = '10s';
DO $$
DECLARE what text;
BEGIN
    -- c.conrelid has the link, c.confrelid is what it points to.
    SELECT string_agg(DISTINCT n.nspname || '.' || r.relname, ', ') INTO what
    FROM pg_constraint c JOIN pg_class r ON r.oid = c.conrelid JOIN pg_namespace n ON n.oid = r.relnamespace
    WHERE c.confrelid IN (SELECT oid FROM pg_class WHERE relnamespace = to_regnamespace('mise')) AND n.nspname <> 'mise';
    IF what IS NOT NULL THEN RAISE EXCEPTION 'something outside "mise" refers to it: %', what; END IF;
    SELECT string_agg(DISTINCT n.nspname || '.' || v.relname, ', ') INTO what
    FROM pg_depend d JOIN pg_rewrite w ON w.oid = d.objid JOIN pg_class v ON v.oid = w.ev_class JOIN pg_namespace n ON n.oid = v.relnamespace
    WHERE d.classid = 'pg_rewrite'::regclass AND d.refobjid IN (SELECT oid FROM pg_class WHERE relnamespace = to_regnamespace('mise')) AND n.nspname <> 'mise';
    IF what IS NOT NULL THEN RAISE EXCEPTION 'something outside "mise" reads it: %', what; END IF;
END $$;
DROP SCHEMA IF EXISTS mise CASCADE;
S
        docker exec "$work" pg_dump -U postgres -d "$1" --no-owner --no-acl --no-comments --schema=mise || return 1
        # Every table is counted before it's kept.
        say 'DO $$'
        say 'DECLARE t record; n bigint;'
        say 'BEGIN'
        say "    FOR t IN SELECT split_part(line, ' ', 1) AS name, split_part(line, ' ', 2)::bigint AS rows FROM unnest(string_to_array('$(tr '\n' ',' <<<"$3" | sed 's/,$//')', ',')) line LOOP"
        say "        EXECUTE format('SELECT count(*) FROM mise.%I', t.name) INTO n;"
        say "        IF n <> t.rows THEN RAISE EXCEPTION '% has % rows, not %', t.name, n, t.rows; END IF;"
        say '    END LOOP;'
        say "    IF (SELECT count(*) FROM pg_tables WHERE schemaname = 'mise') <> $(wc -l <<<"$3") THEN RAISE EXCEPTION 'not the same tables'; END IF;"
        say 'END $$;'
        say 'COMMIT;'
    } | gzip >"$2.part" || return 1
    mv "$2.part" "$2"
}

# Copies of both, today's Mise's under the name it has in Foyer, and the two files: what goes in, and what puts back what was there.
prepare() {
    start_beside
    say "Backing up both databases."
    dump mise >"$dir/mise.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up today's Mise."
    dump foyer >"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up Foyer."
    say "Reading both back, beside the real ones."
    restore "$dir/mise.dump" move_mise
    restore "$dir/foyer.dump" move_foyer

    # Nothing here is expected in it but tables: anything else needs a look before it's moved.
    [ "$(beside -d move_mise -At -c "SELECT count(*) FROM pg_extension WHERE extname <> 'plpgsql'")" = 0 ] || stop "Today's Mise has an extension this doesn't know how to move."
    local as_public; as_public="$(counts beside move_mise public)"
    [ -n "$as_public" ] || stop "Today's Mise has no tables."
    beside -d move_mise -c 'ALTER SCHEMA public RENAME TO mise' -c 'CREATE SCHEMA public' 2>>"$dir/errors.txt" || failed "Couldn't rename the copy."
    new="$(counts beside move_mise mise)"
    [ "$as_public" = "$new" ] || stop "The copy lost rows on the way. Nothing was changed."
    old="$(counts beside move_foyer mise)"

    # Foyer brings the tables up to date itself as it starts, which it can only do from where it has been.
    if [ -n "$old" ]; then
        local unknown
        unknown="$(comm -23 <(beside -d move_mise -At -c "SELECT \"MigrationId\" FROM mise.\"$HISTORY\"" | sort) <(beside -d move_foyer -At -c "SELECT \"MigrationId\" FROM mise.\"$HISTORY\"" | sort))"
        [ -z "$unknown" ] || stop "Today's Mise has changes to its tables that this Foyer doesn't know: $(tr '\n' ' ' <<<"$unknown")"
    fi
    write_file move_mise "$dir/mise-in.sql.gz" "$new" 2>>"$dir/errors.txt" || failed "Couldn't write the file."
    if [ -n "$old" ]; then write_file move_foyer "$dir/mise-back.sql.gz" "$old" 2>>"$dir/errors.txt" || failed "Couldn't write the way back."; fi
}

# The move done on the copies, and undone again.
rehearse() {
    local around; around="$(others beside move_foyer)"
    gunzip -c "$dir/mise-in.sql.gz" | beside -d move_foyer >/dev/null 2>>"$dir/errors.txt" || failed "It didn't go into a copy of Foyer."
    [ "$(counts beside move_foyer mise)" = "$new" ] || stop "On a copy of Foyer, the counts differ. Nothing was changed."
    [ "$(others beside move_foyer)" = "$around" ] || stop "On a copy of Foyer, something else changed. Nothing real was."
    [ -n "$old" ] || return 0
    gunzip -c "$dir/mise-back.sql.gz" | beside -d move_foyer >/dev/null 2>>"$dir/errors.txt" || failed "On a copy of Foyer, it couldn't be undone."
    [ "$(counts beside move_foyer mise)" = "$old" ] || stop "On a copy of Foyer, undoing it didn't bring everything back."
}

replace() { # replace <file> <counts it should have>
    local around; around="$(others live foyer)"
    # Foyer's own role, so what's made is Foyer's.
    gunzip -c "$1" | as_foyer >/dev/null 2>>"$dir/errors.txt" || failed "It was refused, and Foyer is as it was."
    [ "$(counts live foyer mise)" = "$2" ] || stop "The counts differ from the copy's. Undo it: $0 undo"
    [ "$(others live foyer)" = "$around" ] || stop "Something else in Foyer's database changed meanwhile. Is it running?"
}

show() { # each table's rows, before and after
    say "Table, rows in Foyer now, rows it will have:"
    join -a1 -a2 -e - -o 0,1.2,2.2 <(sort <<<"${1:-}" | sed '/^$/d') <(sort <<<"$2") | column -t | sed 's/^/  /'
}

case "$mode" in
check)
    dir="$(mktemp -d "${MISE_MOVE_MEMORY:-/dev/shm}/mise-move.XXXXXX")"
    prepare; rehearse
    show "$old" "$new"
    say "" "A copy of today's Mise went into a copy of Foyer and out again: every table's count matched, and nothing else changed."
    say "Nothing real was changed. The copies are gone." ;;
move)
    nobody_in "$OLD_APP" mise; nobody_in "$FOYER_APP" foyer
    dir="$KEPT/$(date +%Y-%m-%d-%H%M%S)"; mkdir -p "$KEPT"; mkdir "$dir"
    prepare
    # Both are stopped, so the backups have to match them exactly.
    [ "$(counts live mise public)" = "$new" ] || stop "The backup of today's Mise doesn't match it. Nothing was changed."
    [ "$(counts live foyer mise)" = "$old" ] || stop "The backup of Foyer doesn't match it. Nothing was changed."
    rehearse
    show "$old" "$new"
    say ""
    say "This REPLACES everything in Foyer's Mise: $(in_short "$old")."
    say "With what today's Mise has:               $(in_short "$new")."
    say "Anything put in Foyer's Mise since it was last copied goes. Other parts of Foyer, and today's Mise, aren't touched."
    say "Both backups are in $dir."
    agreed replace
    nobody_in "$OLD_APP" mise; nobody_in "$FOYER_APP" foyer
    replace "$dir/mise-in.sql.gz" "$new"
    say "$new" >"$dir/moved"; [ -z "$old" ] || say "$old" >"$dir/was"
    [ "$(counts live mise public)" = "$new" ] || stop "Today's Mise changed meanwhile. Undo this, and look."
    say "Done. Every table's count matches today's Mise. Start Foyer: it brings the tables up to date, and four of Mise's own for notifications go."
    say "To go back: stop Foyer, then $0 undo"
    say "$dir holds the family's records: delete it once nobody would go back." ;;
undo)
    if [ -z "$from" ]; then for d in "$KEPT"/*/; do [ ! -e "$d/moved" ] || from="${d%/}"; done; fi
    [ -n "$from" ] && [ -e "$from/moved" ] || stop "No move is kept in ${from:-$KEPT}."
    [ -e "$from/mise-back.sql.gz" ] || stop "Foyer had no Mise before that move, so there's nothing to put back."
    gunzip -t "$from/mise-back.sql.gz" || stop "What was kept in $from can't be read."
    nobody_in "$FOYER_APP" foyer
    now="$(counts live foyer mise)"; was="$(cat "$from/was")"
    show "$now" "$was"
    say ""
    say "This REPLACES everything in Foyer's Mise: $(in_short "$now")."
    say "With what it had before the move of $(basename "$from"): $(in_short "$was")."
    say "Anything put in Foyer's Mise since then goes. A backup of Foyer as it is now is taken first. Today's Mise isn't touched."
    agreed undo
    dir="$KEPT/$(date +%Y-%m-%d-%H%M%S)-undo"; mkdir -p "$KEPT"; mkdir "$dir"
    dump foyer >"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up Foyer."
    docker exec -i "$PG" pg_restore -f /dev/null <"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "The backup of Foyer couldn't be read back."
    nobody_in "$FOYER_APP" foyer
    replace "$from/mise-back.sql.gz" "$was"
    say "Done. Every table's count is what it was. Foyer as it was just now is in $dir/foyer.dump: it holds the family's records." ;;
esac
