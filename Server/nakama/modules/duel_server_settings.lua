local nk = require("nakama")
local smith_ok, Smith = pcall(require, "modules.arena_smith_rewards")
if not smith_ok then Smith = require("arena_smith_rewards") end
local catalog_ok, Catalog = pcall(require, "modules.duel_server_settings_catalog")
if not catalog_ok then Catalog = require("duel_server_settings_catalog") end

local M = {
  COLLECTION = "duel_server_settings",
  KEY = "balance",
  SYSTEM = "00000000-0000-0000-0000-000000000000",
  COMBAT_KEYS = Catalog.combat,
  AI_KEYS = Catalog.ai,
}

local sections, fields = {}, {}

local function section(title, hint)
  local group = { title = title, hint = hint, fields = {} }
  sections[#sections + 1] = group
  return group
end

local function field(group, key, label, kind, default, minimum, maximum, step)
  assert(not fields[key], "duplicate_settings_key:" .. key)
  local spec = { key = key, label = label, kind = kind, default = default, min = minimum, max = maximum, step = step }
  fields[key] = spec
  group.fields[#group.fields + 1] = spec
end

local function integer(group, key, label, default, minimum, maximum, step)
  field(group, key, label, "number", default, minimum, maximum, step or 1)
end

local arena = section("Правила турниров", "Действуют для новых очередей. У открытой очереди и начатого турнира сохраняются их условия.")
integer(arena, "arena.forecast_percent", "Изменение приза за прогноз, %", 20, 0, 100)
integer(arena, "arena.countdown_seconds", "Пауза перед каждым раундом, с", 20, 5, 120)
integer(arena, "arena.bot_fill_seconds_min", "Минимальное ожидание бота, с", 5, 1, 120)
integer(arena, "arena.bot_fill_seconds_max", "Максимальное ожидание бота, с", 8, 1, 120)

local kinds, stages = {"ore", "gold", "smith"}, {"qf", "sf", "final"}
local kind_titles = { ore = "Турнир руды", gold = "Турнир золота", smith = "Турнир кузнеца" }
local tier_ids = { ore = {"500", "2000"}, gold = {"600", "2400"}, smith = {"green", "blue", "purple"} }
local tier_titles = { green = "Зелёные слитки", blue = "Синие слитки", purple = "Фиолетовые слитки" }
local smith_currency_defaults = {300, 600, 1200}
for _, kind in ipairs(kinds) do
  for index, tier in ipairs(tier_ids[kind]) do
    local group = section(kind_titles[kind] .. " · " .. (tier_titles[tier] or (index == 1 and "малая ставка" or "большая ставка")))
    local prefix = "arena." .. kind .. "." .. tier .. "."
    if kind == "smith" then
      local defaults = Smith.tier(tier)
      integer(group, prefix .. "entry", "Взнос в слитках", defaults.entry, 1, 500)
      integer(group, prefix .. "gold", "Золото чемпиону", smith_currency_defaults[index], 0, 1000000)
      integer(group, prefix .. "ore", "Руда чемпиону", smith_currency_defaults[index], 0, 1000000)
      integer(group, prefix .. "champion", "Слитки чемпиону", defaults.champion, 0, 500)
      integer(group, prefix .. "consolation", "Слитки за завершённый проигрыш", defaults.consolation, 0, 500)
      integer(group, prefix .. "fallback", "Слитки, если новый рецепт недоступен", defaults.fallback_ingots, 0, 500)
    else
      local entry = tonumber(tier)
      integer(group, prefix .. "entry", "Входной взнос", entry, 1, 1000000)
      integer(group, prefix .. kind, "Базовый приз чемпиону", entry * 5, 0, 1000000)
    end
  end
end

local bots = section("Видимость ботов", "Скрытые ряды учитываются при выборе хода. Исходные правила дают 0 рядов, а части турнирных ботов в финале доступен 1 ряд.")
local stage_titles = { qf = "четвертьфинал", sf = "полуфинал", final = "финал" }
for _, kind in ipairs(kinds) do
  for _, stage in ipairs(stages) do
    field(bots, "bots." .. kind .. "." .. stage, kind_titles[kind] .. " · " .. stage_titles[stage], "rows", -1, -1, 2, 1)
  end
end
field(bots, "bots.mine.easy", "Лёгкая шахта", "rows", -1, -1, 2, 1)
field(bots, "bots.mine.medium", "Средняя шахта", "rows", -1, -1, 2, 1)
field(bots, "bots.mine.hard", "Сложная шахта", "rows", -1, -1, 2, 1)
field(bots, "bots.race", "Гонка маны", "rows", -1, -1, 2, 1)
field(bots, "bots.boss", "Мировой босс", "rows", -1, -1, 2, 1)

local boss = section("Мировой босс", "Настройки вступают в силу при создании следующего недельного события.")
local function boss_text(key, label, maximum, default)
  field(boss, "boss." .. key, label, "text", default, 1, maximum)
end
boss_text("name", "Имя босса", 100, "Сердце Разлома")
boss_text("reward_title", "Заголовок письма о награде", 160, "Глобальный босс повержен")
boss_text("reward_body", "Текст письма о награде", 2000, "Разлом закрыт общими усилиями. Забери награду за свой вклад.")
integer(boss, "boss.max_hp", "Общее здоровье", 550000, 50000, 1000000000, 50000)
integer(boss, "boss.base_damage", "Базовый урон", 3500, 500, 1000000, 500)
integer(boss, "boss.base_armor", "Базовая броня", 1000, 0, 100000)
field(boss, "boss.crit_percent", "Критический удар, %", "number", 5, 0, 100, 0.1)
integer(boss, "boss.max_turns", "Ходов на одну попытку", 30, 1, 60)
integer(boss, "boss.attempts_total", "Попыток за неделю", 3, 1, 10)
integer(boss, "boss.eligibility_min_damage", "Минимальный вклад для награды", 1, 1, 1000000000)
field(boss, "boss.think_seconds", "Задержка хода, с", "number", 2, 0.1, 10, 0.1)
field(boss, "boss.adaptation_damage_percent", "Адаптация — прирост урона за номер хода, %", "number", 1, 0, 100, .1)
fields["boss.adaptation_damage_percent"].hint = "Текущий урон босса ограничен 1 000 000."
field(boss, "boss.adaptation_crit_percent", "Адаптация — прирост крита за номер хода, п.п.", "number", 1, 0, 100, .1)
field(boss, "boss.scream_hp_percent", "Крик — доля начального HP, %", "number", 20, 0, 100, .1)
integer(boss, "boss.scream_cooldown_turns", "Крик — перезарядка в ходах босса", 2, 1, 60)
integer(boss, "boss.reconnect_grace_seconds", "Ожидание переподключения в бою с боссом, с", 20, 5, 3600)

local rewards = section("Награды мирового босса", "Ноль убирает вложение из награды следующего события.")
integer(rewards, "boss.gold", "Золото", 1500, 0, 1000000)
integer(rewards, "boss.ore", "Руда", 2000, 0, 1000000)
integer(rewards, "boss.matter", "Материя", 5, 0, 1000000)
integer(rewards, "boss.recipe", "Случайный легендарный чертёж", 1, 0, 1)
integer(rewards, "boss.tesseract", "Тессеракт", 1, 0, 50)
integer(rewards, "boss.elixir", "Случайный эликсир", 1, 0, 50)
integer(rewards, "boss.scroll", "Свиток щедрой добычи", 1, 0, 50)

for _, group in ipairs(Catalog.sections) do
  sections[#sections + 1] = group
  for _, spec in ipairs(group.fields) do
    assert(not fields[spec.key], "duplicate_settings_key:" .. spec.key)
    fields[spec.key] = spec
  end
end

local function valid(spec, value)
  if spec.kind == "boolean" then return type(value) == "boolean" end
  if spec.kind == "enum" then
    for _, option in ipairs(spec.options or {}) do
      if value == option.value then return true end
    end
    return false
  end
  if spec.kind == "text" then
    if type(value) ~= "string" or not value:find("%S") or value:find("%c") then return false end
    local _, characters = value:gsub("[^\128-\191]", "")
    return characters <= spec.max
  end
  if type(value) ~= "number" or value ~= value or value < spec.min or value > spec.max then return false end
  local intervals = (value - spec.min) / spec.step
  return math.abs(intervals - math.floor(intervals + 0.5)) < 0.000001
end

function M.from_row(row)
  if not row then return {}, "*" end
  local value = row.value
  if type(value) == "string" then value = nk.json_decode(value) end
  assert(type(value) == "table" and type(value.values) == "table", "settings_invalid_record")
  assert(type(row.version) == "string" and row.version ~= "", "settings_invalid_version")
  return value.values, row.version
end

function M.read()
  local rows = nk.storage_read({{ user_id = M.SYSTEM, collection = M.COLLECTION, key = M.KEY }})
  assert(type(rows) == "table", "settings_storage_unavailable")
  return M.from_row(rows[1])
end

function M.value(values, key)
  local spec = assert(fields[key])
  if spec.readonly then return spec.default end
  local stored = values and values[key]
  if valid(spec, stored) then return stored end
  return spec.default
end

function M.current(key, fallback)
  if not fields[key] then
    assert(fallback ~= nil, "unknown_settings_key:" .. tostring(key))
    return fallback
  end
  return M.value(M.read(), key)
end

local config_cache, config_cache_until
function M.cached_values()
  local now = nk.time and nk.time() / 1000 or os.time()
  if not config_cache or not config_cache_until or now >= config_cache_until then
    config_cache = M.read()
    config_cache_until = now + 1
  end
  return config_cache
end
function M.config_override(name, fallback)
  local key = Catalog.config[name]
  if not key then return fallback end
  return M.value(M.cached_values(), key)
end

function M.arena_profile(values, kind, tier, legacy_smith)
  local prefix = "arena." .. kind .. "." .. tier .. "."
  local profile = {
    entry = M.value(values, prefix .. "entry"),
    gold = fields[prefix .. "gold"] and M.value(values, prefix .. "gold") or 0,
    ore = fields[prefix .. "ore"] and M.value(values, prefix .. "ore") or 0,
    forecast = M.value(values, "arena.forecast_percent"),
    countdown = M.value(values, "arena.countdown_seconds"),
    bot_fill_min = M.value(values, "arena.bot_fill_seconds_min"),
    bot_fill_max = M.value(values, "arena.bot_fill_seconds_max"),
    bot_rows = {},
  }
  for _, stage in ipairs(stages) do
    profile.bot_rows[stage] = M.value(values, "bots." .. kind .. "." .. stage)
  end
  if kind == "smith" then
    profile.entry = legacy_smith and 50 or profile.entry
    profile.champion = legacy_smith and 0 or M.value(values, prefix .. "champion")
    profile.consolation = legacy_smith and 0 or M.value(values, prefix .. "consolation")
    profile.fallback_ingots = legacy_smith and 0 or M.value(values, prefix .. "fallback")
  end
  return profile
end

function M.terms(profile)
  return table.concat({profile.entry, profile.gold, profile.ore, profile.champion or 0,
    profile.consolation or 0, profile.fallback_ingots or 0, profile.forecast}, ":")
end

function M.bot_rows(key)
  local ok, values = pcall(M.read)
  return M.value(ok and values or nil, key)
end

function M.save(version, changes)
  if type(version) ~= "string" or #version == 0 or #version > 64
    or type(changes) ~= "table" or next(changes) == nil then return nil, "bad_settings" end
  local values, current = M.read()
  if current ~= version then return nil, "settings_conflict" end
  local merged = {}
  for key, value in pairs(values) do merged[key] = value end
  for key, value in pairs(changes) do
    if not fields[key] or fields[key].readonly or not valid(fields[key], value) then return nil, "bad_settings" end
    merged[key] = value
  end
  if M.value(merged, "arena.bot_fill_seconds_min") > M.value(merged, "arena.bot_fill_seconds_max") then
    return nil, "bad_bot_fill_interval"
  end
  if M.value(merged, "ai.bot_think_seconds_human_like_min") > M.value(merged, "ai.bot_think_seconds_human_like_max") then
    return nil, "bad_bot_think_interval"
  end
  if M.value(merged, "ai.bot_survival_hp_enter") > M.value(merged, "ai.bot_survival_hp_exit") then
    return nil, "bad_bot_survival_interval"
  end
  local cap = M.value(merged, "game.pve_energy_regen_cap") + 11 * M.value(merged, "game.pve_energy_regen_per_level")
  if cap > 20000 then return nil, "bad_energy_cap" end
  if M.value(merged, "game.player_base_crit") + 11 * M.value(merged, "game.player_crit_per_level") > 1 then
    return nil, "bad_player_crit"
  end
  local ok = pcall(nk.storage_write, {{user_id = M.SYSTEM, collection = M.COLLECTION, key = M.KEY,
    version = current, permission_read = 0, permission_write = 0, value = { schema = 1, values = merged }}})
  if not ok then
    local _, latest = M.read()
    return nil, latest ~= current and "settings_conflict" or "server_error"
  end
  config_cache, config_cache_until = nil, nil
  return true
end

function M.describe(boss_config, values, version)
  local result = {}
  local effective = {
    ["boss.name"] = boss_config.name, ["boss.max_hp"] = boss_config.max_hp,
    ["boss.reward_title"] = boss_config.reward_title, ["boss.reward_body"] = boss_config.reward_body,
    ["boss.base_damage"] = boss_config.base_damage, ["boss.base_armor"] = boss_config.base_armor,
    ["boss.crit_percent"] = math.floor(boss_config.base_crit * 1000 + 0.5) / 10,
    ["boss.max_turns"] = boss_config.max_turns, ["boss.attempts_total"] = boss_config.attempts_total,
    ["boss.eligibility_min_damage"] = boss_config.eligibility_min_damage,
    ["boss.think_seconds"] = math.floor(boss_config.think_seconds * 10 + 0.5) / 10,
  }
  for key, amount in pairs(boss_config.rewards) do effective["boss." .. key] = amount end
  for key, amount in pairs(boss_config.reward_items) do effective["boss." .. key] = amount end
  for index, group in ipairs(sections) do
    local available = {}
    for n, spec in ipairs(group.fields) do
      local value = effective[spec.key]
      if value == nil then value = M.value(values, spec.key) end
      available[n] = { key = spec.key, label = spec.label, kind = spec.kind, min = spec.min, max = spec.max,
        step = spec.step, value = value, default = spec.default, hint = spec.hint, readonly = spec.readonly,
        options = spec.options }
    end
    result[index] = { title = group.title, hint = group.hint, fields = available }
  end
  return { ok = true, version = version, sections = result }
end

return M
