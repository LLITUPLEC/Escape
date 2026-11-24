-- Nakama evaluates all runtime modules for RPC workers. Match workers only
-- require their named handler. Keep public API startup on the RPC side.
local ok, game = pcall(require, "modules.duel_match3")
if not ok then game = require("duel_match3") end
game.register_rpc()
