using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    // Renders a looping sample into the preview canvas without depending on Time or Play mode.
    public sealed class KarstRoomEffects : MaskableGraphic
    {
        public const float LoopSeconds = 4f;

        private static readonly Color32 Edge = new Color32(38, 56, 24, 255);
        private static readonly Color32 Slime = new Color32(141, 183, 66, 255);
        private static readonly Color32 Sheen = new Color32(220, 235, 176, 255);
        private float _phase;

        public static KarstRoomEffects CreateSlime(RectTransform chamber)
        {
            var effect = new GameObject("SlimeRunoffAndDrips", typeof(RectTransform), typeof(CanvasRenderer), typeof(KarstRoomEffects))
                .GetComponent<KarstRoomEffects>();
            var rect = effect.rectTransform;
            rect.SetParent(chamber, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            effect.raycastTarget = false;
            return effect;
        }

        public void Sample(float seconds)
        {
            _phase = Mathf.Repeat(seconds, LoopSeconds);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var room = GetPixelAdjustedRect();
            if (room.width <= 1 || room.height <= 1) return;
            var px = Mathf.Min(room.width / 365, room.height / 294);

            WallRunoff(mesh, room, px, .092f, .09f, .68f, .36f, .028f);
            WallRunoff(mesh, room, px, .89f, .18f, .83f, 1.8f, -.024f);
            CeilingDrip(mesh, room, px, .108f, .31f, .95f, .34f, 2f, 1f);
            CeilingDrip(mesh, room, px, .36f, .37f, .935f, 1.27f, 2f, .76f);
        }

        private void WallRunoff(VertexHelper mesh, Rect room, float px, float x, float top, float bottom,
            float offset, float bend)
        {
            Vector2 Path(float t)
            {
                var drift = bend * Mathf.Sin(Mathf.Clamp01(t) * Mathf.PI * 1.2f);
                return Point(room, x + drift, Mathf.Lerp(top, bottom, t));
            }

            const int steps = 12;
            for (var i = 0; i < steps; i++)
            {
                var t = i / (float)steps;
                var taper = Mathf.Lerp(4.4f, .8f, t) * px;
                Stroke(mesh, Path(t), Path((i + 1f) / steps), taper, Alpha(Edge, .34f));
                Stroke(mesh, Path(t), Path((i + 1f) / steps), taper * .5f, Alpha(Slime, .19f * (1 - t)));
            }

            var slide = Mathf.Repeat((_phase + offset) / LoopSeconds, 1);
            var head = Mathf.SmoothStep(0, 1, slide);
            var visible = FadeBetween(slide, .08f, .16f);
            for (var i = 0; i < 6; i++)
            {
                const float trailPiece = .025f;
                var tip = head - i * trailPiece;
                if (tip <= 0) break;
                var opacity = Mathf.Lerp(.74f, .13f, i / 6f) * visible;
                Stroke(mesh, Path(Mathf.Max(0, tip - trailPiece)), Path(tip), px * (3.8f - .38f * i), Alpha(Slime, opacity));
            }
            Ellipse(mesh, Path(head), 3.7f * px, 6.2f * px, Alpha(Slime, .84f * visible), Alpha(Edge, .4f * visible));
            Ellipse(mesh, Path(head) + new Vector2(-.8f, 1.6f) * px, 1.25f * px, 2.7f * px,
                Alpha(Sheen, .68f * visible), Alpha(Slime, .09f * visible));
        }

        private void CeilingDrip(VertexHelper mesh, Rect room, float px, float x, float ceiling, float floor,
            float offset, float cycle, float strength)
        {
            var phase = Mathf.Repeat((_phase + offset) / cycle, 1);
            var source = Point(room, x, ceiling);
            var destination = Point(room, x + .006f, floor);
            const float detach = .31f;
            const float impact = .70f;
            var width = 5.6f * strength * px;
            var pooling = .55f + .45f * Mathf.Sin(_phase * Mathf.PI + offset);
            Ellipse(mesh, destination, 24 * px * strength, 5 * px, Alpha(Edge, .26f), Alpha(Edge, 0));
            Ellipse(mesh, destination, 18 * px * strength, 3.6f * px,
                Alpha(Slime, .27f + .08f * pooling), Alpha(Edge, 0));

            if (phase < detach)
            {
                var growth = Mathf.SmoothStep(0, 1, phase / detach);
                var bead = source + Vector2.down * ((4 + 19 * growth) * px);
                Stroke(mesh, source, bead, width * Mathf.Lerp(.7f, .22f, growth), Alpha(Slime, .61f));
                DrawBead(mesh, bead, width * Mathf.Lerp(.35f, 1, growth), 6.5f * px, .92f);
                return;
            }

            if (phase < impact)
            {
                var travel = Mathf.InverseLerp(detach, impact, phase);
                var speed = travel * travel;
                var bead = Vector2.Lerp(source + Vector2.down * (23 * px), destination, speed);
                var trailLength = Mathf.Lerp(10, 34, travel) * px;
                var tail = bead + Vector2.up * trailLength;
                Stroke(mesh, tail, bead, width * .76f, Alpha(Slime, .20f), Alpha(Slime, .62f));
                DrawBead(mesh, bead, width, (8 + 4 * travel) * px, .96f);
                return;
            }

            var ripple = Mathf.InverseLerp(impact, .94f, phase);
            if (ripple < 1)
            {
                var radius = Mathf.Lerp(4, 35, Mathf.Sin(ripple * Mathf.PI * .5f)) * px * strength;
                var opacity = (1 - ripple) * .58f;
                Ring(mesh, destination, radius, radius * .22f, px * 1.9f, Alpha(Slime, opacity));
                Ring(mesh, destination, radius * .65f, radius * .145f, px, Alpha(Sheen, opacity * .46f));
            }
        }

        private static void DrawBead(VertexHelper mesh, Vector2 point, float width, float height, float opacity)
        {
            Ellipse(mesh, point, width + 1, height + .5f, Alpha(Edge, .75f * opacity), Alpha(Edge, 0));
            Ellipse(mesh, point, width, height, Alpha(Slime, opacity), Alpha(Slime, .08f * opacity));
            Ellipse(mesh, point + new Vector2(-width * .31f, height * .18f), width * .24f, height * .43f,
                Alpha(Sheen, .94f * opacity), Alpha(Slime, .06f * opacity));
        }

        private static void Ring(VertexHelper mesh, Vector2 center, float rx, float ry, float width, Color32 color)
        {
            const int edges = 20;
            var previous = center + new Vector2(rx, 0);
            for (var i = 1; i <= edges; i++)
            {
                var angle = i * 2 * Mathf.PI / edges;
                var next = center + new Vector2(rx * Mathf.Cos(angle), ry * Mathf.Sin(angle));
                Stroke(mesh, previous, next, width, color);
                previous = next;
            }
        }

        private static void Ellipse(VertexHelper mesh, Vector2 center, float rx, float ry, Color32 inner, Color32 outer)
        {
            const int edges = 12;
            var start = mesh.currentVertCount;
            mesh.AddVert(center, inner, Vector2.zero);
            for (var i = 0; i < edges; i++)
            {
                var angle = i * 2 * Mathf.PI / edges;
                var point = center + new Vector2(rx * Mathf.Cos(angle), ry * Mathf.Sin(angle));
                mesh.AddVert(point, outer, Vector2.zero);
                mesh.AddTriangle(start, start + i + 1, start + (i + 1) % edges + 1);
            }
        }

        private static void Stroke(VertexHelper mesh, Vector2 from, Vector2 to, float width, Color32 color) =>
            Stroke(mesh, from, to, width, color, color);

        private static void Stroke(VertexHelper mesh, Vector2 from, Vector2 to, float width, Color32 head, Color32 tail)
        {
            var delta = to - from;
            var side = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
            var start = mesh.currentVertCount;
            mesh.AddVert(from - side, head, Vector2.zero);
            mesh.AddVert(from + side, head, Vector2.zero);
            mesh.AddVert(to + side, tail, Vector2.zero);
            mesh.AddVert(to - side, tail, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }

        private static Vector2 Point(Rect room, float x, float y) =>
            new Vector2(room.xMin + room.width * x, room.yMax - room.height * y);

        private static float FadeBetween(float phase, float enter, float leave) =>
            Mathf.SmoothStep(0, 1, Mathf.Min(phase / enter, (1 - phase) / leave));

        private static Color32 Alpha(Color32 color, float alpha) =>
            new Color32(color.r, color.g, color.b, (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255));
    }
}
