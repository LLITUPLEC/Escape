using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using UnityEngine;

namespace Project.Character
{
    [Serializable]
    public sealed class ShelterSnapshot
    {
        public bool ok;
        public string username;
        public int played, wins, losses, level, xp;
        public PlayerResourcesRpcResponse resources;
        public ServerAuraGetRpcResponse aura;
        public int[] workshop_ready_at;

        internal bool Complete => ok && level > 0 && xp >= 0 && !string.IsNullOrWhiteSpace(username) && resources?.ok == true;

        // An older deployment can serve the same screen with its existing endpoints.
        // Retry the combined endpoint on the next authentication.
        private static WeakReference<global::Nakama.ISession> _legacySession;

        internal static async Task<ShelterSnapshot> ReadAsync(NakamaBootstrap bootstrap, CancellationToken token)
        {
            var session = bootstrap.Session;
            var client = bootstrap.Client;
            if (_legacySession == null || !_legacySession.TryGetTarget(out var legacySession) || !ReferenceEquals(session, legacySession))
            {
                try
                {
                    var rpc = await client.RpcAsync(session, "duel_shelter_get", "{}", canceller: token);
                    return JsonUtility.FromJson<ShelterSnapshot>(rpc?.Payload ?? "{}");
                }
                catch (global::Nakama.ApiResponseException error) when (error.StatusCode == 404)
                {
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(session, bootstrap.Session)) return null;
                    _legacySession = new WeakReference<global::Nakama.ISession>(session);
                }
            }

            var profileTask = CharacterProfileService.GetAsync(token);
            var nameTask = NicknameService.GetStatusAsync(token);
            var resourcesTask = PlayerResourcesService.GetAsync(token);
            var statsTask = client.RpcAsync(session, "duel_match3_stats_get", "{}", canceller: token);
            var auraTask = ServerAuraRpc.GetAsync(client, session, token);
            await Task.WhenAll(profileTask, nameTask, resourcesTask, statsTask, auraTask);
            var profile = profileTask.Result;
            var stats = JsonUtility.FromJson<ShelterSnapshot>(statsTask.Result?.Payload ?? "{}");
            if (stats?.ok != true || profile?.ok != true || profile.progression == null || nameTask.Result?.ok != true) return null;
            stats.level = profile.progression.level;
            stats.xp = profile.progression.xp;
            stats.username = nameTask.Result.username;
            stats.resources = resourcesTask.Result;
            stats.aura = auraTask.Result;
            stats.workshop_ready_at = WorkshopDeadlines(profile);
            return stats;
        }

        internal static int[] WorkshopDeadlines(CharacterGetRpcResponse profile)
        {
            var outputs = profile.workshop_output_def_ids;
            var ends = profile.workshop_ends_at;
            var deadlines = new List<int>();
            for (var i = 0; outputs != null && i < Math.Min(outputs.Length, EquipmentSlots.Count); i++)
                if (!string.IsNullOrEmpty(outputs[i])) deadlines.Add(ends != null && i < ends.Length ? ends[i] : 0);
            return deadlines.ToArray();
        }
    }
}
