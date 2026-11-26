using Project.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    public sealed class EquipmentItemGlow : MonoBehaviour
    {
        private Image _icon;
        private int _tier;
        private float _nextSample;
        public Image Glow { get; private set; }

        internal static void Present(Image icon, ItemDefinition item)
        {
            if (item != null && item.Kind == ItemKind.Equipment)
                Present(icon, EquipmentSlotView.QualitySlotColor(item.Quality), item.Tier);
            else Present(icon, Color.clear, 0);
        }

        internal static void Present(Image icon, Color quality, int tier)
        {
            if (icon == null) return;
            var effect = icon.GetComponent<EquipmentItemGlow>();
            var visible = icon.sprite != null && tier >= 1 && quality.a > 0;
            if (!visible)
            {
                if (effect != null)
                {
                    effect.enabled = false;
                    effect.Glow.enabled = false;
                }
                return;
            }
            if (effect == null)
            {
                effect = icon.gameObject.AddComponent<EquipmentItemGlow>();
                effect._icon = icon;
                effect.Glow = new GameObject(nameof(EquipmentItemGlow), typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                effect.Glow.transform.SetParent(icon.transform.parent, false);
                effect.Glow.transform.SetSiblingIndex(icon.transform.GetSiblingIndex());
                effect.Glow.sprite = ExpeditionDifficultyAura.SharedGlow;
                effect.Glow.raycastTarget = false;
                effect.Glow.preserveAspect = true;
            }
            effect._tier = Mathf.Clamp(tier, 1, 3);
            quality.a = 1;
            effect.Glow.color = Color.Lerp(quality, Color.white, .14f);
            effect.enabled = true;
            effect.Sample(effect.AnimationTime);
        }

        private float AnimationTime => Time.unscaledTime + (GetInstanceID() & 15) * .14f;

        private void LateUpdate()
        {
            var now = Time.unscaledTime;
            if (now < _nextSample || _icon.canvasRenderer.cull) return;
            _nextSample = now + 1f / 20f;
            Sample(AnimationTime);
        }

        internal void Sample(float seconds)
        {
            if (Glow == null) return;
            Glow.enabled = enabled && _icon.isActiveAndEnabled && _icon.sprite != null;
            if (!Glow.enabled) return;
            var from = _icon.rectTransform;
            var to = Glow.rectTransform;
            if (to.anchorMin != from.anchorMin) to.anchorMin = from.anchorMin;
            if (to.anchorMax != from.anchorMax) to.anchorMax = from.anchorMax;
            if (to.pivot != from.pivot) to.pivot = from.pivot;
            var size = from.sizeDelta + Vector2.one * (Mathf.Min(from.rect.width, from.rect.height) * .46f);
            if (to.sizeDelta != size) to.sizeDelta = size;
            if (to.anchoredPosition3D != from.anchoredPosition3D) to.anchoredPosition3D = from.anchoredPosition3D;
            var wave = .5f + .5f * Mathf.Sin(seconds * (2 * Mathf.PI / 3.5f));
            Glow.canvasRenderer.SetAlpha((.53f + .035f * (_tier - 1)) * (.70f + .30f * wave));
        }

        private void OnEnable() => Sample(AnimationTime);
        private void OnDisable() { if (Glow != null) Glow.enabled = false; }

        private void OnDestroy()
        {
            if (Glow == null) return;
            if (Application.isPlaying) Destroy(Glow.gameObject); else DestroyImmediate(Glow.gameObject);
        }
    }
}
