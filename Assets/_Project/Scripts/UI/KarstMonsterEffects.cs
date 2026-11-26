using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Silhouette-local particles and light for the twelve preserved mine sprites.</summary>
    public sealed class KarstMonsterEffects : MaskableGraphic
    {
        public const float LoopSeconds = 4f;

        private static readonly Color32 Amber = new Color32(255, 173, 78, 255);
        private static readonly Color32 Ember = new Color32(226, 85, 37, 255);
        private static readonly Color32 Chalk = new Color32(207, 200, 178, 255);
        private static readonly Color32 Green = new Color32(190, 216, 86, 255);
        private static readonly Color32 Mist = new Color32(160, 190, 193, 255);
        private static readonly Color32 Cyan = new Color32(99, 220, 210, 255);
        private static readonly Color32 Ruby = new Color32(251, 68, 53, 255);
        private static readonly Color32 Glint = new Color32(255, 230, 178, 255);

        private static readonly Vector2[] LeftShard =
            { new Vector2(.33f, .62f), new Vector2(.20f, .45f), new Vector2(.075f, .26f) };
        private static readonly Vector2[] RightShard =
            { new Vector2(.74f, .67f), new Vector2(.89f, .50f), new Vector2(.94f, .30f) };
        private static readonly Vector2[] CrusherCable =
            { new Vector2(.65f, .80f), new Vector2(.57f, .72f), new Vector2(.46f, .70f), new Vector2(.43f, .56f) };
        private static readonly Vector2[] ScroungerSuction =
            { new Vector2(.30f, .48f), new Vector2(.23f, .44f), new Vector2(.13f, .35f), new Vector2(.06f, .32f) };
        private static readonly Vector2[] RustleThread =
            { new Vector2(.40f, .73f), new Vector2(.29f, .63f), new Vector2(.18f, .44f), new Vector2(.11f, .35f) };
        private static readonly Vector2[] RustleShoulder =
            { new Vector2(.42f, .77f), new Vector2(.57f, .69f), new Vector2(.68f, .58f), new Vector2(.74f, .51f) };
        private static readonly Vector2[] VeinSpine =
            { new Vector2(.21f, .77f), new Vector2(.33f, .69f), new Vector2(.43f, .60f), new Vector2(.40f, .41f), new Vector2(.56f, .29f), new Vector2(.77f, .23f) };
        private static readonly Vector2[] VeinRoot =
            { new Vector2(.54f, .38f), new Vector2(.47f, .26f), new Vector2(.42f, .21f), new Vector2(.35f, .095f) };

        private int _floor;
        private float _phase;
        private Rect _figure;
        private float _unit;

        public static KarstMonsterEffects Create(RectTransform figure, int floor)
        {
            if (floor < 1 || floor > 12) throw new System.ArgumentOutOfRangeException(nameof(floor));
            var go = new GameObject($"MonsterEffect_{floor:00}", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(KarstMonsterEffects));
            var effects = go.GetComponent<KarstMonsterEffects>();
            var rect = effects.rectTransform;
            rect.SetParent(figure, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            go.layer = figure.gameObject.layer;
            effects._floor = floor;
            effects.raycastTarget = false;
            effects.SetVerticesDirty();
            return effects;
        }

        public void Sample(float seconds)
        {
            _phase = Mathf.Repeat(seconds, LoopSeconds) / LoopSeconds;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            _figure = GetPixelAdjustedRect();
            if (_figure.width <= 1f || _figure.height <= 1f) return;
            _unit = _figure.height / 282f;

            switch (_floor)
            {
                case 1: SharpShard(mesh); break;
                case 2: RustyNail(mesh); break;
                case 3: RottenFissure(mesh); break;
                case 4: Crusher(mesh); break;
                case 5: DryRattle(mesh); break;
                case 6: DeadQuicksand(mesh); break;
                case 7: BlackSoot(mesh); break;
                case 8: DeadEnd(mesh); break;
                case 9: BlindBorer(mesh); break;
                case 10: StickyScrounger(mesh); break;
                case 11: SilentRustle(mesh); break;
                case 12: TheVein(mesh); break;
            }
        }

        private void SharpShard(VertexHelper mesh)
        {
            Trace(mesh, LeftShard, .09f, Amber, 4f);
            Trace(mesh, RightShard, .58f, Amber, 4f);
            var blink = Pulse(.78f);
            Glow(mesh, At(.365f, .851f), 8f, 6f, Amber, blink * .42f);
            Glow(mesh, At(.416f, .852f), 7f, 5f, Amber, blink * .40f);
        }

        private void RustyNail(VertexHelper mesh)
        {
            for (int i = 0; i < 7; i++)
            {
                var t = Phase(.24f + i * .143f);
                var left = i % 2 == 0;
                var x = (left ? .40f : .78f) + (left ? -.14f : .15f) * t + .035f * Mathf.Sin(i * 4.1f);
                var y = .82f - .08f * (i % 3) - .33f * t * t;
                var at = At(x, y);
                var fade = Life(t) * .82f;
                Chip(mesh, at, 4.3f, 2.3f, i + t * 7f, Alpha(Ember, fade));
                Glow(mesh, at, 2.6f, 2.2f, Amber, fade * .78f);
            }
            Glow(mesh, At(.352f, .683f), 11f, 8f, Ember, .16f + .27f * Pulse(.33f));
        }

        private void RottenFissure(VertexHelper mesh)
        {
            Vapor(mesh, .64f, .89f, .10f, Green, .57f);
            Vapor(mesh, .48f, .83f, .60f, Green, .44f);
            var breath = Pulse(.08f);
            Glow(mesh, At(.61f, .87f), 16f, 10f, Green, .08f + .37f * breath);
            Glow(mesh, At(.46f, .76f), 9f, 7f, Green, .10f + .24f * breath);
        }

        private void Crusher(VertexHelper mesh)
        {
            Trace(mesh, CrusherCable, .21f, Amber, 5f);
            for (int i = 0; i < 7; i++)
            {
                bool left = i < 4;
                var t = Phase(.12f + i * .147f);
                var p = At((left ? .16f : .84f) + (left ? -.08f : .08f) * t + .026f * Mathf.Sin(i * 4.7f),
                    .40f + .046f * (i % 3) + .16f * t - .33f * t * t);
                var opacity = Life(t);
                Chip(mesh, p, 6.4f, 4.5f, i * 1.4f + 6f * t, Alpha(Chalk, .74f * opacity));
                Glow(mesh, p, 10f + 6f * t, 5f + 4f * t, Chalk, .18f * opacity);
            }
        }

        private void DryRattle(VertexHelper mesh)
        {
            for (int i = 0; i < 3; i++)
            {
                var t = Phase(.06f + i * .21f);
                var at = At(.31f - .17f * t, .88f + .06f * t);
                var opacity = Life(t);
                Arc(mesh, at, 7f + 17f * t, 8f + 18f * t, 2.12f, 2.2f, 3.3f, Alpha(Chalk, .70f * opacity));
                Glow(mesh, at, 9f + 17f * t, 8f + 18f * t, Chalk, .11f * opacity);
            }
        }

        private void DeadQuicksand(VertexHelper mesh)
        {
            for (int i = 0; i < 11; i++)
            {
                var t = Phase(.64f + i * .091f);
                var theta = t * Mathf.PI * 1.64f + i * 1.57f;
                var at = At(.50f + (.16f + t * .32f) * Mathf.Cos(theta),
                    .10f + .18f * t + .055f * Mathf.Sin(theta));
                var tail = at - Unit(Mathf.Cos(theta), -Mathf.Sin(theta) * .33f) * _unit * (8 + 7f * t);
                Stroke(mesh, tail, at, 2.7f, Alpha(Chalk, 0f), Alpha(Chalk, .66f * Life(t)));
                Glow(mesh, at, 3.3f, 2.1f, Chalk, .56f * Life(t));
            }
        }

        private void BlackSoot(VertexHelper mesh)
        {
            var flare = .26f + .72f * Pulse(.37f);
            Glow(mesh, At(.264f, .826f), 9f, 7f, Ruby, .54f * flare);
            Glow(mesh, At(.318f, .833f), 9f, 7f, Ruby, .54f * flare);
            for (int i = 0; i < 7; i++)
            {
                var t = Phase(.027f + i * .145f);
                var at = At(.59f + .21f * Mathf.Sin(i * 5.6f) * t, .41f + .13f * Mathf.Cos(i) + t * .31f);
                Glow(mesh, at, 2.9f + 1.3f * t, 3.1f, Ember, .83f * Life(t));
            }
            Vapor(mesh, .65f, .62f, .21f, new Color32(130, 138, 145, 255), .28f);
        }

        private void DeadEnd(VertexHelper mesh)
        {
            var charge = .83f * Pulse(.25f);
            Glow(mesh, At(.422f, .578f), 29f, 20f, Ruby, .23f + charge * .75f);
            Glow(mesh, At(.421f, .573f), 10f, 7f, Glint, charge * .66f);
            Vapor(mesh, .80f, .888f, .27f, Mist, .60f);
            Vapor(mesh, .918f, .808f, .68f, Mist, .49f);
        }

        private void BlindBorer(VertexHelper mesh)
        {
            Drill(mesh, .108f, .697f, .12f, 15f);
            Drill(mesh, .295f, .513f, .49f, 19f);
        }

        private void StickyScrounger(VertexHelper mesh)
        {
            Trace(mesh, ScroungerSuction, .29f, Cyan, 4f);
            Glow(mesh, At(.681f, .887f), 13f, 16f, Cyan, .31f + .50f * Pulse(.11f));
            Glow(mesh, At(.804f, .798f), 10f, 14f, Cyan, .27f + .49f * Pulse(.61f));
            var stretch = (Mathf.Sin(_phase * Mathf.PI * 2f) + 1f) * .5f;
            var origin = At(.855f, .191f);
            var bead = At(.868f + .016f * stretch, .174f - .10f * stretch);
            Stroke(mesh, origin, bead, 3.4f, Alpha(Cyan, .22f), Alpha(Cyan, .70f));
            Glow(mesh, bead, 5.8f, 4.3f, Cyan, .64f);
        }

        private void SilentRustle(VertexHelper mesh)
        {
            Trace(mesh, RustleThread, .21f, Mist, 4f);
            Trace(mesh, RustleShoulder, .68f, Mist, 4f);
            for (int i = 0; i < 5; i++)
            {
                var t = Phase(.157f + i * .19f);
                var at = At(.40f + .12f * i + Mathf.Sin(t * 6.28f + i) * .034f, .56f - t * .44f);
                Glow(mesh, at, 2.6f, 2.1f, Mist, Life(t) * .79f);
            }
        }

        private void TheVein(VertexHelper mesh)
        {
            Trace(mesh, VeinSpine, .19f, Ruby, 6f);
            Trace(mesh, VeinRoot, .42f, Ruby, 5f);
            var beat = Pulse(.14f);
            Glow(mesh, At(.192f, .772f), 23f, 18f, Ruby, .16f + .66f * beat);
            Glow(mesh, At(.197f, .771f), 8f, 6f, Glint, .56f * beat);
            Glow(mesh, At(.57f, .294f), 27f, 15f, Ruby, .14f + .43f * Pulse(.89f));
        }

        private void Trace(VertexHelper mesh, Vector2[] path, float delay, Color32 color, float width)
        {
            var t = Phase(delay);
            var opacity = Life(t);
            var end = PathPoint(path, t);
            var tail = PathPoint(path, Mathf.Max(0f, t - .19f));
            Stroke(mesh, tail, end, width + 3f, Alpha(color, 0f), Alpha(color, .4f * opacity));
            Stroke(mesh, tail, end, width, Alpha(color, .02f), Alpha(Glint, .86f * opacity));
            Glow(mesh, end, 12f, 8f, color, .65f * opacity);
        }

        private Vector2 PathPoint(Vector2[] path, float t)
        {
            var scaled = t * (path.Length - 1);
            var index = Mathf.Min(path.Length - 2, Mathf.FloorToInt(scaled));
            var point = Vector2.Lerp(path[index], path[index + 1], scaled - index);
            return At(point.x, point.y);
        }

        private void Vapor(VertexHelper mesh, float x, float y, float delay, Color32 color, float opacity)
        {
            for (int i = 0; i < 4; i++)
            {
                var t = Phase(delay + i * .25f);
                var drift = .055f * Mathf.Sin((t + i * .16f) * 6.28f) * t;
                var at = At(x + drift, y + .20f * t);
                Glow(mesh, at, 6f + 16f * t, 7f + 10f * t, color, opacity * Life(t));
            }
        }

        private void Drill(VertexHelper mesh, float x, float y, float delay, float radius)
        {
            var center = At(x, y);
            for (int i = 0; i < 3; i++)
            {
                var turn = (_phase * 3f + i / 3f + delay) * Mathf.PI * 2f;
                var p = center + Unit(.68f * Mathf.Cos(turn), Mathf.Sin(turn)) * (radius * _unit);
                var tail = p - Unit(-Mathf.Sin(turn), .71f * Mathf.Cos(turn)) * (12f * _unit);
                Stroke(mesh, tail, p, 3.6f, Alpha(Ember, 0f), Alpha(Amber, .87f));
                Glow(mesh, p, 6.5f, 4.6f, Amber, .76f);
            }
        }

        private void Arc(VertexHelper mesh, Vector2 center, float rx, float ry, float startAngle,
            float sweep, float width, Color32 color)
        {
            const int edges = 9;
            var previous = center + Unit(rx * Mathf.Cos(startAngle), ry * Mathf.Sin(startAngle)) * _unit;
            for (int i = 1; i <= edges; i++)
            {
                float angle = startAngle + sweep * i / edges;
                var next = center + Unit(rx * Mathf.Cos(angle), ry * Mathf.Sin(angle)) * _unit;
                Stroke(mesh, previous, next, width, color, color);
                previous = next;
            }
        }

        private void Glow(VertexHelper mesh, Vector2 center, float radiusX, float radiusY, Color32 color, float opacity)
        {
            const int sides = 10;
            int start = mesh.currentVertCount;
            mesh.AddVert(center, Alpha(color, opacity), Vector2.zero);
            for (int i = 0; i < sides; i++)
            {
                float angle = i * Mathf.PI * 2f / sides;
                var offset = Unit(Mathf.Cos(angle) * radiusX, Mathf.Sin(angle) * radiusY) * _unit;
                mesh.AddVert(center + offset, Alpha(color, 0f), Vector2.zero);
                mesh.AddTriangle(start, start + 1 + i, start + 1 + (i + 1) % sides);
            }
        }

        private void Chip(VertexHelper mesh, Vector2 center, float x, float y, float angle, Color32 color)
        {
            var direction = Unit(Mathf.Cos(angle), Mathf.Sin(angle)) * _unit;
            var tangent = Unit(-direction.y, direction.x);
            int start = mesh.currentVertCount;
            mesh.AddVert(center + direction * x, color, Vector2.zero);
            mesh.AddVert(center + tangent * y, color, Vector2.zero);
            mesh.AddVert(center - direction * (x * .58f) - tangent * (y * .72f), color, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
        }

        private void Stroke(VertexHelper mesh, Vector2 from, Vector2 to, float width, Color32 head, Color32 tail)
        {
            var heading = (to - from).normalized;
            var side = Unit(-heading.y, heading.x) * (width * .5f * _unit);
            int start = mesh.currentVertCount;
            mesh.AddVert(from - side, head, Vector2.zero);
            mesh.AddVert(from + side, head, Vector2.zero);
            mesh.AddVert(to + side, tail, Vector2.zero);
            mesh.AddVert(to - side, tail, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }

        private Vector2 At(float x, float y) => Unit(_figure.xMin + _figure.width * x, _figure.yMin + _figure.height * y);
        private static Vector2 Unit(float x, float y) => new Vector2(x, y);
        private float Phase(float delay) => Mathf.Repeat(_phase + delay, 1f);
        private float Pulse(float delay) => Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Mathf.PI * 2f * (_phase + delay))), 2.7f);
        private static float Life(float phase) => Mathf.Sin(Mathf.PI * phase);
        private static Color32 Alpha(Color32 color, float opacity) =>
            new Color32(color.r, color.g, color.b, (byte)Mathf.RoundToInt(Mathf.Clamp01(opacity) * 255f));
    }
}
