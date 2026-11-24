-- Inserted inside duel_test_accounts.lua only in the optional localhost fixture.
-- A session may be proved absent from the list. Membership in this cache can
-- only REMOVE access. An allowed UUID still needs live account and list checks.
function M.remember_unlisted(state, joining)
  local negatives = state._qa_tester_negatives
  if not negatives then return end
  for _, p in ipairs(joining) do negatives[p.user_id] = nil end
  local success, rows = pcall(nk.storage_read, {record_id()})
  if not success or type(rows) ~= "table" then return end
  local listed = {}
  if rows[1] ~= nil then
    local row = rows[1]
    if rows[2] ~= nil or type(row) ~= "table" or row.permission_read ~= 0 or row.permission_write ~= 0 then return end
    local value = row.value
    if type(value) == "string" then
      success, value = pcall(nk.json_decode, value)
      if not success then return end
    end
    local config = normalize(value)
    if not config then return end
    for _, entry in ipairs(config.accounts) do
      if entry.user_id then listed[entry.user_id] = true end
    end
  elseif next(rows) ~= nil then return end
  for _, p in ipairs(joining) do
    if type(p.session_id) == "string" and p.session_id ~= "" and not listed[p.user_id] then
      negatives[p.user_id] = p.session_id
    end
  end
end

function M.sync_users(state, presences)
  local negatives = state._qa_tester_negatives
  if not negatives then return M.allowed_users(presences) end
  local candidates = {}
  for uid, presence in pairs(presences) do
    if not negatives[uid] or negatives[uid] ~= presence.session_id then candidates[uid] = presence end
  end
  return M.allowed_users(candidates)
end
