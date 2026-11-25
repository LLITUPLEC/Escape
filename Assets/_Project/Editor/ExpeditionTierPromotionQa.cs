using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Character.UI;
using Project.Nakama;
using Project.UI;
using Project.Utils;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>Real Hero item card, tier promotion controls and response binding with an offline transport.</summary>
    public static class ExpeditionTierPromotionQa
    {
        private const string Output = ".cache/qa/tier-promotion";
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private const string Green = "eq_t1_normal_helmet";
        private const string Blue = "eq_t1_rare_helmet";
        private const string Purple = "eq_t1_epic_helmet";
        private const string Gold = "eq_t1_legendary_helmet";
        private const string GreenT2 = "eq_t2_normal_helmet";
        private const string BlueT2 = "eq_t2_rare_helmet";
        private const string PurpleT2 = "eq_t2_epic_helmet";
        private const string GreenT3 = "eq_t3_normal_helmet";
        private const string BlueT3 = "eq_t3_rare_helmet";

        [Serializable] private sealed class Report
        {
            public bool passed;
            public List<string> screenshots = new();
        }

        [Serializable] private sealed class Request
        {
            public string source, expected_def_id, request_id;
            public int slot_index, inv_index, session_epoch;
        }

        public static void RunBatch()
        {
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            Run();
        }

        public static void Run()
        {
            const string uiAssets = "Assets/_Project/Prefabs/CharacterUI/";
            Check(!EditorApplication.isPlayingOrWillChangePlaymode, "Tier promotion fixture requires Edit Mode.");
            Directory.CreateDirectory(Output);
            var report = new Report();
            var original = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            var oldTarget = RenderTexture.active;
            var bootField = typeof(NakamaBootstrap).GetField("<Instance>k__BackingField", Static);
            var epochField = typeof(NakamaBootstrap).GetField("_localSessionEpoch", Static);
            var transport = typeof(CharacterProfileService).GetField("EditorPromoteTierTransportOverride", Static);
            var oldBoot = bootField.GetValue(null);
            var oldEpoch = epochField.GetValue(null);
            var oldTransport = transport.GetValue(null);
            RenderTexture target = null;
            NakamaConnectionConfig config = null;
            try
            {
                var offline = new GameObject("OfflineTierPromotionFixture");
                offline.SetActive(false);
                var bootstrap = offline.AddComponent<NakamaBootstrap>();
                config = ScriptableObject.CreateInstance<NakamaConnectionConfig>();
                config.host = "offline.invalid";
                bootstrap.Config = config;
#pragma warning disable SYSLIB0050
                var session = (global::Nakama.ISession)FormatterServices.GetUninitializedObject(typeof(global::Nakama.Session));
#pragma warning restore SYSLIB0050
                Set(session, "<UserId>k__BackingField", "11111111-2222-3333-4444-555555555555");
                Set(bootstrap, "<Session>k__BackingField", session);
                bootField.SetValue(null, bootstrap);
                epochField.SetValue(null, 7);
                Check(bootstrap.Client == null && !string.IsNullOrEmpty(LocalAccountCacheScope.Current), "Fixture must use a non-networked, scoped identity.");

                var camera = new GameObject("TierPromotionCamera", typeof(Camera)).GetComponent<Camera>();
                camera.orthographic = true; camera.orthographicSize = 960;
                camera.transform.position = new Vector3(0, 0, -10); camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = ExpeditionTheme.Panel;
                target = new RenderTexture(1080, 1920, 24, RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
                var canvas = new GameObject("TierPromotionCanvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                var host = ExpeditionUi.Rect(canvas.transform, "TierPromotionHeroPage", 0, .07f, 1, .94f);
                var rootPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(uiAssets + "CharacterHudOverlay.prefab");
                var heroRoot = (GameObject)PrefabUtility.InstantiatePrefab(rootPrefab, scene);
                PrefabUtility.UnpackPrefabInstance(heroRoot, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                heroRoot.transform.SetParent(host, false);
                foreach (var component in heroRoot.GetComponentsInChildren<CharacterScreenController>(true)) UnityEngine.Object.DestroyImmediate(component);
                foreach (var component in heroRoot.GetComponentsInChildren<CharacterSheetDragController>(true)) UnityEngine.Object.DestroyImmediate(component);
                foreach (var component in heroRoot.GetComponentsInChildren<CharacterNicknameEditor>(true)) UnityEngine.Object.DestroyImmediate(component);
                var view = heroRoot.GetComponentInChildren<CharacterScreenView>(true);
                view.EnsureBuilt();
                Call(view, "ApplyExpeditionLayout", null, null, null, null);
                view.AttachToShell(host); view.gameObject.SetActive(true); view.SetVisible(true);
                foreach (var group in view.GetComponentsInChildren<CanvasGroup>(true)) group.alpha = 1;
                foreach (var nested in view.GetComponentsInChildren<Canvas>(true)) { nested.overrideSorting = false; nested.worldCamera = camera; }
                foreach (var appearance in view.GetComponentsInChildren<CharacterAppearanceImage>(true)) appearance.enabled = false;
                var hero = ExpeditionUi.Find(view.transform, "ExpeditionHero").GetComponent<Image>();
                hero.sprite = Resources.Load<Sprite>("Expedition/Appearance/dawnwarden-male-body"); hero.enabled = true;
                var catalog = AssetDatabase.LoadAssetAtPath<ItemCatalog>("Assets/_Project/Data/Character/Items/MainItemCatalog.asset");
                view.SetupDrag(offline.AddComponent<CharacterSheetDragController>());
                var handles = view.GetComponentsInChildren<CharacterDragSlotHandle>(true);
                var equipped = handles.Single(handle => handle.Kind == CharacterDragSlotKind.Equipment && handle.EquipmentSlot == EquipmentSlotId.Helmet);
                var inventory = handles.Single(handle => handle.Kind == CharacterDragSlotKind.Inventory && handle.InventoryIndex == 0);
                var controller = offline.AddComponent<CharacterScreenController>();
                Set(controller, "view", view);
                Set(controller, "itemCatalog", catalog);
                Set(controller, "_visible", true);
                Set(controller, "infoModalPrefab", AssetDatabase.LoadAssetAtPath<CharacterItemInfoModalView>(uiAssets + "CharacterItemInfoModal.prefab"));
                Call(controller, "EnsureModalUi");
                var info = Field<CharacterItemInfoModalView>(controller, "_infoModal");
                var overlay = Field<GameObject>(controller, "_modalOverlay");
                var dispatcher = offline.AddComponent<MainThreadDispatcher>();
                Button Arrow() => Find(info.transform, "PromoteTierButton").GetComponent<Button>();
                void BindCard(CharacterDragSlotHandle handle, CharacterGetRpcResponse profile)
                {
                    Call(controller, "HideModals", true);
                    Set(controller, "_lastProfile", profile);
                    view.ApplyCharacterResponse(profile, catalog);
                    Set(controller, "_selectedHandle", handle);
                    Call(controller, "ShowSelectedItemInfo");
                }
                Transform OpenPromotion()
                {
                    Check(Arrow().isActiveAndEnabled && Arrow().interactable, "Every eligible T1 or T2 card needs the upgrade button even while locked.");
                    Arrow().onClick.Invoke();
                    var modal = Find(overlay.transform, "TierPromotion");
                    Check(modal.gameObject.activeInHierarchy, "The upgrade button must open the production requirements modal.");
                    return modal;
                }
                Button Confirm(Transform modal) => Find(modal, "ConfirmTierPromotion").GetComponent<Button>();

                var locked = Profile(Green, Green);
                BindCard(equipped, locked);
                var glyph = (RectTransform)Find(Arrow().transform, "PromotionArrow");
                var animation = glyph.GetComponents<MonoBehaviour>().SingleOrDefault(component =>
                    component.GetType().Name == "CharacterTierPromotionArrow");
                var fill = Find(glyph, "Fill").GetComponent<Image>();
                Check(animation != null && fill.type == Image.Type.Filled && fill.fillMethod == Image.FillMethod.Vertical &&
                    fill.fillOrigin == (int)Image.OriginVertical.Bottom && Arrow().GetComponent<Image>().color.a == 0,
                    "The frame-free arrow uses its own sprite and fills upward from the bottom.");
                var slotLabel = Field<TMP_Text>(info, "slotText");
                var arrowButtonRect = (RectTransform)Arrow().transform;
                var closeButtonRect = (RectTransform)Field<Button>(info, "closeButton").transform;
                var tierEnd = slotLabel.rectTransform.anchorMin.x + slotLabel.preferredWidth / info.PanelRect.rect.width;
                Check(Mathf.Abs(arrowButtonRect.anchorMin.x - tierEnd) < .015f &&
                    arrowButtonRect.anchorMax.x < closeButtonRect.anchorMin.x,
                    "The arrow starts beside the tier label and sits away from the close button.");
                float Sample(float seconds)
                {
                    Call(animation, "Sample", seconds);
                    return fill.fillAmount;
                }
                Check(Sample(0f) == 0f && Sample(.4f) > 0f && fill.fillAmount < 1f &&
                    Sample(.8f) == 1f && Sample(3.79f) == 1f && Sample(3.81f) < .1f,
                    "The arrow fills, holds for three seconds and starts another fill.");
                Sample(.8f);
                Capture(canvas, camera, target, "tier2-card-arrow", report, glyph);
                var modal = OpenPromotion();
                var stats = Text(Find(modal, "TierPromotionStats"));
                Check(stats.Contains("1010") && stats.Contains("71") && stats.Contains("47"), "Green helmet preview must show 1010 health, 71 damage and 47 armor.");
                foreach (var stat in new[] { "stat-health", "stat-damage", "stat-armor" })
                    Check(IconAt(modal, stat) == ExpeditionTheme.Icon(stat) && IconAt(modal, stat) != null,
                        "The preview uses the existing Hero icon for " + stat);
                Check(!stats.Contains("Здоровье") && !stats.Contains("Урон") && !stats.Contains("Броня"),
                    "Stat icons replace word labels without removing the numbers.");
                Check(IconAt(modal, "SameTierRequirement") == catalog.GetDisplayIcon(catalog.Get(Green)) &&
                    IconAt(modal, "BossRequirement") != null, "The item and boss requirements display their icons.");
                Check(!Confirm(modal).interactable && Find(modal, "BossRequirement").gameObject.activeInHierarchy,
                    "A missing boss gate must be visible and block confirmation even with both green copies.");
                Capture(canvas, camera, target, "tier2-boss-locked", report);

                var sameSlotBlue = Profile(Blue, Blue, "eq_t2_normal_chest");
                sameSlotBlue.tier2_blue_unlocked = true;
                BindCard(equipped, sameSlotBlue);
                modal = OpenPromotion();
                Check(!Confirm(modal).interactable && Find(modal, "PreviousQualityRequirement").gameObject.activeInHierarchy,
                    "A previous-quality T2 of a different slot must not unblock Blue.");
                Check(IconAt(modal, "PreviousQualityRequirement") == catalog.GetDisplayIcon(catalog.Get(GreenT2)),
                    "The previous-quality requirement shows the required item's own icon.");
                sameSlotBlue.inventory_def_ids[1] = GreenT2;
                BindCard(equipped, sameSlotBlue);
                Check(Confirm(OpenPromotion()).interactable, "Blue promotion requires the same-slot green T2 and only one spare blue T1.");

                var legendary = Profile(Gold, Gold, PurpleT2);
                BindCard(equipped, legendary);
                Check(Confirm(OpenPromotion()).interactable, "Legendary T2 has no separate boss gate.");

                var requests = new List<Request>();
                CharacterGetRpcResponse accepted = null;
                transport.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((json, _) =>
                {
                    requests.Add(JsonUtility.FromJson<Request>(json));
                    return Task.FromResult(accepted);
                }));
                var greenReady = Profile(Green, Green);
                greenReady.tier2_green_unlocked = true;
                BindCard(equipped, greenReady);
                modal = OpenPromotion();
                Check(Confirm(modal).interactable, "The worn T1 counts as one of the two copies.");
                Capture(canvas, camera, target, "tier2-green-ready", report);
                accepted = Profile(GreenT2);
                accepted.promoted_item_id = GreenT2;
                accepted.stats = new StatsMap { hp = 1490, damage = 82, armor = 58 };
                Confirm(modal).onClick.Invoke();
                Call(dispatcher, "Update");
                var equipmentRequest = requests.Single();
                Check(equipmentRequest.source == "equipment" && equipmentRequest.slot_index == 0 && equipmentRequest.inv_index == -1 &&
                    equipmentRequest.expected_def_id == Green && equipmentRequest.session_epoch == 7 && !string.IsNullOrEmpty(equipmentRequest.request_id),
                    "The actual confirm button must target the selected worn T1 and send epoch plus request ID.");
                Check(view.TryGetEquipmentItem(EquipmentSlotId.Helmet, out var equippedId, out _) && equippedId == GreenT2 &&
                    !view.HasInventoryItem(0) && Field<TMP_Text>(view, "hpText").text == "1490" && Arrow().gameObject.activeSelf,
                    "The accepted worn promotion must replace the same slot, update stats and give access to the next upgrade preview.");

                var onlyOnePurple = Profile("", Purple, BlueT2);
                onlyOnePurple.tier2_purple_unlocked = true;
                BindCard(inventory, onlyOnePurple);
                Check(!Confirm(OpenPromotion()).interactable, "The selected chest item cannot also count as its own spare.");
                var purpleReady = Profile("", Purple, BlueT2, Purple);
                purpleReady.tier2_purple_unlocked = true;
                BindCard(inventory, purpleReady);
                modal = OpenPromotion();
                Check(Confirm(modal).interactable, "Purple needs the selected item, one spare, and the same-slot blue T2.");
                Capture(canvas, camera, target, "tier2-purple-ready", report);
                accepted = Profile("", PurpleT2);
                accepted.promoted_item_id = PurpleT2;
                Confirm(modal).onClick.Invoke();
                Call(dispatcher, "Update");
                var chestRequest = requests[1];
                Check(requests.Count == 2 && chestRequest.source == "inventory" && chestRequest.inv_index == 0 && chestRequest.slot_index == -1 &&
                    chestRequest.expected_def_id == Purple && chestRequest.request_id != equipmentRequest.request_id,
                    "The actual chest confirmation targets the selected index and generates a distinct request.");
                Check(view.TryGetInventoryItem(0, out var chestId, out _) && chestId == PurpleT2 &&
                    !view.HasInventoryItem(1) && !view.HasInventoryItem(2) && !view.HasEquipmentItem(EquipmentSlotId.Helmet) &&
                    Arrow().gameObject.activeSelf,
                    "The upgraded chest item must stay in its selected cell and expose the next upgrade preview.");

                var greenT3 = Profile(GreenT2, GreenT2);
                BindCard(equipped, greenT3);
                modal = OpenPromotion();
                var smith = Find(modal, "SmithAchievementRequirement");
                var appearanceGate = Find(modal, "BeastbreakerAppearanceRequirement");
                stats = Text(Find(modal, "TierPromotionStats"));
                Check(stats.Contains("1010  →  1515") && stats.Contains("71  →  107") && stats.Contains("47  →  71"),
                    "Green T3 preview must apply the rounded 50% increase to the actual T2 helmet stats.");
                Check(!Confirm(modal).interactable && Text(smith).Contains("«Кузнечный Король» III степени") &&
                    Text(appearanceGate).Contains("«Укротитель глубин»") && !Find(modal, "BossRequirement").gameObject.activeInHierarchy,
                    "Green T3 shows both new gates without a boss requirement.");
                Check(IconAt(modal, smith.name) == ExpeditionTheme.Icon("achievement") && IconAt(modal, smith.name) != null &&
                    IconAt(modal, appearanceGate.name)?.name.StartsWith("beastbreaker-") == true,
                    "T3 uses the achievement icon and the Beastbreaker avatar.");
                Check(!Find(modal, "PreviousQualityRequirement").gameObject.activeInHierarchy,
                    "Green T3 does not show a previous-quality ingredient.");
                Capture(canvas, camera, target, "tier3-locked", report);

                greenT3.tier3_smith_iii_unlocked = true;
                BindCard(equipped, greenT3);
                Check(!Confirm(OpenPromotion()).interactable, "Smith rank III alone does not unlock T3.");
                greenT3.tier3_smith_iii_unlocked = false;
                greenT3.tier3_beastbreaker_unlocked = true;
                BindCard(equipped, greenT3);
                Check(!Confirm(OpenPromotion()).interactable, "The unlocked appearance alone does not unlock T3.");
                greenT3.tier3_smith_iii_unlocked = true;
                BindCard(equipped, greenT3);
                modal = OpenPromotion();
                Check(Confirm(modal).interactable, "Both gates and the one spare green T2 unlock the equipped T3 promotion.");
                accepted = Profile(GreenT3);
                accepted.promoted_item_id = GreenT3;
                Confirm(modal).onClick.Invoke();
                Call(dispatcher, "Update");
                Check(requests.Count == 3 && requests[2].source == "equipment" && requests[2].expected_def_id == GreenT2 &&
                    view.TryGetEquipmentItem(EquipmentSlotId.Helmet, out equippedId, out _) && equippedId == GreenT3 &&
                    !Arrow().gameObject.activeSelf, "T3 confirmation sends the selected T2 and keeps the result equipped. T3 has no further upgrade button.");

                var blueT3 = Profile("", BlueT2, BlueT2, GreenT2, "eq_t3_normal_chest");
                blueT3.tier3_smith_iii_unlocked = blueT3.tier3_beastbreaker_unlocked = true;
                BindCard(inventory, blueT3);
                modal = OpenPromotion();
                Check(!Confirm(modal).interactable && Text(Find(modal, "PreviousQualityRequirement")).Contains("ТИР-3  0/1"),
                    "A T2 of the right slot and T3 of the wrong slot both fail the blue T3 ingredient check.");
                blueT3.inventory_def_ids[2] = GreenT3;
                BindCard(inventory, blueT3);
                modal = OpenPromotion();
                Check(Confirm(modal).interactable, "Both gates, two blue T2 and a same-slot green T3 unlock blue T3.");
                Capture(canvas, camera, target, "tier3-blue-ready", report);
                accepted = Profile("", BlueT3);
                accepted.promoted_item_id = BlueT3;
                Confirm(modal).onClick.Invoke();
                Call(dispatcher, "Update");
                Check(requests.Count == 4 && requests[3].source == "inventory" && requests[3].expected_def_id == BlueT2 &&
                    view.TryGetInventoryItem(0, out chestId, out _) && chestId == BlueT3 && !Arrow().gameObject.activeSelf,
                    "T3 chest confirmation sends the selected T2 and keeps the result in the same cell.");

                BindCard(inventory, Profile("", "relic_bastion_gold"));
                Check(!Arrow().gameObject.activeSelf, "Relics never show the equipment upgrade button.");
                report.passed = true;
                Debug.Log("PASS T2 and T3 equipment promotion UI, four real confirmation paths and " + report.screenshots.Count + " native captures.");
            }
            finally
            {
                transport.SetValue(null, oldTransport);
                epochField.SetValue(null, oldEpoch);
                bootField.SetValue(null, oldBoot);
                RenderTexture.active = oldTarget;
                EditorSceneManager.CloseScene(scene, true);
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                if (config != null) UnityEngine.Object.DestroyImmediate(config);
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
            }
        }

        private static CharacterGetRpcResponse Profile(string equipped, params string[] items)
        {
            var profile = new CharacterGetRpcResponse
            {
                ok = true, stats = new StatsMap(), inventory_capacity = 25, equipment_def_ids = new string[EquipmentSlots.Count],
                inventory_def_ids = new string[25], inventory_counts = new int[25]
            };
            profile.equipment_def_ids[0] = equipped;
            for (var i = 0; i < items.Length; i++)
            {
                profile.inventory_def_ids[i] = items[i];
                profile.inventory_counts[i] = 1;
            }
            return profile;
        }

        private static Transform Find(Transform root, string name) =>
            ExpeditionUi.Find(root, name) ?? throw new InvalidOperationException("Missing tier promotion element: " + name);
        private static string Text(Transform root) =>
            string.Join(" ", root.GetComponentsInChildren<TMP_Text>(true).Select(label => label.text));
        private static Sprite IconAt(Transform root, string label) => Find(Find(root, label).parent, "Icon").GetComponent<Image>().sprite;
        private static void Set(object target, string field, object value) => target.GetType().GetField(field, Instance).SetValue(target, value);
        private static T Field<T>(object target, string field) => (T)target.GetType().GetField(field, Instance).GetValue(target);
        private static object Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, Instance).Invoke(target, args);
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private static void Capture(Canvas canvas, Camera camera, RenderTexture target, string name, Report report, RectTransform arrow = null)
        {
            foreach (var child in canvas.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
            Canvas.ForceUpdateCanvases();
            foreach (var label in canvas.GetComponentsInChildren<TMP_Text>()) label.ForceMeshUpdate();
            void Render()
            {
                if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                else RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
            }
            Render(); Canvas.ForceUpdateCanvases(); Render();
            RenderTexture.active = target;
            var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                pixels.Apply();
                var data = pixels.GetPixels32();
                var colors = data.Where((_, i) => i % 997 == 0).Distinct().Count();
                Check(colors > 32, "The tier promotion UI capture is blank: " + name);
                var path = Path.Combine(Output, name + ".png");
                File.WriteAllBytes(path, pixels.EncodeToPNG());
                report.screenshots.Add(path);
                if (arrow != null)
                {
                    var (count, bands) = DrawnArrowPixels(arrow, camera, data, target.width, target.height);
                    Check(count > 20 && bands == 3, "The filled amber arrow must retain the two gaps between its three parts.");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(pixels); }
        }

        private static (int Count, int Bands) DrawnArrowPixels(RectTransform arrow, Camera camera, Color32[] pixels, int width, int height)
        {
            var corners = new Vector3[4];
            arrow.GetWorldCorners(corners);
            var low = camera.WorldToScreenPoint(corners[0]);
            var high = camera.WorldToScreenPoint(corners[2]);
            var count = 0;
            var bands = 0;
            var wasFilled = false;
            for (var y = Mathf.Max(0, Mathf.CeilToInt(low.y)); y < Mathf.Min(height, Mathf.FloorToInt(high.y)); y++)
            {
                var start = count;
                for (var x = Mathf.Max(0, Mathf.CeilToInt(low.x)); x < Mathf.Min(width, Mathf.FloorToInt(high.x)); x++)
                {
                    var pixel = pixels[y * width + x];
                    if (pixel.r > 120 && pixel.r > pixel.g * 1.1f && pixel.g > pixel.b * 1.3f) count++;
                }
                var filled = count > start;
                if (filled && !wasFilled) bands++;
                wasFilled = filled;
            }
            return (count, bands);
        }
    }
}
