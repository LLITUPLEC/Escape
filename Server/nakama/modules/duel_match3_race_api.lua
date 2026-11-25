-- Race RPCs share one durable server-only entry ledger across every match path.
local nk = require("nakama")
local function runtime_lua_require(nested, root)
  local ok, mod = pcall(require, nested)
  if ok and mod ~= nil then return mod end
  return require(root)
end

return function(deps)
  local Entry = runtime_lua_require("modules.duel_match3_race_entry", "duel_match3_race_entry").new(deps)
  local Settings = runtime_lua_require("modules.duel_server_settings", "duel_server_settings")
  local function costs()
    local lines = deps.ContestGoals.race_entry_costs()
    if type(lines) ~= "table" or #lines == 0 then
      lines = { { resource = "matter", amount = math.max(1, math.floor(tonumber(deps.CFG.RACE_ENTRY_MATTER) or 2)) } }
    end
    return lines
  end
  local function rpc(name, fn, skip_epoch)
    return function(ctx, payload)
      local uid = ctx and ctx.user_id or ""
      if uid == "" then return nk.json_encode({ ok = false, err = "unauthorized" }) end
      if not skip_epoch then
        local epoch_ok, epoch_err = deps.Guard.assert_client_epoch_matches(uid, payload)
        if not epoch_ok then return nk.json_encode({ ok = false, err = epoch_err }) end
      end
      local ok, value = pcall(fn, uid, payload)
      if not ok then
        nk.logger_error(name .. ": " .. tostring(value))
        return nk.json_encode({ ok = false, err = "server_error" })
      end
      return nk.json_encode(value)
    end
  end
  local function resources(progress, uid, reason, entry, spent)
    local result = deps.build_resource_payload(progress, uid)
    result.ok, result.reason = true, reason
    result.entry, result.spent = entry and entry.costs or {}, spent or 0
    result.resource = result.entry[1] and result.entry[1].resource or ""
    return result
  end
  local api = { Entry = Entry }
  api.duel_match3_race_info = rpc("duel_match3_race_info", function()
    local settings = Settings.read()
    local cfg = deps.ContestGoals.race_public_config()
    return { ok = true, goal_mana = cfg.goal_mana, mana_bonus_every = cfg.mana_bonus_every, entry = cfg.entry, rewards = cfg.rewards,
      bot_entry_refund = cfg.bot_entry_refund == true,
      bot_available = Settings.value(settings, "bots.enabled") and Settings.value(settings, "bots.race.enabled"),
      bot_wait_seconds = Settings.value(settings, "bots.race.wait_seconds") }
  end, true)
  api.duel_match3_race_enter = rpc("duel_match3_race_enter", function(uid,payload)
    local req=type(payload)=="string" and payload~="" and nk.json_decode(payload) or payload
    if deps.capacity and not deps.capacity.before(uid,"race",type(req)=="table" and req.capacity_request_id or nil) then return deps.capacity.queued() end
    local entry_costs = costs()
    local ok, err, progress, entry = Entry.pay(uid, entry_costs, deps.capacity~=nil)
    if not ok then
      local result = { ok = false, err = err, entry = entry_costs, reason = "race_enter" }
      for _, cost in ipairs(entry_costs) do
        if err == "not_enough_" .. tostring(cost.resource) then result.required, result.resource = cost.amount, cost.resource end
      end
      return result
    end
    local spent = entry.newly_paid and (entry.costs[1] and entry.costs[1].amount or 0) or 0
    return resources(progress, uid, spent > 0 and "race_enter" or "race_enter_prepaid", entry, spent)
  end)
  api.duel_match3_race_cancel = rpc("duel_match3_race_cancel", function(uid)
    local ok, err, progress, entry = Entry.cancel(uid)
    if not ok then return { ok = false, err = err } end
    if deps.capacity then deps.capacity.cancel(uid,"race") end
    return resources(progress, uid, entry and "race_cancel" or "race_cancel_noop", entry,
      entry and not entry.uncharged and -(entry.costs[1] and entry.costs[1].amount or 0) or 0)
  end)
  api.duel_match3_race_create = rpc("duel_match3_race_create", function(uid,payload)
    local p=payload
    if p==nil or p==""then p={}elseif type(p)=="string"then p=nk.json_decode(p)end
    if type(p)~="table"or(p.request_id~=nil and(type(p.request_id)~="string"or #p.request_id<1 or #p.request_id>80 or not p.request_id:match("^[%w_-]+$")))then return{ok=false,err="bad_payload"}end
    if deps.recover_match then
      local previous=deps.recover_match(uid,deps.Guard.read_metadata_epoch(uid))
      if not previous.ok then return previous end
      if previous.active then
        if previous.pvp_race and not previous.friendly_match then previous.resumed=true;return previous end
        return{ok=false,err="match_in_progress",active_match=previous}
      end
    end
    local paid, err, pending = Entry.require_pending(uid)
    if not paid then return { ok = false, err = err } end
    local settings = Settings.read()
    if not Settings.value(settings, "bots.enabled") or not Settings.value(settings, "bots.race.enabled") then
      if p.request_id and p.request_id ~= pending.request_id and p.request_id ~= pending.receipt_id then
        return { ok = false, err = "admission_mismatch" }
      end
      if p.keep_entry_for_human == true then
        return { ok = false, err = "race_bots_disabled", bots_disabled = true, entry_refunded = false }
      end
      local reference = pending.request_id or pending.receipt_id
      local refunded, why = Entry.cancel_request(uid, reference)
      if not refunded then return { ok = false, err = why or "refund_pending" } end
      if pending.debit_at_start then
        return {ok=false,bots_disabled=true,entry_refunded=false,entry_cancelled=true,
          err="Боты в «Спуске» отключены. Поиск отменён без списания взноса."}
      end
      return { ok = false, bots_disabled = true, entry_refunded = true,
        err = "Боты в «Спуске» отключены. Взнос возвращён. Можно снова запустить поиск игрока." }
    end
    if p.request_id then local bound,why=Entry.bind_request(uid,p.request_id);if not bound then return{ok=false,err=why}end end
    if deps.capacity and not deps.capacity.before(uid,"race",p.capacity_request_id) then return deps.capacity.queued() end
    local bot_id = "race_bot"
    local bot_user_id = deps.make_bot_user_id(bot_id)
    local names = { "Странник", "Тень", "Путник", "Эхо", "Скиталец" }
    local bot_name=names[math.random(1,#names)]
    local mid,reason = deps.try_match_create({
      mode = "pve", pvp_race = true, arena_pvp_style = true, owner_user_id = uid,
      bot_id = bot_id, bot_user_id = bot_user_id,bot_name=bot_name, owner_level = 1,
      owner_session_epoch = deps.Guard.read_metadata_epoch(uid),
      pve_run = { floor = 1, difficulty = "easy", affix = "", stat_mul = 1, reward_mul = 0, arena_suppress_all = true,request_id=p.request_id },
    })
    if not mid or mid == "" then return reason=="capacity_queued" and deps.capacity.queued() or { ok = false, err = "match_create_failed" } end
    return { ok = true, match_id = mid, bot_id = bot_id, bot_name = bot_name,request_id=p.request_id,
      bot_user_id = bot_user_id, race_goal_mana = deps.race_goal_mana(nil) }
  end)
  local friends = runtime_lua_require("modules.duel_friends_race", "duel_friends_race")(deps)
  api.duel_friends_race_invite = friends.duel_friends_race_invite
  api.duel_friends_race_respond = friends.duel_friends_race_respond
  api.duel_friends_race_clear = friends.duel_friends_race_clear
  api.cancel_tournament_invites = friends.cancel_tournament_invites
  return api
end
