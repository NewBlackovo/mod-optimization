"""Export inclusive stack occupancy, never dynamic frame names or process identifiers."""
import json
import math
import sys
from pathlib import Path

LABELS = ("GameMain.Run", "Item.Update", "Dynamics.World.Step", "EventService.PublishEvent",
          "HarmonyEventPatchesService.Connection_SendSignal_Post", "IEventUpdate+LuaWrapper.OnUpdate",
          "ClrToScriptConversions.ObjectToDynValue", "TypeDescriptorRegistry.GetDescriptorForType",
          "PluginManagementService.GetType")


def summarize(trace):
    keys = {i: k for i, f in enumerate(trace["shared"]["frames"]) for k in LABELS
            if "." + k + "(" in f["name"]}
    profiles = [p for p in trace["profiles"] if p["type"] == "evented"
                and any(keys.get(e["frame"]) == LABELS[0] for e in p["events"])]
    if len(profiles) != 1 or profiles[0]["unit"] != "milliseconds":
        raise ValueError("expected one millisecond GameMain.Run profile")
    p = profiles[0]
    end = p["endValue"]
    result = {}
    for label, start in (("window", p["startValue"]), ("last_2s", end-2000)):
        if not p["startValue"] <= start < end or not math.isfinite(end-start):
            raise ValueError("invalid window")
        totals = dict.fromkeys(LABELS, 0.0)
        prev = p["startValue"]
        stack = []
        for e in p["events"]:
            now = e["at"]
            if not prev <= now <= end:
                raise ValueError("invalid time")
            if now > start:
                for key in {keys[i] for i in stack if i in keys}:
                    totals[key] += now - max(prev, start)
            if e["type"] == "O":
                stack.append(e["frame"])
            elif e["type"] != "C" or not stack or stack.pop() != e["frame"]:
                raise ValueError("invalid close")
            prev = now
        if stack:
            raise ValueError("incomplete trace")
        result[label] = dict(ms=round(end-start, 3), inclusive_ms={k: round(v, 3) for k,v in totals.items()})
    return result


if __name__ == "__main__":
    print(json.dumps(summarize(json.loads(Path(sys.argv[1]).read_text())), indent=2))
