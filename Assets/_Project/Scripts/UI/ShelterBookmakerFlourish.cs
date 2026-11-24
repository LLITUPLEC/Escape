using UnityEngine;

namespace Project.UI
{
    /// <summary>Gold light following the card fan, drawn behind and in front of the cards.</summary>
    internal static class ShelterBookmakerFlourish
    {
        private const float Start = 1.98f;
        private const float End = 2.62f;
        private static readonly Color Amber = new Color(1f, .58f, .17f);
        private static readonly Color Gold = new Color(1f, .78f, .34f);
        private static readonly Color Highlight = new Color(1f, .94f, .72f);
        private static readonly float[] SparkAngles = { -149, -126, -105, -85, -65, -44, -27 };

        internal static void Draw(ShelterIdleLayer glow, ShelterIdleLayer sparks, float seconds,
            Vector2 pivot, Vector2 leftTip, Vector2 rightTip)
        {
            var visible = seconds > Start && seconds < End;
            glow.gameObject.SetActive(visible);
            sparks.gameObject.SetActive(visible);
            if (!visible) return;

            glow.Clear();
            sparks.Clear();
            var time = seconds - Start;
            var reveal = Smooth(0, .16f, time);
            var fade = Smooth(0, .065f, time) * (1 - Smooth(.24f, .55f, time));
            var left = leftTip - pivot;
            var right = rightTip - pivot;
            var from = Mathf.Atan2(left.y, left.x) - .14f;
            var to = Mathf.Atan2(right.y, right.x) + .19f;
            var radius = (left.magnitude + right.magnitude) * .5f + 13;
            var leadingEdge = Mathf.Lerp(from, to, reveal);
            var trailingEdge = Mathf.Lerp(from, to - .50f, Smooth(.06f, .42f, time));
            if (leadingEdge > trailingEdge)
            {
                DrawArc(glow, pivot, trailingEdge, leadingEdge, radius, 10, Amber, fade * .44f);
                DrawArc(glow, pivot, trailingEdge, leadingEdge, radius, 3.5f, Highlight, fade * .95f);
                DrawArc(glow, pivot, trailingEdge + .08f, leadingEdge - .08f, radius + 10, 2.5f, Gold, fade * .56f);
            }

            for (var i = 0; i < SparkAngles.Length; i++)
            {
                var age = time - (.045f + i * .022f);
                var alpha = Smooth(0, .07f, age) * (1 - Smooth(.14f, .44f, age));
                if (alpha <= 0) continue;
                var outward = Direction(SparkAngles[i] * Mathf.Deg2Rad);
                var position = pivot + outward * (radius - 9 + age * (44 + i % 3 * 12));
                position.y -= age * 28;
                var size = i == 1 || i == 4 ? 7f : 3.2f;
                DrawSpark(sparks, position, size * (1 - .35f * Smooth(.16f, .44f, age)), Gold, alpha * .85f);
            }

            var glint = Smooth(.08f, .17f, time) * (1 - Smooth(.21f, .36f, time));
            if (glint > 0)
                DrawSpark(sparks, rightTip + new Vector2(1, -2), 13 * (.48f + .52f * glint), Highlight, glint);
        }

        private static void DrawArc(ShelterIdleLayer layer, Vector2 pivot, float from, float to, float radius,
            float halfWidth, Color tint, float opacity)
        {
            if (to <= from || opacity <= 0) return;
            const int segments = 18;
            tint.a = 0;
            var clear = tint;
            for (var i = 0; i < segments; i++)
            {
                var l = i / (float)segments;
                var r = (i + 1f) / segments;
                var a = Direction(Mathf.Lerp(from, to, l));
                var b = Direction(Mathf.Lerp(from, to, r));
                var middleA = pivot + a * radius;
                var middleB = pivot + b * radius;
                var colorA = WithAlpha(tint, opacity * Mathf.Sin(l * Mathf.PI));
                var colorB = WithAlpha(tint, opacity * Mathf.Sin(r * Mathf.PI));
                layer.AddColoredQuad(middleA - a * halfWidth, middleB - b * halfWidth, middleB, middleA,
                    clear, clear, colorB, colorA);
                layer.AddColoredQuad(middleA, middleB, middleB + b * halfWidth, middleA + a * halfWidth,
                    colorA, colorB, clear, clear);
            }
        }

        private static void DrawSpark(ShelterIdleLayer layer, Vector2 center, float radius, Color tint, float opacity)
        {
            var core = WithAlpha(tint, opacity);
            var edge = WithAlpha(tint, opacity * .24f);
            var clear = WithAlpha(tint, 0);
            for (var i = 0; i < 4; i++)
            {
                var angle = i * Mathf.PI * .5f;
                var tip = center + Direction(angle) * radius * (i % 2 == 0 ? .63f : 1);
                var left = center + Direction(angle - Mathf.PI * .25f) * radius * .22f;
                var right = center + Direction(angle + Mathf.PI * .25f) * radius * .22f;
                layer.AddColoredQuad(center, left, tip, right, core, edge, clear, edge);
            }
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            color.a = Mathf.Clamp01(alpha);
            return color;
        }

        private static Vector2 Direction(float angle) => new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.InverseLerp(from, to, value);
            return t * t * (3 - 2 * t);
        }
    }
}
