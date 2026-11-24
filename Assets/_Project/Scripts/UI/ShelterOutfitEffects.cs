using System;
using UnityEngine;

namespace Project.UI
{
    internal static class ShelterOutfitEffects
    {
        [Serializable]
        internal sealed class Cue
        {
            public string kind, color, followPatch;
            public float x, y, radius, start, peak, end, dx, dy;
            public bool behind;

            private bool _parsed;
            private Color _tint;

            public Color Tint
            {
                get
                {
                    if (_parsed) return _tint;
                    _parsed = true;
                    _tint = new Color(1, .79f, .48f, 1);
                    if (!string.IsNullOrEmpty(color) && ColorUtility.TryParseHtmlString(color[0] == '#' ? color : "#" + color, out var shade))
                        _tint = shade;
                    return _tint;
                }
            }

            public bool GetTime(float t, out float phase, out float opacity)
            {
                var from = Mathf.Clamp01(start);
                var to = end > from ? Mathf.Clamp01(end) : .85f;
                var crest = peak > from && peak < to ? peak : Mathf.Lerp(from, to, .42f);
                phase = Mathf.InverseLerp(from, to, t);
                opacity = ShelterOutfitIdle.Smooth(Mathf.InverseLerp(from, crest, t))
                    * (1 - ShelterOutfitIdle.Smooth(Mathf.InverseLerp(crest, to, t)));
                return t > from && t < to && opacity > .003f;
            }
        }

        internal static bool Draw(ShelterIdleLayer layer, Cue cue, Vector2 origin, float phase, float opacity)
        {
            var tint = cue.Tint;
            tint.a *= opacity;
            var drift = new Vector2(cue.dx, cue.dy);
            switch (cue.kind)
            {
                case "glow":
                    Glow(layer, origin + drift * phase, cue.radius * Mathf.Lerp(.65f, 1, phase), Fade(tint, .48f));
                    break;
                case "sparks":
                    Scatter(layer, origin, cue.radius, drift, phase, tint, false);
                    break;
                case "drift":
                    Scatter(layer, origin, cue.radius, drift, phase, tint, true);
                    break;
                case "sweep":
                    Sweep(layer, origin, cue.radius, drift, phase, tint);
                    break;
                case "ring":
                    Ring(layer, origin + drift * phase, cue.radius * Mathf.Lerp(.35f, 1, phase), Fade(tint, .64f));
                    break;
                case "arc":
                    Arc(layer, origin, cue.radius, drift, phase, tint);
                    break;
                case "orbit":
                    Orbit(layer, origin + drift * phase, cue.radius, phase, tint, cue.behind);
                    break;
                case "rift":
                    Rift(layer, origin, cue.radius, drift, phase, tint);
                    break;
                default:
                    return false;
            }
            return true;
        }

        private static void Glow(ShelterIdleLayer layer, Vector2 center, float radius, Color tint)
        {
            const int segments = 20;
            for (var i = 0; i < segments; i++)
            {
                var a = Unit(i * (2 * Mathf.PI / segments)) * radius;
                var b = Unit((i + 1) * (2 * Mathf.PI / segments)) * radius;
                var inner = Fade(tint, .48f);
                var clear = Fade(tint, 0);
                layer.AddColoredQuad(center, center + a * .38f, center + b * .38f, center, tint, inner, inner, tint);
                layer.AddColoredQuad(center + a * .38f, center + a, center + b, center + b * .38f, inner, clear, clear, inner);
            }
        }

        private static void Scatter(ShelterIdleLayer layer, Vector2 origin, float radius, Vector2 travel, float time, Color tint, bool soft)
        {
            if (travel == Vector2.zero) travel = new Vector2(-.18f, -.68f) * radius;
            for (var i = 0; i < 6; i++)
            {
                var progress = Mathf.Clamp01(time * 1.4f - i * .069f);
                if (progress <= 0 || progress >= 1) continue;
                var direction = Unit(i * 2.399963f);
                var point = origin + travel * progress + direction * (radius * progress * (.37f + .079f * i));
                var edge = ShelterOutfitIdle.Smooth(progress / .19f) * (1 - ShelterOutfitIdle.Smooth((progress - .55f) / .45f));
                var ink = Fade(tint, edge);
                if (soft)
                {
                    Glow(layer, point, Mathf.Clamp(radius * (.09f + .015f * i), 3f, 14f), Fade(ink, .52f));
                    continue;
                }

                var size = Mathf.Clamp(radius * .065f, 2.7f, 6.5f) * (1 - progress * .45f);
                var along = (travel.normalized + direction * .35f).normalized * size;
                var across = Normal(along) * .48f;
                layer.AddColoredQuad(point + along, point + across, point - along, point - across,
                    Fade(ink, .32f), ink, Fade(ink, .18f), ink);
            }
        }

        private static void Sweep(ShelterIdleLayer layer, Vector2 origin, float radius, Vector2 direction, float time, Color tint)
        {
            var angle = direction == Vector2.zero ? Mathf.PI : Mathf.Atan2(direction.y, direction.x);
            var axis = Unit(angle + Mathf.Lerp(-.26f, .26f, time));
            var end = origin + axis * radius;
            var wide = Normal(axis) * radius * .25f;
            var mid = Vector2.Lerp(origin, end, .62f);
            var clear = Fade(tint, 0);
            var center = Fade(tint, .31f);
            var near = Fade(tint, .53f);
            layer.AddColoredQuad(origin, mid - wide * .62f, end - wide, end, near, clear, clear, clear);
            layer.AddColoredQuad(origin, end, end + wide, mid + wide * .62f, near, clear, clear, clear);
            layer.AddColoredQuad(origin, mid - wide * .62f, mid, origin, near, clear, center, near);
            layer.AddColoredQuad(origin, mid, mid + wide * .62f, origin, near, center, clear, near);
        }

        private static void Ring(ShelterIdleLayer layer, Vector2 center, float radius, Color tint)
        {
            const int segments = 28;
            var previous = center + new Vector2(radius, 0);
            for (var i = 1; i <= segments; i++)
            {
                var point = center + Unit(i * (2 * Mathf.PI / segments)) * radius;
                Stroke(layer, previous, point, Mathf.Clamp(radius * .042f, 1.8f, 4f), tint);
                previous = point;
            }
        }

        private static void Arc(ShelterIdleLayer layer, Vector2 origin, float radius, Vector2 direction, float phase, Color tint)
        {
            var axis = direction == Vector2.zero ? new Vector2(-.62f, -.78f) : direction.normalized;
            var normal = Normal(axis);
            var reach = radius * Mathf.Lerp(.68f, 1, phase);
            var prior = origin;
            for (var i = 1; i <= 5; i++)
            {
                var step = i * .2f;
                var sway = Mathf.Sin(i * 2.86f + phase * 8) * Mathf.Sin(step * Mathf.PI) * reach * .18f;
                var point = origin + axis * (reach * step) + normal * sway;
                Stroke(layer, prior, point, Mathf.Clamp(reach * .045f, 2f, 4f), Fade(tint, 1 - step * .54f));
                prior = point;
            }
        }

        private static void Orbit(ShelterIdleLayer layer, Vector2 center, float radius, float phase, Color tint, bool behind)
        {
            const int segments = 18;
            var angle = (behind ? Mathf.PI : 0) + .16f;
            var prior = center;
            for (var i = 0; i <= segments; i++)
            {
                var portion = i / (float)segments;
                var direction = Unit(angle + portion * (Mathf.PI - .32f));
                var point = center + new Vector2(direction.x, direction.y * .25f) * radius;
                point.y -= direction.x * radius * .14f;
                if (i > 0)
                {
                    var wave = .4f + .6f * (.5f + .5f * Mathf.Cos((portion - phase * 1.5f) * 2 * Mathf.PI));
                    var opacity = Mathf.Sin(portion * Mathf.PI) * wave;
                    Stroke(layer, prior, point, 9f, Fade(tint, opacity * .32f));
                    Stroke(layer, prior, point, 3.8f, Fade(tint, opacity));
                }
                prior = point;
            }
        }

        private static void Rift(ShelterIdleLayer layer, Vector2 origin, float radius, Vector2 direction, float phase, Color tint)
        {
            const int segments = 10;
            var axis = direction.normalized;
            var normal = Normal(axis);
            var reach = radius * Mathf.Lerp(.60f, 1, phase);
            var prior = origin;
            for (var i = 1; i <= segments; i++)
            {
                var portion = i / (float)segments;
                var bend = Mathf.Sin(i * 2.52f + phase * 8f) * Mathf.Sin(portion * Mathf.PI);
                var point = origin + axis * (reach * portion) + normal * (bend * radius * .074f);
                var opacity = Mathf.Sin((portion * .83f + .10f) * Mathf.PI);
                Stroke(layer, prior, point, 12f, Fade(tint, opacity * .26f));
                Stroke(layer, prior, point, 4.5f, Fade(tint, opacity));
                prior = point;
            }
        }

        private static void Stroke(ShelterIdleLayer layer, Vector2 start, Vector2 end, float width, Color tint)
        {
            var normal = Normal((end - start).normalized) * width;
            var clear = Fade(tint, 0);
            layer.AddColoredQuad(start - normal, end - normal, end, start, clear, clear, tint, tint);
            layer.AddColoredQuad(start, end, end + normal, start + normal, tint, tint, clear, clear);
        }

        private static Vector2 Unit(float radians) => new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        private static Vector2 Normal(Vector2 direction) => new Vector2(-direction.y, direction.x);

        private static Color Fade(Color tint, float opacity)
        {
            tint.a *= opacity;
            return tint;
        }
    }
}
