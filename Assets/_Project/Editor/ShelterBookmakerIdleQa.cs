using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Project.Character;
using Project.Character.UI;
using Project.Match3;
using Project.Nakama;
using Project.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    public static class ShelterBookmakerIdleQa
    {
        private const string Output = ".cache/qa/bookmaker-idle-unity";
        private const string RosterOutput = ".cache/qa/shelter-outfit-idle-captures";
        private const int Width = 1080;
        private const int QaLayer = 31;
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public string error;
            public List<string> checks = new();
            public List<string> screenshots = new();
            public List<string> failures = new();
        }

        [Serializable]
        private sealed class OutfitTiming
        {
            public float duration;
            public EffectTiming[] effects;
        }

        [Serializable]
        private sealed class EffectTiming
        {
            public float peak;
        }

        public static void RunBatch()
        {
            RequireEditMode();
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            Run();
        }

        public static void RunRosterBatch()
        {
            RequireEditMode();
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            RunRoster();
        }

        [MenuItem("Tools/Expedition/Verify Bookmaker Shelter Idle")]
        public static void Run() => RunChecks(false);

        [MenuItem("Tools/Expedition/Verify All Shelter Idles")]
        public static void RunRoster() => RunChecks(true);

        private static void RunChecks(bool wholeRoster)
        {
            RequireEditMode();
            var output = wholeRoster ? RosterOutput : Output;
            Directory.CreateDirectory(output);
            var report = new Report();
            var statics = new Dictionary<FieldInfo, object>();
            Save(statics, typeof(NakamaBootstrap), "<Instance>k__BackingField");
            Save(statics, typeof(AccountGender), "_scope", "_loaded", "_female", "_canChoose", "_unsupported");
            Save(statics, typeof(CharacterAppearance), "_scope", "_loaded", "_female", "_genderLoaded", "_current", "Changed");
            Save(statics, typeof(CharacterAppearanceService), "_scope", "_loaded", "_saving", "_state");
            try
            {
                SetStatic(typeof(NakamaBootstrap), "<Instance>k__BackingField", null);
                SetStatic(typeof(CharacterAppearance), "Changed", null);
                foreach (var height in new[] { 1920, 2400 })
                foreach (var female in new[] { false, true })
                {
                    if (wholeRoster) VerifyProfile(height, female, report, true);
                    VerifyProfile(height, female, report, false, output);
                }
                if (report.failures.Count != 0)
                    throw new InvalidOperationException(string.Join(Environment.NewLine, report.failures));
                report.passed = true;
                Debug.Log($"PASS Shelter {(wholeRoster ? "roster" : "Bookmaker")} idle: {report.checks.Count} checks and {report.screenshots.Count} native screenshots in {output}.");
            }
            catch (Exception error)
            {
                report.error = error.ToString();
                throw;
            }
            finally
            {
                foreach (var saved in statics) saved.Key.SetValue(null, saved.Value);
                File.WriteAllText(Path.Combine(output, "report.json"), JsonUtility.ToJson(report, true));
            }
        }

        private static void VerifyProfile(int height, bool female, Report report, bool wholeRoster, string output = RosterOutput)
        {
            var original = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            scene.name = "MainMenu";
            SceneManager.SetActiveScene(scene);
            var previousTarget = RenderTexture.active;
            var target = new RenderTexture(Width, height, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(Width, height, TextureFormat.RGB24, false);
            var gender = female ? "female" : "male";
            var profile = $"{Width}x{height}-{gender}";
            try
            {
                var camera = new GameObject("BookmakerIdleQaCamera").AddComponent<Camera>();
                camera.orthographic = true;
                camera.orthographicSize = height * .5f;
                camera.transform.position = new Vector3(0, 0, -10);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = ExpeditionTheme.Panel;
                camera.cullingMask = 1 << QaLayer;
                camera.targetTexture = target;
                target.Create();

                var root = new GameObject("BookmakerIdleQaCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                root.GetComponent<Canvas>().sortingOrder = 70;
                var inset = height > 1920;
                var content = ExpeditionUi.Rect(root.transform, "ExpeditionSafeArea", inset ? 18f / Width : 0,
                    inset ? 40f / height : 0, inset ? 1 - 6f / Width : 1, inset ? 1 - 80f / height : 1);
                var body = ExpeditionUi.Rect(content, "ExpeditionScenePageHost", 0, 0, 1, 1);
                var modalHost = ExpeditionUi.Rect(root.transform, "ExpeditionModalHost", 0, 0, 1, 1);
                var presenterRoot = new GameObject("DisabledBookmakerQaPresenter");
                presenterRoot.SetActive(false);
                var presenter = presenterRoot.AddComponent<ExpeditionPresentation>();
                SetInstance(presenter, "_scene", scene);
                SetInstance(presenter, "_content", content);
                SetInstance(presenter, "_sceneBody", body);
                SetInstance(presenter, "_modalHost", modalHost);

                SelectAppearance(female, wholeRoster ? "default" : "bookmaker");
                Method(typeof(ExpeditionPresentation), "BuildShelter").Invoke(presenter, null);
                foreach (var sceneRoot in scene.GetRootGameObjects())
                foreach (var canvas in sceneRoot.GetComponentsInChildren<Canvas>(true))
                {
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = camera;
                    canvas.planeDistance = 1;
                    canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                    if (!canvas.TryGetComponent<CanvasScaler>(out var scaler)) continue;
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution = new Vector2(1080, 1920);
                    scaler.matchWidthOrHeight = .5f;
                }

                var hero = body.Find("ShelterHero").GetComponent<Image>();
                var binding = hero.GetComponent<CharacterAppearanceImage>();
                var refresh = Method(typeof(CharacterAppearanceImage), "Refresh");
                var world = (ExpeditionSceneWorld)typeof(ExpeditionPresentation).GetField("_world", Instance).GetValue(presenter);
                var layout = Method(typeof(ExpeditionSceneWorld), "LateUpdate");
                Color32[] Capture(string label = null)
                {
                    foreach (var sceneRoot in scene.GetRootGameObjects())
                    foreach (var node in sceneRoot.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = QaLayer;
                    Canvas.ForceUpdateCanvases();
                    void Render()
                    {
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        else RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                    }
                    Render();
                    Canvas.ForceUpdateCanvases();
                    layout.Invoke(world, null);
                    Canvas.ForceUpdateCanvases();
                    Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, Width, height), 0, 0);
                    pixels.Apply();
                    if (label != null)
                    {
                        var path = Path.Combine(output, $"{profile}-{label}.png");
                        File.WriteAllBytes(path, pixels.EncodeToPNG());
                        report.screenshots.Add(path);
                    }
                    return pixels.GetPixels32();
                }

                if (wholeRoster)
                {
                    VerifyOutfitRoster(hero, body, world.Illustration.rectTransform, binding, refresh, Capture, camera, height, female, profile, report);
                    return;
                }

                var selected = hero.sprite;
                Check(selected != null && selected.name == $"bookmaker-{gender}-body", "Shelter binds the selected Bookmaker appearance", profile, report);
                var animatorType = typeof(ExpeditionPresentation).Assembly.GetType("Project.UI.ShelterBookmakerIdle", true);
                var animator = hero.GetComponent(animatorType);
                Check(animator != null, "BuildShelter installs the idle renderer on its own hero", profile, report);
                var gesture = Method(animatorType, "RenderGesture");
                var restore = Method(animatorType, "RestoreStill");
                bool Pose(float time) => (bool)gesture.Invoke(animator, new object[] { time });

                Check(!Pose(0), "The first pose leaves the original still visible", profile, report);
                var still = Capture("rest");
                VerifyFraming(hero, body, world.Illustration.rectTransform, camera, height, profile, report);
                var cards = Region(hero.rectTransform, camera, new Rect(.035f, .72f, .31f, .22f), height);
                var feet = Region(hero.rectTransform, camera, new Rect(.41f, .02f, .34f, .18f), height);
                var shoulder = Region(hero.rectTransform, camera,
                    female ? new Rect(.52f, .68f, .15f, .12f) : new Rect(.52f, .69f, .15f, .13f), height);
                var cardSideShoulder = Region(hero.rectTransform, camera,
                    female ? new Rect(.311f, .762f, .039f, .055f) : new Rect(.275f, .746f, .03f, .068f), height);
                Check(cards.width > 10 && cards.height > 10 && feet.width > 10 && feet.height > 10 && shoulder.width > 10 && shoulder.height > 10,
                    "Cards, boots and shoulder are all inside the native capture", profile, report);
                Check(Pose(.84f), "The gesture renders its first card motion", profile, report);
                var fan = Capture("gesture");
                var glow = hero.transform.Find("BookmakerIdleLayers/FanGlow");
                var sparks = hero.transform.Find("BookmakerIdleLayers/FanSparks");
                Check(glow != null && sparks != null && !glow.gameObject.activeSelf && !sparks.gameObject.activeSelf,
                    "The shared fan effects stay inactive during early card motion", profile, report);
                Check(Changed(still, fan, cards) > 60, "Rendered card pixels move", profile, report);
                Check(Changed(still, fan, feet) == 0 && Changed(still, fan, shoulder) == 0,
                    "Boots and opposite shoulder stay in place", profile, report);
                Check(hero.sprite == selected && body.Find("ShelterContactShadow").GetComponent<Image>().enabled,
                    "Animated pose retains the grounding sprite and visible contact shadow", profile, report);
                Check(Pose(1.9f), "Later key pose renders", profile, report);
                var secondPose = Capture("second-pose");
                Check(!glow.gameObject.activeSelf && !sparks.gameObject.activeSelf,
                    "The glow and sparks remain inactive before the fan opens", profile, report);
                Check(Changed(fan, secondPose, cards) > 60 && Changed(still, secondPose, feet) == 0 && Changed(still, secondPose, shoulder) == 0,
                    "Later card motion changes position while the body stays planted", profile, report);
                Check(cardSideShoulder.width > 5 && Changed(fan, secondPose, cardSideShoulder) == 0,
                    "The shoulder beside the cards remains fixed throughout the gesture", profile, report);
                var hat = Region(hero.rectTransform, camera, new Rect(.38f, .885f, .27f, .113f), height);
                Check(Changed(fan, secondPose, hat) > 60, "The hat follows the late head nod", profile, report);
                var smile = hero.transform.Find("BookmakerIdleLayers/Smile");
                Check(smile != null && smile.gameObject.activeInHierarchy, "The smile layer is active during the flourish", profile, report);
                smile.gameObject.SetActive(false);
                var smileArea = Region(hero.rectTransform, camera, new Rect(.44f, .85f, .15f, .07f), height);
                Check(Changed(secondPose, Capture(), smileArea) > 20, "The smile overlay paints the face during the flourish", profile, report);
                smile.gameObject.SetActive(true);

                Check(Pose(2.22f) && glow.gameObject.activeInHierarchy && sparks.gameObject.activeInHierarchy,
                    "The fan opening activates the shared glow and sparks", profile, report);
                var openFan = Capture("fan-effects");
                glow.gameObject.SetActive(false);
                sparks.gameObject.SetActive(false);
                var effectsArea = Region(hero.rectTransform, camera, new Rect(.02f, .80f, .316f, .13f), height);
                var fanWithoutEffects = Capture();
                var completeFrame = new RectInt(0, 0, Width, height);
                var localEffectPixels = Changed(openFan, fanWithoutEffects, effectsArea);
                Check(localEffectPixels > 20 && Changed(openFan, fanWithoutEffects, completeFrame) == localEffectPixels,
                    "The glow and sparks render only around the open cards", profile, report);
                Check(Changed(still, openFan, feet) == 0 && Changed(still, openFan, shoulder) == 0,
                    "The fan effects leave the boots and opposite shoulder unchanged", profile, report);
                Check(Pose(2.22f) && glow.gameObject.activeInHierarchy && sparks.gameObject.activeInHierarchy,
                    "The renderer restores the effects at the opening pose", profile, report);
                Check(Pose(2.63f) && !glow.gameObject.activeSelf && !sparks.gameObject.activeSelf,
                    "Both effects clear before the gesture returns to rest", profile, report);

                restore.Invoke(animator, null);
                Check(Changed(still, Capture(), completeFrame) == 0, "Restoring returns the visible still", profile, report);

                Check(Pose(.84f), "The gesture can restart after restoring the still", profile, report);
                SelectAppearance(!female, "bookmaker");
                refresh.Invoke(binding, null);
                var otherGender = female ? "male" : "female";
                var otherSprite = hero.sprite;
                Check(!Pose(0) && otherSprite != null && otherSprite.name == $"bookmaker-{otherGender}-body" && hero.color.a > .99f,
                    "Changing to the other Bookmaker restores its original sprite", profile, report);
                var switchedStill = Capture();
                var switchedFeet = Region(hero.rectTransform, camera, new Rect(.41f, .02f, .34f, .18f), height);
                var switchedPivot = hero.rectTransform.pivot;
                Check(Pose(.84f), "The other Bookmaker animates in the same Shelter view", profile, report);
                var switchedGesture = Capture();
                var switchedBody = hero.transform.Find("BookmakerIdleLayers/Body").GetComponent<Graphic>();
                Check(switchedBody.mainTexture == otherSprite.texture && Changed(switchedStill, switchedGesture, switchedFeet) == 0 &&
                    ExpeditionCombatantGrounding.TryGet(otherSprite, out var otherFootprint) && switchedPivot == otherFootprint.Contact &&
                    hero.rectTransform.pivot == switchedPivot,
                    "The new rig uses its own body texture and preserves its grounded boot position", profile, report);

                SelectAppearance(female, "default");
                refresh.Invoke(binding, null);
                var sourceName = female ? "dawnwarden-female-body" : "hero";
                Check(!Pose(.84f) && hero.sprite != null && hero.sprite.name == sourceName && hero.enabled && hero.color.a > .99f,
                    sourceName + " becomes visible when changing appearance during the gesture", profile, report);
                var unchanged = Capture();
                Check(!Pose(1.9f) && Changed(unchanged, Capture(), completeFrame) == 0,
                    sourceName + " has no animation layers or changed pixels", profile, report);
            }
            finally
            {
                RenderTexture.active = previousTarget;
                EditorSceneManager.CloseScene(scene, true);
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        private static void VerifyOutfitRoster(Image hero, RectTransform body, RectTransform backdrop, CharacterAppearanceImage binding,
            MethodInfo refresh, Func<string, Color32[]> capture, Camera camera, int height, bool female, string profile, Report report)
        {
            var animatorType = typeof(ExpeditionPresentation).Assembly.GetType("Project.UI.ShelterOutfitIdle", true);
            var animator = hero.GetComponent(animatorType);
            Check(animator != null, "BuildShelter installs the outfit idle renderer", profile, report);
            var gesture = Method(animatorType, "RenderGesture");
            var restore = Method(animatorType, "RestoreStill");
            var full = new RectInt(0, 0, Width, height);
            bool Pose(float time) => (bool)gesture.Invoke(animator, new object[] { time });

            var themes = new List<string> { "default" };
            foreach (var theme in CharacterAppearance.Themes)
                if (theme.Id != "bookmaker") themes.Add(theme.Id);

            foreach (var theme in themes)
            {
                try { VerifyOutfit(theme); }
                catch (InvalidOperationException error) { report.failures.Add(error.Message); }
                finally { restore.Invoke(animator, null); }
            }

            void VerifyOutfit(string theme)
            {
                SelectAppearance(female, theme);
                refresh.Invoke(binding, null);
                var selected = hero.sprite;
                var suffix = female ? "female" : "male";
                var expected = theme == "default" ? (female ? "dawnwarden-female-body" : "hero") : $"{theme}-{suffix}-body";
                var outfit = $"{profile}/{theme}";
                Check(!Pose(0) && selected != null && selected.name == expected, "The selected appearance starts in its original pose", outfit, report);
                var rigName = female && theme == "default" ? "hero-female" : expected;
                var asset = Resources.Load<TextAsset>($"Expedition/AppearanceIdle/{rigName}/rig");
                var timing = asset != null ? JsonUtility.FromJson<OutfitTiming>(asset.text) : null;
                Check(timing != null && timing.duration > 0 && timing.effects != null && timing.effects.Length > 0,
                    "The sprite has its own movement and effect data", outfit, report);
                var savePreview = height == 1920 || theme == "phoenix";
                var still = capture(savePreview ? $"{theme}-rest" : null);
                VerifyFraming(hero, body, backdrop, camera, height, outfit, report);
                var feet = Region(hero.rectTransform, camera, new Rect(.11f, 0, .78f, .14f), height);
                var time = timing.duration * timing.effects[0].peak;
                Check(Pose(time), "The layered pose activates through the Shelter renderer", outfit, report);
                var motion = capture(savePreview ? $"{theme}-gesture" : null);
                var rear = hero.transform.Find("OutfitIdleLayers/BehindEffects");
                var front = hero.transform.Find("OutfitIdleLayers/FrontEffects");
                Check(rear != null && front != null && hero.sprite == selected &&
                    body.Find("ShelterContactShadow").GetComponent<Image>().enabled,
                    "The layered pose preserves its source sprite and contact shadow", outfit, report);
                rear.gameObject.SetActive(false);
                front.gameObject.SetActive(false);
                var noEffects = capture(null);
                if (theme == "phoenix")
                {
                    var headBounds = female
                        ? new Rect(605f / 1024, 1 - 482f / 1536, 125f / 1024, 117f / 1536)
                        : new Rect(588f / 1024, 1 - 489f / 1536, 142f / 1024, 149f / 1536);
                    var head = Region(hero.rectTransform, camera, headBounds, height);
                    Check(Changed(still, noEffects, head) == 0, "The hammer gesture preserves face and neck pixels", outfit, report);
                }
                Check(Changed(motion, noEffects, full) > 12, "The outfit effect draws at its peak", outfit, report);
                Check(Changed(still, noEffects, full) > 65, "The character layers visibly move without the effect", outfit, report);
                Check(feet.height > 10 && Changed(still, motion, feet) == 0, "The boots stay planted during the gesture", outfit, report);
                restore.Invoke(animator, null);
                Check(Changed(still, capture(null), full) == 0, "The image returns to its original pose", outfit, report);
            }

            SelectAppearance(female, "bookmaker");
            refresh.Invoke(binding, null);
            Check(!Pose(1) && hero.color.a > .99f, "Bookmaker remains on its own idle renderer", profile, report);
        }

        private static void VerifyFraming(Image hero, RectTransform body, RectTransform backdrop, Camera camera, int height, string profile, Report report)
        {
            var worldBottomLeft = ScreenPoint(backdrop, camera, 0, 0);
            var worldTopRight = ScreenPoint(backdrop, camera, 1, 1);
            Check(worldBottomLeft.x <= 1 && worldBottomLeft.y <= 1 && worldTopRight.x >= Width - 1 && worldTopRight.y >= height - 1,
                "The backdrop fills the physical viewport", profile, report);
            var lanternLeft = ScreenPoint(backdrop, camera, .87f, .685f);
            var lanternRight = ScreenPoint(backdrop, camera, .985f, .80f);
            Check(lanternLeft.x >= 0 && lanternLeft.y >= 0 && lanternRight.x <= Width - 10 && lanternRight.y <= height,
                "The lantern housing is visible with a screen-edge inset", profile, report);

            Check(ExpeditionCombatantGrounding.TryGet(hero.sprite, out var footprint), "The silhouette has a measured footprint", profile, report);
            var rating = (RectTransform)body.Find("ExpeditionOpenRating");
            var controlsRight = ScreenPoint(rating, camera, 1, .5f).x;
            var wallLeft = ScreenPoint(backdrop, camera, .92f, .35f).x;
            var heroLeft = ScreenPoint(hero.rectTransform, camera, footprint.SolidBounds.xMin, footprint.Contact.y).x;
            var heroRight = ScreenPoint(hero.rectTransform, camera, footprint.SolidBounds.xMax, footprint.Contact.y).x;
            Check(heroLeft >= controlsRight + Width * .025f && heroRight <= wallLeft - Width * .015f && heroRight < Width * .93f,
                "The silhouette fits between the left controls and the right wall", profile, report);
            var foot = ScreenPoint(hero.rectTransform, camera, footprint.Contact.x, footprint.Contact.y).y;
            var floor = ScreenPoint(backdrop, camera, .76f, .35f).y;
            Check(Mathf.Abs(foot - floor) <= 1f, "The feet still align with the painted floor", profile, report);
        }

        private static Vector3 ScreenPoint(RectTransform view, Camera camera, float x, float y)
        {
            var size = view.rect;
            return camera.WorldToScreenPoint(view.TransformPoint(new Vector2(Mathf.Lerp(size.xMin, size.xMax, x), Mathf.Lerp(size.yMin, size.yMax, y))));
        }

        private static RectInt Region(RectTransform view, Camera camera, Rect uv, int height)
        {
            var low = ScreenPoint(view, camera, uv.xMin, uv.yMin);
            var high = ScreenPoint(view, camera, uv.xMax, uv.yMax);
            var left = Mathf.Clamp(Mathf.CeilToInt(low.x), 0, Width);
            var right = Mathf.Clamp(Mathf.FloorToInt(high.x), left, Width);
            var bottom = Mathf.Clamp(Mathf.CeilToInt(low.y), 0, height);
            var top = Mathf.Clamp(Mathf.FloorToInt(high.y), bottom, height);
            return new RectInt(left, bottom, right - left, top - bottom);
        }

        private static int Changed(Color32[] earlier, Color32[] later, RectInt region)
        {
            var count = 0;
            for (var y = region.yMin; y < region.yMax; y++)
            for (var x = region.xMin; x < region.xMax; x++)
            {
                var before = earlier[y * Width + x];
                var after = later[y * Width + x];
                if (Mathf.Abs(before.r - after.r) + Mathf.Abs(before.g - after.g) + Mathf.Abs(before.b - after.b) > 15) count++;
            }
            return count;
        }

        private static void SelectAppearance(bool female, string theme)
        {
            SetStatic(typeof(AccountGender), "_scope", null);
            SetStatic(typeof(AccountGender), "_loaded", true);
            SetStatic(typeof(AccountGender), "_female", female);
            SetStatic(typeof(AccountGender), "_canChoose", false);
            SetStatic(typeof(AccountGender), "_unsupported", false);
            SetStatic(typeof(CharacterAppearanceService), "_scope", null);
            SetStatic(typeof(CharacterAppearanceService), "_loaded", true);
            SetStatic(typeof(CharacterAppearanceService), "_saving", false);
            SetStatic(typeof(CharacterAppearanceService), "_state", new CharacterAppearanceService.State
            {
                ok = true,
                gender = female ? "female" : "male",
                selected_theme = theme
            });
        }

        private static void Check(bool condition, string message, string profile, Report report)
        {
            var description = $"{profile}: {message}";
            if (!condition) throw new InvalidOperationException(description);
            report.checks.Add(description);
        }

        private static void RequireEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Shelter Bookmaker QA requires Edit mode.");
        }

        private static MethodInfo Method(Type owner, string name) => owner.GetMethod(name, Instance) ?? throw new MissingMethodException(owner.FullName, name);

        private static void SetInstance(object target, string field, object value) => target.GetType().GetField(field, Instance).SetValue(target, value);

        private static void SetStatic(Type owner, string field, object value) => owner.GetField(field, Static).SetValue(null, value);

        private static void Save(Dictionary<FieldInfo, object> values, Type owner, params string[] names)
        {
            foreach (var name in names)
            {
                var field = owner.GetField(name, Static);
                values.Add(field, field.GetValue(null));
            }
        }
    }
}
