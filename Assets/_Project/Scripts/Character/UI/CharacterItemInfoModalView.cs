using System;
using System.Collections;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    public sealed class CharacterItemInfoModalView : MonoBehaviour
    {
        [SerializeField] private RectTransform panel;
        [SerializeField] private CanvasGroup panelCanvasGroup;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private TMP_Text slotText;
        [SerializeField] private TMP_Text descText;
        [SerializeField] private TMP_Text statsText;
        [SerializeField] private Button closeButton;
        [SerializeField] private Button equipToggleButton;
        [SerializeField] private TMP_Text equipToggleLabel;
        [SerializeField] private Button learnRecipeButton;
        [SerializeField] private TMP_Text learnRecipeLabel;
        [SerializeField] private Button salvageButton;
        private Button _promoteTierButton;
        private RectTransform _tierPortrait;
        private Image _tierPortraitIcon;
        private EquipmentTierFrame _tierFrame;

        [Header("Animation")]
        [SerializeField, Min(0.01f)] private float showDuration = 0.18f;
        [SerializeField, Min(0.01f)] private float hideDuration = 0.14f;
        [SerializeField] private float startScale = 0.94f;

        private Coroutine _showRoutine;
        private Coroutine _hideRoutine;
        private ExpeditionItemDialogs _expeditionDialog;
        public float HideDuration => hideDuration;

        public RectTransform PanelRect => panel != null ? panel : transform as RectTransform;

        private void Awake()
        {
            EnsureDefaults();
            HideImmediate();
        }

        public void Bind(Action onClose, Action onEquipToggle, Action onLearnRecipe = null, Action onPromoteTier = null)
        {
            EnsureDefaults();
            if (closeButton != null)
            {
                closeButton.onClick.RemoveAllListeners();
                if (onClose != null) closeButton.onClick.AddListener(() => onClose());
            }

            if (equipToggleButton != null)
            {
                equipToggleButton.onClick.RemoveAllListeners();
                if (onEquipToggle != null) equipToggleButton.onClick.AddListener(() => onEquipToggle());
            }

            if (learnRecipeButton != null)
            {
                learnRecipeButton.onClick.RemoveAllListeners();
                if (onLearnRecipe != null) learnRecipeButton.onClick.AddListener(() => onLearnRecipe());
            }
            if (onPromoteTier != null)
            {
                EnsurePromotionButton();
                _promoteTierButton.onClick.RemoveAllListeners();
                _promoteTierButton.onClick.AddListener(() => onPromoteTier());
            }
        }

        public void ShowCentered()
        {
            EnsureDefaults();
            gameObject.SetActive(true);
            PositionPromotionButton();
            if (!Application.isPlaying)
            {
                panelCanvasGroup.alpha = 1f;
                PanelRect.localScale = Vector3.one;
                return;
            }
            if (_showRoutine != null) StopCoroutine(_showRoutine);
            if (_hideRoutine != null) StopCoroutine(_hideRoutine);
            _showRoutine = StartCoroutine(ShowRoutine());
        }

        public void HideAnimated()
        {
            if (!gameObject.activeSelf) return;
            if (_showRoutine != null) StopCoroutine(_showRoutine);
            if (_hideRoutine != null) StopCoroutine(_hideRoutine);
            _hideRoutine = StartCoroutine(HideRoutine());
        }

        public void HideImmediate()
        {
            if (_showRoutine != null)
            {
                StopCoroutine(_showRoutine);
                _showRoutine = null;
            }
            if (_hideRoutine != null)
            {
                StopCoroutine(_hideRoutine);
                _hideRoutine = null;
            }

            if (panelCanvasGroup != null) panelCanvasGroup.alpha = 0f;
            if (PanelRect != null) PanelRect.localScale = Vector3.one * startScale;
            gameObject.SetActive(false);
        }

        public void SetTitle(string value, Color? color = null)
        {
            if (titleText == null) return;
            titleText.text = value ?? string.Empty;
            if (color.HasValue) titleText.color = color.Value;
        }

        public void SetTierPresentation(ItemDefinition item, Sprite icon)
        {
            if (_expeditionDialog == null) return;
            var visible = EquipmentTierFrame.Supports(item) && icon != null;
            if (visible && _tierPortrait == null)
            {
                _tierPortrait = ExpeditionUi.Rect(PanelRect, "TierPortrait", .06f, .832f, .196f, .975f);
                var well = ExpeditionUi.Panel(_tierPortrait, "PortraitWell", 0, 0, 1, 1, new Color32(19, 29, 29, 255));
                well.raycastTarget = false;
                var aspect = well.gameObject.AddComponent<AspectRatioFitter>();
                aspect.aspectRatio = 1;
                aspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
                _tierPortraitIcon = ExpeditionUi.Fill(well.transform, "Item", .085f, .085f, .915f, .915f, Color.white);
                _tierPortraitIcon.preserveAspect = true;
            }
            if (_tierPortrait != null)
            {
                _tierPortrait.gameObject.SetActive(visible);
                if (visible)
                {
                    _tierPortraitIcon.sprite = icon;
                    EquipmentTierFrame.Present(_tierPortraitIcon.transform.parent, item, ref _tierFrame);
                }
            }
            ExpeditionUi.SetRect(titleText.rectTransform, HeaderLeft, .9f, .82f, .975f);
        }

        private float HeaderLeft => _tierPortrait != null && _tierPortrait.gameObject.activeSelf ? .209f : .06f;

        public void SetSlot(string value)
        {
            if (slotText != null) slotText.text = value ?? string.Empty;
        }

        public void SetDescription(string value)
        {
            EnsureDescText();
            var has = !string.IsNullOrWhiteSpace(value);
            if (descText != null)
            {
                descText.gameObject.SetActive(has);
                descText.text = has ? value.Trim() : string.Empty;
            }
            AdjustStatsAnchorsForDesc(has);
        }

        public void SetStats(string value)
        {
            if (statsText != null) statsText.text = value ?? string.Empty;
            if (_expeditionDialog != null) _expeditionDialog.RefreshContent();
        }

        public void SetStatsCaption(string value)
        {
            EnsureDefaults();
            if (_expeditionDialog != null) _expeditionDialog.SetStatsCaption(value);
        }

        public void SetPromotionButton(bool visible)
        {
            if (_promoteTierButton != null) _promoteTierButton.gameObject.SetActive(visible);
            if (slotText == null || _expeditionDialog == null) return;
            ExpeditionUi.SetRect(slotText.rectTransform, HeaderLeft, .83f, visible ? .69f : .94f, .895f);
            PositionPromotionButton();
        }

        private void PositionPromotionButton()
        {
            if (slotText == null || _expeditionDialog == null || _promoteTierButton == null ||
                !_promoteTierButton.gameObject.activeSelf) return;

            var label = slotText.rectTransform;
            var panelWidth = PanelRect.rect.width;
            var fittedWidth = Mathf.Min(slotText.preferredWidth, label.rect.width);
            var left = label.anchorMin.x + (panelWidth > 0 ? fittedWidth / panelWidth : 0);
            ExpeditionUi.SetRect((RectTransform)_promoteTierButton.transform, left, .823f, left + .102f, .902f);
        }

        private void EnsurePromotionButton()
        {
            if (_promoteTierButton != null) return;
            var hit = ExpeditionUi.Fill(PanelRect, "PromoteTierButton", .827f, .818f, .951f, .9f, Color.clear);
            hit.raycastTarget = true;
            hit.canvasRenderer.cullTransparentMesh = false;
            _promoteTierButton = hit.gameObject.AddComponent<Button>();
            _promoteTierButton.targetGraphic = CharacterTierPromotionArrow.Build(hit.transform);
            hit.gameObject.SetActive(false);
        }

        public void SetEquipButton(bool visible, bool interactable, string text)
        {
            if (equipToggleButton != null) equipToggleButton.gameObject.SetActive(visible);
            if (equipToggleButton != null) equipToggleButton.interactable = interactable;
            if (equipToggleLabel != null) equipToggleLabel.text = text ?? string.Empty;
        }

        public void SetLearnRecipeButton(bool visible, bool interactable, string text)
        {
            if (learnRecipeButton != null) learnRecipeButton.gameObject.SetActive(visible);
            if (learnRecipeButton != null) learnRecipeButton.interactable = interactable;
            if (learnRecipeLabel != null) learnRecipeLabel.text = text ?? string.Empty;
            else if (learnRecipeButton != null)
            {
                var t = learnRecipeButton.GetComponentInChildren<TMP_Text>(true);
                if (t != null) t.text = text ?? string.Empty;
            }
        }

        public bool ContainsScreenPoint(Vector2 screenPoint, Camera eventCamera)
        {
            var rect = PanelRect;
            return rect != null && RectTransformUtility.RectangleContainsScreenPoint(rect, screenPoint, eventCamera);
        }

        private IEnumerator ShowRoutine()
        {
            var rect = PanelRect;
            if (panelCanvasGroup == null || rect == null)
            {
                yield break;
            }

            var t = 0f;
            panelCanvasGroup.alpha = 0f;
            rect.localScale = Vector3.one * startScale;
            while (t < showDuration)
            {
                t += Time.unscaledDeltaTime;
                var p = Mathf.Clamp01(t / showDuration);
                panelCanvasGroup.alpha = p;
                rect.localScale = Vector3.one * Mathf.Lerp(startScale, 1f, p);
                yield return null;
            }

            panelCanvasGroup.alpha = 1f;
            rect.localScale = Vector3.one;
            _showRoutine = null;
        }

        private IEnumerator HideRoutine()
        {
            var rect = PanelRect;
            if (panelCanvasGroup == null || rect == null)
            {
                gameObject.SetActive(false);
                yield break;
            }

            var t = 0f;
            var startAlpha = panelCanvasGroup.alpha;
            var startScaleValue = rect.localScale.x;
            while (t < hideDuration)
            {
                t += Time.unscaledDeltaTime;
                var p = Mathf.Clamp01(t / hideDuration);
                panelCanvasGroup.alpha = Mathf.Lerp(startAlpha, 0f, p);
                rect.localScale = Vector3.one * Mathf.Lerp(startScaleValue, startScale, p);
                yield return null;
            }

            panelCanvasGroup.alpha = 0f;
            rect.localScale = Vector3.one * startScale;
            gameObject.SetActive(false);
            _hideRoutine = null;
        }

        private void EnsureDefaults()
        {
            if (panel == null) panel = transform as RectTransform;
            if (panelCanvasGroup == null) panelCanvasGroup = ExpeditionItemDialogs.EnsureComponent<CanvasGroup>(gameObject);
            if (titleText == null) titleText = transform.Find("Title")?.GetComponent<TMP_Text>();
            if (slotText == null) slotText = transform.Find("Slot")?.GetComponent<TMP_Text>();
            if (descText == null) descText = transform.Find("Desc")?.GetComponent<TMP_Text>();
            if (statsText == null) statsText = transform.Find("Stats")?.GetComponent<TMP_Text>();
            if (closeButton == null) closeButton = transform.Find("CloseButton")?.GetComponent<Button>();
            if (equipToggleButton == null) equipToggleButton = transform.Find("EquipButton")?.GetComponent<Button>();
            if (equipToggleLabel == null && equipToggleButton != null) equipToggleLabel = equipToggleButton.GetComponentInChildren<TMP_Text>(true);
            if (learnRecipeButton == null) learnRecipeButton = transform.Find("LearnRecipeButton")?.GetComponent<Button>();
            if (learnRecipeLabel == null && learnRecipeButton != null) learnRecipeLabel = learnRecipeButton.GetComponentInChildren<TMP_Text>(true);
            if (salvageButton == null) salvageButton = transform.Find("SalvageButton")?.GetComponent<Button>();

            EnsureLearnRecipeButtonFromPrefabIfMissing();
            EnsureDescText();

            EnsureButtonLabelRaycast(closeButton);
            EnsureButtonLabelRaycast(equipToggleButton);
            EnsureButtonLabelRaycast(learnRecipeButton);
            EnsureButtonLabelRaycast(salvageButton);
            EnsureButtonFx(closeButton);
            EnsureButtonFx(equipToggleButton);
            EnsureButtonFx(learnRecipeButton);
            EnsureButtonFx(salvageButton);
            if (descText != null) descText.richText = true;
            if (statsText != null) statsText.richText = true;

            _expeditionDialog = ExpeditionItemDialogs.ApplyInfo(PanelRect, titleText, slotText, descText, statsText,
                closeButton, equipToggleButton, learnRecipeButton, salvageButton);
            if (salvageButton != null)
            {
                salvageButton.interactable = false;
                salvageButton.gameObject.SetActive(true);
                var label = salvageButton.GetComponentInChildren<TMP_Text>(true);
                if (label != null) label.color = ExpeditionTheme.Muted;
            }
        }

        /// <summary>
        /// Старые префабы без Desc — создаём блок между Slot и Stats.
        /// </summary>
        private void EnsureDescText()
        {
            if (descText != null) return;
            descText = transform.Find("Desc")?.GetComponent<TMP_Text>();
            if (descText != null) return;
            // A procedural fallback may add this component before its labels are constructed.
            if (titleText == null && statsText == null) return;

            var go = new GameObject("Desc", typeof(RectTransform), typeof(TextMeshProUGUI));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.anchorMin = new Vector2(0.06f, 0.58f);
            rt.anchorMax = new Vector2(0.94f, 0.74f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.fontSize = 22;
            tmp.color = new Color(0.78f, 0.80f, 0.88f, 1f);
            tmp.alignment = TextAlignmentOptions.TopLeft;
            tmp.raycastTarget = false;
            tmp.richText = true;
            tmp.fontStyle = FontStyles.Italic;
            tmp.text = string.Empty;
            descText = tmp;

            // Stats мог занимать всю высоту — оставляем место под Desc.
            if (statsText != null)
            {
                var statsRt = statsText.rectTransform;
                if (statsRt.anchorMax.y > 0.57f)
                    statsRt.anchorMax = new Vector2(statsRt.anchorMax.x, 0.56f);
            }

            // Desc между Slot и Stats в иерархии.
            var slot = transform.Find("Slot");
            if (slot != null) rt.SetSiblingIndex(slot.GetSiblingIndex() + 1);
        }

        private void AdjustStatsAnchorsForDesc(bool hasDescription)
        {
            if (_expeditionDialog != null)
            {
                _expeditionDialog.RefreshContent();
                return;
            }
            if (statsText == null) return;
            var statsRt = statsText.rectTransform;
            statsRt.anchorMin = new Vector2(0.06f, 0.22f);
            statsRt.anchorMax = new Vector2(0.94f, hasDescription ? 0.56f : 0.74f);
        }

        /// <summary>
        /// Старые префабы (CharacterUiPrefabCreator) имели только Equip + «Разобрать» без LearnRecipeButton —
        /// кнопка «Изучить» не находилась и не показывалась.
        /// </summary>
        private void EnsureLearnRecipeButtonFromPrefabIfMissing()
        {
            if (learnRecipeButton != null) return;
            var equip = transform.Find("EquipButton")?.GetComponent<Button>();
            var salvage = transform.Find("SalvageButton")?.GetComponent<Button>();
            if (equip == null || salvage == null) return;

            var go = Instantiate(equip.gameObject, equip.transform.parent);
            go.name = "LearnRecipeButton";
            var eqRt = equip.GetComponent<RectTransform>();
            var svRt = salvage.GetComponent<RectTransform>();
            var lrt = go.GetComponent<RectTransform>();
            lrt.anchorMin = new Vector2(0.36f, eqRt.anchorMin.y);
            lrt.anchorMax = new Vector2(0.64f, eqRt.anchorMax.y);
            eqRt.anchorMin = new Vector2(0.06f, eqRt.anchorMin.y);
            eqRt.anchorMax = new Vector2(0.34f, eqRt.anchorMax.y);
            svRt.anchorMin = new Vector2(0.66f, svRt.anchorMin.y);
            svRt.anchorMax = new Vector2(0.94f, svRt.anchorMax.y);

            var t = go.GetComponentInChildren<TMP_Text>(true);
            if (t != null) t.text = "Изучить";

            learnRecipeButton = go.GetComponent<Button>();
            learnRecipeLabel = t;
        }

        private static void EnsureButtonLabelRaycast(Button button)
        {
            if (button == null) return;
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.raycastTarget = false;
        }

        private static void EnsureButtonFx(Button button)
        {
            if (button == null) return;
            if (button.GetComponent<CharacterModalButtonFx>() == null)
                button.gameObject.AddComponent<CharacterModalButtonFx>();
        }
    }
}

