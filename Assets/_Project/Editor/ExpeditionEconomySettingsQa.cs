using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Character.UI;
using Project.UI;
using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>Production UI calculations and request serialization with an offline transport.</summary>
    public static class ExpeditionEconomySettingsQa
    {
        private const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        [Serializable] private sealed class Report { public bool passed, networkActions, accountWrites; public List<string> checks = new(); }
        [Serializable] private sealed class RushRequest { public int expected_rush_gold, expected_rush_seconds, slot_index; public string boost_def_id; }
        public static void RunBatch() => Debug.Log(Run());
        public static string Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Edit mode required.");
            var report = new Report();
            var root = new GameObject("OfflineEconomyContract", typeof(RectTransform), typeof(Canvas));
            var hook = typeof(CharacterProfileService).GetField("EditorCraftRushTransportOverride", S);
            var previousHook = hook.GetValue(null);
            void Check(bool condition, string text) { if (!condition) throw new InvalidOperationException(text); report.checks.Add(text); }
            try
            {
                var energy = new EnergyHeaderPurchaseController(root.transform, null, null, null, null, CancellationToken.None);
                Call(energy, "Build");
                var resources = JsonUtility.FromJson<PlayerResourcesRpcResponse>("{\"ok\":true,\"energy\":25,\"energy_max\":20000,\"gold\":1300,\"matter\":5,\"energy_purchase\":{\"schema\":1,\"gold_cost\":600,\"gold_grant\":80,\"matter_cost\":2,\"matter_grant\":60}}");
                Set(energy, "_resources", resources); Call(energy, "Draw");
                var gold = Get(energy, "_gold"); var matter = Get(energy, "_matter");
                Check((int)Get(gold, "UnitPrice") == 600 && (int)Get(gold, "UnitEnergy") == 80 && (int)Call(energy, "MaxQuantity", gold) == 2,
                    "Energy gold offer uses the server price and grant, including affordability");
                Check((int)Get(matter, "UnitPrice") == 2 && (int)Get(matter, "UnitEnergy") == 60 && (int)Call(energy, "MaxQuantity", matter) == 2,
                    "Energy matter offer uses independent server terms");
                resources.energy = 19900;
                Check((int)Call(energy, "MaxQuantity", gold) == 1, "Energy quantities honor actual room using the configured grant");

                var terms = JsonUtility.FromJson<CharacterGetRpcResponse>("{\"ok\":true,\"workshop_rush\":{\"schema\":1,\"gold\":700,\"seconds\":3000,\"boosts\":[{\"def_id\":\"craft_boost_15\",\"seconds\":1500}]}}").workshop_rush;
                var boostMethod = typeof(WorkshopSceneController).GetMethod("RushBoostSeconds", S);
                Check(terms.gold == 700 && terms.seconds == 3000 && (int)boostMethod.Invoke(null, new object[] { terms, "craft_boost_15", 900 }) == 1500,
                    "Workshop price and booster durations deserialize and drive the production lookup");
                RushRequest request = null;
                hook.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((json, _) =>
                { request = JsonUtility.FromJson<RushRequest>(json); return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "offline" }); }));
                CharacterProfileService.WorkshopCraftRushAsync(0, "craft_boost_15", "gear", 2000000000, Guid.NewGuid().ToString(), 0, 1500, CancellationToken.None).GetAwaiter().GetResult();
                Check(request != null && request.slot_index == 0 && request.boost_def_id == "craft_boost_15" && request.expected_rush_gold == 0 && request.expected_rush_seconds == 1500,
                    "Workshop production request binds exactly the displayed boost terms before spending");

                var mineObject = new GameObject("DisabledMineContract"); mineObject.transform.SetParent(root.transform); mineObject.SetActive(false);
                var mine = mineObject.AddComponent<MineSceneController>();
                Set(mine, "_difficulty", "medium"); Set(mine, "_rewardRulesDifficulty", "medium"); Set(mine, "_hasRewardRules", true); Set(mine, "_rewardMultiplier", 2.25f);
                Check((int)Call(mine, "ScaleMineReward", 5) == 12, "Mine reward preview rounds the configured multiplier exactly once");
                Set(mine, "_rewardMultiplier", 0f);
                Check((int)Call(mine, "ScaleMineReward", 5) == 0, "A legitimate zero reward multiplier is distinct from an older server missing terms");
                var summonType = typeof(MineSceneController).GetNestedType("MineSummonTerms", BindingFlags.NonPublic);
                Set(mine, "_summonTerms", JsonUtility.FromJson("{\"schema\":1,\"energy\":0,\"gold\":75}", summonType));
                var summon = Call(mine, "CurrentSummonTerms");
                Check((int)Get(summon, "energy") == 0 && (int)Get(summon, "gold") == 75, "Mine summon quote retains free energy and configured gold");
                var barrierType = typeof(MineSceneController).GetNestedType("BarrierRequirement", BindingFlags.NonPublic);
                var barrier = JsonUtility.FromJson("{\"schema\":1,\"floor\":2,\"ore\":560,\"gold\":0,\"matter\":0,\"key_id\":\"\",\"key_amount\":0,\"level\":0}", barrierType);
                ((System.Collections.IDictionary)Get(mine, "_serverBarrierTerms"))[2] = barrier;
                Set(mine, "_barrierRulesDifficulty", "medium");
                var shownBarrier = Call(mine, "GetBarrierRequirement", 2);
                Check((int)Get(shownBarrier, "ore") == 560 && !ReferenceEquals(barrier, shownBarrier) && (string)Get(shownBarrier, "key_id") == "",
                    "Barrier confirmation uses a copy of the authoritative server requirement, including empty key identity");

                var guidance = new PlayerGuidanceService.State { ok = true, schema = 1, tutorial_status = "legacy", mine_wins = 10, tournament_rules_schema = 1, tournament_unlock_wins = 15 };
                Check(PlayerGuidanceService.Valid(guidance), "Guidance accepts a locked server threshold above the old fixed ten wins");
                guidance.tournaments_unlocked = true;
                Check(!PlayerGuidanceService.Valid(guidance), "Guidance still rejects an eligibility flag that disagrees with the server threshold");
                guidance.tournament_unlock_wins = 0; guidance.mine_wins = 0;
                Check(PlayerGuidanceService.Valid(guidance), "Guidance accepts the configured zero-win threshold");
                report.passed = true;
            }
            finally { hook.SetValue(null, previousHook); UnityEngine.Object.DestroyImmediate(root); }
            const string folder = ".cache/qa/server-economy-settings"; Directory.CreateDirectory(folder);
            var path = folder + "/unity-contract.json"; File.WriteAllText(path, JsonUtility.ToJson(report, true));
            return Path.GetFullPath(path);
        }
        private static object Get(object target, string field) => target.GetType().GetField(field, I).GetValue(target);
        private static void Set(object target, string field, object value) => target.GetType().GetField(field, I).SetValue(target, value);
        private static object Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, I).Invoke(target, args);
    }
}
