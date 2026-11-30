#!/usr/bin/env bash
# Summarize a perf capture of the dedicated server (stress.sh TRACE=2).
# Usage: perfsummary.sh RUN.perf.data [N=40] [main-thread-only=1]
# Needs /tmp/perf-<pid>.map (DOTNET_PerfMapEnabled=1) for JIT frame names.
set -euo pipefail
DATA="$1"; N="${2:-40}"; MAIN="${3:-1}"
PERF=$(ls /usr/lib/linux-tools/*/perf | head -1)
filter=()
if [ "$MAIN" = 1 ]; then
  # The game loop thread keeps the process name; workers are named (Lidgren, .NET ...).
  filter=(--comms DedicatedServer)
fi
echo "=== self (exclusive) ==="
"$PERF" report -i "$DATA" --stdio --no-children --sort symbol -g none "${filter[@]}" 2>/dev/null | grep -E '^ +[0-9]' | head -"$N" | cut -c1-190
echo "=== inclusive (children) ==="
"$PERF" report -i "$DATA" --stdio --children --sort symbol -g none "${filter[@]}" 2>/dev/null | grep -E '^ +[0-9]' | head -"$N" | cut -c1-190
