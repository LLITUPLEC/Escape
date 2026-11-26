using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace Project.Character.UI
{
    /// <summary>Uses the center of the inventory plate beneath equipped artwork.</summary>
    public sealed class EquipmentSlotBacking : Image
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            var source = overrideSprite;
            if (source == null)
            {
                base.OnPopulateMesh(mesh);
                return;
            }

            mesh.Clear();
            var bounds = GetPixelAdjustedRect();
            if (bounds.width <= 0 || bounds.height <= 0) return;
            var cut = .115f * Mathf.Min(bounds.width, bounds.height);
            var uv = DataUtility.GetInnerUV(source);
            AddPoint(mesh, bounds, uv, bounds.center);
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMin + cut, bounds.yMin));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMin, bounds.yMin + cut));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMin, bounds.yMax - cut));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMin + cut, bounds.yMax));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMax - cut, bounds.yMax));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMax, bounds.yMax - cut));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMax, bounds.yMin + cut));
            AddPoint(mesh, bounds, uv, new Vector2(bounds.xMax - cut, bounds.yMin));
            for (var edge = 0; edge < 8; edge++)
                mesh.AddTriangle(0, edge + 1, (edge + 1) % 8 + 1);
        }

        private void AddPoint(VertexHelper mesh, Rect bounds, Vector4 uv, Vector2 position)
        {
            var u = Mathf.Lerp(uv.x, uv.z, (position.x - bounds.xMin) / bounds.width);
            var v = Mathf.Lerp(uv.y, uv.w, (position.y - bounds.yMin) / bounds.height);
            mesh.AddVert(position, color, new Vector2(u, v));
        }
    }
}
