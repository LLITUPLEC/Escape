local M = { sections = {}, config = {}, combat = {}, ai = {} }

local function group(title, hint)
  local value = { title = title, hint = hint, fields = {} }
  M.sections[#M.sections + 1] = value
  return value
end

local function number(section, key, label, default, minimum, maximum, step, hint)
  section.fields[#section.fields + 1] = {
    key = key, label = label, kind = "number", default = default,
    min = minimum, max = maximum, step = step or 1, hint = hint,
  }
end

local function cfg(section, name, label, default, minimum, maximum, step)
  local key = "game." .. name:lower()
  M.config[name] = key
  number(section, key, label, default, minimum, maximum, step)
end

local optional = group("Автоматические боты", "Общий переключатель управляет подстановкой соперников и искусственным онлайном. Уже начатые бои продолжаются.")
for _, row in ipairs({
  {"bots.enabled", "Автоматические боты"},
  {"bots.arena.ore.enabled", "Боты в турнирах руды"},
  {"bots.arena.gold.enabled", "Боты в турнирах золота"},
  {"bots.arena.smith.enabled", "Боты в турнирах кузнеца"},
  {"bots.race.enabled", "Бот при долгом поиске в «Спуске»"},
  {"bots.fake_online.enabled", "Искусственные игроки в онлайне"},
}) do
  optional.fields[#optional.fields + 1] = {key = row[1], label = row[2], kind = "boolean", default = true}
end

number(optional, "bots.race.wait_seconds", "Поиск человека перед подстановкой бота в «Спуске», с", 20, 1, 120)

local ai = group("Поведение AI", "Параметры фиксируются при создании боя. Изменения используются следующими противниками.")
for _, row in ipairs({
  {"BOT_THINK_SECONDS", "Обычное обдумывание хода, с", 5, .1, 120, .1},
  {"BOT_THINK_SECONDS_FAST", "Обдумывание дополнительного хода, с", 2.5, .1, 120, .1},
  {"BOT_THINK_SECONDS_HUMAN_LIKE_MIN", "Минимальная пауза бота с именем игрока, с", 7, 1, 120},
  {"BOT_THINK_SECONDS_HUMAN_LIKE_MAX", "Максимальная пауза бота с именем игрока, с", 22, 1, 120},
  {"BOT_SIM_QUALITY_Y_MIN", "Первая учитываемая строка поля", 2, 0, 2},
  {"BOT_SIM_QUALITY_Y_MIN_HUMAN_LIKE_FINAL", "Первая учитываемая строка в финале", 1, 0, 2},
  {"BOT_SURVIVAL_HP_ENTER", "Здоровье для перехода к выживанию", 30, 0, 1000000},
  {"BOT_SURVIVAL_HP_EXIT", "Здоровье для выхода из выживания", 75, 0, 1000000},
  {"BOT_SURVIVAL_HEAL_MANA_SLACK", "Допустимая потеря маны ради лечения", 5, 0, 10000},
  {"BOT_FURY_FINISH_MIN_MANA", "Мана для добивающей комбинации", 60, 0, 10000},
  {"RACE_BOT_PETARD_BANK_MIN", "«Спуск» — зарядов для петарды", 30, 0, 10000},
  {"RACE_BOT_PETARD_BANK_PRESSURE", "«Спуск» — зарядов для петарды при угрозе", 15, 0, 10000},
  {"RACE_BOT_PETARD_OPP_TO_GOAL", "«Спуск» — расстояние соперника до цели", 50, 0, 1000000},
}) do
  M.ai[#M.ai + 1] = row[1]
  number(ai, "ai." .. row[1]:lower(), row[2], row[3], row[4], row[5], row[6])
end

local energy = group("Энергия", "Цены и размер покупки отображаются клиентом с поддержкой серверных настроек. Восстановление учитывает уровень героя.")
cfg(energy, "PVE_ENERGY_REGEN_CAP", "Порог восстановления на первом уровне", 100, 1, 20000)
cfg(energy, "PVE_ENERGY_REGEN_PER_LEVEL", "Прибавка порога за уровень", 10, 0, 1000)
cfg(energy, "PVE_ENERGY_REGEN_SECONDS", "Секунд на восстановление единицы", 60, 1, 86400)
cfg(energy, "PVE_ENERGY_BUY_MATTER_COST", "Цена покупки в материи", 1, 1, 1000000)
cfg(energy, "PVE_ENERGY_BUY_MATTER_GRANT", "Энергии за покупку материей", 100, 1, 20000)
cfg(energy, "PVE_ENERGY_BUY_GOLD_COST", "Цена покупки в золоте", 1000, 1, 1000000000)
cfg(energy, "PVE_ENERGY_BUY_GOLD_GRANT", "Энергии за покупку золотом", 100, 1, 20000)

local mine = group("Шахта", "Новые интервалы применяются к последующим победам и призывам. Уже открытые этажи сохраняются.")
cfg(mine, "MINE_RESPAWN_NORMAL_SECONDS", "Восстановление обычного монстра, с", 600, 10, 604800)
cfg(mine, "MINE_RESPAWN_BOSS_SECONDS", "Базовое восстановление босса, с", 14400, 10, 604800)
cfg(mine, "MINE_SUMMON_ENERGY_COST", "Энергия за призыв противника", 5, 0, 20000)
cfg(mine, "MINE_SUMMON_GOLD_COST", "Золото за призыв противника", 50, 0, 1000000000)
for index, difficulty in ipairs({"easy", "medium", "hard"}) do
  number(mine, "mine.rewards.multiplier." .. difficulty, ({"Лёгкая", "Средняя", "Сложная"})[index] .. " шахта — множитель наград",
    ({1, 1.5, 2})[index], 0, 100, .01)
  number(mine, "mine.barrier.multiplier." .. difficulty, ({"Лёгкая", "Средняя", "Сложная"})[index] .. " шахта — множитель цены прохода",
    ({1, 3, 5})[index], 0, 100)
end
number(mine, "mine.rewards.boss_ingot_multiplier", "Дополнительный множитель слитков босса", 2, 0, 100, .01)
for index, chance in ipairs({.25, .5, .75}) do
  number(mine, "mine.ingot.floor_cycle." .. index .. ".chance", "Шанс слитка — этаж " .. index .. " каждого блока", chance, 0, 1, .001)
end
for index, floor in ipairs({1, 2, 3, 5, 6, 7, 9, 11}) do
  number(mine, "mine.recipe.floor." .. floor .. ".chance", "Шанс рецепта на этаже " .. floor,
    ({.50, .45, .40, .35, .30, .25, .20, .15})[index], 0, 1, .001)
end

local workshop = group("Ускорение изготовления", "Стоимость подтверждается перед оплатой. Длительность уже начатого крафта сохраняется.")
cfg(workshop, "WORKSHOP_CRAFT_RUSH_GOLD", "Золота за ускорение", 500, 1, 1000000000)
cfg(workshop, "WORKSHOP_CRAFT_RUSH_SECONDS", "Длительность ускорения золотом, с", 1200, 60, 604800)
for index, minutes in ipairs({15, 30, 60}) do
  number(workshop, "workshop.boost.craft_boost_" .. minutes .. ".seconds",
    ({"Кузнечная искра", "Маятник горна", "Хронометр горна"})[index] .. " — ускорение, с", minutes * 60, 60, 604800)
end
for index, difficulty in ipairs({"easy", "medium", "hard"}) do
  number(workshop, "workshop.boost.drop." .. difficulty,
    ({"Лёгкая", "Средняя", "Сложная"})[index] .. " шахта — ускорителей с босса", index, 0, 999)
end

local progression = group("Награды и переименование", "Награды сохраняются при расчёте результата. Уже выданные награды сохраняются.")
cfg(progression, "PVP_WIN_XP", "Опыт за победу в обычной дуэли", 50, 0, 1000000000)
cfg(progression, "PVP_WIN_GOLD", "Золото за победу в обычной дуэли", 75, 0, 1000000000)
cfg(progression, "RACE_DRAW_XP", "Опыт за ничью в «Спуске»", 200, 0, 1000000000)
cfg(progression, "NICKNAME_CHANGE_GOLD_COST", "Золото за повторную смену никнейма", 20000, 0, 1000000000)
number(progression, "inventory.slot_price_matter", "Материя за дополнительную ячейку инвентаря", 3, 1, 1000000)
number(progression, "progression.level_up_matter_multiplier", "Множитель материи в награде за уровень", 1, 0, 1000)
number(progression, "progression.tournament_unlock_wins", "Побед для открытия турниров", 10, 0, 1000000)
local base_stats = group("Характеристики по уровням", "Характеристики пересчитываются при следующем запросе персонажа. Участники начатых боёв используют свой снимок.")
for _, row in ipairs({
  {"PLAYER_BASE_HP", "Здоровье первого уровня", 150, 1, 1000000},
  {"PLAYER_HP_PER_LEVEL", "Здоровье за уровень", 30, 0, 1000000},
  {"PLAYER_DAMAGE_PER_LEVEL", "Урон за уровень", 1, 0, 1000000},
  {"PLAYER_ARMOR_PER_LEVEL", "Броня за уровень", 1, 0, 1000000},
  {"PLAYER_HEALING_PER_LEVEL", "Лечение за уровень", 1, 0, 1000000},
  {"PLAYER_BASE_CRIT", "Шанс крита первого уровня", .005, 0, 1, .001},
  {"PLAYER_CRIT_PER_LEVEL", "Шанс крита за уровень", .005, 0, 1, .001},
}) do
  cfg(base_stats, row[1], row[2], row[3], row[4], row[5], row[6])
end
local metrics = group("Серверная оценка силы", "Коэффициенты расчёта DPS и эффективного здоровья в каталоге противников.")
cfg(metrics, "METRICS_ARMOR_TO_EHP_K", "Коэффициент брони в эффективном здоровье", .05, 0, 100, .001)
cfg(metrics, "METRICS_PLAYER_ARMOR_REF", "Опорная броня игрока", 1000, 1, 1000000000)
number(mine, "mine.relic_recipe_chance_percent", "Шанс рецепта реликвии с босса, %", 25, 0, 100, .1)

for _, kind in ipairs({"mine", "abilities", "pvp"}) do
  local title = ({mine = "Проверка в шахте", abilities = "Способности", pvp = "Проверка в бою"})[kind]
  local daily = group("Задания дня · " .. title, "Награда рассчитывается по достигнутой глубине и сложности шахты. Полученные награды сохраняются.")
  local prefix = "daily." .. kind .. "."
  if kind == "pvp" then
    number(daily, prefix .. "target", "Побед для выполнения", 2, 1, 1000)
    number(daily, prefix .. "gold_base", "Базовое золото", 75, 0, 1000000000)
    number(daily, prefix .. "gold_per_depth", "Золота за шаг глубины", 15, 0, 1000000)
    number(daily, prefix .. "ingot_base", "Базовое число слитков", 2, 0, 1000000)
    number(daily, prefix .. "ingot_per_difficulty", "Слитков за ступень сложности", 1, 0, 1000)
    number(daily, prefix .. "ingot_floor_step", "Этажей на дополнительный слиток", 4, 1, 12)
  else
    local is_mine = kind == "mine"
    number(daily, prefix .. "target_base", "Базовая цель", is_mine and 3 or 4, 1, 1000)
    number(daily, prefix .. "target_variants", "Число вариантов цели", 3, 1, 100)
    number(daily, prefix .. "gold_base", "Базовое золото", is_mine and 100 or 75, 0, 1000000000)
    number(daily, prefix .. "gold_per_depth", "Золота за шаг глубины", is_mine and 15 or 12, 0, 1000000)
    number(daily, prefix .. "ore_base", "Базовая руда", is_mine and 75 or 50, 0, 1000000000)
    number(daily, prefix .. "ore_per_depth", "Руды за шаг глубины", is_mine and 12 or 10, 0, 1000000)
  end
end

local login = group("Награды за вход", "Суммы по дням заданы для первого этажа лёгкой шахты. Дальше они растут с глубиной и округляются вниз. Телепорт выдаётся в указанном количестве.")
local reward_titles = {
  gold = "Золото", ore = "Руда", matter = "Материя", ingot_green = "Зелёные слитки",
  ingot_blue = "Синие слитки", ingot_purple = "Фиолетовые слитки", elixir_assault = "Эликсир натиска",
  elixir_stone = "Эликсир каменной кожи", elixir_gambit = "Эликсир гамбита", scroll_pve_bounty = "Свиток щедрой добычи",
  global_boss_teleport = "Телепорт к мировому боссу",
}
number(login, "daily.complete.scroll_pve_bounty", "Свитков за выполнение всех трёх заданий", 1, 0, 1000)
number(login, "daily.login.bonus_percent_per_depth", "Прибавка за каждый следующий этаж, % от базового количества", 10, 0, 100)
for day, rewards in ipairs({
  {gold = 150, ore = 100}, {ingot_green = 3}, {matter = 2}, {elixir_assault = 1},
  {gold = 300, ore = 200}, {ingot_blue = 3, elixir_stone = 1},
  {scroll_pve_bounty = 1, ingot_purple = 3, elixir_gambit = 1, global_boss_teleport = 1},
}) do
  for _, id in ipairs({"gold", "ore", "matter", "ingot_green", "ingot_blue", "ingot_purple", "elixir_assault",
    "elixir_stone", "elixir_gambit", "scroll_pve_bounty", "global_boss_teleport"}) do
    if rewards[id] then
      number(login, "daily.login." .. day .. "." .. id, "День " .. day .. " · " .. reward_titles[id], rewards[id], 0, 1000000)
    end
  end
end

local consumables = group("Расходники", "Правила расходника фиксируются при его применении. Уже активированные эффекты сохраняют свои параметры.")
local effect_names = {damage = "Урон", armor = "Броня", healing = "Лечение", crit = "Прибавка шанса крита", bounty = "Множитель добычи",
  turn_seconds = "Секунд на ход", healing_add = "Прибавка лечения"}
local definitions = {
  {"elixir_assault", "Натиск", {damage = 1.2, armor = .85, healing = 1, crit = 0}},
  {"elixir_stone", "Каменная кожа", {damage = .9, armor = 1.2, healing = 1, crit = 0}},
  {"elixir_gambit", "Гамбит", {damage = 1, armor = 1, healing = .5, crit = .1}},
  {"scroll_pve_bounty", "Щедрая добыча", {bounty = 1.5}},
  {"scroll_pve_frenzy", "Неистовство", {crit = .85, turn_seconds = 5}},
  {"avicenna_postulates", "Постулаты Авиценны", {healing_add = 1000}},
}
for _, definition in ipairs(definitions) do
  for _, key in ipairs({"damage", "armor", "healing", "crit", "bounty", "turn_seconds", "healing_add"}) do
    if definition[3][key] ~= nil then
      local maximum = key == "crit" and 1 or key == "turn_seconds" and 300 or key == "healing_add" and 1000000 or 10
      local step = (key == "turn_seconds" or key == "healing_add") and 1 or .001
      number(consumables, "consumables." .. definition[1] .. "." .. key, definition[2] .. " · " .. effect_names[key],
        definition[3][key], (key == "turn_seconds" or key == "bounty") and 1 or 0, maximum, step)
    end
  end
end
number(consumables, "consumables.scroll_pve_bounty.seconds", "Щедрая добыча — длительность, с", 3600, 1, 604800)
number(consumables, "consumables.scroll_pve_frenzy.seconds", "Неистовство — длительность, с", 1200, 1, 604800)
number(consumables, "consumables.mead_tournament.bonus_percent", "Медок — бонус к награде, %", 30, 0, 1000)

local combat = group("Правила боя", "Правила фиксируются в новом матче и передаются клиенту. Действующий бой использует свой снимок.")
for _, row in ipairs({
  {"TURN_SECONDS", "Секунд на ход", 30, 5, 300},
  {"RECONNECT_GRACE_SECONDS", "Ожидание переподключения в дуэли, с", 300, 5, 3600},
  {"MATCH_ADMISSION_SECONDS", "Ожидание вступления в бой, с", 20, 5, 300},
  {"ARENA_RECONNECT_GRACE_SECONDS", "Ожидание переподключения в турнире, с", 45, 5, 300},
  {"TURN_READY_TIMEOUT_SECONDS", "Ожидание готовности после анимации, с", 8, 1, 300},
  {"CROSS_ABILITY_COST", "Крест — мана", 20, 0, 10000},
  {"SQUARE_ABILITY_COST", "Квадрат — мана", 20, 0, 10000},
  {"PETARD_ABILITY_COST", "Петарда — мана", 30, 0, 10000},
  {"SHIELD_ABILITY_COST", "Щит — мана", 40, 0, 10000},
  {"FURY_ABILITY_COST", "Ярость — мана", 30, 0, 10000},
  {"CROSS_ABILITY_COOLDOWN", "Крест — перезарядка в ходах", 2, 0, 100},
  {"SQUARE_ABILITY_COOLDOWN", "Квадрат — перезарядка в ходах", 2, 0, 100},
  {"PETARD_ABILITY_COOLDOWN", "Петарда — перезарядка в ходах", 1, 0, 100},
  {"SHIELD_ABILITY_COOLDOWN", "Щит — перезарядка в ходах", 1, 0, 100},
  {"FURY_ABILITY_COOLDOWN", "Ярость — перезарядка в ходах", 2, 0, 100},
  {"ABILITY_BASE_DAMAGE", "Базовый урон способностей", 3, 0, 1000000},
  {"PETARD_DAMAGE", "Урон петарды", 15, 0, 1000000},
  {"SKULL_DAMAGE", "Урон черепа", 5, 0, 1000000},
  {"ANKH_HEAL", "Лечение за анх", 1, 0, 1000000},
  {"FURY_CRIT_CHANCE", "Ярость — прибавка шанса крита", .18, 0, 1, .001},
  {"SHIELD_DURATION_TURNS", "Щит — длительность в ходах", 3, 1, 100},
  {"SHIELD_MAX_STACKS", "Щит — максимум слоёв", 3, 1, 3},
  {"SHIELD_ARMOR_PER_STACK", "Щит — броня за слой", 4, 0, 1000000},
  {"SHIELD_HEAL_PER_STACK", "Щит — лечение за слой", 3, 0, 1000000},
  {"GEM_MANA_RED", "Мана за красный камень", 5, 0, 10000},
  {"GEM_MANA_YELLOW", "Мана за жёлтый камень", 3, 0, 10000},
  {"GEM_MANA_GREEN", "Мана за зелёный камень", 1, 0, 10000},
  {"FROZEN_ABILITY_COST_BONUS", "Холод — дополнительная цена способностей", 10, 0, 10000},
  {"ACID_HP_LOSS_PCT", "Кислота — доля снимаемого HP", .03, 0, 1, .001},
  {"REGEN_HP_PCT", "Регенерация — доля восстановления HP", .03, 0, 1, .001},
  {"RACE_MAX_MANA_MULT", "«Спуск» — потолок маны относительно цели", 1.2, 1, 10, .01},
  {"RACE_SKULL_MANA_DRAIN", "«Спуск» — потеря маны от черепа", 2, 0, 10000},
  {"RACE_ANKH_PETARD_BANK", "«Спуск» — зарядов петарды за анх", 2, 0, 10000},
  {"RACE_PETARD_BANK_CAP", "«Спуск» — предел зарядов петарды", 50, 1, 10000},
  {"RACE_MANA_BONUS_EVERY_ACTIONS", "«Спуск» — ходов до прибавки добычи маны", 5, 1, 10000},
}) do
  M.combat[#M.combat + 1] = row[1]
  number(combat, "combat." .. row[1]:lower(), row[2], row[3], row[4], row[5], row[6])
end

local fixed = group("Прогрессия и устройство игры", "Эти значения показаны для аудита. Их изменение требует согласованного обновления данных игроков или игрового протокола.")
for _, row in ipairs({
  {"PVE_ENERGY_MAX_BASE", "Абсолютная вместимость энергии", "20000", "Снижение вместимости требует сохранения уже купленной энергии."},
  {"PVE_MAX_LEVEL", "Число уровней и этажей", "12", "Связано с каталогами шахты, экипировки и достижений."},
  {"LEVEL_XP", "Общий опыт для уровней 1–12", "0, 100, 320, 804, 1869, 4212, 9367, 20708, 45658, 100548, 221306, 486974", "Смена кривой требует перехода уровней и наград существующих игроков."},
  {"BOARD", "Поле боя", "6 × 8, активная область 6 × 6", "Размеры и координаты входят в сетевой протокол и разметку поля."},
  {"TICK_RATE", "Тиков сервера в секунду", "6", "Согласуется с серверными дедлайнами и сохранёнными матчами."},
  {"MAX_HP", "Базовое здоровье до прогрессии", "150", "Связано с кривой характеристик существующих персонажей."},
  {"MAX_MANA", "Обычный предел маны", "100", "Используется также в представлении и локальных правилах поля."},
  {"BOSS_WEEK", "Расписание мирового босса", "Понедельник, 00:00 МСК; длительность 7 дней", "Граница недели участвует в идентификаторах событий и квитанциях наград."},
}) do
  fixed.fields[#fixed.fields + 1] = {key = "fixed." .. row[1]:lower(), label = row[2], kind = "text",
    default = row[3], readonly = true, hint = row[4]}
end

return M
