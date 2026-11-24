using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Project.Character;
using Project.Friends;
using Project.Nakama;
using Project.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>Uses the shipped hydration, loading-cover, connection-notice and tournament-footer code; no transport, credentials or preferences.</summary>
    public static class ExpeditionInitialStateQa
    {
        private const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
        [Serializable] private sealed class Report
        {
            public bool passed, networkActions, accountWrites, preferenceWrites;
            public string utc;
            public List<string> checks = new();
        }

        public static void RunBatch()
        {
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            Debug.Log(Run());
        }

        public static string Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Edit mode required.");
            var originalScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            var instance = typeof(NakamaBootstrap).GetField("<Instance>k__BackingField", S);
            var previousBootstrap = instance.GetValue(null);
            var witness = typeof(ExpeditionResourceHeader).GetField("_hydratedAccountScope", S);
            var previousWitness = witness.GetValue(null);
            NakamaConnectionConfig config = null;
            var report = new Report { utc = DateTime.UtcNow.ToString("O") };
            try
            {
                var bootRoot = new GameObject("DisabledOfflineBootstrap"); bootRoot.SetActive(false);
                var bootstrap = bootRoot.AddComponent<NakamaBootstrap>();
                config = ScriptableObject.CreateInstance<NakamaConnectionConfig>(); config.host = "offline.invalid";
                bootstrap.Config = config;
                var session = (global::Nakama.ISession)FormatterServices.GetUninitializedObject(typeof(global::Nakama.Session));
                var userId = typeof(global::Nakama.Session).GetField("<UserId>k__BackingField", I);
                userId.SetValue(session, "11111111-2222-3333-4444-555555555555");
                Set(bootstrap, "<Session>k__BackingField", session); instance.SetValue(null, bootstrap);
                witness.SetValue(null, null);
                var scope = LocalAccountCacheScope.Current;
                Check(scope != null && bootstrap.Client == null && !bootRoot.activeInHierarchy, "Disabled bootstrap has an account scope without running authentication", report);
                Check(!bootstrap.InitialSetupCompleted && !bootstrap.InitialSetupFailed, "Pending initial setup is neither successful nor failed", report);
                Set(bootstrap, "<Client>k__BackingField", new global::Nakama.Client("http", "offline.invalid", 7350, "offline-fixture"));
                try
                {
                    var socket = (global::Nakama.ISocket)Invoke(bootstrap, "CreateAndWireSocket", Array.Empty<object>());
                    Check(!socket.IsConnected && (TimeSpan)Get(socket, "_sendTimeoutSec") == TimeSpan.FromSeconds(12),
                        "The configured Nakama socket allows the full twelve-second heartbeat deadline without connecting", report);
                }
                finally { Set(bootstrap, "<Client>k__BackingField", null); }
                VerifyResourceDisplay(bootstrap, scope, report);
                VerifyAdmissionUi(report);

                var headerRoot = new GameObject("OfflineHydrationHeader"); headerRoot.SetActive(false);
                var header = headerRoot.AddComponent<ExpeditionResourceHeader>();
                foreach (var field in new[] { "_name", "_energy", "_gold", "_ore", "_level" })
                {
                    var label = new GameObject(field, typeof(RectTransform), typeof(TextMeshProUGUI));
                    label.transform.SetParent(headerRoot.transform, false); Set(header, field, label.GetComponent<TMP_Text>());
                }
                Invoke(header, "SyncAccountScope", Array.Empty<object>()); Set(header, "_profileVersion", 7);
                Invoke(header, "RenderResources", new object[] { null });
                Check(Label(header, "_energy") == "—" && Label(header, "_gold") == "—" && Label(header, "_ore") == "—", "Unhydrated resources show dashes without loading a persisted default", report);
                var snapshot = JsonUtility.FromJson<ShelterSnapshot>("{\"ok\":true,\"username\":\"Шахтёр QA\",\"level\":12,\"xp\":0,\"resources\":{\"ok\":true,\"energy\":37,\"gold\":246,\"ore\":19},\"workshop_ready_at\":[0,1600000000]}");
                bool Apply(ShelterSnapshot value, string owner, int version, CancellationToken token) =>
                    (bool)Invoke(header, "TryApplyHydration", new object[] { value, owner, version, token });
                Check(!Apply(null, scope, 7, default) && !Apply(new ShelterSnapshot { ok = true, level = 1, resources = snapshot.resources }, scope, 7, default) &&
                    !Apply(new ShelterSnapshot { ok = true, level = 1, username = "invalid" }, scope, 7, default), "Missing name or wallet cannot hydrate the account", report);
                Check(!Apply(new ShelterSnapshot { ok = true, username = "invalid", resources = snapshot.resources }, scope, 7, default) &&
                    !Apply(new ShelterSnapshot { level = 1, username = "invalid", resources = snapshot.resources }, scope, 7, default), "Incomplete progression and failed responses are rejected", report);
                Check(!Apply(snapshot, "previous-account", 7, default) && !Apply(snapshot, scope, 6, default) && !Apply(snapshot, scope, 7, new CancellationToken(true)), "Stale account, superseded request and cancelled response are rejected", report);
                Check(!header.HydratedCurrentAccount && !ExpeditionResourceHeader.AccountHasHydratedThisSession && Label(header, "_energy") == "—", "Rejected responses cannot mark loading complete or expose partial values", report);
                Check(Apply(snapshot, scope, 7, default) && header.HydratedCurrentAccount && ExpeditionResourceHeader.AccountHasHydratedThisSession, "A complete same-account server snapshot opens the hydration gate", report);
                Check(Label(header, "_name") == "Шахтёр QA" && Label(header, "_level") == "Уровень 12" && Label(header, "_energy") == "37" && Label(header, "_gold") == "246" && Label(header, "_ore") == "19", "Hydration renders actual name, level and resources from JsonUtility RPC DTOs", report);
                Invoke(header, "OnName", new object[] { "Новый ник QA" });
                var mutation = new CharacterGetRpcResponse { ok = true, progression = new Progression { level = 13, xp = 10000, localAccountScope = scope } };
                Invoke(header, "OnCharacterMutation", new object[] { mutation });
                var late = JsonUtility.FromJson<ShelterSnapshot>("{\"ok\":true,\"username\":\"old\",\"level\":12,\"xp\":0,\"resources\":{\"ok\":true}}");
                Invoke(header, "ApplyConcurrentChanges", new object[] { late, 0, 0 });
                Check(Label(header, "_name") == "Новый ник QA" && Label(header, "_level") == "Уровень 13" && late.username == "Новый ник QA" &&
                      late.level == 13 && late.xp == 10000, "Confirmed rename and character progress survive an older in-flight snapshot", report);
                Set(header, "_sessionEpoch", NakamaBootstrap.GetLocalSessionEpoch() + 1);
                Check(!header.HydratedCurrentAccount && !Apply(late, scope, 7, default), "A new login epoch rejects a delayed same-account reply", report);
                Set(header, "_sessionEpoch", NakamaBootstrap.GetLocalSessionEpoch());
                userId.SetValue(session, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                Check(!header.HydratedCurrentAccount && !ExpeditionResourceHeader.AccountHasHydratedThisSession && !Apply(snapshot, scope, 7, default), "Changing account immediately invalidates the old hydration witness and in-flight data", report);

                VerifyInviteRefresh(report);
                VerifyCover(scene, report);
                VerifyConnectionNotice(report);
                VerifyTournamentFooter(report);
                report.passed = true;
                var path = ".cache/qa/startup-ui/initial-state-and-arena-footer.json";
                Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, JsonUtility.ToJson(report, true));
                return report.checks.Count + " startup/loading and tournament footer checks passed. No network, account or preference actions. " + Path.GetFullPath(path);
            }
            finally
            {
                instance.SetValue(null, previousBootstrap); witness.SetValue(null, previousWitness);
                if (originalScene.IsValid()) SceneManager.SetActiveScene(originalScene);
                EditorSceneManager.CloseScene(scene, true);
                if (config != null) UnityEngine.Object.DestroyImmediate(config);
            }
        }

        private static void VerifyResourceDisplay(NakamaBootstrap bootstrap, string scope, Report report)
        {
            var service = typeof(PlayerResourcesService);
            var wallet = new PlayerResourcesRpcResponse { ok = true, gold = 100, ore = 5, energy = 2, energy_max = 10 };
            var previous = new Dictionary<FieldInfo, object>();
            void Fixture(string name, object value)
            {
                var field = service.GetField(name, S);
                previous.Add(field, field.GetValue(null)); field.SetValue(null, value);
            }
            Fixture("_loadedScope", scope);
            Fixture("_cached", wallet);
            Fixture("_lastAppliedSequence", 50L);
            Fixture("_confirmedGeneration", bootstrap.AuthenticationGeneration);
            Fixture("_confirmedEpoch", NakamaBootstrap.GetLocalSessionEpoch());
            try
            {
                using var purchase = PlayerResourcesService.BeginPreview(gold: -60, energy: 100);
                using var reward = PlayerResourcesService.BeginPreview(ore: 20);
                var shown = PlayerResourcesService.ForDisplay(wallet);
                Check(purchase != null && reward != null && shown.gold == 40 && shown.ore == 25 && shown.energy == 10,
                    "Overlapping shop and reward previews appear immediately and respect the energy cap", report);
                Check(PlayerResourcesService.TryReadCached(out var stored) && ReferenceEquals(stored, wallet) && wallet.gold == 100 &&
                    wallet.ore == 5 && wallet.energy == 2 && PlayerResourcesService.BeginPreview(ore: -24) == null,
                    "Projections leave the confirmed wallet unchanged and cannot finance another action", report);
                purchase.Dispose();
                Check(PlayerResourcesService.ForDisplay(wallet).gold == 100 && PlayerResourcesService.ForDisplay(wallet).ore == 25,
                    "A rejected purchase rolls back independently of another pending reward", report);
                var original = bootstrap.Session;
                try
                {
                    Set(bootstrap, "<Session>k__BackingField", null);
                    Check(ReferenceEquals(wallet, PlayerResourcesService.ForDisplay(wallet)), "Logout immediately hides every pending projection", report);
                }
                finally { Set(bootstrap, "<Session>k__BackingField", original); }
                service.GetField("_lastAppliedSequence", S).SetValue(null, 51L);
                Check(ReferenceEquals(wallet, PlayerResourcesService.ForDisplay(wallet)), "A newer confirmed balance supersedes in-flight projections", report);
            }
            finally { foreach (var pair in previous) pair.Key.SetValue(null, pair.Value); }
        }

        private static void VerifyAdmissionUi(Report report)
        {
            var decision = typeof(BattleCapacity).GetMethod("IsQueued", S);
            bool Queued(string json) => (bool)decision.Invoke(null, new object[] { json });
            Check(Queued("{\"ok\":false,\"err\":\"capacity_queued\"}") && !Queued("{\"ok\":true}") &&
                !Queued("{\"ok\":false,\"err\":\"not_enough_energy\"}") && !Queued(null),
                "Only an explicit capacity rejection can retry a game operation", report);
            var transient = typeof(BattleCapacity).Assembly.GetType("Project.Nakama.BattleCapacityQueue").GetMethod("IsTransientWaitError", S);
            bool Retry(Exception error) => (bool)transient.Invoke(null, new object[] { error });
            Check(Retry(new TimeoutException()) && Retry(new OperationCanceledException()) && !Retry(new InvalidOperationException()),
                "An ambiguous queue poll is retryable without repeating the paid operation", report);
            var type = typeof(BattleCapacity).Assembly.GetType("Project.Nakama.CapacityWaitDialog");
            using var cancel = new CancellationTokenSource();
            var count = 0;
            var view = (Component)type.GetMethod("Open", S).Invoke(null, new object[] { cancel, (Action)(() => count++) });
            try
            {
                var button = view.GetComponentInChildren<Button>();
                button.onClick.Invoke(); button.onClick.Invoke();
                Check(cancel.IsCancellationRequested && count == 1, "Leaving the waiting dialog cancels exactly once", report);
            }
            finally { UnityEngine.Object.DestroyImmediate(view.gameObject); }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/MainMenu/MainMenuHudOverlay.prefab");
            var badge = Array.Find(prefab.GetComponentsInChildren<Transform>(true), t => t.name == "OnlinePlayersBadge");
            Check(badge == null || !badge.gameObject.activeSelf, "The shelter HUD ships without a visible online counter", report);
        }

        private static void VerifyInviteRefresh(Report report)
        {
            var root = new GameObject("OfflineFriends"); root.SetActive(false);
            var friends = root.AddComponent<FriendsPanelController>();
            var reads = 0;
            Func<CancellationToken, System.Threading.Tasks.Task<int>> read = _ =>
                System.Threading.Tasks.Task.FromResult(++reads == 1 ? 4 : 0);
            Set(friends, "EditorReadIncomingCount", read);
            Set(friends, "_incomingAccountScope", LocalAccountCacheScope.Current);
            Invoke(friends, "RefreshIncomingInviteBadgeAsync", Array.Empty<object>());
            var delay = (float)Get(friends, "_nextIncomingRefresh") - Time.unscaledTime;
            for (var i = 0; i < 10; i++) Invoke(friends, "Update", Array.Empty<object>());
            Check(friends.IncomingInvites.Count == 4 && reads == 1 && delay >= 60 && delay <= 75,
                "Existing friend requests display at entry and idle frames reuse their count for 60–75 seconds", report);
            Invoke(friends, "FriendshipChanged", Array.Empty<object>());
            Check((float)Get(friends, "_nextIncomingRefresh") == 0, "A real-time friendship change invalidates the scheduled read", report);
            Invoke(friends, "RefreshIncomingInviteBadgeAsync", Array.Empty<object>());
            Check(friends.IncomingInvites.Count == 0 && reads == 2, "The refreshed authoritative count removes the last handled invite", report);
        }

        private static void VerifyCover(Scene scene, Report report)
        {
            var cover = ExpeditionStartupCover.Show(scene);
            var view = cover.GetComponent<ExpeditionStartupLoadingView>();
            var status = (TMP_Text)Get(view, "_status"); var retry = (Button)Get(view, "_retry");
            Check(cover.GetComponent<Canvas>().sortingOrder == 4500 && status.text == "Загружаем данные героя…" && !retry.gameObject.activeSelf, "Initial cover is neutral, opaque and below independent authentication UI", report);
            Check(cover.transform.Find("OpaqueCover").GetComponent<Image>().raycastTarget, "Loading cover blocks gameplay input before hydration", report);
            var attempts = 0; Action action = () => attempts++;
            for (var i = 0; i < 20; i++) ExpeditionStartupCover.SetLoadingState(cover, true, action);
            retry.onClick.Invoke();
            Check(status.text.Contains("Не удалось") && retry.gameObject.activeSelf && attempts == 1, "Real hydration failure exposes Retry without accumulating per-frame listeners", report);
            ExpeditionStartupCover.SetLoadingState(cover, false, action);
            Check(!retry.gameObject.activeSelf && !status.text.Contains("Не удалось"), "Retry returns the cover to neutral loading state", report);
        }

        private static void VerifyConnectionNotice(Report report)
        {
            var method = typeof(ServerConnectionGuard).GetMethod("ShouldShowNotice", S);
            bool Notice(bool online, bool force, bool failed, bool wasOnline, bool tutorial = false) =>
                (bool)method.Invoke(null, new object[] { online, force, failed, wasOnline, tutorial });
            Check(!Notice(false, false, false, false), "No false connection error while the first connection is pending", report);
            Check(Notice(false, false, true, false), "An actual first connection failure is visible", report);
            Check(Notice(false, false, false, true), "A dropped previously confirmed connection is visible immediately", report);
            Check(!Notice(true, false, true, true) && !Notice(false, false, true, false, true) && Notice(false, true, false, false), "Recovery, tutorial exclusion and explicit blocked-action notice retain their behavior", report);
        }

        private static void VerifyTournamentFooter(Report report)
        {
            var bridgeRoot = new GameObject("DisabledTournamentTransport"); bridgeRoot.SetActive(false);
            var bridge = bridgeRoot.AddComponent<ArenaMatch8Bridge>();
            var root = new GameObject("BracketFooterFixture", typeof(RectTransform));
            Set(bridge, "_bracketRoot", root);
            var summaryRoot = new GameObject("ExpeditionTournamentSummary", typeof(RectTransform), typeof(TextMeshProUGUI));
            summaryRoot.transform.SetParent(root.transform, false); summaryRoot.GetComponent<TMP_Text>().text = "Old verbose status";
            var stateType = typeof(ArenaMatch8Bridge).GetNestedType("ArenaTournamentState", BindingFlags.NonPublic);
            var state = JsonUtility.FromJson("{\"active\":true,\"phase\":\"qf\",\"kind\":\"gold\",\"prize_preview_gold\":320,\"bet_wins\":2,\"bet_losses\":1}", stateType);
            Set(bridge, "_bettingUiEnabled", false); Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            var footer = (TMP_Text)Get(bridge, "_prizeFooterText");
            Check(footer.gameObject.activeSelf && footer.text == "Возможный приз: 320 золота" && footer.fontSize >= 30, "Waiting footer with betting disabled contains only a readable possible prize", report);
            Set(bridge, "_bettingUiEnabled", true); Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            Check(footer.text == "Возможный приз: 320 золота\nСтавки: верно 2 · неверно 1", "Enabled betting adds only correct/incorrect counts", report);
            Set(state, "phase", "countdown"); Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            Check(footer.gameObject.activeSelf && footer.text.Contains("320"), "Countdown and in-round waiting retain the prize", report);
            Set(state, "kind", "smith"); Set(state, "rules_version", 2); Set(state, "prize_ingots", 7);
            Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            Check(footer.text.StartsWith("Возможный приз: 7 слитков + рецепт", StringComparison.Ordinal), "Smith v2 footer displays its authoritative ingots and recipe reward", report);
            Invoke(bridge, "UpdateTournamentSummary", new[] { state });
            Check(!summaryRoot.activeSelf && summaryRoot.GetComponent<TMP_Text>().text == "", "Legacy verbose bottom summary stays hidden", report);
            Set(state, "eliminated", true); Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            Check(!footer.gameObject.activeSelf, "Eliminated tournament does not show an obtainable prize", report);
            Set(state, "eliminated", false); Set(state, "active", false); Invoke(bridge, "UpdatePrizeFooter", new[] { state });
            Check(!footer.gameObject.activeSelf, "Inactive tournament does not show a waiting prize", report);
        }

        private static object Get(object owner, string field) => owner.GetType().GetField(field, I).GetValue(owner);
        private static void Set(object owner, string field, object value) => owner.GetType().GetField(field, I | BindingFlags.Public).SetValue(owner, value);
        private static string Label(object owner, string field) => ((TMP_Text)Get(owner, field)).text;
        private static object Invoke(object owner, string method, object[] args) => owner.GetType().GetMethod(method, I).Invoke(owner, args);
        private static void Check(bool passed, string message, Report report)
        {
            if (!passed) throw new InvalidOperationException(message);
            report.checks.Add(message);
        }
    }
}
