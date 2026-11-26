local nk = require("nakama")
local function load_module(name)
  local ok, module = pcall(require, "modules." .. name)
  if ok then return module end
  return require(name)
end

local Mail = load_module("duel_mail")
local Settings = load_module("duel_server_settings")
local ItemNames = load_module("duel_escape_admin_item_names")
local PAGE_SIZE = 50
local RESOURCE_AMOUNT_MAX = 999999
local ITEM_AMOUNT_MAX = 9999
local SYSTEM_USER = "00000000-0000-0000-0000-000000000000"
local UUID = "^%x%x%x%x%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%x%x%x%x%x%x%x%x$"
local RESOURCES = {
  { id = "gold", name = "Золото" },
  { id = "ore", name = "Руда" },
  { id = "matter", name = "Материя" },
}
local resource_ids = {}
for _, resource in ipairs(RESOURCES) do resource_ids[resource.id] = true end

local M = {}
local get_item_defs

function M.configure(definitions)
  get_item_defs = definitions
end

function M.bootstrap()
  nk.sql_exec(load_module("duel_escape_admin_schema"))
  -- Nakama's token invalidation cache starts empty after a process restart.
  local banned = nk.sql_query([[SELECT id::text AS id FROM users WHERE disable_time <> 'epoch'::timestamptz]])
  for _, row in ipairs(banned) do nk.session_logout(row.id) end
end

local function is_uuid(value)
  return type(value) == "string" and value:match(UUID) ~= nil
end

local function decode(payload, max_size)
  if type(payload) ~= "string" or #payload > max_size then return nil end
  local ok, value = pcall(nk.json_decode, payload)
  if ok and type(value) == "table" then return value end
end

function M.game_entry(ctx, payload)
  if not ctx or not is_uuid(ctx.session_id) or not is_uuid(ctx.user_id) or payload == "{}" then return nil end
  local body = decode(payload, 128)
  if not body or not is_uuid(body.entry_id) then return nil end
  local ok, rows = pcall(nk.sql_query, [[
    WITH account AS (
      SELECT id, NULLIF(email, '') AS email, username
      FROM users
      WHERE id = $1::uuid AND disable_time = 'epoch'::timestamptz AND id <> $4::uuid
      FOR KEY SHARE
    ), inserted AS (
      INSERT INTO escape_admin_game_entry (user_id, entry_id, socket_id, email, nickname)
      SELECT id, $2::uuid, $3::uuid, email, username FROM account
      ON CONFLICT DO NOTHING
      RETURNING entered_at
    ), linked_email AS (
      UPDATE escape_admin_game_entry AS entry
      SET email = account.email, nickname = account.username
      FROM account
      WHERE entry.user_id = account.id AND entry.entry_id = $2::uuid
        AND entry.email IS NULL AND account.email IS NOT NULL
      RETURNING entry.user_id
    ), counted AS (
      INSERT INTO escape_admin_daily (day, game_entries)
      SELECT (entered_at AT TIME ZONE 'Europe/Moscow')::date, 1 FROM inserted
      ON CONFLICT (day) DO UPDATE SET game_entries = escape_admin_daily.game_entries + 1
      RETURNING day
    )
    SELECT EXISTS (SELECT 1 FROM counted) OR EXISTS (
      SELECT 1 FROM escape_admin_game_entry AS entry JOIN account ON entry.user_id = account.id
      WHERE entry.entry_id = $2::uuid
    ) AS accepted
  ]], { ctx.user_id, body.entry_id, ctx.session_id, SYSTEM_USER })
  if not ok then
    nk.logger_warn("game entry recording deferred")
    return nil
  end
  return rows[1] and rows[1].accepted == true and body.entry_id or nil
end

local function fail(reason)
  return { ok = false, err = reason }
end

local function valid_day(value)
  if type(value) ~= "string" then return false end
  local year, month, day = value:match("^(%d%d%d%d)%-(%d%d)%-(%d%d)$")
  year, month, day = tonumber(year), tonumber(month), tonumber(day)
  if not year or year < 1 or month < 1 or month > 12 or day < 1 then return false end
  local leap = year % 4 == 0 and (year % 100 ~= 0 or year % 400 == 0)
  local days = { 31, leap and 29 or 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 }
  return day <= days[month]
end

local function page_number(page)
  if page == nil then return 1 end
  if type(page) == "number" and page >= 1 and page <= 100000 and page == math.floor(page) then return page end
end

local function logs(body)
  local page = page_number(body.page)
  if not page or (body.date ~= nil and not valid_day(body.date)) then return fail("bad_filter") end
  local date = body.date or nk.sql_query([[SELECT to_char(now() AT TIME ZONE 'Europe/Moscow', 'YYYY-MM-DD') AS day]])[1].day
  local result = nk.sql_query([[
    SELECT (SELECT count(*) FROM users
            WHERE id <> $2::uuid AND NULLIF(email, '') IS NOT NULL) AS new_accounts_total,
           COALESCE((SELECT registrations FROM escape_admin_email_registration_day
                     WHERE day = $1::date), 0)::bigint AS new_accounts_day,
           COALESCE((SELECT game_entries FROM escape_admin_daily
                     WHERE day = $1::date), 0)::bigint AS game_entries_day
  ]], { date, SYSTEM_USER })[1]
  local date_range = [[
    FROM escape_admin_game_entry
    WHERE email IS NOT NULL
      AND entered_at >= ($1::date::timestamp AT TIME ZONE 'Europe/Moscow')
      AND entered_at < (($1::date + 1)::timestamp AT TIME ZONE 'Europe/Moscow')
  ]]
  local count = nk.sql_query("SELECT count(*)::bigint AS total " .. date_range, { date })[1].total
  result.entries = nk.sql_query([[
    SELECT user_id::text AS user_id, email, nickname,
           to_char(entered_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') AS entered_at
  ]] .. date_range .. [[
    ORDER BY entered_at DESC, entry_id ASC
    LIMIT $2::int OFFSET $3::int
  ]], { date, PAGE_SIZE, (page - 1) * PAGE_SIZE })
  result.ok, result.date, result.timezone = true, date, "Europe/Moscow"
  result.page, result.page_size, result.total_entries = page, PAGE_SIZE, count
  return result
end

local player_filter = [[
  FROM users
  WHERE id <> $1::uuid AND ($2::text = ''
    OR strpos(lower(username), lower($2)) > 0
    OR strpos(lower(COALESCE(display_name, '')), lower($2)) > 0
    OR strpos(lower(COALESCE(email, '')), lower($2)) > 0)
]]
local player_fields = [[
  SELECT id::text AS id, username AS nickname, COALESCE(email, '') AS email,
         COALESCE(NULLIF(email, ''), username) AS login, disable_time <> 'epoch'::timestamptz AS banned,
         to_char(create_time AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') AS created_at
]]

local function mark_online(rows)
  local ids = {}
  for _, row in ipairs(rows) do
    row.online = false
    if not row.banned then ids[#ids + 1] = row.id end
  end
  if #ids == 0 then return end
  local online = {}
  for _, user in ipairs(nk.users_get_id(ids)) do
    online[user.user_id] = user.online == true
  end
  for _, row in ipairs(rows) do row.online = online[row.id] == true end
end

local function players(body)
  local page = page_number(body.page)
  local status = body.status or "all"
  local query = body.query or ""
  if not page or (status ~= "all" and status ~= "online" and status ~= "offline")
    or type(query) ~= "string" or #query > 256 or query:find("%z") then return fail("bad_filter") end

  local offset = (page - 1) * PAGE_SIZE
  local result = { ok = true, page = page, page_size = PAGE_SIZE, total = 0, players = {} }
  if status == "all" then
    result.total = nk.sql_query("SELECT count(*)::bigint AS total " .. player_filter, { SYSTEM_USER, query })[1].total
    result.players = nk.sql_query(player_fields .. player_filter .. " ORDER BY id LIMIT $3::int OFFSET $4::int",
      { SYSTEM_USER, query, PAGE_SIZE, offset })
    mark_online(result.players)
    return result
  end

  -- Filter live Nakama presence across all matching accounts before paginating.
  -- Each query uses the ordered primary key, and presence is read in batches.
  local after_id = SYSTEM_USER
  local batch_size = 200
  while true do
    local rows = nk.sql_query(player_fields .. player_filter .. " AND id > $3::uuid ORDER BY id LIMIT $4::int",
      { SYSTEM_USER, query, after_id, batch_size })
    mark_online(rows)
    for _, row in ipairs(rows) do
      if row.online == (status == "online") then
        result.total = result.total + 1
        if result.total > offset and #result.players < PAGE_SIZE then
          result.players[#result.players + 1] = row
        end
      end
    end
    if #rows < batch_size then return result end
    after_id = rows[#rows].id
  end
end

local function item_name(id, def)
  local name
  for _, candidate in ipairs({ def.name or "", def.title or "", ItemNames[id] or "" }) do
    if type(candidate) == "string" and candidate:find("%S") and candidate ~= id then
      name = candidate
      break
    end
  end
  if not name then return id end
  if def.kind == "equipment" and def.slot ~= "Relic" and def.tier then
    return name .. " · ТИР-" .. def.tier
  end
  return name
end

local function catalog()
  local items = {}
  for id, def in pairs(get_item_defs()) do
    items[#items + 1] = { id = id, name = item_name(id, def) }
  end
  table.sort(items, function(a, b) return a.id < b.id end)
  return { ok = true, resources = RESOURCES, items = items }
end

local function grant(body)
  if not is_uuid(body.request_id) or type(body.attachments) ~= "table"
    or #body.attachments < 1 or #body.attachments > 20 then return fail("bad_attachments") end
  local attachments, defs = {}, nil
  for index, source in ipairs(body.attachments) do
    if type(source) ~= "table" or type(source.id) ~= "string" or #source.id > 128
      or type(source.amount) ~= "number" or source.amount < 1
      or source.amount ~= math.floor(source.amount) then return fail("bad_attachments") end
    if source.type == "resource" and resource_ids[source.id] then
      if source.amount > RESOURCE_AMOUNT_MAX then return fail("bad_attachments") end
      attachments[index] = { resource = source.id, amount = source.amount }
    elseif source.type == "item" then
      if source.amount > ITEM_AMOUNT_MAX then return fail("bad_attachments") end
      defs = defs or get_item_defs()
      if not defs[source.id] then return fail("unknown_item") end
      attachments[index] = { def_id = source.id, amount = source.amount }
    else
      return fail("bad_attachments")
    end
  end
  local response, reason = Mail.deliver_admin(body.user_id, body.request_id:lower(), attachments)
  if not response then return fail(reason) end
  return { ok = true }
end

local function player_action(body)
  if not is_uuid(body.user_id) or body.user_id == SYSTEM_USER then return fail("bad_user") end
  local row = nk.sql_query("SELECT id::text AS id FROM users WHERE id = $1::uuid", { body.user_id })[1]
  if not row then
    if body.action == "delete" then return { ok = true } end
    return fail("user_not_found")
  end
  if body.action == "grant" then return grant(body) end
  if body.action == "ban" then
    local target = { body.user_id }
    nk.users_ban_id(target)
    -- v3.37 invalidates JWTs issued strictly before the ban's whole second.
    -- Revoke and disconnect again after that second, including a same-second login.
    nk.sql_exec("SELECT pg_sleep(1.05)")
    nk.users_ban_id(target)
  else
    nk.account_delete_id(body.user_id)
  end
  return { ok = true }
end

local function settings_get()
  local values, version = Settings.read()
  local boss = load_module("duel_global_boss")
  return Settings.describe(boss.config(values), values, version)
end

local function settings_save(body)
  local saved, reason = Settings.save(body.version, body.changes)
  if not saved then return fail(reason) end
  return settings_get()
end

local handlers = {
  logs = logs, players = players, catalog = catalog,
  grant = player_action, ban = player_action, delete = player_action,
  settings_get = settings_get, settings_save = settings_save,
}

function M.rpc(ctx, payload)
  -- Only the private HTTP-key caller lacks a player identity and socket.
  if not ctx or ctx.execution_mode ~= "rpc" or (ctx.user_id and ctx.user_id ~= "")
     or (ctx.session_id and ctx.session_id ~= "") then error({ "unauthorized", 16 }) end
  local body = decode(payload, 65536)
  local handler = body and handlers[body.action]
  if not handler then return nk.json_encode(fail("bad_request")) end
  local ok, result = pcall(handler, body)
  if not ok then
    nk.logger_error("Escape admin " .. body.action .. " failed")
    result = fail("server_error")
  end
  return nk.json_encode(result)
end

return M
