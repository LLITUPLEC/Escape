local nk = require("nakama")

local function runtime_lua_require(name_nested, name_root)
  local ok, mod = pcall(require, name_nested)
  if ok and mod ~= nil then return mod end
  return require(name_root)
end

local FakeOnline = runtime_lua_require("modules.duel_fake_online", "duel_fake_online")
local CFG = runtime_lua_require("modules.duel_match3_config", "duel_match3_config")
local Smith = runtime_lua_require("modules.arena_smith_rewards", "arena_smith_rewards")
local Settings = runtime_lua_require("modules.duel_server_settings", "duel_server_settings")
local ConsumableEffects = runtime_lua_require("modules.duel_consumable_effects", "duel_consumable_effects")
local Inventory = runtime_lua_require("modules.duel_match3_inventory", "duel_match3_inventory")
local Guidance = runtime_lua_require("modules.duel_player_guidance", "duel_player_guidance")
local PublicAppearance = runtime_lua_require("modules.duel_public_appearance", "duel_public_appearance")
local ResourceMedals = runtime_lua_require("modules.duel_resource_medals", "duel_resource_medals")
local Lifecycle = runtime_lua_require("modules.duel_match3_lifecycle", "duel_match3_lifecycle")
local FriendsAdmission = runtime_lua_require("modules.duel_friends_admission", "duel_friends_admission")

--- Турнир арены (отдельный chunk — не упирается в лимит локалей duel_match3.lua).
return function(deps)
  local try_match_create = deps.try_match_create
  local make_bot_user_id = deps.make_bot_user_id
  local guard_read_metadata_epoch = deps.guard_read_metadata_epoch
  local guard_assert_client_epoch_matches = deps.guard_assert_client_epoch_matches
  local read_pve_progress = deps.read_pve_progress
  local read_character_sheet = deps.read_character_sheet
  local ensure_sheet_inventory_counts = deps.ensure_sheet_inventory_counts
  local inventory_remove_def_total = deps.inventory_remove_def_total
  local inventory_try_add = deps.inventory_try_add

local ARENA_QUEUE_MAX = 8
local ARENA_BET_BASE_PCT = 20
local LEGACY_SMITH_ENTRY = 50
local AURA_AFFIX_POOL = { "overload", "frozen", "scree", "bare_current", "mana_vampire" }

-- Турнир руды / золота: несколько ставок (очередь лочится на выбран bet_tier, как у кузнеца).
-- Ключ "fixed" — legacy-совместимость со старым клиентом (мапится на базовую ставку).
local ARENA_KIND_SMITH = "smith" -- match3Arena (слитки)
local ARENA_KIND_ORE = "ore"     -- match3Arena_Ore
local ARENA_KIND_GOLD = "gold"   -- match3Arena_Gold
local ARENA_TIERS = { ore = {"500", "2000"}, gold = {"600", "2400"}, smith = {"green", "blue", "purple"} }

local function normalize_kind(k)
  local s = string.lower(tostring(k or ""))
  if s == ARENA_KIND_ORE then return ARENA_KIND_ORE end
  if s == ARENA_KIND_GOLD then return ARENA_KIND_GOLD end
  return ARENA_KIND_SMITH
end

local function normalize_resource_bet_tier(kind, bet)
  local b = string.lower(tostring(bet or ""))
  return b == ARENA_TIERS[kind][2] and b or ARENA_TIERS[kind][1]
end

local function arena_shuffle_inplace(arr)
  for i = #arr, 2, -1 do
    local j = math.random(i)
    arr[i], arr[j] = arr[j], arr[i]
  end
end

local function arena_collect_used_displays(entries)
  local used = {}
  for _, e in ipairs(entries or {}) do
    if e ~= nil and e.display ~= nil and e.display ~= "" then
      used[tostring(e.display)] = true
    end
  end
  return used
end

--- Имя бота из текущего eligible-каталога (всегда-ники + «онлайн» из пула).
local function arena_pick_bot_display(used, settings)
  used = used or {}
  local catalog = FakeOnline.arena_eligible_bot_names(os.time(), settings)
  local free = {}
  for i = 1, #catalog do
    local n = catalog[i]
    if used[n] ~= true then
      free[#free + 1] = n
    end
  end
  if #free > 0 then
    local name = free[math.random(1, #free)]
    used[name] = true
    return name
  end
  -- Каталог исчерпан (ночь / мало pad) — уникальный суффикс, без оффлайн-пула.
  for _ = 1, 32 do
    local name = "Боец_" .. string.sub(nk.uuid_v4(), 1, 8)
    if used[name] ~= true then
      used[name] = true
      return name
    end
  end
  local fallback = "Боец_" .. tostring(os.time())
  used[fallback] = true
  return fallback
end

--- Страховка: перед стартом турнира у ботов не должно быть одинаковых display.
local function arena_dedupe_bot_displays(entries, cooldowns)
  local used = {}
  for name, at in pairs(cooldowns or {}) do
    if (tonumber(at) or 0) + (tonumber(FakeOnline.POOL_TOURNAMENT_COOLDOWN_SEC) or 3600) > os.time() then
      used[name] = true
    end
  end
  for _, e in ipairs(entries or {}) do
    if e ~= nil and e.bot ~= true and e.display ~= nil and e.display ~= "" then
      used[tostring(e.display)] = true
    end
  end
  for _, e in ipairs(entries or {}) do
    if e ~= nil and e.bot == true then
      e.display = arena_pick_bot_display(used)
    end
  end
end

local function arena_bet_to_ingot_def(bet)
  local b = string.lower(tostring(bet or ""))
  if b == "blue" then
    return "ingot_blue"
  end
  if b == "purple" then
    return "ingot_purple"
  end
  return "ingot_green"
end

local function arena_make_bot_uid()
  -- Must match duel_match3 bot_user_id format (zz-bot- prefix) so that:
  -- - winner_uid matches tournament participant uid
  -- - mirror_commit maps HP correctly for bot side
  return make_bot_user_id("arena_" .. nk.uuid_v4())
end

local function final_prize_for_kind_and_bet(kind, bet_tier, rules)
  local k = normalize_kind(kind)
  bet_tier = string.lower(tostring(bet_tier or ""))
  local bet = k ~= ARENA_KIND_SMITH and normalize_resource_bet_tier(k, bet_tier)
    or ((bet_tier == "blue" or bet_tier == "purple") and bet_tier or "green")
  rules = rules or Settings.arena_profile(nil, k, bet)
  return rules.gold, rules.ore
end

local function arena_snapshot_bet_aura(aura, base_pct)
  if type(aura) ~= "table" then return nil end
  local function points(value)
    local number = tonumber(value) or 0
    if number ~= number then return 0 end
    return math.floor(math.max(0, math.min(ARENA_BET_BASE_PCT, number)))
  end
  local bonus = points(aura.tournament_bet_win_bonus_pct)
  local reduction = points(aura.tournament_bet_loss_reduction_pct)
  if bonus == 0 and reduction == 0 then return nil end
  return { win_pct = math.min(100, base_pct + bonus), loss_pct = math.max(0, base_pct - reduction) }
end

local function arena_snapshot_round_affixes(aura)
  if type(aura) ~= "table" or aura.source ~= "schedule" or aura.pvp_affix_mode ~= "random" then return nil end
  local pool = {}
  for i, affix in ipairs(AURA_AFFIX_POOL) do pool[i] = affix end
  -- Draw without replacement. Persist the whole draw with the new tournament
  -- so all pairs use the same rule even if the aura expires or a spawn is retried.
  local result = {}
  for _, stage in ipairs({ "qf", "sf", "final" }) do
    result[stage] = table.remove(pool, math.random(#pool))
  end
  return result
end

local function arena_round_affix(tournament, stage)
  return tournament.round_affixes and tournament.round_affixes[stage] or nil
end

local function arena_apply_bets_to_prize(kind, bet_tier, delta_pct, rules)
  local g, o = final_prize_for_kind_and_bet(kind, bet_tier, rules)
  local payout_pct = math.max(0, 100 + delta_pct)
  return math.floor(g * payout_pct / 100 + 0.5), math.floor(o * payout_pct / 100 + 0.5)
end

local function champion_currency(T, uid, delta_pct)
  local gold, ore = arena_apply_bets_to_prize(T.kind, T.bet_tier, delta_pct, T.rules)
  if T.parts[uid] and T.parts[uid].mead == true then
    local percent=T.parts[uid].mead_bonus_percent
    local total_gold, total_ore = ConsumableEffects.mead_reward(gold,percent), ConsumableEffects.mead_reward(ore,percent)
    return total_gold, total_ore, {
      goldBefore = gold, goldBonus = total_gold - gold,
      oreBefore = ore, oreBonus = total_ore - ore,
    }
  end
  return gold, ore
end

local function arena_open_side_bet_round(T)
  if T == nil or T.phase ~= "countdown" then
    return nil
  end
  local nr = tostring(T.next_round or "")
  if nr == "final" then
    return nil
  end
  if nr == "sf" then
    return "sf"
  end
  return "qf"
end

--- Раунд, чьи ставки ещё лежат в side_bets (открытый countdown или текущий бой).
local function arena_active_side_bet_round(T)
  if T == nil then
    return nil
  end
  local open = arena_open_side_bet_round(T)
  if open ~= nil then
    return open
  end
  local ph = tostring(T.phase or "")
  if ph == "qf" or ph == "sf" then
    return ph
  end
  return nil
end

local function arena_ensure_side_bet_tables(T)
  if type(T.side_bets) ~= "table" then
    T.side_bets = {}
  end
  if type(T.bet_score) ~= "table" then
    T.bet_score = {}
  end
  if type(T.bet_wins) ~= "table" then
    T.bet_wins = {}
  end
  if type(T.bet_losses) ~= "table" then
    T.bet_losses = {}
  end
end

local function arena_bet_prize_rules(T, uid)
  if T == nil then return 0, ARENA_BET_BASE_PCT, ARENA_BET_BASE_PCT end
  arena_ensure_side_bet_tables(T)
  local aura = T.bet_aura
  if aura ~= nil then
    local wins = tonumber(T.bet_wins[uid]) or 0
    local losses = tonumber(T.bet_losses[uid]) or 0
    return wins * aura.win_pct - losses * aura.loss_pct, aura.win_pct, aura.loss_pct
  end
  local score = tonumber(T.bet_score[uid]) or 0
  local base_pct = T.rules and T.rules.forecast or ARENA_BET_BASE_PCT
  return score * base_pct, base_pct, base_pct
end

local function arena_expected_side_bets_for_finalist(bracket_size)
  local n = tonumber(bracket_size) or ARENA_QUEUE_MAX
  if n < 4 then
    n = ARENA_QUEUE_MAX
  end
  local expected = 0
  local round_pairs = math.floor(n / 2)
  while round_pairs >= 2 do
    expected = expected + (round_pairs - 1)
    round_pairs = math.floor(round_pairs / 2)
  end
  return expected
end

local function arena_count_side_bets_placed(T, uid)
  arena_ensure_side_bet_tables(T)
  local bag = T.side_bets[uid]
  if type(bag) ~= "table" then
    return 0
  end
  local n = 0
  for _, picks in pairs(bag) do
    if type(picks) == "table" then
      for _, pick_uid in pairs(picks) do
        if pick_uid ~= nil and pick_uid ~= "" then
          n = n + 1
        end
      end
    end
  end
  return n
end

local function arena_finalist_bets_all(T, uid, won)
  arena_ensure_side_bet_tables(T)
  local expected = arena_expected_side_bets_for_finalist(T.bracket_size)
  local matching = won and T.bet_wins or T.bet_losses
  local opposite = won and T.bet_losses or T.bet_wins
  return expected > 0 and (tonumber(matching[uid]) or 0) == expected
    and (tonumber(opposite[uid]) or 0) == 0 and arena_count_side_bets_placed(T, uid) == expected
end

local function arena_pack_my_side_bets(T, user_id, rk)
  local out = {}
  if T == nil or rk == nil or rk == "" then
    return out
  end
  arena_ensure_side_bet_tables(T)
  local bag = T.side_bets[user_id]
  local picks = bag ~= nil and bag[rk] or nil
  if type(picks) ~= "table" then
    return out
  end
  local plist = T[rk]
  for slot_key, pick_uid in pairs(picks) do
    local slot = tonumber(slot_key) or 0
    local side = ""
    if plist ~= nil and plist[slot] ~= nil then
      if tostring(plist[slot].uid_a) == tostring(pick_uid) then
        side = "a"
      elseif tostring(plist[slot].uid_b) == tostring(pick_uid) then
        side = "b"
      end
    end
    out[#out + 1] = {
      round = rk,
      slot = slot,
      side = side,
      pick_uid = tostring(pick_uid or ""),
    }
  end
  return out
end

local function arena_pair_row_from_slots(a, b)
  return {
    uid_a = a.uid,
    uid_b = b.uid,
    display_a = a.display,
    display_b = b.display,
    avatar_a = a.avatar_id,
    avatar_b = b.avatar_id,
    bot_a = a.bot == true,
    bot_b = b.bot == true,
    hp_a = 0,
    hp_b = 0,
    hp_max_a = 0,
    hp_max_b = 0,
    hp_known_a = false,
    hp_known_b = false,
    status = "pending",
    match_id = "",
    winner_uid = "",
  }
end

local function arena_build_round_from_slots(slots)
  local pairs = {}
  local n = math.floor(#slots / 2)
  for i = 1, n do
    pairs[#pairs + 1] = arena_pair_row_from_slots(slots[(i - 1) * 2 + 1], slots[(i - 1) * 2 + 2])
  end
  return pairs
end

-- All authoritative state is shared across runtime VMs. A single storage batch
-- commits the state change and its money/stat effects, or commits nothing.
local SYSTEM = "00000000-0000-0000-0000-000000000000"
local TOURNAMENTS = "arena_tournament"
local QUEUES = "arena_queue"
local RETRIES = 12
local SPAWN_LEASE_SECONDS = 30
local ABSENCE_CONFIRM_SECONDS = 5
local REPLAY_VISIT_SECONDS = 8
local function read_row(uid, collection, key)
  local rows = nk.storage_read({ { user_id = uid, collection = collection, key = key } })
  local row = rows and rows[1]
  if row == nil then return nil, "*" end
  local value = row.value
  if type(value) == "string" then value = nk.json_decode(value) end
  if type(value) ~= "table" or row.version == nil or row.version == "" then
    error("arena invalid storage row: " .. collection .. "/" .. key)
  end
  return value, row.version
end
local function write_row(uid, collection, key, value, version, readable)
  return { user_id = uid, collection = collection, key = key, value = value,
    version = version or "*", permission_read = readable and 1 or 0, permission_write = 0 }
end
local function conflict(err)
  return string.find(string.lower(tostring(err)), "version", 1, true) ~= nil
end
-- This hint carries no bets, balances or match credentials. A missed hint is
-- harmless: clients always recover the authoritative bracket through poll.
local function notify_bracket(T, recipients)
  local messages = {}
  for uid, part in pairs(T.parts) do
    if not part.bot and (recipients == true or recipients[uid]) then
      messages[#messages + 1] = { user_id = uid, subject = "arena_bracket_changed",
        content = { id = T.id, revision = T.revision }, code = 10032, persistent = false }
    end
  end
  if #messages > 0 then
    local ok, err = pcall(nk.notifications_send, messages)
    if not ok then nk.logger_warn("arena bracket notification: " .. tostring(err)) end
  end
end
local function transact(collection, key, create, mutate)
  for attempt = 1, RETRIES do
    local value, version = read_row(SYSTEM, collection, key)
    if value == nil then
      if create == nil then return nil, "missing" end
      value = create()
    end
    local writes = {}
    local previous_phase = value.phase
    local changed, result, recipients = mutate(value, writes)
    if not changed then return value, result end
    if collection == TOURNAMENTS then value.revision = (tonumber(value.revision) or 0) + 1 end
    table.insert(writes, 1, write_row(SYSTEM, collection, key, value, version))
    local ok, err = pcall(nk.storage_write, writes)
    if ok then
      if collection == TOURNAMENTS and (recipients or value.phase ~= previous_phase) then
        notify_bracket(value, value.phase ~= previous_phase or recipients)
      elseif collection == QUEUES then
        for _, write in ipairs(writes) do
          if write.collection == TOURNAMENTS then notify_bracket(write.value, true) end
        end
      end
      return value, result
    end
    if not conflict(err) or attempt == RETRIES then error(err) end
  end
  error("arena transaction retry limit")
end
local function load_tournament(tid)
  if tid == nil or tid == "" then return nil end
  return read_row(SYSTEM, TOURNAMENTS, tostring(tid))
end
local function summary_write(writes, uid, mutate)
  -- Coalesce all deltas for one user into one versioned object in the batch.
  for _, wo in ipairs(writes) do
    if wo.collection == CFG.STATS_COLLECTION and wo.key == CFG.STATS_KEY and wo.user_id == uid then
      mutate(wo.value)
      return
    end
  end
  local value, version = read_row(uid, CFG.STATS_COLLECTION, CFG.STATS_KEY)
  value = value or {}
  mutate(value)
  value.updated_at = os.time()
  writes[#writes + 1] = write_row(uid, CFG.STATS_COLLECTION, CFG.STATS_KEY, value, version, true)
end
local function achievement(writes, uid, key, delta)
  summary_write(writes, uid, function(value)
    value.achievement_stats = type(value.achievement_stats) == "table" and value.achievement_stats or {}
    value.achievement_stats[key] = (tonumber(value.achievement_stats[key]) or 0) + delta
  end)
end
local function uid_is_bot(T, uid)
  return T.parts[uid] == nil or T.parts[uid].bot == true
end
local function active_humans(T)
  local n = 0
  T.eliminated = type(T.eliminated) == "table" and T.eliminated or {}
  for uid, meta in pairs(T.parts or {}) do
    if not meta.bot and T.eliminated[uid] ~= true then n = n + 1 end
  end
  return n
end
local function abort_if_empty(T)
  if T.phase ~= "done" and active_humans(T) == 0 then
    T.phase, T.done_at, T.aborted = "done", os.time(), true
    return true
  end
  return false
end
local function build_progress_write(uid, progress, version)
  if type(deps.build_pve_progress_write) ~= "function" then error("arena progress write builder missing") end
  return deps.build_pve_progress_write(uid, progress, version)
end
local function build_sheet_write(uid, sheet)
  if type(deps.build_character_sheet_write) ~= "function" then error("arena sheet write builder missing") end
  return deps.build_character_sheet_write(uid, sheet)
end
local function paid_cost(source, kind, bet)
  local cost = source and source.entry_cost
  if type(cost) == "table" then
    assert(type(cost.amount) == "number" and cost.amount > 0 and cost.amount == math.floor(cost.amount), "arena_invalid_entry_cost")
    if kind == ARENA_KIND_SMITH then assert(cost.def_id == arena_bet_to_ingot_def(bet), "arena_invalid_entry_item")
    else assert(cost.resource == (kind == ARENA_KIND_ORE and "ore" or "gold"), "arena_invalid_entry_resource") end
    return cost
  end
  if kind == ARENA_KIND_SMITH then return {version=1,amount=LEGACY_SMITH_ENTRY,def_id=arena_bet_to_ingot_def(bet)} end
  return {version=1,amount=Settings.arena_profile(nil, kind, normalize_resource_bet_tier(kind, bet)).entry,resource=kind}
end
local function grant_smith(T, uid, champion, writes)
  if T.kind ~= ARENA_KIND_SMITH or uid_is_bot(T, uid) then return end
  local cost = paid_cost(T.parts[uid], T.kind, T.bet_tier)
  if cost.version ~= Smith.VERSION then return end
  local rules = T.rules or Settings.arena_profile(nil, T.kind, T.bet_tier)
  assert(cost.amount == rules.entry, "arena_invalid_reward_entry")
  T.craft_receipts = type(T.craft_receipts) == "table" and T.craft_receipts or {}
  if T.craft_receipts[uid] then return end
  assert(type(deps.get_item_defs) == "function", "arena_item_catalog_missing")
  local sheet = read_character_sheet(uid)
  local progress, progress_version = read_pve_progress(uid)
  local receipt = Smith.grant(sheet, deps.get_item_defs(), T.bet_tier, champion, progress,
    champion and T.parts[uid].mead == true, rules,T.parts[uid].mead_bonus_percent)
  receipt.user_id = uid
  T.craft_receipts[uid] = receipt
  writes[#writes + 1] = build_sheet_write(uid, sheet)
  return sheet, progress, progress_version
end
local function sync_inventory_progress(uid, sheet, writes, progress, version)
  if not progress then progress, version = read_pve_progress(uid) end
  Inventory.sync_resource_counters(sheet, progress, deps.get_item_defs())
  writes[#writes + 1] = build_progress_write(uid, progress, version)
end
local function all_done(T, rk)
  local list = T[rk]
  if type(list) ~= "table" or #list == 0 then return false end
  for _, pr in ipairs(list) do if pr.status ~= "done" then return false end end
  return true
end
local function resolve_bets(T, rk, writes)
  arena_ensure_side_bet_tables(T)
  T.bets_resolved = type(T.bets_resolved) == "table" and T.bets_resolved or {}
  if T.bets_resolved[rk] then return end
  for uid, bag in pairs(T.side_bets) do
    local picks = type(bag) == "table" and bag[rk] or nil
    if type(picks) == "table" and not uid_is_bot(T, uid) then
      for slot, picked in pairs(picks) do
        local pr = T[rk][tonumber(slot)]
        if pr and picked ~= "" and pr.winner_uid ~= nil and pr.winner_uid ~= "" then
          local won = pr.winner_uid == picked
          T.bet_score[uid] = (tonumber(T.bet_score[uid]) or 0) + (won and 1 or -1)
          local counters = won and T.bet_wins or T.bet_losses
          counters[uid] = (tonumber(counters[uid]) or 0) + 1
          achievement(writes, uid, won and "slaughter.arena_bets_won" or "slaughter.arena_bets_lost", 1)
        end
      end
    end
  end
  T.bets_resolved[rk] = true
end
local function advance(T, rk, writes)
  if T.phase == "done" or not all_done(T, rk) then return end
  -- A losing last human still gets achievement progress for their completed
  -- forecasts. Commit that settlement with the terminal tournament state.
  if rk == "qf" or rk == "sf" then resolve_bets(T, rk, writes) end
  if abort_if_empty(T) then return end
  if rk == "qf" or rk == "sf" then
    local slots = {}
    for _, pr in ipairs(T[rk]) do
      local uid, meta = pr.winner_uid, T.parts[pr.winner_uid]
      if not meta then error("arena winner missing from parts") end
      slots[#slots + 1] = { uid = uid, display = meta.display, bot = meta.bot == true, avatar_id = meta.avatar_id }
    end
    if #slots ~= (rk == "qf" and 4 or 2) then error("arena invalid bracket size") end
    arena_shuffle_inplace(slots)
    local next_round = rk == "qf" and "sf" or "final"
    T[next_round] = arena_build_round_from_slots(slots)
    -- The client renders the complete bracket. Keep the actual completed rows,
    -- including both display names, final HP/maxima and winner identities.
    -- Old rounds are immutable: pair_for_state only accepts T.phase == rk.
    T.phase, T.next_round = "countdown", next_round
    T.countdown_until, T.next_slots = os.time() + (T.rules and T.rules.countdown or 20), nil
    return
  end
  if rk ~= "final" then return end
  local winner = T.final[1].winner_uid
  if winner and winner ~= "" and not uid_is_bot(T, winner) and not T.parts[winner].debit_at_start
      and not (T.eliminated and T.eliminated[winner]) then
    local reward_sheet, reward_progress, reward_version = grant_smith(T, winner, true, writes)
    local delta_pct = arena_bet_prize_rules(T, winner)
    local g, o, mead = champion_currency(T, winner, delta_pct)
    local craft = T.craft_receipts and T.craft_receipts[winner]
    if mead and craft then
      mead.ingotsBefore, mead.ingotsBonus = craft.ingots_before_mead, craft.mead_bonus_ingots
    end
    local progress, version = reward_progress, reward_version
    if not progress then progress, version = read_pve_progress(winner) end
    progress.gold = math.max(0, (tonumber(progress.gold) or 0) + g)
    progress.ore = math.max(0, (tonumber(progress.ore) or 0) + o)
    ResourceMedals.earned(progress, g, o)
    if g > 0 then achievement(writes, winner, "res.tournament_gold_earned", g) end
    if o > 0 then achievement(writes, winner, "res.tournament_ore_earned", o) end
    if reward_sheet then Inventory.sync_resource_counters(reward_sheet, progress, deps.get_item_defs()) end
    writes[#writes + 1] = build_progress_write(winner, progress, version)
    if arena_finalist_bets_all(T, winner, true) then
      achievement(writes, winner, "dnn.arena_perfect_bets_win", 1)
    end
    T.reward_receipt = { user_id = winner, gold = g, ore = o, mead = mead, granted_at = os.time() }
  end
  -- Keep a terminal receipt: no stale runtime snapshot may resurrect a final or
  -- reissue its prize. The receipt and progress update share the same commit.
  T.phase, T.done_at, T.next_round = "done", os.time(), nil
end
local function pair_for_state(T, state)
  local am = state and state.arena_mirror
  if not am or T.phase == "done" then return nil end
  local rk, idx = tostring(am.round or "qf"), tonumber(am.slot_index) or 1
  if T.phase ~= rk then return nil end
  local pr = type(T[rk]) == "table" and T[rk][idx] or nil
  if not pr or (pr.status ~= "fighting" and pr.status ~= "spawning") then return nil end
  if pr.spawn_token ~= am.spawn_token then return nil end
  if pr.match_id and pr.match_id ~= "" and state.match_id and state.match_id ~= ""
    and pr.match_id ~= state.match_id then return nil end
  return pr, rk
end
local function mirror_commit(state)
  local am = state and state.arena_mirror
  if not am or not state.stats then return end
  -- The room owns these two HP values. Only cache a sample after the CAS
  -- succeeds (or finds identical stored HP); settlement writes final HP itself.
  local previous = state.arena_published_hp
  if previous then
    local a, b = state.stats[previous.uid_a], state.stats[previous.uid_b]
    if a and b and a.hp == previous.hp_a and b.hp == previous.hp_b
      and a.max_hp == previous.max_a and b.max_hp == previous.max_b then return end
  end
  local _, sample = transact(TOURNAMENTS, tostring(am.tournament_id or ""), nil, function(T)
    local pr = pair_for_state(T, state)
    if not pr then return false end
    -- Only on_match_created can bind the pair and commit both entry fees.
    if pr.status ~= "fighting" then return false end
    local a, b = state.stats[pr.uid_a], state.stats[pr.uid_b]
    if not a or not b then return false end
    local hp_a, hp_b = math.max(0, tonumber(a.hp) or 0), math.max(0, tonumber(b.hp) or 0)
    local max_a, max_b = math.max(0, tonumber(a.max_hp) or 0), math.max(0, tonumber(b.max_hp) or 0)
    local known_a, known_b = tonumber(a.hp) ~= nil and max_a > 0, tonumber(b.hp) ~= nil and max_b > 0
    local changed = pr.hp_a ~= hp_a or pr.hp_b ~= hp_b or pr.hp_max_a ~= max_a or pr.hp_max_b ~= max_b
      or pr.hp_known_a ~= known_a or pr.hp_known_b ~= known_b
    pr.hp_a, pr.hp_b, pr.hp_max_a, pr.hp_max_b = hp_a, hp_b, max_a, max_b
    pr.hp_known_a, pr.hp_known_b = known_a, known_b
    return changed, {uid_a=pr.uid_a,uid_b=pr.uid_b,hp_a=a.hp,hp_b=b.hp,max_a=a.max_hp,max_b=b.max_hp}
  end)
  if type(sample) == "table" then state.arena_published_hp = sample end
end
-- Stages an entry debit in the caller's CAS transaction. A failed bind
-- discards the entire batch, including the other player's staged debit.
local function stage_entry_cost(uid, cost, writes)
  if cost.def_id then
    local sheet=read_character_sheet(uid)
    ensure_sheet_inventory_counts(sheet)
    if not inventory_remove_def_total(sheet,cost.def_id,cost.amount) then return false end
    if writes then
      writes[#writes+1]=build_sheet_write(uid,sheet)
      sync_inventory_progress(uid,sheet,writes)
    end
  else
    local progress,version=read_pve_progress(uid)
    if (tonumber(progress[cost.resource]) or 0)<cost.amount then return false end
    if writes then
      progress[cost.resource]=progress[cost.resource]-cost.amount
      writes[#writes+1]=build_progress_write(uid,progress,version)
      achievement(writes,uid,"res."..cost.resource.."_spent",cost.amount)
      achievement(writes,uid,"res.tournament_"..cost.resource.."_spent",cost.amount)
    end
  end
  return true
end
local function on_match_created(state)
  local am = state and state.arena_mirror
  if not am then return end
  if not state.match_id or state.match_id == "" then error("arena match id missing at creation") end
  local _, bound = transact(TOURNAMENTS, tostring(am.tournament_id or ""), nil, function(T,writes)
    local pr = pair_for_state(T, state)
    if not pr or not am.spawn_token then return false, false end
    if pr.status == "fighting" then return false, pr.match_id == state.match_id end
    for _,uid in ipairs({pr.uid_a,pr.uid_b}) do
      if T.parts[uid].debit_at_start then
        if not stage_entry_cost(uid,paid_cost(T.parts[uid],T.kind,T.bet_tier),writes) then
          return false,"arena_entry_funds_changed"
        end
        T.parts[uid].debit_at_start=nil
      end
    end
    for _,side in ipairs({"a","b"}) do
      local actor=state.stats and state.stats[pr["uid_"..side]]
      if actor and actor.hp and actor.max_hp and actor.max_hp>0 then
        pr["hp_"..side],pr["hp_max_"..side],pr["hp_known_"..side]=actor.hp,actor.max_hp,true
      end
    end
    pr.status, pr.match_id, pr.replay_wait = "fighting", state.match_id, nil
    return true, true, {[pr.uid_a]=true, [pr.uid_b]=true}
  end)
  if bound ~= true then error(bound or "arena spawn claim expired or superseded") end
end
local function clean_registry(T, writes)
  local registry, version = read_row(SYSTEM, QUEUES, "state")
  if not registry or type(registry.users) ~= "table" then return end
  local changed = false
  for uid in pairs(T.parts or {}) do
    local ref = registry.users[uid]
    if ref and ref.tid == T.id and (T.phase == "done" or T.eliminated[uid]) then
      registry.users[uid], changed = nil, true
    end
  end
  if changed then writes[#writes + 1] = write_row(SYSTEM, QUEUES, "state", registry, version) end
end
local function finish_pair(T, writes, pr, rk, state, winner_uid, without_room)
  local loser = winner_uid == pr.uid_a and pr.uid_b or pr.uid_a
  pr.status, pr.winner_uid, pr.match_id, pr.replay_wait = "done", winner_uid, "", nil
  pr.finished_at,pr.finish_reason=os.time(),state.end_reason or "combat"
  for _, side in ipairs({ "a", "b" }) do
    local uid = pr["uid_" .. side]
    local st = type(state.stats) == "table" and state.stats[uid] or nil
    if st then
      pr["hp_" .. side] = math.max(0, tonumber(st.hp) or 0)
      pr["hp_max_" .. side] = math.max(0, tonumber(st.max_hp) or 0)
      pr["hp_known_" .. side] = tonumber(st.hp) ~= nil and pr["hp_max_" .. side] > 0
    end
  end
  T.eliminated = type(T.eliminated) == "table" and T.eliminated or {}
  if not uid_is_bot(T, loser) then T.eliminated[loser] = true end
  -- Two absent humans may supply a bracket placeholder winner, but neither
  -- is eligible for a champion payout or to keep an abandoned event alive.
  local no_shows = state.arena_no_show_users or {}
  for uid in pairs(no_shows) do
    if uid==pr.uid_a or uid==pr.uid_b then T.eliminated[uid]=true end
  end
  -- New rooms settle the title with the bracket CAS. Older room receipts
  -- already own their title in the match effects journal.
  local bracket_title = without_room or (state.arena_mirror and state.arena_mirror.title_counter_from_bracket)
  if bracket_title and rk == "final" and not uid_is_bot(T, winner_uid) and not T.eliminated[winner_uid] then
    local kind = string.lower(tostring(T.kind or "smith"))
    achievement(writes, winner_uid, "slaughter.tournament_" .. kind .. "_final", 1)
  end
  -- This belongs to the final result even when the last human loses to a bot.
  if rk == "final" and not uid_is_bot(T, loser) and not no_shows[loser] and arena_finalist_bets_all(T, loser, false) then
    achievement(writes, loser, "dnn.arena_all_bets_lost_final_loss", 1)
  end
  if not T.parts[loser].debit_at_start then
    local consolation_sheet, consolation_progress, consolation_version = grant_smith(T, loser, false, writes)
    if consolation_sheet then sync_inventory_progress(loser, consolation_sheet, writes, consolation_progress, consolation_version) end
  end
  advance(T, rk, writes)
  clean_registry(T, writes)
  return true, nil, true
end
local function on_match_finished(state, winner_uid)
  local am = state and state.arena_mirror
  if not am then return end
  return transact(TOURNAMENTS, tostring(am.tournament_id or ""), nil, function(T, writes)
    local pr, rk = pair_for_state(T, state)
    if not pr or (winner_uid ~= pr.uid_a and winner_uid ~= pr.uid_b) then return false end
    return finish_pair(T, writes, pr, rk, state, winner_uid)
  end)
end

-- A bracket can outlive its Nakama match. Only a participant visiting this very
-- pair can arm a replay. Cold account discovery, another pair and old callbacks
-- cannot start an admission timer. All decisions are retried on the bracket CAS.
local function prepare_replay(T, writes, pr, rk, visitor)
  local side = pr.uid_a == visitor and "a" or pr.uid_b == visitor and "b" or nil
  if not side or T.eliminated[visitor] or uid_is_bot(T, visitor) then return false, false end
  local now, wait = os.time(), pr.replay_wait
  if pr.status == "fighting" then
    local ok, live, err = pcall(nk.match_get, pr.match_id)
    if not ok or err ~= nil then return false, false end
    if live ~= nil then
      pr.replay_wait = nil
      return wait ~= nil, false
    end
  end
  local changed = false
  if not wait or (pr.status == "fighting" and wait.old_id ~= pr.match_id) then
    wait = { old_id = pr.match_id, since = now }
    pr.replay_wait, changed = wait, true
  end
  -- Updating each visitor at half the lease avoids writing every polling tick.
  if not wait[side] or now - wait[side] >= REPLAY_VISIT_SECONDS / 2 then
    wait[side], changed = now, true
  end
  if now < wait.since + ABSENCE_CONFIRM_SECONDS or
     (pr.status == "fighting" and now < (tonumber(pr.spawn_started_at) or 0) + SPAWN_LEASE_SECONDS) then
    return changed, false
  end
  -- The terminal mailbox is server owned and keyed by the original match ID.
  -- A confirmed winner settles the same atomic bracket/award transaction as combat.
  local receipt
  for _, seat in ipairs({"a", "b"}) do
    local uid = pr["uid_" .. seat]
    if not uid_is_bot(T, uid) then
      local saved = Lifecycle.lookup(uid, wait.old_id, true)
      if saved then
        if receipt and (receipt.winner_user_id ~= saved.winner_user_id or receipt.match_cancelled ~= saved.match_cancelled) then
          error("arena conflicting terminal receipts for " .. wait.old_id)
        end
        receipt = saved
      end
    end
  end
  if receipt and not receipt.match_cancelled then
    local winner = receipt.winner_user_id
    if winner ~= pr.uid_a and winner ~= pr.uid_b then error("arena missing terminal winner for " .. wait.old_id) end
    return finish_pair(T, writes, pr, rk, {end_reason=receipt.end_reason, arena_mirror=receipt.arena_settlement,
      arena_no_show_users=receipt.arena_settlement and receipt.arena_settlement.no_show_users}, winner), false
  end
  for _, seat in ipairs({"a", "b"}) do
    if not uid_is_bot(T, pr["uid_" .. seat]) and now - (wait[seat] or -math.huge) > REPLAY_VISIT_SECONDS then
      return changed, false
    end
  end
  return true, true
end

local function spawn_pair(tid, rk, index, visitor)
  local token = nk.uuid_v4()
  local claimed, won_claim = transact(TOURNAMENTS, tid, nil, function(T, writes)
    local pr = T.phase == rk and T[rk] and T[rk][index]
    if not pr or (pr.status ~= "pending" and pr.status ~= "fighting") then return false end
    if pr.status == "fighting" or pr.replay_wait then
      local changed, ready = prepare_replay(T, writes, pr, rk, visitor)
      if not ready then return changed end
    end
    if T.eliminated and (T.eliminated[pr.uid_a] or T.eliminated[pr.uid_b]) then
      local winner=T.eliminated[pr.uid_a] and pr.uid_b or pr.uid_a
      return finish_pair(T,writes,pr,rk,{end_reason="withdrawal",arena_no_show_users=T.eliminated},winner,true)
    end
    if pr.bot_a and pr.bot_b then
      pr.winner_uid = math.random() < 0.5 and pr.uid_a or pr.uid_b
      pr.status = "done"
      advance(T, rk, writes)
      return true
    end
    if deps.capacity and not deps.capacity.before(pr.bot_a and pr.uid_b or pr.uid_a,"arena") then return false end
    pr.status, pr.spawn_token, pr.spawn_started_at, pr.match_id = "spawning", token, os.time(), ""
    pr.hp_known_a, pr.hp_known_b = false, false
    return true, true
  end)
  if not claimed or won_claim ~= true then return claimed end
  local pr = claimed[rk][index]
  local params = { arena_mirror = { tournament_id = tid, round = rk, slot_index = index,
    bet_tier = claimed.bet_tier, kind = claimed.kind, spawn_token = token, title_counter_from_bracket = true,
    uid_a = pr.uid_a, uid_b = pr.uid_b, display_a = pr.display_a, display_b = pr.display_b } }
  params.pvp_aura_affix = arena_round_affix(claimed, rk)
  if pr.bot_a or pr.bot_b then
    local human = pr.bot_a and pr.uid_b or pr.uid_a
    local bot_display = pr.bot_a and pr.display_a or pr.display_b
    params.mode, params.owner_user_id = "pve", human
    params.bot_id, params.bot_user_id = "arena_bot", pr.bot_a and pr.uid_a or pr.uid_b
    params.bot_name = bot_display
    params.owner_level, params.owner_session_epoch = 1, guard_read_metadata_epoch(human)
    params.arena_pvp_style = true
    params.arena_human_like_bot = FakeOnline.is_online_pool_name(bot_display)
    params.arena_mirror.bot_hidden_rows = claimed.rules and claimed.rules.bot_rows[rk]
    params.pve_run = { floor = 1, difficulty = "easy", affix = "", stat_mul = 1,
      reward_mul = 0, arena_suppress_all = true }
  else
    params.mode, params.invited = "pvp", { { user_id = pr.uid_a }, { user_id = pr.uid_b } }
  end
  local ok, mid, reason = pcall(try_match_create, params)
  if not ok then mid = nil end
  return transact(TOURNAMENTS, tid, nil, function(T,writes)
    local current = T.phase == rk and T[rk] and T[rk][index]
    if not current or current.status ~= "spawning" or current.spawn_token ~= token then return false end
    if mid and mid ~= "" then
      current.status, current.match_id, current.replay_wait = "fighting", mid, nil
      return true, nil, {[current.uid_a]=true, [current.uid_b]=true}
    else
      -- A failed creation has no fight/result and can be retried by a later poll.
      current.status, current.spawn_token, current.spawn_started_at = "pending", nil, nil
      if reason~="capacity_queued" then
        -- A participant may spend the quote while waiting for a room. Treat
        -- a real shortfall as withdrawal. The opponent isn't billed for a bye.
        local withdrawn={}
        for _,uid in ipairs({current.uid_a,current.uid_b}) do
          if T.parts[uid].debit_at_start and not stage_entry_cost(uid,paid_cost(T.parts[uid],T.kind,T.bet_tier)) then withdrawn[uid]=true end
        end
        if next(withdrawn) then
          local winner=withdrawn[current.uid_a] and current.uid_b or current.uid_a
          return finish_pair(T,writes,current,rk,{end_reason="entry_unavailable",arena_no_show_users=withdrawn},winner,true)
        end
        nk.logger_error("arena match_create failed tid=" .. tid .. " slot=" .. index)
      end
    end
    return true
  end)
end
local function tick_tournament(tid, visitor)
  local T = transact(TOURNAMENTS, tid, nil, function(value, writes)
    if value.phase == "done" then return false end
    if active_humans(value) == 0 then
      -- Remaining bot pairs may not have started yet. Count only known winners;
      -- terminal abort cannot invent outcomes for unfinished predictions.
      if value.phase == "qf" or value.phase == "sf" then resolve_bets(value, value.phase, writes) end
      abort_if_empty(value)
      clean_registry(value, writes)
      return true
    end
    if value.phase ~= "countdown" then
      -- No registered match owns this expired claim. A delayed creator must
      -- pass on_match_created with its token and will be rejected after reset.
      local changed = false
      for _, pr in ipairs(value[value.phase] or {}) do
        if pr.status == "spawning" and (tonumber(pr.spawn_started_at) or 0) + SPAWN_LEASE_SECONDS <= os.time() then
          pr.status, pr.spawn_token, pr.spawn_started_at = "pending", nil, nil
          changed = true
        end
      end
      return changed
    end
    if (tonumber(value.countdown_until) or math.huge) > os.time() then return false end
    value.phase = value.next_round or "qf"
    value.next_round, value.next_slots = nil, nil
    return true
  end)
  if not T or T.phase == "done" then return T end
  local rk = T.phase
  if rk ~= "qf" and rk ~= "sf" and rk ~= "final" then return T end
  for i = 1, #(T[rk] or {}) do
    if T.phase ~= rk then break end
    local pr = T[rk][i]
    local needs_claim = pr.status == "pending"
    if pr.status == "fighting" and (pr.uid_a == visitor or pr.uid_b == visitor) then
      -- Ordinary healthy visits require only the initial bracket read. A
      -- suspected loss is checked again under CAS before recovery is armed.
      needs_claim = pr.replay_wait ~= nil
      if not needs_claim then
        local ok, live, err = pcall(nk.match_get, pr.match_id)
        needs_claim = ok and live == nil and err == nil
      end
    end
    if needs_claim then T = spawn_pair(tid, rk, i, visitor) or T end
  end
  return T
end

local function empty_registry() return { queues = {}, users = {} } end
local function read_registry()
  return read_row(SYSTEM, QUEUES, "state") or empty_registry()
end
local function queue_key(kind, bet, version)
  return kind .. ":" .. bet .. (kind == ARENA_KIND_SMITH and version ~= 1 and ":v2" or "")
end
local function get_queue(registry, kind, bet, version)
  registry.queues = type(registry.queues) == "table" and registry.queues or {}
  registry.users = type(registry.users) == "table" and registry.users or {}
  local key = queue_key(kind, bet, version)
  local queue = registry.queues[key] or { entries = {}, next_bot_at = 0, kind = kind, bet = bet }
  queue.rules_version = kind == ARENA_KIND_SMITH and (version or Smith.VERSION) or 1
  registry.queues[key] = queue
  return queue
end
local function queue_profile(q, values)
  if q.rules then return q.rules end
  -- A queue paid before live settings existed continues with its original terms.
  if #q.entries > 0 then values = nil end
  return Settings.arena_profile(values, q.kind, q.bet, q.rules_version == 1)
end
local function tidy_user(registry, uid)
  registry.users = type(registry.users) == "table" and registry.users or {}
  local ref = registry.users[uid]
  if ref and ref.tid then
    local T = load_tournament(ref.tid)
    if not T or T.phase == "done" or (T.eliminated and T.eliminated[uid]) then
      registry.users[uid] = nil
      return nil
    end
  end
  return registry.users[uid]
end
local function user_tournament(uid, registry)
  registry = registry or read_registry()
  local ref = registry.users and registry.users[uid]
  if ref and ref.tid then return ref.tid, ref.kind end
  -- Compatibility for tournaments created before shared queues were deployed.
  local legacy = read_row(uid, "arena_user_tid", "tid")
  if legacy and legacy.tid and legacy.tid ~= "" then return legacy.tid, normalize_kind(legacy.kind) end
  return nil
end
local function is_registered(uid)
  local registry = read_registry()
  local ref = tidy_user(registry, uid)
  if ref then return true end
  local tid = user_tournament(uid, registry)
  local T = tid and load_tournament(tid)
  return T and T.phase ~= "done" and not (T.eliminated and T.eliminated[uid]) or false
end
local function active_mead(uid)
  local tid = user_tournament(uid)
  local T = tid and load_tournament(tid)
  return T and T.phase ~= "done" and not (T.eliminated and T.eliminated[uid])
    and T.parts[uid] and T.parts[uid].mead == true
end
local function make_tournament(kind, bet, entries, cooldowns, rules)
  arena_dedupe_bot_displays(entries, cooldowns)
  arena_shuffle_inplace(entries)
  local now = os.time()
  local T = { id = nk.uuid_v4(), revision = 1, kind = kind, bet_tier = bet, bracket_size = #entries,
    phase = "countdown", countdown_until = now + rules.countdown, created_at = now, rules = rules,
    parts = {}, qf = {}, sf = {}, final = {}, eliminated = {}, side_bets = {},
    bet_score = {}, bet_wins = {}, bet_losses = {}, bet_counted = {}, bets_resolved = {} }
  local aura = deps.get_active_aura and deps.get_active_aura(now)
  T.bet_aura = arena_snapshot_bet_aura(aura, rules.forecast)
  T.round_affixes = arena_snapshot_round_affixes(aura)
  T.rules_version = 1
  local slots = {}
  for _, p in ipairs(entries) do
    local appearance = not p.bot and PublicAppearance.resolve(p.uid) or nil
    p.avatar_id = appearance and appearance.avatar_id or ""
    T.parts[p.uid] = { display = p.display, bot = p.bot == true, avatar_id = p.avatar_id,
      entry_cost = not p.bot and paid_cost(p, kind, bet) or nil,debit_at_start=p.debit_at_start }
    if not p.bot then T.rules_version = T.parts[p.uid].entry_cost.version end
    slots[#slots + 1] = p
  end
  T.qf = arena_build_round_from_slots(slots)
  return T
end
local function pop_full(registry, q, writes, joining_uid, joining_sheet)
  if #q.entries < ARENA_QUEUE_MAX then return end
  local rules = queue_profile(q)
  -- New participants pay when their own first real match binds. Remove
  -- unaffordable quotes before the bracket forms, without mutating a wallet.
  local invalid={}
  for i=1,ARENA_QUEUE_MAX do
    local entry=q.entries[i]
    if entry.debit_at_start and not stage_entry_cost(entry.uid,paid_cost(entry,q.kind,q.bet)) then invalid[entry.uid]=true end
  end
  if next(invalid) then
    for i=#q.entries,1,-1 do
      local uid=q.entries[i].uid
      if invalid[uid] then table.remove(q.entries,i);registry.users[uid]=nil end
    end
    return
  end
  local entries = {}
  for _ = 1, ARENA_QUEUE_MAX do entries[#entries + 1] = table.remove(q.entries, 1) end
  registry.bot_cooldowns = type(registry.bot_cooldowns) == "table" and registry.bot_cooldowns or {}
  for name, at in pairs(registry.bot_cooldowns) do
    if (tonumber(at) or 0) + 7200 < os.time() then registry.bot_cooldowns[name] = nil end
  end
  local T = make_tournament(q.kind, q.bet, entries, registry.bot_cooldowns, rules)
  writes[#writes + 1] = write_row(SYSTEM, TOURNAMENTS, T.id, T, "*")
  q.next_bot_at = 0
  if #q.entries == 0 then q.rules = nil end
  for _, p in ipairs(entries) do
    if p.bot then
      if FakeOnline.is_online_pool_name(p.display) then registry.bot_cooldowns[p.display] = os.time() end
    else
      -- A paid queue is not a tournament. Claim the one-use mead together
      -- with the bracket and queue update in the same storage transaction.
      local sheet = (p.uid == joining_uid and joining_sheet) or read_character_sheet(p.uid)
      local has_mead,mead_bonus_percent=ConsumableEffects.claim_mead(sheet)
      if has_mead then
        T.parts[p.uid].mead = true
        T.parts[p.uid].mead_bonus_percent=mead_bonus_percent
      end
      -- Even an empty claim needs this version check so an activation racing
      -- bracket creation belongs to exactly one tournament.
      if not (p.uid == joining_uid and joining_sheet) then
        writes[#writes + 1] = build_sheet_write(p.uid, sheet)
      end
      registry.users[p.uid] = { tid = T.id, kind = q.kind }
      summary_write(writes, p.uid, function(value)
        value.summary = type(value.summary) == "table" and value.summary or {}
        local summary = value.summary
        summary.arena_tournaments = type(summary.arena_tournaments) == "table" and summary.arena_tournaments or {}
        local bag = summary.arena_tournaments[q.kind] or {}
        bag.played, bag.updated_at = (tonumber(bag.played) or 0) + 1, os.time()
        summary.arena_tournaments[q.kind] = bag
        local cost = T.parts[p.uid].entry_cost
        if cost.resource and not p.debit_at_start then
          value.achievement_stats = type(value.achievement_stats) == "table" and value.achievement_stats or {}
          ResourceMedals.add_counter(value.achievement_stats, "res." .. cost.resource .. "_spent", cost.amount)
          ResourceMedals.add_counter(value.achievement_stats, "res.tournament_" .. cost.resource .. "_spent", cost.amount)
        end
      end)
    end
  end
end
local function fill_bot(kind, bet, version, settings)
  return transact(QUEUES, "state", empty_registry, function(registry, writes)
    local q = get_queue(registry, kind, bet, version)
    if #q.entries == 0 then return false end
    local has_human = false
    for _, p in ipairs(q.entries) do if not p.bot then has_human = true end end
    if not has_human then q.entries, q.next_bot_at, q.rules = {}, 0, nil return true end
    if not Settings.value(settings, "bots.enabled") or not Settings.value(settings, "bots.arena." .. kind .. ".enabled") then
      local humans = {}
      for _, entry in ipairs(q.entries) do if not entry.bot then humans[#humans + 1] = entry end end
      local changed = #humans ~= #q.entries or (tonumber(q.next_bot_at) or 0) ~= 0
      q.entries, q.next_bot_at = humans, 0
      if #q.entries >= ARENA_QUEUE_MAX then pop_full(registry, q, writes) return true end
      return changed
    end
    if #q.entries >= ARENA_QUEUE_MAX then pop_full(registry, q, writes) return true end
    if (tonumber(q.next_bot_at) or 0) > os.time() then return false end
    local rules = queue_profile(q)
    if (tonumber(q.next_bot_at) or 0) <= 0 then
      q.next_bot_at = os.time() + math.random(rules.bot_fill_min, rules.bot_fill_max)
      return true
    end
    q.next_bot_at = os.time() + math.random(rules.bot_fill_min, rules.bot_fill_max)
    local used = arena_collect_used_displays(q.entries)
    q.entries[#q.entries + 1] = { uid = arena_make_bot_uid(), display = arena_pick_bot_display(used, settings),
      bot = true, bet_tier = bet }
    pop_full(registry, q, writes)
    return true
  end)
end
local function canonical_bet(kind, bet)
  bet = string.lower(tostring(bet or "green"))
  if kind ~= ARENA_KIND_SMITH then return normalize_resource_bet_tier(kind, bet) end
  if bet ~= "green" and bet ~= "blue" and bet ~= "purple" then return "green" end
  return bet
end
local function checked_rpc(name, handler)
  return function(ctx, payload)
    local ok, result = pcall(function()
      local uid = ctx and ctx.user_id or ""
      if uid == "" then return { ok = false, err = "unauthorized" } end
      local allowed, err = guard_assert_client_epoch_matches(uid, payload)
      if not allowed then return { ok = false, err = err } end
      local p = payload and payload ~= "" and nk.json_decode(payload) or {}
      if type(p) ~= "table" then return { ok = false, err = "bad_payload" } end
      return handler(uid, p)
    end)
    if not ok then
      nk.logger_error(name .. ": " .. tostring(result))
      result = { ok = false, err = "server_error" }
    end
    return nk.json_encode(result)
  end
end
local duel_arena_queue_join = checked_rpc("duel_arena_queue_join", function(uid, p)
  if not Guidance.status(uid).tournaments_unlocked then return {ok=false,err="tournaments_locked"} end
  local kind = normalize_kind(p.arena_kind)
  local bet = canonical_bet(kind, p.bet_tier)
  local account = nk.account_get_id(uid)
  local display = account and account.user and tostring(account.user.username or "Игрок") or "Игрок"
  local current = Settings.read()
  local capacity_reserved = false
  local registry, result = transact(QUEUES, "state", empty_registry, function(value, writes)
    local ref = tidy_user(value, uid)
    if ref then return false, { ok = false, err = ref.tid and "already_in_tournament" or "already_in_queue" } end
    local legacy_tid = user_tournament(uid)
    local legacy = legacy_tid and load_tournament(legacy_tid)
    if legacy and legacy.phase ~= "done" and not (legacy.eliminated and legacy.eliminated[uid]) then
      return false, { ok = false, err = "already_in_tournament" }
    end
    local q = get_queue(value, kind, bet)
    local rules = queue_profile(q, current)
    local displayed_terms = p.offer_terms
    if displayed_terms == nil or displayed_terms == "" then
      -- Older clients show fixed numbers and can't consent to a changed offer.
      displayed_terms = Settings.terms(Settings.arena_profile(nil, kind, bet))
    end
    if displayed_terms ~= Settings.terms(rules) then return false, {ok=false,err="arena_offer_changed"} end
    if not FriendsAdmission.prepare_arena_join(uid, writes) then return false, {ok=false,err="friendly_match_busy"} end
    if deps.capacity then
      if not deps.capacity.before(uid,"arena",p.capacity_request_id) then return false,deps.capacity.queued() end
      capacity_reserved = true
    end
    local cost, joining_sheet
    if kind == ARENA_KIND_SMITH then
      local sheet = read_character_sheet(uid)
      ensure_sheet_inventory_counts(sheet)
      local def = arena_bet_to_ingot_def(bet)
      cost = Smith.cost(bet)
      cost.amount = rules.entry
      if inventory_remove_def_total(sheet, def, cost.amount) ~= true then
        return false, { ok = false, err = "not_enough_ingots", ingot_def = def, required = cost.amount }
      end
      if not deps.capacity then
        joining_sheet = sheet
        sync_inventory_progress(uid, sheet, writes)
      end
    else
      local progress, version = read_pve_progress(uid)
      local resource = kind == ARENA_KIND_ORE and "ore" or "gold"
      cost = {version=1,amount=rules.entry,resource=resource}
      local have, need = tonumber(progress[resource]) or 0, rules.entry
      if have < need then return false, { ok = false, err = "not_enough_" .. resource, required = need, have = have } end
      if not deps.capacity then
        progress[resource] = have - need
        writes[#writes + 1] = build_progress_write(uid, progress, version)
      end
    end
    q.entries[#q.entries + 1] = { uid = uid, display = display, bot = false, bet_tier = bet, entry_cost = cost,debit_at_start=deps.capacity and true or nil }
    q.rules = rules
    value.users[uid] = { kind = kind, bet = bet, entry_cost = cost,debit_at_start=deps.capacity and true or nil }
    if (tonumber(q.next_bot_at) or 0) <= 0 then
      q.next_bot_at = os.time() + math.random(rules.bot_fill_min, rules.bot_fill_max)
    end
    pop_full(value, q, writes, uid, joining_sheet)
    if joining_sheet then writes[#writes + 1] = build_sheet_write(uid, joining_sheet) end
    return true, { ok = true, entry_cost = cost }
  end)
  if capacity_reserved then deps.capacity.cancel(uid,"arena",p.capacity_request_id) end
  if not result or result.ok ~= true then return result end
  local q = get_queue(registry, kind, bet)
  if deps.cancel_tournament_invites then deps.cancel_tournament_invites(uid) end
  return { ok = true, queue_count = #q.entries, queue_max = ARENA_QUEUE_MAX, bet_tier = bet,
    in_tournament = registry.users[uid] and registry.users[uid].tid ~= nil, arena_kind = kind,
    entry_cost = result.entry_cost }
end)
local duel_arena_queue_leave = checked_rpc("duel_arena_queue_leave", function(uid)
  local registry, result = transact(QUEUES, "state", empty_registry, function(value, writes)
    local ref = tidy_user(value, uid)
    if not ref then return false, { ok = false, err = "not_in_queue" } end
    if ref.tid then return false, { ok = false, err = "in_tournament" } end
    local cost = paid_cost(ref, ref.kind, ref.bet)
    local q = get_queue(value, ref.kind, ref.bet, cost.version)
    local found
    for i, entry in ipairs(q.entries) do if entry.uid == uid and not entry.bot then found = i break end end
    if not found then error("arena queue registry mismatch") end
    if ref.debit_at_start then
      -- No wallet or inventory change to undo before admission.
    elseif ref.kind == ARENA_KIND_SMITH then
      local sheet = read_character_sheet(uid)
      ensure_sheet_inventory_counts(sheet)
      assert(type(deps.get_item_defs) == "function", "arena_item_catalog_missing")
      Inventory.add_or_queue(sheet, cost.def_id, cost.amount, deps.get_item_defs())
      writes[#writes + 1] = build_sheet_write(uid, sheet)
      sync_inventory_progress(uid, sheet, writes)
    else
      local progress, version = read_pve_progress(uid)
      local resource = ref.kind == ARENA_KIND_ORE and "ore" or "gold"
      progress[resource] = math.max(0, (tonumber(progress[resource]) or 0) + cost.amount)
      writes[#writes + 1] = build_progress_write(uid, progress, version)
    end
    table.remove(q.entries, found)
    value.users[uid] = nil
    local human = false
    for _, entry in ipairs(q.entries) do if not entry.bot then human = true break end end
    if not human then q.entries, q.next_bot_at, q.rules = {}, 0, nil end
    return true, { ok = true, queue_count = #q.entries, queue_max = ARENA_QUEUE_MAX,
      bet_tier = ref.bet, arena_kind = ref.kind }
  end)
  return result
end)

local duel_arena_place_bet = checked_rpc("duel_arena_place_bet", function(uid, p)
  local tid = user_tournament(uid)
  if not tid then return { ok = false, err = "not_in_tournament" } end
  local _, result = transact(TOURNAMENTS, tid, nil, function(T, writes)
    if T.phase == "done" then return false, { ok = false, err = "no_tournament" } end
    if not T.parts[uid] or uid_is_bot(T, uid) then return false, { ok = false, err = "not_in_tournament" } end
    if T.eliminated[uid] then return false, { ok = false, err = "eliminated" } end
    local rk = arena_open_side_bet_round(T)
    if not rk or (tonumber(T.countdown_until) or 0) <= os.time() then
      return false, { ok = false, err = "bets_closed" }
    end
    local slot = tonumber(p.slot) or 0
    if slot ~= math.floor(slot) or slot < 1 or slot > #(T[rk] or {}) then return false, { ok = false, err = "bad_slot" } end
    local pr = T[rk][slot]
    if pr.uid_a == uid or pr.uid_b == uid then return false, { ok = false, err = "own_pair" } end
    arena_ensure_side_bet_tables(T)
    T.side_bets[uid] = T.side_bets[uid] or {}
    local bag = T.side_bets[uid]
    bag[rk] = bag[rk] or {}
    local picks, key = bag[rk], tostring(slot)
    local response = { ok = true, round = rk, slot = slot, bet_score = tonumber(T.bet_score[uid]) or 0 }
    local changed = false
    if p.clear == true then
      changed, picks[key], response.cleared = picks[key] ~= nil, nil, true
    else
      local side = string.lower(tostring(p.side or ""))
      if side ~= "a" and side ~= "b" then return false, { ok = false, err = "bad_side" } end
      local pick = pr["uid_" .. side]
      changed, picks[key] = picks[key] ~= pick, pick
      response.side, response.pick_uid = side, pick
      T.bet_counted = T.bet_counted or {}
      T.bet_counted[uid] = T.bet_counted[uid] or {}
      T.bet_counted[uid][rk] = T.bet_counted[uid][rk] or {}
      if not T.bet_counted[uid][rk][key] then
        T.bet_counted[uid][rk][key] = true
        achievement(writes, uid, "slaughter.arena_bets_placed", 1)
        changed = true
      end
    end
    response.my_bets = arena_pack_my_side_bets(T, uid, rk)
    return changed, response
  end)
  return type(result) == "table" and result or { ok = false, err = "no_tournament" }
end)
local function tournament_json(uid, T)
  if not T or T.phase == "done" then return { active = false, id = "" } end
  if T.eliminated[uid] then return { active = true, id = T.id, eliminated = true, phase = T.phase, bet_tier = T.bet_tier } end
  local join_mid, join_bot = "", false
  local avatars = {}
  local function avatar_for(player)
    local meta = T.parts and T.parts[player]
    if not meta or meta.bot then return "" end
    if meta.avatar_id ~= nil then return meta.avatar_id end
    -- Active brackets created before avatar snapshots still display actual identities.
    if avatars[player] == nil then avatars[player] = PublicAppearance.resolve(player).avatar_id or "" end
    return avatars[player]
  end
  local function pack(rk)
    local out = {}
    for i, pr in ipairs(T[rk] or {}) do
      if pr.status == "fighting" and not pr.replay_wait and (pr.uid_a == uid or pr.uid_b == uid) then
        join_mid = pr.match_id or ""
        join_bot = uid_is_bot(T, pr.uid_a == uid and pr.uid_b or pr.uid_a)
      end
      out[#out + 1] = { slot = i, match_id = not pr.replay_wait and pr.match_id or "", uid_a = pr.uid_a, uid_b = pr.uid_b,
        display_a = pr.display_a, display_b = pr.display_b, hp_a = pr.hp_a, hp_b = pr.hp_b,
        avatar_a = pr.avatar_a or avatar_for(pr.uid_a), avatar_b = pr.avatar_b or avatar_for(pr.uid_b),
        hp_max_a = pr.hp_max_a, hp_max_b = pr.hp_max_b, hp_known_a = pr.hp_known_a == true, hp_known_b = pr.hp_known_b == true,
        status = pr.replay_wait and "pending" or pr.status, winner_uid = pr.winner_uid }
    end
    return out
  end
  local qf, sf, final = pack("qf"), pack("sf"), pack("final")
  local delta_pct, win_pct, loss_pct = arena_bet_prize_rules(T, uid)
  local score, rk = tonumber(T.bet_score[uid]) or 0, arena_active_side_bet_round(T)
  local cost = paid_cost(T.parts[uid], T.kind, T.bet_tier)
  local craft = T.kind == ARENA_KIND_SMITH and cost.version == Smith.VERSION
    and (T.rules or Settings.arena_profile(nil, T.kind, T.bet_tier)) or nil
  local bg, bo = final_prize_for_kind_and_bet(T.kind, T.bet_tier, T.rules)
  local pg, po = arena_apply_bets_to_prize(T.kind, T.bet_tier, delta_pct, T.rules)
  local mead = T.parts[uid] and T.parts[uid].mead == true
  return { active = true, id = T.id, revision = T.revision or 0, eliminated = false, phase = T.phase, kind = T.kind, bet_tier = T.bet_tier,
    countdown_left = T.phase == "countdown" and math.max(0, (tonumber(T.countdown_until) or 0) - os.time()) or 0,
    next_round = T.next_round, join_match_id = join_mid, join_opponent_is_bot = join_bot,
    round_affix = arena_round_affix(T, T.phase == "countdown" and (T.next_round or "qf") or T.phase) or "",
    qf = qf, sf = sf, final_pairs = final, bets_open = arena_open_side_bet_round(T) ~= nil,
    betting_round = rk or "", my_bets = arena_pack_my_side_bets(T, uid, rk), bet_score = score,
    bet_wins = tonumber(T.bet_wins[uid]) or 0, bet_losses = tonumber(T.bet_losses[uid]) or 0,
    bet_prize_delta_pct = delta_pct, bet_win_pct = win_pct, bet_loss_pct = loss_pct,
    prize_base_gold = bg, prize_base_ore = bo, prize_preview_gold = pg, prize_preview_ore = po,
    rules_version = cost.version, entry_cost = cost,
    mead_active = mead,
    prize_ingots = craft and craft.champion or 0,
    consolation_ingots = craft and craft.consolation or 0,
    recipe_rarity = craft and T.bet_tier or "", recipe_fallback_ingots = craft and craft.fallback_ingots or 0 }
end
local duel_arena_queue_poll = checked_rpc("duel_arena_queue_poll", function(uid, p)
  local kind = normalize_kind(p.arena_kind)
  local requested = p.bet_tier ~= nil and tostring(p.bet_tier) ~= ""
  local bet = canonical_bet(kind, p.bet_tier)
  local registry = read_registry()
  local ref = registry.users and registry.users[uid]
  local queue_version = kind == ARENA_KIND_SMITH and Smith.VERSION or 1
  if ref and not ref.tid then kind, bet, requested = ref.kind, ref.bet, true end
  if ref and not ref.tid then queue_version = paid_cost(ref, kind, bet).version end
  local compact = p.bracket_updates == 1
  local settings
  if requested and (not compact or not (ref and ref.tid)) and #get_queue(registry, kind, bet, queue_version).entries > 0 then
    settings = Settings.read()
    registry = fill_bot(kind, bet, queue_version, settings)
  end
  local tid = user_tournament(uid, registry)
  local T = tid and tick_tournament(tid, uid) or nil
  if compact and T and T.phase ~= "done" and T.parts[uid] and not T.eliminated[uid] then
    local reply = {ok=true, bracket_only=true}
    if T.revision and p.known_id == T.id and tonumber(p.known_revision) == T.revision then
      reply.unchanged_id, reply.unchanged_revision = T.id, T.revision
      reply.countdown_left = T.phase == "countdown" and math.max(0, T.countdown_until - os.time()) or 0
    else
      reply.tournament = tournament_json(uid, T)
    end
    return reply
  end
  if tid and (not T or T.phase == "done" or (T.eliminated and T.eliminated[uid])) then
    registry = transact(QUEUES, "state", empty_registry, function(value)
      local old = value.users and value.users[uid]
      if old and old.tid == tid then value.users[uid] = nil return true end
      return false
    end)
  end
  ref = registry.users and registry.users[uid]
  local q = get_queue(registry, kind, bet, queue_version)
  local offers, current = {}, settings or Settings.read()
  for _, tier in ipairs(ARENA_TIERS[kind]) do
    local cfg = queue_profile(get_queue(registry, kind, tier, queue_version), current)
    local with_recipe = kind == ARENA_KIND_SMITH and queue_version ~= 1
    offers[#offers + 1] = {bet_tier=tier,entry_amount=cfg.entry,gold=cfg.gold,ore=cfg.ore,
      champion_ingots=cfg.champion or 0,consolation_ingots=cfg.consolation or 0,
      forecast_percent=cfg.forecast,offer_terms=Settings.terms(cfg),recipe_rarity=with_recipe and tier or "",
      recipe_fallback_ingots=cfg.fallback_ingots or 0}
  end
  return { ok = true, queue_count = requested and #q.entries or 0, queue_max = ARENA_QUEUE_MAX,
    in_queue = ref ~= nil and ref.tid == nil, queue_bet_tier = requested and bet or "",
    queue_kind = kind, rules_version = queue_version, offers = offers,
    smith_offers = kind == ARENA_KIND_SMITH and offers or {},
    queue_entry_cost = ref and not ref.tid and paid_cost(ref, kind, bet) or nil,
    tournament = tournament_json(uid, T) }
end)
local function final_prize_for_winner(tid, uid, kind, bet)
  local T = load_tournament(tid)
  if T and T.phase=="done" then
    local receipt=T.reward_receipt
    if type(receipt)=="table" and receipt.user_id==uid then return receipt.gold or 0,receipt.ore or 0 end
    return 0,0 -- An abandoned/no-show final has no champion payout to advertise.
  end
  local delta_pct = arena_bet_prize_rules(T, uid)
  if T then return champion_currency(T, uid, delta_pct) end
  return arena_apply_bets_to_prize(kind, bet, delta_pct)
end
  return { mirror_commit = mirror_commit, on_match_created = on_match_created, on_match_finished = on_match_finished,
    is_registered = is_registered,
    final_prize_for_kind_and_bet = final_prize_for_kind_and_bet, final_prize_for_winner = final_prize_for_winner,
    active_mead = active_mead,
    duel_arena_queue_join = duel_arena_queue_join, duel_arena_queue_leave = duel_arena_queue_leave,
    duel_arena_queue_poll = duel_arena_queue_poll, duel_arena_place_bet = duel_arena_place_bet }
end
