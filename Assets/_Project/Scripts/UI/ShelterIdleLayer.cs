using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Draws sprite pieces at coordinates in the original character illustration.</summary>
    [ExecuteAlways]
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class ShelterIdleLayer : MaskableGraphic
    {
        private static readonly Rect EntireSprite = new Rect(0, 0, 1, 1);
        private readonly List<Vector2> _positions = new List<Vector2>();
        private readonly List<Vector2> _uvs = new List<Vector2>();
        private readonly List<Color> _tints = new List<Color>();
        private Image _body;
        private Sprite _sprite;
        private Vector2 _sourceSize;

        public override Texture mainTexture => _sprite != null ? _sprite.texture : base.mainTexture;

        internal void Initialize(Image body, Sprite sprite, Vector2 sourceSize)
        {
            _body = body;
            _sprite = sprite;
            _sourceSize = sourceSize;
            useLegacyMeshGeneration = false;
            raycastTarget = false;
            SetMaterialDirty();
        }

        internal void Clear()
        {
            _positions.Clear();
            _uvs.Clear();
            _tints.Clear();
            SetVerticesDirty();
        }

        internal void AddRectangle(Rect target) => AddRectangle(target, EntireSprite);

        internal void AddRectangle(Rect target, Rect uv)
        {
            AddQuad(target.min, new Vector2(target.xMax, target.yMin),
                target.max, new Vector2(target.xMin, target.yMax), uv);
        }

        internal void SetQuad(Vector2 topLeft, Vector2 topRight, Vector2 bottomRight, Vector2 bottomLeft)
        {
            Clear();
            AddQuad(topLeft, topRight, bottomRight, bottomLeft, EntireSprite);
        }

        internal void AddQuad(Vector2 topLeft, Vector2 topRight, Vector2 bottomRight, Vector2 bottomLeft, Rect uv)
        {
            AddVertex(topLeft, uv.min, Color.white);
            AddVertex(topRight, new Vector2(uv.xMax, uv.yMin), Color.white);
            AddVertex(bottomRight, uv.max, Color.white);
            AddVertex(bottomLeft, new Vector2(uv.xMin, uv.yMax), Color.white);
        }

        internal void AddColoredQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Color tintA, Color tintB, Color tintC, Color tintD)
        {
            AddVertex(a, Vector2.zero, tintA);
            AddVertex(b, Vector2.zero, tintB);
            AddVertex(c, Vector2.zero, tintC);
            AddVertex(d, Vector2.zero, tintD);
        }

        private void AddVertex(Vector2 position, Vector2 uv, Color tint)
        {
            _positions.Add(position);
            _uvs.Add(uv);
            _tints.Add(tint);
        }

        internal void SetOpacity(float alpha)
        {
            var tint = color;
            if (Mathf.Approximately(tint.a, alpha)) return;
            tint.a = alpha;
            color = tint;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_body == null || _body.sprite == null) return;

            var r = GetPixelAdjustedRect();
            var spriteRatio = _body.sprite.rect.width / _body.sprite.rect.height;
            var pivot = _body.rectTransform.pivot;
            if (r.width > r.height * spriteRatio)
            {
                var width = r.height * spriteRatio;
                r.x += (r.width - width) * pivot.x;
                r.width = width;
            }
            else
            {
                var height = r.width / spriteRatio;
                r.y += (r.height - height) * pivot.y;
                r.height = height;
            }

            var textureUv = _sprite != null ? DataUtility.GetOuterUV(_sprite) : new Vector4(0, 0, 1, 1);
            for (var i = 0; i < _positions.Count; i++)
            {
                var p = _positions[i];
                var uv = _uvs[i];
                mesh.AddVert(
                    new Vector3(r.xMin + p.x / _sourceSize.x * r.width, r.yMax - p.y / _sourceSize.y * r.height),
                    color * _tints[i],
                    new Vector2(Mathf.Lerp(textureUv.x, textureUv.z, uv.x), Mathf.Lerp(textureUv.w, textureUv.y, uv.y)));
            }
            for (var i = 0; i < _positions.Count; i += 4)
            {
                mesh.AddTriangle(i, i + 1, i + 2);
                mesh.AddTriangle(i + 2, i + 3, i);
            }
        }
    }
}
