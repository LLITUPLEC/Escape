local nk = require("nakama")
local clock_ok, Clock = pcall(require, "modules.duel_classic_clock")
if not clock_ok then Clock = require("duel_classic_clock") end
local ok, RateLimit = pcall(require, "modules.duel_api_rate_limit")
if not ok then RateLimit = require("duel_api_rate_limit") end
local entry_ok, RaceEntry = pcall(require, "modules.duel_match3_race_entry")
if not entry_ok then RaceEntry = require("duel_match3_race_entry") end
local practice_ok, Practice = pcall(require,"modules.duel_global_boss_practice")
if not practice_ok then Practice=require("duel_global_boss_practice")end
local capacity_ok,Capacity=pcall(require,"modules.duel_match_capacity")
if not capacity_ok then Capacity=require("duel_match_capacity") end

-- Relayed matches are not used by Escape. All game matches are created inside
-- authoritative RPC/matchmaker handlers, which do not run this client hook.
nk.register_rt_before(function(ctx, payload)
  error({ "client_match_creation_disabled", 7 })
end, "MatchCreate")

for _, name in ipairs({ "MatchmakerAdd", "PartyMatchmakerAdd" }) do
  nk.register_rt_before(function(ctx, payload)
    RateLimit.require_current(ctx)
    RateLimit.consume(ctx, "create")
    local body = payload and (payload.matchmaker_add or payload.party_matchmaker_add) or payload
    local properties = type(body) == "table" and (body.string_properties or body.stringProperties) or nil
    if type(properties) == "table" and string.lower(tostring(properties.rules or "")) == "race" then
      -- Party tickets require checking every member, which this callback does
      -- not expose. Ordinary solo tickets are checked again when matched.
      if name == "PartyMatchmakerAdd" then error({ "race_party_matchmaking_unsupported", 7 }) end
      local paid, err = RaceEntry.require_pending(ctx and ctx.user_id or "")
      if not paid then error({ err or "race_entry_required", 7 }) end
    end
    if name=="MatchmakerAdd" and properties and properties.mode=="match3" then
      local rules=properties.rules or "classic"
      if not (rules=="classic" or rules=="pro" or rules=="race") then error({"unsupported_matchmaker_mode",3}) end
      if not Capacity.before(ctx.user_id,rules,properties.capacity_request_id) then error({"capacity_queued",8}) end
    end
    return payload
  end, name)
end

nk.register_rt_after(function(ctx,output,input)
  local reply=output and (output.matchmaker_ticket or output.matchmakerTicket)
  if not reply or type(reply.ticket)~="string" or reply.ticket=="" then return end
  local body=input and (input.matchmaker_add or input.matchmakerAdd)
  local properties=body and (body.string_properties or body.stringProperties)
  if properties and properties.mode=="match3" then
    Capacity.pin(ctx.user_id,properties.rules or "classic",ctx.session_id,reply.ticket,properties.capacity_request_id)
  end
end,"MatchmakerAdd")
nk.register_rt_after(function(ctx,output,input)
  local body=input and (input.matchmaker_remove or input.matchmakerRemove)
  if output and not output.error and body and type(body.ticket)=="string" and body.ticket~="" then
    Capacity.unpin(ctx.user_id,ctx.session_id,body.ticket)
  end
end,"MatchmakerRemove")

nk.register_rt_before(function(ctx,payload)
  RateLimit.require_current(ctx)
  local body=type(payload)=="table"and(payload.match_join or payload)or{}
  if type(body)=="table" and type(body.token)=="string" and body.token~="" then error({"authoritative_match_required",7}) end
  local mid=type(body)=="table"and(body.match_id or body.matchId)
  if type(mid)=="string"and#mid>0 and#mid<=160 then
    RateLimit.consume_transient(ctx,"mutate")
    local ok,match=pcall(nk.match_get,mid)
    if not ok or type(match)~="table"then error({"match_probe_unavailable",14})end
    if match.authoritative~=true then error({"authoritative_match_required",7})end
    -- Only server-created, authoritative, owner-bound practice labels qualify.
    -- Client metadata/tokens and relayed labels can never remove the normal
    -- durable budget; the match's join_attempt still authorizes its owner.
    if type(match.label)=="string"and match.label:sub(1,#Practice.label(""))==Practice.label("")then
      local go_duel = Clock.all_go_rooms(ctx) and Clock.same_node(mid,ctx.node) and match.handler_name=="escape_duel_room_go"
      if match.authoritative==true and (match.handler_name=="duel_match3" or go_duel)
          and match.label==Practice.label(ctx.user_id)then return payload end
      error({"practice_join_not_authorized",7})
    end
  end
  RateLimit.consume(ctx,"mutate");return payload
end,"MatchJoin")

for _, name in ipairs({ "PartyCreate", "PartyJoin", "ChannelJoin", "ChannelMessageSend", "ChannelMessageUpdate", "StatusUpdate" }) do
  nk.register_rt_before(function(ctx, payload)
    RateLimit.require_current(ctx)
    RateLimit.consume(ctx, "mutate")
    return payload
  end, name)
end

-- Existing sockets can outlive their JWT on Nakama 3.37. Every game message
-- passes the same durable authority check before it reaches a match handler.
nk.register_rt_before(function(ctx, payload)
  RateLimit.consume_transient(ctx, "match_input")
  RateLimit.require_current_read(ctx)
  return payload
end, "MatchDataSend")

for _, name in ipairs({ "PartyDataSend", "PartyMatchmakerRemove", "MatchmakerRemove",
    "StatusFollow", "StatusUnfollow", "PartyAccept", "PartyRemove", "PartyPromote", "PartyClose", "ChannelMessageRemove" }) do
  nk.register_rt_before(function(ctx, payload)
    RateLimit.require_current(ctx)
    return payload
  end, name)
end
