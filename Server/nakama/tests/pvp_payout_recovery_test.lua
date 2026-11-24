package.path = "Server/nakama/?.lua;Server/nakama/modules/?.lua;Server/nakama/tests/?.lua;" .. package.path
local Fixture = require("storage_fault_fixture")
local Admission = require("duel_match3_journal_admission")
local build_pvp = require("duel_match3_pvp")
local id = "match-result:pvp"

local function setup(pro)
  local f = Fixture.new()
  f.seed("a"); f.seed("b")
  local state = { mode = "pvp", pvp_pro = pro, started = true, ended = true,
    match_id = "match-id", stats_result_id = "match-result", players_sorted = { "a", "b" } }
  local cfg = { PVP_WIN_XP = 50, PVP_WIN_GOLD = 75 }
  local function restart()
    f.install()
    local journal = require("duel_match3_journal").new()
    local pvp = build_pvp({ nk = f.nk, CFG = cfg, journal = journal, read_pve_progress = f.read_progress,
      current_level_from_xp = function(xp) return xp >= 50 and 2 or 1 end,
      build_pve_progress_writes = function(uid, progress, version, previous_level)
        local writes = { f.build_progress(uid, progress, version) }
        if progress.level > previous_level then
          writes[#writes + 1] = { user_id = uid, collection = "level_mail", key = "level-2", version = "*",
            value = { level = progress.level }, permission_read = 0, permission_write = 0 }
        end
        return writes
      end })
    local recovery = require("duel_match3_recovery").new({ journal = journal, handlers = { pvp = pvp.build_reward } })
    return journal, pvp, recovery
  end
  local journal, pvp, recovery = restart()
  local function admit(s)
    assert(Admission.admit(s, { journal = journal, is_human = function(uid) return uid ~= nil end,
      consumable_eligible = function() return false end }))
  end
  return f, journal, pvp, recovery, state, cfg, restart, admit
end

local function test(name, fn)
  fn()
  print("PASS " .. name)
end

local function assert_wallet(f, uid, xp, gold)
  local progress = f.read_progress(uid)
  assert(progress.xp == xp and progress.gold == gold)
end

for _, pro in ipairs({ false, true }) do
  test((pro and "Pro" or "Classic") .. " repeats an existing payout without re-awarding or using changed live values", function()
    local f, journal, pvp, _, match, cfg, restart, admit = setup(pro)
    admit(match)
    local duplicate = Fixture.copy(match)
    local payload = {}
    assert(pvp.apply_game_over_rewards(match, "b", payload))
    assert(payload.rewardGold == 75 and payload.rewardXp == 50 and payload.newLevel == 2)
    assert_wallet(f, "a", 10, 100); assert_wallet(f, "b", 50, 175)
    assert(f.get("level_mail", "b", "level-2"))
    local old = journal.read("b", id)
    assert(old.status == "complete" and old.plan.mode == (pro and "pro" or "classic"))
    cfg.PVP_WIN_XP, cfg.PVP_WIN_GOLD = 999, 999
    duplicate._journal_tickets = nil -- the stored outcome is sufficient to replay display
    local _, after_restart = restart()
    local writes = #f.writes
    assert(after_restart.apply_game_over_rewards(duplicate, "b", payload))
    assert(not after_restart.apply_game_over_rewards(Fixture.copy(duplicate), "a", {}))
    assert(#f.writes == writes and payload.rewardGold == 75 and payload.rewardXp == 50)
    assert_wallet(f, "a", 10, 100); assert_wallet(f, "b", 50, 175)
  end)
end

test("finish intent is atomic and survives process restart after lost acknowledgement", function()
  local f, journal, pvp, _, match, cfg, restart, admit = setup(false)
  admit(match)
  f.fail_before = true
  assert(not pvp.apply_game_over_rewards(match, "a", {}))
  assert(not journal.read("a", id) and not journal.read("b", id))
  assert_wallet(f, "a", 0, 100); assert_wallet(f, "b", 0, 100)
  f.fail_before, f.fail_after = false, true
  assert(not pvp.apply_game_over_rewards(match, "a", {}))
  assert(journal.read("a", id).status == "prepared" and journal.read("b", id).status == "prepared")
  assert_wallet(f, "a", 0, 100); assert_wallet(f, "b", 0, 100)
  cfg.PVP_WIN_XP, cfg.PVP_WIN_GOLD = 1, 1
  local _, _, recovery = restart()
  for _, u in ipairs({ "a", "b", "a", "b" }) do assert(recovery.maybe_recover(u, { force = true })) end
  assert_wallet(f, "a", 50, 175); assert_wallet(f, "b", 10, 100)
  assert(f.get("level_mail", "a", "level-2"))
end)

test("lost wallet acknowledgement and concurrent progress updates preserve both balances", function()
  local f, journal, pvp, _, match, _, restart, admit = setup(true)
  admit(match)
  local write = f.nk.storage_write
  local attempts = 0
  f.nk.storage_write = function(writes)
    for _, op in ipairs(writes) do
      if op.collection == "progress" and op.user_id == "a" then
        attempts = attempts + 1
        if attempts == 1 then f.seed("a", { gold = 120, xp = 3 }) end
        if attempts == 2 then f.fail_after = true end
      end
    end
    return write(writes)
  end
  local payload = {}
  assert(not pvp.apply_game_over_rewards(match, "a", payload) and not payload.rewardGold)
  assert(attempts == 2 and journal.read("a", id).status == "complete" and journal.read("b", id).status == "prepared")
  assert_wallet(f, "a", 53, 195); assert_wallet(f, "b", 0, 100)
  f.nk.storage_write = write
  local _, after_restart, recovery = restart()
  assert(recovery.maybe_recover("b", { force = true }))
  assert(after_restart.apply_game_over_rewards(match, "a", payload) and payload.rewardGold == 75)
  assert_wallet(f, "a", 53, 195); assert_wallet(f, "b", 10, 100)
end)

test("existing pre-upgrade stats without a payout ticket never infer another award", function()
  local f, journal, pvp, _, match = setup(false)
  f.put("duel_match3_journal", "a", "result:match-result:stats", { kind = "effects", status = "complete" })
  local ok, err = pvp.apply_game_over_rewards(match, "a", {})
  assert(not ok and err == "result_ticket_required" and not journal.read("a", id))
  assert_wallet(f, "a", 0, 100); assert_wallet(f, "b", 0, 100)
end)

test("unused Classic tickets retire and cannot pay unplayed or cancelled matches", function()
  local f, journal, pvp, _, match, _, _, admit = setup(false)
  admit(match)
  match.started = false
  assert(not pvp.apply_game_over_rewards(match, "a", {}))
  assert(Admission.cancel_unused(match, journal))
  match.started = true
  local ok, err = pvp.apply_game_over_rewards(match, "a", {})
  assert(not ok and err == "result_compacted" and not journal.read("b", id))
  assert_wallet(f, "a", 0, 100); assert_wallet(f, "b", 0, 100)
end)
