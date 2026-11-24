using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    internal static class ExpeditionLightMesh
    {
        internal static Color Tint(Color color, float opacity)
        {
            color.a = opacity;
            return color;
        }

        internal static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Color left, Color right)
        {
            var start = mesh.currentVertCount;
            mesh.AddVert(a, left, Vector2.zero);
            mesh.AddVert(b, left, Vector2.zero);
            mesh.AddVert(c, right, Vector2.zero);
            mesh.AddVert(d, right, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }

        internal static void Glow(VertexHelper mesh, Vector2 center, Vector2 radius, Color color)
        {
            const int segments = 16;
            var start = mesh.currentVertCount;
            mesh.AddVert(center, color, Vector2.zero);
            var transparent = Tint(color, 0f);
            for (var i = 0; i < segments; i++)
            {
                var angle = i * (2 * Mathf.PI / segments);
                mesh.AddVert(center + new Vector2(radius.x * Mathf.Cos(angle), radius.y * Mathf.Sin(angle)),
                    transparent, Vector2.zero);
            }
            for (var i = 0; i < segments; i++)
                mesh.AddTriangle(start, start + 1 + i, start + 1 + (i + 1) % segments);
        }

        internal static void Glint(VertexHelper mesh, Vector2 center, Vector2 radius, Color tint)
        {
            var vertical = Vector2.up * radius.y;
            var horizontal = Vector2.right * radius.x;
            var tip = Tint(tint, 0);
            Quad(mesh, center - horizontal, center - vertical * .11f, center + horizontal, center + vertical * .11f, tint, tip);
            Quad(mesh, center - vertical, center - horizontal * .11f, center + vertical, center + horizontal * .11f, tint, tip);
        }
    }
}
