-- Focused core tests use the production accessor with the real legacy defaults.
package.path = "Server/nakama/?.lua;Server/nakama/modules/?.lua;" .. package.path
local file = assert(io.open("Server/nakama/modules/duel_match3.lua"))
local source = file:read("*a")
file:close()
local first = assert(source:find("Runtime.combat_value = function", 1, true))
local last = assert(source:find("Runtime.snapshot_combat = function", first, true))
return function(env)
  local ok, defaults = pcall(require, "modules.duel_match3_config")
  if not ok then defaults = require("duel_match3_config") end
  for key, value in pairs(defaults) do
    if env.CFG[key] == nil then env.CFG[key] = value end
  end
  local chunk = assert((loadstring or load)(source:sub(first, last - 1)))
  if setfenv then setfenv(chunk, env)
  else chunk = assert(load(source:sub(first, last - 1), "core-combat-accessor", "t", env)) end
  chunk()
end
