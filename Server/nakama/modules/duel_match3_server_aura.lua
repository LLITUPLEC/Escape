-- Глобальные ауры: ручное событие с приоритетом над расписанием по МСК.
-- Вынесено из duel_match3.lua из‑за лимита ~200 local в одном чанке Lua.
return function(deps)
  local nk = deps.nk
  local CFG = deps.CFG
  local decode_storage_value = deps.decode_storage_value

  local _cache_doc = nil
  local _cache_expiry = nil
  local _cache_start = nil
  local _cache_loaded = false
  local _cache_t = 0
  local _cache_schedule = nil
  local MOSCOW_OFFSET = 3 * 3600
  local LIMITS = {
    all_stats_pct = {-50, 50}, hp_pct = {-50, 50}, damage_pct = {-50, 50},
    armor_pct = {-50, 50}, healing_pct = {-50, 50}, crit_pct = {-25, 25},
    xp_bonus_pct = {-50, 50}, mine_respawn_wait_pct = {-50, 75}, mine_attack_discount_pct = {0, 50},
    gold_bonus_pct = {0, 25}, ore_bonus_pct = {0, 25}, race_goal_reduction_pct = {0, 20},
    race_bomb_turn_bonus = {0, 1},
    tournament_bet_win_bonus_pct = {0, 20}, tournament_bet_loss_reduction_pct = {0, 20},
  }
  local CLASSIC_AFFIXES = { overload = true, frozen = true, scree = true, bare_current = true, mana_vampire = true }
  local PVP_AFFIX_POOL = { "overload", "frozen", "scree", "bare_current", "mana_vampire" }
  local RACE_DESCRIPTION_OLD = "Бомбочка снимает у соперника 2 маны плюс ещё 1 за каждые 5 ходов игрока"
  local RACE_DESCRIPTION_NEW = "Бонус к мане(каждые 5 ходов) распространяется и на бомбочки"

  local function storage_row_time_unix(row)
    if row == nil then return nil end
    local u = row.update_time or row.UpdateTime or row.create_time or row.CreateTime
    if u == nil then return nil end
    if type(u) == "number" then
      if u > 100000000000000 then return math.floor(u / 1000000) end
      if u > 20000000000 then return math.floor(u / 1000) end
      return math.floor(u)
    end
    if type(u) == "string" then
      local y, mo, d, h, mi, se = u:match("^(%d%d%d%d)%-(%d%d)%-(%d%d)[T ](%d%d):(%d%d):(%d%d)")
      if y then
        return os.time({
          year = tonumber(y), month = tonumber(mo), day = tonumber(d),
          hour = tonumber(h), min = tonumber(mi), sec = tonumber(se),
          isdst = false
        })
      end
    end
    return nil
  end

  local function compute_aura_expiry_unix(doc, row)
    if doc == nil then return nil end
    local e = tonumber(doc.ends_at_unix) or tonumber(doc.ends_at)
    if e ~= nil and e > 0 then return math.floor(e) end
    local dur_h = tonumber(doc.duration_hours)
    if dur_h == nil or dur_h <= 0 then return nil end
    local start_u = tonumber(doc.started_at_unix) or tonumber(doc.anchor_unix) or storage_row_time_unix(row) or os.time()
    return math.floor(start_u + dur_h * 3600 + 0.5)
  end

  local M = {}

  local function in_range(value, lo, hi)
    return type(value) == "number" and value >= lo and value <= hi and value == math.floor(value)
  end

  local function compile_schedule(doc)
    if doc.schedule_enabled ~= true or type(doc.schedule) ~= "table" then return nil end
    local cycle = doc.schedule_cycle_minutes
    if cycle ~= 720 and cycle ~= 1440 then return nil end
    if #doc.schedule > 12 then return nil end
    for key in pairs(doc.schedule) do
      if not in_range(key, 1, #doc.schedule) then return nil end
    end
    local ids, intervals, slots = {}, {}, {}
    for i = 1, #doc.schedule do
      local slot = doc.schedule[i]
      if type(slot) ~= "table" or type(slot.id) ~= "string" or #slot.id > 48
          or not string.match(slot.id, "^[a-z0-9][a-z0-9_%-]*$") or ids[slot.id]
          or type(slot.title) ~= "string" or #slot.title > 480 or not slot.title:match("%S")
          or (slot.description ~= nil and (type(slot.description) ~= "string" or #slot.description > 6000))
          or type(slot.enabled) ~= "boolean"
          or not in_range(slot.start_minute, 0, 1439)
          or not in_range(slot.duration_minutes, 1, cycle) then return nil end
      ids[slot.id] = true
      local clean = { id = slot.id, title = slot.title, description = slot.description,
        duration_hours = slot.duration_minutes / 60, source = "schedule", active = true }
      if slot.id == "core-race" and slot.description then
        clean.description = slot.description:gsub(RACE_DESCRIPTION_OLD, RACE_DESCRIPTION_NEW, 1)
      end
      for field, range in pairs(LIMITS) do
        local value = slot[field]
        if value ~= nil then
          if not in_range(value, range[1], range[2]) then return nil end
          clean[field] = value
        end
      end
      if slot.pvp_classic_affix ~= nil then
        if type(slot.pvp_classic_affix) ~= "string" or not CLASSIC_AFFIXES[slot.pvp_classic_affix] then return nil end
        clean.pvp_classic_affix = slot.pvp_classic_affix
      end
      if slot.pvp_affix_mode ~= nil then
        if slot.pvp_affix_mode ~= "random" or slot.pvp_classic_affix ~= nil then return nil end
        clean.pvp_affix_mode = "random"
      end
      if slot.enabled then
        local start = slot.start_minute % cycle
        local ending = start + slot.duration_minutes
        intervals[#intervals + 1] = { start, math.min(ending, cycle) }
        if ending > cycle then intervals[#intervals + 1] = { 0, ending - cycle } end
        slots[#slots + 1] = { start = start * 60, duration = slot.duration_minutes * 60, aura = clean }
      end
    end
    table.sort(intervals, function(a, b) return a[1] < b[1] end)
    for i = 2, #intervals do
      if intervals[i][1] < intervals[i-1][2] then return nil end
    end
    return { cycle = cycle * 60, slots = slots }
  end

  local function cached_active(now)
    if _cache_doc ~= nil and (_cache_start == nil or now >= _cache_start)
        and (_cache_expiry == nil or now < _cache_expiry) then return _cache_doc, _cache_expiry end
    local schedule = _cache_schedule
    if schedule == nil then return nil end
    local local_second = (now + MOSCOW_OFFSET) % schedule.cycle
    for _, slot in ipairs(schedule.slots) do
      local elapsed = (local_second - slot.start) % schedule.cycle
      if elapsed < slot.duration then return slot.aura, now + slot.duration - elapsed end
    end
    return nil
  end

  function M.get_active(at_unix)
    local now = os.time()
    local at = at_unix or now
    local ttl = math.max(5, tonumber(CFG.SERVER_AURA_CACHE_TTL_SECONDS) or 30)
    if _cache_loaded and now >= _cache_t and (now - _cache_t) < ttl then
      return cached_active(at)
    end

    local ok_read, rows = pcall(function()
      return nk.storage_read({
        {
          collection = CFG.SERVER_AURA_COLLECTION,
          key = CFG.SERVER_AURA_KEY,
          user_id = CFG.SERVER_AURA_STORAGE_USER_ID,
        },
      })
    end)
    _cache_t = now
    _cache_doc = nil
    _cache_expiry = nil
    _cache_start = nil
    _cache_schedule = nil
    _cache_loaded = ok_read

    if not ok_read or rows == nil or #rows == 0 then
      return nil
    end

    local row = rows[1]
    local doc = decode_storage_value(row) or {}
    if type(doc) ~= "table" then return nil end
    _cache_schedule = compile_schedule(doc)
    if doc.active == false or doc.enabled == false then
      return cached_active(at)
    end

    local exp = compute_aura_expiry_unix(doc, row)
    local start = tonumber(doc.started_at_unix) or tonumber(doc.anchor_unix)
    if start ~= nil and start <= 0 then start = nil end
    if start ~= nil and (start ~= start or start == math.huge or start == -math.huge) then return cached_active(at) end
    if exp ~= nil and (exp ~= exp or exp == math.huge or exp == -math.huge or (start ~= nil and exp <= start)) then return cached_active(at) end

    _cache_expiry = exp
    _cache_start = start
    doc.source = "manual"
    _cache_doc = doc
    return cached_active(at)
  end

  function M.classic_affix(aura)
    local affix = aura and aura.pvp_classic_affix
    return CLASSIC_AFFIXES[affix] and affix or nil
  end

  function M.valid_pvp_affix(affix)
    return CLASSIC_AFFIXES[affix] and affix or nil
  end

  function M.pick_pvp_affix(aura, classic)
    if aura and aura.source == "schedule" and aura.pvp_affix_mode == "random" then
      return PVP_AFFIX_POOL[math.random(#PVP_AFFIX_POOL)]
    end
    return classic and M.classic_affix(aura) or nil
  end

  function M.race_bomb_bonus(aura)
    return aura ~= nil and aura.source == "schedule" and aura.race_bomb_turn_bonus == 1
  end

  function M.attack_costs(costs, aura)
    local pct = aura and aura.source == "schedule" and aura.mine_attack_discount_pct
    if not in_range(pct, 1, 50) then return costs end
    local result = {}
    for i, cost in ipairs(costs) do
      local amount = cost.amount
      -- A whole resource is always charged. Preserve non-currency item costs.
      if cost.resource == "energy" or cost.resource == "gold" or cost.resource == "ore" or cost.resource == "matter" then
        amount = math.max(1, math.floor((amount * (100 - pct) + 50) / 100))
      end
      result[i] = { resource = cost.resource, amount = amount }
    end
    return result
  end

  function M.race_goal(base, aura)
    local pct = aura and aura.race_goal_reduction_pct
    if not in_range(pct, 0, 20) or pct == 0 then return base end
    return math.max(1, math.floor(base * (100 - pct) / 100 + 0.5))
  end

  function M.xp_multiplier(aura)
    if aura == nil then return 1 end
    local p = tonumber(aura.xp_bonus_pct) or tonumber(aura.xp_pct) or 0
    return math.max(0, 1 + p / 100)
  end

  -- Currency boosts share the same domain as the personal PvE scroll: max,
  -- never a product. Existing auras without explicit currency fields stay x1.
  function M.currency_multiplier(aura, currency)
    if aura==nil then return 1 end
    local percent=tonumber(aura[currency.."_bonus_pct"]) or tonumber(aura[currency.."_pct"])
      or tonumber(aura.currency_bonus_pct) or 0
    return math.max(1,1+percent/100)
  end

  function M.apply_to_pve_reward_xp(reward_xp, aura)
    local m = M.xp_multiplier(aura)
    if m == 1 then return reward_xp end
    return math.max(0, math.ceil((tonumber(reward_xp) or 0) * m))
  end

  --- mine_respawn_wait_pct: +50 → таймер короче в 2 раза (10→5 мин); −50 → длиннее (10→15 мин).
  function M.mine_respawn_duration_seconds(base_seconds, aura)
    local b = math.max(1, math.floor(tonumber(base_seconds) or 600))
    if aura == nil then return b end
    local p = tonumber(aura.mine_respawn_wait_pct) or tonumber(aura.mine_respawn_pct) or 0
    if p == 0 then return b end
    local mult = 1 - p / 100
    mult = math.max(0.05, math.min(20, mult))
    return math.max(10, math.floor(b * mult + 0.5))
  end

  --- crit_pct: аддитивные пункты шанса крита (15 → +0.15 к base_crit, в UI «+15%»).
  --- Остальные *_pct — множители: 20 → ×1.20.
  function M.apply_to_pve_player_stats(stats, aura)
    if stats == nil or aura == nil then return end
    local function pct_mul(p)
      p = tonumber(p) or 0
      return math.max(-0.95, 1 + p / 100)
    end
    local all_ex_crit = pct_mul(aura.all_stats_pct or aura.stats_bonus_pct)
    local m_hp = all_ex_crit * pct_mul(aura.hp_pct)
    local m_dmg = all_ex_crit * pct_mul(aura.damage_pct)
    local m_arm = all_ex_crit * pct_mul(aura.armor_pct)
    local m_heal = all_ex_crit * pct_mul(aura.healing_pct)
    local crit_add = (tonumber(aura.crit_pct) or 0) / 100

    local max_hp = math.max(1, math.floor((tonumber(stats.max_hp) or CFG.MAX_HP) * m_hp + 0.5))
    local hp = math.floor((tonumber(stats.hp) or max_hp) * m_hp + 0.5)
    stats.max_hp = max_hp
    stats.hp = math.min(max_hp, math.max(1, hp))
    stats.base_damage = math.max(0, math.floor((tonumber(stats.base_damage) or 0) * m_dmg + 0.5))
    stats.base_armor = math.max(0, math.floor((tonumber(stats.base_armor) or 0) * m_arm + 0.5))
    stats.base_heal = math.floor((tonumber(stats.base_heal) or 0) * m_heal + 0.5)
    stats.base_crit = math.max(0, math.min(1, (tonumber(stats.base_crit) or 0) + crit_add))
    stats.initial_hp = stats.max_hp
  end

  function M.public_snapshot()
    local aura, exp = M.get_active()
    if aura == nil then
      return { ok = true, active = false }
    end
    return {
      ok = true,
      active = true,
      title = tostring(aura.title or ""),
      description = tostring(aura.description or ""),
      endsAtUnix = exp or 0,
      allStatsPct = tonumber(aura.all_stats_pct) or tonumber(aura.stats_bonus_pct) or 0,
      critPct = tonumber(aura.crit_pct) or 0,
      hpPct = tonumber(aura.hp_pct) or 0,
      damagePct = tonumber(aura.damage_pct) or 0,
      armorPct = tonumber(aura.armor_pct) or 0,
      healingPct = tonumber(aura.healing_pct) or 0,
      xpBonusPct = tonumber(aura.xp_bonus_pct) or tonumber(aura.xp_pct) or 0,
      mineRespawnWaitPct = tonumber(aura.mine_respawn_wait_pct) or tonumber(aura.mine_respawn_pct) or 0,
      durationHours = tonumber(aura.duration_hours) or 0,
      goldBonusPct = tonumber(aura.gold_bonus_pct or aura.gold_pct or aura.currency_bonus_pct) or 0,
      oreBonusPct = tonumber(aura.ore_bonus_pct or aura.ore_pct or aura.currency_bonus_pct) or 0,
      source = aura.source == "schedule" and "schedule" or "manual",
      scheduleId = aura.id or "",
      pvpClassicAffix = M.classic_affix(aura) or "",
      pvpAffixMode = aura.source == "schedule" and aura.pvp_affix_mode or "",
      raceGoalReductionPct = tonumber(aura.race_goal_reduction_pct) or 0,
      raceBombTurnBonus = M.race_bomb_bonus(aura),
      mineAttackDiscountPct = aura.source == "schedule" and tonumber(aura.mine_attack_discount_pct) or 0,
      tournamentBetWinBonusPct = tonumber(aura.tournament_bet_win_bonus_pct) or 0,
      tournamentBetLossReductionPct = tonumber(aura.tournament_bet_loss_reduction_pct) or 0,
    }
  end

  function M.rpc_get(ctx, payload)
    return nk.json_encode(M.public_snapshot())
  end

  return M
end
