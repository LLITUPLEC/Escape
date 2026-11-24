local nk = require("nakama")
local rate_ok, RateLimit = pcall(require, "modules.duel_api_rate_limit")
if not rate_ok then RateLimit = require("duel_api_rate_limit") end

local function runtime_lua_require(name_nested, name_root)
  local ok, mod = pcall(require, name_nested)
  if ok and mod ~= nil then return mod end
  return require(name_root)
end

local FakeOnline = runtime_lua_require("modules.duel_fake_online", "duel_fake_online")
local Settings = runtime_lua_require("modules.duel_server_settings", "duel_server_settings")
local Admin = runtime_lua_require("modules.duel_escape_admin", "duel_escape_admin")
local Presence = runtime_lua_require("modules.duel_presence", "duel_presence")

local function now_unix()
  return os.time()
end

local function duel_online_ping_and_count(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ts = now_unix()
    local real_count = math.max(1, Presence.count())

    local settings = Settings.read()
    local pad = FakeOnline.effective_pad(ts, settings)
    local count = real_count + pad

    return nk.json_encode({
      ok = true,
      count = count,
      real_count = real_count,
      fake_pad = pad,
      fake_quiet = FakeOnline.is_quiet(ts),
      session_epoch = ctx.escape_session_epoch,
      entry_id = Admin.game_entry(ctx, payload),
    })
  end)

  if not ok then
    nk.logger_error("duel_online_ping_and_count: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

local function duel_online_leave(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end
    Presence.leave(user_id)
    return nk.json_encode({ ok = true })
  end)

  if not ok then
    nk.logger_error("duel_online_leave: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

local function connection_heartbeat(ctx, payload)
  return nk.json_encode({ok=true, session_epoch=ctx.escape_session_epoch,
                         entry_id=Admin.game_entry(ctx, payload)})
end

local PVE_PROGRESS_COLLECTION = "duel_match3_progress"
local PVE_PROGRESS_KEY = "profile"
local PVE_MAX_LEVEL = 12

-- Friends displays at most 50 people. Fetch each source in a batch, retaining
-- the ID order used by the client and the defaults for a new player.
local function listed_players(ids)
  local players, exclude_lower = {}, {}
  if #ids == 0 then return players, exclude_lower end
  local keys, names, levels = {}, {}, {}
  for i, uid in ipairs(ids) do
    keys[i] = {user_id=uid, collection=PVE_PROGRESS_COLLECTION, key=PVE_PROGRESS_KEY}
  end
  for _, user in ipairs(nk.users_get_id(ids)) do
    if user.username and user.username ~= "" then names[user.user_id or user.id] = user.username end
  end
  for _, row in ipairs(nk.storage_read(keys)) do
    local v = row.value
    if type(v) == "string" then
      local valid, decoded = pcall(nk.json_decode, v)
      if valid then v = decoded end
    end
    if type(v) == "table" then
      levels[row.user_id] = math.max(1, math.min(PVE_MAX_LEVEL, math.floor(tonumber(v.level) or 1)))
    end
  end
  for _, uid in ipairs(ids) do
    local name = names[uid] or "Survivor"
    players[#players+1] = {user_id=uid, username=name, level=levels[uid] or 1}
    exclude_lower[string.lower(name)] = true
  end
  return players, exclude_lower
end

-- Список онлайн: total (+fake) + до 50 реальных + фиктивные ники + все online_ids (только реальные).
local function duel_online_list(ctx, payload)
  local ok, result = pcall(function()
    local caller_id = ctx and ctx.user_id or ""
    if caller_id == nil or caller_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local limit = 50
    if payload ~= nil and payload ~= "" then
      local parsed_ok, parsed = pcall(nk.json_decode, payload)
      if parsed_ok and type(parsed) == "table" and parsed.limit ~= nil then
        local n = tonumber(parsed.limit)
        if n ~= nil then
          limit = math.max(1, math.min(50, math.floor(n)))
        end
      end
    end

    local ts = now_unix()
    local ids = Presence.ids()

    local real_total = #ids
    local batch = {}
    for i = 1, #ids do
      local uid = ids[i]
      if uid ~= caller_id then
        batch[#batch + 1] = uid
        if #batch >= limit then
          break
        end
      end
    end

    local players, exclude_lower = listed_players(batch)

    local settings = Settings.read()
    local pad = FakeOnline.effective_pad(ts, settings)
    local fakes = pad > 0
      and FakeOnline.build_players(FakeOnline.slot(ts), pad, exclude_lower, settings)
      or {}
    for _, f in ipairs(fakes) do
      players[#players + 1] = f
    end

    return nk.json_encode({
      ok = true,
      total = real_total + pad,
      real_total = real_total,
      fake_pad = pad,
      fake_quiet = FakeOnline.is_quiet(ts),
      shown = #players,
      players = players,
      online_ids = ids,
    })
  end)

  if not ok then
    nk.logger_error("duel_online_list: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

RateLimit.register_rpc(duel_online_ping_and_count, "duel_online_ping_and_count")
RateLimit.register_rpc(duel_online_leave, "duel_online_leave")
RateLimit.register_rpc(duel_online_list, "duel_online_list")
RateLimit.register_heartbeat(connection_heartbeat)
