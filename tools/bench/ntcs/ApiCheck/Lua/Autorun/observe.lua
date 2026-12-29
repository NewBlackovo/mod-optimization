-- Private lab only. Observe availability without registering an addon or creating a compatibility global.
if not SERVER then return end
local function record(point)
    local legacy = NTC ~= nil and NTC.RegisterExpansion ~= nil
    local current = NTCS ~= nil and NTCS.Info ~= nil and NTCS.Info.RegisterAddon ~= nil
    print("RA_NT_API point=" .. point .. " legacy=" .. tostring(legacy) .. " current=" .. tostring(current))
end
record("init")
Timer.Wait(function() record("delayed") end, 5000)
Hook.Add("roundStart", "ra.ntlab.observe", function() record("round") end)
