-- Run against the real arena module with Lua 5.4 (yield through pcall).
-- Storage implements Nakama batch atomicity and exact create/version checks.
package.path = "Server/nakama/modules/?.lua;" .. package.path
local Inventory = require("duel_match3_inventory")
local defs = {ingot_green={max_stack=999},ingot_blue={max_stack=999},ingot_purple={max_stack=999},
  tesseract={max_stack=99},junk={max_stack=1},recipe_drop_t1_green_Helmet={kind="recipe",max_stack=1},
  recipe_drop_t1_green_Chest={kind="recipe",max_stack=1}}
local function copy(v)
  if type(v) ~= "table" then return v end
  local r = {}
  for k, c in pairs(v) do r[k] = copy(c) end
  return r
end
local system = "00000000-0000-0000-0000-000000000000"
local cfg = { STATS_COLLECTION = "duel_match3_stats", STATS_KEY = "summary",
  PVE_PROGRESS_COLLECTION = "duel_match3_progress", PVE_PROGRESS_KEY = "profile",
  CHARACTER_SHEET_COLLECTION = "duel_match3_character", CHARACTER_SHEET_KEY = "sheet" }
local store, serial, uuid, wallet_writes, fail_next, before_write = {}, 0, 0, 0
local barrier, clock, creates, api_for_creation, last_setup = false, 1000, 0
local current_aura, aura_reads, match_setups
local reads, hints = {}, {}
local original_time = os.time
os.time = function() return clock end
local function key(o) return o.collection .. "/" .. o.key .. "/" .. (o.user_id or system) end
local function put(collection, k, uid, value)
  serial = serial + 1
  store[collection .. "/" .. k .. "/" .. (uid or system)] = { collection=collection,key=k,user_id=uid or system,value = copy(value), version = "v" .. serial }
end
local function get(collection, k, uid)
  local row = store[collection .. "/" .. k .. "/" .. (uid or system)]
  return row and row.value
end
local function wo(uid, collection, k, value, version)
  return { user_id = uid, collection = collection, key = k, value = value, version = version or "*" }
end
local nk = {
  json_encode = copy, json_decode = copy,
  uuid_v4 = function() uuid = uuid + 1 return "uuid-" .. uuid end,
  match_get = function(mid) return {match_id = mid} end,
  notifications_send = function(rows)
    for _, row in ipairs(rows) do
      hints[#hints+1] = copy(row)
    end
  end,
  account_get_id = function(uid) return { user = { username = uid } } end,
  storage_read = function(ids)
    local result = {}
    for _, id in ipairs(ids) do
      reads[id.collection] = (reads[id.collection] or 0) + 1
      local row = store[key(id)]
      if row then result[#result + 1] = copy(row) end
    end
    if barrier and ids[1].collection == "arena_tournament" then coroutine.yield("snapshot") end
    if barrier == "queue" and ids[1].collection == "arena_queue" then coroutine.yield("snapshot") end
    return result
  end,
  storage_write = function(objects)
    if before_write then local fn = before_write before_write = nil fn(objects) end
    if fail_next then local err = fail_next fail_next = nil error(err) end
    local seen = {}
    for _, object in ipairs(objects) do
      local k, existing = key(object), store[key(object)]
      assert(not seen[k], "duplicate object in batch")
      seen[k] = true
      assert(object.permission_write == nil or object.permission_write == 0, "client-writable authoritative state")
      if object.version == "*" then
        if existing then error("Storage write rejected - version check failed") end
      elseif object.version ~= nil and (not existing or object.version ~= existing.version) then
        error("Storage write rejected - version check failed")
      end
    end
    local acks = {}
    for _, object in ipairs(objects) do
      put(object.collection, object.key, object.user_id, object.value)
      if object.collection == cfg.PVE_PROGRESS_COLLECTION then wallet_writes = wallet_writes + 1 end
      acks[#acks + 1] = { collection = object.collection, key = object.key, version = store[key(object)].version }
    end
    return acks
  end,
  logger_info = function() end, logger_error = function() end, logger_warn = function() end,
}
package.preload.nakama = function() return nk end
package.preload["modules.duel_match3_config"] = function() return cfg end
local function avatar(uid) return uid == "user-1" and "phoenix-female" or "voidranger-male" end
package.preload["modules.duel_public_appearance"] = function() return {resolve=function(uid) return {avatar_id=avatar(uid)} end} end
package.preload["modules.duel_fake_online"] = function() return {
  arena_eligible_bot_names = function() return { "bot-a", "bot-b", "bot-c" } end,
  is_online_pool_name = function() return false end,
} end
local Guidance=require("duel_player_guidance")
Guidance.configure({get_defs=function()return defs end})
local factory = assert(loadfile("Server/nakama/modules/arena_tournament.lua"))()
local function instance(capacity, cancel_tournament_invites)
  local api
  api = factory({
    capacity=capacity,
    cancel_tournament_invites=cancel_tournament_invites,
    get_active_aura = function(now)
      assert(now == clock)
      aura_reads = aura_reads + 1
      return current_aura
    end,
    guard_assert_client_epoch_matches = function() return true end,
    guard_read_metadata_epoch = function() return 0 end,
    make_bot_user_id = function(name) return "zz-bot-" .. name end,
    try_match_create = function(setup)
      creates, last_setup = creates + 1, copy(setup)
      match_setups[#match_setups + 1] = last_setup
      local mid = "created-" .. creates
      if api_for_creation then
        api_for_creation.on_match_created({ match_id = mid, arena_mirror = copy(setup.arena_mirror) })
      end
      return mid
    end,
    read_pve_progress = function(uid)
      local row = store[cfg.PVE_PROGRESS_COLLECTION .. "/profile/" .. uid]
      return copy(row and row.value or { gold = 0, ore = 0 }), row and row.version
    end,
    build_pve_progress_write = function(uid, value, version)
      return wo(uid, cfg.PVE_PROGRESS_COLLECTION, cfg.PVE_PROGRESS_KEY, value, version)
    end,
    read_character_sheet = function(uid)
      local row = store[cfg.CHARACTER_SHEET_COLLECTION .. "/sheet/" .. uid]
      local sheet = copy(row and row.value or { inventory_counts = {} })
      sheet._storage_version = row and row.version or "*"
      return sheet
    end,
    build_character_sheet_write = function(uid, sheet)
      local value = copy(sheet)
      value._storage_version = nil
      return wo(uid, cfg.CHARACTER_SHEET_COLLECTION, cfg.CHARACTER_SHEET_KEY, value, sheet._storage_version)
    end,
    ensure_sheet_inventory_counts = function(sheet) sheet.inventory_counts = sheet.inventory_counts or {} end,
    inventory_remove_def_total = function(sheet, def, n)
      Inventory.normalize(sheet)
      local have = 0
      for i,id in ipairs(sheet.inventory) do if id == def then have=have+sheet.inventory_counts[i] end end
      if have < n then return false end
      for i,id in ipairs(sheet.inventory) do if id == def then
        local used=math.min(n,sheet.inventory_counts[i]); n=n-used; sheet.inventory_counts[i]=sheet.inventory_counts[i]-used
        if sheet.inventory_counts[i] == 0 then sheet.inventory[i]="" end
      end end
      return true
    end,
    get_item_defs = function() return defs end,
    inventory_try_add = function(sheet, def, n)
      if sheet.full then return false, "inventory_full" end
      sheet.inventory_counts[def] = (sheet.inventory_counts[def] or 0) + n
      return true
    end,
  })
  return api
end
local function fixture(round)
  local T = { id = "audit", kind = "gold", bet_tier = "600", phase = round, bracket_size = 8,
    parts = {}, eliminated = {}, qf = {}, sf = {}, final = {}, side_bets = {},
    bet_score = {}, bet_wins = {}, bet_losses = {} }
  for i = 1, round == "final" and 1 or 4 do
    local a, b = "user-" .. (i * 2 - 1), "user-" .. (i * 2)
    T.parts[a], T.parts[b] = { display = a, bot = false }, { display = b, bot = false }
    T[round][i] = { uid_a = a, uid_b = b, hp_a = 150, hp_b = 150,
      status = "fighting", match_id = "match-" .. i }
  end
  return T
end
local function reset(round)
  reads, hints = {}, {}
  store, serial, wallet_writes, fail_next, before_write, barrier, creates, api_for_creation = {}, 0, 0, nil, nil, false, 0, nil
  current_aura, aura_reads, match_setups = nil, 0, {}
  clock = 1000
  -- All existing tournament fixtures represent eligible accounts. Gate boundary
  -- tests below replace these server rows explicitly, without a client claim.
  for _,uid in ipairs({"alice","smith","new","poor","old"})do put(cfg.STATS_COLLECTION,cfg.STATS_KEY,uid,{modes={mine={wins=10}}})end
  for i=1,8 do for _,prefix in ipairs({"user-","player-"})do put(cfg.STATS_COLLECTION,cfg.STATS_KEY,prefix..i,{modes={mine={wins=10}}})end end
  if round then
    put("arena_tournament", "audit", system, fixture(round))
    for i = 1, 8 do put("arena_user_tid", "tid", "user-" .. i, { tid = "audit", kind = "gold" }) end
  end
end
local function state(round, slot)
  return { match_id = "match-" .. slot, arena_mirror = { tournament_id = "audit", round = round, slot_index = slot } }
end
local function bracket_title_state(round)
  local s = state(round, 1)
  s.arena_mirror.title_counter_from_bracket = true
  return s
end
local function finish(api, round, slot) return api.on_match_finished(state(round, slot), "user-" .. (slot * 2 - 1)) end
local function interleave(first, second, mode)
  barrier = mode or true
  local a, b = coroutine.create(first), coroutine.create(second)
  local function resume(thread)
    local ok, value = coroutine.resume(thread)
    assert(ok, tostring(value))
    return value
  end
  assert(resume(a) == "snapshot" and resume(b) == "snapshot", "missing snapshot barrier")
  barrier = false
  while coroutine.status(a) ~= "dead" do resume(a) end
  while coroutine.status(b) ~= "dead" do resume(b) end
end
local function completed()
  local n = 0
  for _, pr in ipairs(get("arena_tournament", "audit").qf) do if pr.status == "done" then n = n + 1 end end
  return n
end
local function gold(uid) return (get(cfg.PVE_PROGRESS_COLLECTION, "profile", uid or "user-1") or {}).gold or 0 end
local function ach(uid, stat)
  local value = get(cfg.STATS_COLLECTION, "summary", uid)
  return value and value.achievement_stats and value.achievement_stats[stat] or 0
end
local placed = "slaughter.arena_bets_placed"
local function betting()
  reset("qf")
  local T = get("arena_tournament", "audit")
  T.phase, T.countdown_until = "countdown", clock + 20
end
local function bet(api, uid, p)
  local r = api.duel_arena_place_bet({ user_id = uid or "user-1" }, p or { slot = 2, side = "a" })
  assert(r.ok, tostring(r.err))
  return r
end
local count = 0
local function pass(name) count = count + 1 print("PASS " .. name) end

reset("qf")
local hp_api = instance()
local hp_state = state("qf", 1)
hp_state.stats = { ["user-1"] = { hp = 730, max_hp = 1000 }, ["user-2"] = { hp = 250, max_hp = 700 } }
hp_api.mirror_commit(hp_state)
local hp_pair = get("arena_tournament", "audit").qf[1]
assert(hp_pair.hp_a == 730 and hp_pair.hp_max_a == 1000 and hp_pair.hp_known_a)
assert(hp_pair.hp_b == 250 and hp_pair.hp_max_b == 700 and hp_pair.hp_known_b)
hp_api.on_match_finished(hp_state, "user-1")
local hp_poll = hp_api.duel_arena_queue_poll({ user_id = "user-1" }, { arena_kind = "gold", bet_tier = "600" })
local finished = hp_poll.tournament.qf[1]
assert(finished.status == "done" and finished.hp_a == 730 and finished.hp_max_a == 1000 and finished.hp_known_a)
assert(finished.hp_b == 250 and finished.hp_max_b == 700 and finished.hp_known_b)
assert(finished.avatar_a == "phoenix-female" and finished.avatar_b == "voidranger-male")
pass("legacy active brackets resolve server avatar identity for current and completed participants")
pass("finished waiting bracket preserves authoritative HP and maximum, including a living forfeiter")

reset("qf")
hp_api = instance()
hp_state = state("qf", 1)
hp_state.stats = { ["user-1"] = { hp = 730 }, ["user-2"] = { hp = 0, max_hp = 700 } }
hp_api.mirror_commit(hp_state)
hp_pair = get("arena_tournament", "audit").qf[1]
assert(hp_pair.hp_a == 730 and hp_pair.hp_max_a == 0 and hp_pair.hp_known_a == false)
assert(hp_pair.hp_b == 0 and hp_pair.hp_max_b == 700 and hp_pair.hp_known_b == true)
pass("missing HP maximum stays unknown while actual zero HP remains known")

do
  local api, match = hp_api, hp_state
  local version = serial
  reads = {}
  api.mirror_commit(match)
  assert(serial == version and not next(reads))
  match.stats["user-2"].hp = 100
  fail_next = "injected write outage"
  assert(not pcall(api.mirror_commit, match) and serial == version)
  api.mirror_commit(match)
  assert(serial == version+1 and get("arena_tournament", "audit").qf[1].hp_b == 100 and #hints == 0)
  pass("unchanged room HP produces zero bracket IO; failed HP writes retry without broadcasting")

  put("arena_queue","state",system,{queues={},users={["user-1"]={tid="audit",kind="gold"}}})
  local function read_compact(id, rev)
    return api.duel_arena_queue_poll({user_id="user-1"}, {arena_kind="gold",bet_tier="600",bracket_updates=1,
      known_id=id,known_revision=rev})
  end
  local first = read_compact()
  assert(first.bracket_only and first.tournament.join_match_id == "match-1" and not first.offers)
  local revision = first.tournament.revision
  reads = {}
  local unchanged = read_compact("audit", revision)
  assert(unchanged.unchanged_id=="audit" and unchanged.unchanged_revision==revision and not unchanged.tournament)
  assert(reads.arena_tournament==1 and reads.arena_queue==1 and not reads.arena_user_tid)
  assert(read_compact("other", revision).tournament.join_match_id=="match-1")
  pass("stable quarterfinal compact poll reads one registry and one bracket and returns only its revision")

  fail_next = "injected settlement outage"
  assert(not pcall(finish, api, "qf", 2) and #hints == 0)
  finish(api, "qf", 2)
  assert(#hints==8)
  local changed = read_compact("audit",revision)
  assert(changed.tournament.qf[2].status=="done" and changed.tournament.revision > revision)
  for _, hint in ipairs(hints) do
    assert(hint.code==10032 and hint.persistent==false and hint.content.id=="audit"
      and hint.content.revision==changed.tournament.revision)
    for k in pairs(hint.content) do assert(k=="id" or k=="revision") end
  end
  finish(api, "qf", 2)
  assert(#hints==8 and not read_compact("audit",changed.tournament.revision).tournament)
  pass("settlement sends one private revision hint per participant only after commit; fallback recovers missed hints")
end

reset("qf")
finish(instance(), "qf", 1) finish(instance(), "qf", 2)
assert(completed() == 2) pass("sequential quarterfinal control")
reset("final")
finish(instance(), "final", 1) finish(instance(), "final", 1)
assert(wallet_writes == 1 and gold() == 3000) pass("sequential final pays once")
reset("qf")
local a, b = instance(), instance()
interleave(function() finish(a, "qf", 1) end, function() finish(b, "qf", 2) end)
assert(completed() == 2) pass("concurrent quarterfinal snapshots preserve both results")
reset("final")
a, b = instance(), instance()
interleave(function() finish(a, "final", 1) end, function() finish(b, "final", 1) end)
assert(gold() == 3000 and wallet_writes == 1) pass("concurrent final pays exactly one prize")
assert(ach("user-1", "res.tournament_gold_earned") == 3000)
assert(get(cfg.PVE_PROGRESS_COLLECTION, "profile", "user-1").resource_medals["res.gold_earned"] == 3000)

betting() a = instance()
for _ = 1, 10 do bet(a) end
for _ = 1, 4 do
  bet(a, nil, { slot = 2, side = "b" })
  bet(a, nil, { slot = 2, clear = true })
  bet(a, nil, { slot = 2, side = "a" })
end
assert(ach("user-1", placed) == 1) pass("repeated, switched and cleared forecast counts once per slot")
bet(a, nil, { slot = 3, side = "a" })
assert(ach("user-1", placed) == 2) pass("different legal slots count independently")
betting() a, b = instance(), instance()
interleave(function() bet(a) end, function() bet(b) end)
assert(ach("user-1", placed) == 1) pass("concurrent duplicate forecasts increment once")
betting() a, b = instance(), instance()
interleave(function() bet(a) end, function() bet(b, "user-2") end)
assert(ach("user-1", placed) == 1 and ach("user-2", placed) == 1)
assert(get("arena_tournament", "audit").side_bets["user-1"] and get("arena_tournament", "audit").side_bets["user-2"])
pass("concurrent different users preserve both forecasts and counters")
betting() a = instance() fail_next = "injected storage outage"
local rejected = a.duel_arena_place_bet({ user_id = "user-1" }, { slot = 2, side = "a" })
assert(not rejected.ok and ach("user-1", placed) == 0 and not get("arena_tournament", "audit").bet_counted)
bet(a) assert(ach("user-1", placed) == 1) pass("failed forecast batch leaves neither marker nor counter; retry counts once")
reset("final") a = instance() fail_next = "injected storage outage"
assert(not pcall(finish, a, "final", 1))
assert(gold() == 0 and get("arena_tournament", "audit").phase == "final")
finish(a, "final", 1)
assert(gold() == 3000 and wallet_writes == 1) pass("final outage commits neither result nor money; retry recovers")
reset("final") a = instance()
before_write = function() put(cfg.PVE_PROGRESS_COLLECTION, "profile", "user-1", { gold = 100, ore = 0 }) end
finish(a, "final", 1)
assert(gold() == 3100) pass("wallet version conflict preserves unrelated update and one prize")

do
  local title = "slaughter.tournament_gold_final"
  reset("final"); a, b = instance(), instance()
  local s = bracket_title_state("final")
  fail_next = "injected storage outage"
  assert(not pcall(a.on_match_finished, s, "user-1"))
  assert(ach("user-1", title) == 0 and gold() == 0 and get("arena_tournament", "audit").phase == "final")
  interleave(function() a.on_match_finished(s, "user-1") end, function() b.on_match_finished(s, "user-1") end)
  b.on_match_finished(s, "user-2")
  assert(ach("user-1", title) == 1 and ach("user-2", title) == 0)
  assert(wallet_writes == 1 and get("arena_tournament", "audit").phase == "done")
  pass("bracket-owned title commits atomically and once across outages, duplicate and stale room results")

  reset("final"); a = instance()
  a.on_match_finished(state("final", 1), "user-1")
  assert(gold() == 3000 and ach("user-1", title) == 0)
  pass("legacy rooms keep ownership of their journaled final titles")

  reset("qf"); a = instance()
  a.on_match_finished(bracket_title_state("qf"), "user-1")
  assert(ach("user-1", title) == 0 and completed() == 1)
  pass("a won bracket round before the final cannot earn a title")
end

reset("final") a, b = instance(), instance()
local stale = state("final", 1)
stale.stats = { ["user-1"] = { hp = 150 }, ["user-2"] = { hp = 150 } }
interleave(function() b.mirror_commit(stale) end, function() finish(a, "final", 1) end)
b.mirror_commit(stale)
assert(get("arena_tournament", "audit").phase == "done" and gold() == 3000 and wallet_writes == 1)
pass("stale mirror cannot overwrite terminal receipt or reissue prize")

betting() a, b = instance(), instance()
for _, pr in ipairs(get("arena_tournament", "audit").qf) do pr.status, pr.match_id = "pending", "" end
clock = clock + 21 api_for_creation = a
local function poll(api) return api.duel_arena_queue_poll({ user_id = "user-1" }, { arena_kind = "gold", bet_tier = "600" }) end
interleave(function() assert(poll(a).ok) end, function() assert(poll(b).ok) end)
assert(creates == 4 and get("arena_tournament", "audit").phase == "qf")
for _, pr in ipairs(get("arena_tournament", "audit").qf) do assert(pr.status == "fighting" and pr.spawn_token and pr.match_id ~= "") end
pass("concurrent countdown polls create exactly four uniquely claimed fights")
local token = get("arena_tournament", "audit").qf[1].spawn_token
local bad = state("qf", 1) bad.arena_mirror.spawn_token = "stale"
finish(b, "qf", 1) b.on_match_finished(bad, "user-1")
assert(get("arena_tournament", "audit").qf[1].status == "fighting")
pass("legacy or wrong spawn-token callbacks cannot finish a new claimed fight")

do
  reset("final"); a, b = instance(), instance()
  local T = get("arena_tournament", "audit")
  T.final[1].status, T.final[1].match_id = "pending", ""
  T.eliminated["user-2"] = true
  interleave(function() assert(poll(a).ok) end, function() assert(poll(b).ok) end)
  local title = "slaughter.tournament_gold_final"
  b.on_match_finished(bracket_title_state("final"), "user-2")
  assert(creates == 0 and ach("user-1", title) == 1 and ach("user-2", title) == 0)
  assert(get("arena_tournament", "audit").final[1].winner_uid == "user-1")
  pass("a roomless withdrawal final grants one title and fences late combat results")
end

reset("qf") a, b = instance(), instance()
local T = get("arena_tournament", "audit")
T.qf[1].status, T.qf[1].match_id = "spawning", ""
T.qf[1].spawn_token, T.qf[1].spawn_started_at = "expired-token", clock - 31
api_for_creation = a
assert(poll(b).ok and creates == 1)
local late = state("qf", 1) late.match_id, late.arena_mirror.spawn_token = "late-orphan", "expired-token"
assert(not pcall(a.on_match_created, late))
assert(get("arena_tournament", "audit").qf[1].spawn_token ~= "expired-token")
pass("expired creation lease recovers and rejects a delayed old creator")

do
  local original_probe = nk.match_get
  local probes, lost = 0, {}
  nk.match_get = function(mid)
    probes = probes + 1
    if lost[mid] == "error" then error("cluster read timed out") end
    if lost[mid] == "unknown" then return nil, "unavailable" end
    if lost[mid] then return nil end
    return original_probe(mid)
  end
  local function visit(api, uid)
    return api.duel_arena_queue_poll({user_id=uid}, {arena_kind="gold"})
  end
  local function pair() return get("arena_tournament", "audit").qf[1] end
  local function receipt(uid, mid, winner, reason)
    put("duel_match3_terminal", "v1", uid, {schema=1, receipts={{
      match_id=mid,winner_user_id=winner,end_reason=reason or "combat"
    }}})
  end
  reset("qf")
  a, b = instance(), instance()
  assert(visit(a,"user-1").tournament.join_match_id == "match-1")
  lost["match-1"]="error"
  assert(visit(a,"user-1").tournament.join_match_id == "match-1" and not pair().replay_wait)
  lost["match-1"]="unknown"
  assert(visit(a,"user-1").tournament.join_match_id == "match-1" and creates==0)
  lost["match-1"]=true
  assert(visit(a,"user-1").tournament.join_match_id == "" and pair().replay_wait.old_id=="match-1")
  lost["match-1"]=nil
  assert(visit(b,"user-1").tournament.join_match_id == "match-1" and not pair().replay_wait and creates==0)
  pass("live match, unavailable cluster probe and single transient absence preserve the original bracket owner")

  lost["match-1"]=true
  finish(a,"qf",3)
  local wallet = gold("user-1")
  assert(visit(a,"user-3").tournament.join_match_id == "match-2" and not pair().replay_wait)
  local pending=visit(a,"user-1").tournament
  assert(pending.join_match_id=="" and pending.qf[1].match_id=="" and pending.qf[1].status=="pending")
  clock=clock+4
  assert(visit(b,"user-2").tournament.join_match_id=="" and creates==0)
  clock=clock+20
  assert(visit(a,"user-1").tournament.join_match_id=="" and creates==0)
  for _=1,5 do assert(visit(b,"user-3").ok and creates==0) end
  api_for_creation=a
  interleave(function() assert(visit(a,"user-2").ok) end, function() assert(visit(b,"user-1").ok) end)
  local new_id, new_token = pair().match_id, pair().spawn_token
  assert(creates==1 and new_id=="created-1" and new_token and not pair().replay_wait)
  assert(last_setup.invited[1].user_id=="user-1" and last_setup.invited[2].user_id=="user-2")
  assert(last_setup.arena_mirror.tournament_id=="audit" and last_setup.arena_mirror.round=="qf" and last_setup.arena_mirror.bet_tier=="600")
  assert(completed()==1 and wallet==gold("user-1") and wallet_writes==0)
  local late=state("qf",1)
  a.on_match_finished(late,"user-2"); a.mirror_commit(late)
  assert(pair().status=="fighting" and pair().match_id==new_id and pair().spawn_token==new_token)
  assert(visit(b,"user-2").tournament.join_match_id==new_id and creates==1)
  pass("restart waits for both humans in this pair, recreates their paid slot once and fences late old results")

  reset("final")
  a=instance()
  assert(visit(a,"user-1").tournament.join_match_id=="")
  clock=clock+6
  receipt("user-2","match-1","user-1","consecutive_turn_timeouts")
  assert(not visit(a,"user-1").tournament.active)
  assert(get("arena_tournament","audit").final[1].winner_uid=="user-1" and gold()==3000 and wallet_writes==1 and creates==0)
  assert(visit(a,"user-1").ok and wallet_writes==1 and creates==0)
  pass("durable terminal receipt from the other seat advances the bracket and settles the final once")

  local Lifecycle = require("duel_match3_lifecycle")
  local title = "slaughter.tournament_gold_final"
  for _, both_absent in ipairs({false, true}) do
    reset("final"); a=instance()
    assert(visit(a,"user-1").tournament.join_match_id=="")
    local s = bracket_title_state("final")
    s.players_sorted = {"user-1", "user-2"}
    if both_absent then s.arena_no_show_users = { ["user-1"]=true, ["user-2"]=true } end
    assert(Lifecycle.publish(s, {winnerUserId="user-1",endReason=both_absent and "join_timeout" or "finished"}))
    assert(Lifecycle.lookup("user-1",s.match_id).arena_settlement == nil)
    assert(Lifecycle.lookup("user-2",s.match_id,true).arena_settlement.title_counter_from_bracket)
    clock=clock+6
    assert(not visit(a,"user-1").tournament.active)
    a.on_match_finished(s,"user-1")
    local T = get("arena_tournament","audit")
    assert(ach("user-2",title)==0 and creates==0)
    if both_absent then
      assert(T.aborted and T.eliminated["user-1"] and T.eliminated["user-2"])
      assert(ach("user-1",title)==0 and wallet_writes==0)
    else
      assert(T.final[1].winner_uid=="user-1" and ach("user-1",title)==1 and wallet_writes==1)
    end
  end
  pass("terminal recovery settles a valid title once and rejects a two-absent placeholder")

  reset("final")
  a=instance()
  assert(visit(a,"user-1").tournament.join_match_id=="")
  clock=clock+6
  receipt("user-1","match-1","user-1")
  receipt("user-2","match-1","user-2")
  assert(not visit(a,"user-2").ok and creates==0 and wallet_writes==0)
  assert(get("arena_tournament","audit").final[1].status=="fighting")
  pass("conflicting durable results cannot pay or restart a final")

  reset("qf")
  a,b=instance(),instance()
  local waiting=visit(a,"user-1").tournament
  clock=clock+6
  assert(waiting.join_match_id=="")
  before_write=function() finish(b,"qf",1) end
  assert(visit(a,"user-2").ok)
  assert(pair().status=="done" and pair().winner_uid=="user-1" and creates==0)
  pass("a real finish committed between missing-match confirmation and takeover wins the storage race")

  reset("qf")
  a,b=instance(),instance()
  local bracket=get("arena_tournament","audit")
  pair().bot_b=true
  bracket.parts["user-2"].bot=true
  pair().spawn_started_at=clock
  assert(visit(a,"user-1").tournament.join_match_id=="")
  clock=clock+8
  assert(visit(b,"user-1").tournament.join_match_id=="" and creates==0)
  clock=clock+30
  assert(visit(b,"user-3").ok and creates==0)
  api_for_creation=a
  assert(visit(a,"user-1").tournament.join_match_id=="created-1" and creates==1 and last_setup.mode=="pve")
  pass("an unregistered slow creation gets its full lease and a missing bot match restarts only on its human's visit")

  reset("sf")
  a,b=instance(),instance()
  bracket=get("arena_tournament","audit")
  for uid, entrant in pairs(bracket.parts) do entrant.bot=uid~="user-1" end
  bracket.qf={{status="done",winner_uid="user-1",hp_a=73,uid_a="user-1",uid_b="user-7"}}
  bracket.sf[1].bot_b,bracket.sf[1].spawn_token=true,"previous-semi"
  bracket.sf[2].status,bracket.sf[2].winner_uid,bracket.sf[2].match_id="done","user-3",""
  bracket.sf[3],bracket.sf[4]=nil,nil
  bracket.side_bets["user-1"]={qf={}}
  api_for_creation=a
  assert(visit(b,"user-1").tournament.join_match_id=="")
  clock=clock+6
  assert(visit(a,"user-1").tournament.join_match_id=="created-1")
  a.on_match_finished({match_id="created-1",arena_mirror=last_setup.arena_mirror},"user-1")
  bracket=get("arena_tournament","audit")
  assert(bracket.phase=="countdown" and bracket.next_round=="final" and bracket.sf[1].winner_uid=="user-1" and bracket.sf[2].winner_uid=="user-3")
  assert(bracket.qf[1].hp_a==73 and bracket.side_bets["user-1"].qf and wallet_writes==0)
  clock=clock+21
  assert(visit(a,"user-1").tournament.join_match_id=="created-2")
  local finale={match_id="created-2",arena_mirror=last_setup.arena_mirror}
  assert(finale.arena_mirror.round=="final" and last_setup.bot_user_id=="user-3")
  interleave(function() a.on_match_finished(finale,"user-1") end,function() b.on_match_finished(finale,"user-1") end)
  assert(get("arena_tournament","audit").phase=="done" and wallet_writes==1 and gold()==3000)
  pass("a one-human seven-bot tournament survives the lost semifinal, keeps predictions and reaches one final payout")
  nk.match_get=original_probe
end

betting() a = instance() clock = clock + 21
for _, pr in ipairs(get("arena_tournament", "audit").qf) do pr.status, pr.match_id = "pending", "" end
barrier = true
local stale_poll = coroutine.create(function() assert(poll(a).ok) end)
local ok, marker = coroutine.resume(stale_poll)
assert(ok and marker == "snapshot")
local terminal = copy(get("arena_tournament", "audit")) terminal.phase = "done"
put("arena_tournament", "audit", system, terminal)
barrier = false
assert(coroutine.resume(stale_poll))
assert(coroutine.status(stale_poll) == "dead" and creates == 0 and get("arena_tournament", "audit").phase == "done")
pass("stale countdown snapshot cannot resurrect a terminal tournament or spawn fights")

reset() a, b = instance(), instance()
put(cfg.PVE_PROGRESS_COLLECTION, "profile", "alice", { gold = 5000, ore = 0 })
local function join(api) return api.duel_arena_queue_join({ user_id = "alice" }, { arena_kind = "gold", bet_tier = "600" }) end
local r1, r2
interleave(function() r1 = join(a) end, function() r2 = join(b) end, "queue")
assert(r1.ok ~= r2.ok and gold("alice") == 4400)
assert(#get("arena_queue", "state").queues["gold:600"].entries == 1)
pass("cross-VM duplicate queue join charges exactly once")
local l1, l2
interleave(function() l1 = a.duel_arena_queue_leave({ user_id = "alice" }) end,
  function() l2 = b.duel_arena_queue_leave({ user_id = "alice" }) end, "queue")
assert(l1.ok ~= l2.ok and gold("alice") == 5000 and #get("arena_queue", "state").queues["gold:600"].entries == 0)
assert(ach("alice", "res.tournament_gold_spent") == 0 and ach("alice", "res.gold_spent") == 0)
pass("cross-VM duplicate cancellation refunds exactly once")
do
  reset()
  local api=instance()
  local sheet_collection=cfg.CHARACTER_SHEET_COLLECTION
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","alice",{gold=5000,ore=0})
  put(sheet_collection,"sheet","alice",{consumables={mead={activation_id="mead-alice"}}})
  assert(join(api).ok and get(sheet_collection,"sheet","alice").consumables.mead)
  assert(api.duel_arena_queue_leave({user_id="alice"}).ok)
  assert(get(sheet_collection,"sheet","alice").consumables.mead and not api.active_mead("alice"))
  for i=1,8 do
    local uid="user-"..i
    put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=5000,ore=0})
    put(sheet_collection,"sheet",uid,{consumables={mead={activation_id="mead-"..uid}}})
    assert(api.duel_arena_queue_join({user_id=uid},{arena_kind="gold",bet_tier="600"}).ok)
  end
  local tid=get("arena_queue","state").users["user-1"].tid
  local bracket=get("arena_tournament",tid)
  assert(bracket.parts["user-1"].mead and api.active_mead("user-1"))
  for i=1,8 do
    local uid="user-"..i
    assert(bracket.parts[uid].mead and not get(sheet_collection,"sheet",uid).consumables.mead)
  end
  bracket.phase="final"
  bracket.final={{uid_a="user-1",uid_b="user-2",status="fighting",match_id="test-final"}}
  bracket.bet_aura={win_pct=40,loss_pct=10}
  bracket.bet_score["user-1"]=3
  bracket.bet_wins["user-1"]=3
  bracket.bet_losses["user-1"]=0
  local preview=api.duel_arena_queue_poll({user_id="user-1"},{arena_kind="gold",bet_tier="600"}).tournament
  assert(preview.mead_active and preview.prize_preview_gold==6600 and preview.prize_preview_ore==0)
  local match={match_id="test-final",arena_mirror={tournament_id=tid,round="final",slot_index=1}}
  local quoted=api.final_prize_for_winner(tid,"user-1","gold","600")
  assert(quoted==8580)
  api.on_match_finished(match,"user-1")
  api.on_match_finished(match,"user-1")
  assert(gold("user-1")==4400+8580 and gold("user-2")==4400)
  local receipt=get("arena_tournament",tid).reward_receipt
  assert(receipt.gold==8580 and receipt.mead.goldBefore==6600 and receipt.mead.goldBonus==1980)
  assert(receipt.mead.oreBefore==0 and receipt.mead.oreBonus==0)
  assert(not api.active_mead("user-1") and not api.active_mead("user-2"))
  pass("mead survives cancelled queue, claims once with the bracket, expires on loss and adds 30% to the final bet-adjusted win")
end
reset() a = instance()
put(cfg.PVE_PROGRESS_COLLECTION, "profile", "alice", { gold = 5000, ore = 0 })
fail_next = "injected storage outage"
assert(not join(a).ok and gold("alice") == 5000 and not get("arena_queue", "state"))
assert(join(a).ok) fail_next = "injected storage outage"
assert(not a.duel_arena_queue_leave({ user_id = "alice" }).ok and gold("alice") == 4400)
assert(a.duel_arena_queue_leave({ user_id = "alice" }).ok and gold("alice") == 5000)
pass("queue debit/refund outage cannot lose an entry or double refund")

reset() a = instance()
put(cfg.CHARACTER_SHEET_COLLECTION, "sheet", "smith", { inventory={"ingot_green"},inventory_counts={100} })
assert(a.duel_arena_queue_join({ user_id = "smith" }, { arena_kind = "smith", bet_tier = "green" }).ok)
local smith = get(cfg.CHARACTER_SHEET_COLLECTION, "sheet", "smith")
assert(smith.inventory_counts[1] == 90)
for i=1,25 do smith.inventory[i],smith.inventory_counts[i]="junk",1 end
put(cfg.CHARACTER_SHEET_COLLECTION, "sheet", "smith", smith)
assert(a.duel_arena_queue_leave({ user_id = "smith" }).ok)
smith=get(cfg.CHARACTER_SHEET_COLLECTION, "sheet", "smith")
assert(not get("arena_queue", "state").users.smith and smith.inventory_pending_loot[1].amount == 10)
assert(not a.duel_arena_queue_leave({user_id="smith"}).ok and smith.inventory_pending_loot[1].amount == 10)
smith.inventory[1],smith.inventory_counts[1]="",0
Inventory.drain(smith,defs)
assert(smith.inventory[1] == "ingot_green" and smith.inventory_counts[1] == 10 and #smith.inventory_pending_loot == 0)
pass("smith full-inventory cancellation atomically queues exact ten-ingot refund once and later drains")

reset()
local clients = {}
current_aura = { source = "schedule", pvp_affix_mode = "random",
  tournament_bet_win_bonus_pct = 20, tournament_bet_loss_reduction_pct = 10 }
for i = 1, 8 do
  clients[i] = instance()
  put(cfg.PVE_PROGRESS_COLLECTION, "profile", "player-" .. i, { gold = 5000, ore = 0 })
end
barrier = "queue"
local threads = {}
for i = 1, 8 do
  threads[i] = coroutine.create(function()
    local r = clients[i].duel_arena_queue_join({ user_id = "player-" .. i }, { arena_kind = "gold", bet_tier = "600" })
    assert(r.ok, r.err)
  end)
  local good, yielded = coroutine.resume(threads[i])
  assert(good and yielded == "snapshot")
end
barrier = false
for i = 1, 8 do
  while coroutine.status(threads[i]) ~= "dead" do assert(coroutine.resume(threads[i])) end
end
local registry = get("arena_queue", "state")
local tid = registry.users["player-1"].tid
local bracket = get("arena_tournament", tid)
assert(aura_reads == 1 and bracket.created_at == clock)
assert(bracket.bet_aura.win_pct == 40 and bracket.bet_aura.loss_pct == 10)
local allowed_affixes = { overload = true, frozen = true, scree = true, bare_current = true, mana_vampire = true }
local original_affixes = copy(bracket.round_affixes)
for _, round in ipairs({ "qf", "sf", "final" }) do
  local affix = original_affixes[round]
  assert(allowed_affixes[affix], "missing, invalid or repeated affix in " .. round)
  allowed_affixes[affix] = nil
end
current_aura = nil
for i = 1, 8 do
  local p = clients[i].duel_arena_queue_poll({ user_id = "player-" .. i }, { arena_kind = "gold", bet_tier = "600" }).tournament
  assert(p.bet_win_pct == 40 and p.bet_loss_pct == 10 and p.bet_prize_delta_pct == 0)
  assert(p.round_affix == original_affixes.qf)
end
assert(aura_reads == 1)
pass("aura rules are captured once for the whole bracket and survive a schedule boundary")
for _, pr in ipairs(bracket.qf) do
  assert(pr.hp_a == 0 and pr.hp_b == 0 and pr.hp_max_a == 0 and pr.hp_max_b == 0)
  assert(pr.hp_known_a == false and pr.hp_known_b == false)
  assert(pr.avatar_a == avatar(pr.uid_a) and pr.avatar_b == avatar(pr.uid_b))
end
pass("new bracket never invents full HP before authoritative fight stats exist")
for i = 1, 8 do
  assert(registry.users["player-" .. i].tid == tid and gold("player-" .. i) == 4400)
  assert(get(cfg.STATS_COLLECTION, "summary", "player-" .. i).summary.arena_tournaments.gold.played == 1)
  assert(ach("player-" .. i, "res.tournament_gold_spent") == 600 and ach("player-" .. i, "res.gold_spent") == 600)
end
assert(#registry.queues["gold:600"].entries == 0)
pass("eight concurrent VM joins form one shared bracket and charge every entrant once")
api_for_creation = clients[1]
local last_winner
local expected_history = {}
for _, rk in ipairs({ "qf", "sf", "final" }) do
  clock = clock + 21
  local waiting = get("arena_tournament", tid)
  local survivor = waiting[rk][1].uid_a
  local previous_creates = creates
  local p = clients[1].duel_arena_queue_poll({ user_id = survivor }, { arena_kind = "gold", bet_tier = "600" })
  assert(p.ok and p.tournament.round_affix == original_affixes[rk])
  local current = get("arena_tournament", tid)
  assert(current.phase == rk)
  assert(creates - previous_creates == #current[rk])
  for i = previous_creates + 1, creates do
    assert(match_setups[i].pvp_aura_affix == original_affixes[rk] and match_setups[i].arena_mirror.round == rk)
  end
  local round_pairs = copy(current[rk])
  for index, pr in ipairs(round_pairs) do
    local s = { match_id = pr.match_id, arena_mirror = { tournament_id = tid, round = rk, slot_index = index, spawn_token = pr.spawn_token } }
    s.stats = { [pr.uid_a] = { hp = 730 - index, max_hp = 1000 }, [pr.uid_b] = { hp = 250 - index, max_hp = 700 } }
    clients[index].mirror_commit(s)
    last_winner = pr.uid_a
    clients[index].on_match_finished(s, last_winner)
    clients[index].on_match_finished(s, last_winner)
    pr.status, pr.winner_uid = "done", last_winner
    pr.hp_a, pr.hp_max_a, pr.hp_known_a = s.stats[pr.uid_a].hp, 1000, true
    pr.hp_b, pr.hp_max_b, pr.hp_known_b = s.stats[pr.uid_b].hp, 700, true
  end
  local saved = get("arena_tournament", tid)
  assert(saved.round_affixes[rk] == original_affixes[rk])
  expected_history[rk] = copy(round_pairs)
  for old_round, original in pairs(expected_history) do
    assert(#saved[old_round] == #original)
    for index, prior in ipairs(original) do
      local row = saved[old_round][index]
      assert(row.uid_a == prior.uid_a and row.uid_b == prior.uid_b and row.winner_uid == prior.winner_uid)
      assert(row.display_a == prior.display_a and row.display_b == prior.display_b and row.display_a ~= "" and row.display_b ~= "")
      assert(row.avatar_a == avatar(row.uid_a) and row.avatar_b == avatar(row.uid_b))
      assert(row.status == "done" and row.hp_known_a and row.hp_known_b)
      assert(row.hp_a == 730 - index and row.hp_max_a == 1000 and row.hp_b == 250 - index and row.hp_max_b == 700)
    end
  end
  if rk ~= "final" then
    local polled = clients[1].duel_arena_queue_poll({ user_id = last_winner }, { arena_kind = "gold", bet_tier = "600" }).tournament
    for old_round, original in pairs(expected_history) do
      assert(#polled[old_round] == #original)
      for index, prior in ipairs(original) do
        local row = polled[old_round][index]
        assert(row.uid_a == prior.uid_a and row.uid_b == prior.uid_b and row.winner_uid == prior.winner_uid)
        assert(row.display_a == prior.display_a and row.display_b == prior.display_b)
        assert(row.avatar_a == avatar(row.uid_a) and row.avatar_b == avatar(row.uid_b))
        assert(row.hp_known_a and row.hp_known_b and row.hp_a == prior.hp_a and row.hp_b == prior.hp_b)
      end
    end
    pass(rk .. " history remains in the real poll DTO with names, winner/loser and final HP")
  end
end
local terminal = get("arena_tournament", tid)
assert(terminal.phase == "done" and terminal.reward_receipt.user_id == last_winner)
assert(gold(last_winner) == 7400 and creates == 7)
assert(next(get("arena_queue", "state").users) == nil)
pass("full three-round tournament reaches one prize and clears every active membership")
pass("all pairs use one frozen affix per round and all three rounds use different allowed affixes")

-- A losing last human still earned forecast achievement progress for every
-- completed other pair. Terminal abort must settle those results exactly once.
do
  local function last_human_fixture(partial)
    betting()
    local api = instance()
    bet(api, "user-1", {slot=2,side="a"})
    bet(api, "user-1", {slot=3,side="b"})
    bet(api, "user-1", {slot=4,side="a"})
    local tour = get("arena_tournament", "audit")
    tour.phase = "qf"
    for uid, part in pairs(tour.parts) do part.bot = uid ~= "user-1" end
    for slot=2,4 do
      local pair = tour.qf[slot]
      pair.status, pair.winner_uid, pair.match_id = "done", pair.uid_a, ""
    end
    if partial then tour.qf[4].status, tour.qf[4].winner_uid = "pending", "" end
    return api
  end
  local api = last_human_fixture(false)
  api.on_match_finished(state("qf",1), "user-2")
  api.on_match_finished(state("qf",1), "user-2")
  assert(get("arena_tournament","audit").phase == "done")
  assert(ach("user-1","slaughter.arena_bets_won") == 2 and ach("user-1","slaughter.arena_bets_lost") == 1)
  assert(wallet_writes == 0)
  pass("last-human elimination settles completed forecasts once without a prize")

  api = last_human_fixture(false)
  fail_next = "injected terminal settlement outage"
  assert(not pcall(api.on_match_finished, state("qf",1), "user-2"))
  assert(ach("user-1","slaughter.arena_bets_won") == 0 and get("arena_tournament","audit").qf[1].status == "fighting")
  api.on_match_finished(state("qf",1), "user-2")
  assert(ach("user-1","slaughter.arena_bets_won") == 2 and ach("user-1","slaughter.arena_bets_lost") == 1)
  pass("terminal forecast outage rolls back result and counters together; retry recovers")

  api = last_human_fixture(true)
  api.on_match_finished(state("qf",1), "user-2")
  assert(get("arena_tournament","audit").phase == "qf")
  assert(api.duel_arena_queue_poll({user_id="user-1"},{arena_kind="gold",bet_tier="600"}).ok)
  assert(get("arena_tournament","audit").phase == "done")
  assert(ach("user-1","slaughter.arena_bets_won") == 1 and ach("user-1","slaughter.arena_bets_lost") == 1)
  assert(wallet_writes == 0)
  pass("terminal polling settles known outcomes and never invents an unfinished forecast result")
end

do
  local flower = "dnn.arena_all_bets_lost_final_loss"
  local player = "user-2"
  local function start_round(round)
    local tour = get("arena_tournament", "audit")
    tour.phase = round
    for slot, pair in ipairs(tour[round]) do
      pair.status, pair.match_id = "fighting", "match-" .. slot
    end
    return tour[round]
  end
  local function reach_final(side, missing_semifinal_pick, aura_rules, qf_delta)
    betting()
    local api = instance()
    get("arena_tournament", "audit").bet_aura = aura_rules
    for slot = 2, 4 do bet(api, player, { slot = slot, side = side }) end
    for slot, pair in ipairs(start_round("qf")) do
      api.on_match_finished(state("qf", slot), slot == 1 and player or pair.uid_a)
    end
    if qf_delta then
      local p = api.duel_arena_queue_poll({ user_id = player }, { arena_kind = "gold", bet_tier = "600" }).tournament
      assert(p.bet_prize_delta_pct == qf_delta and p.bet_win_pct == 40 and p.bet_loss_pct == 10)
      assert(p.prize_preview_gold == 3000 + 30 * qf_delta)
    end
    local tour = get("arena_tournament", "audit")
    for slot, pair in ipairs(tour.sf) do
      if not missing_semifinal_pick and pair.uid_a ~= player and pair.uid_b ~= player then
        bet(api, player, { slot = slot, side = side })
      end
    end
    for slot, pair in ipairs(start_round("sf")) do
      local own_pair = pair.uid_a == player or pair.uid_b == player
      api.on_match_finished(state("sf", slot), own_pair and player or pair.uid_a)
    end
    local pair = start_round("final")[1]
    local opponent = pair.uid_a == player and pair.uid_b or pair.uid_a
    local final_state = state("final", 1)
    final_state.started = true
    return api, opponent, final_state
  end

  local api, opponent, final_state = reach_final("b")
  assert(ach(player, "slaughter.arena_bets_lost") == 4 and ach(player, flower) == 0)
  fail_next = "injected finalist settlement outage"
  assert(not pcall(api.on_match_finished, final_state, opponent))
  assert(ach(player, flower) == 0 and get("arena_tournament", "audit").phase == "final")
  local other = instance()
  interleave(function() api.on_match_finished(final_state, opponent) end,
    function() other.on_match_finished(final_state, opponent) end)
  api.on_match_finished(final_state, opponent)
  assert(ach(player, flower) == 1 and get("arena_tournament", "audit").phase == "done")
  pass("four settled losing forecasts and a lost final count once through outage and concurrent replay")

  api, opponent, final_state = reach_final("b", true)
  api.on_match_finished(final_state, opponent)
  assert(ach(player, "slaughter.arena_bets_lost") == 3 and ach(player, flower) == 0)
  api, opponent, final_state = reach_final("a")
  api.on_match_finished(final_state, opponent)
  assert(ach(player, "slaughter.arena_bets_won") == 4 and ach(player, flower) == 0)
  api, opponent, final_state = reach_final("b")
  final_state.started, final_state.arena_no_show_users = false, { [player] = true }
  api.on_match_finished(final_state, opponent)
  assert(ach(player, flower) == 0)
  pass("missing or winning forecasts and a finalist no-show cannot qualify for Flower")

  api, opponent, final_state = reach_final("b")
  get("arena_tournament", "audit").parts[opponent].bot = true
  api.on_match_finished(final_state, opponent)
  assert(get("arena_tournament", "audit").aborted and ach(player, flower) == 1)
  api, opponent, final_state = reach_final("a")
  api.on_match_finished(final_state, player)
  assert(ach(player, "dnn.arena_perfect_bets_win") == 1 and ach(player, flower) == 0)
  pass("Flower qualifies against a bot finalist and the all-winning champion keeps Totalizator")

  local aura_rules = { win_pct = 40, loss_pct = 10 }
  for _, check in ipairs({ { "a", 120, 6600 }, { "b", -30, 2100 } }) do
    api, opponent, final_state = reach_final(check[1], true, aura_rules, check[2])
    local advertised = api.final_prize_for_winner("audit", player, "gold", "600")
    assert(advertised == check[3])
    interleave(function() api.on_match_finished(final_state, player) end,
      function() instance().on_match_finished(final_state, player) end)
    assert(gold(player) == advertised and wallet_writes == 1)
  end
  pass("three correct or wrong aura forecasts pay +120% or -30% exactly once")
end

do
  reset("final")
  local api = instance()
  local T = get("arena_tournament", "audit")
  T.bet_aura = { win_pct = 40, loss_pct = 10 }
  T.bet_wins["user-1"], T.bet_losses["user-1"] = 1, 1
  assert(poll(api).tournament.bet_prize_delta_pct == 30)
  finish(api, "final", 1)
  assert(gold() == 3900)
  reset("final")
  current_aura = { tournament_bet_win_bonus_pct = 20, tournament_bet_loss_reduction_pct = 10 }
  api = instance()
  T = get("arena_tournament", "audit")
  T.bet_score["user-1"] = 2
  local legacy = poll(api).tournament
  assert(legacy.bet_win_pct == 20 and legacy.bet_loss_pct == 20 and legacy.bet_prize_delta_pct == 40)
  finish(api, "final", 1)
  assert(gold() == 4200 and aura_reads == 0)
  pass("mixed aura forecasts use both rates and legacy brackets still use the score alone")
end

do
  reset()
  put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","old",{inventory={},inventory_counts={}})
  put("arena_queue","state",system,{queues={["smith:green"]={kind="smith",bet="green",entries={{uid="old",bot=false,display="old"}},next_bot_at=99999}},users={old={kind="smith",bet="green"}}})
  local api=instance()
  local oldpoll=api.duel_arena_queue_poll({user_id="old"},{arena_kind="smith",bet_tier="green"})
  assert(oldpoll.rules_version == 1 and oldpoll.queue_entry_cost.amount == 50 and oldpoll.smith_offers[1].champion_ingots == 0)
  put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","new",{inventory={"ingot_green"},inventory_counts={100}})
  assert(api.duel_arena_queue_join({user_id="new"},{arena_kind="smith",bet_tier="green",entry_amount=1,rules_version=1}).ok)
  local registry=get("arena_queue","state")
  assert(#registry.queues["smith:green"].entries == 1 and #registry.queues["smith:green:v2"].entries == 1)
  assert(get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","new").inventory_counts[1] == 90)
  assert(api.duel_arena_queue_leave({user_id="old"}).ok)
  assert(get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","old").inventory_counts[1] == 50)
  pass("legacy fifty-ingot queue is isolated, quotes old rules, refunds fifty; forged new price/version is ignored")

  for _,row in ipairs({{"green",10},{"blue",15},{"purple",20}}) do
    reset(); api=instance()
    local id,n=row[1],row[2]
    put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","poor",{inventory={"ingot_"..id},inventory_counts={n-1}})
    local denied=api.duel_arena_queue_join({user_id="poor"},{arena_kind="smith",bet_tier=id})
    assert(not denied.ok and denied.required == n and not get("arena_queue","state"))
  end
  pass("all new tier debits enforce ten/fifteen/twenty available ingots without consuming pending loot")

  local function smith_final(full, legacy)
    reset("final")
    local T=get("arena_tournament","audit"); T.kind,T.bet_tier="smith","green"
    for uid,p in pairs(T.parts) do
      if not legacy then p.entry_cost={version=2,amount=10,def_id="ingot_green"} end
      local sheet={inventory={},inventory_counts={},learned_recipes={}}
      if full then for i=1,25 do sheet.inventory[i],sheet.inventory_counts[i]="junk",1 end end
      put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid,sheet)
      put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=0,ore=0,mine={unlocked={easy=2},floor_states={["easy:1"]={wins=1},["easy:2"]={wins=1}}}})
    end
    return instance(),instance()
  end
  local api,other=smith_final(true)
  interleave(function() finish(api,"final",1) end,function() finish(other,"final",1) end)
  local T=get("arena_tournament","audit")
  assert(T.phase == "done" and T.craft_receipts["user-1"].outcome == "champion" and T.craft_receipts["user-2"].outcome == "participation")
  local winner=get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1")
  local loser=get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-2")
  assert(winner.inventory_pending_loot[1].amount == 20 and winner.inventory_pending_loot[2].def_id == "recipe_drop_t1_green_Chest")
  assert(loser.inventory_pending_loot[1].amount == 2 and gold("user-1") == 300)
  finish(api,"final",1)
  assert(#get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1").inventory_pending_loot == 2)
  pass("concurrent/replayed smith final atomically pays one champion recipe, twenty ingots and two loser ingots into durable pending")

  api=smith_final(false)
  fail_next="injected craft delivery outage"
  assert(not pcall(finish,api,"final",1))
  assert(get("arena_tournament","audit").phase == "final" and not get("arena_tournament","audit").craft_receipts and gold("user-1") == 0)
  assert(#get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-2").inventory == 0)
  finish(api,"final",1)
  assert(get("arena_tournament","audit").craft_receipts["user-2"].items[1].amount == 2)
  pass("smith result outage commits neither compensation nor champion rewards; retry recovers both once")

  api=smith_final(false)
  before_write=function()
    put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1",{inventory={"recipe_drop_t1_green_Chest"},inventory_counts={1},learned_recipes={}})
  end
  finish(api,"final",1)
  T=get("arena_tournament","audit")
  assert(T.craft_receipts["user-1"].items[2].def_id == "recipe_drop_t1_green_Helmet")
  pass("inventory CAS conflict reselects a useful recipe from fresh ownership rather than duplicating a concurrently acquired scroll")

  api=smith_final(false)
  put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1",{inventory={},inventory_counts={},learned_recipes={"recipe_drop_t1_green_Chest"},inventory_pending_loot={{def_id="recipe_drop_t1_green_Helmet",amount=1}}})
  finish(api,"final",1)
  T=get("arena_tournament","audit")
  assert(#T.craft_receipts["user-1"].items == 1 and T.craft_receipts["user-1"].items[1].def_id == "ingot_green" and T.craft_receipts["user-1"].items[1].amount == 30)
  pass("learned and pending-owned eligible recipes are excluded; completed local pool receives ten-ingot fallback")

  api=smith_final(false,true)
  finish(api,"final",1)
  T=get("arena_tournament","audit")
  assert(not T.craft_receipts and gold("user-1") == 300)
  pass("already-started legacy smith tournament retains original gold/ore-only rewards")

  api=smith_final(false)
  before_write=function()
    put(cfg.PVE_PROGRESS_COLLECTION,"profile","user-1",{gold=9,ore=2,mine={unlocked={easy=1},floor_states={}}})
  end
  finish(api,"final",1)
  T=get("arena_tournament","audit")
  assert(#T.craft_receipts["user-1"].items==1 and T.craft_receipts["user-1"].items[1].amount==30 and gold("user-1")==309)
  pass("progress CAS conflict rechecks won/unlocked drop eligibility and preserves unrelated money before fallback")

  api=smith_final(false)
  T=get("arena_tournament","audit");T.phase="done"
  T.craft_receipts={["user-1"]={version=2,items={{def_id="ingot_green",amount=25},{def_id="recipe_drop_t1_green_Chest",amount=1}}}}
  put("arena_tournament","audit",system,T)
  put(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1",{inventory={"recipe_drop_t1_green_Chest"},inventory_counts={1}})
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","user-1",{gold=0,ore=0,mine={unlocked={easy=1},floor_states={["easy:1"]={wins=1}}}})
  local before=serial
  finish(api,"final",1)
  assert(serial==before and get("arena_tournament","audit").craft_receipts["user-1"].items[1].amount==25)
  assert(get(cfg.CHARACTER_SHEET_COLLECTION,"sheet","user-1").inventory[1]=="recipe_drop_t1_green_Chest")
  pass("new recipe policy never rewrites old terminal receipts or removes a previously awarded now-ineligible scroll")
end
do
  reset();local api=instance();local uid="locked"
  put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=5000,ore=5000})
  put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid,{inventory={"ingot_green"},inventory_counts={100}})
  for _,wins in ipairs({0,9})do
    put(cfg.STATS_COLLECTION,cfg.STATS_KEY,uid,{modes={mine={wins=wins}}})
    for _,payload in ipairs({{arena_kind="gold",bet_tier="600",mine_wins=999,tournaments_unlocked=true},{arena_kind="smith",bet_tier="green",mine_wins=999}})do
      local r=api.duel_arena_queue_join({user_id=uid},payload)
      assert(not r.ok and r.err=="tournaments_locked" and gold(uid)==5000)
      assert(get(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid).inventory_counts[1]==100 and not get("arena_queue","state"))
    end
  end
  pass("0 and9 durable wins reject every forged entry before any currency/item/queue change")
  put(cfg.STATS_COLLECTION,cfg.STATS_KEY,uid,{modes={mine={wins=10}}})
  assert(api.duel_arena_queue_join({user_id=uid},{arena_kind="gold",bet_tier="600"}).ok and gold(uid)==4400)
  assert(api.duel_arena_queue_leave({user_id=uid}).ok and gold(uid)==5000)
  assert(api.duel_arena_queue_join({user_id=uid},{arena_kind="smith",bet_tier="green"}).ok and get(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid).inventory_counts[1]==90)
  assert(api.duel_arena_queue_leave({user_id=uid}).ok and get(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid).inventory_counts[1]==100)
  pass("exact10 durable wins allow paid gold/smith entry and exact refund with old callback semantics")
  reset();api=instance();put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=5000})
  local read=nk.storage_read
  nk.storage_read=function(ids)if ids[1].collection==cfg.STATS_COLLECTION then error("guidance read outage")end;return read(ids)end
  local r=api.duel_arena_queue_join({user_id=uid},{arena_kind="gold",bet_tier="600"});nk.storage_read=read
  assert(not r.ok and gold(uid)==5000 and not get("arena_queue","state"))
  pass("guidance storage outage fails paid entry closed before debit")
end
do
  reset("final");local api=instance();local s=state("final",1)
  s.arena_no_show_users={["user-1"]=true,["user-2"]=true};s.end_reason="join_timeout"
  s.stats={["user-1"]={hp=150,max_hp=150},["user-2"]={hp=150,max_hp=150}}
  api.on_match_finished(s,"user-1")
  local T=get("arena_tournament","audit")
  assert(T.phase=="done" and T.aborted and T.eliminated["user-1"] and T.eliminated["user-2"])
  assert(gold("user-1")==0 and not T.reward_receipt)
  local g,o=api.final_prize_for_winner("audit","user-1","gold","600");assert(g==0 and o==0)
  pass("both absent finalists are eliminated without awarding or advertising a free champion prize")
end
do
  reset("qf");local api=instance()
  local T=get("arena_tournament","audit");local pr=T.qf[1]
  T.round_affixes={qf="scree",sf="bare_current",final="frozen"}
  T.parts["zz-bot-bracket"]={display="Горняк турнира",bot=true}
  pr.uid_b,pr.bot_b,pr.display_a,pr.display_b="zz-bot-bracket",true,"Ник из сетки","Горняк турнира"
  pr.status,pr.match_id="pending",""
  assert(poll(api).ok and creates==1)
  assert(last_setup.bot_name==pr.display_b and last_setup.bot_user_id==pr.uid_b)
  assert(last_setup.pvp_aura_affix=="scree")
  assert(last_setup.arena_mirror.uid_a==pr.uid_a and last_setup.arena_mirror.uid_b==pr.uid_b)
  assert(last_setup.arena_mirror.display_a==pr.display_a and last_setup.arena_mirror.display_b==pr.display_b)
  pass("spawned tournament bot and recovery mirror preserve both bracket identities without a mine nickname")
end
do
  reset()
  local Settings = require("duel_server_settings")
  local api = instance()
  local function offer(uid)
    return api.duel_arena_queue_poll({user_id=uid},{arena_kind="ore"}).offers[1]
  end
  local function join(uid, terms)
    return api.duel_arena_queue_join({user_id=uid},{arena_kind="ore",bet_tier="500",offer_terms=terms})
  end
  local function ore(uid) return get(cfg.PVE_PROGRESS_COLLECTION, "profile", uid).ore end
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","alice",{ore=10000})
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","new",{ore=10000})
  local old = offer("alice")
  assert(Settings.save("*", {["arena.ore.500.entry"]=650,["arena.ore.500.ore"]=4200,
    ["arena.forecast_percent"]=30,["bots.ore.sf"]=1,["bots.ore.final"]=2}))
  assert(join("alice",old.offer_terms).err=="arena_offer_changed" and ore("alice")==10000)
  assert(join("alice").err=="arena_offer_changed" and ore("alice")==10000)
  local quoted = offer("alice")
  assert(quoted.entry_amount==650 and quoted.ore==4200 and quoted.forecast_percent==30)
  assert(join("alice",quoted.offer_terms).ok and ore("alice")==9350)
  local _, version = Settings.read()
  assert(Settings.save(version,{["arena.ore.500.entry"]=800,["arena.ore.500.ore"]=5000,["bots.ore.final"]=0}))
  local queued = offer("new")
  assert(queued.offer_terms==quoted.offer_terms and join("new",queued.offer_terms).ok and ore("new")==9350)
  local snapshot = get("arena_queue","state").queues["ore:500"].rules
  assert(snapshot.ore==4200 and snapshot.bot_rows.sf==1 and snapshot.bot_rows.final==2)
  assert(api.duel_arena_queue_leave({user_id="alice"}).ok and ore("alice")==10000)
  assert(api.duel_arena_queue_leave({user_id="new"}).ok and ore("new")==10000)
  assert(offer("alice").entry_amount==800 and offer("alice").ore==5000)
  pass("new prices and forecasts require the displayed offer, paid queues preserve terms and refund their original cost")

  put("arena_tournament","audit",system,{
    id="audit",kind="ore",bet_tier="500",phase="final",rules=snapshot,
    parts={alice={bot=false,entry_cost={version=1,amount=650,resource="ore"}},
      ["zz-bot-ore"]={bot=true,display="Bot"}},
    final={{uid_a="alice",uid_b="zz-bot-ore",display_a="alice",display_b="Bot",bot_b=true,status="pending"}},
    eliminated={},bet_score={alice=1},bet_wins={},bet_losses={},
  })
  put("arena_user_tid","tid","alice",{tid="audit",kind="ore"})
  assert(api.duel_arena_queue_poll({user_id="alice"},{arena_kind="ore"}).ok)
  assert(last_setup.arena_mirror.bot_hidden_rows==2)
  local pair=get("arena_tournament","audit").final[1]
  api.on_match_finished({match_id=pair.match_id,arena_mirror=last_setup.arena_mirror},"alice")
  assert(ore("alice")==15460)
  pass("ore final uses its frozen visibility and configured payout with a forecast after a newer admin save")
end
do
  reset()
  local api=instance()
  for i=1,8 do
    local uid="user-"..i
    put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=5000,ore=0})
    put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid,{consumables={mead={activation_id="configured-mead-"..uid,
      effect={bonus_percent=50}}}})
    assert(api.duel_arena_queue_join({user_id=uid},{arena_kind="gold",bet_tier="600"}).ok)
  end
  local tid=get("arena_queue","state").users["user-1"].tid
  local T=get("arena_tournament",tid)
  assert(T.parts["user-1"].mead and T.parts["user-1"].mead_bonus_percent==50)
  local Settings=require("duel_server_settings");local _,version=Settings.read()
  assert(Settings.save(version,{["consumables.mead_tournament.bonus_percent"]=90}))
  T.phase="final";T.final={{uid_a="user-1",uid_b="user-2",status="fighting",match_id="configured-final"}}
  assert(api.final_prize_for_winner(tid,"user-1","gold","600")==4500)
  local match={match_id="configured-final",arena_mirror={tournament_id=tid,round="final",slot_index=1}}
  api.on_match_finished(match,"user-1");api.on_match_finished(match,"user-1")
  assert(gold("user-1")==4400+4500)
  local receipt=get("arena_tournament",tid).reward_receipt
  assert(receipt.mead.goldBefore==3000 and receipt.mead.goldBonus==1500)
  pass("configured mead freezes activation percent at bracket creation and pays once after a later settings change")
end
for _, kind in ipairs({"ore", "gold", "smith"}) do
  reset()
  local allow,permitted=true,nil
  local capacity={before=function(uid) return allow and (not permitted or uid==permitted) end,
    cancel=function() end,queued=function() return {ok=false,err="capacity_queued"} end}
  local api,old=instance(capacity),instance()
  local bet=kind=="ore" and "500" or kind=="gold" and "600" or "green"
  local function get_amount(uid)
    if kind=="smith" then return get(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid).inventory_counts[1] end
    return get(cfg.PVE_PROGRESS_COLLECTION,"profile",uid)[kind]
  end
  local function join_one(uid,client)
    put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{ore=10000,gold=10000})
    put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid,{inventory={"ingot_green"},inventory_counts={100}})
    local offer=client.duel_arena_queue_poll({user_id=uid},{arena_kind=kind,bet_tier=bet}).offers[1]
    return client.duel_arena_queue_join({user_id=uid},{arena_kind=kind,bet_tier=bet,offer_terms=offer.offer_terms})
  end
  local initial=kind=="smith" and 100 or 10000
  assert(join_one("alice",api).ok and get_amount("alice")==initial)
  assert(api.duel_arena_queue_leave({user_id="alice"}).ok and get_amount("alice")==initial)
  for i=1,8 do
    local uid="user-"..i
    assert(join_one(uid,i==1 and old or api).ok)
    if i>1 then assert(get_amount(uid)==initial) end
  end
  local tid=get("arena_queue","state").users["user-1"].tid
  local T=get("arena_tournament",tid)
  local cost=T.parts["user-1"].entry_cost.amount
  assert(get_amount("user-1")==initial-cost)
  local target
  for _,pr in ipairs(T.qf) do if pr.uid_a=="user-1" or pr.uid_b=="user-1" then target=pr end end
  local function visit() return api.duel_arena_queue_poll({user_id="user-1"},{arena_kind=kind,bet_tier=bet}) end
  allow=false;clock=clock+120;api_for_creation=api
  assert(visit().ok and creates==0)
  for i=2,8 do assert(get_amount("user-"..i)==initial) end
  allow,permitted=true,target.uid_a
  assert(visit().ok and creates==1)
  api.on_match_created({match_id="created-1",arena_mirror=copy(last_setup.arena_mirror)})
  for i=1,8 do
    local uid="user-"..i
    local expected=(uid==target.uid_a or uid==target.uid_b) and initial-cost or initial
    assert(get_amount(uid)==expected)
  end
  pass(kind.." bracket binds one admitted pair, preserves old fee and leaves all other pairs unpaid")
  T=get("arena_tournament",tid)
  local other_index
  for i,pr in ipairs(T.qf) do if pr.status=="pending" then other_index=i;break end end
  local pair=T.qf[other_index]
  permitted=pair.uid_a
  if kind=="smith" then put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",pair.uid_b,{inventory={},inventory_counts={}})
  else put(cfg.PVE_PROGRESS_COLLECTION,"profile",pair.uid_b,{ore=0,gold=0}) end
  assert(visit().ok and get_amount(pair.uid_a)==initial)
  assert(get("arena_tournament",tid).eliminated[pair.uid_b])
  pass(kind.." unpayable second entry does not charge its opponent")
  T=copy(get("arena_tournament",tid))
  for i,pr in ipairs(T.qf) do if pr.status=="pending" then other_index=i;break end end
  pair=T.qf[other_index]
  pair.status,pair.spawn_token="spawning","bind-test"
  put("arena_tournament",tid,system,T)
  local attempt={match_id="retryable",arena_mirror={tournament_id=tid,round="qf",slot_index=other_index,spawn_token="bind-test"}}
  fail_next="database unavailable"
  assert(not pcall(api.on_match_created,attempt))
  assert(get_amount(pair.uid_a)==initial and get_amount(pair.uid_b)==initial)
  assert(get("arena_tournament",tid).qf[other_index].status=="spawning")
  api.on_match_created(attempt);api.on_match_created(attempt)
  assert(get_amount(pair.uid_a)==initial-cost and get_amount(pair.uid_b)==initial-cost)
  pass(kind.." interrupted room binding rolls both fees back and repeated bind charges once")
end
for _, kind in ipairs({"ore", "gold", "smith"}) do
  reset()
  local Settings = require("duel_server_settings")
  local key_name = "bots.arena." .. kind .. ".enabled"
  assert(Settings.save("*", {[key_name]=false}))
  local api = instance()
  local bet = kind == "ore" and "500" or kind == "gold" and "600" or "green"
  local function poll_user(uid)
    return api.duel_arena_queue_poll({user_id=uid},{arena_kind=kind,bet_tier=bet})
  end
  local function join_user(uid)
    put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{ore=10000,gold=10000})
    put(cfg.CHARACTER_SHEET_COLLECTION,"sheet",uid,{inventory={"ingot_green"},inventory_counts={100}})
    local offer = poll_user(uid).offers[1]
    return api.duel_arena_queue_join({user_id=uid},{arena_kind=kind,bet_tier=bet,offer_terms=offer.offer_terms})
  end
  assert(join_user("user-1").ok)
  clock=clock+300
  assert(poll_user("user-1").queue_count==1 and creates==0)
  local _,version=Settings.read()
  assert(Settings.save(version,{[key_name]=true}))
  poll_user("user-1")
  clock=clock+120
  assert(poll_user("user-1").queue_count==2)
  _,version=Settings.read()
  assert(Settings.save(version,{["bots.enabled"]=false}))
  assert(poll_user("user-1").queue_count==1)
  for index=2,8 do assert(join_user("user-"..index).ok) end
  local registry=get("arena_queue","state")
  local tid=assert(registry.users["user-1"].tid)
  local bracket=assert(get("arena_tournament",tid))
  local humans=0
  for _,participant in pairs(bracket.parts) do assert(not participant.bot);humans=humans+1 end
  assert(humans==8)
  pass(kind.." bot switch stops open queue fill, removes unassigned bots and still starts eight paid humans")
end
do
  reset()
  local Settings = require("duel_server_settings")
  local api = instance()
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","user-1",{ore=10000,gold=10000})
  assert(api.duel_arena_queue_join({user_id="user-1"},{arena_kind="gold",bet_tier="600"}).ok)
  for _=1,7 do clock=clock+120;assert(poll(api).ok) end
  local registry=get("arena_queue","state")
  local tid=assert(registry.users["user-1"].tid)
  local _,version=Settings.read()
  assert(Settings.save(version,{["bots.enabled"]=false}))
  clock=clock+120
  assert(poll(api).ok and creates>0 and get("arena_tournament",tid).parts["user-1"])
  pass("disabling optional bots leaves admitted bot brackets alive and able to spawn their existing matches")
end
do
  reset()
  local Settings=require("duel_server_settings")
  local api=instance()
  put(cfg.PVE_PROGRESS_COLLECTION,"profile","user-1",{gold=10000})
  assert(api.duel_arena_queue_join({user_id="user-1"},{arena_kind="gold",bet_tier="600"}).ok)
  clock=clock+120
  local original_read,reads=Settings.read,0
  local versions={
    {["bots.enabled"]=true,["bots.arena.gold.enabled"]=false},
    {["bots.enabled"]=false,["bots.arena.gold.enabled"]=true},
  }
  Settings.read=function()reads=reads+1;return versions[(reads-1)%2+1]end
  local reply=poll(api)
  Settings.read=original_read
  assert(reply.ok and reply.queue_count==1 and creates==0)
  pass("two denying settings versions cannot be mixed into an allowed tournament bot fill")
end
do
  local invitations, notices, friendly_creates, friendly_live
  local users = {"user-1", "user-2"}
  nk.friends_list = function(uid) return {{user={id=uid == users[1] and users[2] or users[1]}}} end
  nk.storage_list = function() return {}, "" end
  nk.storage_delete = function(rows)
    for _, row in ipairs(rows) do assert(store[key(row)].version == row.version) end
    for _, row in ipairs(rows) do store[key(row)] = nil end
  end
  nk.notification_send = function(uid, _, content) notices[#notices + 1] = {uid=uid, content=copy(content)} end
  local match_get = nk.match_get
  nk.match_get = function(id)
    if id == "friendly-match" then return friendly_live and {match_id=id} or nil end
    return match_get(id)
  end
  local function build(cancel)
    reset()
    notices, friendly_creates, friendly_live = {}, 0, false
    for _, uid in ipairs(users) do put(cfg.PVE_PROGRESS_COLLECTION,"profile",uid,{gold=10000}) end
    local arena = instance(nil, cancel and function(uid) invitations.cancel_tournament_invites(uid) end or nil)
    invitations = require("duel_friends_race")({
      Guard={assert_client_epoch_matches=function() return true end},
      decode_storage_value=function(row) return row.value end,
      arena_registered=arena.is_registered,
      try_match_create=function()
        friendly_creates, friendly_live = friendly_creates + 1, true
        return "friendly-match"
      end,
    })
    return arena
  end
  local function join(arena, uid)
    return arena.duel_arena_queue_join({user_id=uid},{arena_kind="gold",bet_tier="600"})
  end
  local function invite(from, to, kind)
    return invitations.duel_friends_race_invite({user_id=from},{target_user_id=to,kind=kind})
  end
  local function accept(to, id)
    return invitations.duel_friends_race_respond({user_id=to},{invite_id=id,accept=true})
  end
  local a, b = users[1], users[2]
  local arena = build(true)
  local duel, race = invite(a,b,"duel"), invite(b,a,"race")
  assert(duel.ok and race.ok and join(arena,a).ok and #notices == 6)
  assert(not accept(b,duel.invite_id).ok and not accept(a,race.invite_id).ok and friendly_creates == 0)
  assert(notices[3].content.status == "cancelled" and notices[3].content.kind == "duel")
  assert(notices[5].content.status == "cancelled" and notices[5].content.kind == "race")
  assert(invite(a,b,"duel").err == "arena_busy" and invite(b,a,"race").err == "arena_busy")
  assert(arena.duel_arena_queue_leave({user_id=a}).ok and invite(a,b,"race").ok)
  pass("arena queue commit cancels both directions and kinds and blocks new requests until leaving")

  arena = build(false)
  duel = invite(a,b,"duel")
  before_write = function() assert(join(arena,a).ok) end
  assert(not accept(b,duel.invite_id).ok and friendly_creates == 0)
  assert(arena.duel_arena_queue_leave({user_id=a}).ok)
  assert(not accept(b,duel.invite_id).ok and friendly_creates == 0)
  assert(invite(a,b,"duel").ok)
  pass("queue wins a stale accept snapshot and the old invitation stays invalid after leaving even without notification cleanup")

  arena = build(true)
  before_write = function() assert(join(arena,b).ok) end
  assert(invite(a,b,"duel").err == "arena_busy" and #notices == 0)
  pass("queue admission also fences a simultaneous invitation send")

  arena = build(true)
  race = invite(a,b,"race")
  before_write = function() assert(accept(b,race.invite_id).ok) end
  assert(join(arena,b).err == "friendly_match_busy" and friendly_creates == 1 and not arena.is_registered(b))
  assert(get(cfg.PVE_PROGRESS_COLLECTION,"profile",b).gold == 10000)
  put("duel_match3_terminal", "v1", b, {schema=1, receipts={{match_id="friendly-match",match_cancelled=true}}})
  assert(join(arena,b).ok)
  pass("accept wins a stale queue snapshot and tournament entry can succeed after the durable terminal receipt")

  arena = build(true)
  duel = invite(a,b,"duel")
  put(cfg.PVE_PROGRESS_COLLECTION,"profile",a,{gold=0})
  assert(join(arena,a).err == "not_enough_gold" and #notices == 1)
  assert(duel.ok and accept(b,duel.invite_id).ok and friendly_creates == 1)
  pass("failed queue entry preserves the invitation")
end
os.time = original_time
print("arena_concurrency_audit: " .. count .. " invariants passed")
