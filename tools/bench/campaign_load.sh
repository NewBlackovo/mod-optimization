#!/usr/bin/env bash
# Campaign load-time measurement on the real dedicated server (needs RGStress enabled).
# Usage: campaign_load.sh OUT_DIR PROFILE ITEMS CYCLES [TRACE=0]
#   PROFILE: baseline|optimized   ITEMS: extra items spawned into the main sub (crates of 12)
#   CYCLES:  number of "leave outpost -> connection level -> dock -> next outpost" cycles
#   TRACE=2: perf record of the whole run with CLOCK_MONOTONIC timestamps (match [RGTime] mono=)
# Optional load (env): MONSTERS=N HUMANS=N AFF=K spawned before every load leg (K afflictions
# per living character), RELOAD=1 = afterwards end the campaign round ("settle out": EndGame + save)
# and load the same save again from the lobby ("load into campaign").
# GC profile as in stress.sh (GCPROFILE=desktop default).
set -euo pipefail
export PATH="$PATH:$HOME/.dotnet/tools"
exec 9>/tmp/rg-bench.lock; flock -w 600 9 || { echo "another benchmark holds /tmp/rg-bench.lock"; exit 1; }
OUT="$1"; PROFILE="$2"; ITEMS="$3"; CYCLES="$4"; TRACE="${5:-0}"
SRV="${SRV:-/opt/barotrauma-server}"; SERVER_PY="${SERVER_PY:-/opt/baro-tools/server.py}"; LOG=/tmp/baro.log; CMD=/tmp/baro.cmd
GCPROFILE="${GCPROFILE:-desktop}"; [ "$GCPROFILE" = desktop ] && export DOTNET_GCgen0size=0x1000000
[ "$TRACE" = 2 ] && export DOTNET_PerfMapEnabled=1 DOTNET_EnableWriteXorExecute=0
PERF=$(ls /usr/lib/linux-tools/*/perf 2>/dev/null | head -1)
mkdir -p "$OUT"; echo "$GCPROFILE" > "$OUT/gcprofile"
count() { local c; c=$(grep -c "$1" "$LOG" 2>/dev/null) || true; echo "${c:-0}"; }
wait_count() { local i=0; until [ "$(count "$1")" -ge "$2" ]; do sleep 1; i=$((i+1)); [ $i -ge "$3" ] && return 1; done; return 0; }
# A FIFO write blocks forever when the server is gone: give up after 5 s.
send() { timeout 5 bash -c 'echo "$1" > "$2"' _ "$1" "$CMD" || { echo "server console not reachable (send: $1)"; return 1; }; }
stop_server() {
  if pgrep -f "DedicatedServer" >/dev/null; then send "exit" || true; sleep 8; fi
  pkill -x -f "\S*python3\S* \S*/server(_pep)?\.py" 2>/dev/null || true; pkill -f "^\./DedicatedServer" 2>/dev/null || true; sleep 2
}
stop_server
printf 'profile=%s\n' "$PROFILE" > "$SRV/ReboundGuardSettings.txt"
[ -n "${EXTRA_SETTINGS:-}" ] && printf '%b\n' "$EXTRA_SETTINGS" >> "$SRV/ReboundGuardSettings.txt"
rm -f "$LOG"; nohup "$SERVER_PY" >/dev/null 2>&1 &
wait_count "Server started" 1 240 || { echo "server did not start"; exit 1; }
wait_count "RGStress\] test harness loaded" 1 120 || { echo "RGStress missing"; exit 1; }
tracepid=""
if [ "$TRACE" = 2 ]; then
  pid=$(pgrep -f "^./DedicatedServer" | head -1)
  "$PERF" record -k mono -F 499 -g -p "$pid" -o "$OUT/perf.data" >"$OUT/perf.log" 2>&1 &
  tracepid=$!
fi
send "gamemode campaign"; sleep 2; send "y"; sleep 2; send "rgcamp$(date +%s)"
wait_count "MARK Round started" 1 300 || { echo "campaign did not start"; exit 1; }
sleep 8
[ "$ITEMS" -gt 0 ] && { send "rgstress items $ITEMS"; sleep 20; }
MONSTERS="${MONSTERS:-0}"; HUMANS="${HUMANS:-0}"; AFF="${AFF:-0}"
load_round() {   # entities and afflictions present when the next load starts
  [ "$HUMANS" -gt 0 ] && { send "rgstress humans $HUMANS"; sleep 4; }
  [ "$MONSTERS" -gt 0 ] && { send "rgstress monsters $MONSTERS"; sleep 4; }
  [ "$AFF" -gt 0 ] && { send "rgstress afflictions $AFF"; sleep 2; }
  send "rgstress report"; sleep 2
}
rounds=1
for c in $(seq 1 "$CYCLES"); do
  for leg in leave dock; do
    load_round
    send "rgstress cycle"; rounds=$((rounds+1))
    wait_count "MARK Round started" "$rounds" 300 || { echo "cycle $c $leg did not finish"; break 2; }
    sleep 8
  done
done
if [ "${RELOAD:-0}" = 1 ]; then
  load_round
  save=$(grep -o "rgcamp[0-9]*" "$LOG" | head -1)
  echo "[RGTime] MARKSH settle-out $(date +%s.%N)" >> "$OUT/shell.log"
  send "rgstress mark settle"; sleep 1; send "end"
  wait_count "MARK Ending the round" $((rounds+1)) 300 || true
  sleep 15
  send "rgstress mark reload"; send "gamemode campaign"; sleep 2; send "n"; sleep 3
  idx=$(grep -E "^ +[0-9]+\. .*${save}\.save" "$LOG" | tail -1 | sed -E 's/^ +([0-9]+)\..*/\1/')
  echo "reload save=$save index=$idx" >> "$OUT/shell.log"
  starts=$(count "MARK Starting a new round")
  send "${idx:-0}"; rounds=$((rounds+1))
  # Only nudge with "start" if loading the save did not begin a round by itself; a second
  # start while the round is loading reloads the whole save again.
  sleep 20
  if [ "$(count "MARK Starting a new round")" -le "$starts" ]; then send "start"; fi
  wait_count "MARK Round started" "$rounds" 300 || echo "reload did not finish" >> "$OUT/shell.log"
  sleep 5
  ls -la "/root/.local/share/Daedalic Entertainment GmbH/Barotrauma/Multiplayer/${save}.save" >> "$OUT/shell.log" 2>&1 || true
fi
[ -n "$tracepid" ] && { kill -INT "$tracepid" 2>/dev/null || true; wait "$tracepid" || true; cp /tmp/perf-"$pid".map "$OUT/perf.map" 2>/dev/null || true; }
cp "$LOG" "$OUT/console.log"
grep "\[RGTime\]" "$LOG" > "$OUT/rgtime.log" || true
stop_server; rm -f "$SRV/ReboundGuardSettings.txt"
echo "done: $OUT ($(grep -c 'MARK Round started' "$OUT/rgtime.log") rounds)"
