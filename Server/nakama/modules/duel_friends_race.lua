-- Friend invitations share one inbox/outbox, with a server-owned race/duel kind.
local nk = require("nakama")
local ok_admission, Admission = pcall(require, "modules.duel_friends_admission")
if not ok_admission then Admission = require("duel_friends_admission") end

return function(deps)
  local Guard = deps.Guard
  local decode_storage_value = deps.decode_storage_value
  local try_match_create = deps.try_match_create

  local NOTIFY_CODE_FRIENDS_RACE_INVITE = 10020
  local NOTIFY_CODE_FRIENDS_RACE_UPDATE = 10021
  local FRIENDS_RACE_INVITE_COLLECTION = "duel_friends_race"
  local FRIENDS_RACE_INVITE_TTL_SEC = 60
  local FRIENDS_RACE_PREP_SECONDS = 5
  local FRIENDS_RACE_STORAGE_USER_ID = "00000000-0000-0000-0000-000000000000"

  local function friends_race_username(user_id)
    if user_id == nil or user_id == "" then return "" end
    local ok, account = pcall(function()
      return nk.account_get_id(user_id)
    end)
    if not ok or account == nil or account.user == nil then return "" end
    local name = tostring(account.user.username or "")
    if name == "" then name = tostring(account.user.display_name or "") end
    return name
  end

  local function friends_race_is_mutual(a, b)
    if a == nil or b == nil or a == "" or b == "" or a == b then return false end
    local list = nil
    local ok = pcall(function()
      local friends, _cursor = nk.friends_list(a, 100, 0, "")
      if type(friends) == "table" and friends.friends ~= nil then
        list = friends.friends
      else
        list = friends
      end
    end)
    if not ok or type(list) ~= "table" then return false end
    for _, f in ipairs(list) do
      if type(f) == "table" then
        local u = f.user or f
        local uid = tostring((u and (u.user_id or u.id)) or "")
        if uid == b then return true end
      end
    end
    return false
  end

  local function friends_race_storage_read(key)
    local rows = nk.storage_read({{collection = FRIENDS_RACE_INVITE_COLLECTION,
      key = key, user_id = FRIENDS_RACE_STORAGE_USER_ID}})
    if rows == nil or #rows == 0 then return nil, nil end
    return decode_storage_value(rows[1]), rows[1].version
  end

  local function friends_race_invite_write(key, value, version)
    return {
      collection = FRIENDS_RACE_INVITE_COLLECTION,
      key = key,
      user_id = FRIENDS_RACE_STORAGE_USER_ID,
      value = value,
      version = version,
      permission_read = 0,
      permission_write = 0,
    }
  end

  local function friends_race_invite_delete(key, version)
    return {collection = FRIENDS_RACE_INVITE_COLLECTION, key = key,
      user_id = FRIENDS_RACE_STORAGE_USER_ID, version = version}
  end

  local function friends_race_clear_invite(invite)
    if type(invite) ~= "table" or not invite.invite_id then return false end
    local deletes = {}
    local function append(prefix, id)
      if not id or id == "" then return end
      local key = prefix .. id
      local current, version = friends_race_storage_read(key)
      if type(current) == "table" and current.invite_id == invite.invite_id then
        deletes[#deletes + 1] = friends_race_invite_delete(key, version)
      end
    end
    append("id:", invite.invite_id)
    append("out:", invite.from_user_id)
    append("in:", invite.to_user_id)
    if #deletes == 0 then return false end
    return pcall(nk.storage_delete, deletes)
  end

  local function invite_is_stale(invite)
    if not invite.from_user_id or not invite.to_user_id then return true end
    local sender = Admission.read(invite.from_user_id)
    local recipient = Admission.read(invite.to_user_id)
    return Admission.stale(invite, sender, recipient)
  end

  local function arena_busy(from_id, to_id)
    return deps.arena_registered and (deps.arena_registered(from_id) or deps.arena_registered(to_id))
  end

  --- Одна коллекция, три ключа-индекса (id / outbox / inbox). Чистим просроченные.
  local function friends_race_gc_expired()
    local now = os.time()
    local cursor = ""
    while true do
      local ok_list, objects, next_cursor = pcall(function()
        return nk.storage_list(FRIENDS_RACE_STORAGE_USER_ID, FRIENDS_RACE_INVITE_COLLECTION, 100, cursor)
      end)
      if not ok_list then
        nk.logger_error("friends_race_gc storage_list: " .. tostring(objects))
        break
      end
      if objects == nil then break end
      for _, row in ipairs(objects) do
        if type(row) == "table" then
          local key = tostring(row.key or "")
          local val = decode_storage_value(row)
          local expired = type(val) ~= "table" or (tonumber(val.expires_at) or 0) < now
          if expired then
            if type(val) == "table" then
              friends_race_clear_invite(val)
            else
              pcall(nk.storage_delete, {friends_race_invite_delete(key, row.version)})
            end
          end
        end
      end
      if next_cursor == nil or next_cursor == "" then break end
      cursor = next_cursor
    end
  end

  local function friends_race_notify(user_id, subject, content, code)
    pcall(function()
      nk.notification_send(user_id, subject, content, code, "", true)
    end)
  end

  -- A queue admission also dismisses the invite on the entrant's device.
  local function friends_race_cancel_invite(invite, by_user_id, reason, notify_entrant)
    if not friends_race_clear_invite(invite) then return false end
    local notice = {
      invite_id = invite.invite_id,
      status = "cancelled",
      by_user_id = by_user_id,
      by_username = friends_race_username(by_user_id),
      reason = reason,
      kind = invite.kind == "duel" and "duel" or "race",
    }
    for _, uid in ipairs({invite.from_user_id or "", invite.to_user_id or ""}) do
      if uid ~= "" and (uid ~= by_user_id or notify_entrant) then
        friends_race_notify(uid, "friends_race_cancelled", notice, NOTIFY_CODE_FRIENDS_RACE_UPDATE)
      end
    end
    return true
  end

  local function clear_pending(user_id, reason, stale_only)
    local cleared = 0
    for _, prefix in ipairs({"out:", "in:"}) do
      local invite = friends_race_storage_read(prefix .. user_id)
      if type(invite) == "table" and (not stale_only or invite_is_stale(invite))
        and friends_race_cancel_invite(invite, user_id, reason, stale_only) then
        cleared = cleared + 1
      end
    end
    return cleared
  end

  local function duel_friends_race_invite(ctx, payload)
    local ok, result = pcall(function()
      local user_id = ctx and ctx.user_id or ""
      if user_id == nil or user_id == "" then
        return nk.json_encode({ ok = false, err = "unauthorized" })
      end
      local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
      if not ok_epoch then
        return nk.json_encode({ ok = false, err = err_epoch })
      end

      friends_race_gc_expired()

      local p = {}
      if payload ~= nil and payload ~= "" then
        local dec_ok, body = pcall(nk.json_decode, payload)
        if dec_ok and type(body) == "table" then p = body end
      end
      local target_id = tostring(p.target_user_id or p.user_id or "")
      local kind = p.kind or "race" -- Old clients omit kind.
      if kind ~= "race" and kind ~= "duel" then
        return nk.json_encode({ ok = false, err = "invalid_invite_kind" })
      end
      if target_id == "" then
        return nk.json_encode({ ok = false, err = "empty_target" })
      end
      if target_id == user_id then
        return nk.json_encode({ ok = false, err = "cannot_invite_self" })
      end
      if not friends_race_is_mutual(user_id, target_id) then
        return nk.json_encode({ ok = false, err = "not_friends" })
      end

      local now = os.time()
      local invite_id = nk.uuid_v4()
      local from_name = friends_race_username(user_id)
      local to_name = friends_race_username(target_id)
      local invite = {
        invite_id = invite_id,
        from_user_id = user_id,
        to_user_id = target_id,
        from_username = from_name,
        to_username = to_name,
        created_at = now,
        expires_at = now + FRIENDS_RACE_INVITE_TTL_SEC,
        kind = kind,
      }
      local success, err = Admission.transact_pair(user_id, target_id, function(sender, recipient, writes)
        if arena_busy(user_id, target_id) then return false, "arena_busy" end
        if Admission.busy(user_id, sender) or Admission.busy(target_id, recipient) then return false, "friendly_match_busy" end
        for _, pointer in ipairs({{"out:" .. user_id, "invite_already_sent"}, {"in:" .. target_id, "target_busy"}}) do
          local current = friends_race_storage_read(pointer[1])
          if type(current) == "table" then
            if (tonumber(current.expires_at) or 0) > now and not invite_is_stale(current) then
              return false, pointer[2]
            end
            friends_race_clear_invite(current)
          end
        end
        invite.from_arena_generation = sender.arena_generation
        invite.to_arena_generation = recipient.arena_generation
        sender.match_id, recipient.match_id = nil, nil
        writes[#writes + 1] = friends_race_invite_write("id:" .. invite_id, invite, "*")
        writes[#writes + 1] = friends_race_invite_write("out:" .. user_id, invite, "*")
        writes[#writes + 1] = friends_race_invite_write("in:" .. target_id, invite, "*")
        return true
      end)
      if not success then return nk.json_encode({ok = false, err = err}) end
      if invite_is_stale(invite) then
        friends_race_clear_invite(invite)
        return nk.json_encode({ok = false, err = "arena_busy"})
      end

      friends_race_notify(target_id, "friends_race_invite", {
        invite_id = invite_id,
        from_user_id = user_id,
        from_username = from_name,
        expires_at = invite.expires_at,
        kind = kind,
        friendly_match = true,
        prep_seconds = FRIENDS_RACE_PREP_SECONDS,
      }, NOTIFY_CODE_FRIENDS_RACE_INVITE)

      return nk.json_encode({
        ok = true,
        invite_id = invite_id,
        target_user_id = target_id,
        target_username = to_name,
        expires_at = invite.expires_at,
      })
    end)
    if not ok then
      nk.logger_error("duel_friends_race_invite: " .. tostring(result))
      return nk.json_encode({ ok = false, err = "server_error" })
    end
    return result
  end

  local function duel_friends_race_respond(ctx, payload)
    local ok, result = pcall(function()
      local user_id = ctx and ctx.user_id or ""
      if user_id == nil or user_id == "" then
        return nk.json_encode({ ok = false, err = "unauthorized" })
      end
      local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
      if not ok_epoch then
        return nk.json_encode({ ok = false, err = err_epoch })
      end

      friends_race_gc_expired()

      local p = {}
      if payload ~= nil and payload ~= "" then
        local dec_ok, body = pcall(nk.json_decode, payload)
        if dec_ok and type(body) == "table" then p = body end
      end
      local invite_id = tostring(p.invite_id or "")
      local accept = p.accept == true or p.accept == 1 or tostring(p.accept) == "true"
      if invite_id == "" then
        return nk.json_encode({ ok = false, err = "empty_invite" })
      end

      local invite = friends_race_storage_read("id:" .. invite_id)
      if type(invite) ~= "table" then
        return nk.json_encode({ ok = false, err = "invite_not_found" })
      end
      local now = os.time()
      if (tonumber(invite.expires_at) or 0) < now then
        friends_race_clear_invite(invite)
        return nk.json_encode({ ok = false, err = "invite_expired" })
      end
      if tostring(invite.to_user_id or "") ~= user_id then
        return nk.json_encode({ ok = false, err = "not_invitee" })
      end

      local from_id = tostring(invite.from_user_id or "")
      local kind = invite.kind == "duel" and "duel" or "race"
      local from_name = tostring(invite.from_username or friends_race_username(from_id))
      local to_name = tostring(invite.to_username or friends_race_username(user_id))

      if not accept then
        friends_race_clear_invite(invite)
        friends_race_notify(from_id, "friends_race_declined", {
          invite_id = invite_id,
          by_user_id = user_id,
          by_username = to_name,
          status = "declined",
          kind = kind,
        }, NOTIFY_CODE_FRIENDS_RACE_UPDATE)
        return nk.json_encode({ ok = true, status = "declined" })
      end

      local token = nk.uuid_v4()
      local capacity_reserved = false
      local claimed, err = Admission.transact_pair(from_id, user_id, function(sender, recipient, writes)
        if Admission.stale(invite, sender, recipient) then return false, "invite_not_found" end
        if arena_busy(from_id, user_id) then return false, "arena_busy" end
        if Admission.busy(from_id, sender) or Admission.busy(user_id, recipient) then return false, "friendly_match_busy" end
        local current, version = friends_race_storage_read("id:" .. invite_id)
        if type(current) ~= "table" then return false, "invite_not_found" end
        if (tonumber(current.expires_at) or 0) < os.time() then return false, "invite_expired" end
        if deps.capacity then
          if not deps.capacity.before(user_id, "friendly", p.capacity_request_id) then return false, "capacity_queued" end
          capacity_reserved = true
        end
        local until_at = os.time() + 120
        sender.match_id, recipient.match_id = nil, nil
        sender.claim, sender.claim_until = token, until_at
        recipient.claim, recipient.claim_until = token, until_at
        current.accept_revision = token
        writes[#writes + 1] = friends_race_invite_write("id:" .. invite_id, current, version)
        return true
      end)
      if not claimed then
        if err == "capacity_queued" then return nk.json_encode(deps.capacity.queued()) end
        if capacity_reserved then deps.capacity.cancel(user_id, "friendly", p.capacity_request_id) end
        return nk.json_encode({ok = false, err = err})
      end

      local created, match_id, reason = pcall(try_match_create, {
        mode = "pvp",
        capacity_owner=user_id,
        pvp_race = kind == "race",
        friendly_match = true,
        invited = {
          { user_id = from_id },
          { user_id = user_id },
        },
      })
      local live_match = created and match_id ~= "" and match_id or nil
      local stored, store_result = pcall(Admission.transact_pair, from_id, user_id, function(sender, recipient)
        if sender.claim ~= token or recipient.claim ~= token then return false end
        sender.claim, sender.claim_until, sender.match_id = nil, nil, live_match
        recipient.claim, recipient.claim_until, recipient.match_id = nil, nil, live_match
        return true
      end)
      if not stored or not store_result then nk.logger_warn("friendly admission state could not be finalized") end
      if not created then error(match_id) end
      if match_id == nil or match_id == "" then
        return nk.json_encode(reason=="capacity_queued" and deps.capacity.queued() or { ok = false, err = "match_create_failed" })
      end

      friends_race_clear_invite(invite)

      local ready = {
        invite_id = invite_id,
        match_id = match_id,
        status = "match_ready",
        kind = kind,
        prep_seconds = FRIENDS_RACE_PREP_SECONDS,
        from_user_id = from_id,
        from_username = from_name,
        to_user_id = user_id,
        to_username = to_name,
      }
      friends_race_notify(from_id, "friends_race_match_ready", ready, NOTIFY_CODE_FRIENDS_RACE_UPDATE)
      friends_race_notify(user_id, "friends_race_match_ready", ready, NOTIFY_CODE_FRIENDS_RACE_UPDATE)

      return nk.json_encode({
        ok = true,
        status = "match_ready",
        kind = kind,
        match_id = match_id,
        prep_seconds = FRIENDS_RACE_PREP_SECONDS,
        opponent_user_id = from_id,
        opponent_username = from_name,
        invite_id = invite_id,
      })
    end)
    if not ok then
      nk.logger_error("duel_friends_race_respond: " .. tostring(result))
      return nk.json_encode({ ok = false, err = "server_error" })
    end
    return result
  end

  --- Аннулирует активные исходящие/входящие предложения игрока (вход в другой матч и т.п.).
  local function duel_friends_race_clear(ctx, payload)
    local ok, result = pcall(function()
      local user_id = ctx and ctx.user_id or ""
      if user_id == nil or user_id == "" then
        return nk.json_encode({ ok = false, err = "unauthorized" })
      end
      local ok_epoch, err_epoch = Guard.assert_client_epoch_matches(user_id, payload)
      if not ok_epoch then
        return nk.json_encode({ ok = false, err = err_epoch })
      end

      friends_race_gc_expired()

      local p = {}
      if payload ~= nil and payload ~= "" then
        local dec_ok, body = pcall(nk.json_decode, payload)
        if dec_ok and type(body) == "table" then p = body end
      end
      local reason = tostring(p.reason or "match_enter")
      if reason == "" then reason = "match_enter" end

      local cleared = clear_pending(user_id, reason)
      return nk.json_encode({ ok = true, cleared = cleared, reason = reason })
    end)
    if not ok then
      nk.logger_error("duel_friends_race_clear: " .. tostring(result))
      return nk.json_encode({ ok = false, err = "server_error" })
    end
    return result
  end

  return {
    duel_friends_race_invite = duel_friends_race_invite,
    duel_friends_race_respond = duel_friends_race_respond,
    duel_friends_race_clear = duel_friends_race_clear,
    cancel_tournament_invites = function(uid)
      local ok, err = pcall(clear_pending, uid, "tournament_queue", true)
      if not ok then nk.logger_warn("arena friend invitation cleanup: " .. tostring(err)) end
    end,
  }
end
