local nk = require("nakama")
local inventory_ok, Inventory = pcall(require, "modules.duel_match3_inventory")
if not inventory_ok then Inventory = require("duel_match3_inventory") end
local guidance_ok, Guidance = pcall(require, "modules.duel_player_guidance")
if not guidance_ok then Guidance = require("duel_player_guidance") end
local quote_ok, WorkshopQuote = pcall(require, "modules.duel_workshop_quote")
if not quote_ok then WorkshopQuote = require("duel_workshop_quote") end
local resources_ok, ResourceMedals = pcall(require, "modules.duel_resource_medals")
if not resources_ok then ResourceMedals = require("duel_resource_medals") end
local boosts_ok, WorkshopBoosts = pcall(require, "modules.duel_workshop_boosts")
if not boosts_ok then WorkshopBoosts = require("duel_workshop_boosts") end
local gameplay_ok, Gameplay = pcall(require,"modules.duel_server_settings_gameplay")
if not gameplay_ok then Gameplay=require("duel_server_settings_gameplay") end
local promotion_ok, TierPromotion = pcall(require, "modules.duel_equipment_tier_promotion")
if not promotion_ok then TierPromotion = require("duel_equipment_tier_promotion") end
local PROMOTION_RECEIPTS = "duel_equipment_promotion_receipts"

--- Character / workshop / resources RPCs (вынесено из duel_match3.lua из‑за лимита локалей).
return function(deps)
  local CFG = deps.CFG
  local Guard = deps.Guard
  local EQUIP_ORDER = deps.EQUIP_ORDER
  local equipment_slot_count = EQUIP_ORDER and #EQUIP_ORDER or 8
  local read_character_sheet = deps.read_character_sheet
  local write_character_sheet = deps.write_character_sheet
  local ensure_sheet_inventory_counts = deps.ensure_sheet_inventory_counts
  local ensure_character_sheet_initialized = deps.ensure_character_sheet_initialized
  local ensure_sheet_workshop = deps.ensure_sheet_workshop
  local get_merged_item_defs = deps.get_merged_item_defs
  local item_def_is_equipment = deps.item_def_is_equipment
  local item_def_is_recipe = deps.item_def_is_recipe
  local item_max_stack = deps.item_max_stack
  local encode_character_ok_response = deps.encode_character_ok_response
  local sheet_has_learned = deps.sheet_has_learned
  local sheet_has_learned_for_craft = deps.sheet_has_learned_for_craft
  local workshop_craft_cost_from_def = deps.workshop_craft_cost_from_def
  local workshop_has_legendary_fodder = deps.workshop_has_legendary_fodder
  local workshop_consume_legendary_fodder = deps.workshop_consume_legendary_fodder
  local workshop_has_quality_fodder = deps.workshop_has_quality_fodder
  local workshop_consume_quality_fodder = deps.workshop_consume_quality_fodder
  local workshop_has_exact_item_fodder = deps.workshop_has_exact_item_fodder
  local workshop_consume_exact_item_fodder = deps.workshop_consume_exact_item_fodder
  local workshop_craft_duration_seconds = deps.workshop_craft_duration_seconds
  local inventory_count_def = deps.inventory_count_def
  local inventory_try_add = deps.inventory_try_add
  local inventory_remove_def_total = deps.inventory_remove_def_total
  local inventory_can_fit = deps.inventory_can_fit
  local read_pve_progress = deps.read_pve_progress
  local write_pve_progress = deps.write_pve_progress
  local build_resource_payload = deps.build_resource_payload
  local build_progression_payload_auto = deps.build_progression_payload_auto
  local pve_energy_max_for_user = deps.pve_energy_max_for_user
  local empty_key_items = deps.empty_key_items

  local function commit_sheet(uid, sheet, progress, version, extra_write)
    if progress == nil then progress, version = read_pve_progress(uid) end
    local defs = get_merged_item_defs()
    Inventory.drain(sheet, defs)
    Inventory.sync_resource_counters(sheet, progress, defs)
    write_character_sheet(uid, sheet, progress, version, extra_write)
  end

  local M = {}

  function M.duel_character_item_move(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    local op = tostring(p.op or "")
    local sheet = read_character_sheet(user_id)
    ensure_sheet_inventory_counts(sheet)
    local defs = get_merged_item_defs()

    local function json_fail(err)
      return nk.json_encode({ ok = false, err = err })
    end

    local starter_write
    if op == "inv_to_equip" then
      local inv_index = tonumber(p.inv_index)
      local slot_index = tonumber(p.slot_index)
      if inv_index == nil or slot_index == nil then return json_fail("bad_indices") end
      inv_index = math.floor(inv_index)
      slot_index = math.floor(slot_index)
      if inv_index < 0 or inv_index >= Inventory.capacity(sheet) then return json_fail("bad_inv_index") end
      if slot_index < 0 or slot_index >= equipment_slot_count then return json_fail("bad_slot_index") end
      local i = inv_index + 1
      local s = slot_index + 1
      local item = sheet.inventory[i]
      local cnt = tonumber(sheet.inventory_counts[i]) or 0
      if item == nil or item == "" or cnt < 1 then return json_fail("empty_source") end
      local def = defs[item]
      if def == nil then return json_fail("unknown_item") end
      if not item_def_is_equipment(def) then return json_fail("not_equipment") end
      if def.slot ~= EQUIP_ORDER[s] then return json_fail("wrong_slot") end
      local cur = sheet.equipment[s] or ""
      sheet.inventory[i] = cur
      if cur ~= nil and cur ~= "" then
        sheet.inventory_counts[i] = 1
      else
        sheet.inventory_counts[i] = 0
      end
      sheet.equipment[s] = item
      starter_write=Guidance.starter_action_write(user_id,"equip",item)
    elseif op == "equip_to_inv" then
      local slot_index = tonumber(p.slot_index)
      local inv_index = tonumber(p.inv_index)
      if inv_index == nil or slot_index == nil then return json_fail("bad_indices") end
      inv_index = math.floor(inv_index)
      slot_index = math.floor(slot_index)
      if inv_index < 0 or inv_index >= Inventory.capacity(sheet) then return json_fail("bad_inv_index") end
      if slot_index < 0 or slot_index >= equipment_slot_count then return json_fail("bad_slot_index") end
      local i = inv_index + 1
      local s = slot_index + 1
      local item = sheet.equipment[s]
      if item == nil or item == "" then return json_fail("empty_source") end
      local cur_inv = sheet.inventory[i] or ""
      if cur_inv == "" then
        sheet.equipment[s] = ""
        sheet.inventory[i] = item
        sheet.inventory_counts[i] = 1
      else
        local def_inv = defs[cur_inv]
        if def_inv == nil then return json_fail("unknown_item") end
        if not item_def_is_equipment(def_inv) then return json_fail("cannot_swap") end
        if def_inv.slot ~= EQUIP_ORDER[s] then return json_fail("cannot_swap") end
        sheet.equipment[s] = cur_inv
        sheet.inventory[i] = item
        sheet.inventory_counts[i] = 1
        starter_write=Guidance.starter_action_write(user_id,"equip",cur_inv)
      end
    elseif op == "inv_swap" then
      local a = tonumber(p.inv_a)
      local b = tonumber(p.inv_b)
      if a == nil or b == nil then return json_fail("bad_indices") end
      a = math.floor(a)
      b = math.floor(b)
      if a < 0 or a >= Inventory.capacity(sheet) or b < 0 or b >= Inventory.capacity(sheet) then return json_fail("bad_inv_index") end
      if a ~= b then
        local ia, ib = a + 1, b + 1
        local id_a = sheet.inventory[ia] or ""
        local id_b = sheet.inventory[ib] or ""
        local ca = tonumber(sheet.inventory_counts[ia]) or 0
        local cb = tonumber(sheet.inventory_counts[ib]) or 0
        -- Одинаковый стакаемый предмет → слияние в цель (до max_stack), иначе обмен.
        if id_a ~= "" and id_a == id_b and ca > 0 and cb > 0 then
          local max_s = item_max_stack(defs[id_a])
          if max_s > 1 then
            local space = max_s - cb
            if space > 0 then
              local move = math.min(space, ca)
              cb = cb + move
              ca = ca - move
              sheet.inventory_counts[ib] = cb
              if ca <= 0 then
                sheet.inventory[ia] = ""
                sheet.inventory_counts[ia] = 0
              else
                sheet.inventory_counts[ia] = ca
              end
            else
              -- Цель уже полная — обычный swap.
              sheet.inventory[ia], sheet.inventory[ib] = id_b, id_a
              sheet.inventory_counts[ia], sheet.inventory_counts[ib] = cb, ca
            end
          else
            sheet.inventory[ia], sheet.inventory[ib] = id_b, id_a
            sheet.inventory_counts[ia], sheet.inventory_counts[ib] = cb, ca
          end
        else
          sheet.inventory[ia], sheet.inventory[ib] = id_b, id_a
          sheet.inventory_counts[ia], sheet.inventory_counts[ib] = cb, ca
        end
      end
    elseif op == "equip_swap" then
      local a = tonumber(p.slot_a)
      local b = tonumber(p.slot_b)
      if a == nil or b == nil then return json_fail("bad_indices") end
      a = math.floor(a)
      b = math.floor(b)
      if a < 0 or a >= equipment_slot_count or b < 0 or b >= equipment_slot_count then return json_fail("bad_slot_index") end
      if a ~= b then
        local sa, sb = a + 1, b + 1
        local item_a = sheet.equipment[sa] or ""
        local item_b = sheet.equipment[sb] or ""
        -- Каждый предмет может лежать только в своём слоте (как inv_to_equip).
        if item_a ~= "" then
          local def_a = defs[item_a]
          if def_a == nil then return json_fail("unknown_item") end
          if not item_def_is_equipment(def_a) then return json_fail("not_equipment") end
          if def_a.slot ~= EQUIP_ORDER[sb] then return json_fail("wrong_slot") end
        end
        if item_b ~= "" then
          local def_b = defs[item_b]
          if def_b == nil then return json_fail("unknown_item") end
          if not item_def_is_equipment(def_b) then return json_fail("not_equipment") end
          if def_b.slot ~= EQUIP_ORDER[sa] then return json_fail("wrong_slot") end
        end
        sheet.equipment[sa], sheet.equipment[sb] = item_b, item_a
      end
    else
      return json_fail("unknown_op")
    end

    commit_sheet(user_id, sheet, nil, nil, starter_write)

    local progress = read_pve_progress(user_id)
    return encode_character_ok_response(sheet, progress, user_id)
  end)

  if not ok then
    nk.logger_error("duel_character_item_move: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_character_get(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    -- Opening a fresh profile also recovers queued item delivery when space is
    -- available; no timer, extra per-move RPC or client-supplied loot is needed.
    for attempt = 1, 4 do
      local progress, version = read_pve_progress(user_id)
      local sheet = read_character_sheet(user_id)
      Inventory.normalize(sheet)
      local drained = Inventory.drain(sheet, get_merged_item_defs and get_merged_item_defs() or {})
      if drained.delivered == 0 then return encode_character_ok_response(sheet, progress, user_id) end
      local written = pcall(commit_sheet, user_id, sheet, progress, version)
      if written then return encode_character_ok_response(sheet, progress, user_id) end
    end
    return nk.json_encode({ ok = false, err = "storage_conflict_retry" })
  end)

  if not ok then
    nk.logger_error("duel_character_get: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_character_recipe_learn(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    local inv_index = tonumber(p.inv_index)
    if inv_index == nil then
      return nk.json_encode({ ok = false, err = "bad_indices" })
    end
    inv_index = math.floor(inv_index)
    local sheet = read_character_sheet(user_id)
    ensure_sheet_inventory_counts(sheet)
    if inv_index < 0 or inv_index >= Inventory.capacity(sheet) then
      return nk.json_encode({ ok = false, err = "bad_inv_index" })
    end
    local defs = get_merged_item_defs()
    local i = inv_index + 1
    local item_id = sheet.inventory[i] or ""
    local cnt = tonumber(sheet.inventory_counts[i]) or 0
    if item_id == "" or cnt < 1 then
      return nk.json_encode({ ok = false, err = "empty_source" })
    end

    local def = defs[item_id]
    if def == nil then
      return nk.json_encode({ ok = false, err = "unknown_item" })
    end
    if not item_def_is_recipe(def) then
      return nk.json_encode({ ok = false, err = "not_recipe" })
    end

    local lr = sheet.learned_recipes or {}
    for j = 1, #lr do
      if lr[j] == item_id then
        return nk.json_encode({ ok = false, err = "already_learned" })
      end
    end

    cnt = cnt - 1
    if cnt <= 0 then
      sheet.inventory[i] = ""
      sheet.inventory_counts[i] = 0
    else
      sheet.inventory_counts[i] = cnt
    end

    lr[#lr + 1] = item_id
    sheet.learned_recipes = lr
    commit_sheet(user_id, sheet)

    local progress = read_pve_progress(user_id)
    return encode_character_ok_response(sheet, progress, user_id)
  end)

  if not ok then
    nk.logger_error("duel_character_recipe_learn: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  local function item_sale_unit_price(def, item_id)
    local sp = tonumber(def and def.sale_price)
    if sp ~= nil then
      return math.max(0, math.floor(sp))
    end
    local kind = tostring(def and def.kind or "")
    local id = tostring(item_id or "")
    if kind == "material" or string.find(id, "^ingot_", 1, false) then
      return 20
    end
    return 100
  end

  local function encode_sale(sheet, progress, uid, receipt, replayed)
    local encoded = encode_character_ok_response(sheet, progress, uid)
    local ok, decoded = pcall(nk.json_decode, encoded)
    if ok and type(decoded) == "table" and decoded.ok == true then
      decoded.sold_item_id, decoded.sold_count, decoded.gold_gained = receipt.sold_item_id, receipt.sold_count, receipt.gold_gained
      decoded.sale_replayed = replayed == true
      return nk.json_encode(decoded)
    end
    return encoded
  end

  --- Existing clients without both fields retain the legacy index-based sale.
  --- New confirmations include {expected_def_id,request_id}; their receipt shares
  --- the item deletion, queued-loot delivery and wallet CAS transaction.
  function M.duel_character_item_sell(ctx, payload)
    local ok, result = pcall(function()
      local uid = ctx and ctx.user_id or ""
      if uid == "" then return nk.json_encode({ ok = false, err = "unauthorized" }) end
      local epoch_ok, epoch_err = Guard.assert_client_epoch_matches(uid, payload)
      if not epoch_ok then return nk.json_encode({ ok = false, err = epoch_err }) end
      local p = payload and payload ~= "" and nk.json_decode(payload) or {}
      if type(p) ~= "table" then return nk.json_encode({ ok = false, err = "bad_payload" }) end
      local modern = p.request_id ~= nil or p.expected_def_id ~= nil
      if modern and (type(p.request_id) ~= "string" or #p.request_id < 8 or #p.request_id > 80
          or not p.request_id:match("^[%w_%-]+$") or type(p.expected_def_id) ~= "string"
          or p.expected_def_id == "" or #p.expected_def_id > 128) then
        return nk.json_encode({ ok = false, err = "bad_sale_request" })
      end
      local source = tostring(p.source or "inventory")
      if source ~= "inventory" and source ~= "equipment" then return nk.json_encode({ ok = false, err = "bad_source" }) end
      local index
      if source == "inventory" then index = tonumber(p.inv_index) else index = tonumber(p.slot_index) end
      if not index or index ~= index or index == math.huge or index == -math.huge then return nk.json_encode({ ok = false, err = "bad_indices" }) end
      if modern and index ~= math.floor(index) then return nk.json_encode({ ok = false, err = "bad_indices" }) end
      index = math.floor(index)
      for attempt = 1, modern and 4 or 1 do
        local sheet = read_character_sheet(uid)
        ensure_sheet_inventory_counts(sheet)
        Inventory.normalize(sheet)
        if index < 0 or index >= (source == "inventory" and Inventory.capacity(sheet) or equipment_slot_count) then
          return nk.json_encode({ ok = false, err = source == "inventory" and "bad_inv_index" or "bad_slot_index" })
        end
        if modern then
          local receipt = Inventory.sale_receipt(sheet, p.request_id)
          if receipt then
            if receipt.source ~= source or receipt.index ~= index or receipt.expected_def_id ~= p.expected_def_id then
              return nk.json_encode({ ok = false, err = "request_id_reused" })
            end
            return encode_sale(sheet, read_pve_progress(uid), uid, receipt, true)
          end
        end
        local i = index + 1
        local item_id = tostring(source == "inventory" and (sheet.inventory[i] or "") or (sheet.equipment[i] or ""))
        local count = source == "inventory" and (tonumber(sheet.inventory_counts[i]) or 0) or 1
        if modern and item_id ~= p.expected_def_id then return nk.json_encode({ ok = false, err = "item_changed" }) end
        if item_id == "" or count < 1 then return nk.json_encode({ ok = false, err = "empty_source" }) end
        local def = get_merged_item_defs()[item_id]
        if not def then return nk.json_encode({ ok = false, err = "unknown_item" }) end
        if (tonumber(def.tier) or 1) >= 2 and item_def_is_equipment(def) then
          return nk.json_encode({ ok = false, err = "tier_sale_protected" })
        end
        local unit = item_sale_unit_price(def, item_id)
        local gain = unit * count
        if gain < 1 then return nk.json_encode({ ok = false, err = "not_sellable" }) end
        if source == "inventory" then sheet.inventory[i], sheet.inventory_counts[i] = "", 0 else sheet.equipment[i] = "" end
        local receipt = { request_id = p.request_id, expected_def_id = p.expected_def_id,
          source = source, index = index, sold_item_id = item_id, sold_count = count, gold_gained = gain }
        if modern then Inventory.remember_sale(sheet, receipt) end
        local progress, version = read_pve_progress(uid)
        progress.gold = (tonumber(progress.gold) or 0) + gain
        ResourceMedals.earned(progress, gain)
        local committed, err = pcall(commit_sheet, uid, sheet, progress, version)
        if committed then return encode_sale(sheet, progress, uid, receipt, false) end
        if not modern then error(err) end
      end
      return nk.json_encode({ ok = false, err = "storage_conflict_retry" })
    end)
    if ok then return result end
    nk.logger_error("duel_character_item_sell: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end

  local function read_promotion_receipt(uid, request_id)
    local rows = nk.storage_read({ { collection = PROMOTION_RECEIPTS, key = request_id, user_id = uid } })
    assert(type(rows) == "table", "promotion_storage_unavailable")
    local row = rows[1]
    if not row then return nil end
    local value = type(row.value) == "string" and nk.json_decode(row.value) or row.value
    assert(type(value) == "table" and type(value.promoted_item_id) == "string", "invalid_promotion_receipt")
    return value
  end

  function M.duel_character_promote_tier(ctx, payload)
    local function fail(err) return nk.json_encode({ ok = false, err = err }) end
    local ok, result = pcall(function()
      local uid = ctx and ctx.user_id or ""
      if uid == "" then return fail("unauthorized") end
      local epoch_ok, epoch_err = Guard.assert_client_epoch_matches(uid, payload)
      if not epoch_ok then return fail(epoch_err) end
      local decoded, p = pcall(nk.json_decode, payload)
      if not decoded or type(p) ~= "table" or type(p.request_id) ~= "string"
          or #p.request_id < 8 or #p.request_id > 80 or not p.request_id:match("^[%w_%-]+$")
          or type(p.expected_def_id) ~= "string" or p.expected_def_id == "" or #p.expected_def_id > 128 then
        return fail("bad_promotion_request")
      end
      for key in pairs(p) do
        if key ~= "request_id" and key ~= "expected_def_id" and key ~= "source" and key ~= "slot_index"
            and key ~= "inv_index" and key ~= "session_epoch" then return fail("bad_promotion_request") end
      end
      if p.source ~= "inventory" and p.source ~= "equipment" then return fail("bad_source") end
      local equipped = p.source == "equipment"
      local index = p[equipped and "slot_index" or "inv_index"]
      local index_error = equipped and "bad_slot_index" or "bad_inv_index"
      if type(index) ~= "number" or index ~= math.floor(index) or index < 0
          or index >= (equipped and equipment_slot_count or Inventory.MAX_CAPACITY) then return fail(index_error) end

      for _ = 1, 4 do
        local sheet = read_character_sheet(uid)
        -- The receipt is written atomically with the sheet. Reading it after
        -- the sheet detects even an acknowledgement lost after a successful CAS.
        local receipt = read_promotion_receipt(uid, p.request_id)
        if receipt then
          if receipt.source ~= p.source or receipt.index ~= index or receipt.expected_def_id ~= p.expected_def_id then
            return fail("request_id_reused")
          end
          return encode_character_ok_response(read_character_sheet(uid), read_pve_progress(uid), uid, receipt.promoted_item_id, true)
        end

        Inventory.normalize(sheet)
        if not equipped and index >= Inventory.capacity(sheet) then return fail(index_error) end
        local progress, version = read_pve_progress(uid)
        local promoted_id, promote_error = TierPromotion.apply(sheet, progress, get_merged_item_defs(),
          EQUIP_ORDER, p.source, index + 1, p.expected_def_id,
          function() return deps.tier3_access(uid, progress, sheet) end)
        if not promoted_id then return fail(promote_error) end

        local receipt_write = {
          collection = PROMOTION_RECEIPTS, key = p.request_id, user_id = uid, version = "*",
          permission_read = 0, permission_write = 0,
          value = { source = p.source, index = index, expected_def_id = p.expected_def_id, promoted_item_id = promoted_id },
        }
        if pcall(commit_sheet, uid, sheet, progress, version, receipt_write) then
          return encode_character_ok_response(sheet, progress, uid, promoted_id, false)
        end
      end
      return fail("storage_conflict_retry")
    end)
    if ok then return result end
    nk.logger_error("duel_character_promote_tier: " .. tostring(result))
    return fail("server_error")
  end

  function M.duel_workshop_craft_start(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    if type(p) ~= "table" then return nk.json_encode({ ok=false, err="bad_payload" }) end
    -- Cheap validation before sheet initialization, recipe/access checks or any
    -- craft mutation. Also provides a harmless backend-only guard preflight.
    if not WorkshopQuote.valid_expected(p.expected_ingot_n) then
      return nk.json_encode({ ok=false, err=WorkshopQuote.INVALID })
    end
    local slot_index = tonumber(p.slot_index)
    if slot_index == nil then
      return nk.json_encode({ ok = false, err = "bad_slot_index" })
    end
    slot_index = math.floor(slot_index)
    if slot_index < 0 or slot_index >= equipment_slot_count then
      return nk.json_encode({ ok = false, err = "bad_slot_index" })
    end

    local output_def_id = tostring(p.output_def_id or "")
    if output_def_id == "" then
      return nk.json_encode({ ok = false, err = "bad_output" })
    end
    if output_def_id:match("^eq_t[23]_") then
      return nk.json_encode({ ok = false, err = "not_craftable" })
    end

    ensure_character_sheet_initialized(user_id)
    local defs = get_merged_item_defs()
    local out_def = defs[output_def_id]
    if out_def == nil or not item_def_is_equipment(out_def) then
      return nk.json_encode({ ok = false, err = "unknown_item" })
    end

    local expected_slot = EQUIP_ORDER[slot_index + 1]
    if tostring(out_def.slot or "") ~= expected_slot then
      return nk.json_encode({ ok = false, err = "wrong_workshop_slot" })
    end

    local craft_recipe_id = tostring(out_def.craft_recipe_id or "")
    if craft_recipe_id == "" then
      return nk.json_encode({ ok = false, err = "not_craftable" })
    end

    local sheet = read_character_sheet(user_id)
    if not Guidance.workshop_unlocked(sheet, defs) then
      return nk.json_encode({ ok = false, err = "workshop_locked" })
    end
    ensure_sheet_inventory_counts(sheet)
    ensure_sheet_workshop(sheet)
    local now = os.time()
    for _, job in ipairs(sheet.workshop_slots) do
      if (job.output_def_id or "") ~= "" and (tonumber(job.ends_at) or 0) > now then
        return nk.json_encode({ ok = false, err = "workshop_busy" })
      end
    end
    local wslot = sheet.workshop_slots[slot_index + 1]
    if (wslot.output_def_id or "") ~= "" then
      return nk.json_encode({ ok = false, err = "claim_first" })
    end

    if not sheet_has_learned_for_craft(sheet, craft_recipe_id) then
      return nk.json_encode({ ok = false, err = "recipe_not_learned" })
    end

    local tier = CFG.clamp_int(tonumber(out_def.tier) or 1, 1, 3)
    local quality = tostring(out_def.quality or "normal")
    if quality ~= "normal" and quality ~= "rare" and quality ~= "epic" and quality ~= "legendary" then
      return nk.json_encode({ ok = false, err = "unsupported_craft_quality" })
    end

    local cost = workshop_craft_cost_from_def(out_def, tier, quality)
    local quote_matches, quote_error = WorkshopQuote.check(output_def_id, p.expected_ingot_n, cost.ingot_n)
    if not quote_matches then
      local reply = { ok=false, err=quote_error }
      if quote_error == WorkshopQuote.CHANGED then
        reply.craft_quote = { schema=1, output_def_id=output_def_id, ingot_n=cost.ingot_n }
      end
      return nk.json_encode(reply)
    end
    local ore_c = cost.ore
    local gold_c = cost.gold
    local ingot_def = cost.ingot_def
    local ingot_n = cost.ingot_n
    local tess_n = cost.tesseract_n

    local craft_item_id = tostring(out_def.craft_item_id or "")
    if craft_item_id ~= "" then
      if not workshop_has_exact_item_fodder(sheet, craft_item_id) then
        return nk.json_encode({ ok = false, err = "missing_craft_item_fodder", craft_item_id = craft_item_id })
      end
    elseif quality == "normal" then
      if tier == 2 and not workshop_has_legendary_fodder(sheet, defs, slot_index, 1) then
        return nk.json_encode({ ok = false, err = "missing_legend_fodder_t1" })
      end
      if tier == 3 and not workshop_has_legendary_fodder(sheet, defs, slot_index, 2) then
        return nk.json_encode({ ok = false, err = "missing_legend_fodder_t2" })
      end
    elseif quality == "rare" then
      if not workshop_has_quality_fodder(sheet, defs, slot_index, tier, "normal") then
        return nk.json_encode({ ok = false, err = "missing_normal_fodder" })
      end
    elseif quality == "epic" then
      if not workshop_has_quality_fodder(sheet, defs, slot_index, tier, "rare") then
        return nk.json_encode({ ok = false, err = "missing_rare_fodder" })
      end
    elseif quality == "legendary" then
      if not workshop_has_quality_fodder(sheet, defs, slot_index, tier, "epic") then
        return nk.json_encode({ ok = false, err = "missing_epic_fodder" })
      end
    end

    if ingot_n > 0 and ingot_def == "" then
      return nk.json_encode({ ok = false, err = "bad_craft_cost" })
    end
    if ingot_n > 0 and inventory_count_def(sheet, ingot_def) < ingot_n then
      return nk.json_encode({ ok = false, err = "not_enough_ingots" })
    end
    if tess_n > 0 and inventory_count_def(sheet, "tesseract") < tess_n then
      return nk.json_encode({ ok = false, err = "not_enough_tesseract" })
    end

    local dur = workshop_craft_duration_seconds(out_def, tier)
    local starter_write=Guidance.starter_action_write(user_id,"craft",output_def_id)
    if starter_write then dur=math.min(dur,Guidance.STARTER_CRAFT_SECONDS) end

    -- The versioned sheet write and resource debit commit together. Two starts in
    -- different slots cannot both pass using the same old sheet version.
    do
      local progress, version = read_pve_progress(user_id)
      if (tonumber(progress.ore) or 0) < ore_c then
        return nk.json_encode({ ok = false, err = "not_enough_ore" })
      end
      if (tonumber(progress.gold) or 0) < gold_c then
        return nk.json_encode({ ok = false, err = "not_enough_gold" })
      end

      progress.ore = (tonumber(progress.ore) or 0) - ore_c
      progress.gold = (tonumber(progress.gold) or 0) - gold_c
      ResourceMedals.spent(progress, gold_c, ore_c)

        if ingot_n > 0 then
          if not inventory_remove_def_total(sheet, ingot_def, ingot_n) then
            nk.logger_error("workshop_craft_start: не удалось списать слитки")
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        end
        if tess_n > 0 then
          if not inventory_remove_def_total(sheet, "tesseract", tess_n) then
            nk.logger_error("workshop_craft_start: не удалось списать тессеракты")
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        end
        if craft_item_id ~= "" then
          if not workshop_consume_exact_item_fodder(sheet, craft_item_id) then
            nk.logger_error("workshop_craft_start: не удалось поглотить craft_item_id=" .. craft_item_id)
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        elseif quality == "normal" then
          if tier == 2 then
            if not workshop_consume_legendary_fodder(sheet, defs, slot_index, 1) then
              nk.logger_error("workshop_craft_start: не удалось поглотить легенду T1")
              return nk.json_encode({ ok = false, err = "server_error" })
            end
          elseif tier == 3 then
            if not workshop_consume_legendary_fodder(sheet, defs, slot_index, 2) then
              nk.logger_error("workshop_craft_start: не удалось поглотить легенду T2")
              return nk.json_encode({ ok = false, err = "server_error" })
            end
          end
        elseif quality == "rare" then
          if not workshop_consume_quality_fodder(sheet, defs, slot_index, tier, "normal") then
            nk.logger_error("workshop_craft_start: не удалось поглотить normal для rare")
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        elseif quality == "epic" then
          if not workshop_consume_quality_fodder(sheet, defs, slot_index, tier, "rare") then
            nk.logger_error("workshop_craft_start: не удалось поглотить rare для epic")
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        elseif quality == "legendary" then
          if not workshop_consume_quality_fodder(sheet, defs, slot_index, tier, "epic") then
            nk.logger_error("workshop_craft_start: не удалось поглотить epic для legendary")
            return nk.json_encode({ ok = false, err = "server_error" })
          end
        end
        wslot.output_def_id = output_def_id
        wslot.ends_at = os.time() + dur
        wslot.duration_seconds = dur
        if starter_write then starter_write.value.starter_craft_ends_at=wslot.ends_at end
        commit_sheet(user_id, sheet, progress, version, starter_write)
        return encode_character_ok_response(sheet, progress, user_id)
    end
  end)

  if not ok then
    nk.logger_error("duel_workshop_craft_start: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_workshop_craft_claim(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    local slot_index = tonumber(p.slot_index)
    if slot_index == nil then
      return nk.json_encode({ ok = false, err = "bad_slot_index" })
    end
    slot_index = math.floor(slot_index)
    if slot_index < 0 or slot_index >= equipment_slot_count then
      return nk.json_encode({ ok = false, err = "bad_slot_index" })
    end

    ensure_character_sheet_initialized(user_id)
    local sheet = read_character_sheet(user_id)
    ensure_sheet_inventory_counts(sheet)
    ensure_sheet_workshop(sheet)
    local wslot = sheet.workshop_slots[slot_index + 1]
    local oid = tostring(wslot.output_def_id or "")
    if oid == "" then
      return nk.json_encode({ ok = false, err = "empty_workshop_slot" })
    end
    local wend = tonumber(wslot.ends_at) or 0
    if wend > os.time() then
      return nk.json_encode({ ok = false, err = "craft_not_ready" })
    end

    if inventory_try_add(sheet, oid, 1) ~= true then
      return nk.json_encode({ ok = false, err = "inventory_full" })
    end

    wslot.output_def_id = ""
    wslot.ends_at = 0
    wslot.duration_seconds = nil
    commit_sheet(user_id, sheet)

    local progress = read_pve_progress(user_id)
    return encode_character_ok_response(sheet, progress, user_id)
  end)

  if not ok then
    nk.logger_error("duel_workshop_craft_claim: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_player_resources_get(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local progress = read_pve_progress(user_id)
    local resources = build_resource_payload(progress, user_id)
    resources.ok = true
    return nk.json_encode(resources)
  end)

  if not ok then
    nk.logger_error("duel_player_resources_get: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_player_resources_spend(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end

    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end

    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end

    local resource = tostring(p.resource or "")
    local amount = CFG.clamp_int(p.amount, 0, nil)
    local reason = tostring(p.reason or "")
    if resource ~= "energy" then
      return nk.json_encode({ ok = false, err = "unsupported_resource" })
    end
    if amount <= 0 then
      return nk.json_encode({ ok = false, err = "bad_amount" })
    end

    local max_retries = 5
    for i = 1, max_retries do
      local now = os.time()
      local progress, version = read_pve_progress(user_id)
      local energy_max = pve_energy_max_for_user(user_id)
      local available = CFG.clamp_int(progress.energy, 0, energy_max)
      if available < amount then
        local resources = build_resource_payload(progress, user_id)
        resources.ok = false
        resources.err = "not_enough_energy"
        resources.resource = resource
        resources.reason = reason
        resources.required = amount
        return nk.json_encode(resources)
      end

      progress.energy = available - amount
      progress.energy_updated_at = now

      local write_ok, write_err = pcall(function()
        write_pve_progress(user_id, progress, version)
      end)
      if write_ok then
        local resources = build_resource_payload(progress, user_id)
        resources.ok = true
        resources.resource = resource
        resources.reason = reason
        resources.spent = amount
        return nk.json_encode(resources)
      end

      local err_text = tostring(write_err)
      if string.find(err_text, "version", 1, true) == nil or i == max_retries then
        error(write_err)
      end
    end

    return nk.json_encode({ ok = false, err = "retry_exhausted" })
  end)

  if not ok then
    nk.logger_error("duel_player_resources_spend: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_pve_energy_buy(ctx, payload)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end
    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end
    local p = {}
    if payload ~= nil and payload ~= "" then
      p = nk.json_decode(payload) or {}
    end
    local mode = tostring(p.mode or "")
    if mode ~= "matter" and mode ~= "gold" then
      return nk.json_encode({ ok = false, err = "bad_mode" })
    end
    local count = math.floor(tonumber(p.count) or 1)
    if count < 1 then count = 1 end
    if count > 50 then count = 50 end
    local terms=Gameplay.energy_terms(CFG)
    local unit_cost,unit_grant=terms[mode.."_cost"],terms[mode.."_grant"]
    if not Gameplay.quote_matches(p.expected_unit_cost,p.expected_unit_grant,unit_cost,unit_grant,mode=="matter" and 1 or 1000,100) then
      return nk.json_encode({ok=false,err="energy_quote_changed",energy_purchase=terms})
    end
    local matter_cost,matter_grant=terms.matter_cost*count,terms.matter_grant*count
    local gold_cost,gold_grant=terms.gold_cost*count,terms.gold_grant*count
    local max_retries = 5
    for i = 1, max_retries do
      local progress, version = read_pve_progress(user_id)
      local energy_max = pve_energy_max_for_user(user_id)
      local e = CFG.clamp_int(progress.energy, 0, energy_max)
      if e >= energy_max then
        return nk.json_encode({ ok = false, err = "energy_full" })
      end
      if mode == "matter" then
        local m = math.max(0, tonumber(progress.matter) or 0)
        if m < matter_cost then
          return nk.json_encode({ ok = false, err = "not_enough_matter" })
        end
        local add = matter_grant
        if e + add > energy_max then
          return nk.json_encode({ ok = false, err = "energy_full" })
        end
        progress.matter = m - matter_cost
        ResourceMedals.spent(progress, nil, nil, matter_cost)
        progress.energy = e + add
      else
        local g = math.max(0, tonumber(progress.gold) or 0)
        if g < gold_cost then
          return nk.json_encode({ ok = false, err = "not_enough_gold" })
        end
        local add = gold_grant
        if e + add > energy_max then
          return nk.json_encode({ ok = false, err = "energy_full" })
        end
        progress.gold = g - gold_cost
        ResourceMedals.spent(progress, gold_cost)
        progress.energy = e + add
      end
      progress.energy = CFG.clamp_int(progress.energy, 0, energy_max)
      progress.energy_updated_at = os.time()
      local write_ok, write_err = pcall(function()
        write_pve_progress(user_id, progress, version)
      end)
      if write_ok then
        local resources = build_resource_payload(progress, user_id)
        resources.ok = true
        return nk.json_encode(resources)
      end
      local err_text = tostring(write_err)
      if string.find(err_text, "version", 1, true) == nil or i == max_retries then
        error(write_err)
      end
    end
    return nk.json_encode({ ok = false, err = "retry_exhausted" })
  end)
  if not ok then
    nk.logger_error("duel_pve_energy_buy: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  local function craft_rush(ctx, payload, require_quote, batch)
  local ok, result = pcall(function()
    local user_id = ctx and ctx.user_id or ""
    if user_id == nil or user_id == "" then
      return nk.json_encode({ ok = false, err = "unauthorized" })
    end
    local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
    if not ok_epoch then
      return nk.json_encode({ ok = false, err = err_epoch })
    end
    local p = payload and payload ~= "" and nk.json_decode(payload) or {}
    local function fail(code) return nk.json_encode({ ok = false, err = code }) end
    if type(p) ~= "table" then return fail("bad_rush_request") end
    local slot_index = tonumber(p.slot_index)
    if not slot_index or slot_index ~= math.floor(slot_index) or slot_index < 0 or slot_index >= equipment_slot_count then
      return fail("bad_slot_index")
    end
    local item = p.boost_def_id
    if item == nil then item = "" end
    local rules=Gameplay.snapshot()
    local item_seconds = type(item) == "string" and WorkshopBoosts.seconds(item,rules) or nil
    if type(item) ~= "string" or (item ~= "" and not item_seconds) then return fail("bad_rush_request") end
    local count = 1
    if batch then
      count = p.boost_count
      local expected_gold = p.expected_rush_gold
      if type(count) ~= "number" or count < 2 or count > WorkshopBoosts.MAX_BATCH or count ~= math.floor(count) or
          type(p.expected_rush_seconds) ~= "number" or type(expected_gold) ~= "number" or
          (item_seconds and expected_gold ~= 0) or (not item_seconds and expected_gold < 1) then
        return fail("bad_rush_request")
      end
    elseif p.boost_count ~= nil then
      return fail("bad_rush_request")
    end
    local modern = item ~= "" or p.request_id ~= nil or p.expected_workshop_ends_at ~= nil or p.expected_output_def_id ~= nil
    if require_quote ~= modern then return fail("bad_rush_request") end
    local request_id, expected, expected_output = p.request_id, p.expected_workshop_ends_at, p.expected_output_def_id
    if modern and (type(request_id) ~= "string" or #request_id < 8 or #request_id > 80 or
        not request_id:match("^[%w_%-]+$") or type(expected) ~= "number" or
        expected < 1 or expected > 9007199254740991 or math.floor(expected) ~= expected or
        type(expected_output) ~= "string" or expected_output == "" or #expected_output > 128) then
      return fail("bad_rush_request")
    end
    local terms=Gameplay.rush_terms(CFG,rules)
    local rush_gold = item_seconds and 0 or terms.gold
    local rush_sec = item_seconds or terms.seconds
    ensure_character_sheet_initialized(user_id)
    local max_retries = 5
    for attempt = 1, max_retries do
      local progress, version = read_pve_progress(user_id)
      local sheet = read_character_sheet(user_id)
      ensure_sheet_inventory_counts(sheet)
      ensure_sheet_workshop(sheet)
      if modern then
        local receipt = WorkshopBoosts.receipt(sheet, request_id)
        if receipt then
          if receipt.slot ~= slot_index or receipt.expected ~= expected or receipt.output ~= expected_output or
              receipt.item ~= item or (receipt.count or 1) ~= count then
            return fail("request_id_reused")
          end
          return encode_character_ok_response(sheet, progress, user_id)
        end
      end
      local legacy_seconds=({craft_boost_15=900,craft_boost_30=1800,craft_boost_60=3600})[item] or 1200
      if not Gameplay.quote_matches(p.expected_rush_gold,p.expected_rush_seconds,rush_gold,rush_sec,item_seconds and 0 or 500,legacy_seconds) then
        return nk.json_encode({ok=false,err="workshop_rush_quote_changed",workshop_rush=terms})
      end
      local wslot = sheet.workshop_slots[slot_index + 1]
      if wslot == nil or tostring(wslot.output_def_id or "") == "" then
        return fail(modern and "workshop_slot_changed" or "empty_workshop_slot")
      end
      local wend = tonumber(wslot.ends_at) or 0
      if modern and (expected ~= wend or expected_output ~= wslot.output_def_id) then return fail("workshop_slot_changed") end
      local now = os.time()
      if wend <= now then return fail("craft_already_ready") end
      if count > math.ceil((wend - now) / rush_sec) then return fail("rush_batch_exceeds_remaining") end
      if item_seconds then
        if not inventory_remove_def_total(sheet, item, count) then return fail("not_enough_boost") end
      else
        local total_gold = rush_gold * count
        local gold = tonumber(progress.gold) or 0
        if gold < total_gold then return fail("not_enough_gold") end
        progress.gold = gold - total_gold
        ResourceMedals.spent(progress, total_gold)
      end
      wslot.ends_at = math.max(now, wend - rush_sec * count)
      if modern then WorkshopBoosts.remember(sheet, request_id,
        { slot = slot_index, expected = expected, output = expected_output, item = item, count = count }) end
      local w_ok, w_err = pcall(function()
        commit_sheet(user_id, sheet, progress, version)
      end)
      if w_ok then
        return encode_character_ok_response(sheet, progress, user_id)
      end
      local err_text = tostring(w_err)
      if string.find(err_text, "version", 1, true) == nil or attempt == max_retries then
        error(w_err)
      end
    end
    return nk.json_encode({ ok = false, err = "retry_exhausted" })
  end)
  if not ok then
    nk.logger_error("duel_workshop_craft_rush: " .. tostring(result))
    return nk.json_encode({ ok = false, err = "server_error" })
  end
  return result
end

  function M.duel_workshop_craft_rush(ctx, payload)
    return craft_rush(ctx, payload, false)
  end

  function M.duel_workshop_craft_rush_v2(ctx, payload)
    return craft_rush(ctx, payload, true)
  end

  function M.duel_workshop_craft_rush_v3(ctx, payload)
    return craft_rush(ctx, payload, true, true)
  end



  local function nickname_sanitize(raw)
    local s = tostring(raw or "")
    s = string.gsub(s, "^%s+", "")
    s = string.gsub(s, "%s+$", "")
    return s
  end

  local function nickname_is_valid(name)
    local min_len = math.max(1, math.floor(tonumber(CFG.NICKNAME_MIN_LEN) or 3))
    local max_len = math.max(min_len, math.floor(tonumber(CFG.NICKNAME_MAX_LEN) or 17))
    if #name < min_len or #name > max_len then
      return false, "bad_length"
    end
    if string.find(name, "^[%w_]+$") == nil then
      return false, "bad_chars"
    end
    return true, nil
  end

  local function read_current_username(user_id)
    local ok, acc = pcall(function()
      return nk.account_get_id(user_id)
    end)
    if not ok or acc == nil or acc.user == nil then
      return ""
    end
    return tostring(acc.user.username or "")
  end

  function M.duel_nickname_status_get(ctx, payload)
    local ok, result = pcall(function()
      local user_id = ctx and ctx.user_id or ""
      if user_id == nil or user_id == "" then
        return nk.json_encode({ ok = false, err = "unauthorized" })
      end
      local progress = read_pve_progress(user_id)
      local changes = math.max(0, math.floor(tonumber(progress.nickname_changes) or 0))
      local gold_cost = math.max(0, math.floor(tonumber(CFG.NICKNAME_CHANGE_GOLD_COST) or 20000))
      local next_cost = changes <= 0 and 0 or gold_cost
      return nk.json_encode({
        ok = true,
        username = read_current_username(user_id),
        nickname_changes = changes,
        next_change_gold_cost = next_cost,
        free_change_available = changes <= 0,
        min_len = math.max(1, math.floor(tonumber(CFG.NICKNAME_MIN_LEN) or 3)),
        max_len = math.max(1, math.floor(tonumber(CFG.NICKNAME_MAX_LEN) or 17)),
      })
    end)
    if not ok then
      nk.logger_error("duel_nickname_status_get: " .. tostring(result))
      return nk.json_encode({ ok = false, err = "server_error" })
    end
    return result
  end

  function M.duel_nickname_change(ctx, payload)
    local ok, result = pcall(function()
      local user_id = ctx and ctx.user_id or ""
      if user_id == nil or user_id == "" then
        return nk.json_encode({ ok = false, err = "unauthorized" })
      end
      local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
      if not ok_epoch then
        return nk.json_encode({ ok = false, err = err_epoch })
      end

      local p = {}
      if payload ~= nil and payload ~= "" then
        p = nk.json_decode(payload) or {}
      end
      local new_name = nickname_sanitize(p.username or p.nickname or "")
      local valid, verr = nickname_is_valid(new_name)
      if not valid then
        return nk.json_encode({ ok = false, err = verr or "bad_username" })
      end

      local current = read_current_username(user_id)

      local gold_cost_cfg = math.max(0, math.floor(tonumber(CFG.NICKNAME_CHANGE_GOLD_COST) or 20000))
      local max_retries = 5
      for attempt = 1, max_retries do
        local progress, version = read_pve_progress(user_id)
        local changes = math.max(0, math.floor(tonumber(progress.nickname_changes) or 0))
        local cost = changes <= 0 and 0 or gold_cost_cfg
        local gold = math.max(0, tonumber(progress.gold) or 0)
        local expected_changes=p.expected_nickname_changes
        if string.lower(current)==string.lower(new_name) then
          if type(expected_changes)=="number" and expected_changes>=0 and expected_changes==changes-1 then
            return nk.json_encode({ok=true,already_changed=true,username=current,nickname_changes=changes,
              next_change_gold_cost=cost,gold_spent=0,resources=build_resource_payload(progress,user_id),
              progression=build_progression_payload_auto(progress,user_id)})
          end
          return nk.json_encode({ok=false,err="same_username"})
        end
        local legacy=p.expected_gold_cost==nil and expected_changes==nil and (changes<=0 or cost==20000)
        local quoted=type(p.expected_gold_cost)=="number" and p.expected_gold_cost==cost and
          type(expected_changes)=="number" and expected_changes==changes
        if not legacy and not quoted then
          return nk.json_encode({ok=false,err="nickname_quote_changed",username=current,nickname_changes=changes,
            next_change_gold_cost=cost,need=cost,gold=gold})
        end
        if cost > 0 and gold < cost then
          return nk.json_encode({ ok = false, err = "not_enough_gold", need = cost, gold = gold })
        end

        local upd_ok, upd_err = pcall(function()
          nk.account_update_id(user_id, nil, new_name, nil, nil, nil, nil, nil)
        end)
        if not upd_ok then
          local err_text = string.lower(tostring(upd_err or ""))
          if string.find(err_text, "unique", 1, true) ~= nil
              or string.find(err_text, "already", 1, true) ~= nil
              or string.find(err_text, "exist", 1, true) ~= nil
              or string.find(err_text, "taken", 1, true) ~= nil
              or string.find(err_text, "username", 1, true) ~= nil then
            return nk.json_encode({ ok = false, err = "username_taken" })
          end
          nk.logger_error("duel_nickname_change account_update_id: " .. tostring(upd_err))
          return nk.json_encode({ ok = false, err = "server_error" })
        end

        if cost > 0 then
          progress.gold = gold - cost
          ResourceMedals.spent(progress, cost)
        end
        progress.nickname_changes = changes + 1
        progress.nickname_last_change={from_counter=changes,username=new_name,cost=cost}

        local write_ok, write_err = pcall(function()
          write_pve_progress(user_id, progress, version)
        end)
        if write_ok then
          local resources = build_resource_payload(progress, user_id)
          return nk.json_encode({
            ok = true,
            username = new_name,
            nickname_changes = progress.nickname_changes,
            next_change_gold_cost = gold_cost_cfg,
            gold_spent = cost,
            resources = resources,
            progression = build_progression_payload_auto(progress, user_id),
          })
        end

        -- An acknowledgement can be lost after the wallet CAS committed. Its
        -- durable counter plus the account name identify this completed change.
        local read_ok,latest=pcall(read_pve_progress,user_id)
        local observed_name=read_current_username(user_id)
        local committed=read_ok and type(latest)=="table" and latest.nickname_last_change
        if type(committed)=="table" and committed.from_counter==changes and committed.cost==cost
            and type(committed.username)=="string" and string.lower(committed.username)==string.lower(new_name)
            and (tonumber(latest.nickname_changes) or 0)==changes+1 and string.lower(observed_name)==string.lower(new_name) then
          return nk.json_encode({ok=true,already_changed=true,username=observed_name,nickname_changes=changes+1,
            next_change_gold_cost=gold_cost_cfg,gold_spent=cost,resources=build_resource_payload(latest,user_id),
            progression=build_progression_payload_auto(latest,user_id)})
        end
        pcall(function()
          if read_ok and type(latest)=="table" and string.lower(observed_name)==string.lower(new_name) then
            local restore=(tonumber(latest.nickname_changes) or 0)==changes and current or
              type(committed)=="table" and type(committed.username)=="string" and committed.username
            if restore and restore~="" then nk.account_update_id(user_id,nil,restore,nil,nil,nil,nil,nil) end
          end
        end)

        local err_text = tostring(write_err)
        if string.find(err_text, "version", 1, true) == nil or attempt == max_retries then
          error(write_err)
        end
      end
      return nk.json_encode({ ok = false, err = "retry_exhausted" })
    end)
    if not ok then
      nk.logger_error("duel_nickname_change: " .. tostring(result))
      return nk.json_encode({ ok = false, err = "server_error" })
    end
    return result
  end

  return M
end
