using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class KarstAmbientEffects : MaskableGraphic
    {
        private const float Tau = Mathf.PI * 2;
        private const float LoopSeconds = KarstRoomEffects.LoopSeconds;

        private static readonly Color32 Slate = new Color32(169, 176, 181, 255);
        private static readonly Color32 Rust = new Color32(209, 132, 68, 255);
        private static readonly Color32 Sulphur = new Color32(161, 174, 74, 255);
        private static readonly Color32 Stone = new Color32(177, 166, 146, 255);
        private static readonly Color32 Parchment = new Color32(219, 194, 150, 255);
        private static readonly Color32 Scree = new Color32(152, 158, 159, 255);
        private static readonly Color32 Soot = new Color32(98, 84, 76, 255);
        private static readonly Color32 Ember = new Color32(238, 112, 51, 255);
        private static readonly Color32 Vapour = new Color32(185, 193, 185, 255);
        private static readonly Color32 Warning = new Color32(221, 61, 30, 255);
        private static readonly Color32 Web = new Color32(168, 193, 204, 255);
        private static readonly Color32 Garnet = new Color32(240, 63, 45, 255);
        private static readonly Color32 Slime = new Color32(107, 185, 76, 255);
        private static readonly (Color32 color, Vector2 origin, Vector2 drift)[] Landscape =
        {
            (Slate, new Vector2(.73f, .23f), new Vector2(.14f, -.13f)),
            (Rust, new Vector2(.84f, .75f), new Vector2(.09f, .17f)),
            (Sulphur, new Vector2(.72f, .29f), new Vector2(.14f, -.21f)),
            (Stone, new Vector2(.34f, .78f), new Vector2(.12f, .19f)),
            (Parchment, new Vector2(.77f, .76f), new Vector2(.17f, .11f)),
            (Scree, new Vector2(.68f, .81f), new Vector2(.17f, .16f)),
            (Ember, new Vector2(.75f, .28f), new Vector2(.08f, -.21f)),
            (Vapour, new Vector2(.15f, .29f), new Vector2(.13f, -.20f)),
            (Ember, new Vector2(.79f, .67f), new Vector2(.14f, .23f)),
            (Slime, new Vector2(.71f, .74f), new Vector2(.08f, .23f)),
            (Web, new Vector2(.87f, .25f), new Vector2(.06f, -.18f)),
            (Garnet, new Vector2(.83f, .76f), new Vector2(.09f, .18f))
        };

        private int _floor;
        private float _time;
        private bool _landscape;

        public static KarstAmbientEffects Create(RectTransform chamber, int floor) =>
            Create(chamber, floor, "AmbientEffects_" + floor, false);

        public static KarstAmbientEffects CreateLandscapeSpill(RectTransform landing, int floor) =>
            Create(landing, floor, "KarstLandscapeSpill", true);

        private static KarstAmbientEffects Create(RectTransform parent, int floor, string name, bool landscape)
        {
            var effect = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(KarstAmbientEffects)).GetComponent<KarstAmbientEffects>();
            var rect = effect.rectTransform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            effect.raycastTarget = false;
            effect._floor = floor;
            effect._landscape = landscape;
            return effect;
        }

        public void Sample(float seconds)
        {
            _time = Mathf.Repeat(seconds / LoopSeconds, 1f);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            var room = GetPixelAdjustedRect();
            if (room.width <= 1f || room.height <= 1f) return;
            var paint = new ChamberMesh(vertices, room);
            if (_landscape)
            {
                PaintLandscape(paint);
                return;
            }
            switch (_floor)
            {
                case 1: SharpSlate(paint); break;
                case 2: RustedSpikes(paint); break;
                case 3: SulphurVents(paint); break;
                case 4: CrumblingRoof(paint); break;
                case 5: HangingMetal(paint); break;
                case 6: FlowingSand(paint); break;
                case 7: SootAndEmbers(paint); break;
                case 8: LeakingWinch(paint); break;
                case 9: DrillTunnel(paint); break;
                case 11: DustAndWebs(paint); break;
                case 12: PulsingVeins(paint); break;
            }
        }

        private void PaintLandscape(ChamberMesh paint)
        {
            var accent = Landscape[_floor - 1];
            for (var i = 0; i < 5; i++)
            {
                var t = Phase(1, i / 5f + _floor * .063f);
                var origin = accent.origin + new Vector2((Noise(i, _floor) - .5f) * .12f, (i % 3 - 1) * .026f);
                var point = origin + accent.drift * t;
                var strength = Bell(t);
                paint.Halo(point.x, point.y, 13 + 26 * t, 8 + 10 * t, accent.color, strength * .19f);
                if (_floor == 10 || _floor == 12)
                {
                    var trail = point - accent.drift * .13f;
                    paint.Line(trail.x, trail.y, point.x, point.y, 1.4f, accent.color, strength * .31f);
                }
                else paint.Shard(point.x, point.y, 3.2f, Tau * t, accent.color, strength * .37f);
            }
        }

        private void SharpSlate(ChamberMesh paint)
        {
            Drift(paint, Slate, 12, new Vector2(.08f, .16f), new Vector2(.76f, .54f), new Vector2(.12f, .23f), .44f);
            var t = Phase(2, .11f);
            var x = Mathf.Lerp(.14f, .39f, t);
            var y = Mathf.Lerp(.66f, .48f, t);
            var light = Bell(t) * .66f;
            paint.Halo(x, y, 10, 6, Slate, light * .56f);
            paint.Line(x - .022f, y + .018f, x + .016f, y - .013f, 2.2f, Slate, light);
        }

        private void RustedSpikes(ChamberMesh paint)
        {
            Drift(paint, Rust, 10, new Vector2(.07f, .48f), new Vector2(.86f, .83f), new Vector2(.06f, -.12f), .39f);
            var t = Phase(2, .42f);
            if (t >= .48f) return;

            var flight = t / .48f;
            for (int i = 0; i < 7; i++)
            {
                var push = (Noise(i, 2) - .36f) * .25f;
                var height = .06f + Noise(i, 4) * .13f;
                var x = .87f + push * flight;
                var y = .56f - height * flight + .21f * flight * flight;
                paint.Line(x - push * .08f, y - .026f, x, y, 1.8f, Rust, Bell(flight) * .86f);
            }
        }

        private void SulphurVents(ChamberMesh paint)
        {
            Plume(paint, Sulphur, .19f, .91f, -.05f, .48f, 1, .11f, .38f);
            Plume(paint, Sulphur, .83f, .91f, -.05f, .40f, 1, .61f, .30f);
            paint.Halo(.19f, .92f, 28, 6, Sulphur, .27f + .08f * Wave(1, 0));
        }

        private void CrumblingRoof(ChamberMesh paint)
        {
            var t = Phase(1, .28f);
            for (int i = 0; i < 8; i++)
            {
                var fall = Mathf.Clamp01((t - i * .021f) / .51f);
                var x = .84f + (Noise(i, 5) - .43f) * .13f - fall * .035f;
                var y = .23f + fall * fall * (.55f + .07f * Noise(i, 9));
                paint.Shard(x, y, Mathf.Lerp(4, 8, Noise(i, 3)), Tau * (fall + Noise(i, 2)), Stone, Bell(fall) * .76f);
            }

            var impact = Mathf.Clamp01((t - .47f) / .41f);
            var expansion = Mathf.SmoothStep(0, 1, impact);
            paint.Halo(.79f - expansion * .055f, .89f - expansion * .05f,
                Mathf.Lerp(14, 45, expansion), Mathf.Lerp(4, 19, expansion), Stone, Bell(impact) * .61f);
        }

        private void HangingMetal(ChamberMesh paint)
        {
            var sway = Mathf.Sin(Tau * (2 * _time + .15f));
            var x = .193f + sway * .026f;
            paint.Line(.19f, .15f, x, .34f, 1.5f, Parchment, .56f);
            paint.Line(x - .015f, .33f, x + .017f, .42f, 4.8f, Parchment, .48f + .22f * Mathf.Abs(sway));
            var second = Mathf.Sin(Tau * (2 * _time + .47f));
            paint.Line(.77f, .17f, .773f + second * .017f, .29f, 1.3f, Parchment, .56f);
            paint.Line(.773f + second * .017f, .27f, .790f + second * .017f, .35f, 3.6f, Parchment, .42f);
            for (int i = 0; i < 2; i++)
            {
                var wave = Phase(2, .23f + i * .25f);
                paint.Arc(.194f, .39f, .03f + .10f * wave, .04f + .13f * wave, .02f, .32f, 1.8f,
                    Parchment, Bell(wave) * .32f);
            }
            Drift(paint, Parchment, 7, new Vector2(.08f, .34f), new Vector2(.91f, .77f), new Vector2(.045f, .11f), .33f);
        }

        private void FlowingSand(ChamberMesh paint)
        {
            for (int i = 0; i < 13; i++)
            {
                var t = Phase(2, Noise(i, 1));
                var x = .08f + .78f * t;
                var y = .80f + .115f * Noise(i, 2) - .072f * Bell(t);
                paint.Halo(x, y, 16 + 24 * t, 3.7f + 5 * t, Scree, Bell(t) * .32f);
                paint.Line(x - .026f, y + .006f, x + .039f, y - .007f, 1.9f, Scree, Bell(t) * .36f);
            }
            Drift(paint, Scree, 9, new Vector2(.09f, .68f), new Vector2(.83f, .83f), new Vector2(.11f, -.05f), .34f);
        }

        private void SootAndEmbers(ChamberMesh paint)
        {
            Plume(paint, Soot, .80f, .83f, -.13f, .56f, 1, .25f, .43f);
            Plume(paint, Soot, .22f, .84f, .08f, .41f, 1, .68f, .25f);
            for (int i = 0; i < 7; i++)
            {
                var t = Phase(1 + i % 2, Noise(i, 7));
                var x = Mathf.Lerp(.68f, .91f, Noise(i, 2)) - .12f * t;
                var y = .83f - t * (.31f + .20f * Noise(i, 4));
                var light = Bell(t) * (.46f + .42f * Wave(3, Noise(i, 3)));
                paint.Halo(x, y, 5.5f, 6.5f, Ember, light * .43f);
                paint.Shard(x, y, 4.4f + Noise(i, 3) * 3.2f, -.94f, Ember, light);
            }
        }

        private void LeakingWinch(ChamberMesh paint)
        {
            Plume(paint, Vapour, .16f, .65f, .11f, .37f, 2, .25f, .48f);
            var level = Mathf.Pow(Wave(2, .09f), 2.5f);
            paint.Halo(.59f, .31f, 44, 31, Warning, .18f + level * .37f);
            paint.Halo(.59f, .31f, 14, 11, Warning, .25f + level * .48f);
            paint.Halo(.59f, .31f, 3.8f, 4.3f, Ember, .26f + level * .65f);
        }

        private void DrillTunnel(ChamberMesh paint)
        {
            var rotation = 2 * _time;
            for (int i = 0; i < 3; i++)
            {
                float angle = rotation + i / 3f;
                float t = Phase(2, i / 3f);
                paint.Arc(.69f, .49f, .14f, .23f, angle, .11f, 2.1f, Ember, .14f + Bell(t) * .57f);
                paint.Halo(.69f + .14f * Mathf.Cos(angle * Tau), .49f + .23f * Mathf.Sin(angle * Tau),
                    8, 6, Ember, Bell(t) * .48f);
            }
            Drift(paint, Rust, 9, new Vector2(.42f, .42f), new Vector2(.86f, .79f), new Vector2(-.17f, .10f), .41f);
        }

        private void DustAndWebs(ChamberMesh paint)
        {
            var motion = .017f * Mathf.Sin(Tau * (_time + .15f));
            paint.Line(.08f, .18f, .25f, .31f + motion, 1.4f, Web, .34f);
            paint.Line(.25f, .31f + motion, .52f, .12f, 1.3f, Web, .32f);
            paint.Line(.25f, .31f + motion, .28f, .51f, 1.1f, Web, .32f);
            paint.Line(.12f, .36f, .25f, .31f + motion, 1.0f, Web, .27f);
            var t = Phase(1, .28f);
            var x = Mathf.Lerp(.08f, .25f, t);
            var y = Mathf.Lerp(.18f, .31f + motion, t);
            paint.Halo(x, y, 9, 5.8f, Web, Bell(t) * .58f);
            Drift(paint, Web, 12, new Vector2(.09f, .16f), new Vector2(.79f, .67f), new Vector2(.16f, .19f), .40f);
        }

        private void PulsingVeins(ChamberMesh paint)
        {
            var beat = Mathf.Pow(Wave(2, .37f), 4);
            paint.Halo(.27f, .51f, 79, 59, Garnet, .16f + beat * .37f);
            paint.Halo(.73f, .67f, 44, 36, Garnet, .085f + beat * .28f);
            var t = Phase(2, .26f);
            PulseLine(paint, .27f, .51f, .39f, .26f, t, Garnet);
            PulseLine(paint, .27f, .51f, .12f, .34f, Phase(2, .51f), Garnet);
            PulseLine(paint, .73f, .67f, .86f, .40f, Phase(2, .72f), Garnet);
            Drift(paint, Garnet, 8, new Vector2(.11f, .50f), new Vector2(.88f, .84f), new Vector2(.02f, -.22f), .43f);
        }

        private static void PulseLine(ChamberMesh paint, float fromX, float fromY, float toX, float toY, float t, Color32 tint)
        {
            var x = Mathf.Lerp(fromX, toX, t);
            var y = Mathf.Lerp(fromY, toY, t);
            var light = Bell(t);
            paint.Line(x - .031f, y + .027f, x, y, 2.2f, tint, light * .63f);
            paint.Halo(x, y, 9, 8, tint, light * .64f);
        }

        private void Plume(ChamberMesh paint, Color32 tint, float x, float bottom, float drift, float rise,
            int cycles, float offset, float opacity)
        {
            for (int i = 0; i < 7; i++)
            {
                var t = Phase(cycles, offset + i / 7f);
                var center = x + drift * t + .032f * t * Mathf.Sin(Tau * (t + Noise(i, 3)));
                var y = bottom - rise * t;
                var light = Bell(t) * opacity * (1f - .40f * t);
                paint.Halo(center, y, 8 + 29 * t, 7 + 19 * t, tint, light);
                paint.Halo(center - .019f, y + .026f, 5 + 17 * t, 5 + 13 * t, tint, light * .55f);
            }
        }

        private void Drift(ChamberMesh paint, Color32 tint, int count, Vector2 min, Vector2 max, Vector2 motion, float opacity)
        {
            for (int i = 0; i < count; i++)
            {
                var t = Phase(1 + i % 2, Noise(i, 3));
                var x = Mathf.Lerp(min.x, max.x, Noise(i, 1)) + motion.x * t;
                var y = Mathf.Lerp(min.y, max.y, Noise(i, 2)) + motion.y * t;
                var angle = Tau * (Noise(i, 5) + t);
                paint.Shard(x, y, 2.8f + 4.8f * Noise(i, 7), angle, tint, Bell(t) * opacity);
            }
        }

        private float Phase(int cycles, float offset) => Mathf.Repeat(_time * cycles + offset, 1f);
        private float Wave(int cycles, float offset) => .5f + .5f * Mathf.Sin(Tau * (_time * cycles + offset));
        private static float Bell(float t) => Mathf.Sin(Mathf.Clamp01(t) * Mathf.PI);
        private static float Noise(int i, int salt) => Mathf.Repeat(Mathf.Sin((i + 1) * 12.9898f + salt * 78.233f) * 4375.8545f, 1f);

        private readonly struct ChamberMesh
        {
            private readonly VertexHelper _vertices;
            private readonly Rect _room;
            private readonly float _scale;

            public ChamberMesh(VertexHelper vertices, Rect room)
            {
                _vertices = vertices;
                _room = room;
                _scale = Mathf.Min(room.width / 365f, room.height / 298f);
            }

            public void Halo(float x, float y, float rx, float ry, Color32 tint, float opacity)
            {
                if (opacity <= 0) return;
                const int edges = 12;
                var center = Point(x, y);
                var start = _vertices.currentVertCount;
                _vertices.AddVert(center, Alpha(tint, opacity), Vector2.zero);
                for (int i = 0; i < edges; i++)
                {
                    var angle = Tau * i / edges;
                    var point = center + new Vector2(Mathf.Cos(angle) * rx, Mathf.Sin(angle) * ry) * _scale;
                    _vertices.AddVert(point, Alpha(tint, 0), Vector2.zero);
                    _vertices.AddTriangle(start, start + 1 + i, start + 1 + (i + 1) % edges);
                }
            }

            public void Shard(float x, float y, float length, float angle, Color32 tint, float opacity)
            {
                if (opacity <= 0) return;
                var center = Point(x, y);
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (length * .5f * _scale);
                var edge = new Vector2(-direction.y, direction.x) * .43f;
                var start = _vertices.currentVertCount;
                _vertices.AddVert(center - direction, Alpha(tint, opacity * .35f), Vector2.zero);
                _vertices.AddVert(center + edge, Alpha(tint, opacity), Vector2.zero);
                _vertices.AddVert(center + direction, Alpha(tint, opacity * .73f), Vector2.zero);
                _vertices.AddVert(center - edge, Alpha(tint, opacity), Vector2.zero);
                _vertices.AddTriangle(start, start + 1, start + 2);
                _vertices.AddTriangle(start, start + 2, start + 3);
            }

            public void Arc(float x, float y, float rx, float ry, float start, float fraction, float width,
                Color32 tint, float opacity)
            {
                if (opacity <= 0) return;
                const int edges = 9;
                var previous = ArcPoint(x, y, rx, ry, start);
                for (int i = 1; i <= edges; i++)
                {
                    var t = i / (float)edges;
                    var next = ArcPoint(x, y, rx, ry, start + fraction * t);
                    Segment(previous, next, width, tint, opacity * Bell((i - .5f) / edges));
                    previous = next;
                }
            }

            public void Line(float x0, float y0, float x1, float y1, float width, Color32 tint, float opacity) =>
                Segment(Point(x0, y0), Point(x1, y1), width, tint, opacity);

            private Vector2 Point(float x, float y) => new Vector2(_room.xMin + x * _room.width, _room.yMax - y * _room.height);

            private Vector2 ArcPoint(float x, float y, float rx, float ry, float turns) =>
                Point(x + Mathf.Cos(Tau * turns) * rx, y + Mathf.Sin(Tau * turns) * ry);

            private void Segment(Vector2 from, Vector2 to, float width, Color32 tint, float opacity)
            {
                if (opacity <= 0) return;
                var d = to - from;
                var side = new Vector2(-d.y, d.x).normalized * (width * .5f * _scale);
                var fill = Alpha(tint, opacity);
                var start = _vertices.currentVertCount;
                _vertices.AddVert(from - side, fill, Vector2.zero);
                _vertices.AddVert(from + side, fill, Vector2.zero);
                _vertices.AddVert(to + side, fill, Vector2.zero);
                _vertices.AddVert(to - side, fill, Vector2.zero);
                _vertices.AddTriangle(start, start + 1, start + 2);
                _vertices.AddTriangle(start, start + 2, start + 3);
            }

            private static Color32 Alpha(Color32 tint, float opacity) =>
                new Color32(tint.r, tint.g, tint.b, (byte)Mathf.RoundToInt(Mathf.Clamp01(opacity) * 255));
        }
    }
}
