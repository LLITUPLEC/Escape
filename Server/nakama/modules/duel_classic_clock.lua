-- The shared duel rules express deadlines in six logical ticks per second.
-- Only the local human Classic experiment changes Nakama's physical scheduler.
local M = {}

function M.all_go_rooms(ctx)
  local env = ctx and ctx.env
  return env and type(ctx.node) == "string" and ctx.node ~= "" and
    (env.ESCAPE_DUEL_GO == "1" or (ctx.node == "escape-test" and env.ESCAPE_LOCAL_DUEL_GO == "1"))
end

function M.classic_go_fixture(ctx)
  return ctx and ctx.node == "escape-test" and ctx.env and ctx.env.ESCAPE_LOCAL_CLASSIC_GO == "1"
end

function M.same_node(match_id, node)
  return type(node) == "string" and node ~= "" and type(match_id) == "string"
    and match_id:match("^[%x%-]+%.(.+)$") == node
end

function M.eligible(state)
  return state.mode == "pvp" and not state.pvp_pro and not state.pvp_race
    and not state.friendly_match and not state.arena_mirror and not state.global_boss
end

function M.configure(context, state, rules_hz)
  local env = context and context.env
  if context and context.node == "escape-test" and env and M.eligible(state)
      and env.ESCAPE_CLASSIC_TICK_RATE == "3" then
    assert(rules_hz == 6, "unexpected duel clock frequency")
    state.classic_tick_stride = 2
  end
  return rules_hz / (state.classic_tick_stride or 1)
end

-- Join, leave and recovery signals can read the same deadlines as the loop.
function M.callback(callback)
  return function(context, dispatcher, tick, state, ...)
    return callback(context, dispatcher, tick * (state.classic_tick_stride or 1), state, ...)
  end
end

return M
