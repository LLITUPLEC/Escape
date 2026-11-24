using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    internal sealed class ShelterBookmakerIdle : MonoBehaviour
    {
        private const string ResourcePath = "Expedition/AppearanceIdle/";
        private const float FirstGestureDelay = 1.2f;
        private const float RepeatInterval = 9f;
        private const float GestureStart = .38f;
        private const float GestureEnd = 2.65f;
        private static readonly Vector2 SourceSize = new Vector2(1024, 1536);
        private static readonly Rect CardWindow = new Rect(65, 145, 250, 257);

        private static readonly string[] LayerNames =
            { "card-rear", "card-left", "card-middle", "card-right", "card-front-fingers", "head-underlay", "head-rest", "head-smile" };

        // Layout coordinates are measured from the top left of each original body illustration.
        private sealed class Rig
        {
            public string ArtFolder;
            public Rect Fingers, HeadWindow, Smile;
            public Vector2 Neck;
            public float NodAngle, VerticalMotion = 1, LeftCardFold;
            public Vector2[][] CardCorners;
            public Vector2[] CardPivots;
            // These grid lines bound the wrist deformation before it reaches the sleeve.
            public float[] WristX, WristY;
            public Rect WristBounds;
            public Vector4 WristFade;
        }

        private static readonly Rig Male = new Rig
        {
            ArtFolder = "BookmakerMale",
            Fingers = new Rect(137, 269, 89, 46),
            HeadWindow = new Rect(372, 0, 332, 270),
            Smile = new Rect(486, 146, 78, 62),
            Neck = new Vector2(519, 214),
            NodAngle = 3.5f,
            CardCorners = new[]
            {
                new[] { new Vector2(104, 225), new Vector2(150, 197), new Vector2(199, 279), new Vector2(153, 307) },
                new[] { new Vector2(149, 202), new Vector2(203, 197), new Vector2(212, 295), new Vector2(158, 301) },
                new[] { new Vector2(217, 205), new Vector2(265, 227.5f), new Vector2(225, 312), new Vector2(177, 290) }
            },
            CardPivots = new[] { new Vector2(175, 290), new Vector2(183, 296), new Vector2(199, 301) },
            WristX = new[] { 65f, 110, 126, 188, 224, 245, 266, 315 },
            WristY = new[] { 145f, 255, 270, 315, 351, 368, 385, 402 },
            WristBounds = Rect.MinMaxRect(110, 255, 266, 402),
            WristFade = new Vector4(16, 15, 42, 51)
        };

        private static readonly Rig Female = new Rig
        {
            ArtFolder = "BookmakerFemale",
            Fingers = new Rect(126, 253, 110, 62),
            HeadWindow = new Rect(328, 0, 344, 280),
            Smile = new Rect(472, 145, 80, 64),
            Neck = new Vector2(485, 225),
            NodAngle = 2.8f,
            VerticalMotion = .9f,
            LeftCardFold = 3.2f,
            CardCorners = new[]
            {
                new[] { new Vector2(92, 208), new Vector2(141.5f, 174), new Vector2(194, 253), new Vector2(143.5f, 286) },
                new[] { new Vector2(143.8f, 178), new Vector2(201.3f, 171.8f), new Vector2(215.6f, 271.8f), new Vector2(156.9f, 280.1f) },
                new[] { new Vector2(214, 181), new Vector2(270, 206), new Vector2(229.5f, 300), new Vector2(173.5f, 275) }
            },
            CardPivots = new[] { new Vector2(166, 278), new Vector2(178, 281), new Vector2(199, 289) },
            WristX = new[] { 65f, 105, 121, 188, 224, 249, 275, 315 },
            WristY = new[] { 145f, 239, 255, 294, 337, 363, 389, 402 },
            WristBounds = Rect.MinMaxRect(105, 239, 275, 389),
            WristFade = new Vector4(16, 16, 51, 52)
        };

        private readonly struct GestureKey
        {
            public readonly float Time;
            // Each card stores its screen-space angle and x/y offsets in the source illustration.
            public readonly Vector3 Left, Middle, Right;
            public readonly Vector2 Wrist;

            public GestureKey(float time, Vector3 left = default, Vector3 middle = default,
                Vector3 right = default, Vector2 wrist = default)
            {
                Time = time;
                Left = left;
                Middle = middle;
                Right = right;
                Wrist = wrist;
            }
        }

        private static readonly GestureKey[] Gesture =
        {
            new GestureKey(GestureStart),
            new GestureKey(.58f, new Vector3(7, 2, 2), new Vector3(2, 0, 1), new Vector3(-4, -2, 2), new Vector2(0, 3)),
            new GestureKey(.84f, new Vector3(8, 4, 3), new Vector3(7, 2, 2), new Vector3(13, 7, -13), new Vector2(-2, 0)),
            new GestureKey(1.05f, new Vector3(12, 5, 4), new Vector3(0, 0, -4), new Vector3(-3, -2, -1), new Vector2(-2, -2)),
            new GestureKey(1.24f, new Vector3(13, 5, 5), new Vector3(-8, -2, -18), new Vector3(-12, -5, 1), new Vector2(-3, -3)),
            new GestureKey(1.42f, new Vector3(6, 2, 0), new Vector3(7, 2, -3), new Vector3(-17, -6, 4), new Vector2(-2, -2)),
            new GestureKey(1.61f, new Vector3(-11, -5, -14), new Vector3(9, 3, 3), new Vector3(-18, -7, 4), new Vector2(-4, -2)),
            new GestureKey(1.83f, new Vector3(30, 12, 14), new Vector3(6, 5, 9), new Vector3(-20, -9, 5), new Vector2(-3, 4)),
            new GestureKey(1.96f, new Vector3(33, 13, 14), new Vector3(8, 5, 9), new Vector3(-21, -9, 6), new Vector2(-1, 4)),
            new GestureKey(2.15f, new Vector3(-14, -6, -3), new Vector3(-1, 0, 0), new Vector3(10, 6, -3), new Vector2(-6, -5)),
            new GestureKey(2.38f, new Vector3(3, 2, 1), new Vector3(2, 0, 1), new Vector3(-3, -2, 0)),
            new GestureKey(GestureEnd)
        };

        private static readonly GestureKey[] FemaleGesture = AdaptGestureToFemaleGrip();

        private static GestureKey[] AdaptGestureToFemaleGrip()
        {
            var gesture = (GestureKey[])Gesture.Clone();
            for (var i = 0; i < gesture.Length; i++)
            {
                var key = gesture[i];
                // Use a shorter lift and slightly wider grip around her higher fingertips.
                gesture[i] = key.Time switch
                {
                    .84f => new GestureKey(key.Time, key.Left, key.Middle, new Vector3(13, 7, -9), key.Wrist),
                    1.24f => new GestureKey(key.Time, key.Left, new Vector3(-8, -2, -9), key.Right, key.Wrist),
                    1.61f => new GestureKey(key.Time, new Vector3(-14, 8, -2), key.Middle, key.Right, key.Wrist),
                    2.15f => new GestureKey(key.Time, new Vector3(-14, 4, 1), key.Middle, key.Right, key.Wrist),
                    _ => key
                };
            }
            return gesture;
        }

        private Image _body;
        private Rig _rig;
        private Sprite _rigSprite;
        private RectTransform _layers;
        private ShelterIdleLayer _rear, _left, _middle, _right, _fingers, _head, _smile, _original;
        private ShelterIdleLayer _fanGlow, _fanSparks;
        private bool _triedLoading, _showing, _scheduled;
        private float _gestureAt, _bodyAlpha;

        private void Awake() => _body = GetComponent<Image>();

        private void LateUpdate()
        {
            if (ExpeditionMotionPreferences.Reduced)
            {
                if (_scheduled) { RestoreStill(); _scheduled = false; }
                return;
            }
            if (!ResolveRig()) return;

            var now = Time.unscaledTime;
            if (!_scheduled)
            {
                _scheduled = true;
                _gestureAt = now + FirstGestureDelay - GestureStart;
            }

            var elapsed = now - _gestureAt;
            if (elapsed >= GestureEnd)
            {
                RestoreStill();
                _gestureAt = now + RepeatInterval - GestureStart;
            }
            else if (elapsed > GestureStart)
            {
                RenderGesture(elapsed);
            }
        }

        private void OnDisable()
        {
            _scheduled = false;
            RestoreStill();
        }

        private bool ResolveRig()
        {
            // Awake is deferred when editor QA constructs this canvas in Edit Mode.
            if (_body == null) _body = GetComponent<Image>();
            var sprite = _body != null && _body.isActiveAndEnabled ? _body.sprite : null;
            var rig = sprite != null ? sprite.name switch
            {
                "bookmaker-male-body" => Male,
                "bookmaker-female-body" => Female,
                _ => null
            } : null;
            if (_rig == rig && (rig == null || sprite == _rigSprite)) return rig != null;

            RestoreStill();
            if (_layers != null)
            {
                if (Application.isPlaying) Destroy(_layers.gameObject);
                else DestroyImmediate(_layers.gameObject);
                _layers = null;
            }
            _rig = rig;
            _rigSprite = rig != null ? sprite : null;
            _triedLoading = _scheduled = false;
            return rig != null;
        }

        private bool EnsureLayers()
        {
            if (_layers != null) return true;
            if (_triedLoading) return false;
            _triedLoading = true;
            var sprites = new Sprite[LayerNames.Length];
            for (var i = 0; i < sprites.Length; i++)
            {
                sprites[i] = Resources.Load<Sprite>(ResourcePath + _rig.ArtFolder + "/" + LayerNames[i]);
                if (sprites[i] == null) return false;
            }

            _layers = ExpeditionUi.Rect(transform, "BookmakerIdleLayers", 0, 0, 1, 1);
            _layers.gameObject.SetActive(false);
            var body = CreateLayer("Body", _body.sprite);
            var head = _rig.HeadWindow;
            AddBodyRectangle(body, 0, 0, CardWindow.xMin, SourceSize.y);
            AddBodyRectangle(body, CardWindow.xMin, 0, CardWindow.xMax, CardWindow.yMin);
            AddBodyRectangle(body, CardWindow.xMin, CardWindow.yMax, CardWindow.xMax, SourceSize.y);
            AddBodyRectangle(body, CardWindow.xMax, 0, head.xMin, SourceSize.y);
            AddBodyRectangle(body, head.xMin, head.yMax, head.xMax, SourceSize.y);
            AddBodyRectangle(body, head.xMax, 0, SourceSize.x, SourceSize.y);

            _rear = CreateLayer("HandAndCuff", sprites[0]);
            _fanGlow = CreateLayer("FanGlow", null);
            _left = CreateLayer("LeftCard", sprites[1]);
            _middle = CreateLayer("MiddleCard", sprites[2]);
            _right = CreateLayer("RightCard", sprites[3]);
            _fingers = CreateLayer("Fingers", sprites[4]);
            CreateLayer("NeckAndCollar", sprites[5]).AddRectangle(head);
            _head = CreateLayer("Head", sprites[6]);
            _smile = CreateLayer("Smile", sprites[7]);
            _fanSparks = CreateLayer("FanSparks", null);
            _original = CreateLayer("StillPoseBlend", _body.sprite);
            AddBodyRectangle(_original, CardWindow.xMin, CardWindow.yMin, CardWindow.xMax, CardWindow.yMax);
            AddBodyRectangle(_original, head.xMin, head.yMin, head.xMax, head.yMax);
            return true;
        }

        private ShelterIdleLayer CreateLayer(string layerName, Sprite sprite)
        {
            var layer = ExpeditionUi.Rect(_layers, layerName, 0, 0, 1, 1).gameObject.AddComponent<ShelterIdleLayer>();
            layer.Initialize(_body, sprite, SourceSize);
            return layer;
        }

        private static void AddBodyRectangle(ShelterIdleLayer layer, float left, float top, float right, float bottom)
        {
            var rect = Rect.MinMaxRect(left, top, right, bottom);
            layer.AddRectangle(rect, new Rect(rect.position / SourceSize, rect.size / SourceSize));
        }

        private bool RenderGesture(float seconds)
        {
            if (!ResolveRig() || seconds <= GestureStart || seconds >= GestureEnd || !EnsureLayers())
            {
                RestoreStill();
                return false;
            }

            if (!_showing)
            {
                _bodyAlpha = _body.color.a;
                SetBodyAlpha(0);
                _showing = true;
                _layers.gameObject.SetActive(true);
            }

            var gesture = _rig == Female ? FemaleGesture : Gesture;
            var i = 1;
            while (gesture[i].Time < seconds) i++;
            var before = gesture[i - 1];
            var after = gesture[i];
            var mix = Ease(Mathf.InverseLerp(before.Time, after.Time, seconds));
            var wrist = Vector2.LerpUnclamped(before.Wrist, after.Wrist, mix);
            wrist.y *= _rig.VerticalMotion;
            DrawHand(wrist);
            var leftTip = DrawCard(_left, 0, Vector3.LerpUnclamped(before.Left, after.Left, mix), wrist);
            DrawCard(_middle, 1, Vector3.LerpUnclamped(before.Middle, after.Middle, mix), wrist);
            var rightTip = DrawCard(_right, 2, Vector3.LerpUnclamped(before.Right, after.Right, mix), wrist);
            ShelterBookmakerFlourish.Draw(_fanGlow, _fanSparks, seconds, _rig.CardPivots[1] + wrist, leftTip, rightTip);

            // Tip the hat forward into the smile as the cards close, then hold through the flourish.
            var nod = Pulse(seconds, 1.23f, 1.82f, 1.95f, 2.45f);
            var smile = Pulse(seconds, 1.35f, 1.82f, 2.17f, 2.57f);
            DrawHead(_head, _rig.HeadWindow, nod);
            DrawHead(_smile, _rig.Smile, nod);
            _smile.SetOpacity(smile);
            _original.SetOpacity(1 - Pulse(seconds, GestureStart, .50f, 2.52f, GestureEnd));
            return true;
        }

        private void RestoreStill()
        {
            if (!_showing) return;
            _showing = false;
            if (_layers != null) _layers.gameObject.SetActive(false);
            if (_body != null) SetBodyAlpha(_bodyAlpha);
        }

        private void SetBodyAlpha(float alpha)
        {
            var tint = _body.color;
            tint.a = alpha;
            _body.color = tint;
        }

        private void DrawHand(Vector2 wrist)
        {
            _rear.Clear();
            var wristX = _rig.WristX;
            var wristY = _rig.WristY;
            for (var y = 1; y < wristY.Length; y++)
            {
                for (var x = 1; x < wristX.Length; x++)
                {
                    var rect = Rect.MinMaxRect(wristX[x - 1], wristY[y - 1], wristX[x], wristY[y]);
                    var uv = new Rect((rect.position - CardWindow.position) / CardWindow.size, rect.size / CardWindow.size);
                    _rear.AddQuad(
                        MoveWrist(rect.min, wrist), MoveWrist(new Vector2(rect.xMax, rect.yMin), wrist),
                        MoveWrist(rect.max, wrist), MoveWrist(new Vector2(rect.xMin, rect.yMax), wrist), uv);
                }
            }
            var fingers = _rig.Fingers;
            _fingers.SetQuad(
                MoveWrist(fingers.min, wrist), MoveWrist(new Vector2(fingers.xMax, fingers.yMin), wrist),
                MoveWrist(fingers.max, wrist), MoveWrist(new Vector2(fingers.xMin, fingers.yMax), wrist));
        }

        private Vector2 MoveWrist(Vector2 p, Vector2 offset)
        {
            var bounds = _rig.WristBounds;
            var fade = _rig.WristFade;
            var weight = Ease((p.x - bounds.xMin) / fade.x) * Ease((bounds.xMax - p.x) / fade.z)
                * Ease((p.y - bounds.yMin) / fade.y) * Ease((bounds.yMax - p.y) / fade.w);
            return p + offset * weight;
        }

        private Vector2 DrawCard(ShelterIdleLayer layer, int index, Vector3 pose, Vector2 wrist)
        {
            var corners = _rig.CardCorners[index];
            var pivot = _rig.CardPivots[index];
            var offset = wrist + new Vector2(pose.y, pose.z * _rig.VerticalMotion);
            var fold = index == 0 ? _rig.LeftCardFold * Mathf.Clamp01(pose.x / 33) : 0;
            var angle = (pose.x + fold) * Mathf.Deg2Rad;
            var sine = Mathf.Sin(angle);
            var cosine = Mathf.Cos(angle);
            Vector2 Corner(int i) => Rotate(corners[i] - pivot, sine, cosine) + pivot + offset;
            var topLeft = Corner(0);
            var topRight = Corner(1);
            layer.SetQuad(topLeft, topRight, Corner(2), Corner(3));
            return index == 0 ? topLeft : topRight;
        }

        private void DrawHead(ShelterIdleLayer layer, Rect rect, float nod)
        {
            var angle = _rig.NodAngle * nod * Mathf.Deg2Rad;
            var sine = Mathf.Sin(angle);
            var cosine = Mathf.Cos(angle);
            var neck = _rig.Neck;
            Vector2 TransformHead(Vector2 p)
            {
                var delta = p - neck;
                delta.y *= 1 - .045f * nod;
                return neck + Rotate(delta, sine, cosine);
            }

            layer.SetQuad(TransformHead(rect.min), TransformHead(new Vector2(rect.xMax, rect.yMin)),
                TransformHead(rect.max), TransformHead(new Vector2(rect.xMin, rect.yMax)));
        }

        private static Vector2 Rotate(Vector2 p, float sine, float cosine)
            => new Vector2(p.x * cosine - p.y * sine, p.x * sine + p.y * cosine);

        private static float Pulse(float time, float start, float peak, float release, float end)
            => Ease(Mathf.InverseLerp(start, peak, time)) * (1 - Ease(Mathf.InverseLerp(release, end, time)));

        private static float Ease(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3 - 2 * t);
        }
    }
}
