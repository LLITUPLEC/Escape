-- Operators may change future activations. Active effects keep their immutable
-- server snapshot, including after a restart or a later balance change.
local gameplay_ok, Gameplay = pcall(require,"modules.duel_server_settings_gameplay")
if not gameplay_ok then Gameplay=require("duel_server_settings_gameplay") end
local M = {
  SCHEMA = 1, BOUNTY_SECONDS = 3600, FRENZY_SECONDS = 1200, MEAD_BONUS_PERCENT = 30,
  FRENZY = "scroll_pve_frenzy", MEAD = "mead_tournament", AVICENNA = "avicenna_postulates",
}
M.DEFS = {
  elixir_assault = { damage = 1.20, armor = 0.85, healing = 1, crit = 0 },
  elixir_stone = { damage = 0.90, armor = 1.20, healing = 1, crit = 0 },
  elixir_gambit = { damage = 1, armor = 1, healing = 0.50, crit = 0.10 },
  scroll_pve_bounty = { bounty = 1.50 },
  scroll_pve_frenzy = { crit = 0.85, turn_seconds = 5 },
  mead_tournament = { tournament = true },
  avicenna_postulates = { healing_add = 1000, pve_only = true },
}
local IDS={"elixir_assault","elixir_stone","elixir_gambit","scroll_pve_bounty","scroll_pve_frenzy","mead_tournament","avicenna_postulates"}
local NUMERIC_FIELDS={"damage","armor","healing","crit","healing_add","bounty","turn_seconds","seconds","bonus_percent"}
local LIMITS={damage={0,10},armor={0,10},healing={0,10},crit={0,1},healing_add={0,1000000},bounty={0,10},
  turn_seconds={1,300},seconds={1,604800},bonus_percent={0,1000}}
local function legacy(id)
  local result={}
  for key,value in pairs(M.DEFS[id] or {}) do result[key]=value end
  if id=="scroll_pve_bounty" then result.seconds=M.BOUNTY_SECONDS end
  if id==M.FRENZY then result.seconds=M.FRENZY_SECONDS end
  if id==M.MEAD then result.bonus_percent=M.MEAD_BONUS_PERCENT end
  return result
end
function M.rule(id,values)
  if not M.DEFS[id] then return nil end
  local result=legacy(id)
  values=values or Gameplay.snapshot()
  for _,key in ipairs(NUMERIC_FIELDS) do
    if result[key]~=nil then result[key]=Gameplay.number(values,"consumables."..id.."."..key,result[key]) end
  end
  return result
end
function M.terms(rule)
  local parts={"1"}
  for _,key in ipairs(NUMERIC_FIELDS) do parts[#parts+1]=tostring(rule[key] or 0) end
  return table.concat(parts,":")
end
function M.legacy_terms(id) return M.terms(legacy(id)) end
function M.rules(values)
  values=values or Gameplay.snapshot()
  local result={}
  for _,id in ipairs(IDS) do
    local rule=M.rule(id,values)
    rule.item_id=id;rule.terms=M.terms(rule)
    result[#result+1]=rule
  end
  return result
end
function M.description(id,rule)
  rule=rule or M.rule(id)
  local function n(value) return string.format("%.4g",value) end
  if id=="scroll_pve_bounty" then return "Золото и руда PvE ×"..n(rule.bounty).." на "..rule.seconds.." с." end
  if id==M.FRENZY then return "На "..rule.seconds.." с в PvE: крит +"..n(rule.crit*100).." п.п., ваш ход — до "..rule.turn_seconds.." с." end
  if id==M.MEAD then return "Награда за победу в следующем турнире +"..rule.bonus_percent.."% после прогнозов. При поражении действие заканчивается." end
  if id==M.AVICENNA then return "Лечение +"..rule.healing_add.." в следующем бою PvE. Несовместимо со Свитком бешенства." end
  local parts={}
  for _,field in ipairs({{"damage","Урон"},{"armor","Броня"},{"healing","Лечение"}}) do
    local value=(rule[field[1]] or 1)-1
    if math.abs(value)>.000001 then parts[#parts+1]=field[2].." "..(value>=0 and "+" or "−")..n(math.abs(value)*100).."%" end
  end
  if (rule.crit or 0)>0 then parts[#parts+1]="Крит +"..n(rule.crit*100).." п.п." end
  if #parts==0 then parts[1]="Характеристики без изменений" end
  return table.concat(parts,", ")..". Один бой PvE или Pro."
end
-- Protected records from the earlier release did not carry a snapshot. They
-- retain exactly the original effect rather than adopting today's settings.
local function saved_effect(id,input)
  local result=legacy(id)
  if type(input)~="table" then return result end
  for _,key in ipairs(NUMERIC_FIELDS) do
    if result[key]~=nil then
      local n=input[key];local range=LIMITS[key]
      if type(n)~="number" or n~=n or n<range[1] or n>range[2] then return legacy(id) end
      if (key=="seconds" or key=="turn_seconds" or key=="healing_add" or key=="bonus_percent") and n~=math.floor(n) then return legacy(id) end
      result[key]=n
    end
  end
  return result
end
function M.is_elixir(id)
  return M.DEFS[id] ~= nil and id ~= "scroll_pve_bounty" and id ~= M.FRENZY and id ~= M.MEAD
end
function M.eligible(state)
  if type(state) ~= "table" or state.arena_mirror ~= nil or state.arena_pvp_style == true
      or state.pvp_race == true or (state.pve_run and state.pve_run.arena_suppress_all) then return false end
  return state.mode == "pve" or (state.mode == "pvp" and state.pvp_pro == true)
end
local function valid_activation(value)
  return type(value) == "table" and type(value.activation_id) == "string" and value.activation_id ~= ""
end

local function timed(value,id)
  if not valid_activation(value) then return nil end
  local started = math.max(0, math.floor(tonumber(value.started_at) or 0))
  local ends = math.max(0, math.floor(tonumber(value.ends_at) or 0))
  local effect=saved_effect(id,value.effect)
  if ends == started + effect.seconds then
    return { activation_id = value.activation_id, started_at = started, ends_at = ends,effect=effect }
  end
end

function M.active(value, now)
  now = tonumber(now) or 0
  return type(value) == "table" and now >= (tonumber(value.started_at) or math.huge)
    and now < (tonumber(value.ends_at) or 0)
end

function M.normalize(sheet)
  local input = type(sheet.consumables) == "table" and sheet.consumables or {}
  local value = { schema = 1 }
  if input.use_ledger~=nil then
    local ledger=input.use_ledger
    assert(type(ledger)=="table" and type(ledger.last_seq)=="number" and ledger.last_seq>=0 and ledger.last_seq==math.floor(ledger.last_seq)
      and ledger.last_seq<9007199254740991 and type(ledger.receipts)=="table","invalid_consumable_ledger")
    value.use_ledger={schema=1,last_seq=ledger.last_seq,receipts={}}
    for i=1,math.min(4,#ledger.receipts) do value.use_ledger.receipts[i]=ledger.receipts[i] end
  end
  local arm = input.armed
  if valid_activation(arm) and M.is_elixir(arm.item_id) then
    value.armed = { item_id=arm.item_id, activation_id=arm.activation_id, armed_at=math.max(0,math.floor(tonumber(arm.armed_at) or 0)),
      effect=saved_effect(arm.item_id,arm.effect) }
  end
  value.bounty = timed(input.bounty,"scroll_pve_bounty")
  value.frenzy = timed(input.frenzy,M.FRENZY)
  if valid_activation(input.mead) then
    value.mead = { activation_id = input.mead.activation_id,effect=saved_effect(M.MEAD,input.mead.effect) }
  end
  sheet.consumables = value
  return value
end
function M.apply(actor, receipt)
  if type(actor) ~= "table" then return end
  local id = receipt and receipt.item_id or ""
  local def = M.is_elixir(id) and saved_effect(id,receipt and receipt.effect) or nil
  actor.consumable_id = def and id or ""
  actor.consumable_damage_mult = def and def.damage or 1
  actor.consumable_armor_mult = def and def.armor or 1
  actor.consumable_healing_mult = def and def.healing or 1
  actor.consumable_healing_add = def and def.healing_add or 0
  actor.consumable_crit_add = def and def.crit or 0
  actor.consumable_frenzy = receipt and receipt.frenzy
end
function M.damage(raw, actor) return math.max(0,math.floor((tonumber(raw) or 0)*(tonumber(actor and actor.consumable_damage_mult) or 1)+.5)) end
function M.armor(raw, actor) return math.max(0,math.floor((tonumber(raw) or 0)*(tonumber(actor and actor.consumable_armor_mult) or 1)+.5)) end
function M.healing(raw, actor)
  return math.max(0, math.floor(((tonumber(raw) or 0) + (tonumber(actor and actor.consumable_healing_add) or 0))
    * (tonumber(actor and actor.consumable_healing_mult) or 1)))
end
function M.crit_add(actor)
  local frenzy = actor and actor.consumable_frenzy
  local bonus = frenzy and M.active(frenzy, os.time()) and saved_effect(M.FRENZY,frenzy.effect).crit or 0
  return (tonumber(actor and actor.consumable_crit_add) or 0) + bonus
end
function M.crit(raw, actor)
  return math.max(0, math.min(1, (tonumber(raw) or 0) + M.crit_add(actor)))
end
function M.display_id(actor)
  if actor and actor.consumable_frenzy and M.active(actor.consumable_frenzy, os.time()) then
    return M.FRENZY
  end
  return actor and actor.consumable_id or ""
end
function M.turn_seconds(base, actor)
  if actor and actor.consumable_frenzy and M.active(actor.consumable_frenzy, os.time()) then
    return math.min(base,saved_effect(M.FRENZY,actor.consumable_frenzy.effect).turn_seconds)
  end
  return base
end
function M.claim_mead(sheet)
  local value = M.normalize(sheet)
  if not value.mead then return false end
  local percent=value.mead.effect.bonus_percent
  value.mead = nil
  return true,percent
end
function M.mead_reward(amount,percent)
  percent=tonumber(percent) or M.MEAD_BONUS_PERCENT
  return math.floor((amount * (100 + math.max(0,math.min(1000,percent))) + 50) / 100)
end
function M.bounty_multiplier(snapshot, now)
  return M.active(snapshot, now) and saved_effect("scroll_pve_bounty",snapshot.effect).bounty or 1
end
function M.currency_multiplier(snapshot, now, aura_multiplier)
  return math.max(1,tonumber(aura_multiplier) or 1,M.bounty_multiplier(snapshot,now))
end
return M
