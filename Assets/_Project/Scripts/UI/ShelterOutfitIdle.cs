using System;
using System.Collections.Generic;
using Project.Character;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    internal sealed class ShelterOutfitIdle : MonoBehaviour
    {
        private const string ResourceRoot = "Expedition/AppearanceIdle/";
        private const int PatchSteps = 8;
        private static readonly Vector2 SourceSize = new Vector2(1024, 1536);

        [Serializable]
        private sealed class Rig
        {
            public float duration, interval;
            public Patch[] patches;
            public ShelterOutfitEffects.Cue[] effects;
        }

        [Serializable]
        private sealed class Patch
        {
            public string id;
            public float x, y, w, h, pivotX, pivotY, dx, dy, angle;
            public bool layered, grounded;
            public WeightKey[] keys;

            public Rect Bounds => new Rect(x, y, w, h);
            public Vector2 Pivot => pivotX == 0 && pivotY == 0 ? Bounds.center : new Vector2(pivotX, pivotY);
        }

        [Serializable]
        private sealed class WeightKey
        {
            public float t, value;
        }

        private sealed class PatchView
        {
            public Patch Patch;
            public ShelterIdleLayer Moving;
            public float Weight;
        }

        private readonly List<PatchView> _patches = new List<PatchView>();
        private readonly Vector2[] _patchVertices = new Vector2[(PatchSteps + 1) * (PatchSteps + 1)];
        private Image _body;
        private Sprite _sprite;
        private string _spriteName, _rigKey, _resourcePath;
        private Rig _rig;
        private RectTransform _layers;
        private ShelterIdleLayer _behindEffects, _frontEffects, _stillPatches;
        private float _bodyAlpha, _startsAt;
        private bool _showing, _scheduled;

        // The female starter and default hero share a sprite but have separate gestures.
        internal bool UseDefaultHeroRig { get; set; } = true;

        private float Duration => _rig.duration > 0 ? _rig.duration : 2.5f;

        private void Awake() => _body = GetComponent<Image>();

        private void LateUpdate()
        {
            if (ExpeditionMotionPreferences.Reduced)
            {
                if (_scheduled) { RestoreStill(); _scheduled = false; }
                return;
            }
            if (!ReadCurrentRig()) return;
            var now = Time.unscaledTime;
            if (!_scheduled)
            {
                _startsAt = now + 1.4f;
                _scheduled = true;
            }
            var elapsed = now - _startsAt;
            if (elapsed >= Duration)
            {
                RestoreStill();
                _startsAt = now + (_rig.interval > 0 ? _rig.interval : 8.5f);
            }
            else if (elapsed > 0)
            {
                Draw(elapsed / Duration);
            }
        }

        private void OnDisable()
        {
            _scheduled = false;
            RestoreStill();
        }

        private bool ReadCurrentRig()
        {
            if (_body == null) _body = GetComponent<Image>();
            var selected = _body != null && _body.isActiveAndEnabled ? _body.sprite : null;
            var spriteChanged = selected != _sprite;
            var name = _spriteName;
            if (spriteChanged) name = selected != null ? selected.name : null;
            var key = UseDefaultHeroRig && name == "dawnwarden-female-body" && CharacterAppearanceService.SelectedTheme == "default"
                ? "hero-female" : name;
            if (!spriteChanged && key == _rigKey) return _rig != null;

            RestoreStill();
            ReleaseLayers();
            _scheduled = false;
            _sprite = selected;
            _spriteName = name;
            _rigKey = key;
            _rig = null;
            if (selected == null || !IsOutfit(key)) return false;

            _resourcePath = ResourceRoot + key + "/";
            var asset = Resources.Load<TextAsset>(_resourcePath + "rig");
            if (asset == null) return false;
            try { _rig = JsonUtility.FromJson<Rig>(asset.text); }
            catch (ArgumentException error) { Debug.LogWarning($"Invalid Shelter idle rig: {key}. {error.Message}", this); }
            return _rig != null;
        }

        private static bool IsOutfit(string id) => id != "bookmaker-male-body" && id != "bookmaker-female-body";

        private bool RenderGesture(float seconds)
        {
            if (!ReadCurrentRig() || seconds <= 0 || seconds >= Duration)
            {
                RestoreStill();
                return false;
            }
            Draw(seconds / Duration);
            return true;
        }

        private void Draw(float t)
        {
            if (_layers == null) CreateLayers();
            if (!_showing)
            {
                _bodyAlpha = _body.color.a;
                SetBodyAlpha(0);
                _layers.gameObject.SetActive(true);
                _showing = true;
            }

            foreach (var entry in _patches) DrawPatch(entry, t);
            if (_stillPatches != null)
                _stillPatches.SetOpacity(1 - Smooth(Mathf.Min(t, 1 - t) / .10f));
            DrawEffects(t);
        }

        private void CreateLayers()
        {
            _layers = ExpeditionUi.Rect(transform, "OutfitIdleLayers", 0, 0, 1, 1);
            _layers.gameObject.SetActive(false);
            _behindEffects = CreateLayer("BehindEffects", null);
            var stillBody = CreateLayer("Body", _sprite);
            var staticCrops = new List<Rect>();
            if (_rig.patches != null)
            {
                foreach (var patch in _rig.patches)
                {
                    if (!UsePatch(patch)) continue;
                    var underlay = patch.layered ? LoadPiece(patch, "underlay") : null;
                    var moving = patch.layered ? LoadPiece(patch, "object") : null;
                    var front = moving != null && underlay != null ? LoadPiece(patch, "front") : null;
                    // A missing optional cut can still use the original locally deformed image.
                    if (underlay == null || moving == null) patch.layered = false;
                    if (patch.layered)
                    {
                        CreateLayer(patch.id + "Underlay", underlay).AddRectangle(patch.Bounds);
                        staticCrops.Add(patch.Bounds);
                    }
                    _patches.Add(new PatchView
                    {
                        Patch = patch,
                        Moving = CreateLayer(patch.id, patch.layered ? moving : _sprite)
                    });
                    if (front != null) CreateLayer(patch.id + "Front", front).AddRectangle(patch.Bounds);
                }
            }
            DrawStaticBody(stillBody);
            if (staticCrops.Count != 0)
            {
                _stillPatches = CreateLayer("StillPoseBlend", _sprite);
                foreach (var crop in staticCrops) _stillPatches.AddRectangle(crop, SourceUv(crop));
            }
            _frontEffects = CreateLayer("FrontEffects", null);
        }

        private bool UsePatch(Patch patch)
        {
            if (patch == null || string.IsNullOrEmpty(patch.id)) return false;
            var rect = patch.Bounds;
            if (rect.width <= 0 || rect.height <= 0 || rect.xMin < 0 || rect.yMin < 0 || rect.xMax > SourceSize.x || rect.yMax > SourceSize.y)
                return false;
            foreach (var existing in _patches)
                if (existing.Patch.Bounds.Overlaps(rect)) return false;
            return true;
        }

        private Sprite LoadPiece(Patch patch, string piece) => Resources.Load<Sprite>(_resourcePath + patch.id + "-" + piece);

        private ShelterIdleLayer CreateLayer(string name, Sprite sprite)
        {
            var layer = ExpeditionUi.Rect(_layers, name, 0, 0, 1, 1).gameObject.AddComponent<ShelterIdleLayer>();
            layer.Initialize(_body, sprite, SourceSize);
            return layer;
        }

        private void DrawStaticBody(ShelterIdleLayer body)
        {
            var boundaries = new SortedSet<float> { 0, SourceSize.y };
            var xOrder = new List<Rect>();
            foreach (var entry in _patches)
            {
                var rect = entry.Patch.Bounds;
                xOrder.Add(rect);
                boundaries.Add(rect.yMin);
                boundaries.Add(rect.yMax);
            }
            xOrder.Sort((a, b) => a.xMin.CompareTo(b.xMin));

            var top = 0f;
            foreach (var bottom in boundaries)
            {
                if (bottom <= top) continue;
                var x = 0f;
                foreach (var cut in xOrder)
                {
                    if (cut.yMin >= bottom || cut.yMax <= top) continue;
                    AddBodyRect(body, x, top, cut.xMin, bottom);
                    x = cut.xMax;
                }
                AddBodyRect(body, x, top, SourceSize.x, bottom);
                top = bottom;
            }
        }

        private static void AddBodyRect(ShelterIdleLayer layer, float left, float top, float right, float bottom)
        {
            if (right <= left) return;
            var rect = Rect.MinMaxRect(left, top, right, bottom);
            layer.AddRectangle(rect, SourceUv(rect));
        }

        private static Rect SourceUv(Rect rect) => new Rect(rect.position / SourceSize, rect.size / SourceSize);

        private void DrawPatch(PatchView entry, float t)
        {
            var patch = entry.Patch;
            var bounds = patch.Bounds;
            entry.Weight = SampleWeight(patch.keys, t);
            if (patch.layered)
            {
                entry.Moving.SetQuad(Move(patch, bounds.min, entry.Weight),
                    Move(patch, new Vector2(bounds.xMax, bounds.yMin), entry.Weight), Move(patch, bounds.max, entry.Weight),
                    Move(patch, new Vector2(bounds.xMin, bounds.yMax), entry.Weight));
                return;
            }

            entry.Moving.Clear();
            const int stride = PatchSteps + 1;
            for (var y = 0; y < stride; y++)
            for (var x = 0; x < stride; x++)
            {
                var u = x / (float)PatchSteps;
                var v = y / (float)PatchSteps;
                var point = bounds.min + Vector2.Scale(bounds.size, new Vector2(u, v));
                var weight = patch.grounded
                    ? Mathf.InverseLerp(.96f, .17f, v)
                    : Mathf.Min(Mathf.Min(u, 1 - u), Mathf.Min(v, 1 - v)) * 4;
                _patchVertices[y * stride + x] = Move(patch, point, entry.Weight * Smooth(weight));
            }
            var stepUv = bounds.size / (SourceSize * PatchSteps);
            var originUv = bounds.min / SourceSize;
            for (var y = 0; y < PatchSteps; y++)
            for (var x = 0; x < PatchSteps; x++)
            {
                var at = y * stride + x;
                var uv = new Rect(originUv + Vector2.Scale(stepUv, new Vector2(x, y)), stepUv);
                entry.Moving.AddQuad(_patchVertices[at], _patchVertices[at + 1],
                    _patchVertices[at + stride + 1], _patchVertices[at + stride], uv);
            }
        }

        private static Vector2 Move(Patch patch, Vector2 point, float weight)
        {
            if (weight == 0) return point;
            var center = patch.Pivot;
            var offset = point - center;
            var angle = weight * patch.angle * Mathf.Deg2Rad;
            var sine = Mathf.Sin(angle);
            var cosine = Mathf.Cos(angle);
            return center + new Vector2(offset.x * cosine - offset.y * sine, offset.x * sine + offset.y * cosine)
                + new Vector2(patch.dx, patch.dy) * weight;
        }

        private static float SampleWeight(WeightKey[] keys, float t)
        {
            if (keys == null || keys.Length == 0)
                return Smooth(Mathf.InverseLerp(.06f, .42f, t)) * (1 - Smooth(Mathf.InverseLerp(.62f, .96f, t)));
            var beforeTime = 0f;
            var beforeWeight = 0f;
            foreach (var key in keys)
            {
                if (key == null || key.t < beforeTime) continue;
                if (t <= key.t)
                    return Mathf.LerpUnclamped(beforeWeight, key.value, Smooth(Mathf.InverseLerp(beforeTime, key.t, t)));
                beforeTime = key.t;
                beforeWeight = key.value;
            }
            return Mathf.LerpUnclamped(beforeWeight, 0, Smooth(Mathf.InverseLerp(beforeTime, 1, t)));
        }

        private void DrawEffects(float t)
        {
            _behindEffects.Clear();
            _frontEffects.Clear();
            var behind = false;
            var front = false;
            if (_rig.effects != null)
            {
                foreach (var cue in _rig.effects)
                {
                    if (cue == null || cue.radius <= 0 || !cue.GetTime(t, out var phase, out var alpha)) continue;
                    var point = new Vector2(cue.x, cue.y);
                    if (!string.IsNullOrEmpty(cue.followPatch))
                    {
                        foreach (var entry in _patches)
                            if (entry.Patch.id == cue.followPatch) { point = Move(entry.Patch, point, entry.Weight); break; }
                    }
                    if (cue.behind)
                        behind |= ShelterOutfitEffects.Draw(_behindEffects, cue, point, phase, alpha);
                    else
                        front |= ShelterOutfitEffects.Draw(_frontEffects, cue, point, phase, alpha);
                }
            }
            if (_behindEffects.gameObject.activeSelf != behind) _behindEffects.gameObject.SetActive(behind);
            if (_frontEffects.gameObject.activeSelf != front) _frontEffects.gameObject.SetActive(front);
        }

        private void RestoreStill()
        {
            if (!_showing) return;
            _showing = false;
            if (_layers != null) _layers.gameObject.SetActive(false);
            if (_body != null) SetBodyAlpha(_bodyAlpha);
        }

        private void ReleaseLayers()
        {
            if (_layers != null)
            {
                _layers.name = "RetiredOutfitIdleLayers";
                if (Application.isPlaying) Destroy(_layers.gameObject);
                else DestroyImmediate(_layers.gameObject);
            }
            _layers = null;
            _behindEffects = _frontEffects = _stillPatches = null;
            _patches.Clear();
        }

        private void SetBodyAlpha(float alpha)
        {
            var color = _body.color;
            color.a = alpha;
            _body.color = color;
        }

        internal static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3 - 2 * t);
        }
    }
}
