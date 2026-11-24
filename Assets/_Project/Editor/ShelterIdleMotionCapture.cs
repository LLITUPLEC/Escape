using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Project.Achievements;
using Project.Character;
using Project.Character.UI;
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
    public static class ShelterIdleMotionCapture
    {
        private const string Output = ".cache/qa/shelter-idle-motion";
        private const string AtmosphereOutput = ".cache/qa/presentation-motion-20261120";
        private const int Width = 1080, Height = 1920, Fps = 12, CaptureLayer = 31;
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        [Serializable]
        private sealed class Manifest
        {
            public int width = Width, height = Height, fps = Fps;
            public bool passed;
            public string error;
            public List<Clip> clips = new();
        }

        [Serializable]
        private sealed class Clip
        {
            public string theme, name, sprite, directory, still = "still.png", framePattern = "{index:0000}.png";
            public float duration, playbackDuration, vfxSampleTime;
            public int frameCount, vfxChangedPixels, bodyMotionChangedPixels, headChangedPixelsMax;
            public PixelRect heroRect, frameRect;
            public Cue[] cues;
        }

        [Serializable]
        private sealed class Rig
        {
            public float duration;
            public Cue[] effects;
        }

        [Serializable]
        private sealed class Cue
        {
            public string kind;
            public float start, peak, end;
            public bool behind;
        }

        [Serializable]
        private struct PixelRect
        {
            public int x, y, width, height;

            public PixelRect(RectInt rect)
            {
                x = rect.x; y = Height - rect.yMax;
                width = rect.width; height = rect.height;
            }
        }

        public static void RunBatch()
        {
            RequireEditMode();
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            Run();
        }

        [MenuItem("Tools/Expedition/Capture Shelter Idle Motions")]
        public static void Run() => RunCapture(false);

        public static void RunAtmosphereBatch()
        {
            RequireEditMode();
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            RunCapture(true);
        }

        private static void RunCapture(bool atmosphere)
        {
            RequireEditMode();
            var output = atmosphere ? AtmosphereOutput : Output;
            Directory.CreateDirectory(output);
            var manifest = new Manifest();
            var saved = new Dictionary<FieldInfo, object>();
            Save(saved, typeof(NakamaBootstrap), "<Instance>k__BackingField");
            Save(saved, typeof(ExpeditionResourceHeader), "_hydratedAccountScope");
            Save(saved, typeof(AccountGender), "_scope", "_loaded", "_female", "_canChoose", "_unsupported");
            Save(saved, typeof(CharacterAppearance), "_scope", "_loaded", "_female", "_genderLoaded", "_current", "Changed");
            Save(saved, typeof(CharacterAppearanceService), "_scope", "_loaded", "_saving", "_state");
            Save(saved, typeof(MailService), "_scope", "_state", "_busy", "_nextRefresh");
            Save(saved, typeof(DailyRewardsService), "_scope", "_state", "_busy", "_receivedAt");
            Save(saved, typeof(PlayerGuidanceService), "_scope", "_current", "_fetching", "_nextRefresh");
            Save(saved, typeof(AchievementProgressStorage), "_stats", "_claimedStepTokens", "_loadedScope", "_confirmedClaimRevision");
            try
            {
                SetStatic(typeof(NakamaBootstrap), "<Instance>k__BackingField", null);
                SetStatic(typeof(CharacterAppearance), "Changed", null);
                SelectAppearance(null, "default");
                CaptureRoster(manifest, atmosphere);
                if (!atmosphere) Require(manifest.clips.Count == CharacterAppearance.Themes.Count + 1, "The full male roster did not render.");
                manifest.passed = true;
                Debug.Log($"PASS Shelter motion capture at {Width}x{Height} in {output}.");
            }
            catch (Exception error)
            {
                manifest.error = error.ToString();
                throw;
            }
            finally
            {
                foreach (var entry in saved) entry.Key.SetValue(null, entry.Value);
                File.WriteAllText(Path.Combine(output, "manifest.json"), JsonUtility.ToJson(manifest, true));
            }
        }

        private static void CaptureRoster(Manifest manifest, bool atmosphere)
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            scene.name = "MainMenu";
            SceneManager.SetActiveScene(scene);
            var previousTarget = RenderTexture.active;
            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            NakamaConnectionConfig config = null;
            try
            {
                var camera = new GameObject("ShelterIdleMotionCamera").AddComponent<Camera>();
                camera.orthographic = true;
                camera.orthographicSize = Height * .5f;
                camera.transform.position = new Vector3(0, 0, -10);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = ExpeditionTheme.Panel;
                camera.cullingMask = 1 << CaptureLayer;
                camera.targetTexture = target;
                target.Create();

                var root = new GameObject("ShelterIdleMotionCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                var canvas = root.GetComponent<Canvas>();
                canvas.sortingOrder = 70;
                var content = ExpeditionUi.Rect(root.transform, "ExpeditionSafeArea", 0, 0, 1, 1);
                var body = ExpeditionUi.Rect(content, "ExpeditionScenePageHost", 0, 0, 1, 1);
                var modalHost = ExpeditionUi.Rect(root.transform, "ExpeditionModalHost", 0, 0, 1, 1);
                var owner = new GameObject("DisabledShelterMotionOwner");
                owner.SetActive(false);
                var menu = owner.AddComponent<MainMenuController>();
                menu.enabled = false;
                var presenter = owner.AddComponent<ExpeditionPresentation>();
                Set(presenter, "_scene", scene);
                Set(presenter, "_canvas", canvas);
                Set(presenter, "_content", content);
                Set(presenter, "_sceneBody", body);
                Set(presenter, "_modalHost", modalHost);

                var header = content.gameObject.AddComponent<ExpeditionResourceHeader>();
                header.enabled = false;
                header.Build(content, modalHost, menu, true);
                var bootstrap = owner.AddComponent<NakamaBootstrap>();
                config = ScriptableObject.CreateInstance<NakamaConnectionConfig>();
                config.host = "offline.invalid";
                bootstrap.Config = config;
                var session = FormatterServices.GetUninitializedObject(typeof(global::Nakama.Session));
                Set(session, "<UserId>k__BackingField", "11111111-2222-3333-4444-555555555556");
                Set(bootstrap, "<Session>k__BackingField", session);
                SetStatic(typeof(NakamaBootstrap), "<Instance>k__BackingField", bootstrap);
                var scope = LocalAccountCacheScope.Current;
                SelectAppearance(scope, "default");
                typeof(ExpeditionShelterConceptCQa).GetMethod("SeedServices", Static).Invoke(null, new object[] { scope });
                typeof(ExpeditionShelterConceptCQa).GetMethod("SeedAchievements", Static).Invoke(null, new object[] { scope });
                Method(typeof(ExpeditionResourceHeader), "SyncAccountScope").Invoke(header, null);
                var snapshot = JsonUtility.FromJson<ShelterSnapshot>("{\"ok\":true,\"level\":8,\"xp\":25000,\"username\":\"ProKrust\",\"resources\":{\"ok\":true,\"ore\":12450,\"gold\":2380,\"matter\":160,\"energy\":8,\"energy_max\":20000}}");
                if (atmosphere) snapshot.username = "Искатель";
                var version = typeof(ExpeditionResourceHeader).GetField("_profileVersion", Instance).GetValue(header);
                var applied = Method(typeof(ExpeditionResourceHeader), "TryApplyHydration").Invoke(header,
                    new[] { (object)snapshot, scope, version, CancellationToken.None });
                Require((bool)applied && header.HydratedCurrentAccount && bootstrap.Client == null, "Could not hydrate the offline Shelter header.");

                Method(typeof(ExpeditionPresentation), "BuildShelter").Invoke(presenter, null);
                Method(typeof(ExpeditionPresentation), "RefreshStarterShortcut").Invoke(presenter, null);
                foreach (var sceneRoot in scene.GetRootGameObjects())
                foreach (var renderedCanvas in sceneRoot.GetComponentsInChildren<Canvas>(true))
                {
                    renderedCanvas.renderMode = RenderMode.ScreenSpaceCamera;
                    renderedCanvas.worldCamera = camera;
                    renderedCanvas.planeDistance = 1;
                    renderedCanvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                    if (!renderedCanvas.TryGetComponent<CanvasScaler>(out var scaler)) continue;
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution = new Vector2(Width, Height);
                    scaler.matchWidthOrHeight = .5f;
                }
                content.Find("ExpeditionResourceHeader").SetAsLastSibling();
                var hero = body.Find("ShelterHero").GetComponent<Image>();
                var bindings = content.GetComponentsInChildren<CharacterAppearanceImage>(true);
                var avatar = ExpeditionUi.Find(content, "Portrait").GetComponent<Image>();
                var world = typeof(ExpeditionPresentation).GetField("_world", Instance).GetValue(presenter);
                var layout = world.GetType().GetMethod("LateUpdate", Instance);
                var layoutHeader = Method(typeof(ExpeditionResourceHeader), "LayoutShelterHeader");
                var refresh = Method(typeof(CharacterAppearanceImage), "Refresh");
                var assembly = typeof(ExpeditionPresentation).Assembly;
                var outfitType = assembly.GetType("Project.UI.ShelterOutfitIdle", true);
                var bookmakerType = assembly.GetType("Project.UI.ShelterBookmakerIdle", true);
                var outfit = hero.GetComponent(outfitType);
                var bookmaker = hero.GetComponent(bookmakerType);
                Require(outfit != null && bookmaker != null, "Production Shelter did not attach both idle renderers.");

                void Render()
                {
                    foreach (var sceneRoot in scene.GetRootGameObjects())
                    foreach (var node in sceneRoot.GetComponentsInChildren<Transform>(true))
                        if (node.gameObject.layer != CaptureLayer) node.gameObject.layer = CaptureLayer;
                    Canvas.ForceUpdateCanvases();
                    if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                    else RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                    RenderTexture.active = target;
                }

                void Capture(string theme, string title)
                {
                    Method(outfitType, "RestoreStill").Invoke(outfit, null);
                    Method(bookmakerType, "RestoreStill").Invoke(bookmaker, null);
                    SelectAppearance(scope, theme);
                    foreach (var binding in bindings) refresh.Invoke(binding, null);
                    var expected = theme == "default" ? "hero" : theme + "-male-body";
                    Require(hero.sprite != null && hero.sprite.name == expected && hero.enabled && hero.color.a > .99f,
                        $"The Shelter figure did not bind {expected}.");
                    var expectedAvatar = CharacterAppearance.Avatar(ExpeditionTheme.Icon("hero"));
                    Require(expectedAvatar != null && avatar.enabled && avatar.sprite == expectedAvatar, $"The header avatar did not bind {theme}.");
                    Render();
                    layout.Invoke(world, null);
                    layoutHeader.Invoke(header, null);
                    Render();

                    var component = theme == "bookmaker" ? bookmaker : outfit;
                    var pose = Method(component.GetType(), "RenderGesture");
                    var stop = Method(component.GetType(), "RestoreStill");
                    if (atmosphere)
                    {
                        CaptureAtmosphere(scene, root.transform, body, component, pose, Render);
                        stop.Invoke(component, null);
                        return;
                    }
                    var rig = theme == "bookmaker" ? BookmakerRig(bookmakerType) : ReadRig(expected);
                    var bounds = ScreenRect(hero.rectTransform, camera, new Rect(0, 0, 1, 1));
                    var crop = Grow(bounds, 96);
                    var clip = new Clip
                    {
                        theme = theme, name = title, sprite = expected, directory = expected, duration = rig.duration,
                        frameCount = Mathf.CeilToInt(rig.duration * Fps) + 1,
                        heroRect = new PixelRect(bounds), frameRect = new PixelRect(crop), cues = rig.effects
                    };
                    clip.playbackDuration = clip.frameCount / (float)Fps;
                    var folder = Path.Combine(Output, clip.directory);
                    Directory.CreateDirectory(folder);
                    CaptureClip(clip, theme, component, pose, stop, hero, camera, folder, crop, Render);
                    manifest.clips.Add(clip);
                    File.WriteAllText(Path.Combine(Output, "manifest.json"), JsonUtility.ToJson(manifest, true));
                    Debug.Log($"Captured Shelter {theme}: {clip.frameCount} frames; {clip.vfxChangedPixels} visible VFX pixels.");
                }

                if (atmosphere) { Capture("phoenix", "Феникс"); return; }
                Capture("default", "Базовый образ");
                foreach (var theme in CharacterAppearance.Themes) Capture(theme.Id, theme.Name);
            }
            finally
            {
                RenderTexture.active = previousTarget;
                EditorSceneManager.CloseScene(scene, true);
                if (previousScene.IsValid() && previousScene.isLoaded) SceneManager.SetActiveScene(previousScene);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
                if (config != null) UnityEngine.Object.DestroyImmediate(config);
            }
        }

        private static void CaptureAtmosphere(Scene scene, Transform canvas, RectTransform body,
            Component outfit, MethodInfo pose, Action render)
        {
            var world = Array.Find(scene.GetRootGameObjects(), root => root.GetComponent<ExpeditionSceneWorld>() != null);
            var light = world.GetComponentInChildren<ExpeditionAmbientWorld>();
            var sheens = body.GetComponentsInChildren<ExpeditionButtonSheen>();
            Require(light != null && !light.raycastTarget && sheens.Length == 3, "Expected lamp, cinders, and three reflective buttons.");
            var impact = ExpeditionUi.Rect(canvas, "CapturedButtonStrike", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionTouchSparks>();
            impact.raycastTarget = false;
            render();
            var mine = ExpeditionUi.Find(body, "ExpeditionOpenMine") as RectTransform;
            var point = (Vector2)impact.rectTransform.InverseTransformPoint(mine.TransformPoint(mine.rect.center));
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            var frame = new RectInt(0, 0, Width, Height);
            try
            {
                Method(typeof(ExpeditionAmbientWorld), "Sample").Invoke(light, new object[] { .88f });
                foreach (var sheen in sheens)
                {
                    Require(!sheen.raycastTarget, "A decorative reflection intercepted input.");
                    Method(typeof(ExpeditionButtonSheen), "Sample").Invoke(sheen, new object[] { .88f });
                }
                var pixels = new Func<Color32[]>(() => { render(); Sample(tex, frame); return tex.GetPixels32(); });
                var normal = pixels();
                light.enabled = false; var lampDelta = Changed(normal, pixels()); light.enabled = true;
                foreach (var sheen in sheens) sheen.enabled = false;
                var metalDelta = Changed(normal, pixels());
                foreach (var sheen in sheens) sheen.enabled = true;
                Method(typeof(ExpeditionTouchSparks), "StrikeAt").Invoke(impact, new object[] { point, 0f });
                Set(impact, "_time", .08f); impact.SetVerticesDirty();
                var sparkDelta = Changed(normal, pixels());
                Require(lampDelta > 100 && metalDelta > 50 && sparkDelta > 50,
                    $"Expected rendered lamp, reflection and touch effects, got {lampDelta}, {metalDelta}, {sparkDelta} pixels.");
                const float touchAt = 1.4f;
                Method(typeof(ExpeditionTouchSparks), "StrikeAt").Invoke(impact, new object[] { point, touchAt });
                for (var i = 0; i < 24; i++)
                {
                    var t = .25f + i / 12f;
                    pose.Invoke(outfit, new object[] { t });
                    Method(typeof(ExpeditionAmbientWorld), "Sample").Invoke(light, new object[] { t });
                    foreach (var sheen in sheens) Method(typeof(ExpeditionButtonSheen), "Sample").Invoke(sheen, new object[] { t });
                    Set(impact, "_time", t); impact.SetVerticesDirty();
                    render(); Sample(tex, frame);
                    File.WriteAllBytes(Path.Combine(AtmosphereOutput, $"shelter-{i:00}.jpg"), tex.EncodeToJPG(86));
                    if (i == 9) File.WriteAllBytes(Path.Combine(AtmosphereOutput, "hub.png"), tex.EncodeToPNG());
                }
                Debug.Log($"PASS Shelter lamp {lampDelta}, rim {metalDelta}, contact {sparkDelta} changed pixels; 24 actual UI frames and hub.png.");
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        private static void Sample(Texture2D image, RectInt region)
        {
            image.ReadPixels(new Rect(region.x, region.y, region.width, region.height), 0, 0);
            image.Apply(false);
        }

        private static void CaptureClip(Clip clip, string theme, Component component, MethodInfo pose, MethodInfo stop,
            Image hero, Camera camera, string folder, RectInt crop, Action render)
        {
            var full = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            var tile = new Texture2D(crop.width, crop.height, TextureFormat.RGB24, false);
            var behind = theme == "bookmaker" ? "BookmakerIdleLayers/FanGlow" : "OutfitIdleLayers/BehindEffects";
            var front = theme == "bookmaker" ? "BookmakerIdleLayers/FanSparks" : "OutfitIdleLayers/FrontEffects";
            var head = theme == "phoenix" ? ScreenRect(hero.rectTransform, camera, new Rect(588f / 1024, 1 - 489f / 1536,
                (730f - 588) / 1024, (489f - 340) / 1536)) : new RectInt();
            var headTexture = theme == "phoenix" ? new Texture2D(head.width, head.height, TextureFormat.RGB24, false) : null;
            try
            {
                bool Seek(float seconds) => (bool)pose.Invoke(component, new object[] { seconds });
                Sample(full, new RectInt(0, 0, Width, Height));
                File.WriteAllBytes(Path.Combine(folder, clip.still), full.EncodeToPNG());
                Sample(tile, crop);
                var still = tile.GetPixels32();
                Color32[] stillHead = null;
                if (headTexture != null)
                {
                    Sample(headTexture, head);
                    stillHead = headTexture.GetPixels32();
                }

                for (var frame = 0; frame < clip.frameCount; frame++)
                {
                    var time = Mathf.Min(clip.duration, frame / (float)Fps);
                    Seek(time);
                    render();
                    Sample(tile, crop);
                    File.WriteAllBytes(Path.Combine(folder, frame.ToString("0000", CultureInfo.InvariantCulture) + ".png"), tile.EncodeToPNG());
                    if (headTexture == null) continue;
                    Sample(headTexture, head);
                    var headChanged = Changed(stillHead, headTexture.GetPixels32());
                    if (headChanged != 0)
                    {
                        var backLayer = hero.transform.Find(behind)?.gameObject;
                        var frontLayer = hero.transform.Find(front)?.gameObject;
                        var wasBack = backLayer != null && backLayer.activeInHierarchy;
                        var wasFront = frontLayer != null && frontLayer.activeInHierarchy;
                        // A moving reflection may light the face without moving the head geometry.
                        if (wasBack || wasFront)
                        {
                            backLayer.SetActive(false);
                            frontLayer.SetActive(false);
                            render();
                            Sample(headTexture, head);
                            headChanged = Changed(stillHead, headTexture.GetPixels32());
                            backLayer.SetActive(wasBack);
                            frontLayer.SetActive(wasFront);
                        }
                    }
                    clip.headChangedPixelsMax = Math.Max(clip.headChangedPixelsMax, headChanged);
                }
                Require(clip.headChangedPixelsMax == 0, $"Phoenix's head changed across captured poses ({clip.headChangedPixelsMax} pixels).");

                foreach (var cue in clip.cues)
                {
                    if (!Seek(cue.peak)) continue;
                    render();
                    Sample(tile, crop);
                    var withEffects = tile.GetPixels32();
                    var backLayer = hero.transform.Find(behind).gameObject;
                    var frontLayer = hero.transform.Find(front).gameObject;
                    backLayer.SetActive(false);
                    frontLayer.SetActive(false);
                    render();
                    Sample(tile, crop);
                    var withoutEffects = tile.GetPixels32();
                    var difference = Changed(withEffects, withoutEffects);
                    if (difference > clip.vfxChangedPixels)
                    {
                        clip.vfxChangedPixels = difference;
                        clip.vfxSampleTime = cue.peak;
                    }
                    clip.bodyMotionChangedPixels = Math.Max(clip.bodyMotionChangedPixels, Changed(still, withoutEffects));
                }
                Require(clip.vfxChangedPixels > 12, $"{theme} VFX did not render visibly at any declared cue peak.");
                Require(clip.bodyMotionChangedPixels > 40, $"{theme} showed no visible character motion with the effects disabled.");
            }
            finally
            {
                stop.Invoke(component, null);
                UnityEngine.Object.DestroyImmediate(full);
                UnityEngine.Object.DestroyImmediate(tile);
                if (headTexture != null) UnityEngine.Object.DestroyImmediate(headTexture);
            }
        }

        private static Rig ReadRig(string name)
        {
            var text = Resources.Load<TextAsset>($"Expedition/AppearanceIdle/{name}/rig");
            Require(text != null, $"Missing idle rig for {name}.");
            var rig = JsonUtility.FromJson<Rig>(text.text);
            Require(rig.duration > 0 && rig.effects != null && rig.effects.Length != 0, $"Missing duration or effect cues for {name}.");
            foreach (var cue in rig.effects)
            {
                cue.start *= rig.duration;
                cue.peak *= rig.duration;
                cue.end *= rig.duration;
            }
            return rig;
        }

        private static Rig BookmakerRig(Type runtime)
        {
            var duration = (float)runtime.GetField("GestureEnd", Static).GetRawConstantValue();
            var flourish = runtime.Assembly.GetType("Project.UI.ShelterBookmakerFlourish", true);
            var start = (float)flourish.GetField("Start", Static).GetRawConstantValue();
            var end = (float)flourish.GetField("End", Static).GetRawConstantValue();
            return new Rig { duration = duration, effects = new[] { new Cue { kind = "fan-flourish", start = start, peak = 2.22f, end = end } } };
        }

        private static RectInt ScreenRect(RectTransform view, Camera camera, Rect uv)
        {
            var rect = view.rect;
            Vector3 Point(float x, float y) => camera.WorldToScreenPoint(view.TransformPoint(
                new Vector2(rect.xMin + rect.width * x, rect.yMin + rect.height * y)));
            var low = Point(uv.xMin, uv.yMin);
            var high = Point(uv.xMax, uv.yMax);
            var left = Mathf.Clamp(Mathf.FloorToInt(low.x), 0, Width);
            var right = Mathf.Clamp(Mathf.CeilToInt(high.x), left, Width);
            var bottom = Mathf.Clamp(Mathf.FloorToInt(low.y), 0, Height);
            var top = Mathf.Clamp(Mathf.CeilToInt(high.y), bottom, Height);
            return new RectInt(left, bottom, right - left, top - bottom);
        }

        private static RectInt Grow(RectInt rect, int px)
        {
            var left = Mathf.Max(0, rect.xMin - px);
            var bottom = Mathf.Max(0, rect.yMin - px);
            return new RectInt(left, bottom, Mathf.Min(Width, rect.xMax + px) - left,
                Mathf.Min(Height, rect.yMax + px) - bottom);
        }

        private static int Changed(Color32[] before, Color32[] after)
        {
            var count = 0;
            for (var i = 0; i < before.Length; i++)
            {
                var a = before[i];
                var b = after[i];
                if (Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 15) count++;
            }
            return count;
        }

        private static void SelectAppearance(string scope, string theme)
        {
            SetStatic(typeof(AccountGender), "_scope", scope);
            SetStatic(typeof(AccountGender), "_loaded", true);
            SetStatic(typeof(AccountGender), "_female", false);
            SetStatic(typeof(AccountGender), "_canChoose", false);
            SetStatic(typeof(AccountGender), "_unsupported", false);
            SetStatic(typeof(CharacterAppearanceService), "_scope", scope);
            SetStatic(typeof(CharacterAppearanceService), "_loaded", true);
            SetStatic(typeof(CharacterAppearanceService), "_saving", false);
            SetStatic(typeof(CharacterAppearanceService), "_state", new CharacterAppearanceService.State { ok = true, gender = "male", selected_theme = theme });
        }

        private static void RequireEditMode() => Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Shelter motion capture requires Edit mode.");
        private static void Require(bool condition, string error) { if (!condition) throw new InvalidOperationException(error); }
        private static MethodInfo Method(Type type, string name) => type.GetMethod(name, Instance) ?? throw new MissingMethodException(type.FullName, name);
        private static void Set(object owner, string field, object value) => owner.GetType().GetField(field, Instance).SetValue(owner, value);
        private static void SetStatic(Type type, string field, object value) => type.GetField(field, Static).SetValue(null, value);

        private static void Save(Dictionary<FieldInfo, object> saved, Type type, params string[] names)
        {
            foreach (var name in names)
            {
                var field = type.GetField(name, Static);
                saved.Add(field, field.GetValue(null));
            }
        }
    }
}
