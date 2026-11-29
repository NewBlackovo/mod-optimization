#!/usr/bin/env bash
# A/B benchmark of Rebound Guard on a real dedicated server (TSM-MISSIONS cloud-server setup:
# /opt/barotrauma-server, /opt/baro-tools/server.py with /tmp/baro.cmd and /tmp/baro.log).
# Usage: bench.sh OUT_DIR "baseline optimized baseline optimized" [SEED] [SCENARIO]
#   SCENARIO: idle (default) or combat (spawns monsters inside the sub after start)
# Each run: restart the server with ReboundGuardSettings.txt profile=<p>, fixed seed, start a
# round, keep the metrics CSV until the round ends (empty servers end after ~120 s).
set -euo pipefail
OUT="$1"; PROFILES="$2"; SEED="${3:-reboundguard}"; SCENARIO="${4:-idle}"
SRV=/opt/barotrauma-server; LOG=/tmp/baro.log; CMD=/tmp/baro.cmd
mkdir -p "$OUT"

wait_for() { # pattern timeout_s
  local i=0; until grep -q "$1" "$LOG" 2>/dev/null; do sleep 1; i=$((i+1)); [ $i -ge "$2" ] && return 1; done; return 0; }
send() { echo "$1" > "$CMD"; }
stop_server() {
  if pgrep -f "$SRV/DedicatedServer|./DedicatedServer" >/dev/null; then send "exit" || true; sleep 8; fi
  pkill -f "baro-tools/server.py" 2>/dev/null || true; pkill -f "DedicatedServer" 2>/dev/null || true; sleep 2
}

run=0
for profile in $PROFILES; do
  run=$((run+1))
  stop_server
  printf 'profile=%s\n' "$profile" > "$SRV/ReboundGuardSettings.txt"
  before=$(ls "$SRV/ReboundGuardReports" 2>/dev/null | wc -l)
  rm -f "$LOG"; nohup /opt/baro-tools/server.py >/dev/null 2>&1 &
  wait_for "Server started" 240 || { echo "server did not start"; exit 1; }
  wait_for "ReboundGuard\] loaded" 120 || { echo "mod did not load"; cp "$LOG" "$OUT/run${run}_${profile}.console.log"; exit 1; }
  send "seed $SEED"; sleep 1; send "start"
  wait_for "Round started" 240 || { echo "round did not start"; exit 1; }
  if [ "$SCENARIO" = combat ]; then
    sleep 5
    for i in 1 2 3 4 5 6; do send "spawn crawler inside"; sleep 0.5; send "spawn mudraptor inside"; sleep 0.5; done
  fi
  wait_for "Round ended" 400 || true
  sleep 3
  csv=$(ls -t "$SRV"/ReboundGuardReports/*_metrics.csv | head -1)
  logf=$(ls -t "$SRV"/ReboundGuardReports/*_server_*.log | grep -v metrics | head -1)
  cp "$csv" "$OUT/run${run}_${profile}.csv"; cp "$logf" "$OUT/run${run}_${profile}.log"; cp "$LOG" "$OUT/run${run}_${profile}.console.log"
  echo "run $run ($profile): $(wc -l < "$OUT/run${run}_${profile}.csv") csv lines"
done
stop_server
rm -f "$SRV/ReboundGuardSettings.txt"
echo "done: $OUT"
