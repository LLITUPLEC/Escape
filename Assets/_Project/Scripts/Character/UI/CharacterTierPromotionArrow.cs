using Project.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    [DisallowMultipleComponent]
    internal sealed class CharacterTierPromotionArrow : MonoBehaviour
    {
        private const float FillSeconds = .8f;
        private const float HoldSeconds = 3f;
        private const int ArtSize = 96;

        // Clockwise contours for the forged head and the two filled shaft segments.
        private static readonly Vector2[][] Segments =
        {
            new Vector2[]
            {
                new(.47f, .94f), new(.53f, .94f), new(.91f, .58f), new(.87f, .51f),
                new(.76f, .51f), new(.72f, .44f), new(.28f, .44f), new(.24f, .51f),
                new(.13f, .51f), new(.09f, .58f),
            },
            new Vector2[] { new(.22f, .37f), new(.78f, .37f), new(.73f, .23f), new(.27f, .23f) },
            new Vector2[] { new(.27f, .16f), new(.73f, .16f), new(.68f, .03f), new(.32f, .03f) },
        };
        private static readonly Vector2 Light = new Vector2(-.48f, .88f).normalized;
        private static readonly Color32 Rim = new(57, 28, 16, 255);
        private static readonly Color32 ShadowBronze = new(154, 77, 28, 255);
        private static readonly Color32 BevelGold = new(255, 230, 164, 255);
        private static readonly Color32 BottomGold = new(190, 101, 36, 255);
        private static readonly Color32 TopGold = new(252, 193, 79, 255);

        private static Sprite _sprite;
        private Image _fill;
        private float _openedAt;

        internal static Graphic Build(Transform parent)
        {
            var root = ExpeditionUi.Rect(parent, "PromotionArrow", .14f, .08f, .86f, .92f);
            var sprite = GetSprite();
            var track = ExpeditionUi.Fill(root, "Track", 0, 0, 1, 1, new Color32(121, 108, 91, 255));
            track.sprite = sprite;
            track.preserveAspect = true;

            var fill = ExpeditionUi.Fill(root, "Fill", 0, 0, 1, 1, Color.white);
            fill.sprite = sprite;
            fill.preserveAspect = true;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Vertical;
            fill.fillOrigin = (int)Image.OriginVertical.Bottom;

            var animation = root.gameObject.AddComponent<CharacterTierPromotionArrow>();
            animation._fill = fill;
            animation.ResetFill();
            return fill;
        }

        private void OnEnable() => ResetFill();

        private void Update() => Sample(Time.unscaledTime - _openedAt);

        private void ResetFill()
        {
            _openedAt = Time.unscaledTime;
            if (Application.isPlaying)
                Sample(0);
            else if (_fill != null)
                _fill.fillAmount = 1;
        }

        internal void Sample(float elapsed)
        {
            if (_fill != null)
                _fill.fillAmount = ExpeditionMotionPreferences.Reduced ? 1f : FillAt(elapsed);
        }

        internal static float FillAt(float elapsed)
        {
            var phase = Mathf.Repeat(elapsed, FillSeconds + HoldSeconds);
            return Mathf.SmoothStep(0, 1, Mathf.Clamp01(phase / FillSeconds));
        }

        private static Sprite GetSprite()
        {
            if (_sprite != null) return _sprite;
            var texture = new Texture2D(ArtSize, ArtSize, TextureFormat.RGBA32, false)
            {
                name = "EquipmentPromotionArrow",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color32[ArtSize * ArtSize];
            for (var y = 0; y < ArtSize; y++)
            for (var x = 0; x < ArtSize; x++)
                pixels[y * ArtSize + x] = Shade(new Vector2((x + .5f) / ArtSize, (y + .5f) / ArtSize));
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            _sprite = Sprite.Create(texture, new Rect(0, 0, ArtSize, ArtSize), new Vector2(.5f, .5f),
                ArtSize, 0, SpriteMeshType.FullRect);
            _sprite.name = texture.name;
            _sprite.hideFlags = HideFlags.HideAndDontSave;
            return _sprite;
        }

        private static Color32 Shade(Vector2 p)
        {
            var inside = false;
            var nearest = float.PositiveInfinity;
            var outward = Vector2.zero;
            foreach (var outline in Segments)
            for (var i = 0; i < outline.Length; i++)
            {
                var a = outline[i];
                var b = outline[(i + 1) % outline.Length];
                var edge = b - a;
                if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + edge.x * (p.y - a.y) / edge.y)
                    inside = !inside;

                var offset = p - a;
                var projection = Mathf.Clamp01(Vector2.Dot(offset, edge) / edge.sqrMagnitude);
                var distanceSquared = (offset - projection * edge).sqrMagnitude;
                if (distanceSquared >= nearest) continue;
                nearest = distanceSquared;
                outward = new Vector2(-edge.y, edge.x);
            }

            var signedDistance = Mathf.Sqrt(nearest) * (inside ? 1f : -1f);
            var alpha = Mathf.Clamp01(.5f + signedDistance * ArtSize);
            if (alpha == 0) return Color.clear;

            var light = Vector2.Dot(outward.normalized, Light) * .5f + .5f;
            var bevel = Color32.Lerp(ShadowBronze, BevelGold, light);
            var face = Color32.Lerp(BottomGold, TopGold, Mathf.Clamp01(p.y + .17f * (.5f - p.x)));
            var color = Color32.Lerp(Rim, bevel, Mathf.SmoothStep(0f, 1f, signedDistance / .018f));
            color = Color32.Lerp(color, face, Mathf.SmoothStep(0f, 1f, (signedDistance - .020f) / .025f));
            color.a = (byte)Mathf.RoundToInt(alpha * 255);
            return color;
        }
    }
}
