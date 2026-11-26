using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    internal sealed class ExpeditionKarstRoute
    {
        internal const int FloorCount = 12;
        internal const float ShaftX = .099f;
        internal const float ShaftRight = .201f;
        internal const float CabinWidth = 145f;
        internal const float PlateClearance = 17f;
        internal const float ReferenceWidth = 1000.08f;
        internal const float MonsterHeight = 350f;
        internal const float ChamberWidth = 782f;
        internal const float ChamberCenter = .598f;
        private const float AboveLedge = 570f;

        // Opening and standing lines measured on the authored wide textures.
        private static readonly (string art, float shaft, float post, Vector3 roofs, Vector3 decks)[] Strata =
        {
            ("floor-01-03-wide", .100f, .211f, new Vector3(.124f, .387f, .671f), new Vector3(.306f, .565f, .866f)),
            ("floor-04-06-wide", .100f, .193f, new Vector3(.127f, .397f, .717f), new Vector3(.292f, .570f, .885f)),
            ("floor-07-09-wide", .101f, .199f, new Vector3(.116f, .386f, .691f), new Vector3(.290f, .570f, .885f)),
            ("floor-10-12-wide", .091f, .185f, new Vector3(.117f, .382f, .673f), new Vector3(.285f, .571f, .859f))
        };

        // Visible alpha bounds from the original artwork, in source-pixel coordinates.
        private const float PortraitSourceSize = 1254f;
        private static readonly RectInt[] PortraitBounds =
        {
            new RectInt(66, 16, 1133, 1229), new RectInt(89, 19, 1082, 1217),
            new RectInt(62, 35, 1134, 1212), new RectInt(12, 46, 1228, 1167),
            new RectInt(183, 5, 904, 1249), new RectInt(70, 30, 1164, 1200),
            new RectInt(189, 18, 897, 1220), new RectInt(32, 31, 1202, 1194),
            new RectInt(55, 78, 1185, 1107), new RectInt(61, 12, 1141, 1231),
            new RectInt(38, 82, 1176, 1029), new RectInt(13, 22, 1231, 1227)
        };

        private readonly MineKarstStrip[] _strips = new MineKarstStrip[Strata.Length];
        private readonly float[] _ledges = new float[FloorCount];
        private readonly float[] _chamberHeights = new float[FloorCount];
        private float _height;
        internal float Unit { get; private set; }
        internal float Height { get; private set; }
        internal float FloorPitch => (Ledge(FloorCount) - Ledge(1)) / (FloorCount - 1);

        internal ExpeditionKarstRoute(RectTransform content)
        {
            var art = ExpeditionUi.Rect(content, "ContinuousKarst", 0, 0, 1, 1);
            for (var i = 0; i < _strips.Length; i++)
            {
                var rect = ExpeditionUi.Rect(art, "RockStratum_" + (i + 1), 0, 0, 1, 1);
                var strip = rect.gameObject.AddComponent<MineKarstStrip>();
                var stratum = Strata[i];
                strip.texture = Resources.Load<Texture2D>("Expedition/Karst/" + stratum.art);
                strip.raycastTarget = false;
                strip.Configure(stratum.shaft, stratum.post, stratum.roofs, stratum.decks);
                _strips[i] = strip;
            }
        }

        internal void Reflow(float width, float viewportHeight)
        {
            Unit = width / ReferenceWidth;
            var top = 0f;
            var previousHeight = 0f;
            for (var i = 0; i < _strips.Length; i++)
            {
                var strip = _strips[i];
                var texture = strip.texture;
                var sourceHeight = texture == null ? width * (1672f / 941f) : width * texture.height / texture.width;
                var height = sourceHeight * strip.ExpandedDepth(1);
                var overlap = i == 0 ? 0 : 112 * Unit;
                if (i > 0) top += previousHeight - overlap;
                strip.topFade = overlap;
                Place(strip.rectTransform, .5f, top, width, height, 1);
                strip.SetVerticesDirty();
                var stratum = Strata[i];
                for (var j = 0; j < 3; j++)
                {
                    var deck = strip.ExpandedDepth(stratum.decks[j]);
                    var roof = strip.ExpandedDepth(stratum.roofs[j]);
                    _ledges[i * 3 + j] = top + deck * sourceHeight;
                    _chamberHeights[i * 3 + j] = (deck - roof) * sourceHeight;
                }
                previousHeight = height;
            }
            _height = top + previousHeight;
            Height = Mathf.Max(_height, viewportHeight);
        }

        internal float Ledge(int floor) => _ledges[floor - 1];
        internal float Top(int floor) => Mathf.Max(0, Ledge(floor) - AboveLedge * Unit);
        internal float Bottom(int floor) => floor < FloorCount ? Top(floor + 1) : _height;
        internal float ChamberHeight(int floor) => _chamberHeights[floor - 1];

        internal static float MonsterX(int floor) => floor switch
        {
            2 or 8 or 12 => .552f,
            9 => .608f,
            _ => .585f
        };

        internal static Sprite CreateChamberSprite(Sprite source, int floor)
        {
            if (source == null || source.name != "mine-" + floor) return source;
            var alpha = PortraitBounds[floor - 1];
            var full = source.rect;
            var rect = new Rect(
                full.x + full.width * alpha.x / PortraitSourceSize,
                full.y + full.height * alpha.y / PortraitSourceSize,
                full.width * alpha.width / PortraitSourceSize,
                full.height * alpha.height / PortraitSourceSize);
            return Sprite.Create(source.texture, rect, new Vector2(.5f, 0), source.pixelsPerUnit, 0, SpriteMeshType.FullRect);
        }

        internal static void Place(RectTransform rect, float x, float down, float width, float height, float pivotY)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(x, 1);
            rect.pivot = new Vector2(.5f, pivotY);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(0, -down);
        }
    }
}
