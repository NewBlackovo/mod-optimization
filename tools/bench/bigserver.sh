#!/usr/bin/env bash
# Standard large-server stress test (the user's reference scene): 70 creatures (50 inside, 20 outside),
# ~7,000 items (loose items fill up to the target) and ~10,000 physics bodies, plus fake players.
# Everyone gets godmode so the creature/player counts stay fixed for the whole measurement (A/B stable).
# Usage: FAKE=<fakeclients build dir> bigserver.sh OUT "baseline optimized optimized baseline" [PLAYERS=8] [MEASURE_S=60] [TRACE=0]
# Runs tools/bench/mp.sh (needs RequireAuthentication="False", MaxPlayers >= PLAYERS on the test server).
set -euo pipefail
DIR="$(cd "$(dirname "$0")" && pwd)"
OUT="$1"; PROFILES="$2"; PLAYERS="${3:-8}"; MEASURE="${4:-60}"; TRACE="${5:-0}"
exec bash "$DIR/mp.sh" "$OUT" "$PROFILES" "$PLAYERS" "$MEASURE" "$TRACE" "rgstress bigserver"
