using System;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Small pose changes within the sprite, with a fixed contact area at the ledge.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    public sealed class KarstMonsterIdle : BaseMeshEffect
    {
        public const float LoopSeconds = 4f;
        private const float Turn = 2 * Mathf.PI;
        private const int Columns = 12;
        private const int Rows = 16;
        // Face bounds include the surrounding mesh vertices so interpolation preserves the eyes and mouth.
        private static readonly Rect StickyFace = Rect.MinMaxRect(2f / Columns, 9f / Rows, 7f / Columns, 15f / Rows);
        private static readonly Rect QuietFace = Rect.MinMaxRect(2f / Columns, 10f / Rows, 6f / Columns, 1);
        private int _floor;
        private float _phase;

        public static KarstMonsterIdle Attach(Image art, int floor)
        {
            if (art == null) throw new ArgumentNullException(nameof(art));
            if (floor < 1 || floor > 12) throw new ArgumentOutOfRangeException(nameof(floor));
            if (!art.TryGetComponent(out KarstMonsterIdle idle))
                idle = art.gameObject.AddComponent<KarstMonsterIdle>();
            idle._floor = floor;
            idle.Sample(0);
            return idle;
        }

        public void Sample(float seconds)
        {
            _phase = Mathf.Repeat(seconds, LoopSeconds) * (Turn / LoopSeconds);
            graphic.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || _floor == 0 || mesh.currentVertCount != 4 || mesh.currentIndexCount != 6)
                return;

            // Image.Type.Simple emits these four corners with the original sprite UVs and tint.
            UIVertex bottomLeft = default, topLeft = default, topRight = default, bottomRight = default;
            mesh.PopulateUIVertex(ref bottomLeft, 0);
            mesh.PopulateUIVertex(ref topLeft, 1);
            mesh.PopulateUIVertex(ref topRight, 2);
            mesh.PopulateUIVertex(ref bottomRight, 3);
            var pose = PoseForFloor(_floor, _phase);
            bool preserveFace = _floor == 10 || _floor == 11;
            var face = _floor == 10 ? StickyFace : QuietFace;
            var faceShift = preserveFace ? Warp(face.center.x, face.center.y, pose) - face.center : Vector2.zero;
            mesh.Clear();

            var left = bottomLeft.position.x;
            var bottom = bottomLeft.position.y;
            var width = bottomRight.position.x - left;
            var height = topLeft.position.y - bottom;
            for (int row = 0; row <= Rows; row++)
            {
                var v = row / (float)Rows;
                var leftUv = Vector4.Lerp(bottomLeft.uv0, topLeft.uv0, v);
                var rightUv = Vector4.Lerp(bottomRight.uv0, topRight.uv0, v);
                for (int column = 0; column <= Columns; column++)
                {
                    var u = column / (float)Columns;
                    var point = Warp(u, v, pose);
                    if (preserveFace)
                    {
                        var rest = new Vector2(u, v);
                        point = Vector2.Lerp(point, rest + faceShift, FaceWeight(rest, face));
                    }
                    var vertex = bottomLeft;
                    vertex.position = new Vector3(left + point.x * width, bottom + point.y * height, bottomLeft.position.z);
                    vertex.uv0 = Vector4.Lerp(leftUv, rightUv, u);
                    mesh.AddVert(vertex);
                }
            }

            for (int row = 0; row < Rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    int bl = row * (Columns + 1) + column;
                    int tl = bl + Columns + 1;
                    mesh.AddTriangle(bl, tl, tl + 1);
                    mesh.AddTriangle(tl + 1, bl + 1, bl);
                }
            }
        }

        private static float FaceWeight(Vector2 point, Rect face)
        {
            float outsideX = Mathf.Max(0, Mathf.Max(face.xMin - point.x, point.x - face.xMax));
            float outsideY = Mathf.Max(0, Mathf.Max(face.yMin - point.y, point.y - face.yMax));
            float horizontal = Mathf.SmoothStep(1, 0, outsideX / .17f);
            float vertical = Mathf.SmoothStep(1, 0, outsideY / .24f);
            return horizontal * vertical;
        }

        private static Vector2 Warp(float u, float v, Pose pose)
        {
            float side = u - .5f;
            float upper = Mathf.SmoothStep(0, 1, Mathf.Clamp01((v - .13f) / .73f));
            float chest = Mathf.Lerp(.68f, 1, Mathf.Sin(v * Mathf.PI));
            float edge = 2 * Mathf.Abs(side);
            float ripple = pose.Ripple * upper * edge * edge * Mathf.Sin(pose.RipplePhase - v * 5f + side * 2f);
            return new Vector2(
                u + upper * (pose.Sway + pose.Expand * side * chest) + ripple,
                v + upper * (pose.Lift * chest + pose.Tilt * side) + ripple * .35f);
        }

        private static Pose PoseForFloor(int floor, float phase)
        {
            float t = phase + floor * .29f;
            float a = Mathf.Sin(t);
            float b = Mathf.Sin(2 * t + .45f);
            float c = Mathf.Sin(3 * t + .8f);
            float clank = Mathf.SmoothStep(-1, 1, .5f + .62f * a);
            switch (floor)
            {
                case 1: // Острый скол: two short shifts through the shoulders.
                    return new Pose(.019f * a + .012f * c, .016f * b, .023f * a, .033f * b, .008f, 3 * t);
                case 2: // Ржавый гвоздь: the upper pieces settle in two uneven steps.
                    return new Pose(.029f * clank, -.019f * clank, .036f * b, .045f * a, .009f, 4 * t);
                case 3: // Гнилой свищ: liquid sides swell and sink in alternating waves.
                    return new Pose(.021f * a, -.030f * b, .079f * b, .018f * a, .020f, 2 * t);
                case 4: // Крушило: a broad breath with a heavy upper-body rock.
                    return new Pose(.017f * a, .034f * a, .070f * a, .029f * b, .007f, t);
                case 5: // Сухой грохот: rattling edges and an irregular torso tremor.
                    return new Pose(.009f * a + .019f * c, .014f * c, .025f * b, .027f * c, .012f, 6 * t);
                case 6: // Мёртвый плывун: slow slip with differently phased contours.
                    return new Pose(.031f * a, -.015f * b, .046f * a, .021f * b, .023f, t);
                case 7: // Чёрная копоть: the upper shape rolls from left to right.
                    return new Pose(.030f * a, .019f * b, .047f * c, .031f * a, .023f, 3 * t);
                case 8: // Забой: a heavy hydraulic draw and recoil.
                    return new Pose(.016f * clank, .034f * clank, .063f * a, .031f * b, .006f, 2 * t);
                case 9: // Слепой бурав: the bends follow one another through the body.
                    return new Pose(.021f * b, .020f * a, .055f * b, .035f * c, .025f, 2 * t);
                case 10: // Липкий ломун: the body squashes and the side contours stretch around the face.
                    return new Pose(.023f * a, -.035f * b, .088f * b, .031f * a, .024f, 2 * t + 1);
                case 11: // Тихий шорох: a small side lean with a soft flutter.
                    return new Pose(.026f * a, .019f * a, .042f * b, .023f * a, .022f, 3 * t + 1);
                case 12: // Жила: a deep pulse through the central mass and its edges.
                    return new Pose(-.018f * a, .032f * a + .009f * b, .074f * a, .027f * b, .015f, 2 * t);
                default:
                    return default;
            }
        }

        private readonly struct Pose
        {
            public readonly float Sway, Lift, Expand, Tilt, Ripple, RipplePhase;

            public Pose(float sway, float lift, float expand, float tilt, float ripple, float ripplePhase)
            {
                Sway = sway;
                Lift = lift;
                Expand = expand;
                Tilt = tilt;
                Ripple = ripple;
                RipplePhase = ripplePhase;
            }
        }
    }
}
