local nk = require("nakama")
local clock_ok, Clock = pcall(require, "modules.duel_classic_clock")
if not clock_ok then Clock = require("duel_classic_clock") end
local entry_ok, RaceEntry = pcall(require, "modules.duel_match3_race_entry")
if not entry_ok then RaceEntry = require("duel_match3_race_entry") end
local cap_ok,Capacity=pcall(require,"modules.duel_match_capacity")
if not cap_ok then Capacity=require("duel_match_capacity") end

local function try_create(setup, names)
  for _, name in ipairs(names) do
    local ok, match_id_or_err = pcall(nk.match_create, name, setup)
    if ok and match_id_or_err then
      return match_id_or_err
    end
  end
  return nil
end

local function detect_mode(matched_users)
  for _, u in ipairs(matched_users or {}) do
    local p = u.properties
    if p and p.mode ~= nil then
      return tostring(p.mode)
    end
    local sp = u.string_properties
    if sp and sp.mode ~= nil then
      return tostring(sp.mode)
    end
  end
  return ""
end

local function detect_rules(matched_users)
  for _, u in ipairs(matched_users or {}) do
    local sp = u.string_properties or u.properties
    if type(sp) == "table" and sp.rules ~= nil then
      return string.lower(tostring(sp.rules))
    end
  end
  return ""
end

local function on_matchmaker_matched(context, matched_users)
  local mode = detect_mode(matched_users)
  local setup = { invited = matched_users, mode = "pvp" }
  -- A matchmaker callback has already consumed the tickets. Tell each
  -- searching client when an authoritative room could not be created.
  local function failed(reason)
    for _,u in ipairs(matched_users or {}) do
      local p=u.properties or u.string_properties or {}
      local uid=(u.presence or u).user_id
      local socket=(u.presence or u).session_id
      if uid and socket then pcall(Capacity.unpin,uid,socket,u.ticket) end
      if uid and type(p.capacity_request_id)=="string" then
        pcall(nk.notification_send,uid,"matchmaker_retry",{reason=reason,request_id=p.capacity_request_id,
          mode=p.rules or "classic",ticket=u.ticket},10048,"",false)
      end
    end
    error(reason)
  end

  if mode == "match3" then
    local rules = detect_rules(matched_users)
    if rules == "pro" then
      setup.pvp_pro = true
    elseif rules == "race" then
      for _, user in ipairs(matched_users or {}) do
        local uid = user.presence and user.presence.user_id or user.user_id
        local paid, err = RaceEntry.require_pending(tostring(uid or ""))
        if not paid then failed(err or "race_entry_required") end
      end
      setup.pvp_race = true
    end
    local match_id,err = Capacity.create(setup,function(params)
      if Clock.all_go_rooms(context) then
        local found, bridge = pcall(require, "modules.duel_classic_go")
        if not found then bridge = require("duel_classic_go") end
        return bridge.create(params)
      end
      if Clock.classic_go_fixture(context)
          and not params.pvp_pro and not params.pvp_race then
        local found, bridge = pcall(require, "modules.duel_classic_go")
        if not found then bridge = require("duel_classic_go") end
        local first = matched_users[1].presence or matched_users[1]
        params.classic_go_bridge = bridge.lifecycle_for(first.user_id)
        return nk.match_create("escape_classic_room_go", params)
      end
      return try_create(params,{"duel_match3"})
    end)
    if match_id then return match_id end
    failed(err or "match_create_failed")
  end

  nk.logger_warn("duel_matchmaker: unsupported mode='" .. tostring(mode) .. "' (only match3 is supported)")
  error("unsupported matchmaker mode: " .. tostring(mode))
end

nk.register_matchmaker_matched(on_matchmaker_matched)
