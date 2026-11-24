using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using Project.Utils;
using UnityEngine;

namespace Project.Character
{
    [Serializable]
    public sealed class NicknameStatusRpcResponse
    {
        public bool ok;
        public string err;
        public string username;
        public int nickname_changes;
        public long next_change_gold_cost;
        public bool free_change_available;
        public int min_len;
        public int max_len;
    }

    [Serializable]
    public sealed class NicknameChangeRpcResponse
    {
        public bool ok;
        public string err;
        public string username;
        public int nickname_changes;
        public long next_change_gold_cost;
        public long gold_spent;
        public long need;
        public long gold;
        public PlayerResourcesRpcResponse resources;
        public Progression progression;
    }

    /// <summary>Смена Nakama Username (1-я бесплатно, далее за золото).</summary>
    public static class NicknameService
    {
        public const string RpcStatusGet = "duel_nickname_status_get";
        public const string RpcChange = "duel_nickname_change";
        private const string UsernameCachePrefix = "nakama.ui.username.by_account.";

        internal static string CachedUsername()
        {
            var scope = LocalAccountCacheScope.Current;
            return scope != null ? PlayerPrefs.GetString(UsernameCachePrefix + scope, "") : "";
        }

        internal static void RememberUsername(string scope, string value)
        {
            if (!LocalAccountCacheScope.IsCurrent(scope) || string.IsNullOrWhiteSpace(value)) return;
            var key = UsernameCachePrefix + scope;
            if (PlayerPrefs.GetString(key, "") == value) return;
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        /// <summary>Ник успешно изменён на сервере — обновить HUD и кэш.</summary>
        public static event Action<string> UsernameChanged;

        private static void NotifyUsernameChanged(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return;
            // Called inside the confirmed session's main-thread mutation.
            RememberUsername(LocalAccountCacheScope.Current, username.Trim());
            UsernameChanged?.Invoke(username.Trim());
        }

        public static async Task<NicknameStatusRpcResponse> GetStatusAsync(CancellationToken ct)
        {
            if (NakamaBootstrap.Instance == null)
                return new NicknameStatusRpcResponse { ok = false, err = "nakama_not_initialized" };

            var requestedScope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                return new NicknameStatusRpcResponse { ok = false, err = "nakama_not_ready" };

            try
            {
                var session = NakamaBootstrap.Instance.Session;
                var scope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (!ReferenceEquals(session, NakamaBootstrap.Instance.Session) || scope == null ||
                    requestedScope != null && !string.Equals(requestedScope, scope, StringComparison.Ordinal))
                    return new NicknameStatusRpcResponse { ok = false, err = "stale_session" };
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    session, RpcStatusGet, "{}", canceller: ct).ConfigureAwait(false);
                var parsed = JsonUtility.FromJson<NicknameStatusRpcResponse>(rpc?.Payload ?? "{}");
                var accepted = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.IsCurrent(scope) &&
                    ReferenceEquals(session, NakamaBootstrap.Instance?.Session)).ConfigureAwait(false);
                if (!accepted) return new NicknameStatusRpcResponse { ok = false, err = "stale_session" };
                return parsed ?? new NicknameStatusRpcResponse { ok = false, err = "bad_payload" };
            }
            catch (Exception e)
            {
                return new NicknameStatusRpcResponse { ok = false, err = e.Message };
            }
        }

        public static Task<NicknameChangeRpcResponse> ChangeAsync(string username, CancellationToken ct) =>
            ChangeAsync(username, null, null, ct);

        public static async Task<NicknameChangeRpcResponse> ChangeAsync(string username, long? expectedGoldCost, int? expectedChanges, CancellationToken ct)
        {
            if (NakamaBootstrap.Instance == null)
                return new NicknameChangeRpcResponse { ok = false, err = "nakama_not_initialized" };

            var requestedScope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                return new NicknameChangeRpcResponse { ok = false, err = "nakama_not_ready" };

            // PlayerPrefs только с main thread (иначе GetString/GetInt exception).
            var sessionEpoch = await MainThreadDispatcher
                .RunAsync(NakamaBootstrap.GetLocalSessionEpoch)
                .ConfigureAwait(false);
            var generation = NakamaBootstrap.Instance.AuthenticationGeneration;

            var body = JsonUtility.ToJson(new NicknameChangePayload
            {
                session_epoch = sessionEpoch,
                username = username ?? "",
            });
            if (expectedGoldCost.HasValue && expectedChanges.HasValue)
                body = body.Substring(0, body.Length - 1) + ",\"expected_gold_cost\":" + expectedGoldCost.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    ",\"expected_nickname_changes\":" + expectedChanges.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

            try
            {
                var session = NakamaBootstrap.Instance.Session;
                var scope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (!ReferenceEquals(session, NakamaBootstrap.Instance.Session)
                    || (requestedScope != null && !string.Equals(requestedScope, scope, StringComparison.Ordinal)))
                    return new NicknameChangeRpcResponse { ok = false, err = "stale_session" };
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    session, RpcChange, body, canceller: ct).ConfigureAwait(false);
                var parsed = JsonUtility.FromJson<NicknameChangeRpcResponse>(rpc?.Payload ?? "{}");
                if (parsed == null)
                    return new NicknameChangeRpcResponse { ok = false, err = "bad_payload" };
                var accepted = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.IsCurrent(scope) &&
                    ReferenceEquals(session, NakamaBootstrap.Instance?.Session)).ConfigureAwait(false);
                if (!accepted) return new NicknameChangeRpcResponse { ok = false, err = "stale_session" };

                if (parsed.ok && !string.IsNullOrWhiteSpace(parsed.username))
                {
                    var applied = await MainThreadDispatcher.RunAsync(() =>
                    {
                        if (!LocalAccountCacheScope.IsCurrent(scope) || !ReferenceEquals(session, NakamaBootstrap.Instance?.Session) ||
                            generation != NakamaBootstrap.Instance.AuthenticationGeneration || sessionEpoch != NakamaBootstrap.GetLocalSessionEpoch()) return false;
                        if (parsed.progression != null) parsed.progression.localAccountScope = scope;
                        if (parsed.progression != null)
                            PlayerResourcesService.PatchCachedFromProgression(parsed.progression);
                        else if (parsed.resources != null && parsed.resources.ok)
                        {
                            var prog = new Progression
                            {
                                localAccountScope = scope,
                                gold = parsed.resources.gold,
                                ore = parsed.resources.ore,
                                ingots = parsed.resources.ingots,
                                matter = parsed.resources.matter,
                                keys = parsed.resources.keys,
                                energy = parsed.resources.energy,
                                energy_max = parsed.resources.energy_max,
                                energy_regen_cap = parsed.resources.energy_regen_cap,
                            };
                            PlayerResourcesService.PatchCachedFromProgression(prog);
                        }

                        NotifyUsernameChanged(parsed.username);
                        return true;
                    }).ConfigureAwait(false);
                    if (!applied) return new NicknameChangeRpcResponse { ok = false, err = "stale_session" };
                }

                return parsed;
            }
            catch (Exception e)
            {
                return new NicknameChangeRpcResponse { ok = false, err = e.Message };
            }
        }

        public static string DescribeError(NicknameChangeRpcResponse r)
        {
            if (r == null) return "Неизвестная ошибка.";
            return (r.err ?? "") switch
            {
                "bad_length" => "Ник должен быть от 3 до 17 символов.",
                "bad_chars" => "Только латиница, цифры и _.",
                "same_username" => "Это уже ваш текущий ник.",
                "username_taken" => "Этот ник уже занят.",
                "not_enough_gold" => $"Не хватает золота (нужно {Math.Max(0, r.need)}).",
                "nickname_quote_changed" => "Условия смены ника обновились. Проверьте стоимость и нажмите «Сохранить» ещё раз.",
                "unauthorized" => "Нет сессии.",
                "session_epoch_mismatch" => "Сессия устарела. Перезайдите.",
                "stale_session" => "Аккаунт изменился. Откройте редактор ника ещё раз.",
                _ => string.IsNullOrWhiteSpace(r.err) ? "Не удалось сменить ник." : r.err,
            };
        }

        [Serializable]
        private sealed class NicknameChangePayload
        {
            public int session_epoch;
            public string username;
        }
    }
}
