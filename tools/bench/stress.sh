#!/usr/bin/env bash
# Stress A/B on the real dedicated server (needs the test-only RGStress mod in LocalMods and enabled).
# Usage: stress.sh OUT_DIR "baseline optimized ..." SCENARIO [MEASURE_S=120] [TRACE=0] [SEED]
# SCENARIO: creatures | humans | afflictions | projectiles | mixed
# Each run: fresh server with profile=<p>, fixed seed, start, spawn the scenario, settle 20 s,
# measure MEASURE_S seconds (metrics CSV windows), optionally a CPU-sampling trace, then end.
set -euo pipefail
export PATH="$PATH:$HOME/.dotnet/tools"
# One driver at a time: two drivers would type into the same server console.
exec 9>/tmp/rg-bench.lock; flock -w 600 9 || { echo "another benchmark holds /tmp/rg-bench.lock"; exit 1; }
OUT="$1"; PROFILES="$2"; SCENARIO="$3"; MEASURE="${4:-120}"; TRACE="${5:-0}"; SEED="${6:-rgstress}"
SRV="${SRV:-/opt/barotrauma-server}"; SERVER_PY="${SERVER_PY:-/opt/baro-tools/server.py}"; LOG=/tmp/baro.log; CMD=/tmp/baro.cmd
mkdir -p "$OUT"; echo "${GCPROFILE:-desktop}" > "$OUT/gcprofile"
# GC profile (env GCPROFILE): "desktop" (default) pins the gen0 budget to what a consumer CPU
# gets. .NET sizes gen0 from the L3 cache: this cloud Xeon has 260 MB of L3, which gives a
# ~1.2 GB gen0 budget and rare 700-900 ms collections that a desktop (16-32 MB L3, ~8-16 MB
# gen0) never sees. "cloud" keeps the runtime default of this machine.
GCPROFILE="${GCPROFILE:-desktop}"
[ "$GCPROFILE" = desktop ] && export DOTNET_GCgen0size=0x1000000
# TRACE=1: dotnet-trace (EventPipe, safepoint-biased); TRACE=3: GC timeline; TRACE=2: perf (unbiased; JIT names via perf map)
[ "$TRACE" = 2 ] && export DOTNET_PerfMapEnabled=1 DOTNET_EnableWriteXorExecute=0  # W^X double mapping hides JIT code from perf
PERF=$(ls /usr/lib/linux-tools/*/perf 2>/dev/null | head -1)
wait_for() { local i=0; until grep -q "$1" "$LOG" 2>/dev/null; do sleep 1; i=$((i+1)); [ $i -ge "$2" ] && return 1; done; return 0; }
# A FIFO write blocks forever when the server is gone: give up after 5 s.
send() { timeout 5 bash -c 'echo "$1" > "$2"' _ "$1" "$CMD" || { echo "server console not reachable (send: $1)"; return 1; }; }
stop_server() {
  if pgrep -f "DedicatedServer" >/dev/null; then send "exit" || true; sleep 8; fi
  pkill -x -f "\S*python3\S* \S*/server(_pep)?\.py" 2>/dev/null || true; pkill -f "^\./DedicatedServer" 2>/dev/null || true; sleep 2
}
spawn() {
  case "$SCENARIO" in
    creatures)   send "rgstress monsters 40"; sleep 3; send "rgstress outside 20" ;;
    humans)      send "rgstress humans 40" ;;
    afflictions) send "rgstress humans 25"; sleep 5; send "rgstress afflictions 24" ;;
    projectiles) send "rgstress securityteam 8"; sleep 3; send "rgstress monsters 12"; sleep 3; send "rgstress fire 40" ;;
    mixed)       send "rgstress humans 20"; sleep 3; send "rgstress monsters 30"; sleep 3; send "rgstress outside 10"; sleep 3; send "rgstress afflictions 10" ;;
    idle) ;;
    *) echo "unknown scenario $SCENARIO"; exit 2 ;;
  esac
}
run=0
for profile in $PROFILES; do
  run=$((run+1)); tag="run${run}_${profile}"
  stop_server
  printf 'profile=%s\n' "$profile" > "$SRV/ReboundGuardSettings.txt"
  [ -n "${EXTRA_SETTINGS:-}" ] && printf '%b\n' "$EXTRA_SETTINGS" >> "$SRV/ReboundGuardSettings.txt"
  rm -f "$LOG"; nohup "$SERVER_PY" >/dev/null 2>&1 &
  wait_for "Server started" 240 || { echo "server did not start"; exit 1; }
  wait_for "ReboundGuard\] loaded" 120 || { echo "mod did not load"; exit 1; }
  wait_for "RGStress\] test harness loaded" 60 || { echo "RGStress missing"; exit 1; }
  send "seed $SEED"; sleep 1; send "start"
  wait_for "Round started" 240 || { echo "round did not start"; exit 1; }
  sleep 5; spawn; [ -n "${EXTRA:-}" ] && send "$EXTRA"; sleep 20
  mark=$(date +%s); echo "$mark" > "$OUT/$tag.measure_start"
  tracepid=""
  if [ "$TRACE" = 1 ]; then
    pid=$(pgrep -f "^./DedicatedServer" | head -1)
    timeout $((MEASURE+30)) dotnet-trace collect -p "$pid" --profile dotnet-sampled-thread-time --duration 00:00:00:$(printf '%02d' $((MEASURE>59?59:MEASURE))) -o "$OUT/$tag.nettrace" >"$OUT/$tag.trace.log" 2>&1 &
    tracepid=$!
  elif [ "$TRACE" = 3 ]; then
    # GC timeline (suspend/work/restart per GC) plus thread samples
    pid=$(pgrep -f "^./DedicatedServer" | head -1)
    timeout $((MEASURE+60)) dotnet-trace collect -p "$pid" --providers "Microsoft-Windows-DotNETRuntime:0x1:5,Microsoft-DotNETCore-SampleProfiler" --duration 00:00:$(printf '%02d:%02d' $((MEASURE/60)) $((MEASURE%60))) -o "$OUT/$tag.nettrace" >"$OUT/$tag.trace.log" 2>&1 &
    tracepid=$!
  elif [ "$TRACE" = 2 ]; then
    pid=$(pgrep -f "^./DedicatedServer" | head -1)
    "$PERF" record -F 999 -g -p "$pid" -o "$OUT/$tag.perf.data" -- sleep "$MEASURE" >"$OUT/$tag.trace.log" 2>&1 &
    tracepid=$!
  fi
  sleep "$MEASURE"; [ "$TRACE" = 2 ] && cp /tmp/perf-"$pid".map "$OUT/$tag.perf.map" 2>/dev/null; [ -n "$tracepid" ] && { wait "$tracepid" || true; }
  send "rgstress report"; sleep 2; send "end"; sleep 6
  csv=$(ls -t "$SRV"/ReboundGuardReports/*_metrics.csv | head -1)
  logf=$(ls -t "$SRV"/ReboundGuardReports/*_server_*.log | grep -v metrics | head -1)
  cp "$csv" "$OUT/$tag.csv"; cp "$logf" "$OUT/$tag.log"; cp "$LOG" "$OUT/$tag.console.log"
  echo "$tag: $(wc -l < "$OUT/$tag.csv") csv lines; $(grep 'RGStress\] characters' "$LOG" | tail -1)"
done
stop_server
rm -f "$SRV/ReboundGuardSettings.txt"
echo "done: $OUT"
