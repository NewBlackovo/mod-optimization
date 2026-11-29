-- Equivalence probe for Rebound Guard's Lua event fast paths: counts legacy hook calls.
local ids = {"door","doorwbuttons","andcomponent","notcomponent","signalcheckcomponent","waterdetector","delaycomponent","lamp","button","motionsensor","pump","oxygengenerator","junctionbox","oxygen_tank_shelf"}
local counts = {}
for _, id in ipairs(ids) do
  counts[id] = 0
  Hook.Add("signalReceived." .. id, "rgtest_" .. id, function(signal, connection) counts[id] = counts[id] + 1 end)
end
local apply = {oxygengenerator = 0, pump = 0, human = 0}
for id, _ in pairs(apply) do
  Hook.Add("statusEffect.apply." .. id, "rgtest_apply_" .. id, function() apply[id] = apply[id] + 1 end)
end
local frames = 0
Hook.Add("think", "rgtest_print", function()
  frames = frames + 1
  if frames % 600 == 0 then
    local parts = {}
    for _, id in ipairs(ids) do table.insert(parts, id .. "=" .. counts[id]) end
    for id, n in pairs(apply) do table.insert(parts, "apply_" .. id .. "=" .. n) end
    print("[RGTest] frame=" .. frames .. " " .. table.concat(parts, " "))
  end
end)
print("[RGTest] probe loaded")
