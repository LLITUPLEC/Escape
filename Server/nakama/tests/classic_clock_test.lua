package.path = "Server/nakama/modules/?.lua;" .. package.path
local clock = require("duel_classic_clock")
local function configured(state, node, rate)
  local hz = clock.configure({node=node, env={ESCAPE_CLASSIC_TICK_RATE=rate}}, state, 6)
  local callback = clock.callback(function(_, _, tick, current, extra)
    assert(current == state and extra == "metadata")
    return tick, "second", nil, "fourth"
  end)
  for _, seconds in ipairs({0, 1, 3, 10, 30, 60}) do
    local tick, second, third, fourth = callback({}, {}, seconds*hz, state, "metadata")
    assert(tick == seconds*6 and second == "second" and third == nil and fourth == "fourth")
  end
  return hz
end
assert(configured({mode="pvp"}, "escape-test", "3") == 3)
assert(configured({mode="pvp"}, "escape-test", "6") == 6)
assert(configured({mode="pvp"}, "escape-test", "12") == 6)
assert(configured({mode="pvp"}, "escape", "3") == 6)
for _, feature in ipairs({"pvp_pro", "pvp_race", "friendly_match", "arena_mirror", "global_boss"}) do
  assert(configured({mode="pvp", [feature]=true}, "escape-test", "3") == 6)
end
assert(configured({mode="pve"}, "escape-test", "3") == 6)
print("PASS local Classic scheduler changes callbacks per second while keeping every deadline in game seconds")
print("PASS Classic frequency selection excludes production, other PvP modes, tournaments and PvE")
