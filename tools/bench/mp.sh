#!/usr/bin/env bash
# Multiplayer load A/B on the real dedicated server with protocol-level fake clients
# (tools/fakeclients, built to $FAKE). Needs RequireAuthentication="False" and MaxPlayers >= N in
# the test server's serversettings.xml.
# Usage: mp.sh OUT_DIR "baseline optimized ..." PLAYERS [MEASURE_S=120] [TRACE=0] [EXTRA_CMD; EXTRA_CMD2 ...]
# Each run: fresh server with profile=<p>; N clients join (200 ms apart) and wait in the lobby;
# start; clients finalize and walk; optional EXTRA_CMD (e.g. "rgstress monsters 20"); settle
# 20 s; measure MEASURE_S (metrics CSV windows; TRACE=2: perf on the server); end.
# The fake clients run pinned to the last CPU (taskset) so they compete less with the server.
set -euo pipefail
exec 9>/tmp/rg-bench.lock; flock -w 600 9 || { echo "another benchmark holds /tmp/rg-bench.lock"; exit 1; }
OUT="$1"; PROFILES="$2"; PLAYERS="$3"; MEASURE="${4:-120}"; TRACE="${5:-0}"; EXTRA_CMD="${6:-}"
SRV="${SRV:-/opt/barotrauma-server}"; SERVER_PY="${SERVER_PY:-/opt/baro-tools/server.py}"; FAKE="${FAKE:?set FAKE to the fakeclients build dir}"
LOG=/tmp/baro.log; CMD=/tmp/baro.cmd; SEED="${SEED:-rgstress}"
mkdir -p "$OUT"; echo "${GCPROFILE:-desktop}" > "$OUT/gcprofile"
[ "${GCPROFILE:-desktop}" = desktop ] && export DOTNET_GCgen0size=0x1000000
[ "$TRACE" = 2 ] && export DOTNET_PerfMapEnabled=1 DOTNET_EnableWriteXorExecute=0
PERF=$(ls /usr/lib/linux-tools/*/perf 2>/dev/null | head -1); LASTCPU=$(( $(nproc) - 1 ))
wait_for() { local i=0; until grep -q "$1" "$LOG" 2>/dev/null; do sleep 1; i=$((i+1)); [ $i -ge "$2" ] && return 1; done; return 0; }
send() { timeout 5 bash -c 'echo "$1" > "$2"' _ "$1" "$CMD" || { echo "server console not reachable (send: $1)"; return 1; }; }
stop_server() {
  if pgrep -f "^\./DedicatedServer" >/dev/null; then send "exit" || true; sleep 8; fi
  pkill -x -f "\S*python3\S* \S*/server(_pep)?\.py" 2>/dev/null || true; pkill -f "^\./DedicatedServer" 2>/dev/null || true; sleep 2
}
run=0
for profile in $PROFILES; do
  run=$((run+1)); tag="run${run}_${profile}"
  stop_server; pkill -f "fakeclients.dll" 2>/dev/null || true
  printf 'profile=%s\n' "$profile" > "$SRV/ReboundGuardSettings.txt"
  [ -n "${EXTRA_SETTINGS:-}" ] && printf '%b\n' "$EXTRA_SETTINGS" >> "$SRV/ReboundGuardSettings.txt"
  rm -f "$LOG"; nohup "$SERVER_PY" >/dev/null 2>&1 9>&- &
  wait_for "Server started" 240 || { echo "server did not start"; exit 1; }
  wait_for "ReboundGuard\] loaded" 120 || { echo "mod did not load"; exit 1; }
  wait_for "RGStress\] test harness loaded" 60 || { echo "RGStress missing"; exit 1; }
  fakepid=""
  if [ "$PLAYERS" -gt 0 ]; then
    total=$(( 60 + PLAYERS / 5 + 20 + ${PRE_SLEEP:-0} + ${POST_SLEEP:-0} + MEASURE + 60 ))
    taskset -c "$LASTCPU" dotnet "$FAKE/fakeclients.dll" 127.0.0.1 27015 "$PLAYERS" "$total" > "$OUT/$tag.fake.log" 2>&1 &
    fakepid=$!
    i=0; until [ "$(grep -c 'has joined the server' "$LOG" 2>/dev/null || true)" -ge "$PLAYERS" ]; do sleep 1; i=$((i+1)); [ $i -ge 120 ] && { echo "only $(grep -c 'has joined the server' "$LOG") of $PLAYERS joined"; break; }; done
    sleep 5
  fi
  send "seed $SEED"; sleep 1; send "start"
  wait_for "Round started" 240 || { echo "round did not start"; exit 1; }
  sleep 5
  # PRE_SLEEP: wait this long first (e.g. 125 to get past RoundStartSyncDuration, when vanilla starts pruning entity events)
  [ -n "${PRE_SLEEP:-}" ] && sleep "$PRE_SLEEP"
  # EXTRA_CMD may hold several console commands separated by ";" (sent 5 s apart)
  if [ -n "$EXTRA_CMD" ]; then IFS=';' read -ra cmds <<< "$EXTRA_CMD"; for c in "${cmds[@]}"; do send "$(echo "$c" | sed 's/^ *//')"; sleep 5; done; fi
  sleep 20
  # POST_SLEEP: extra wait after EXTRA_CMD (scenes that grow over time, e.g. landing pods)
  [ -n "${POST_SLEEP:-}" ] && sleep "$POST_SLEEP"
  mark=$(date +%s); echo "$mark" > "$OUT/$tag.measure_start"
  tracepid=""
  if [ "$TRACE" = 2 ]; then
    pid=$(pgrep -f "^./DedicatedServer" | head -1)
    "$PERF" record -F 999 -g -p "$pid" -o "$OUT/$tag.perf.data" -- sleep "$MEASURE" >"$OUT/$tag.trace.log" 2>&1 &
    tracepid=$!
  fi
  sleep "$MEASURE"; [ "$TRACE" = 2 ] && cp /tmp/perf-"$pid".map "$OUT/$tag.perf.map" 2>/dev/null; [ -n "$tracepid" ] && { wait "$tracepid" || true; }
  [ -n "${FINAL_CMD:-}" ] && { send "$FINAL_CMD" || true; sleep 1; }
  send "rgstress players" || true; send "rgstress report" || true; sleep 2; send "end" || true; sleep 6
  csv=$(ls -t "$SRV"/ReboundGuardReports/*_metrics.csv 2>/dev/null | head -1 || true)
  logf=$(ls -t "$SRV"/ReboundGuardReports/*_server_*.log 2>/dev/null | grep -v metrics | head -1 || true)
  cp "$csv" "$OUT/$tag.csv"; cp "$logf" "$OUT/$tag.log"; cp "$LOG" "$OUT/$tag.console.log"
  [ -n "$fakepid" ] && { kill "$fakepid" 2>/dev/null || true; wait "$fakepid" 2>/dev/null || true; }
  echo "$tag: $(wc -l < "$OUT/$tag.csv") csv lines; ingame players $(grep -c 'ingame=True' "$OUT/$tag.console.log" || true); $(grep 'RGStress\] characters' "$LOG" | tail -1)"
done
stop_server
rm -f "$SRV/ReboundGuardSettings.txt"
echo "done: $OUT"
