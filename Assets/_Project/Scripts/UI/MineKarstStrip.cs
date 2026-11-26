using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class MineKarstStrip : RawImage
    {
        internal const float ChamberExpansion = 1.4f;
        private const int Columns = 4;
        private float _sourceShaft, _sourcePost;
        private Vector3 _roofs, _decks;
        public float topFade;

        internal void Configure(float sourceShaft, float sourcePost, Vector3 roofs, Vector3 decks)
        {
            _sourceShaft = sourceShaft;
            _sourcePost = sourcePost;
            _roofs = roofs;
            _decks = decks;
        }

        internal float ExpandedDepth(float sourceDepth)
        {
            var depth = sourceDepth;
            for (var i = 0; i < 3; i++)
                depth += (ChamberExpansion - 1f) * Mathf.Clamp(sourceDepth - _roofs[i], 0, _decks[i] - _roofs[i]);
            return depth;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            if (_sourcePost <= 0) { base.OnPopulateMesh(vh); return; }
            vh.Clear();
            var bounds = GetPixelAdjustedRect();
            if (bounds.width <= 1 || bounds.height <= 1) return;
            var opaque = (Color32)color;
            var baseHeight = bounds.height / ExpandedDepth(1);
            if (topFade > .1f)
            {
                var clear = opaque;
                clear.a = 0;
                AddRow(vh, bounds, baseHeight, 0, clear);
                AddRow(vh, bounds, baseHeight, Mathf.Min(topFade / baseHeight, _roofs.x), opaque);
            }
            else AddRow(vh, bounds, baseHeight, 0, opaque);
            for (var i = 0; i < 3; i++)
            {
                AddRow(vh, bounds, baseHeight, _roofs[i], opaque);
                AddRow(vh, bounds, baseHeight, _decks[i], opaque);
            }
            AddRow(vh, bounds, baseHeight, 1, opaque);
        }

        private void AddRow(VertexHelper vh, Rect bounds, float baseHeight, float sourceDepth, Color32 tint)
        {
            var y = bounds.yMax - ExpandedDepth(sourceDepth) * baseHeight;
            var v = 1 - sourceDepth;
            var start = vh.currentVertCount;
            vh.AddVert(new Vector3(bounds.xMin, y), tint, new Vector2(0, v));
            vh.AddVert(new Vector3(bounds.xMin + bounds.width * ExpeditionKarstRoute.ShaftX, y), tint, new Vector2(_sourceShaft, v));
            vh.AddVert(new Vector3(bounds.xMin + bounds.width * ExpeditionKarstRoute.ShaftRight, y), tint, new Vector2(_sourcePost, v));
            vh.AddVert(new Vector3(bounds.xMax, y), tint, new Vector2(1, v));
            if (start == 0) return;
            for (var i = 0; i < Columns - 1; i++)
            {
                var top = start - Columns + i;
                var bottom = start + i;
                vh.AddTriangle(top, top + 1, bottom + 1);
                vh.AddTriangle(top, bottom + 1, bottom);
            }
        }
    }
}
