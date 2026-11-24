using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>One non-interactive mesh for up to four brief sparks at actual touch positions.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class ExpeditionTouchSparks : MaskableGraphic
    {
        private const float Lifetime = .32f;
        private static ExpeditionTouchSparks _overlay;
        private struct Strike { public Vector2 Point; public float Start; public bool Used; }
        private readonly Strike[] _strikes = new Strike[4];
        private int _next;
        private float _time;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOverlay() => _overlay = null;

        public static void Play(Vector2 screenPoint)
        {
            if (!Application.isPlaying || ExpeditionMotionPreferences.Reduced) return;
            if (_overlay == null)
            {
                var root = new GameObject("ExpeditionTouchFeedback", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                DontDestroyOnLoad(root);
                var canvas = root.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32600;
                var scale = root.GetComponent<CanvasScaler>();
                scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scale.referenceResolution = new Vector2(1080, 1920);
                scale.matchWidthOrHeight = .5f;
                _overlay = ExpeditionUi.Rect(root.transform, "OreSparks", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionTouchSparks>();
                _overlay.raycastTarget = false;
            }
            _overlay.gameObject.SetActive(true);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_overlay.rectTransform, screenPoint, null, out var local))
                _overlay.StrikeAt(local, Time.unscaledTime);
        }

        private void StrikeAt(Vector2 point, float time)
        {
            _strikes[_next] = new Strike { Point = point, Start = time, Used = true };
            _next = (_next + 1) % _strikes.Length;
            _time = time;
            SetVerticesDirty();
        }

        private void Update()
        {
            _time = Time.unscaledTime;
            for (var i = 0; i < _strikes.Length; i++)
                if (!ExpeditionMotionPreferences.Reduced && _strikes[i].Used && _time - _strikes[i].Start < Lifetime)
                { SetVerticesDirty(); return; }
            gameObject.SetActive(false);
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            for (var index = 0; index < _strikes.Length; index++)
            {
                var strike = _strikes[index];
                var age = (_time - strike.Start) / Lifetime;
                if (!strike.Used || age < 0 || age >= 1) continue;
                var fade = 1 - age;
                var travel = 1 - fade * fade;
                var gold = new Color(1f, .73f, .27f, fade);
                ExpeditionLightMesh.Glow(mesh, strike.Point, Vector2.one * (14 + 22 * travel), ExpeditionLightMesh.Tint(gold, fade * fade * .60f));
                ExpeditionLightMesh.Glint(mesh, strike.Point, new Vector2(28, 17) * fade, new Color(1, .94f, .73f, fade * fade));
                for (var i = 0; i < 7; i++)
                {
                    var angle = .39f + index * .43f + i * .8976f;
                    var axis = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    var normal = new Vector2(-axis.y, axis.x) * ((2.1f + i % 2) * fade);
                    var center = strike.Point + axis * (8 + travel * (41 + i % 3 * 11)) + Vector2.down * (age * age * 13);
                    var length = axis * (4 + 8 * fade);
                    ExpeditionLightMesh.Quad(mesh, center - length, center + normal, center + length, center - normal,
                        ExpeditionLightMesh.Tint(gold, fade * .24f), new Color(1, .88f, .61f, fade));
                }
            }
        }
    }
}
