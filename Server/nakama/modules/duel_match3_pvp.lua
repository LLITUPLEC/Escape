-- PvP: уровни в BoardSync и награда за победу (вынесено из duel_match3.lua).
local resources_ok, ResourceMedals = pcall(require, "modules.duel_resource_medals")
if not resources_ok then ResourceMedals = require("duel_resource_medals") end

return function(deps)
  local nk = deps.nk
  local CFG = deps.CFG
  local clamp_int = deps.clamp_int
  local read_pve_progress = deps.read_pve_progress
  local current_level_from_xp = deps.current_level_from_xp
  local get_bot_profile = deps.get_bot_profile
  local normalize_mine_difficulty = deps.normalize_mine_difficulty
  local ContestGoals = deps.ContestGoals
  local add_blueprint = deps.add_blueprint
  local empty_key_items = deps.empty_key_items
  local get_race_entry = deps.get_race_entry

  local P = {}

  function P.is_human_duelist_uid(state, uid)
    if uid == nil or uid == "" then return false end
    if state ~= nil and uid == state.bot_user_id then return false end
    return string.sub(tostring(uid), 1, 7) ~= "zz-bot-"
  end

  local function resolve_duelist_level(state, uid)
    if not P.is_human_duelist_uid(state, uid) then
      if state.mode == "pve" then
        local diff = normalize_mine_difficulty((state.pve_run or {}).difficulty)
        local bot = get_bot_profile(state.bot_id, diff)
        return math.max(1, tonumber(bot and (bot.floor or bot.difficulty)) or 1)
      end
      return 1
    end
    local progress = read_pve_progress(uid)
    return clamp_int(progress.level or 1, 1, CFG.PVE_MAX_LEVEL)
  end

  function P.cache_player_levels(state)
    if state.player_levels == nil then state.player_levels = {} end
    for _, uid in ipairs(state.players_sorted or {}) do
      if state.player_levels[uid] == nil then
        state.player_levels[uid] = resolve_duelist_level(state, uid)
      end
    end
  end

  local function apply_flat_rewards_to_progress(progress, flat)
    flat = flat or {}
    progress.xp = math.max(0, tonumber(progress.xp) or 0) + math.max(0, tonumber(flat.xp) or 0)
    progress.gold = math.max(0, tonumber(progress.gold) or 0) + math.max(0, tonumber(flat.gold) or 0)
    progress.ore = math.max(0, tonumber(progress.ore) or 0) + math.max(0, tonumber(flat.ore) or 0)
    progress.matter = math.max(0, tonumber(progress.matter) or 0) + math.max(0, tonumber(flat.matter) or 0)
    progress.ingots = math.max(0, tonumber(progress.ingots) or 0) + math.max(0, tonumber(flat.ingots) or 0)
    progress.tesseracts = math.max(0, tonumber(progress.tesseracts) or 0) + math.max(0, tonumber(flat.tesseract) or 0)
    local key_id = tostring(flat.key_id or "")
    local key_amount = math.max(0, math.floor(tonumber(flat.key_amount) or 0))
    if key_id ~= "" and key_amount > 0 and type(empty_key_items) == "function" then
      progress.key_items = progress.key_items or empty_key_items()
      progress.key_items[key_id] = (tonumber(progress.key_items[key_id]) or 0) + key_amount
    end
    local bp = tostring(flat.blueprint or "")
    if bp ~= "" and type(add_blueprint) == "function" then
      add_blueprint(progress, bp)
    end
    -- recipe_item_id: структура готова; выдача предмета — отдельным пайплайном инвентаря.
    progress.level = current_level_from_xp(progress.xp)
  end

  local function reward_amount(value)
    return type(value) == "number" and value >= 0 and value < math.huge and value == math.floor(value)
  end

  local function valid_pvp_plan(uid, id, plan)
    return type(plan) == "table" and plan.schema == 1 and type(plan.result_id) == "string"
      and id == plan.result_id .. ":pvp" and type(plan.match_id) == "string" and plan.match_id ~= ""
      and (plan.mode == "classic" or plan.mode == "pro") and type(plan.winner) == "string" and plan.winner ~= ""
      and type(plan.won) == "boolean" and plan.won == (uid == plan.winner)
      and reward_amount(plan.xp) and reward_amount(plan.gold) and (plan.won or plan.gold == 0)
  end

  function P.build_reward(uid, id, plan)
    assert(valid_pvp_plan(uid, id, plan), "invalid_pvp_reward_plan")
    local progress, version = read_pve_progress(uid)
    local previous_level = progress.level
    progress.xp = (tonumber(progress.xp) or 0) + plan.xp
    progress.gold = (tonumber(progress.gold) or 0) + plan.gold
    if plan.gold > 0 then ResourceMedals.earned(progress, plan.gold, 0, 0) end
    progress.level = current_level_from_xp(progress.xp)
    local writes = deps.build_pve_progress_writes(uid, progress, version, previous_level)
    return writes, { reward_xp = plan.xp, reward_gold = plan.gold,
      level = progress.level, xp = progress.xp, gold = progress.gold }
  end

  local function resolve_race_reward_opts(state)
    local lines = nil
    if state ~= nil and type(state.race_reward_lines) == "table" then
      lines = state.race_reward_lines
    elseif type(ContestGoals) == "table" and type(ContestGoals.race_rewards) == "function" then
      local ok, got = pcall(ContestGoals.race_rewards)
      if ok then lines = got end
    end
    local flat
    if type(ContestGoals) == "table" and type(ContestGoals.flatten_reward_lines) == "function" then
      flat = ContestGoals.flatten_reward_lines(lines)
    else
      flat = {
        xp = tonumber(CFG.RACE_WIN_XP) or 200,
        gold = 0,
        ore = 0,
        matter = tonumber(CFG.RACE_WIN_MATTER) or 4,
        ingots = 0,
        tesseract = 0,
        key_id = "",
        key_amount = 0,
        blueprint = "",
        recipe_item_id = "",
      }
    end
    return {
      xp = flat.xp,
      gold = flat.gold,
      ore = flat.ore,
      matter = flat.matter,
      ingots = flat.ingots,
      tesseract = flat.tesseract,
      key_id = flat.key_id,
      key_amount = flat.key_amount,
      blueprint = flat.blueprint,
      recipe_item_id = flat.recipe_item_id,
    }
  end

  local function fill_game_over_reward_fields(game_over_payload, reward)
    if type(game_over_payload) ~= "table" or type(reward) ~= "table" then return end
    game_over_payload.rewardXp = reward.reward_xp or 0
    game_over_payload.rewardGold = reward.reward_gold or 0
    game_over_payload.rewardOre = reward.reward_ore or 0
    game_over_payload.rewardMatter = reward.reward_matter or 0
    game_over_payload.rewardIngots = reward.reward_ingots or 0
    game_over_payload.rewardTesseract = reward.reward_tesseract or 0
    game_over_payload.rewardKeyId = reward.reward_key_id or ""
    game_over_payload.rewardKeyAmount = reward.reward_key_amount or 0
    game_over_payload.rewardBlueprint = reward.reward_blueprint or ""
    game_over_payload.rewardRecipeItemId = reward.reward_recipe_item_id or ""
    game_over_payload.newLevel = reward.level or 1
  end

  local function settle_pvp(state, winner, game_over_payload)
    local result_id, match_id, players = state.stats_result_id, state.match_id, state.players_sorted
    if not state.started or not state.ended or type(result_id) ~= "string" or result_id == ""
      or type(match_id) ~= "string" or match_id == "" or type(players) ~= "table" or #players ~= 2
      or players[1] == players[2] or (winner ~= players[1] and winner ~= players[2]) then
      return false, "invalid_pvp_result"
    end
    local journal, id = deps.journal, result_id .. ":pvp"
    local mode = state.pvp_pro and "pro" or "classic"
    local attempt = state._pvp_reward_attempt
    if not attempt then
      local specs = {}
      for _, uid in ipairs(players) do
        if not P.is_human_duelist_uid(state, uid) then return false, "invalid_pvp_participant" end
        local won = uid == winner
        local old = journal.read(uid, id)
        local plan = old and old.plan
        if old and (old.kind ~= "pvp" or not valid_pvp_plan(uid, id, plan) or plan.match_id ~= match_id
          or plan.mode ~= mode or plan.winner ~= winner) then return false, "pvp_result_conflict" end
        plan = plan or { schema = 1, result_id = result_id, match_id = match_id, mode = mode, winner = winner, won = won,
          xp = won and math.max(0, math.floor(tonumber(CFG.PVP_WIN_XP) or 50)) or 10,
          gold = won and math.max(0, math.floor(tonumber(CFG.PVP_WIN_GOLD) or 75)) or 0 }
        local tickets = state._journal_tickets and state._journal_tickets[uid]
        specs[#specs + 1] = { uid = uid, id = id, kind = "pvp", plan = plan, ticket = tickets and tickets[id] }
      end
      attempt = { id = id, winner = winner, specs = specs, receipts = {} }
      state._pvp_reward_attempt = attempt
    end
    if attempt.id ~= id or attempt.winner ~= winner then return false, "pvp_result_conflict" end
    if not attempt.prepared then
      local prepared, err = journal.prepare_many(attempt.specs)
      if not prepared then return false, err end
      attempt.prepared = true
    end
    for _, spec in ipairs(attempt.specs) do
      local uid = spec.uid
      if not attempt.receipts[uid] then
        local ok, err, receipt = journal.commit(uid, id, function(plan) return P.build_reward(uid, id, plan) end)
        if not ok then return false, err end
        attempt.receipts[uid] = receipt
      end
    end
    state.last_reward = attempt.receipts[winner]
    fill_game_over_reward_fields(game_over_payload, state.last_reward)
    return true
  end

  local function settle_race(state, winner, is_draw, game_over_payload)
    local against_bot = false
    for _, uid in ipairs(state.players_sorted or {}) do
      if string.sub(tostring(uid), 1, 7) == "zz-bot-" then against_bot = true end
    end
    local entry = type(get_race_entry) == "function" and get_race_entry() or nil
    if type(entry) ~= "table" then
      nk.logger_error("race settlement unavailable")
      return false
    end
    local spec = state._race_recovery_spec
    if not spec then
      local effects = deps.build_match_finish_effects and deps.build_match_finish_effects(state, winner, is_draw) or {}
      local achievements = deps.build_achievement_finish_effects and deps.build_achievement_finish_effects(state, winner) or {}
      for uid, deltas in pairs(achievements) do
        local plan = effects[uid] or {}
        plan.achievement_deltas = deltas
        effects[uid] = plan
      end
      spec = { win_rewards = resolve_race_reward_opts(state),
        draw_xp = math.max(0, math.floor(tonumber(CFG.RACE_DRAW_XP) or 200)), loss_xp = state.mode ~= "pve" and 10 or 0,
        mode = state.mode, against_bot = against_bot, finish_effects = effects }
    end
    local ok, err, rewards = entry.settle(state.players_sorted, state.stats_result_id, winner, is_draw, function(progress, uid, costs, frozen)
      local policy = frozen or spec
      local flat = { xp = 0, gold = 0, ore = 0, matter = 0, ingots = 0, tesseract = 0 }
      if is_draw then
        flat.xp = policy.draw_xp
      elseif uid == winner then
        flat = {}; for resource, amount in pairs(policy.win_rewards) do flat[resource] = amount end
      else
        -- Preserve the existing human PvP loss award. Race is outside PvE,
        -- so the PvE server aura must not multiply this fixed 10 XP.
        flat.xp = policy.loss_xp
      end
      if policy.against_bot then
        -- Bot fallback never pays a monetary victory prize. Preserve the existing
        -- XP policy while returning this human's actual, immutable paid stake.
        flat = { xp = flat.xp or 0, gold = 0, ore = 0, matter = 0, ingots = 0, tesseract = 0 }
      end
      if is_draw or policy.against_bot then
        for _, cost in ipairs(costs) do flat[cost.resource] = (flat[cost.resource] or 0) + cost.amount end
      else
        ResourceMedals.spent_costs(progress, costs)
        ResourceMedals.earned(progress, flat.gold, flat.ore, flat.matter)
      end
      apply_flat_rewards_to_progress(progress, flat)
      if flat.energy then progress.energy = (tonumber(progress.energy) or 0) + flat.energy end
      return {
        reward_xp = flat.xp or 0, reward_gold = flat.gold or 0, reward_ore = flat.ore or 0,
        reward_matter = flat.matter or 0, reward_ingots = flat.ingots or 0,
        reward_tesseract = flat.tesseract or 0, reward_energy = flat.energy or 0,
        reward_key_id = flat.key_id or "", reward_key_amount = flat.key_amount or 0,
        reward_blueprint = flat.blueprint or "", reward_recipe_item_id = flat.recipe_item_id or "",
        level = progress.level or 1, xp = progress.xp or 0, gold = progress.gold or 0,
      }
    end, spec)
    if not ok then
      nk.logger_error("race settlement rejected: " .. tostring(err))
      if type(game_over_payload) == "table" then game_over_payload.rewardError = err end
      return false
    end
    if deps.deliver_finish_effects then
      -- The frozen outbox already owns these counters even if delivery fails.
      -- Recovery will deliver it without rerunning the paid settlement.
      for uid in pairs(rewards) do
        local delivered, done = pcall(deps.deliver_finish_effects, uid, state.stats_result_id .. ":stats")
        if not delivered or done ~= true then
          nk.logger_warn("race effects pending: " .. tostring(uid) .. "/" .. state.stats_result_id)
        end
      end
      state._finalization_managed = rewards
    end
    state.race_rewards_by_user = rewards
    local reward = rewards[winner or ""]
    if is_draw or against_bot then
      for _, uid in ipairs(state.players_sorted or {}) do if rewards[uid] then reward = rewards[uid]; break end end
    end
    state.last_reward = reward
    if against_bot and type(game_over_payload) == "table" then game_over_payload.entryRefund = true end
    fill_game_over_reward_fields(game_over_payload, reward)
    return true
  end

  -- Internal recovery only. The caller reads this intent from a server-only
  -- receipt; no client-supplied winner/policy can reach this function.
  function P.resume_race_result(intent)
    if type(intent) ~= "table" or type(intent.spec) ~= "table" or type(intent.spec.win_rewards) ~= "table"
        or type(intent.players) ~= "table" or tostring(intent.run_id or "") == "" then return false end
    local state = { pvp_race = true, mode = intent.spec.mode, players_sorted = intent.players,
      stats_result_id = intent.run_id, _race_recovery_spec = intent.spec }
    return settle_race(state, intent.winner, intent.is_draw == true, {})
  end

  function P.apply_game_over_rewards(state, winner, game_over_payload)
    if state == nil or winner == nil or winner == "" then return true end
    if state.friendly_match == true then return true end
    if state.pvp_race == true then return settle_race(state, winner, false, game_over_payload) end
    if state.mode ~= "pvp" or state.arena_mirror ~= nil then return true end
    return settle_pvp(state, winner, game_over_payload)
  end

  --- Ничья в «Спуске»: обоим людям — возврат entry + RACE_DRAW_XP.
  function P.apply_race_draw_rewards(state, game_over_payload)
    if state == nil or state.pvp_race ~= true then
      return
    end
    if state.friendly_match == true then return true end
    return settle_race(state, "", true, game_over_payload)
  end

  return P
end
