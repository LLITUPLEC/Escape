--[[
  Серверная логика достижений (storage duel_match3_stats.summary, матч-хуки, RPC sync/claim).
  Вынесено в отдельный файл из-за лимита Lua на число локальных переменных в одном chunk (~200).
]]
local nk = require("nakama")

local function runtime_lua_require_nested(name_nested, name_root)
  local ok, mod = pcall(require, name_nested)
  if ok and mod ~= nil then return mod end
  return require(name_root)
end

local CFG = runtime_lua_require_nested("modules.duel_match3_config", "duel_match3_config")
local AchCat = runtime_lua_require_nested("modules.duel_match3_achievement_catalog", "duel_match3_achievement_catalog")
local ResourceMedals = runtime_lua_require_nested("modules.duel_resource_medals", "duel_resource_medals")

local M = {}

--- Заполняется из duel_match3.lua один раз перед регистрацией RPC (после определения read_pve_progress и т.д.).
local deps = {}

function M.configure(d)
  if type(d) ~= "table" then
    return
  end
  deps = d
end

local function decode_storage(row)
  local fn = deps.decode_storage_value
  if type(fn) == "function" then
    return fn(row)
  end
  return nil
end

local function ensure_sheet(uid)
  local fn = deps.ensure_character_sheet_initialized
  if type(fn) == "function" then fn(uid) end
end

local function read_pv(uid)
  return deps.read_pve_progress(uid)
end

local function guard_epoch(uid, payload)
  local fn = deps.guard_assert_client_epoch_matches
  if type(fn) == "function" then
    return fn(uid, payload)
  end
  return true, ""
end

local ACH_STAT_CROSS = "uses.cross"
local ACH_STAT_SQUARE = "uses.square"
local ACH_STAT_PETARD = "uses.petard"
local ACH_STAT_FURY = "uses.fury"
local ACH_STAT_SHIELD = "uses.shield"
local ACH_STAT_DNN = "dnn.double_line5_same_turn"
local ACH_STAT_WIN1 = "dnn.win_at_one_hp"
local ACH_STAT_BLACKSMITH = "slaughter.tournament_smith_final"
local ACH_STAT_ORE_TOURN = "slaughter.tournament_ore_final"
local ACH_STAT_GOLD_TOURN = "slaughter.tournament_gold_final"
local ACH_STAT_DUEL_TRI = "slaughter.duel_tri_win"
local ACH_STAT_CROSS_FINISH = "slaughter.duel_cross_finish"
local ACH_STAT_SQUARE_FINISH = "slaughter.duel_square_finish"
local ACH_STAT_PETARD_PVP_FINISH = "slaughter.finish_petard_pvp"
local ACH_STAT_FINAL_LOSS = "slaughter.tournament_final_loss"
local ACH_STAT_PVE_KILL_MINE_2 = "pve.kill.mine_2"
local ACH_STAT_LINE5 = "matches.line5"
local ACH_STAT_LINE6 = "matches.line6"
local ACH_STAT_THREE_STREAK = "dnn.three_five_plus_streak"
local ACH_STAT_BETS_PLACED = "slaughter.arena_bets_placed"
local ACH_STAT_BETS_WON = "slaughter.arena_bets_won"
local ACH_STAT_BETS_LOST = "slaughter.arena_bets_lost"
local ACH_STAT_PERFECT_BETS = "dnn.arena_perfect_bets_win"
local ACH_STAT_PETARD_50 = "dnn.petard_50_pvp"
local ACH_STAT_BLOCKED_DAMAGE = "slaughter.damage_blocked_arena"
local ACH_STAT_CRITICAL_HITS = "slaughter.critical_hits"

function M.is_human(uid)
  if uid == nil or uid == "" then return false end
  return string.sub(uid, 1, 7) ~= CFG.BOT_USER_ID_PREFIX
end

function M.ensure_counters(state)
  if state._ach_counters == nil then
    state._ach_counters = {}
  end
end

function M.inc_session(state, uid, key, delta)
  if delta == nil or delta == 0 or key == nil or key == "" then return end
  if state._sim_metrics ~= nil or not M.is_human(uid) then return end
  M.ensure_counters(state)
  if state._ach_counters[uid] == nil then
    state._ach_counters[uid] = {}
  end
  local prev = tonumber(state._ach_counters[uid][key]) or 0
  state._ach_counters[uid][key] = prev + delta
end

function M.note_combat_damage(state, attacker_id, target_id, action_type, damage, blocked_damage, crit)
  if state._sim_metrics ~= nil or state.global_boss ~= nil or state.pvp_race == true then return end
  if crit and damage > 0 then
    M.inc_session(state, attacker_id, ACH_STAT_CRITICAL_HITS, 1)
  end
  if state.pvp_pro == true or (state.mode ~= "pvp" and state.arena_mirror == nil) then return end

  if action_type == 4 and damage >= 50 then
    M.inc_session(state, attacker_id, ACH_STAT_PETARD_50, 1)
  end
  M.inc_session(state, target_id, ACH_STAT_BLOCKED_DAMAGE, blocked_damage)
end

function M.map_action_to_stat(action_type)
  local at = tonumber(action_type) or 0
  if at == 2 then return ACH_STAT_CROSS end
  if at == 3 then return ACH_STAT_SQUARE end
  if at == 4 then return ACH_STAT_PETARD end
  if at == 5 then return ACH_STAT_SHIELD end
  if at == 6 then return ACH_STAT_FURY end
  return nil
end

function M.snapshot_hp_was_exactly_one(state)
  if state == nil then return end
  if state._ach_hp_was_exactly_one == nil then
    state._ach_hp_was_exactly_one = {}
  end
  local ps = state.players_sorted
  if ps == nil then return end
  for _, uid in ipairs(ps) do
    if M.is_human(uid) and state.stats[uid] ~= nil then
      local hp = tonumber(state.stats[uid].hp)
      if hp == 1 then
        state._ach_hp_was_exactly_one[uid] = true
      end
    end
  end
end

local function claim_has(claimed_arr, tok)
  if claimed_arr == nil then return false end
  for _, c in ipairs(claimed_arr) do
    if c == tok then return true end
  end
  return false
end

local function claim_append(claimed_arr, tok)
  if claim_has(claimed_arr, tok) then return claimed_arr end
  local out = claimed_arr or {}
  out[#out + 1] = tok
  return out
end

function M.storage_read_match3_summary_val(user_id)
  for attempt=1,5 do
  local rows = nk.storage_read({
    {
      collection = CFG.STATS_COLLECTION,
      key = CFG.STATS_KEY,
      user_id = user_id,
    },
  })

  if rows == nil or #rows == 0 then
    return {}, nil
  end
  local row = rows[1]
  local val = decode_storage(row) or {}
  local recent=type(val.match_result_ids)=="table" and val.match_result_ids or {}
  if #recent>4 then
    local ids={};for i=math.max(1,#recent-3),#recent do ids[#ids+1]=recent[i] end
    val.match_result_ids=ids
    local ok,ack=pcall(nk.storage_write,{{collection=CFG.STATS_COLLECTION,key=CFG.STATS_KEY,user_id=user_id,
      value=val,version=row.version,permission_read=1,permission_write=0}})
    if ok and ack and ack[1] and ack[1].version then return val,ack[1].version end
    -- Includes acknowledgement loss: reread the committed normalization rather
    -- than returning a stale version that could overwrite another result.
  else
  return val, row.version
  end
  end
  error("stats_normalization_unavailable")
end

local function increment_stats_in_val(val, delta_map)
  if val == nil or delta_map == nil then return false end
  local ast = val.achievement_stats
  if type(ast) ~= "table" then
    ast = {}
    val.achievement_stats = ast
  end
  local changed = false
  for key, dv in pairs(delta_map) do
    local delta = tonumber(dv) or 0
    if delta ~= 0 and key ~= nil and key ~= "" then
      local prev = tonumber(ast[key]) or 0
      ast[key] = prev + delta
      changed = true
    end
  end
  return changed == true
end

function M.apply_boss_action_stats(summary, counters, damaging_crit)
  local changed = increment_stats_in_val(summary, counters)
  if damaging_crit then
    increment_stats_in_val(summary, { [ACH_STAT_CRITICAL_HITS] = 1 })
    changed = true
  end
  if not changed then return false end
  summary.updated_at = os.time()
  return true
end

local function persistent_merge_increment(user_id, delta_map)
  if user_id == nil or user_id == "" or not M.is_human(user_id) then
    return
  end
  if delta_map == nil then
    return
  end
  if next(delta_map) == nil then
    return
  end

  local max_retries = 5
  for attempt = 1, max_retries do
    local val, ver = M.storage_read_match3_summary_val(user_id)
    local incr_ok = increment_stats_in_val(val, delta_map)
    if not incr_ok then
      return true
    end

    val.updated_at = os.time()

    local write_ok, write_err = pcall(function()
      local wo = {
        collection = CFG.STATS_COLLECTION,
        key = CFG.STATS_KEY,
        user_id = user_id,
        value = val,
        permission_read = 1,
        permission_write = 0,
      }
      wo.version = (ver ~= nil and ver ~= "") and ver or "*"
      nk.storage_write({ wo })
    end)

    if write_ok then
      return true
    end

    local err_text = tostring(write_err)
    if string.find(err_text, "version", 1, true) == nil or attempt == max_retries then
      nk.logger_error("achievement_persistent_merge_increment: " .. tostring(write_err))
      return false
    end
  end
  return false
end

function M.merge_persistent_stats(user_id, delta_map)
  return persistent_merge_increment(user_id, delta_map)
end

local function chain_def_by_id(chain_id)
  return AchCat.chain_by_id(chain_id)
end

local function chain_cumulative_need(chain, step_ix)
  return AchCat.cumulative_need(chain, step_ix)
end

local function is_achievement_pvp_context(state)
  -- Турнир с ботом технически mode=pve; «Спуск» считается отдельным режимом.
  return state.pvp_race ~= true and (state.arena_mirror ~= nil or state.mode == "pvp")
end

-- Pure snapshot for the durable outcome intent. Capture BEFORE committing a
-- victory reward so a crash/achievement DB failure cannot lose these counters.
function M.build_match_finish_effects(state, winner, actor, opponent, action_type)
  local result = {}
  if state.friendly_match then return result end
  local am = state.arena_mirror
  local pvp = is_achievement_pvp_context(state)

  local function extra_for(uid)
    local e = {}
    if uid ~= winner or (state.arena_no_show_users and state.arena_no_show_users[uid]) then
      return e
    end

    -- «Бойня»: дуэль/турнир против людей и ботов арены; без solo PvE (шахта, mode == "pve").
    if am ~= nil then
      if tostring(am.round or "") == "final" and not am.title_counter_from_bracket then
        local ak = string.lower(tostring(am.kind or "smith"))
        if ak == "ore" then
          e[ACH_STAT_ORE_TOURN] = (e[ACH_STAT_ORE_TOURN] or 0) + 1
        elseif ak == "gold" then
          e[ACH_STAT_GOLD_TOURN] = (e[ACH_STAT_GOLD_TOURN] or 0) + 1
        elseif ak == "smith" then
          e[ACH_STAT_BLACKSMITH] = (e[ACH_STAT_BLACKSMITH] or 0) + 1
        end
      end
    end
    if pvp then
      e[ACH_STAT_DUEL_TRI] = (e[ACH_STAT_DUEL_TRI] or 0) + 1
    end

    -- Финиш способностью в PvP: 2=крест, 3=квадрат, 4=петарда (obs.firework_lover).
    local at_n = tonumber(action_type) or 0
    if pvp and actor ~= nil and opponent ~= nil and uid == actor
        and (at_n == 2 or at_n == 3 or at_n == 4) then
      local oh = tonumber(state.stats[opponent] and state.stats[opponent].hp) or 0
      if oh <= 0 then
        if at_n == 2 then
          e[ACH_STAT_CROSS_FINISH] = (e[ACH_STAT_CROSS_FINISH] or 0) + 1
        elseif at_n == 3 then
          e[ACH_STAT_SQUARE_FINISH] = (e[ACH_STAT_SQUARE_FINISH] or 0) + 1
        else
          e[ACH_STAT_PETARD_PVP_FINISH] = (e[ACH_STAT_PETARD_PVP_FINISH] or 0) + 1
        end
      end
    end

    if pvp and state._ach_hp_was_exactly_one ~= nil and state._ach_hp_was_exactly_one[uid] == true then
      e[ACH_STAT_WIN1] = (e[ACH_STAT_WIN1] or 0) + 1
    end
    return e
  end

  local function extra_for_loser(uid)
    local e = {}
    if winner == nil or winner == "" or uid == winner or state.started == false
        or (state.arena_no_show_users and state.arena_no_show_users[uid]) then
      return e
    end
    if am ~= nil and tostring(am.round or "") == "final" then
      e[ACH_STAT_FINAL_LOSS] = (e[ACH_STAT_FINAL_LOSS] or 0) + 1
    end
    return e
  end

  local plist = {}
  local seen = {}
  if state.players_sorted ~= nil then
    for _, u in ipairs(state.players_sorted) do
      if u ~= nil and u ~= "" and not seen[u] then
        seen[u] = true
        plist[#plist + 1] = u
      end
    end
  else
    plist[#plist + 1] = winner
    if opponent and opponent ~= "" and opponent ~= winner then
      plist[#plist + 1] = opponent
    end
  end

  for _, uid in ipairs(plist) do
    if M.is_human(uid) then
      local bag = (state._ach_counters and state._ach_counters[uid]) or {}
      local ex = extra_for(uid)
      local deltas = {}

      local function merge_into(key, amt)
        if amt == nil or amt == 0 then return end
        deltas[key] = (tonumber(deltas[key]) or 0) + amt
      end

      for k, v in pairs(bag) do
        merge_into(k, v)
      end
      for k, v in pairs(ex) do
        merge_into(k, v)
      end
      for k, v in pairs(extra_for_loser(uid)) do
        merge_into(k, v)
      end

      if next(deltas) ~= nil then
        result[uid] = deltas
      end
    end
  end
  return result
end

function M.flush_match_finish(state, winner, actor, opponent, action_type)
  if state and state.friendly_match then return true end
  if winner == nil or winner == "" then return true end
  local result_id = state and state.stats_result_id
  if type(result_id) ~= "string" or result_id == "" then return false, "result_id_required" end
  local JournalModule = runtime_lua_require_nested("modules.duel_match3_journal", "duel_match3_journal")
  local journal = deps.finalization_journal or JournalModule.new({ stats_collection = CFG.STATS_COLLECTION, stats_key = CFG.STATS_KEY })
  local all_ok = true
  for uid, deltas in pairs(M.build_match_finish_effects(state, winner, actor, opponent, action_type)) do
    if not (state._finalization_managed and state._finalization_managed[uid]) then
      local ok, delivered = pcall(function()
        local existing = journal.read(uid, result_id)
        if existing then
          -- A wallet finalization can also contain extra effects (e.g. mine_2).
          -- Never create a second counter increment for the same server result.
          for stat, delta in pairs(deltas) do
            if not existing.plan or not existing.plan.achievement_deltas or existing.plan.achievement_deltas[stat] ~= delta then
              return false, "achievement_intent_conflict"
            end
          end
        else
          local admitted = state._journal_tickets and state._journal_tickets[uid]
          local ticket = admitted and admitted[result_id] or (journal.ticket and journal.ticket(uid, result_id))
          local prepared, err = journal.prepare(uid, result_id, "effects", { achievement_deltas = deltas }, ticket)
          if not prepared then
            -- This result was already finalized and its receipt has since
            -- been compacted while the other participant's write was pending.
            return err == "result_compacted"
          end
        end
        if journal.deliver_effects(uid, result_id) then return true end
        -- The committed outbox is durable. Normal recovery will finish its
        -- delivery and unused-ticket cleanup cannot retire it.
        local pending = journal.read(uid, result_id)
        return pending ~= nil and (pending.status == "committed" or pending.status == "complete")
      end)
      if not ok or delivered ~= true then
        all_ok = false
        nk.logger_error("achievement durable outbox pending: " .. tostring(uid) .. "/" .. result_id)
      end
    end
  end

  if not state._achievement_leaderboard_flushed then
    state._achievement_leaderboard_flushed = true
    local ok_lb, err_lb = pcall(function()
      local ok, LB = pcall(require, "modules.duel_leaderboard_scores")
      if not ok or LB == nil then
        LB = require("duel_leaderboard_scores")
      end
      if type(LB.flush_match_wins) == "function" then
        LB.flush_match_wins(state, winner)
      end
    end)
    if not ok_lb then
      nk.logger_error("leaderboard_flush_match_wins failed: " .. tostring(err_lb))
    end
  end
  return all_ok
end

local function stats_payload_for_client(user_id)
  local fn = deps.compute_character_display_stats
  if type(fn) ~= "function" then return nil end
  local stats = fn(user_id)
  if stats == nil then return nil end
  return {
    hp = math.max(1, math.floor(tonumber(stats.hp) or 0)),
    damage = math.max(0, math.floor(tonumber(stats.damage) or 0)),
    armor = math.max(0, math.floor(tonumber(stats.armor) or 0)),
    healing = math.max(0, math.floor(tonumber(stats.healing) or 0)),
    crit_chance = math.max(0, math.min(1, tonumber(stats.crit_chance) or 0)),
  }
end

local function progression_wallet_payload(progress)
  if type(progress) ~= "table" then return nil end
  return {
    gold = math.max(0, math.floor(tonumber(progress.gold) or 0)),
    ore = math.max(0, math.floor(tonumber(progress.ore) or 0)),
    matter = math.max(0, math.floor(tonumber(progress.matter) or 0)),
  }
end

function M.flatten_stats_for_client(ast)
  local out = {}
  if type(ast) ~= "table" then
    return out
  end
  for k, v in pairs(ast) do
    local n = tonumber(v)
    if n ~= nil and k ~= nil and k ~= "" then
      out[#out + 1] = { k = tostring(k), v = math.floor(n + 0.00001) }
    end
  end
  return out
end

function M.rpc_achievement_sync(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = guard_epoch(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    ensure_sheet(user_id)

    local val, _ = M.storage_read_match3_summary_val(user_id)
    local ast = {}
    if type(val.achievement_stats) == "table" then
      ast = val.achievement_stats
    end
    local claimed = {}
    if type(val.achievement_claimed) == "table" then
      claimed = val.achievement_claimed
    end

    if type(deps.read_pve_progress) == "function" then
      ast = ResourceMedals.merged_stats(ast, read_pv(user_id))
    end
    local flat = M.flatten_stats_for_client(ast)
    return nk.json_encode({
      ok = true,
      achievement_stats_flat = flat,
      achievement_claimed = claimed,
      updated_at = tonumber(val.updated_at) or os.time(),
    })
  end)

  if not ok then
    nk.logger_error("duel_match3_achievement_sync: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

function M.rpc_achievement_claim_step(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = guard_epoch(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    ensure_sheet(user_id)

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    if type(p) ~= "table" then
      return nk.json_encode({ ok = false, err = "bad_request" })
    end
    local chain_id = tostring(p.chain_id or "")
    local step_ix = tonumber(p.step_index)
    if chain_id == "" or step_ix == nil or step_ix ~= step_ix
        or step_ix == math.huge or step_ix == -math.huge
        or step_ix < 0 or step_ix ~= math.floor(step_ix) then
      return nk.json_encode({ ok = false, err = "bad_request" })
    end

    local def = chain_def_by_id(chain_id)
    if def == nil then
      return nk.json_encode({ ok = false, err = "unknown_chain" })
    end

    local need = chain_cumulative_need(def, step_ix)
    if need == nil then
      return nk.json_encode({ ok = false, err = "bad_step" })
    end
    local key = def.counter_key

    local max_retries = 6
    for attempt = 1, max_retries do
      local val, ver = M.storage_read_match3_summary_val(user_id)

      local ast = val.achievement_stats
      if type(ast) ~= "table" then ast = {} end

      local cur = tonumber(ast[key]) or 0
      local progress, progress_ver
      if ResourceMedals.uses_progress(key) then
        progress, progress_ver = read_pv(user_id)
        cur = ResourceMedals.total(ast, progress, key)
      end
      if cur ~= cur or cur == math.huge or cur == -math.huge or cur < need then
        return nk.json_encode({ ok = false, err = "threshold_not_met" })
      end

      local claimed = val.achievement_claimed
      if claimed == nil or type(claimed) ~= "table" then
        claimed = {}
      end

      for j = 0, step_ix - 1 do
        local ptok = tostring(chain_id) .. ":" .. tostring(j)
        if not claim_has(claimed, ptok) then
          return nk.json_encode({ ok = false, err = "prerequisite_not_claimed" })
        end
      end

      local tok = tostring(chain_id) .. ":" .. tostring(step_ix)
      if claim_has(claimed, tok) then
        return nk.json_encode({ ok = false, err = "already_claimed" })
      end

      claimed = claim_append(claimed, tok)
      val.achievement_claimed = claimed

      val.updated_at = os.time()

      -- Currency lives in progression storage, not Nakama's account wallet.
      -- Commit the claim and its reward together, with a CAS for each object.
      -- A concurrent grant/spend must retry from both fresh snapshots.
      if not progress then progress, progress_ver = read_pv(user_id) end
      local rewards = AchCat.step_rewards(chain_id, step_ix)
      local wallet_changed = AchCat.apply_wallet_rewards(rewards, progress)

      local write_ok, write_err = pcall(function()
        local wo = {
          collection = CFG.STATS_COLLECTION,
          key = CFG.STATS_KEY,
          user_id = user_id,
          value = val,
          permission_read = 1,
          permission_write = 0,
          version = (ver ~= nil and ver ~= "") and ver or "*",
        }
        local writes = { wo }
        if wallet_changed then
          progress.updated_at = val.updated_at
          writes[#writes + 1] = {
            collection = CFG.PVE_PROGRESS_COLLECTION,
            key = CFG.PVE_PROGRESS_KEY,
            user_id = user_id,
            value = progress,
            permission_read = 1,
            permission_write = 0,
            version = (progress_ver ~= nil and progress_ver ~= "") and progress_ver or "*",
          }
        end
        nk.storage_write(writes)
      end)

      if write_ok then
        local progress_after, _ = read_pv(user_id)
        local stats_payload = stats_payload_for_client(user_id)
        local wallet_payload = progression_wallet_payload(progress_after)
        local out = {
          ok = true,
          token = tok,
          chain_id = chain_id,
          step_index = step_ix,
        }
        if stats_payload ~= nil then out.stats = stats_payload end
        if wallet_payload ~= nil then out.progression = wallet_payload end
        return nk.json_encode(out)
      end

      local err_text = tostring(write_err)
      if string.find(err_text, "version", 1, true) == nil or attempt == max_retries then
        return nk.json_encode({ ok = false, err = "storage_write_failed" })
      end
    end

    return nk.json_encode({ ok = false, err = "retry_exhausted" })
  end)

  if not ok then
    nk.logger_error("duel_match3_achievement_claim_step: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

--- resolve_action: DNN (импортируем константу как поле модуля при необходимости — строка здесь же).
function M.stat_key_dnn()
  return ACH_STAT_DNN
end

function M.stat_key_line5()
  return ACH_STAT_LINE5
end

function M.stat_key_line6()
  return ACH_STAT_LINE6
end

function M.stat_key_three_streak()
  return ACH_STAT_THREE_STREAK
end

function M.stat_key_bets_placed()
  return ACH_STAT_BETS_PLACED
end

function M.stat_key_bets_won()
  return ACH_STAT_BETS_WON
end

function M.stat_key_bets_lost()
  return ACH_STAT_BETS_LOST
end

function M.stat_key_perfect_bets()
  return ACH_STAT_PERFECT_BETS
end

--- Серия подряд своих «игровых» ходов (свап / крест / квадрат) без передачи сопернику.
--- Ярость / петарда / щит ход не считают (keep_turn без смены активного игрока).
--- Для 3 ходов подряд обычно нужны два 5+ (два доп. хода). При 3 подряд — +1 к
--- dnn.three_five_plus_streak и сброс счётчика серии.
function M.note_five_plus_streak(state, uid, _)
  if state == nil or state._sim_metrics ~= nil or not M.is_human(uid) then return end
  if state._ach_five_plus_streak == nil then
    state._ach_five_plus_streak = {}
  end
  local s = (tonumber(state._ach_five_plus_streak[uid]) or 0) + 1
  if s >= 3 then
    M.inc_session(state, uid, ACH_STAT_THREE_STREAK, 1)
    s = 0
  end
  state._ach_five_plus_streak[uid] = s
end

--- Сброс серии при передаче хода сопернику.
function M.clear_five_plus_streak(state, uid)
  if state == nil or uid == nil or uid == "" then return end
  if state._ach_five_plus_streak == nil then return end
  state._ach_five_plus_streak[uid] = 0
end

return M
