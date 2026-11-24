using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Match3
{
    /// <summary>Choreography for the two portraits already bound to the confirmed match.</summary>
    internal sealed class ExpeditionMatchIntro
    {
        private readonly RectTransform _safe, _left, _right, _leftName, _rightName, _spinner, _elapsed;
        private readonly RectTransform _embers, _plate;
        private readonly Image _backdrop;
        private readonly Sprite _arena;
        private Sprite _mine;

        public ExpeditionMatchIntro(RectTransform safe, RectTransform left, RectTransform right,
            RectTransform leftName, RectTransform rightName, RectTransform spinner, RectTransform elapsed)
        {
            _safe = safe;
            _left = left;
            _right = right;
            _leftName = leftName;
            _rightName = rightName;
            _spinner = spinner;
            _elapsed = elapsed;
            _backdrop = safe.parent.Find("ExpeditionMatchStateBackdrop").GetComponent<Image>();
            _arena = _backdrop.sprite;

            _embers = ExpeditionUi.Rect(safe, "ForgeEmbers", -.1f, -.1f, 1.1f, 1.1f);
            _embers.SetAsFirstSibling();
            // Plain UI Images share a texture and canvas batch with each other. Lay them out once.
            for (var i = 0; i < 30; i++)
            {
                var x = ((i * 53 + i * i * 7) % 127) / 127f;
                var y = ((i * 83 + 11) % 149) / 149f;
                var color = i % 3 == 0 ? new Color32(255, 218, 142, 235) : new Color32(243, 145, 56, 190);
                var spark = ExpeditionUi.Fill(_embers, "Искра", x, y, x, y, color).rectTransform;
                var width = 2.6f + (i % 4) * .85f;
                spark.sizeDelta = new Vector2(width, width * (1.35f + (i % 3) * .6f));
                spark.localRotation = Quaternion.Euler(0, 0, -24 + i % 5 * 7);
            }
            _embers.gameObject.SetActive(false);

            var seal = ExpeditionUi.Panel(safe, "RivalSeal", .342f, .548f, .658f, .598f);
            seal.sprite = Resources.Load<Sprite>("Expedition/Frames/hero-appearance-frame");
            seal.pixelsPerUnitMultiplier = 2.1f;
            _plate = seal.rectTransform;
            var word = ExpeditionUi.Text(_plate, "Versus", "ПРОТИВ", 42, .12f, .07f, .88f, .96f, TextAlignmentOptions.Center);
            word.fontStyle = FontStyles.Bold;
            word.color = new Color32(255, 226, 161, 255);
            word.enableAutoSizing = true; word.fontSizeMin = 24; word.fontSizeMax = 42;
            word.margin = Vector4.zero;
            _plate.gameObject.SetActive(false);
        }

        public void Begin(bool mine)
        {
            if (mine && _mine == null) _mine = Resources.Load<Sprite>("Expedition/Art/mine-backdrop");
            SetBackdrop(mine && _mine != null ? _mine : _arena);
            ExpeditionUi.SetRect(_left, .024f, .411f, .473f, .735f);
            ExpeditionUi.SetRect(_right, .527f, .411f, .976f, .735f);
            ExpeditionUi.SetRect(_leftName, .032f, .366f, .465f, .413f);
            ExpeditionUi.SetRect(_rightName, .535f, .366f, .968f, .413f);
            _spinner.gameObject.SetActive(false);
            _elapsed.gameObject.SetActive(false);
            _plate.gameObject.SetActive(true);
            _embers.gameObject.SetActive(true);
        }

        public void Present(float seconds, bool reduced)
        {
            var arrival = reduced ? 1f : Mathf.Clamp01(seconds / .52f);
            var remaining = 1f - arrival;
            var travel = remaining * remaining * remaining * _safe.rect.width * .55f;
            _left.anchoredPosition = _leftName.anchoredPosition = new Vector2(-travel, 0);
            _right.anchoredPosition = _rightName.anchoredPosition = new Vector2(travel, 0);

            var stamp = reduced ? 1f : Mathf.Clamp01((seconds - .20f) / .27f);
            var settle = reduced ? 0f : Mathf.Clamp01(1 - (seconds - .47f) / .16f);
            _plate.localScale = Vector3.one * (Mathf.SmoothStep(0, 1, stamp) * (1 + .09f * settle));

            // Move the sparks together. The overscan keeps the moving edges outside the screen.
            var drift = reduced ? 0f : Mathf.Clamp01(seconds / 2);
            _embers.anchoredPosition = new Vector2(36 * drift, 118 * drift);
            var backdrop = _backdrop.rectTransform;
            backdrop.localScale = Vector3.one * (1.025f + .025f * drift);
        }

        public void End()
        {
            _plate.gameObject.SetActive(false);
            _embers.gameObject.SetActive(false);
            _spinner.gameObject.SetActive(true);
            _elapsed.gameObject.SetActive(true);
            ExpeditionUi.SetRect(_left, .075f, .455f, .39f, .73f);
            ExpeditionUi.SetRect(_right, .61f, .455f, .925f, .73f);
            ExpeditionUi.SetRect(_leftName, .08f, .425f, .385f, .452f);
            ExpeditionUi.SetRect(_rightName, .615f, .425f, .92f, .452f);
            _backdrop.rectTransform.localScale = Vector3.one;
            SetBackdrop(_arena);
        }

        private void SetBackdrop(Sprite sprite)
        {
            _backdrop.sprite = sprite;
            if (sprite != null && _backdrop.TryGetComponent<AspectRatioFitter>(out var fitter))
                fitter.aspectRatio = sprite.rect.width / sprite.rect.height;
        }
    }

}
