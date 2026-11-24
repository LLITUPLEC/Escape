using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Character.UI;
using Project.UI;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Editor
{
    public static class WorkbenchEditorQa
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string Output = ".cache/qa/workbench-native";

        public static void Run()
        {
            Directory.CreateDirectory(Output);
            VerifyVisitMarkers();
            foreach (var height in new[] { 1920, 2400 })
            {
                EditorSceneManager.OpenScene("Assets/_Project/Scenes/WorkshopScene.unity");
                VerifyScene(height);
            }
            File.WriteAllText(Path.Combine(Output, "results.txt"),
                "PASS WorkshopScene at 1080×1920 and 1080×2400. All older and new learned recipes remain directly reachable in grouped catalog and slot filters. First-visit highlight persists across tabs and is consumed by the next entry. Recipe sheet displays correct stats, materials, duration and Create. Workbench shows selected active/ready jobs, validates single active craft and supports grandfathered jobs. Rush shows 500 gold and up to 20 minutes; opening, cancelling or stale confirmation emits no spend. A valid double tap emits one request for the selected slot. Offline fixture with isolated synthetic preferences.\n");
            Debug.Log("PASS native workshop catalog, job status and rush");
        }

        private static void VerifyVisitMarkers()
        {
            var scope = "qa-workbench-" + Guid.NewGuid().ToString("N");
            var key = "workbench.known.recipes." + scope;
            var pending = "workbench.pending.recipes." + scope;
            var type = typeof(WorkshopSceneController).Assembly.GetType("Project.Character.UI.WorkshopRecipeHighlights");
            var begin = type.GetMethod("BeginVisit");
            var record = type.GetMethod("RecordLearned");
            var seen = new HashSet<string>();
            try
            {
                begin.Invoke(null, new object[] { scope, new[] { "older-a", "older-b" }, seen });
                Require(seen.Count == 0, "Opening an existing catalog marked all old recipes as new.");
                begin.Invoke(null, new object[] { scope, new[] { "older-a", "older-b", "other-device" }, seen });
                Require(seen.SetEquals(new[] { "other-device" }), "New server recipe did not highlight on first entry.");
                begin.Invoke(null, new object[] { scope, new[] { "older-a", "older-b", "other-device" }, seen });
                Require(seen.Count == 0, "A recipe stayed new after reentering.");
                PlayerPrefs.DeleteKey(key);
                record.Invoke(null, new object[] { scope, "local-learn" });
                begin.Invoke(null, new object[] { scope, new[] { "older-a", "local-learn" }, seen });
                Require(seen.SetEquals(new[] { "local-learn" }), "A local learn before first entry was lost in migration.");
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.DeleteKey(pending);
                PlayerPrefs.Save();
            }
        }

        private static void VerifyScene(int height)
        {
            var controller = UnityEngine.Object.FindFirstObjectByType<WorkshopSceneController>(FindObjectsInactive.Include);
            var canvas = controller.GetComponentInParent<Canvas>();
            Set(controller, "applyEquipmentStyleCraftLayout", false);
            Set(controller, "applyDefaultWorkshopAnchors", false);
            Call(controller, "ResolveRefs");
            Call(controller, "BuildExtraUiIfNeeded");
            Call(controller, "WireCraftSlots");
            Call(controller, "InstallExpeditionLayout");
            var layout = Get<ExpeditionWorkshopLayout>(controller, "_expeditionLayout");
            var root = Get<RectTransform>(controller, "workshopBackground");
            var catalog = Get<ItemCatalog>(controller, "itemCatalog");
            Require(layout != null && !Get<Transform>(controller, "craftSlotsRoot").gameObject.activeSelf,
                "The active scene did not install distinct workshop tabs.");
            var backdrop = root.GetComponent<Image>();
            backdrop.sprite = Resources.Load<Sprite>("Expedition/Art/workshop-backdrop");
            backdrop.color = Color.white;

            var earlier = catalog.EnumerateDefinitions().Where(item => item.Kind == ItemKind.Equipment && item.Tier == 1 &&
                item.Quality == ItemQualityTier.Normal && item.ItemId != "relic_echo_green" && !string.IsNullOrWhiteSpace(item.CraftRecipeId)).ToArray();
            var capacitor = catalog.Get("relic_capacitor_purple");
            var echo = catalog.Get("relic_echo_green");
            var active = catalog.Get("eq_t1_epic_helmet");
            var ready = catalog.Get("eq_t1_normal_shoulders");
            var profile = new CharacterGetRpcResponse
            {
                ok = true, progression = new Progression { gold = 1000000, ore = 1000000 },
                inventory_def_ids = new[] { "ingot_green", "ingot_blue", "ingot_purple", "tesseract", capacitor.CraftItemId },
                inventory_counts = new[] { 1000, 1000, 1000, 1000, 1 }, equipment_def_ids = new string[EquipmentSlots.Count],
                workshop_output_def_ids = new string[EquipmentSlots.Count], workshop_ends_at = new int[EquipmentSlots.Count],
                learned_recipe_ids = earlier.Select(item => item.CraftRecipeId).Append(capacitor.CraftRecipeId).Distinct().ToArray(),
            };
            Require(earlier.Length >= 7, "Not enough historical recipes in QA catalog.");
            var now = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            profile.workshop_output_def_ids[(int)active.Slot] = active.ItemId;
            profile.workshop_ends_at[(int)active.Slot] = now + WorkshopCraftRules.CraftDurationSeconds(active) / 2;
            profile.workshop_output_def_ids[(int)ready.Slot] = ready.ItemId;
            profile.workshop_ends_at[(int)ready.Slot] = now - 10;
            Set(controller, "_profile", profile);
            Call(controller, "ApplyProfile", profile);

            var workbench = Find(root, "WorkbenchView");
            var shelf = Find(root, "BlueprintShelf");
            var recipeSheet = Find(root, "RecipeDetailOverlay");
            var rushSheet = Find(root, "RushConfirmation");
            var create = Get<Button>(controller, "_createButton");
            Require(workbench.gameObject.activeInHierarchy && !shelf.gameObject.activeInHierarchy && !recipeSheet.gameObject.activeInHierarchy,
                "Workbench leaked the catalog or recipe sheet.");
            Require(Text(workbench, "ActiveItemTitle") == active.DisplayName && Text(workbench, "ActiveStats").Contains("Броня"),
                "Workbench did not open the running item and stats by default.");
            Require(layout.JobRushButton.gameObject.activeInHierarchy && !create.gameObject.activeInHierarchy,
                "The workbench contains the wrong action.");
            Require(Find(workbench, "Job_1").gameObject.activeInHierarchy, "The older ready job is not accessible.");
            Require(((RectTransform)Find(workbench, "WorkbenchJobDetail")).anchorMax.y < ((RectTransform)Find(workbench, "WorkbenchJobs")).anchorMin.y,
                "The first grandfathered job list is covered by the selected-job detail panel.");
            var forge = Find(workbench, "ActiveForge");
            var activeIcon = (RectTransform)Find(workbench, "ActiveItemIcon");
            var sparks = forge.GetComponentInChildren<ExpeditionLocalAtmosphere>();
            Require(forge.gameObject.activeInHierarchy && Find(forge, "Anvil").GetComponent<Image>().sprite != null &&
                sparks != null && sparks.forge && !sparks.raycastTarget && activeIcon.anchorMin.y >= .30f,
                "The running item does not show the nonblocking forge and ember layer.");
            Capture(canvas, height, "workbench-running", root);

            layout.SetTab(true);
            Require(!forge.gameObject.activeInHierarchy, "Forge graphics stayed visible over the blueprints tab.");
            profile.learned_recipe_ids = profile.learned_recipe_ids.Append(echo.CraftRecipeId).ToArray();
            Call(controller, "ApplyProfile", profile);
            Require(!recipeSheet.gameObject.activeInHierarchy && !workbench.gameObject.activeInHierarchy,
                "The catalog opens with an item detail pane or workbench attached to it.");
            var cards = shelf.GetComponentsInChildren<Button>().Where(button => button.name.StartsWith("Blueprint_", StringComparison.Ordinal)).ToArray();
            Require(cards.Length == earlier.Length + 2, "The all filter omits older recipes or creates duplicates.");
            var filterFrame = Find(shelf, "BlueprintFilter_-1").Find("ThinFilterFrame").GetComponent<Image>();
            Require(filterFrame.type == Image.Type.Sliced && !filterFrame.fillCenter && filterFrame.pixelsPerUnitMultiplier >= 16f,
                "Slot filters retained a heavy frame.");
            Require(cards.Count(button => button.transform.Find("Unread") != null) == 1 &&
                Find(shelf, "Blueprint_" + echo.ItemId).Find("Unread") != null, "Only the newly learned recipe should highlight.");
            var scroll = Find(shelf, "BlueprintViewport").GetComponent<ScrollRect>();
            LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            Require(scroll.content.rect.height > scroll.viewport.rect.height, "Expected a real scrollable list of learned recipes.");
            Require(InViewport(Find(shelf, "Blueprint_" + echo.ItemId), scroll), "An entry highlight was hidden below older groups.");
            Capture(canvas, height, "blueprints-all", root);
            scroll.verticalNormalizedPosition = 0;
            Canvas.ForceUpdateCanvases();
            var lastEarlier = earlier.Where(item => item.Slot != EquipmentSlotId.Relic).OrderBy(item => item.Slot).Last();
            Require(InViewport(Find(shelf, "Blueprint_" + lastEarlier.ItemId), scroll), "A prior recipe is unreachable at the end of the all list.");

            Find(shelf, "BlueprintFilter_8").GetComponent<Button>().onClick.Invoke();
            Require(shelf.GetComponentsInChildren<Button>().Count(button => button.name.StartsWith("Blueprint_", StringComparison.Ordinal)) >= 2 &&
                Find(shelf, "Blueprint_" + capacitor.ItemId).gameObject.activeInHierarchy &&
                !shelf.GetComponentsInChildren<Button>().Any(button => button.name == "Blueprint_" + earlier[0].ItemId && earlier[0].Slot != EquipmentSlotId.Relic),
                "The relic group did not show its older and newer recipes together.");
            Capture(canvas, height, "blueprints-filtered", root);
            layout.SetTab(false);
            layout.SetTab(true);
            Require(Find(shelf, "Blueprint_" + echo.ItemId).Find("Unread") != null, "Switching tabs consumed this visit's highlights.");

            Find(shelf, "Blueprint_" + capacitor.ItemId).GetComponent<Button>().onClick.Invoke();
            var listNameColor = Find(shelf, "Blueprint_" + capacitor.ItemId).Find("ItemName").GetComponent<TMP_Text>().color;
            var otherRarityColor = Find(shelf, "Blueprint_" + echo.ItemId).Find("ItemName").GetComponent<TMP_Text>().color;
            var detailNameColor = Find(layout.RecipePanel, "WorkbenchItemTitle").GetComponent<TMP_Text>().color;
            Require(listNameColor == detailNameColor && listNameColor.b > listNameColor.g &&
                otherRarityColor.g > otherRarityColor.b && listNameColor != otherRarityColor,
                "Recipe names did not keep their rarity colours in both views.");
            Require(recipeSheet.gameObject.activeInHierarchy &&
                Text(layout.RecipePanel, "WorkbenchStats").Contains("+15") &&
                Text(layout.RecipePanel, "CraftDuration").Contains("24 ч") &&
                Find(layout.RecipePanel, "Material_2").gameObject.activeInHierarchy,
                "An older recipe no longer opens complete, accurate crafting details.");
            Require(!create.interactable && Get<Text>(controller, "_createButtonLabel").text == "Верстак занят",
                "A running job did not block craft in a free slot.");
            Require(((Task)Call(controller, "OnCreateClicked")).IsCompletedSuccessfully, "The single-job guard did not stop a direct click.");
            Capture(canvas, height, "recipe-older", root);
            Find(recipeSheet, "CloseRecipeDetails").GetComponent<Button>().onClick.Invoke();
            Require(!recipeSheet.gameObject.activeInHierarchy && shelf.gameObject.activeInHierarchy, "Closing recipe details lost the catalog.");

            layout.SetTab(false);
            VerifyRush(controller, layout, profile, root, rushSheet, canvas, height, (int)active.Slot);
            Find(workbench, "Job_1").GetComponent<Button>().onClick.Invoke();
            Require(layout.JobClaimButton.gameObject.activeInHierarchy && !layout.JobRushButton.gameObject.activeInHierarchy,
                "The grandfathered ready result is not claimable.");
            Require(!forge.gameObject.activeInHierarchy && activeIcon.anchorMin.y < .10f &&
                activeIcon.anchoredPosition == Vector2.zero && activeIcon.localRotation == Quaternion.identity,
                "The ready item kept the active forge layout or animation transform.");
            profile.workshop_ends_at[(int)active.Slot] = now - 20;
            Call(controller, "UpdateSlotTimersAndIcons");
            layout.SetTab(true);
            Find(shelf, "Blueprint_" + capacitor.ItemId).GetComponent<Button>().onClick.Invoke();
            Require(create.interactable && Get<Text>(controller, "_createButtonLabel").text == "Создать",
                "Ready items blocked Create for a different free slot.");
            profile.progression.ore = 0;
            Call(controller, "UpdateDetailPanel");
            var stock = Find(layout.RecipePanel, "Material_0").Find("OwnedRequired").GetComponent<TMP_Text>();
            Require(!create.interactable && stock.color.r > stock.color.g, "Missing ore is not distinguished in the recipe.");
        }

        private static void VerifyRush(WorkshopSceneController controller, ExpeditionWorkshopLayout layout, CharacterGetRpcResponse profile,
            Transform root, Transform rushSheet, Canvas canvas, int height, int slot)
        {
            var hook = typeof(CharacterProfileService).GetField("EditorCraftRushTransportOverride", BindingFlags.Static | BindingFlags.NonPublic);
            var previous = hook.GetValue(null);
            var sent = new List<string>();
            try
            {
                hook.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((json, _) =>
                {
                    sent.Add(json);
                    profile.progression.gold -= 500;
                    profile.workshop_ends_at[slot] -= 20 * 60;
                    return Task.FromResult(profile);
                }));
                var beforeGold = profile.progression.gold;
                layout.JobRushButton.onClick.Invoke();
                Require(rushSheet.gameObject.activeInHierarchy && Text(rushSheet, "RushPrice").Contains("500 золота") &&
                    Text(rushSheet, "RushPrice").Contains("20 мин") && sent.Count == 0 && profile.progression.gold == beforeGold,
                    "Opening Rush bypassed the payment confirmation or omitted the terms.");
                Capture(canvas, height, "rush-confirmation", root);
                Find(rushSheet, "RushCancel").GetComponent<Button>().onClick.Invoke();
                Require(sent.Count == 0 && !rushSheet.gameObject.activeInHierarchy, "Cancel sent a paid operation.");
                layout.JobRushButton.onClick.Invoke();
                profile.workshop_ends_at[slot]++;
                Find(rushSheet, "RushConfirm").GetComponent<Button>().onClick.Invoke();
                Require(sent.Count == 0, "A stale confirmation triggered a payment.");
                layout.JobRushButton.onClick.Invoke();
                var confirm = Find(rushSheet, "RushConfirm").GetComponent<Button>();
                confirm.onClick.Invoke();
                confirm.onClick.Invoke();
                Require(sent.Count == 1 && sent[0].Contains("\"slot_index\":" + slot) && profile.progression.gold == beforeGold - 500,
                    "A valid confirmation did not target one paid operation for the quoted item.");
                profile.progression.gold = 499;
                Call(controller, "ApplyProfile", profile);
                Require(!layout.JobRushButton.interactable, "Rush remains enabled when the wallet cannot cover the price.");
                profile.progression.gold = beforeGold - 500;
            }
            finally
            {
                hook.SetValue(null, previous);
            }
        }

        private static bool InViewport(Transform item, ScrollRect scroll)
        {
            var extents = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.viewport, item);
            return extents.min.y < scroll.viewport.rect.yMax && extents.max.y > scroll.viewport.rect.yMin;
        }

        private static void Capture(Canvas canvas, int height, string name, Transform root)
        {
            var camera = new GameObject("WorkbenchQaCamera", typeof(Camera)).GetComponent<Camera>();
            var target = new RenderTexture(1080, height, 24);
            camera.transform.position = new Vector3(0, 0, -10);
            camera.orthographic = true;
            camera.orthographicSize = height / 2;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = ExpeditionTheme.Panel;
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 1;
            if (canvas.TryGetComponent<CanvasScaler>(out var scaler)) scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            Canvas.ForceUpdateCanvases();
            foreach (var text in root.GetComponentsInChildren<TMP_Text>()) text.ForceMeshUpdate();
            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            pixels.Apply();
            File.WriteAllBytes(Path.Combine(Output, name + "-" + height + ".png"), pixels.EncodeToPNG());
            RenderTexture.active = null;
            UnityEngine.Object.DestroyImmediate(pixels);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(target);
        }

        private static string Text(Transform root, string name) => Find(root, name).GetComponent<TMP_Text>().text;
        private static Transform Find(Transform root, string name) => root.GetComponentsInChildren<Transform>(true).First(t => t.name == name);
        private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, Hidden).SetValue(target, value);
        private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Hidden).GetValue(target);
        private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Hidden).Invoke(target, args);
    }
}
