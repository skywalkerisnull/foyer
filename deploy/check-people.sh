#!/usr/bin/env bash
# Whether anybody is in Foyer twice, for before and after a deploy of ADR-0014. On the machine with the databases:
#   check-people.sh [database]     foyer unless said, in the container "postgres" unless FOYER_POSTGRES says another
# It only reads, in a transaction that can't write, and prints counts: never a name, a subject or an id. It exits with 1 when a count isn't what it should be.
# Run it before going back a version as well: the lines that begin GOING BACK count who would get in again, or be an adult again.
# Assistants' tokens aren't kept anywhere, so whose they are is told by what they've been able to do.
set -euo pipefail
cd "$(dirname "$0")"
out=$(docker exec -i -e PGOPTIONS="-c default_transaction_read_only=on -c statement_timeout=30s -c lock_timeout=2s" "${FOYER_POSTGRES:-postgres}" \
  psql -U foyer -d "${1:-foyer}" -X -q -At -F '|' -v ON_ERROR_STOP=1 -v VERBOSITY=terse < check-people.sql)
awk -F '|' '{ odd = $3 != "" && $2 != "not known yet" && $3 != "should be " $2; bad += odd; printf "%s %13s  %s%s\n", odd ? "!" : " ", $2, $1, $3 == "" ? "" : " (" $3 ")" } END { exit bad > 0 }' <<<"$out"
