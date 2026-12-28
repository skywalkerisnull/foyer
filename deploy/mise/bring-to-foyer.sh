#!/usr/bin/env bash
# Mise's records, from today's Mise into Foyer. On the machine with the databases, from anywhere (docs/mise/switching-over.md):
#   bring-to-foyer.sh check           the whole move on copies of both databases, beside the real ones. Changes nothing. Both can be running
#   bring-to-foyer.sh move [--yes]    the real one: Foyer's schema "mise" is replaced, all of it or nothing. Both must be stopped
#   bring-to-foyer.sh undo [--yes] [<folder>]
#                                     puts back what Foyer's "mise" held before the last move, or before the one kept in <folder>
# Today's Mise is only ever read. Nothing else in Foyer's database is touched. It prints how many rows, never what's in them.
# While it runs, copies of both databases are kept in memory: it says how much, and stops if there isn't that much.
set -euo pipefail
umask 077; export LC_ALL=C
PG="${MISE_MOVE_POSTGRES:-postgres}"        # the container with both databases
OLD_APP="${MISE_MOVE_MISE:-mise}"           # today's Mise, and Foyer
FOYER_APP="${MISE_MOVE_FOYER:-foyer}"
KEPT="${MISE_MOVE_KEPT:-$HOME/mise-move}"   # where the backups go
HISTORY='__EFMigrationsHistory'

say() { printf '%s\n' "$*"; }
stop() { printf '%s\n' "$*" >&2; exit 1; }
usage() { sed -n '2,8s/^# \{0,1\}//p' "$0" >&2; exit 64; }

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

work="mise-move-$$"; dir=""; begun=""
cleanup() {
    docker rm -fv "$work" >/dev/null 2>&1 || true
    # A check leaves nothing behind: its copies are the family's records.
    [ "$mode" != check ] || [ -z "$dir" ] || rm -rf "$dir"
}
trap cleanup EXIT
# What PostgreSQL says of a failure can have a row in it, so it goes to a file and not the screen.
failed() {
    local why="$dir/errors.txt"
    if [ "$mode" = check ]; then
        # The rest of a check goes, but not why it failed.
        mkdir -p "$KEPT"; why="$KEPT/check-errors-$(date +%Y-%m-%d-%H%M%S).txt"; cp "$dir/errors.txt" "$why"
    fi
    stop "$1 What PostgreSQL said is in $why, which may hold records."
}

docker info >/dev/null 2>&1 || stop "Docker isn't answering."
[ "$(docker inspect -f '{{.State.Running}}' "$PG" 2>/dev/null)" = true ] || stop "The container \"$PG\" isn't running."

# ---- Asking PostgreSQL ----

# Rows are compared as text, which these decide.
SAME='-c timezone=UTC -c datestyle=ISO -c intervalstyle=postgres -c extra_float_digits=1 -c bytea_output=hex'
# As whoever runs it, for reading; and as Foyer, for changing its own.
live() { docker exec -i -e PGOPTIONS="$SAME" "$PG" sh -c 'exec psql -U "${POSTGRES_USER:-postgres}" -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"' _ "$@"; }
as_foyer() { docker exec -i -e PGOPTIONS="$SAME ${READ_ONLY:+-c default_transaction_read_only=on}" "$PG" psql -U foyer -d foyer -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"; }
beside() { docker exec -i -e PGOPTIONS="$SAME" "$work" psql -U postgres -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"; }
beside_as_foyer() { docker exec -i -e PGOPTIONS="$SAME" "$work" psql -U foyer -d move_foyer -X -q -v ON_ERROR_STOP=1 -v VERBOSITY=terse "$@"; }
dump() { docker exec "$PG" sh -c 'exec pg_dump -U "${POSTGRES_USER:-postgres}" -Fc --no-password "$0"' "$1"; }

# What each table holds, a line each: its name, how many rows, and a checksum of them all, in whatever order they're kept.
# holds <asker> <database> <schema>, and others <asker> <database> for every schema but "mise".
SUM="count(*), coalesce(md5(string_agg(md5(t::text), '' ORDER BY md5(t::text) COLLATE \"C\")), '-')"
EACH="(xpath('/row/c/text()', query_to_xml(format(\$q\$SELECT concat_ws(' ', $SUM) AS c FROM %I.%I t\$q\$, schemaname, tablename), false, true, '')))[1]::text"
holds() { "$1" -d "$2" -At -F ' ' -c "SELECT tablename, $EACH FROM pg_tables WHERE schemaname = '$3' ORDER BY tablename COLLATE \"C\""; }
others() { "$1" -d "$2" -At -F ' ' -c "SELECT schemaname || '.' || tablename, $EACH FROM pg_tables WHERE schemaname NOT IN ('mise', 'pg_catalog', 'information_schema') ORDER BY 1"; }
rows_in() { awk -v t="$2" '$1 == t { print $2; found = 1 } END { if (!found) print 0 }' <<<"$1"; }
in_short() { say "$(rows_in "$1" recipes) recipes, $(rows_in "$1" meal_entries) meals on the plan, $(rows_in "$1" people) people, $(rows_in "$1" product_links) products, $(rows_in "$1" freezer_batches) in the freezer"; }

nobody_in() {
    local app="$1" database="$2" n
    [ "$(docker inspect -f '{{.State.Running}}' "$app" 2>/dev/null)" != true ] || stop "The container \"$app\" is running. Stop it first."
    # Whatever it's called and wherever it runs: a part of Foyer in a container of its own, or a backup being taken.
    n="$(live -d postgres -At -c "SELECT count(*) FROM pg_stat_activity WHERE datname = '$database' AND backend_type = 'client backend' AND pid <> pg_backend_pid()")"
    [ "$n" = 0 ] || stop "Something is still connected to the database \"$database\" ($n). Stop it first."
}

# What only the real database can say. Asked as Foyer, whose role makes the change, and reading only.
MAY_NOT="SELECT 'make a schema' WHERE NOT has_database_privilege(current_database(), 'CREATE')
UNION ALL SELECT 'replace the schema mise' FROM pg_namespace WHERE nspname = 'mise' AND pg_get_userbyid(nspowner) <> current_user
UNION ALL SELECT 'replace mise.' || relname FROM pg_class WHERE relnamespace = to_regnamespace('mise') AND relkind IN ('r', 'p', 'v', 'm', 'S', 'f') AND pg_get_userbyid(relowner) <> current_user"
foyer_may() {
    local not
    not="$(READ_ONLY=1 as_foyer -At -c "$MAY_NOT" 2>/dev/null)" || stop "Foyer's own role can't reach its database from here. Nothing was changed."
    [ -z "$not" ] || stop "Foyer's own role may not: $(paste -sd , <<<"$not" | sed 's/,/, /g'). Look at who owns them. Nothing was changed."
    # Foyer gives nobody any, so this is somebody's own doing.
    not="$(live -d foyer -At -c "SELECT count(DISTINCT a.grantee) FROM pg_class c, aclexplode(c.relacl) a WHERE c.relnamespace = to_regnamespace('mise') AND a.grantee <> c.relowner")"
    [ "$not" = 0 ] || say "NOTE: $not other role(s) have been let into Foyer's Mise in the database. That isn't kept: give it again afterwards."
}

agreed() {
    [ "$yes" = false ] || return 0
    [ -t 0 ] || stop "Nobody is here to say yes. Add --yes."
    local answer; printf 'Type "%s" to go on: ' "$1"; read -r answer
    [ "$answer" = "$1" ] || stop "Nothing was changed."
}

# ---- Copies, in a PostgreSQL of their own that no network reaches, gone afterwards ----

start_beside() {
    local size need free
    size="$(live -d postgres -At -c "SELECT (sum(pg_database_size(datname)) / 1048576)::int FROM pg_database WHERE datname IN ('mise', 'foyer')")"
    need=$((size * 3 + 700)); free="$(awk '/^MemAvailable/ { print int($2 / 1024) }' /proc/meminfo)"
    say "Both databases together are $size MB. Their copies may take $need MB of memory, of $free MB free."
    [ "$free" -gt $((need + size)) ] || stop "That's too little to spare. Nothing was changed."
    # The same build as the real one, so its files and extensions are read the same way. What it holds is only in memory, and it goes
    # by itself after an hour, so nothing is left behind even if this is killed.
    docker run -d --rm --name "$work" --memory "${need}m" --memory-swap "${need}m" --tmpfs "/var/lib/postgresql/data:size=$((need - 300))m" --network none \
        -e POSTGRES_HOST_AUTH_METHOD=trust "$(docker inspect -f '{{.Image}}' "$PG")" \
        timeout -k 10 3600 docker-entrypoint.sh postgres -c fsync=off -c wal_level=minimal -c max_wal_senders=0 -c max_wal_size=128MB >/dev/null
    # Ready twice: the image starts once to set itself up.
    for _ in $(seq 90); do
        if docker logs "$work" 2>&1 | grep -q 'init process complete' && beside -d postgres -c 'SELECT 1' >/dev/null 2>&1; then return 0; fi
        sleep 1
    done
    stop "The PostgreSQL for the copies didn't start. Nothing was changed."
}
restore() { # restore <file> <database> <options>
    beside -d postgres -c "CREATE DATABASE $2" 2>>"$dir/errors.txt" || failed "Couldn't make a place for the copy. Nothing was changed."
    docker exec -i "$work" pg_restore -U postgres -d "$2" "${@:3}" --exit-on-error <"$1" 2>>"$dir/errors.txt" || failed "The backup $(basename "$1") couldn't be read back. Nothing was changed."
}

# A file that puts a schema "mise" in place of the one there, or stops without having changed anything: written <database beside> <file> <what it holds>
# It refuses if anything outside "mise" points into it, which replacing it would take away. A link the other way, to home.people say, is
# Mise's own and goes with its table: it's in what's put back, and Foyer's migrations add it to what today's Mise had.
write_file() {
    {
        # Its own beginning and end, so a file cut short changes nothing.
        cat <<'S'
BEGIN;
SET LOCAL lock_timeout = '10s';
DO $$
DECLARE what text;
BEGIN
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
        # Its own settings begin by doing away with the limit above.
        docker exec "$work" pg_dump -U postgres -d "$1" --no-owner --no-acl --no-comments --schema=mise | sed '1,60{/^SET lock_timeout = 0;$/d}' || return 1
        cat <<'S'
DO $$ BEGIN
    -- What phones kept from before this isn't done to these records: src/Foyer.Host/Infrastructure/BeforeReplaced.cs reads it.
    EXECUTE format('COMMENT ON SCHEMA mise IS %L', 'Replaced ' || to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"'));
END $$;
-- Every table is counted and its rows compared before any of it is kept.
DO $$
DECLARE
    t record; n bigint; sum text;
    want text := '
S
        say "$3"
        cat <<S
';
BEGIN
    FOR t IN SELECT split_part(line, ' ', 1) AS name, split_part(line, ' ', 2) AS rows, split_part(line, ' ', 3) AS sum FROM unnest(string_to_array(btrim(want, E'\\n'), E'\\n')) line LOOP
        EXECUTE format(\$q\$SELECT $SUM FROM mise.%I t\$q\$, t.name) INTO n, sum;
        IF n::text <> t.rows THEN RAISE EXCEPTION '% has % rows, not %', t.name, n, t.rows; END IF;
        IF sum <> t.sum THEN RAISE EXCEPTION '% has rows that differ', t.name; END IF;
    END LOOP;
    IF (SELECT count(*) FROM pg_tables WHERE schemaname = 'mise') <> $(wc -l <<<"$3") THEN RAISE EXCEPTION 'not the same tables'; END IF;
END \$\$;
COMMIT;
S
    } | gzip >"$2.part" || return 1
    mv "$2.part" "$2"
}

# Copies of both, today's Mise's under the name it has in Foyer, and the two files: what goes in, and what puts back what was there.
prepare() {
    start_beside
    say "Backing up both databases."
    dump mise >"$dir/mise.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up today's Mise. Nothing was changed."
    dump foyer >"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up Foyer. Nothing was changed."
    say "Reading both back, beside the real ones."
    restore "$dir/mise.dump" move_mise --no-owner --no-acl
    # Foyer's with whose each thing is, since the real change is made as Foyer: the roles' names, without their passwords.
    live -d postgres -At -c "SELECT format('CREATE ROLE %I LOGIN;', rolname) FROM pg_roles WHERE rolname !~ '^pg_' AND rolname <> 'postgres'" | beside -d postgres 2>>"$dir/errors.txt" || failed "Couldn't make the roles for the copy. Nothing was changed."
    restore "$dir/foyer.dump" move_foyer
    beside -d postgres -c 'ALTER DATABASE move_foyer OWNER TO foyer'

    # Nothing here is expected in it but tables: anything else needs a look before it's moved.
    [ "$(beside -d move_mise -At -c "SELECT count(*) FROM pg_extension WHERE extname <> 'plpgsql'")" = 0 ] || stop "Today's Mise has an extension this doesn't know how to move."
    local as_public; as_public="$(holds beside move_mise public)"
    [ -n "$as_public" ] || stop "Today's Mise has no tables."
    beside -d move_mise -c 'ALTER SCHEMA public RENAME TO mise' -c 'CREATE SCHEMA public' 2>>"$dir/errors.txt" || failed "Couldn't rename the copy. Nothing was changed."
    new="$(holds beside move_mise mise)"
    [ "$as_public" = "$new" ] || stop "The copy lost rows on the way. Nothing was changed."
    old="$(holds beside move_foyer mise)"

    # Foyer brings the tables up to date itself as it starts, which it can only do from where it has been.
    if [ -n "$old" ]; then
        local unknown
        unknown="$(comm -23 <(beside -d move_mise -At -c "SELECT \"MigrationId\" FROM mise.\"$HISTORY\"" | sort) <(beside -d move_foyer -At -c "SELECT \"MigrationId\" FROM mise.\"$HISTORY\"" | sort))"
        [ -z "$unknown" ] || stop "Today's Mise has changes to its tables that this Foyer doesn't know: $(tr '\n' ' ' <<<"$unknown")"
    fi
    write_file move_mise "$dir/mise-in.sql.gz" "$new" 2>>"$dir/errors.txt" || failed "Couldn't write the file. Nothing was changed."
    if [ -n "$old" ]; then write_file move_foyer "$dir/mise-back.sql.gz" "$old" 2>>"$dir/errors.txt" || failed "Couldn't write the way back. Nothing was changed."; fi
}

# The move done on the copies, as Foyer, and undone again.
rehearse() {
    local around; around="$(others beside move_foyer)"
    gunzip -c "$dir/mise-in.sql.gz" | beside_as_foyer >/dev/null 2>>"$dir/errors.txt" || failed "It didn't go into a copy of Foyer. Nothing real was changed."
    [ "$(holds beside move_foyer mise)" = "$new" ] || stop "On a copy of Foyer, the rows differ. Nothing real was changed."
    [ "$(others beside move_foyer)" = "$around" ] || stop "On a copy of Foyer, something else changed. Nothing real was."
    [ -n "$old" ] || return 0
    gunzip -c "$dir/mise-back.sql.gz" | beside_as_foyer >/dev/null 2>>"$dir/errors.txt" || failed "On a copy of Foyer, it couldn't be undone. Nothing real was changed."
    [ "$(holds beside move_foyer mise)" = "$old" ] || stop "On a copy of Foyer, undoing it didn't bring everything back. Nothing real was changed."
}

replace() { # replace <file> <what it should hold> <the folder that undoes it>
    local around before; around="$(others live foyer)"; before="$(holds live foyer mise)"
    # Foyer's own role, so what's made is Foyer's.
    if ! gunzip -c "$1" | as_foyer >/dev/null 2>>"$dir/errors.txt"; then
        # Refused, or done and only the answer lost.
        [ "$(holds live foyer mise)" = "$before" ] || failed "Something went wrong, and Foyer's Mise isn't as it was. To put it back: $0 undo $3"
        [ -z "$begun" ] || rm -f "$dir/started"
        failed "It was refused, and Foyer is as it was."
    fi
    [ "$(holds live foyer mise)" = "$2" ] || stop "The rows differ from the copy's. To put it back: $0 undo $3"
    [ "$(others live foyer)" = "$around" ] || stop "Something else in Foyer's database changed meanwhile. Is it running?"
}

show() { # each table's rows, before and after
    say "Table, rows in Foyer now, rows it will have:"
    join -a1 -a2 -e - -o 0,1.2,2.2 <(sort <<<"${1:-}" | sed '/^$/d') <(sort <<<"$2") | column -t | sed 's/^/  /'
}

case "$mode" in
check)
    foyer_may
    dir="$(mktemp -d "${MISE_MOVE_MEMORY:-/dev/shm}/mise-move.XXXXXX")"
    prepare; rehearse
    show "$old" "$new"
    say "" "A copy of today's Mise went into a copy of Foyer and out again: every table had the same rows, and nothing else changed."
    say "Nothing real was changed. The copies are gone." ;;
move)
    foyer_may
    nobody_in "$OLD_APP" mise; nobody_in "$FOYER_APP" foyer
    dir="$KEPT/$(date +%Y-%m-%d-%H%M%S)"; mkdir -p "$KEPT"; mkdir "$dir"
    prepare
    # Both are stopped, so the backups have to match them exactly.
    [ "$(holds live mise public)" = "$new" ] || stop "The backup of today's Mise doesn't match it. Nothing was changed."
    [ "$(holds live foyer mise)" = "$old" ] || stop "The backup of Foyer doesn't match it. Nothing was changed."
    rehearse
    show "$old" "$new"
    say ""
    say "This REPLACES everything in Foyer's Mise: $(in_short "$old")."
    say "With what today's Mise has:               $(in_short "$new")."
    say "Anything put in Foyer's Mise since it was last copied goes. Other parts of Foyer, and today's Mise, aren't touched."
    say "Both backups are in $dir."
    agreed replace
    nobody_in "$OLD_APP" mise; nobody_in "$FOYER_APP" foyer
    # Before anything changes: if this is cut off from here on, undo still knows of it.
    [ -z "$old" ] || say "$old" >"$dir/was"
    say "$new" >"$dir/started"; begun=true
    say "Replacing it now. If you lose sight of this, see how it went, and to go back: $0 undo $dir"
    replace "$dir/mise-in.sql.gz" "$new" "$dir"
    mv "$dir/started" "$dir/moved"
    [ "$(holds live mise public)" = "$new" ] || stop "Today's Mise changed meanwhile. Undo this, and look: $0 undo $dir"
    say "Done. Every table has the rows today's Mise has. Start Foyer: it brings the tables up to date, and four of Mise's own for notifications go."
    say "To go back: stop Foyer, then $0 undo $dir"
    say "$dir holds ALL of Foyer's records, every part's, besides Mise's: delete it once nobody would go back." ;;
undo)
    if [ -z "$from" ]; then
        last=""
        for d in "$KEPT"/*/; do
            case "$d" in *-undo/ | *'*/') continue ;; esac
            last="${d%/}"; if [ -e "$d/moved" ] || [ -e "$d/started" ]; then from="$last"; fi
        done
        [ -z "$from" ] || [ "$from" = "$last" ] || stop "The last move, in $last, never changed Foyer. If it's the one before that you want to undo, name it: $0 undo $from"
    fi
    from="${from%/}"
    [ -n "$from" ] && { [ -e "$from/moved" ] || [ -e "$from/started" ]; } || stop "No move is kept in ${from:-$KEPT}."
    say "Undoing the move in $from."
    [ -e "$from/moved" ] || say "It was cut off before it could say how it went. Either way, this puts back what was there before it."
    [ -e "$from/mise-back.sql.gz" ] || stop "Foyer had no Mise before that move, so there's nothing to put back."
    [ "$(gunzip -c "$from/mise-back.sql.gz" 2>/dev/null | tail -n 1)" = 'COMMIT;' ] || stop "What was kept in $from isn't whole, or can't be read. Nothing was changed. $from/foyer.dump has it too."
    foyer_may
    nobody_in "$FOYER_APP" foyer
    now="$(holds live foyer mise)"; was="$(cat "$from/was")"
    show "$now" "$was"
    say ""
    say "This REPLACES everything in Foyer's Mise: $(in_short "$now")."
    say "With what it had before the move:         $(in_short "$was")."
    say "Anything put in Foyer's Mise since then goes. A backup of Foyer as it is now is taken first. Today's Mise isn't touched."
    agreed undo
    dir="$KEPT/$(date +%Y-%m-%d-%H%M%S)-undo"; mkdir -p "$KEPT"; mkdir "$dir"
    dump foyer >"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "Couldn't back up Foyer. Nothing was changed."
    docker exec -i "$PG" pg_restore -f /dev/null <"$dir/foyer.dump" 2>>"$dir/errors.txt" || failed "The backup of Foyer couldn't be read back. Nothing was changed."
    nobody_in "$FOYER_APP" foyer
    replace "$from/mise-back.sql.gz" "$was" "$from"
    say "Done. Every table has the rows it had. Foyer as it was just now, ALL of it, is in $dir/foyer.dump: delete it once nobody would want it." ;;
esac
