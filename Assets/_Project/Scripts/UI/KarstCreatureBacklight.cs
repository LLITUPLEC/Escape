using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    // Local bounce light sits behind the sprite. It leaves the original sprite colours intact.
    public sealed class KarstCreatureBacklight : MaskableGraphic
    {
        private const int Segments = 32;
        private static readonly float[] Radii = { 0f, .24f, .49f, .72f, 1f };
        private static readonly float[] Opacity = { 1f, .92f, .65f, .29f, 0f };
        private int _floor;

        public static KarstCreatureBacklight Create(RectTransform parent, int floor)
        {
            var light = new GameObject("ReflectedLight_" + floor, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(KarstCreatureBacklight)).GetComponent<KarstCreatureBacklight>();
            light.rectTransform.SetParent(parent, false);
            light.raycastTarget = false;
            light._floor = floor;
            return light;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = GetPixelAdjustedRect();
            var tint = _floor == 7 ? new Color32(145, 181, 177, 140) : new Color32(168, 186, 180, 110);
            var center = new Vector2(rect.xMin + rect.width * .53f, rect.yMin + rect.height * .56f);
            var radius = new Vector2(rect.width * .48f, rect.height * .43f);
            for (int ring = 0; ring < Radii.Length; ring++)
            {
                var color = tint;
                color.a = (byte)Mathf.RoundToInt(tint.a * Opacity[ring]);
                for (int segment = 0; segment < Segments; segment++)
                {
                    float angle = segment * (2f * Mathf.PI / Segments);
                    var delta = new Vector2(Mathf.Cos(angle) * radius.x, Mathf.Sin(angle) * radius.y);
                    mesh.AddVert(center + delta * Radii[ring], color, Vector2.zero);
                }
            }

            for (int ring = 0; ring < Radii.Length - 1; ring++)
            for (int segment = 0; segment < Segments; segment++)
            {
                int a = ring * Segments + segment;
                int b = ring * Segments + (segment + 1) % Segments;
                mesh.AddTriangle(a, a + Segments, b + Segments);
                mesh.AddTriangle(a, b + Segments, b);
            }
        }
    }
}
