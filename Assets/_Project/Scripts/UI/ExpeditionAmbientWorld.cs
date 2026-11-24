using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Light and drifting cinders positioned in the coordinates of the painted environment.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class ExpeditionAmbientWorld : MaskableGraphic
    {
        private static readonly Color Flame = new Color32(255, 152, 49, 255);
        private static readonly Color Ash = new Color32(244, 202, 139, 255);
        private static readonly Color Skylight = new Color32(162, 200, 193, 255);
        private string _art;
        private float _time, _nextFrame;
        private bool _quiet;

        internal void SetArt(string art)
        {
            _art = art;
            var visible = art == ExpeditionSceneWorld.ShelterArt || art == "hub-backdrop" || art == "mine-backdrop"
                || art == "workshop-backdrop" || art == "arena-backdrop";
            gameObject.SetActive(visible);
            if (visible) Sample(Time.unscaledTime);
        }

        private void Update()
        {
            if (_quiet && ExpeditionMotionPreferences.Reduced) return;
            var now = Time.unscaledTime;
            if (now < _nextFrame) return;
            _nextFrame = now + 1f / 16f;
            Sample(now);
        }

        private void Sample(float time)
        {
            _quiet = ExpeditionMotionPreferences.Reduced;
            _time = time;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_quiet) return;
            var bounds = rectTransform.rect;
            switch (_art)
            {
                case ExpeditionSceneWorld.ShelterArt:
                    Lamp(mesh, bounds, .929f, .724f, .104f, 0);
                    Lamp(mesh, bounds, .113f, .483f, .064f, 1.8f);
                    DrawShaft(mesh, bounds);
                    Cinders(mesh, bounds, .111f, .482f, .105f, .035f, 6, 1);
                    Dust(mesh, bounds, .25f, .45f, .53f, .34f, 12);
                    break;
                case "workshop-backdrop":
                case "hub-backdrop":
                    Lamp(mesh, bounds, .245f, .719f, .17f, 2.1f);
                    Cinders(mesh, bounds, .239f, .714f, .15f, .095f, 14, 3);
                    break;
                case "mine-backdrop":
                    Lamp(mesh, bounds, .406f, .865f, .065f, .5f);
                    Lamp(mesh, bounds, .831f, .882f, .06f, 3f);
                    Dust(mesh, bounds, .14f, .26f, .66f, .45f, 14);
                    break;
                case "arena-backdrop":
                    Lamp(mesh, bounds, .161f, .518f, .08f, 0f);
                    Lamp(mesh, bounds, .876f, .517f, .08f, 1.6f);
                    Cinders(mesh, bounds, .162f, .517f, .10f, .027f, 5, 2);
                    Cinders(mesh, bounds, .874f, .517f, .09f, .030f, 6, 5);
                    break;
            }
        }

        private void Lamp(VertexHelper mesh, Rect r, float x, float y, float size, float offset)
        {
            var flicker = .68f + .19f * Mathf.Sin(_time * 2.6f + offset) + .13f * Mathf.Sin(_time * 4.8f + offset * 3);
            var center = r.min + Vector2.Scale(r.size, new Vector2(x, y));
            var radius = Vector2.one * (r.width * size * (.94f + flicker * .09f));
            ExpeditionLightMesh.Glow(mesh, center, radius, ExpeditionLightMesh.Tint(Flame, flicker * .41f));
            ExpeditionLightMesh.Glow(mesh, center, radius * .3f, new Color(1, .83f, .46f, flicker * .33f));
        }

        private void DrawShaft(VertexHelper mesh, Rect r)
        {
            var top = r.min + Vector2.Scale(r.size, new Vector2(.79f, .985f));
            var end = r.min + Vector2.Scale(r.size, new Vector2(.30f + .012f * Mathf.Sin(_time * .32f), .43f));
            var axis = (end - top).normalized;
            var side = new Vector2(-axis.y, axis.x) * r.width;
            var middle = Vector2.Lerp(top, end, .47f);
            var clear = ExpeditionLightMesh.Tint(Skylight, 0);
            var bright = ExpeditionLightMesh.Tint(Skylight, .069f + Mathf.Sin(_time * .45f) * .018f);
            var start = mesh.currentVertCount;
            mesh.AddVert(top, clear, Vector2.zero);
            mesh.AddVert(middle - side * .045f, clear, Vector2.zero);
            mesh.AddVert(end, clear, Vector2.zero);
            mesh.AddVert(middle + side * .068f, clear, Vector2.zero);
            mesh.AddVert(middle, bright, Vector2.zero);
            for (var i = 0; i < 4; i++) mesh.AddTriangle(start + i, start + (i + 1) % 4, start + 4);
        }

        private void Dust(VertexHelper mesh, Rect r, float left, float bottom, float width, float height, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var phase = Mathf.Repeat(_time * (.068f + i % 4 * .012f) + i * .618034f, 1f);
                var x = left + width * Mathf.Repeat(i * .381966f, 1) + .033f * Mathf.Sin(i + phase * 4) - phase * .045f;
                var y = bottom + height * (.65f * Mathf.Repeat(i * .75488f, 1) + .35f * phase);
                var center = r.min + Vector2.Scale(r.size, new Vector2(x, y));
                var alpha = Mathf.Sin(phase * Mathf.PI);
                var radius = r.width * (.0018f + i % 3 * .0007f);
                ExpeditionLightMesh.Glow(mesh, center, Vector2.one * radius * 1.7f, ExpeditionLightMesh.Tint(Ash, alpha * .62f));
            }
        }

        private void Cinders(VertexHelper mesh, Rect r, float x, float y, float height, float spread, int count, float seed)
        {
            for (var i = 0; i < count; i++)
            {
                var phase = Mathf.Repeat(_time * (.20f + .025f * (i % 4)) + i * .618034f + seed, 1f);
                var sway = phase * Mathf.Sin(phase * 6 + i + seed);
                var center = r.min + Vector2.Scale(r.size, new Vector2(x + sway * spread, y + phase * height));
                var size = r.width * (.0024f + i % 3 * .0006f);
                var tint = ExpeditionLightMesh.Tint(Ash, .83f * Mathf.Sin(phase * Mathf.PI));
                ExpeditionLightMesh.Quad(mesh, center - Vector2.up * size, center - Vector2.right * size * .6f,
                    center + Vector2.up * size, center + Vector2.right * size * .6f, tint, ExpeditionLightMesh.Tint(Flame, tint.a * .52f));
            }
        }
    }
}
