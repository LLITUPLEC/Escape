using System;
using System.IO;
using System.Reflection;
using Project.Character;
using Project.UI;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    public static class ExpeditionProgressUiQa
    {
        private const string Output = ".cache/qa/progress-ui";
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static int _checks;

        public static void RunBatch()
        {
            _checks = 0;
            Directory.CreateDirectory(Output);
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            var original = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            try
            {
                TestDanger();
                Render(1920);
                Render(2400);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (original.IsValid()) SceneManager.SetActiveScene(original);
            }
            Debug.Log(ExpeditionWorkshopRecipeQa.Run());
            ExpeditionAudioSettingsQa.RunPreferencesBatch();
            File.WriteAllText(Output + "/report.json", $"{{\"passed\":true,\"checks\":{_checks},\"networkActions\":false}}");
            Debug.Log($"Expedition progress UI: {_checks} passed.");
        }

        private static void TestDanger()
        {
            var stats = new StatsMap { hp = 240, damage = 25, armor = 40, crit_chance = .15f };
            Require(MonsterModalView.EstimateDanger(null, 240, 25, 40, .15f, 0) < 0, "Unavailable profile has no threat guess.");
            Require(MonsterModalView.EstimateDanger(stats, 240, 25, 40, .15f, 0) == 1, "Equal stats are rated equal.");
            Require(MonsterModalView.EstimateDanger(stats, 100, 15, 10, .05f, 0) == 0, "A weaker opponent is green.");
            Require(MonsterModalView.EstimateDanger(stats, 300, 30, 50, .17f, 0) == 2, "A moderately stronger opponent is challenging.");
            Require(MonsterModalView.EstimateDanger(stats, 350, 38, 55, .2f, 0) == 3, "A strong opponent is orange.");
            Require(MonsterModalView.EstimateDanger(stats, 900, 150, 120, .3f, 75) == 4, "A much stronger opponent is red.");
            var catalog = UnityEditor.AssetDatabase.LoadAssetAtPath<ItemCatalog>("Assets/_Project/Data/Character/Items/MainItemCatalog.asset");
            foreach (var minutes in new[] { 15, 30, 60 })
            {
                var def = catalog.Get("craft_boost_" + minutes);
                Require(def != null && def.Icon != null && def.Icon.texture.width <= 256 && def.MaxStack == 99,
                    $"The {minutes}-minute item is present, with optimized sprite.");
            }
        }

        private static void Render(int height)
        {
            var camera = new GameObject("ProgressQaCamera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.position = new Vector3(0, 0, -10);
            camera.orthographic = true;
            camera.orthographicSize = height / 2f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(11, 22, 28, 255);
            camera.cullingMask = 1 << 31;
            var target = new RenderTexture(1080, height, 24);
            target.Create();
            camera.targetTexture = target;
            var canvas = new GameObject("ProgressQaCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster)).GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 1;
            canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
            var host = (RectTransform)canvas.transform;
            try
            {
                var energy = new EnergyHeaderPurchaseController(host, ExpeditionTheme.Icon("energy"),
                    UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/resources_hud/matter.png"),
                    ExpeditionTheme.Icon("gold"), null, default);
                On(energy, "Build");
                typeof(EnergyHeaderPurchaseController).GetField("_resources", Instance).SetValue(energy,
                    new PlayerResourcesRpcResponse { ok = true, energy = 145, energy_max = 5000, energy_regen_cap = 170,
                        energy_regen_seconds = 60, gold = 3700, matter = 5 });
                On(energy, "ShowOffers");
                On(energy, "Draw");
                var dialog = ExpeditionUi.Find(host, "EnergyBuyDialog");
                dialog.gameObject.SetActive(true);
                var seal = ExpeditionUi.Find(dialog, "EnergyRecoveryHint").GetComponent<TMP_Text>();
                Require(seal.text.Contains("170") && seal.text.Contains("за 1 мин."), "Energy panel shows authoritative cap and rate.");
                var gold = ExpeditionUi.Find(dialog, "Offer-gold");
                var plus = ExpeditionUi.Find(gold, "Plus").GetComponent<Button>();
                Require(plus.GetComponent<Image>().sprite == null, "Stepper uses a flat fill and no plate.");
                plus.onClick.Invoke();
                Require(ExpeditionUi.Find(gold, "Count").GetComponent<TMP_Text>().text == "2", "The flat stepper changes quantity.");
                Save(camera, host, $"{Output}/energy-{height}.png");
                ExpeditionUi.Find(gold, "Select").GetComponent<Button>().onClick.Invoke();
                var summary = ExpeditionUi.Find(dialog, "Summary").GetComponent<TMP_Text>().text;
                Require(summary.Contains("+200") && summary.Contains("золота"), "Confirmation shows both the grant and cost.");
                Save(camera, host, $"{Output}/energy-confirm-{height}.png");
                UnityEngine.Object.DestroyImmediate(dialog.gameObject);

                var fixture = new GlobalBossService.State
                {
                    ok = true, event_id = "qa-week", name = "Сердце Разлома", hp = 0, hp_max = 300000,
                    status = "dead", ends_at = 1795381200, server_now = 1795294800,
                    attempts_total = 4, max_turns = 30, eligibility_required = 100,
                    base_damage = 3500, base_armor = 1000, base_crit = .05f,
                    rewards_preview = new[]
                    {
                        new GlobalBossService.Reward { def_id = "tesseract", amount = 2 },
                        new GlobalBossService.Reward { resource = "gold", amount = 700 }
                    }
                };
                var boss = ExpeditionGlobalBossPanel.Open(host, fixture);
                var clock = ExpeditionUi.Find(boss.transform, "EventClock").GetComponent<TMP_Text>();
                Require(clock.text.Contains("Новый босс:") && clock.text.Contains("МСК") && clock.text.Contains("через 1 д."),
                    "Defeated boss shows the next opening and the countdown.");
                Require(!ExpeditionUi.Find(boss.transform, "LegendaryRecipeLabel").gameObject.activeSelf &&
                        ExpeditionUi.Find(boss.transform, "TesseractLabel").GetComponent<TMP_Text>().text.Contains("×2"),
                    "The trophy preview uses the event's saved rewards.");
                Save(camera, host, $"{Output}/world-boss-defeated-{height}.png");
                ExpeditionUi.Find(boss.transform, "RewardDetails").GetComponent<Button>().onClick.Invoke();
                var composition = ExpeditionUi.Find(boss.transform, "Composition").GetComponent<TMP_Text>();
                Require(composition.text.Contains("Тессеракт ×2") && composition.text.Contains("Золото +700") &&
                        !composition.text.Contains("чертёж"), "The reward detail lists only configured contents.");
                UnityEngine.Object.DestroyImmediate(boss.gameObject);

                var prefab = UnityEngine.Resources.Load<GameObject>("UI/MonsterModal");
                Require(prefab != null, "The shipped monster dossier is available.");
                var monster = UnityEngine.Object.Instantiate(prefab, host).GetComponent<MonsterModalView>();
                monster.ApplyExpeditionStyle();
                // The production dossier uses a detached overlay. Give only this
                // test instance the RenderTexture camera so it appears in Edit mode.
                var dossierCanvas = monster.GetComponent<Canvas>();
                dossierCanvas.renderMode = RenderMode.ScreenSpaceCamera;
                dossierCanvas.worldCamera = camera;
                dossierCanvas.planeDistance = 1;
                monster.SetExpeditionContext(ExpeditionTheme.Icon("hero"), 8, "Средняя", false);
                monster.TitleText.text = "Страж восьмого этажа";
                var values = new[] { "350", "38", "55", "20%", "25" };
                for (var i = 0; i < values.Length; i++) monster.StatTexts[i].text = values[i];
                monster.SetDanger(new StatsMap { hp = 240, damage = 25, armor = 40, crit_chance = .15f },
                    350, 38, 55, .2f, 0, true);
                monster.gameObject.SetActive(true);
                var assessment = ExpeditionUi.Find(monster.transform, "Assessment").GetComponent<TMP_Text>();
                Require(assessment.isActiveAndEnabled && assessment.text == "Обходи стороной", "Danger is visible in the shipped dossier.");
                Require(assessment.fontSizeMax == 52 && assessment.fontSizeMin >= 38, "The danger caption uses the enlarged size.");
                typeof(MonsterModalView).GetMethod("Update", Instance).Invoke(monster, null);
                Require(assessment.canvasRenderer.GetAlpha() < 1f, "The danger caption animates its opacity.");
                VerifyRewardHints(monster, camera, height);
                Save(camera, monster.transform, $"{Output}/monster-danger-{height}.png");
                UnityEngine.Object.DestroyImmediate(monster.gameObject);
            }
            finally
            {
                camera.targetTexture = null;
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(canvas.gameObject);
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
            }
        }

        private static void VerifyRewardHints(MonsterModalView view, Camera camera, int height)
        {
            var holder = new GameObject("OfflineMonsterRewards");
            holder.SetActive(false);
            try
            {
                var controller = holder.AddComponent<MineSceneController>();
                typeof(MineSceneController).GetField("_modalMonsterRewardsTitle", Instance).SetValue(controller, view.RewardsSectionTitle);
                typeof(MineSceneController).GetField("_modalMonsterRewardsColumnsRoot", Instance).SetValue(controller, view.RewardsDynamicRoot);
                typeof(MineSceneController).GetField("_modalMonsterRewardsValueFont", Instance).SetValue(controller, view.MonsterRewardsValueFont);
                typeof(MineSceneController).GetField("_difficulty", Instance).SetValue(controller, "medium");
                var botType = typeof(MineSceneController).GetNestedType("PveBotInfo", BindingFlags.NonPublic);
                var bot = JsonUtility.FromJson("{\"floor\":8,\"reward_xp\":1200,\"reward_gold\":42000,\"reward_ore\":6300," +
                    "\"reward_ingots\":30,\"reward_key_id\":\"dark_key\",\"reward_key_amount\":1," +
                    "\"reward_matter_min\":5,\"reward_matter_max\":18,\"reward_blueprint\":\"blue\"," +
                    "\"relic_recipe_chance\":25,\"relic_recipe_ids\":[\"recipe_relic_capacitor_blue\"]," +
                    "\"relic_recipe_rarity\":\"blue\",\"reward_tesseract_chance\":0.25," +
                    "\"craft_boost_id\":\"craft_boost_30\",\"craft_boost_amount\":2}", botType);
                typeof(MineSceneController).GetMethod("PopulateMonsterRewards", Instance).Invoke(controller, new[] { bot, view });
                view.RefreshDynamicStyles();
                Canvas.ForceUpdateCanvases();
                var cells = view.RewardsDynamicRoot.GetComponentsInChildren<Button>();
                Require(cells.Length == 10, "Every reward type has a touch target.");
                foreach (var cell in cells)
                {
                    Require(cell.targetGraphic.raycastTarget, "A reward cell is touchable.");
                    cell.onClick.Invoke();
                    var layer = ExpeditionUi.Find(view.transform, "RewardHintLayer");
                    var title = ExpeditionUi.Find(layer, "Title").GetComponent<TMP_Text>();
                    var description = ExpeditionUi.Find(layer, "Description").GetComponent<TMP_Text>();
                    Require(layer.gameObject.activeSelf && title.text.Length > 0 && description.text.Length > 0,
                        "Every reward opens a compact explanatory hint.");
                    Canvas.ForceUpdateCanvases();
                    title.ForceMeshUpdate(); description.ForceMeshUpdate();
                    Require(!title.isTextOverflowing && !description.isTextOverflowing, "Reward hint text fits.");
                    if (cell == cells[cells.Length - 1])
                        Save(camera, view.transform, $"{Output}/monster-reward-hint-{height}.png");
                    layer.GetComponent<Button>().onClick.Invoke();
                    Require(!layer.gameObject.activeSelf, "Tapping outside closes a reward hint.");
                }
                cells[0].onClick.Invoke();
                view.SetExpeditionContext(null, 8, "Средняя", true);
                Require(!ExpeditionUi.Find(view.transform, "RewardHintLayer").gameObject.activeSelf,
                    "Changing the dossier context closes a previous reward hint.");
                view.SetExpeditionContext(ExpeditionTheme.Icon("hero"), 8, "Средняя", false);
            }
            finally { UnityEngine.Object.DestroyImmediate(holder); }
        }

        private static void On(EnergyHeaderPurchaseController controller, string method)
            => typeof(EnergyHeaderPurchaseController).GetMethod(method, Instance).Invoke(controller, null);

        private static void Save(Camera camera, Transform host, string file)
        {
            foreach (var child in host.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
            Canvas.ForceUpdateCanvases();
            camera.Render();
            var previous = RenderTexture.active;
            var target = camera.targetTexture;
            RenderTexture.active = target;
            var png = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                png.ReadPixels(new Rect(0, 0, png.width, png.height), 0, 0);
                png.Apply();
                File.WriteAllBytes(file, png.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(png);
                RenderTexture.active = previous;
            }
        }

        private static void Require(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            _checks++;
        }
    }
}
