using Project.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    /// <summary>A forged rim threaded with moving light. It leaves the item art and hit area intact.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class EquipmentTierFrame : MaskableGraphic
    {
        private static readonly Color SteelShadow = new Color32(19, 22, 23, 235);
        private static readonly Color HeroSteelShadow = new Color32(9, 14, 17, 246);
        private static readonly Color BurnishedSteel = new Color32(132, 124, 107, 255);
        private static readonly Color HotMetal = new Color32(255, 237, 195, 255);
        private static readonly Color FeatherOutline = new Color32(12, 17, 20, 255);
        private static readonly Color FeatherBronze = new Color32(145, 88, 47, 255);
        private static readonly Color FeatherPolish = new Color32(255, 226, 166, 255);
        private readonly Vector2[] _track = new Vector2[8];
        private readonly float[] _distance = new float[9];
        private Color _quality;
        private int _tier;
        private bool _heroSlot;
        private float _seconds;
        private float _nextFrame;

        internal static bool Supports(ItemDefinition item) =>
            item != null && item.Kind == ItemKind.Equipment && item.Slot != EquipmentSlotId.Relic &&
            item.Tier >= 2 && item.Tier <= 3;

        internal static void Present(Transform parent, ItemDefinition item, ref EquipmentTierFrame frame, bool heroSlot = false)
        {
            var visible = Supports(item) ||
                (heroSlot && item != null && item.Kind == ItemKind.Equipment && item.Tier == 1);
            if (frame == null)
            {
                if (!visible) return;
                var rect = ExpeditionUi.Rect(parent, "EquipmentTierFrame", 0, 0, 1, 1);
                frame = rect.gameObject.AddComponent<EquipmentTierFrame>();
                frame.raycastTarget = false;
            }

            frame.gameObject.SetActive(visible);
            if (!visible) return;
            var quality = EquipmentSlotView.QualitySlotColor(item.Quality);
            if (frame._tier == item.Tier && frame._quality == quality && frame._heroSlot == heroSlot) return;
            frame._tier = item.Tier;
            frame._quality = quality;
            frame._heroSlot = heroSlot;
            frame.SetVerticesDirty();
        }

        private void LateUpdate()
        {
            var now = Time.unscaledTime;
            if (_tier < 2 || now < _nextFrame || canvasRenderer.cull || canvas == null || !canvas.isActiveAndEnabled) return;
            _nextFrame = now + 1f / 24f;
            Sample(now + (GetInstanceID() & 15) * .137f);
        }

        internal void Sample(float seconds)
        {
            if (_tier < 2) return;
            _seconds = seconds;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = GetPixelAdjustedRect();
            var size = Mathf.Min(rect.width, rect.height);
            if (_tier < 1 || size < 8) return;
            var tier3 = _tier == 3;
            var scale = Mathf.Clamp(size * .01f, .35f, 1.65f);
            var edgeTint = Color.Lerp(_quality, BurnishedSteel, .36f);
            var enamel = Color.Lerp(_quality, HotMetal, .17f);
            var spark = Color.Lerp(_quality, HotMetal, .68f);

            SetTrack(rect, (tier3 ? 3.5f : 3f) * scale, size * (tier3 ? .155f : .115f));
            var shadowWidth = _heroSlot ? (tier3 ? 8f : 7f) : (tier3 ? 5.4f : 4.2f);
            DrawRail(mesh, shadowWidth * scale, _heroSlot ? HeroSteelShadow : SteelShadow);
            DrawRail(mesh, (tier3 ? 2.9f : 2f) * scale, edgeTint);
            DrawRail(mesh, .8f * scale, enamel);

            // The third tier has its own inset rail and four cast corner guards.
            if (tier3)
            {
                SetTrack(rect, 7.1f * scale, size * .125f);
                DrawRail(mesh, 1.15f * scale, Fade(enamel, .8f));
                SetTrack(rect, 3.5f * scale, size * .155f);
            }
            for (var side = 1; side < _track.Length; side += 2)
            {
                if (!tier3 && (side == 1 || side == 5)) continue;
                DrawGuard(mesh, side, scale, edgeTint, tier3 ? spark : enamel, tier3);
            }

            if (_tier == 1) return;
            var phase = Mathf.Repeat(_seconds / (tier3 ? 3.55f : 4.3f), 1);
            var traceScale = tier3 ? 1.24f * scale : scale;
            DrawTrace(mesh, phase, 1, tier3 ? .12f : .085f, traceScale, spark);
            if (tier3)
            {
                DrawTrace(mesh, .55f - phase, -1, .095f, traceScale * .86f, Color.Lerp(spark, Color.white, .27f));
                DrawForgeWing(mesh, rect, size, -1, phase + .16f);
                DrawForgeWing(mesh, rect, size, 1, phase + .61f);
            }
        }

        private void SetTrack(Rect rect, float inset, float bevel)
        {
            var left = rect.xMin + inset;
            var right = rect.xMax - inset;
            var bottom = rect.yMin + inset;
            var top = rect.yMax - inset;
            _track[0] = new Vector2(left + bevel, bottom);
            _track[1] = new Vector2(right - bevel, bottom);
            _track[2] = new Vector2(right, bottom + bevel);
            _track[3] = new Vector2(right, top - bevel);
            _track[4] = new Vector2(right - bevel, top);
            _track[5] = new Vector2(left + bevel, top);
            _track[6] = new Vector2(left, top - bevel);
            _track[7] = new Vector2(left, bottom + bevel);
            _distance[0] = 0;
            for (var i = 0; i < _track.Length; i++)
                _distance[i + 1] = _distance[i] + Vector2.Distance(_track[i], _track[(i + 1) % _track.Length]);
        }

        private void DrawRail(VertexHelper mesh, float width, Color tint)
        {
            for (var i = 0; i < _track.Length; i++)
                Segment(mesh, _track[i], _track[(i + 1) % _track.Length], width, tint, tint);
        }

        private void DrawGuard(VertexHelper mesh, int side, float scale, Color metal, Color light, bool tier3)
        {
            var tipA = _track[side];
            var tipB = _track[(side + 1) % _track.Length];
            var before = _track[side - 1];
            var after = _track[(side + 2) % _track.Length];
            var outsideA = tipA + (before - tipA).normalized * (tier3 ? 8f : 5f) * scale;
            var outsideB = tipB + (after - tipB).normalized * (tier3 ? 8f : 5f) * scale;
            var width = (tier3 ? 8f : 5.2f) * scale;
            Segment(mesh, outsideA, tipA, width, SteelShadow, SteelShadow);
            Segment(mesh, tipA, tipB, width, SteelShadow, SteelShadow);
            Segment(mesh, tipB, outsideB, width, SteelShadow, SteelShadow);
            Segment(mesh, outsideA, tipA, width * .52f, metal, light);
            Segment(mesh, tipA, tipB, width * .65f, light, metal);
            Segment(mesh, tipB, outsideB, width * .52f, metal, light);
            var center = (tipA + tipB) * .5f;
            Diamond(mesh, center, (tier3 ? 3.2f : 2.2f) * scale, SteelShadow);
            Diamond(mesh, center, (tier3 ? 1.72f : 1.15f) * scale, light);
        }

        private void DrawForgeWing(VertexHelper mesh, Rect rect, float size, int side, float phase)
        {
            var quality = _quality;
            quality.a = 1;
            var bronze = Color.Lerp(FeatherBronze, quality, .32f);
            var polish = Color.Lerp(quality, FeatherPolish, .55f);
            var bright = Color.Lerp(polish, Color.white, .55f);
            var dark = Color.Lerp(FeatherOutline, bronze, .44f);
            var outside = .5f + Mathf.Min(.032f, 3.8f / size);

            Vector2 Point(Vector2 point) => rect.center + Vector2.Scale(point, rect.size);

            void FeatherLine(Vector2 from, Vector2 to, float width, Color start, Color end)
            {
                var delta = to - from;
                var normal = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
                Quad(mesh, Point(from - normal), Point(from + normal), Point(to + normal), Point(to - normal), start, end);
            }

            void Clasp(Vector2 center, float x, float y, Color tint) =>
                Quad(mesh, Point(center + Vector2.down * y), Point(center + Vector2.left * x),
                    Point(center + Vector2.up * y), Point(center + Vector2.right * x), tint, tint);

            // Back-to-front layering keeps the ridges legible where the forged feathers overlap.
            for (var index = 3; index >= 0; index--)
            {
                var root = new Vector2(side * (.455f + index * .006f), .369f - index * .083f);
                var tip = new Vector2(side * (outside - index * .003f), .503f - index * .092f);
                var axis = tip - root;
                var outward = new Vector2(axis.y * side, -axis.x * side).normalized;
                var shoulder = root + axis * .36f;
                var spine = root + axis * .62f;
                var inner = shoulder - outward * (.029f - index * .003f);
                var outer = shoulder + outward * (.026f - index * .003f);
                var tail = root + outward * .012f - axis * .12f;

                Quad(mesh, Point(tail), Point(inner - outward * .007f), Point(tip + axis.normalized * .004f),
                    Point(outer + outward * .007f), FeatherOutline, FeatherOutline);
                Triangle(mesh, Point(root), Point(inner), Point(tip), dark, bronze, polish);
                Triangle(mesh, Point(root), Point(tip), Point(outer), bronze, polish, bright);
                FeatherLine(root + axis * .08f, spine, .008f, bronze, polish);
                FeatherLine(inner, root + outward * .013f + axis * .10f, .006f, polish, dark);
                var shine = Mathf.Pow(.5f + .5f * Mathf.Cos((phase - index * .095f) * (2 * Mathf.PI)), 9);
                FeatherLine(spine, Vector2.Lerp(spine, tip, .45f), .01f, Fade(bright, shine * .3f), Fade(bright, shine * .9f));
            }

            var clasp = new Vector2(side * .466f, .242f);
            Clasp(clasp, .022f, .025f, FeatherOutline);
            Clasp(clasp, .014f, .017f, bronze);
            Clasp(clasp + new Vector2(-side * .003f, .003f), .006f, .007f, polish);
        }

        private void DrawTrace(VertexHelper mesh, float head, float direction, float length, float scale, Color spark)
        {
            const int sections = 7;
            float tail = head - direction * length;
            for (var step = 1; step <= sections; step++)
            {
                var from = (step - 1) / (float)sections;
                var to = step / (float)sections;
                var a = Mathf.Lerp(tail, head, from);
                var b = Mathf.Lerp(tail, head, to);
                TraceSection(mesh, a, b, (2f + 4f * to) * scale, Fade(spark, .27f * from), Fade(spark, .27f * to));
                TraceSection(mesh, a, b, (1f + 1.8f * to) * scale, Fade(spark, .82f * from), Fade(spark, .82f * to));
            }
            var center = AtDistance(Mathf.Repeat(head, 1) * _distance[^1]);
            Diamond(mesh, center, 3.7f * scale, Fade(spark, .24f));
            Diamond(mesh, center, 1.8f * scale, Color.Lerp(spark, Color.white, .63f));
        }

        // Split at chamfers so the light stays on the metal through each turn.
        private void TraceSection(VertexHelper mesh, float a, float b, float width, Color start, Color end)
        {
            if (b < a)
            {
                (a, b) = (b, a);
                (start, end) = (end, start);
            }
            var circuit = _distance[^1];
            var from = Mathf.Repeat(a, 1) * circuit;
            var to = from + (b - a) * circuit;
            var point = AtDistance(from);
            var previousColor = start;
            for (var i = 1; i <= _track.Length * 2; i++)
            {
                var corner = _distance[(i - 1) % _track.Length + 1] + (i > _track.Length ? circuit : 0);
                if (corner <= from) continue;
                if (corner >= to) break;
                var next = _track[i % _track.Length];
                var tint = Color.Lerp(start, end, Mathf.InverseLerp(from, to, corner));
                Segment(mesh, point, next, width, previousColor, tint);
                point = next;
                previousColor = tint;
            }
            Segment(mesh, point, AtDistance(Mathf.Repeat(to, circuit)), width, previousColor, end);
        }

        private Vector2 AtDistance(float distance)
        {
            for (var i = 0; i < _track.Length; i++)
            {
                if (distance <= _distance[i + 1])
                    return Vector2.Lerp(_track[i], _track[(i + 1) % _track.Length],
                        Mathf.InverseLerp(_distance[i], _distance[i + 1], distance));
            }
            return _track[0];
        }

        private void Segment(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color start, Color end)
        {
            var delta = b - a;
            if (delta.sqrMagnitude < .00001f) return;
            var perpendicular = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
            Quad(mesh, a - perpendicular, a + perpendicular, b + perpendicular, b - perpendicular, start, end);
        }

        private void Diamond(VertexHelper mesh, Vector2 center, float radius, Color tint)
        {
            Quad(mesh, center + Vector2.down * radius, center + Vector2.left * radius,
                center + Vector2.up * radius, center + Vector2.right * radius, tint, tint);
        }

        private void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color start, Color end)
        {
            var first = mesh.currentVertCount;
            mesh.AddVert(a, start * color, Vector2.zero);
            mesh.AddVert(b, start * color, Vector2.zero);
            mesh.AddVert(c, end * color, Vector2.zero);
            mesh.AddVert(d, end * color, Vector2.zero);
            mesh.AddTriangle(first, first + 1, first + 2);
            mesh.AddTriangle(first, first + 2, first + 3);
        }

        private void Triangle(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Color first, Color second, Color third)
        {
            var index = mesh.currentVertCount;
            mesh.AddVert(a, first * color, Vector2.zero);
            mesh.AddVert(b, second * color, Vector2.zero);
            mesh.AddVert(c, third * color, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
        }

        private static Color Fade(Color tint, float alpha) => new Color(tint.r, tint.g, tint.b, alpha);
    }
}
