using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using Project.Utils;
using UnityEngine;

namespace Project.Character
{
    public static class PlayerResourcesService
    {
        private const string RpcPlayerResourcesGet = "duel_player_resources_get";
        private const string RpcPlayerResourcesSpend = "duel_player_resources_spend";
        private const string RpcPveEnergyBuy = "duel_pve_energy_buy";
        private const string PlayerResourcesCacheKey = "nakama.cache.player_resources_v1";
        private static readonly SemaphoreSlim RequestGate = new(1, 1);
        private static long _requestSequence;
        private static long _lastAppliedSequence;
        private static string _loadedScope;
        private static PlayerResourcesRpcResponse _cached;
        private static readonly List<Preview> Previews = new();
        private static int _confirmedGeneration = -1, _confirmedEpoch = -1;

        // Only HUD renderers use these deltas. RPC authorization, inventory and disk cache read the confirmed model.
        public sealed class Preview : IDisposable
        {
            internal long Sequence, Gold, Ore, Matter, Energy, MinerKeys, DarkKeys;
            internal string Scope;
            internal int Epoch, Generation;
            internal global::Nakama.ISession Session;
            public void Dispose()
            {
                if (Previews.Remove(this)) DisplayChanged?.Invoke();
            }
        }

        internal static async Task RefreshAfterUncertainReplyAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try { await GetAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        public static event Action DisplayChanged;

        public static Preview BeginPreview(long gold = 0, long ore = 0, long matter = 0, long energy = 0,
            long minerKeys = 0, long darkKeys = 0)
        {
            var boot = NakamaBootstrap.Instance;
            if (boot?.Session == null || !boot.GameplaySessionAllowed || !TryReadCached(out var wallet) ||
                (gold | ore | matter | energy | minerKeys | darkKeys) == 0 || _confirmedGeneration != boot.AuthenticationGeneration ||
                _confirmedEpoch != NakamaBootstrap.GetLocalSessionEpoch() ||
                wallet.gold < -gold || wallet.ore < -ore || wallet.matter < -matter || wallet.energy < -energy ||
                wallet.miner_key < -minerKeys || wallet.dark_key < -darkKeys) return null;
            var pending = new Preview { Sequence = _lastAppliedSequence, Scope = _loadedScope,
                Epoch = _confirmedEpoch, Generation = _confirmedGeneration, Session = boot.Session,
                Gold = gold, Ore = ore, Matter = matter, Energy = energy, MinerKeys = minerKeys, DarkKeys = darkKeys };
            Previews.Add(pending);
            DisplayChanged?.Invoke();
            return pending;
        }

        public static PlayerResourcesRpcResponse ForDisplay(PlayerResourcesRpcResponse wallet)
        {
            if (wallet == null || Previews.Count == 0 || !ReferenceEquals(_cached, wallet)) return wallet;
            var boot = NakamaBootstrap.Instance;
            if (boot == null || !boot.GameplaySessionAllowed) return wallet;
            var displayed = wallet;
            foreach (var p in Previews)
            {
                // A newer balance can already include any in-flight action.
                if (p.Sequence != _lastAppliedSequence || p.Generation != boot.AuthenticationGeneration ||
                    p.Epoch != NakamaBootstrap.GetLocalSessionEpoch() || !ReferenceEquals(p.Session, boot.Session) ||
                    !LocalAccountCacheScope.IsCurrent(p.Scope)) continue;
                if (ReferenceEquals(displayed, wallet)) displayed = wallet.CopyWallet();
                displayed.ApplyDisplayDelta(p.Gold, p.Ore, p.Matter, p.Energy, Math.Max(wallet.energy, wallet.energy_max), p.MinerKeys, p.DarkKeys);
            }
            return displayed;
        }

        internal static Preview PreviewMineAdmission(MineAdmissionCost[] costs)
        {
            if (costs == null || costs.Length == 0) return null;
            long gold = 0, ore = 0, matter = 0, energy = 0, minerKeys = 0, darkKeys = 0;
            foreach (var cost in costs)
            {
                if (cost == null || cost.amount < 0) return null;
                switch (cost.resource)
                {
                    case "gold": gold -= cost.amount; break;
                    case "ore": ore -= cost.amount; break;
                    case "matter": matter -= cost.amount; break;
                    case "energy": energy -= cost.amount; break;
                    case "miner_key": minerKeys -= cost.amount; break;
                    case "dark_key": darkKeys -= cost.amount; break;
                    default: return null;
                }
            }
            return BeginPreview(gold, ore, matter, energy, minerKeys, darkKeys);
        }

        internal static bool ApplyMineAdmission(string scope, long sequence, MineAdmissionWallet wallet, int energyMax)
        {
            if (!LocalAccountCacheScope.IsCurrent(scope) || wallet?.schema != 1 || wallet.energy < 0 || wallet.energy > energyMax ||
                wallet.ore < 0 || wallet.gold < 0 || wallet.matter < 0 || wallet.miner_key < 0 || wallet.dark_key < 0 ||
                !TryReadCached(out var current) || _lastAppliedSequence > sequence ||
                _confirmedGeneration != NakamaBootstrap.Instance.AuthenticationGeneration || _confirmedEpoch != NakamaBootstrap.GetLocalSessionEpoch()) return false;
            var accepted = current.CopyWallet();
            accepted.gold = wallet.gold;
            accepted.ore = wallet.ore;
            accepted.matter = wallet.matter;
            accepted.energy = wallet.energy;
            accepted.energy_max = energyMax;
            accepted.miner_key = wallet.miner_key;
            accepted.dark_key = wallet.dark_key;
            accepted.keys = wallet.miner_key + wallet.dark_key;
            return ApplySnapshot(scope, NextRequestSequence(), accepted).ok;
        }

        /// <summary>Кэш ресурсов обновился. Событие всегда приходит с Unity main thread.</summary>
        public static event Action CachedResourcesChanged;

        /// <summary>Последний снимок только текущего сервера и текущего пользователя. Только main thread.</summary>
        public static bool TryReadCached(out PlayerResourcesRpcResponse model)
        {
            var scope = LocalAccountCacheScope.Current;
            if (!string.Equals(scope, _loadedScope, StringComparison.Ordinal))
            {
                _loadedScope = scope;
                _cached = null;
                _lastAppliedSequence = 0;
                _confirmedGeneration = _confirmedEpoch = -1;
                Previews.Clear();
                if (PlayerPrefs.HasKey(PlayerResourcesCacheKey)) PlayerPrefs.DeleteKey(PlayerResourcesCacheKey);
            }
            if (_cached == null && scope != null)
            {
                var json = PlayerPrefs.GetString(PlayerResourcesCacheKey + "." + scope, "");
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try { _cached = JsonUtility.FromJson<PlayerResourcesRpcResponse>(json); }
                    catch (ArgumentException) { _cached = null; }
                }
            }
            model = _cached;
            return model != null && model.ok;
        }

        internal static long NextRequestSequence() => Interlocked.Increment(ref _requestSequence);

        internal static PlayerResourcesRpcResponse ApplySnapshot(string scope, long sequence, PlayerResourcesRpcResponse model)
        {
            if (!LocalAccountCacheScope.IsCurrent(scope))
                return Failed("stale_session");
            TryReadCached(out var current);
            // A confirmed progression mutation or a newer resource RPC has already won this race.
            if (sequence < _lastAppliedSequence)
                return current ?? Failed("superseded_response");
            _lastAppliedSequence = sequence;
            _confirmedGeneration = NakamaBootstrap.Instance?.AuthenticationGeneration ?? -1;
            _confirmedEpoch = NakamaBootstrap.GetLocalSessionEpoch();
            var json = JsonUtility.ToJson(model);
            if (current != null && json == JsonUtility.ToJson(current))
            {
                if (Previews.Count != 0) DisplayChanged?.Invoke();
                return current;
            }
            _cached = model;
            PlayerPrefs.SetString(PlayerResourcesCacheKey + "." + scope, json);
            PlayerPrefs.Save();
            CachedResourcesChanged?.Invoke();
            return model;
        }

        /// <summary>Подтверждённый сервером progression (продажа предмета и т.п.). Только main thread.</summary>
        public static void PatchCachedFromProgression(Progression progression)
        {
            var scope = LocalAccountCacheScope.Current;
            if (progression == null || scope == null) return;
            if (progression.localAccountScope != null && !string.Equals(progression.localAccountScope, scope, StringComparison.Ordinal)) return;
            TryReadCached(out var previous);
            var model = new PlayerResourcesRpcResponse
            {
                ok = true,
                gold = Math.Max(0L, progression.gold),
                ore = Math.Max(0L, progression.ore),
                ingots = Math.Max(0L, progression.ingots),
                matter = Math.Max(0L, progression.matter),
                keys = Math.Max(0L, progression.keys),
                energy = Math.Max(0, progression.energy),
                energy_max = Math.Max(0, progression.energy_max),
                energy_regen_cap = progression.energy_regen_cap > 0 ? progression.energy_regen_cap : previous?.energy_regen_cap ?? 0,
                energy_regen_seconds = progression.energy_regen_seconds > 0 ? progression.energy_regen_seconds : previous?.energy_regen_seconds ?? 0,
                energy_purchase = previous?.energy_purchase,
                miner_key = previous?.miner_key ?? 0,
                dark_key = previous?.dark_key ?? 0,
            };
            ApplySnapshot(scope, NextRequestSequence(), model);
        }

        public static Task<PlayerResourcesRpcResponse> GetAsync(CancellationToken ct) =>
            RequestAsync(RpcPlayerResourcesGet, () => "{}", ct);

        public static Task<PlayerResourcesRpcResponse> SpendEnergyAsync(int amount, string reason, CancellationToken ct) =>
            RequestAsync(RpcPlayerResourcesSpend, () => JsonUtility.ToJson(new PlayerResourceSpendRpcRequest
            {
                resource = "energy",
                amount = Math.Max(0, amount),
                reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason,
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
            }), ct, () => BeginPreview(energy: -(long)Math.Max(0, amount)));

        public static Task<PlayerResourcesRpcResponse> BuyEnergyAsync(string mode, CancellationToken ct) =>
            BuyEnergyAsync(mode, count: 1, ct);

        public static Task<PlayerResourcesRpcResponse> BuyEnergyAsync(string mode, int count, CancellationToken ct)
        {
            TryReadCached(out var model);
            var terms = model?.energy_purchase;
            return BuyEnergyAsync(mode, count,
                mode == "matter" ? terms?.matter_cost ?? 1 : terms?.gold_cost ?? 1000,
                mode == "matter" ? terms?.matter_grant ?? 100 : terms?.gold_grant ?? 100, ct);
        }

        public static Task<PlayerResourcesRpcResponse> BuyEnergyAsync(string mode, int count, int expectedCost, int expectedGrant, CancellationToken ct)
        {
            if (!string.Equals(mode, "matter", StringComparison.Ordinal) && !string.Equals(mode, "gold", StringComparison.Ordinal))
                return Task.FromResult(Failed("bad_mode"));
            return RequestAsync(RpcPveEnergyBuy, () => JsonUtility.ToJson(new EnergyBuyRpcRequest
            {
                mode = mode,
                count = Math.Clamp(count, 1, 50),
                expected_unit_cost = expectedCost,
                expected_unit_grant = expectedGrant,
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
            }), ct, () => BeginPreview(
                gold: mode == "gold" ? -(long)Math.Clamp(count, 1, 50) * expectedCost : 0,
                matter: mode == "matter" ? -(long)Math.Clamp(count, 1, 50) * expectedCost : 0,
                energy: (long)Math.Clamp(count, 1, 50) * expectedGrant));
        }

        private static async Task<PlayerResourcesRpcResponse> RequestAsync(string rpcId, Func<string> buildPayload, CancellationToken ct, Func<Preview> predict = null)
        {
            var bootstrap = NakamaBootstrap.Instance;
            if (bootstrap == null) return Failed("nakama_not_initialized");
            var requested = await MainThreadDispatcher.RunAsync(() => (scope: LocalAccountCacheScope.Current,
                session: bootstrap.Session, generation: bootstrap.AuthenticationGeneration, preview: ct.IsCancellationRequested ? null : predict?.Invoke())).ConfigureAwait(false);
            bool held = false, submitted = false, confirmed = false, needsRefresh = false;
            try
            {
                await RequestGate.WaitAsync(ct).ConfigureAwait(false);
                held = true;
                await bootstrap.EnsureConnectedAsync(ct).ConfigureAwait(false);
                if (!bootstrap.IsReady || bootstrap.Client == null || bootstrap.Session == null)
                    return Failed("nakama_not_ready");
                var session = bootstrap.Session;
                var generation = bootstrap.AuthenticationGeneration;
                var epoch = NakamaBootstrap.GetLocalSessionEpoch();
                var scope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (scope == null || !ReferenceEquals(session, bootstrap.Session)) return Failed("stale_session");
                if (requested.scope != null && !string.Equals(requested.scope, scope, StringComparison.Ordinal)) return Failed("stale_session");
                if (predict != null && (!ReferenceEquals(session, requested.session) || generation != requested.generation)) return Failed("stale_session");
                var payload = buildPayload();
                var sequence = NextRequestSequence();
                submitted = true;
                var rpc = await bootstrap.Client.RpcAsync(session, rpcId, payload, canceller: ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(rpc?.Payload)) return Failed("empty_payload");
                var model = JsonUtility.FromJson<PlayerResourcesRpcResponse>(rpc.Payload);
                if (model == null) return Failed("parse_failed");
                if (!model.ok) return model;
                // PlayerPrefs and subscribers mutate Unity UI: never call them from the Nakama worker thread.
                var result = await MainThreadDispatcher.RunAsync(() =>
                {
                    if (!ReferenceEquals(session, bootstrap.Session) || generation != bootstrap.AuthenticationGeneration ||
                        epoch != NakamaBootstrap.GetLocalSessionEpoch() || ct.IsCancellationRequested) return Failed("stale_session");
                    // A concurrent shop receipt or progression update may already include this mutation.
                    // Preserve the newer snapshot and read the final wallet when the two responses overlap.
                    needsRefresh = predict != null && sequence < _lastAppliedSequence;
                    return ApplySnapshot(scope, predict != null && !needsRefresh ? NextRequestSequence() : sequence, model);
                }).ConfigureAwait(false);
                confirmed = result?.ok == true;
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { return Failed(e.Message); }
            finally
            {
                if (held) RequestGate.Release();
                if (predict != null) await MainThreadDispatcher.RunAsync(() =>
                {
                    requested.preview?.Dispose();
                    if (submitted && (!confirmed || needsRefresh) && ReferenceEquals(requested.session, bootstrap.Session) &&
                        requested.generation == bootstrap.AuthenticationGeneration && LocalAccountCacheScope.IsCurrent(requested.scope))
                        _ = RefreshAfterUncertainReplyAsync();
                }).ConfigureAwait(false);
            }
        }

        private static PlayerResourcesRpcResponse Failed(string error) => new() { ok = false, err = error };
    }
}
