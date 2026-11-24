using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>An occasional reflection on a painted metal button. The live label stays above it.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class ExpeditionButtonSheen : MaskableGraphic
    {
        private const float Interval = 6.8f, Duration = 1.05f;
        private Button _button;
        private float _delay, _phase = -1, _next;

        internal static void Attach(Button button, float delay)
        {
            var face = ExpeditionUi.Rect(button.transform, "MetalReflection", .025f, .075f, .975f, .925f);
            face.SetAsFirstSibling();
            var sheen = face.gameObject.AddComponent<ExpeditionButtonSheen>();
            sheen.raycastTarget = false;
            sheen._button = button;
            sheen._delay = delay;
        }

        private void Update()
        {
            if (Time.unscaledTime < _next) return;
            Sample(Time.unscaledTime);
        }

        private void Sample(float time)
        {
            var age = Mathf.Repeat(time - _delay, Interval);
            var active = !ExpeditionMotionPreferences.Reduced && age <= Duration && _button != null && _button.IsInteractable();
            _next = time + (active ? 1f / 24 : Mathf.Max(.12f, Interval - age));
            var phase = active ? age / Duration : -1;
            if (phase == _phase) return;
            _phase = phase;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_phase < 0) return;
            var r = rectTransform.rect;
            var center = Mathf.Lerp(-.24f, 1.19f, _phase);
            var intensity = Mathf.Sin(_phase * Mathf.PI);
            var tint = new Color(1f, .88f, .59f, .32f * intensity);
            var clear = ExpeditionLightMesh.Tint(tint, 0);
            Vector2 Edge(float x, bool top) => new Vector2(r.xMin + r.width * Mathf.Clamp01(x + (top ? .12f : 0)), top ? r.yMax : r.yMin);
            ExpeditionLightMesh.Quad(mesh, Edge(center - .13f, false), Edge(center - .13f, true), Edge(center, true), Edge(center, false), clear, tint);
            ExpeditionLightMesh.Quad(mesh, Edge(center, false), Edge(center, true), Edge(center + .045f, true), Edge(center + .045f, false), tint, clear);
            var spot = new Vector2(r.xMin + Mathf.Clamp01(center + .1f) * r.width, r.yMax - r.height * .07f);
            ExpeditionLightMesh.Glint(mesh, spot, new Vector2(r.height * .21f, r.height * .082f), ExpeditionLightMesh.Tint(tint, intensity * .88f));
        }
    }
}
