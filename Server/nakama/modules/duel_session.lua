local nk = require("nakama")
local function load(name)
  local ok, module = pcall(require, "modules." .. name)
  if ok then return module end
  return require(name)
end

local RateLimit = load("duel_api_rate_limit")
local AccountGender = load("duel_account_gender")
local Authority = load("duel_session_authority")

nk.register_req_before(function(_ctx, payload)
  local device = type(payload) == "table" and type(payload.account) == "table" and payload.account.id
  if type(device) == "string" and #device >= 10 and #device <= 128 then
    local ok, rows = pcall(nk.sql_query, [[
      SELECT EXISTS (
        SELECT 1 FROM user_device d JOIN users u ON u.id = d.user_id
        WHERE d.id = $1 AND NULLIF(u.email, '') IS NOT NULL
      ) AS requires_email
    ]], { device })
    if not ok or type(rows) ~= "table" or not rows[1] then
      error({ "session_authority_unavailable", 14 })
    end
    if rows[1].requires_email then
      -- Published clients with a saved email open password sign-in on HTTP 404.
      if payload.create == false then error({ "session_reauthentication_required", 5 }) end
      error({ "session_reauthentication_required", 16 })
    end
  end
  return Authority.prepare_auth(payload)
end, "AuthenticateDevice")

nk.register_req_after(function(ctx, session, request)
  local admitted, epoch = pcall(Authority.admit, ctx, "email")
  if not admitted or not epoch then nk.logger_error("Email session admission failed") end
  local gender_synced = pcall(AccountGender.after_email, ctx, session, request)
  if not gender_synced then nk.logger_error("Email account identity initialization failed") end
end, "AuthenticateEmail")

nk.register_req_before(function(_ctx, payload)
  return Authority.prepare_refresh(payload)
end, "SessionRefresh")

nk.register_req_before(Authority.prepare_logout, "SessionLogout")

-- These methods are still called directly by the Unity client or expose player
-- data outside the game's RPCs. Check the same authority before Nakama handles them.
for _, method in ipairs({ "GetAccount", "GetUsers", "ListFriends", "AddFriends", "DeleteFriends",
    "BlockFriends", "ListMatches", "ListNotifications", "DeleteNotifications", "ReadStorageObjects",
    "ListStorageObjects", "DeleteAccount", "LinkDevice" }) do
  nk.register_req_before(function(ctx, payload)
    Authority.require_current(ctx)
    return payload
  end, method)
end

nk.register_req_before(function(ctx, payload)
  Authority.require_current(ctx)
  local email, password = type(payload) == "table" and payload.email, type(payload) == "table" and payload.password
  if type(email) ~= "string" or #email < 10 or #email > 255 or email:find("[%s%c]")
    or not email:match("^.+@.+%..+$") or type(password) ~= "string" or #password < 8 or #password > 72 then
    error({ "invalid_email_credentials", 3 })
  end
  Authority.reserve_email_link(ctx)
  return payload
end, "LinkEmail")

-- Escape offers only device registration for guests and password sign-in for
-- registered accounts. Do not let unused Nakama providers mint alternate logins.
for _, method in ipairs({ "UnlinkEmail", "UnlinkDevice", "AuthenticateCustom", "LinkCustom", "AuthenticateApple", "LinkApple",
    "AuthenticateFacebook", "LinkFacebook", "AuthenticateFacebookInstantGame", "LinkFacebookInstantGame",
    "AuthenticateGameCenter", "LinkGameCenter", "AuthenticateGoogle", "LinkGoogle", "AuthenticateSteam", "LinkSteam" }) do
  nk.register_req_before(function()
    error({ "authentication_method_disabled", 7 })
  end, method)
end

local function current_epoch(ctx)
  return nk.json_encode({ ok = true, session_epoch = ctx.escape_session_epoch })
end

-- Also used by the private WebSocket gateway subrequest. A connection needs
-- one authoritative read, with no rate-state write or gameplay maintenance.
RateLimit.register_transient_rpc(current_epoch, "duel_session_epoch_get", "read")
-- Old APKs still call this after restore. Only native authentication changes
-- the active session. An accepted refresh and a reconnect keep the same epoch.
RateLimit.register_rpc(current_epoch, "duel_session_claim")
