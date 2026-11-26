using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Character.UI;
using Project.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>Actual workshop list/detail writers in a disabled, transport-free controller fixture.</summary>
    public static class ExpeditionWorkshopRecipeQa
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string Output = ".cache/qa/workshop-blueprints";
        [Serializable]
        private sealed class RushRequest
        {
            public int slot_index, expected_workshop_ends_at, boost_count, expected_rush_seconds, expected_rush_gold;
            public string boost_def_id, expected_output_def_id, request_id;
        }
        [Serializable] private sealed class Report
        {
            public bool passed, networkActions, accountWrites;
            public int checkedSlots, deterministicTieCases;
            public List<string> checks = new(), screenshots = new();
        }

        public static void RunBatch()
        {
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            Debug.Log(Run());
        }

        public static string Run()
        {
            Check(!EditorApplication.isPlayingOrWillChangePlaymode, "Workshop recipe QA requires Edit mode.");
            Directory.CreateDirectory(Output);
            var report = new Report();
            var originalScene = SceneManager.GetActiveScene(); var previousTexture = RenderTexture.active;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive); SceneManager.SetActiveScene(scene);
            Camera camera = null; RenderTexture target = null; GameObject controllerRoot = null;
            var transport = typeof(CharacterProfileService).GetField("EditorCraftRushTransportOverride",
                BindingFlags.Static | BindingFlags.NonPublic);
            var originalTransport = transport.GetValue(null);
            try
            {
                camera = new GameObject("WorkshopRecipeQaCamera", typeof(Camera)).GetComponent<Camera>();
                camera.orthographic = true; camera.orthographicSize = 960; camera.nearClipPlane = .1f; camera.farClipPlane = 100;
                camera.transform.position = new Vector3(0, 0, -10); camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = ExpeditionTheme.Panel; camera.cullingMask = 1 << 31;
                target = new RenderTexture(1080, 1920, 24, RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
                var canvas = new GameObject("WorkshopRecipeQaCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler)).GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                canvas.GetComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                var background = ExpeditionUi.Fill(canvas.transform, "WorkshopBackground", 0, 0, 1, 1, Color.white);
                background.sprite = Resources.Load<Sprite>("Expedition/Art/workshop-backdrop");
                var slots = ExpeditionUi.Rect(background.transform, "CraftSlots", 0, 0, 1, 1);
                for (var i = 0; i < EquipmentSlots.Count; i++)
                {
                    var slot = ExpeditionUi.Panel(slots, "Slot_" + i, 0, 0, 1, 1);
                    slot.gameObject.AddComponent<Button>();
                    LegacyText(slot.transform, "SlotLabel", "", 20);
                    LegacyText(slot.transform, "Timer", "", 18);
                    ExpeditionUi.Fill(slot.transform, "Icon", 0, 0, 1, 1, Color.white);
                }
                var catalog = AssetDatabase.LoadAssetAtPath<ItemCatalog>("Assets/_Project/Data/Character/Items/MainItemCatalog.asset");
                Check(catalog != null, "Shipping item catalog is missing.");
                controllerRoot = new GameObject("DisabledWorkshopRecipeQaController"); controllerRoot.SetActive(false);
                var controller = controllerRoot.AddComponent<WorkshopSceneController>(); controller.enabled = false;
                Set(controller, "itemCatalog", catalog); Set(controller, "workshopBackground", background.rectTransform);
                Set(controller, "craftSlotsRoot", slots); Set(controller, "applyDefaultWorkshopAnchors", false); Set(controller, "applyEquipmentStyleCraftLayout", false);
                Call(controller, "BuildExtraUiIfNeeded"); Call(controller, "WireCraftSlots");
                Call(controller, "InstallExpeditionLayout");
                var layout = Get<ExpeditionWorkshopLayout>(controller, "_expeditionLayout");
                var profile = Profile(catalog);
                var basic = catalog.Get("eq_t1_normal_helmet");
                var legendary = catalog.Get("eq_t1_legendary_helmet");
                profile.equipment_def_ids[0] = basic.ItemId;
                profile.learned_recipe_ids = profile.learned_recipe_ids.Where(id => id != legendary.CraftRecipeId &&
                    id != "recipe_relic_capacitor_green").ToArray();
                Set(controller, "_profile", profile); Call(controller, "ApplyProfile", profile);
                layout.SetTab(true);
                var safe = background.transform.Find("WorkbenchSafeArea");
                var content = safe.Find("BlueprintShelf/BlueprintViewport/BlueprintCatalog");
                Check(Rows(content).Length == 44, "The full catalog must include 32 equipment and 12 relic blueprints.");
                var expected = new[] { ItemQualityTier.Normal, ItemQualityTier.Rare, ItemQualityTier.Epic, ItemQualityTier.Legendary };
                for (var slot = 0; slot < 8; slot++)
                {
                    safe.Find("BlueprintShelf/BlueprintFilter_" + slot).GetComponent<Button>().onClick.Invoke();
                    var rows = Rows(content);
                    Check(rows.Length == 4, "Each equipment slot should expose its four recipes: " + slot);
                    for (var i = 0; i < rows.Length; i++)
                    {
                        var row = rows[i];
                        Check(row.childCount == 1, "A recipe row must contain one full-width recipe.");
                        var button = row.GetChild(0).GetComponent<Button>();
                        var rect = (RectTransform)button.transform;
                        Check(rect.anchorMin.x == 0 && rect.anchorMax.x == 1 && button.interactable, "The blueprint must occupy the full width and remain clickable.");
                        var definition = catalog.Get(button.name.Substring("Blueprint_".Length));
                        Check(definition != null && definition.Quality == expected[i], "Rarity order is wrong for slot " + slot);
                        Check(rect.Find("RecipeResultIcon").GetComponent<Image>().sprite == catalog.GetDisplayIcon(definition), "Row icon differs from the crafted item.");
                        if (definition != legendary)
                            Check(rect.Find("RarityBorder").GetComponent<Image>().color == EquipmentSlotView.QualitySlotColor(definition.Quality), "A learned blueprint lost its rarity border.");
                    }
                    report.checkedSlots++;
                }
                report.checks.Add("Eight equipment slot filters use one row per blueprint and sort normal, rare, epic, legendary.");

                safe.Find("BlueprintShelf/BlueprintFilter_8").GetComponent<Button>().onClick.Invoke();
                var relics = Rows(content).Select(row => catalog.Get(row.GetChild(0).name.Substring("Blueprint_".Length))).ToArray();
                Check(relics.Length == 12 && relics.SequenceEqual(relics.OrderBy(item => item.Quality).ThenBy(item => item.ItemId, StringComparer.Ordinal)),
                    "Relic families are not consistently sorted by rarity and ID.");
                report.deterministicTieCases = relics.Length;
                var shopRelic = BlueprintButton(content, "relic_capacitor_green");
                shopRelic.onClick.Invoke();
                var notice = layout.RecipePanel.Find("WorkbenchNotice").GetComponent<TMP_Text>();
                Check(notice.text.Contains("Магазин → Запасы"), "A first-tier relic must show the shop source.");
                layout.CloseBlueprintDetails();
                safe.Find("BlueprintShelf/BlueprintFilter_0").GetComponent<Button>().onClick.Invoke();
                var equipped = BlueprintButton(content, basic.ItemId);
                Check(equipped.transform.Find("RecipeOwnership").GetComponent<TMP_Text>().text.Contains("На герое") &&
                    equipped.transform.Find("RecipeOwnership").GetComponent<TMP_Text>().text.Contains("в сундуке"),
                    "The learned row must show both equipped and spare copies.");
                var locked = BlueprintButton(content, legendary.ItemId);
                Check(locked.transform.Find("RecipeOwnership").GetComponent<TMP_Text>().text == "Не получен" &&
                    locked.transform.Find("RarityBorder").GetComponent<Image>().color != EquipmentSlotView.QualitySlotColor(legendary.Quality),
                    "The unknown blueprint must have a gray frame and an explicit status.");
                Save(canvas, camera, target, "blueprint-catalog", report);
                locked.onClick.Invoke();
                var create = Get<Button>(controller, "_createButton");
                Check(!create.gameObject.activeSelf && !create.interactable && notice.text.Contains("Сердце Разлома") &&
                    !string.IsNullOrWhiteSpace(layout.RecipePanel.Find("WorkbenchStats").GetComponent<TMP_Text>().text) &&
                    layout.RecipePanel.Find("Material_0").gameObject.activeSelf &&
                    layout.RecipePanel.Find("PrerequisiteItem").gameObject.activeSelf,
                    "An unknown recipe must show the source, stats, cost and prerequisite without enabling craft.");
                var prerequisite = (RectTransform)layout.RecipePanel.Find("PrerequisiteItem");
                var requirement = prerequisite.Find("FodderRequirement").GetComponent<TMP_Text>();
                var icon = (RectTransform)prerequisite.Find("PrerequisiteIcon");
                var material = (RectTransform)layout.RecipePanel.Find("Material_0");
                Canvas.ForceUpdateCanvases();
                notice.ForceMeshUpdate();
                requirement.ForceMeshUpdate();
                Check(notice.enableAutoSizing && notice.fontSizeMax == 30 && !notice.isTextOverflowing &&
                    requirement.enableAutoSizing && requirement.fontSizeMax == 44 && !requirement.isTextOverflowing &&
                    icon.rect.width >= 112 && icon.rect.height >= 112 &&
                    prerequisite.anchorMin.y > notice.rectTransform.anchorMax.y && prerequisite.anchorMax.y < material.anchorMin.y,
                    "The larger prerequisite and notice must render within their rows without intersecting the materials or footer.");
                var fodder = (ItemDefinition)Call(controller, "FindFodderDefinition", legendary);
                Check(requirement.textInfo.characterInfo[0].color.Equals(RarityNameColor(fodder.Quality)) &&
                    requirement.textInfo.characterInfo[requirement.textInfo.characterCount - 1].color.Equals((Color32)requirement.color),
                    "Only the prerequisite item name should use the prerequisite rarity color.");
                report.checks.Add("The prerequisite uses a double-size icon and text, and the source notice fits with autosizing up to 30.");
                Save(canvas, camera, target, "unlearned-blueprint-details", report);
                layout.CloseBlueprintDetails();
                equipped.onClick.Invoke();
                Check(create.gameObject.activeSelf && create.interactable && !layout.RecipePanel.Find("PrerequisiteItem").gameObject.activeSelf,
                    "Switching to a learned basic recipe must allow crafting and clear the old prerequisite.");
                report.checks.Add("Ownership, locked detail requirements, source and normal crafting action are verified through actual catalog buttons.");

                layout.CloseBlueprintDetails();
                var filter = safe.Find("BlueprintShelf/BlueprintFilterCraftable").GetComponent<Button>();
                filter.onClick.Invoke();
                Check(Rows(content).Any(row => row.GetChild(0).name == "Blueprint_" + basic.ItemId) &&
                    Rows(content).All(row => row.GetChild(0).name != "Blueprint_" + legendary.ItemId),
                    "Craftable filter must include the affordable recipe and exclude the unlearned one.");
                var availableGold = profile.progression.gold;
                profile.progression.gold = 0;
                Call(controller, "ApplyProfile", profile);
                Check(Rows(content).Length == 0 && safe.Find("BlueprintShelf/NoBlueprints").gameObject.activeSelf,
                    "The filter must update on a wallet change without losing its selection.");
                profile.progression.gold = availableGold;
                Call(controller, "ApplyProfile", profile);
                Save(canvas, camera, target, "blueprints-craftable", report);
                filter.onClick.Invoke();
                report.checks.Add("Craftable filter combines slot and affordability, excludes unlearned recipes, and reacts to wallet changes.");

                var requests = new List<RushRequest>();
                transport.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((payload, _) =>
                {
                    requests.Add(JsonUtility.FromJson<RushRequest>(payload));
                    return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "not_enough_boost" });
                }));
                layout.CloseBlueprintDetails();
                profile.progression.gold = 10;
                profile.workshop_rush = new WorkshopRushTerms { max_boost_count = 5000, gold = 500, seconds = 1200 };
                profile.inventory_counts[Array.IndexOf(profile.inventory_def_ids, "craft_boost_30")] = 2;
                profile.workshop_output_def_ids[0] = basic.ItemId;
                var pendingClaim = catalog.Get("eq_t1_epic_shoulders");
                profile.workshop_output_def_ids[(int)pendingClaim.Slot] = pendingClaim.ItemId;
                var end = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 150 * 60;
                profile.workshop_ends_at[0] = end;
                Call(controller, "ApplyProfile", profile);
                Call(controller, "InspectWorkshopJob", 0);
                var workbench = safe.Find("WorkbenchView");
                var ribbon = workbench.Find("WorkbenchStatus/OpenRunningCraft/JobTitle").GetComponent<TMP_Text>();
                var title = workbench.Find("WorkbenchJobDetail/ActiveItemTitle").GetComponent<TMP_Text>();
                var stats = workbench.Find("WorkbenchJobDetail/ActiveStats");
                Canvas.ForceUpdateCanvases();
                ribbon.ForceMeshUpdate();
                Check(((Color32)title.color).Equals(RarityNameColor(basic.Quality)) &&
                    ribbon.textInfo.characterInfo[0].color.Equals((Color32)ribbon.color) &&
                    ribbon.textInfo.characterInfo[ribbon.textInfo.characterCount - 1].color.Equals(RarityNameColor(basic.Quality)),
                    "The active workbench title and the item's part of the ribbon should use item rarity.");
                var readyTitle = workbench.Find("WorkbenchJobs/JobsViewport/JobsContent/Job_1/JobName").GetComponent<TMP_Text>();
                Check(((Color32)readyTitle.color).Equals(RarityNameColor(pendingClaim.Quality)), "The ready job must use its own rarity color.");
                var activeStats = stats.Cast<Transform>().Where(cell => cell.gameObject.activeSelf).ToArray();
                Check(activeStats.Length > 0 && activeStats.All(cell =>
                    cell.Find("Icon").GetComponent<Image>().sprite != null &&
                    !string.IsNullOrEmpty(cell.Find("Value").GetComponent<TMP_Text>().text)),
                    "Every active workbench stat should have its own sprite and numerical value.");
                report.checks.Add("The active and ready item names and the workbench ribbon use item rarity. Each listed stat has a sprite and a numerical value.");
                Save(canvas, camera, target, "workbench-active-craft", report);
                layout.JobRushButton.onClick.Invoke();
                var rush = safe.Find("RushConfirmation/RushCard");
                Check(((Color32)rush.Find("RushItem").GetComponent<TMP_Text>().color).Equals(RarityNameColor(basic.Quality)),
                    "The rush chooser title must use the crafted item's rarity.");
                Check(!rush.Find("RushOption_0").GetComponent<Button>().interactable &&
                    rush.Find("RushOption_1").GetComponent<Button>().interactable &&
                    rush.Find("RushOption_2").GetComponent<Button>().interactable &&
                    !rush.Find("RushOption_3").GetComponent<Button>().interactable,
                    "Rush options did not reflect the actual gold and item stock.");
                var select30 = rush.Find("RushOption_2").GetComponent<Button>();
                var confirm = rush.Find("RushConfirm").GetComponent<Button>();
                var more = rush.Find("RushQuantity/RushMore").GetComponent<Button>();
                var less = rush.Find("RushQuantity/RushLess").GetComponent<Button>();
                select30.onClick.Invoke();
                layout.SetRushRemaining(9000);
                Check(rush.Find("RushOption_2/Selected").GetComponent<TMP_Text>().text == "ВЫБРАНО" &&
                    rush.Find("RushOption_2/Selected").gameObject.activeSelf &&
                    rush.Find("RushOption_2/SelectedRail").GetComponent<Image>().enabled &&
                    !rush.Find("RushOption_1/SelectedRail").GetComponent<Image>().enabled &&
                    !rush.Find("RushOption_1/Selected").gameObject.activeSelf && more.interactable && !less.interactable,
                    "Selected option must be obvious and the initial quantity should be one.");
                more.onClick.Invoke();
                Check(!more.interactable && less.interactable && rush.Find("RushQuantity/RushCount").GetComponent<TMP_Text>().text == "2 шт." &&
                    rush.Find("RushBefore").GetComponent<TMP_Text>().text == "02:30:00" &&
                    rush.Find("RushAfter").GetComponent<TMP_Text>().text == "01:30:00" && requests.Count == 0,
                    "Quantity is stock-limited and both large timers must reflect the selected batch without charging.");
                layout.SetRushRemaining(1200);
                Check(!more.interactable && !less.interactable && rush.Find("RushAfter").GetComponent<TMP_Text>().text == "00:00:00",
                    "As the countdown approaches the end, the preview must drop any excess quantity.");
                layout.SetRushRemaining(9000);
                more.onClick.Invoke();
                Save(canvas, camera, target, "rush-payment-chooser", report);
                confirm.onClick.Invoke();
                Check(requests.Count == 1 && requests[0].slot_index == 0 && requests[0].boost_def_id == "craft_boost_30" &&
                    requests[0].expected_output_def_id == basic.ItemId && requests[0].expected_workshop_ends_at == end &&
                    requests[0].boost_count == 2 && requests[0].expected_rush_seconds == 1800 && Guid.TryParse(requests[0].request_id, out _),
                    "The selected time booster and displayed craft snapshot must reach the service.");
                layout.JobRushButton.onClick.Invoke(); select30.onClick.Invoke(); more.onClick.Invoke(); confirm.onClick.Invoke();
                Check(requests.Count == 2 && requests[0].request_id == requests[1].request_id, "Retry of the same craft action lost its receipt ID.");
                layout.JobRushButton.onClick.Invoke(); select30.onClick.Invoke(); confirm.onClick.Invoke();
                Check(requests.Count == 3 && requests[2].boost_count == 0 && requests[2].request_id != requests[1].request_id,
                    "A single boost keeps the prior request shape and changing quantity uses a fresh receipt.");
                layout.JobRushButton.onClick.Invoke(); profile.workshop_ends_at[0] = end - 600; confirm.onClick.Invoke();
                Check(requests.Count == 3, "An outdated choice sent a payment request for a changed craft.");
                report.checks.Add("Rush chooser shows selection and responsive timers, caps quantity by stock and time, and sends an idempotent batch only after confirmation.");

                profile.workshop_ends_at[0] = end;
                profile.progression.gold = 1250;
                profile.workshop_rush.max_gold_count = 5000;
                Call(controller, "ApplyProfile", profile);
                Call(controller, "InspectWorkshopJob", 0);
                layout.JobRushButton.onClick.Invoke();
                layout.SetRushRemaining(9000);
                var quantity = rush.Find("RushQuantity");
                var quantityText = quantity.Find("RushCount").GetComponent<TMP_Text>();
                var goldTotal = rush.Find("RushOption_0/Cost").GetComponent<TMP_Text>();
                var russian = CultureInfo.GetCultureInfo("ru-RU");
                Check(quantity.gameObject.activeSelf && more.interactable && !less.interactable && quantityText.text == "×1",
                    "Gold acceleration should offer an actionable quantity selector.");
                more.onClick.Invoke();
                Check(!more.interactable && less.interactable && quantityText.text == "×2" &&
                    goldTotal.text.StartsWith(1000.ToString("N0", russian), StringComparison.Ordinal) &&
                    rush.Find("RushOption_0/Duration").GetComponent<TMP_Text>().text == "−00:40:00" &&
                    rush.Find("RushAfter").GetComponent<TMP_Text>().text == "01:50:00" && requests.Count == 3,
                    "Gold quantity must be limited by the balance and show the exact price and future timer before confirmation.");
                layout.SetRushRemaining(1200);
                Check(!more.interactable && !less.interactable && quantityText.text == "×1" &&
                    goldTotal.text.StartsWith("500 ", StringComparison.Ordinal) &&
                    rush.Find("RushAfter").GetComponent<TMP_Text>().text == "00:00:00",
                    "Gold quantity must shrink as the craft approaches completion.");
                layout.SetRushRemaining(9000);
                more.onClick.Invoke();
                Save(canvas, camera, target, "rush-gold-quantity", report);
                confirm.onClick.Invoke();
                Check(requests.Count == 4 && requests[3].boost_def_id == "" && requests[3].boost_count == 2 &&
                    requests[3].expected_rush_gold == 500 && requests[3].expected_rush_seconds == 1200,
                    "Gold batch must send its count and current per-use quote.");
                layout.JobRushButton.onClick.Invoke(); more.onClick.Invoke(); confirm.onClick.Invoke();
                Check(requests.Count == 5 && requests[4].request_id == requests[3].request_id,
                    "Retry of the same gold batch should reuse its receipt ID.");

                profile.workshop_rush.max_gold_count = 0;
                var legacyDeadline = end;
                var legacyBalance = 1250L;
                var legacyReceipts = new HashSet<string>();
                CharacterGetRpcResponse LegacyProfile()
                {
                    var authoritative = Profile(catalog);
                    authoritative.progression.gold = legacyBalance;
                    authoritative.workshop_rush = profile.workshop_rush;
                    authoritative.workshop_output_def_ids[0] = basic.ItemId;
                    authoritative.workshop_ends_at[0] = legacyDeadline;
                    return authoritative;
                }
                transport.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((payload, _) =>
                {
                    var step = JsonUtility.FromJson<RushRequest>(payload);
                    requests.Add(step);
                    Check(step.boost_count == 0 && step.expected_rush_gold == 500 && step.expected_rush_seconds == 1200,
                        "The previous server only accepts single gold payments with their per-use quote.");
                    if (legacyReceipts.Contains(step.request_id)) return Task.FromResult(LegacyProfile());
                    Check(step.expected_workshop_ends_at == legacyDeadline && step.expected_output_def_id == basic.ItemId,
                        "Legacy payment was not guarded by the previous acknowledged craft deadline.");
                    legacyReceipts.Add(step.request_id);
                    legacyBalance -= 500;
                    legacyDeadline -= 1200;
                    return Task.FromResult(legacyReceipts.Count == 1 ? null : LegacyProfile());
                }));
                layout.JobRushButton.onClick.Invoke();
                layout.SetRushRemaining(9000);
                Check(quantity.gameObject.activeSelf && more.interactable && !less.interactable,
                    "The previous server's quote should also show a working plus.");
                more.onClick.Invoke();
                Check(quantityText.text == "×2" && goldTotal.text.StartsWith(1000.ToString("N0", russian), StringComparison.Ordinal) &&
                    rush.Find("RushAfter").GetComponent<TMP_Text>().text == "01:50:00" &&
                    quantity.Find("RushLegacyNote").gameObject.activeSelf && requests.Count == 5,
                    "A previous server quote must preview both payments before any money is spent.");
                confirm.onClick.Invoke();
                Check(requests.Count == 8 && requests[5].request_id == requests[6].request_id &&
                    requests[6].request_id != requests[7].request_id && legacyReceipts.Count == 2 &&
                    legacyBalance == 250 && legacyDeadline == end - 2400,
                    "A lost reply must retry exactly one receipt before applying the second payment.");
                report.checks.Add("Gold quantity previews combined price and time and uses the previous server's guarded single-payment RPC with safe receipt reuse.");

                var partialRequests = new List<RushRequest>();
                transport.SetValue(null, new Func<string, CancellationToken, Task<CharacterGetRpcResponse>>((payload, _) =>
                {
                    partialRequests.Add(JsonUtility.FromJson<RushRequest>(payload));
                    return Task.FromResult(partialRequests.Count == 1 ? LegacyProfile() :
                        new CharacterGetRpcResponse { ok = false, err = "workshop_rush_quote_changed" });
                }));
                var legacyRush = typeof(CharacterProfileService).GetMethod("WorkshopLegacyGoldRushAsync",
                    BindingFlags.Static | BindingFlags.NonPublic);
                var partial = ((Task<CharacterGetRpcResponse>)legacyRush.Invoke(null, new object[] {
                    0, basic.ItemId, legacyDeadline + 1200, Guid.NewGuid().ToString(), 500, 1200, 3, CancellationToken.None
                })).GetAwaiter().GetResult();
                Check(!partial.ok && partial.local_gold_rush_applied == 1 && partial.local_gold_rush_requested == 3 &&
                    partial.err == "workshop_rush_quote_changed" && partialRequests.Count == 2 &&
                    partialRequests[1].expected_workshop_ends_at == legacyDeadline,
                    "A changed quote must stop the legacy sequence and expose the confirmed partial count.");
                report.checks.Add("A rejected later legacy payment stops the sequence with an accurate confirmed partial count.");
                Check(!controllerRoot.activeInHierarchy && !controller.enabled, "The offline controller was activated.");
                report.passed = true;
            }
            finally
            {
                transport.SetValue(null, originalTransport);
                RenderTexture.active = previousTexture;
                if (camera != null) camera.targetTexture = null;
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                if (controllerRoot != null) UnityEngine.Object.DestroyImmediate(controllerRoot);
                EditorSceneManager.CloseScene(scene, true);
                if (originalScene.IsValid() && originalScene.isLoaded) SceneManager.SetActiveScene(originalScene);
                File.WriteAllText(Output + "/workshop-recipes-report.json", JsonUtility.ToJson(report, true));
            }
            return "PASS workshop catalog and rush chooser. Native screenshots saved.";
        }

        private static CharacterGetRpcResponse Profile(ItemCatalog catalog)
        {
            var ids = catalog.EnumerateDefinitions().Where(item => item.Kind == ItemKind.Equipment).Select(item => item.ItemId)
                .Concat(new[] { "ingot_green", "ingot_blue", "ingot_purple", "tesseract", "craft_boost_15", "craft_boost_30" }).ToArray();
            return new CharacterGetRpcResponse
            { ok = true, progression = new Progression { level = 12, ore = 1000000, gold = 1000000 }, equipment_def_ids = new string[EquipmentSlots.Count],
                inventory_def_ids = ids, inventory_counts = ids.Select(id => id.StartsWith("eq_", StringComparison.Ordinal) ? 1 : 500).ToArray(),
                learned_recipe_ids = catalog.EnumerateDefinitions().Where(item => item.Kind == ItemKind.Recipe).Select(item => item.ItemId).ToArray(),
                workshop_output_def_ids = new string[EquipmentSlots.Count], workshop_ends_at = new int[EquipmentSlots.Count] };
        }

        private static Button BlueprintButton(Transform content, string id)
        {
            return Rows(content).Select(row => row.GetChild(0)).Single(row => row.name == "Blueprint_" + id).GetComponent<Button>();
        }

        private static Color32 RarityNameColor(ItemQualityTier quality)
        {
            var frame = EquipmentSlotView.QualitySlotColor(quality);
            frame.a = 1f;
            return Color.Lerp(frame, Color.white, .28f);
        }

        private static void Save(Canvas canvas, Camera camera, RenderTexture target, string name, Report report)
        {
            foreach (var child in canvas.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
            Canvas.ForceUpdateCanvases();
            foreach (var text in canvas.GetComponentsInChildren<TMP_Text>()) text.ForceMeshUpdate();
            void Render() { if (GraphicsSettings.currentRenderPipeline != null) RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target }); else camera.Render(); }
            Render(); Canvas.ForceUpdateCanvases(); Render(); RenderTexture.active = target;
            var pixels = new Texture2D(1080, 1920, TextureFormat.RGB24, false);
            try { pixels.ReadPixels(new Rect(0, 0, 1080, 1920), 0, 0); pixels.Apply(); var path = Output + "/" + name + ".png"; File.WriteAllBytes(path, pixels.EncodeToPNG()); report.screenshots.Add(path); }
            finally { UnityEngine.Object.DestroyImmediate(pixels); }
        }

        private static Text LegacyText(Transform parent, string name, string value, int size)
        {
            var text = ExpeditionUi.Rect(parent, name, 0, 0, 1, 1).gameObject.AddComponent<Text>();
            text.font = ExpeditionTheme.LegacyFont; text.text = value; text.fontSize = size; text.raycastTarget = false; return text;
        }
        private static Transform[] Rows(Transform content) => content.Cast<Transform>().Where(row => row.name == "RecipeRow" && row.gameObject.activeSelf).ToArray();
        private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Hidden).GetValue(target);
        private static void Set(object target, string field, object value) => target.GetType().GetField(field, Hidden).SetValue(target, value);
        private static object Call(object target, string method, params object[] arguments) => target.GetType().GetMethod(method, Hidden).Invoke(target, arguments);
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
