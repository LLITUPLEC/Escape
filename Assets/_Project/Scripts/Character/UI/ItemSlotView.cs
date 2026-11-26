using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    public sealed class ItemSlotView : MonoBehaviour
    {
        [Tooltip("Индекс ячейки сундука 0..49. Если ≥0, порядок привязки к duel_character.inventory идёт по этому полю, а не по порядку детей.")]
        [SerializeField] private int inventorySlotIndex = -1;

        [Header("Wiring")]
        [SerializeField] private Image background;
        [SerializeField] private Image icon;
        [SerializeField] private TMP_Text stackLabel;
        private EquipmentTierFrame _tierFrame;
        private bool _heroEquipment;

        private void Awake()
        {
            EnsureStackLabel();
        }

        /// <summary>Создаёт подпись стека, если в префабе не назначена (иначе SetStackCount молчит).</summary>
        private void EnsureStackLabel()
        {
            if (stackLabel != null) return;
            var t = transform.Find("StackLabel");
            if (t != null) stackLabel = t.GetComponent<TMP_Text>();
            if (stackLabel != null) return;

            var tr = transform as RectTransform;
            var go = new GameObject("StackLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(tr, false);
            rt.anchorMin = new Vector2(0.5f, 0.10f);
            rt.anchorMax = new Vector2(0.88f, 0.30f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.alignment = TextAlignmentOptions.BottomRight;
            tmp.font = Project.UI.ExpeditionTheme.Font;
            tmp.fontSize = tmp.fontSizeMax = 27;
            tmp.fontSizeMin = 21.6f;
            tmp.enableAutoSizing = true;
            tmp.margin = Vector4.zero;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.color = Project.UI.ExpeditionTheme.Ivory;
            tmp.raycastTarget = false;
            stackLabel = tmp;
        }

        public void SetItem(ItemDefinition item, Sprite resolvedIcon = null)
        {
            if (icon != null)
            {
                icon.sprite = resolvedIcon != null ? resolvedIcon : item?.Icon;
                icon.color = Color.white;
                icon.enabled = icon.sprite != null;
            }
            EquipmentItemGlow.Present(icon, item);
            var newFrame = _tierFrame == null;
            EquipmentTierFrame.Present(transform, item, ref _tierFrame, _heroEquipment);
            if (newFrame && _tierFrame != null && icon != null && icon.transform.parent == transform)
                _tierFrame.transform.SetSiblingIndex(icon.transform.GetSiblingIndex() + 1);
        }

        internal void UseHeroEquipmentFrame() => _heroEquipment = true;

        public void SetBackgroundColor(Color color)
        {
            if (background == null) return;
            background.color = color;
        }

        /// <summary>Показывает число при стеке &gt; 1.</summary>
        public void SetStackCount(int amount)
        {
            EnsureStackLabel();
            if (stackLabel == null) return;
            if (amount <= 1)
            {
                stackLabel.gameObject.SetActive(false);
                return;
            }

            stackLabel.gameObject.SetActive(true);
            stackLabel.text = amount > 999 ? "999+" : amount.ToString();
        }

        /// <summary>Для drag/drop: чтобы события шли на фон ячейки, а не на иконку.</summary>
        public void SetIconRaycast(bool raycast)
        {
            if (icon != null) icon.raycastTarget = raycast;
        }

        public void SetBackground(Sprite sprite)
        {
            if (background == null) return;
            background.sprite = sprite;
            background.enabled = sprite != null;
        }

        public void SetInventorySlotIndex(int index) => inventorySlotIndex = index;
        public int InventorySlotIndex => inventorySlotIndex;
    }
}

