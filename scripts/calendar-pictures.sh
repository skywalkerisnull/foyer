#!/usr/bin/env bash
# scripts/calendar-pictures.sh [folder]: pictures of the calendar's three views at 390 and 1280 px, light and dark, with an invented family's busy month, and how big each page is on a phone.
# Starts containers (PostgreSQL, the mock sign-in, a browser), as the browser tests do.
set -euo pipefail
cd "$(dirname "$0")/.."
export FOYER_SHOTS; FOYER_SHOTS=$(realpath -m "${1:-calendar-pictures}")
mkdir -p "$FOYER_SHOTS"
dotnet test tests/Foyer.EndToEndTests --nologo -v q --filter "FullyQualifiedName~CalendarJourneyTests.Pictures"
cat "$FOYER_SHOTS/calendar-sizes.txt"
ls "$FOYER_SHOTS"/calendar-*.png
