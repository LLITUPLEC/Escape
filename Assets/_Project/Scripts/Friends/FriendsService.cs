using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using Project.Utils;
using UnityEngine;

namespace Project.Friends
{
    public static class FriendsService
    {
        private const string RpcOnlineList = "duel_online_list";
        private const string RpcResolveUsername = "duel_friends_resolve_username";
        private const string RpcFriendsRaceInvite = "duel_friends_race_invite";
        private const string RpcFriendsRaceRespond = "duel_friends_race_respond";
        private const string RpcFriendsRaceClear = "duel_friends_race_clear";
        private const int FriendsPageLimit = 100;

        public static async Task<FriendsListResult> ListFriendsAsync(CancellationToken ct)
        {
            if (NakamaBootstrap.Instance == null)
                return FailFriends("nakama_not_initialized");

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!IsClientReady())
                return FailFriends("nakama_not_ready");

            try
            {
                var onlineIds = await FetchOnlineIdSetAsync(ct).ConfigureAwait(false);
                var collected = new List<FriendListEntry>(32);
                string cursor = null;

                do
                {
                    var page = await NakamaBootstrap.Instance.Client.ListFriendsAsync(
                            NakamaBootstrap.Instance.Session,
                            state: null,
                            limit: FriendsPageLimit,
                            cursor: cursor,
                            canceller: ct)
                        .ConfigureAwait(false);

                    if (page?.Friends != null)
                    {
                        foreach (var friend in page.Friends)
                        {
                            if (friend?.User == null)
                                continue;

                            var state = (FriendRelationState)friend.State;
                            if (state == FriendRelationState.Blocked)
                                continue;

                            var userId = friend.User.Id ?? string.Empty;
                            var username = string.IsNullOrWhiteSpace(friend.User.Username)
                                ? "Survivor"
                                : friend.User.Username.Trim();
                            var online = (!string.IsNullOrEmpty(userId) && onlineIds.Contains(userId))
                                         || friend.User.Online;

                            collected.Add(new FriendListEntry
                            {
                                UserId = userId,
                                Username = username,
                                Online = online,
                                State = state,
                            });
                        }
                    }

                    cursor = page?.Cursor;
                } while (!string.IsNullOrEmpty(cursor) && !ct.IsCancellationRequested);

                // PlayerPrefs только с main thread.
                await MainThreadDispatcher.RunAsync(() => MergeDecorOutgoingInvites(collected))
                    .ConfigureAwait(false);

                collected.Sort((a, b) =>
                {
                    var onlineCmp = b.Online.CompareTo(a.Online);
                    if (onlineCmp != 0) return onlineCmp;
                    var stateCmp = ((int)a.State).CompareTo((int)b.State);
                    if (stateCmp != 0) return stateCmp;
                    return string.Compare(a.Username, b.Username, StringComparison.OrdinalIgnoreCase);
                });

                return new FriendsListResult { Ok = true, Friends = collected.ToArray() };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] ListFriends failed: " + e.Message);
                return FailFriends(e.Message);
            }
        }

        /// <summary>Число входящих заявок (Nakama state = InviteReceived); -1 when no trusted snapshot is available.</summary>
        public static async Task<int> CountIncomingInvitesAsync(CancellationToken ct)
        {
            var bootstrap = NakamaBootstrap.Instance;
            var ownerId = bootstrap?.Session?.UserId;
            if (bootstrap == null || string.IsNullOrEmpty(ownerId))
                return -1;

            try
            {
                await bootstrap.EnsureConnectedAsync(ct).ConfigureAwait(false);
                var client = bootstrap.Client;
                var session = bootstrap.Session;
                if (!bootstrap.IsReady || client == null || session == null || !string.Equals(session.UserId, ownerId, StringComparison.Ordinal))
                    return -1;

                var total = 0;
                string cursor = null;
                do
                {
                    var page = await client.ListFriendsAsync(
                            session,
                            state: (int)FriendRelationState.InviteReceived,
                            limit: FriendsPageLimit,
                            cursor: cursor,
                            canceller: ct)
                        .ConfigureAwait(false);

                    if (page?.Friends != null)
                    {
                        foreach (var friend in page.Friends)
                            if (friend?.User != null && friend.State == (int)FriendRelationState.InviteReceived) total++;
                    }

                    cursor = page?.Cursor;
                } while (!string.IsNullOrEmpty(cursor) && !ct.IsCancellationRequested);

                return total;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] CountIncomingInvites failed: " + e.Message);
                return -1;
            }
        }

        public static async Task<FriendsMutationResult> AddFriendByUsernameAsync(string username, CancellationToken ct)
        {
            var name = (username ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
                return FailMutation("empty_username");

            if (NakamaBootstrap.Instance == null)
                return FailMutation("nakama_not_initialized");

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!IsClientReady())
                return FailMutation("nakama_not_ready");

            var selfName = NakamaBootstrap.Instance.Session?.Username;
            if (!string.IsNullOrWhiteSpace(selfName)
                && string.Equals(selfName.Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return FailMutation("cannot_add_self");
            }

            try
            {
                var resolved = await ResolveUsernameAsync(name, ct).ConfigureAwait(false);
                if (resolved.Ok)
                {
                    var selfId = NakamaBootstrap.Instance.Session?.UserId;
                    if (!string.IsNullOrWhiteSpace(selfId)
                        && string.Equals(selfId.Trim(), resolved.UserId, StringComparison.Ordinal))
                    {
                        return FailMutation("cannot_add_self");
                    }

                    await NakamaBootstrap.Instance.Client.AddFriendsAsync(
                            NakamaBootstrap.Instance.Session,
                            ids: new[] { resolved.UserId },
                            usernames: null,
                            canceller: ct)
                        .ConfigureAwait(false);

                    return new FriendsMutationResult { Ok = true };
                }

                // Фиктивный онлайн-ник: локальная исходящая заявка, без Nakama AddFriends.
                if (string.Equals(resolved.Err, "user_not_found", StringComparison.OrdinalIgnoreCase)
                    && DecorOnlineBots.IsDecorUsername(name))
                {
                    var ownerId = NakamaBootstrap.Instance.Session?.UserId ?? string.Empty;
                    await MainThreadDispatcher.RunAsync(() => DecorOnlineBots.AddOutgoingInvite(ownerId, name))
                        .ConfigureAwait(false);
                    return new FriendsMutationResult { Ok = true };
                }

                // RPC ещё не на сервере — пробуем точный username (как раньше).
                if (!IsRpcUnavailable(resolved.Err))
                    return FailMutation(resolved.Err);

                if (DecorOnlineBots.IsDecorUsername(name))
                {
                    var ownerId = NakamaBootstrap.Instance.Session?.UserId ?? string.Empty;
                    await MainThreadDispatcher.RunAsync(() => DecorOnlineBots.AddOutgoingInvite(ownerId, name))
                        .ConfigureAwait(false);
                    return new FriendsMutationResult { Ok = true };
                }

                await NakamaBootstrap.Instance.Client.AddFriendsAsync(
                        NakamaBootstrap.Instance.Session,
                        ids: null,
                        usernames: new[] { name },
                        canceller: ct)
                    .ConfigureAwait(false);

                return new FriendsMutationResult { Ok = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] AddFriend failed: " + e.Message);
                return FailMutation(e.Message);
            }
        }

        /// <summary>Принять входящую заявку: повторный AddFriends по user id (Nakama → mutual).</summary>
        public static async Task<FriendsMutationResult> AcceptFriendAsync(string userId, CancellationToken ct)
        {
            var id = (userId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(id))
                return FailMutation("empty_target");

            var bootstrap = NakamaBootstrap.Instance;
            var ownerId = bootstrap?.Session?.UserId;
            if (bootstrap == null)
                return FailMutation("nakama_not_initialized");
            if (string.IsNullOrEmpty(ownerId)) return FailMutation("nakama_not_ready");

            await bootstrap.EnsureConnectedAsync(ct).ConfigureAwait(false);
            var client = bootstrap.Client;
            var session = bootstrap.Session;
            if (!bootstrap.IsReady || client == null || session == null)
                return FailMutation("nakama_not_ready");
            if (!string.Equals(ownerId, session.UserId, StringComparison.Ordinal)) return FailMutation("stale_session");

            try
            {
                await client.AddFriendsAsync(
                        session,
                        ids: new[] { id },
                        usernames: null,
                        canceller: ct)
                    .ConfigureAwait(false);

                return new FriendsMutationResult { Ok = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] AcceptFriend failed: " + e.Message);
                return FailMutation(e.Message);
            }
        }

        public static async Task<FriendsMutationResult> DeleteFriendAsync(string userId, string username, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(username))
                return FailMutation("empty_target");

            var bootstrap = NakamaBootstrap.Instance;
            var ownerId = bootstrap?.Session?.UserId;
            if (bootstrap == null)
                return FailMutation("nakama_not_initialized");
            if (string.IsNullOrEmpty(ownerId)) return FailMutation("nakama_not_ready");

            await bootstrap.EnsureConnectedAsync(ct).ConfigureAwait(false);
            var client = bootstrap.Client;
            var session = bootstrap.Session;
            if (!bootstrap.IsReady || client == null || session == null)
                return FailMutation("nakama_not_ready");
            if (!string.Equals(ownerId, session.UserId, StringComparison.Ordinal)) return FailMutation("stale_session");

            try
            {
                if (DecorOnlineBots.IsDecorUserId(userId) || DecorOnlineBots.IsDecorUsername(username))
                {
                    var key = !string.IsNullOrWhiteSpace(userId) ? userId : username;
                    await MainThreadDispatcher.RunAsync(() => DecorOnlineBots.RemoveOutgoingInvite(ownerId, key))
                        .ConfigureAwait(false);
                    return new FriendsMutationResult { Ok = true };
                }

                var ids = string.IsNullOrWhiteSpace(userId)
                    ? null
                    : new[] { userId.Trim() };
                var names = string.IsNullOrWhiteSpace(username)
                    ? null
                    : new[] { username.Trim() };

                await client.DeleteFriendsAsync(
                        session,
                        ids,
                        names,
                        canceller: ct)
                    .ConfigureAwait(false);

                return new FriendsMutationResult { Ok = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] DeleteFriend failed: " + e.Message);
                return FailMutation(e.Message);
            }
        }

        public static async Task<OnlineListResult> ListOnlineAsync(CancellationToken ct, int limit = 50)
        {
            if (NakamaBootstrap.Instance == null)
                return FailOnline("nakama_not_initialized");

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!IsClientReady())
                return FailOnline("nakama_not_ready");

            try
            {
                var body = "{\"limit\":" + Mathf.Clamp(limit, 1, 50) + "}";
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                        NakamaBootstrap.Instance.Session, RpcOnlineList, body, canceller: ct)
                    .ConfigureAwait(false);

                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return FailOnline("empty_payload");

                var model = JsonUtility.FromJson<OnlineListRpcResponse>(payload);
                if (model == null)
                    return FailOnline("parse_failed");
                if (!model.ok)
                    return FailOnline(string.IsNullOrWhiteSpace(model.err) ? "rpc_failed" : model.err);

                var players = model.players ?? Array.Empty<OnlinePlayerDto>();
                var mapped = new OnlinePlayerEntry[players.Length];
                for (var i = 0; i < players.Length; i++)
                {
                    var dto = players[i];
                    var level = dto != null ? dto.level : 1;
                    if (level < 1) level = 1;
                    if (level > 12) level = 12;
                    mapped[i] = new OnlinePlayerEntry
                    {
                        UserId = dto?.user_id ?? string.Empty,
                        Username = string.IsNullOrWhiteSpace(dto?.username) ? "Survivor" : dto.username.Trim(),
                        Level = level,
                    };
                }

                return new OnlineListResult
                {
                    Ok = true,
                    Total = Mathf.Max(0, model.total),
                    Shown = mapped.Length > 0 ? mapped.Length : Mathf.Max(0, model.shown),
                    Players = mapped,
                    OnlineIds = model.online_ids ?? Array.Empty<string>(),
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] ListOnline failed: " + e.Message);
                return FailOnline(e.Message);
            }
        }

        public static async Task<FriendsRaceInviteResult> InviteRaceAsync(string targetUserId, CancellationToken ct, string kind = "race")
        {
            var id = (targetUserId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(id))
                return new FriendsRaceInviteResult { Ok = false, Err = "empty_target" };
            if (NakamaBootstrap.Instance == null)
                return new FriendsRaceInviteResult { Ok = false, Err = "nakama_not_initialized" };

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!IsClientReady())
                return new FriendsRaceInviteResult { Ok = false, Err = "nakama_not_ready" };

            try
            {
                var body = JsonUtility.ToJson(new FriendsRaceInviteRpcRequest
                {
                    target_user_id = id,
                    kind = kind == "duel" ? "duel" : "race",
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                });
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                        NakamaBootstrap.Instance.Session, RpcFriendsRaceInvite, body, canceller: ct)
                    .ConfigureAwait(false);
                var parsed = JsonUtility.FromJson<FriendsRaceInviteRpcResponse>(rpc?.Payload ?? "{}");
                if (parsed == null)
                    return new FriendsRaceInviteResult { Ok = false, Err = "parse_failed" };
                if (!parsed.ok)
                    return new FriendsRaceInviteResult { Ok = false, Err = string.IsNullOrWhiteSpace(parsed.err) ? "server_error" : parsed.err };
                return new FriendsRaceInviteResult
                {
                    Ok = true,
                    InviteId = parsed.invite_id,
                    TargetUsername = parsed.target_username,
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] InviteRace failed: " + e.Message);
                return new FriendsRaceInviteResult { Ok = false, Err = e.Message };
            }
        }

        public static async Task<FriendsRaceRespondResult> RespondRaceInviteAsync(string inviteId, bool accept, CancellationToken ct)
        {
            var id = (inviteId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(id))
                return new FriendsRaceRespondResult { Ok = false, Err = "empty_invite" };
            if (NakamaBootstrap.Instance == null)
                return new FriendsRaceRespondResult { Ok = false, Err = "nakama_not_initialized" };

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!IsClientReady())
                return new FriendsRaceRespondResult { Ok = false, Err = "nakama_not_ready" };

            try
            {
                var body = JsonUtility.ToJson(new FriendsRaceRespondRpcRequest
                {
                    invite_id = id,
                    accept = accept,
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                });
                var boot = NakamaBootstrap.Instance;
                var rpc = accept
                    ? await BattleCapacity.RpcAsync(boot.Session, "friendly", BattleCapacity.NewAttempt(), RpcFriendsRaceRespond, body, ct).ConfigureAwait(false)
                    : await boot.Client.RpcAsync(boot.Session, RpcFriendsRaceRespond, body, canceller: ct).ConfigureAwait(false);
                var parsed = JsonUtility.FromJson<FriendsRaceRespondRpcResponse>(rpc?.Payload ?? "{}");
                if (parsed == null)
                    return new FriendsRaceRespondResult { Ok = false, Err = "parse_failed" };
                if (!parsed.ok)
                    return new FriendsRaceRespondResult { Ok = false, Err = string.IsNullOrWhiteSpace(parsed.err) ? "server_error" : parsed.err };
                return new FriendsRaceRespondResult
                {
                    Ok = true,
                    Status = parsed.status,
                    MatchId = parsed.match_id,
                    PrepSeconds = parsed.prep_seconds,
                    OpponentUserId = parsed.opponent_user_id,
                    OpponentUsername = parsed.opponent_username,
                    Kind = parsed.kind,
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] RespondRaceInvite failed: " + e.Message);
                return new FriendsRaceRespondResult { Ok = false, Err = e.Message };
            }
        }

        /// <summary>
        /// Аннулирует активные исходящие/входящие предложения Спуска (вход в другой матч).
        /// </summary>
        public static async Task<bool> ClearPendingRaceInvitesAsync(string reason, CancellationToken ct)
        {
            if (NakamaBootstrap.Instance == null) return false;
            try
            {
                await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
                if (!IsClientReady()) return false;
                var body = JsonUtility.ToJson(new FriendsRaceClearRpcRequest
                {
                    reason = string.IsNullOrWhiteSpace(reason) ? "match_enter" : reason.Trim(),
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                });
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                        NakamaBootstrap.Instance.Session, RpcFriendsRaceClear, body, canceller: ct)
                    .ConfigureAwait(false);
                var parsed = JsonUtility.FromJson<FriendsRaceClearRpcResponse>(rpc?.Payload ?? "{}");
                return parsed != null && parsed.ok;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] ClearPendingRaceInvites failed: " + e.Message);
                return false;
            }
        }

        public static string DescribeError(string err)
        {
            if (string.IsNullOrWhiteSpace(err))
                return "Неизвестная ошибка";
            if (err.StartsWith("not_enough_", StringComparison.OrdinalIgnoreCase))
                return "Недостаточно ресурсов для входа в Спуск";
            if (err.StartsWith("inviter_not_enough_", StringComparison.OrdinalIgnoreCase))
                return "У друга недостаточно ресурсов для входа";
            return err switch
            {
                "nakama_not_ready" => "Нет соединения с сервером",
                "stale_session" => "Аккаунт изменился. Откройте список друзей заново",
                "nakama_not_initialized" => "Сервер не инициализирован",
                "unauthorized" => "Требуется авторизация",
                "empty_username" => "Введите ник игрока",
                "cannot_add_self" => "Нельзя добавить себя",
                "cannot_invite_self" => "Нельзя пригласить себя",
                "empty_target" => "Игрок не выбран",
                "empty_invite" => "Приглашение не найдено",
                "invalid_invite_kind" => "Неизвестный режим приглашения",
                "empty_payload" => "Пустой ответ сервера",
                "parse_failed" => "Ошибка ответа сервера",
                "server_error" => "Ошибка сервера",
                "user_not_found" => "Игрок не найден",
                "not_friends" => "Можно предлагать только друзьям",
                "invite_already_sent" => "Вы уже отправили предложение",
                "target_busy" => "У игрока уже есть активное предложение",
                "arena_busy" => "Один из игроков уже в очереди или в турнире",
                "friendly_match_busy" => "Один из игроков уже в дружеском бою",
                "invite_not_found" => "Предложение устарело",
                "invite_expired" => "Предложение истекло",
                "match_create_failed" => "Не удалось создать матч",
                "cancelled" => "Предложение отменено",
                _ => err.Contains("not found", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("User not found", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("No valid ID or username", StringComparison.OrdinalIgnoreCase)
                    ? "Игрок не найден"
                    : "Ошибка: " + err,
            };
        }

        [Serializable]
        private sealed class FriendsRaceInviteRpcRequest
        {
            public string kind;
            public string target_user_id;
            public int session_epoch;
        }

        [Serializable]
        private sealed class FriendsRaceRespondRpcRequest
        {
            public string invite_id;
            public bool accept;
            public int session_epoch;
        }

        [Serializable]
        private sealed class FriendsRaceClearRpcRequest
        {
            public string reason;
            public int session_epoch;
        }

        private static void MergeDecorOutgoingInvites(List<FriendListEntry> collected)
        {
            if (collected == null) return;
            var ownerId = NakamaBootstrap.Instance?.Session?.UserId ?? string.Empty;
            var decor = DecorOnlineBots.ListOutgoingAsFriends(ownerId);
            if (decor.Count == 0) return;

            for (var i = 0; i < decor.Count; i++)
            {
                var entry = decor[i];
                if (entry == null) continue;
                var exists = false;
                for (var j = 0; j < collected.Count; j++)
                {
                    var cur = collected[j];
                    if (cur == null) continue;
                    if (!string.IsNullOrEmpty(entry.UserId)
                        && string.Equals(cur.UserId, entry.UserId, StringComparison.Ordinal))
                    {
                        exists = true;
                        break;
                    }

                    if (!string.IsNullOrEmpty(entry.Username)
                        && string.Equals(cur.Username, entry.Username, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                    collected.Add(entry);
            }
        }

        private static async Task<(bool Ok, string Err, string UserId, string Username)> ResolveUsernameAsync(
            string username, CancellationToken ct)
        {
            try
            {
                var body = JsonUtility.ToJson(new ResolveUsernamePayload { username = username });
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                        NakamaBootstrap.Instance.Session, RpcResolveUsername, body, canceller: ct)
                    .ConfigureAwait(false);

                var parsed = JsonUtility.FromJson<ResolveUsernameRpcResponse>(rpc?.Payload ?? "{}");
                if (parsed == null)
                    return (false, "parse_failed", null, null);
                if (!parsed.ok)
                    return (false, string.IsNullOrWhiteSpace(parsed.err) ? "user_not_found" : parsed.err, null, null);
                if (string.IsNullOrWhiteSpace(parsed.user_id))
                    return (false, "user_not_found", null, null);

                return (true, null, parsed.user_id.Trim(),
                    string.IsNullOrWhiteSpace(parsed.username) ? username : parsed.username.Trim());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] ResolveUsername failed: " + e.Message);
                return (false, e.Message, null, null);
            }
        }

        [Serializable]
        private sealed class ResolveUsernamePayload
        {
            public string username;
        }

        private static async Task<HashSet<string>> FetchOnlineIdSetAsync(CancellationToken ct)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var online = await ListOnlineAsync(ct, 50).ConfigureAwait(false);
                if (!online.Ok || online.OnlineIds == null)
                    return set;
                foreach (var id in online.OnlineIds)
                {
                    if (!string.IsNullOrWhiteSpace(id))
                        set.Add(id.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Friends] Online ids for friends status failed: " + e.Message);
            }

            return set;
        }

        private static bool IsRpcUnavailable(string err)
        {
            if (string.IsNullOrWhiteSpace(err)) return false;
            if (string.Equals(err, "user_not_found", StringComparison.OrdinalIgnoreCase))
                return false;
            // Типичные ответы Nakama, если модуль ещё не задеплоен.
            return err.IndexOf("rpc function", StringComparison.OrdinalIgnoreCase) >= 0
                   || err.IndexOf("RPC function", StringComparison.OrdinalIgnoreCase) >= 0
                   || err.IndexOf("not registered", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsClientReady() =>
            NakamaBootstrap.Instance != null
            && NakamaBootstrap.Instance.IsReady
            && NakamaBootstrap.Instance.Client != null
            && NakamaBootstrap.Instance.Session != null;

        private static FriendsListResult FailFriends(string err) =>
            new FriendsListResult { Ok = false, Err = err };

        private static FriendsMutationResult FailMutation(string err) =>
            new FriendsMutationResult { Ok = false, Err = err };

        private static OnlineListResult FailOnline(string err) =>
            new OnlineListResult { Ok = false, Err = err };
    }
}
