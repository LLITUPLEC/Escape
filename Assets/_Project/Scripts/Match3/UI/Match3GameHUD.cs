using System;
using System.Collections;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Match3
{
    /// <summary>Top HUD: whose turn it is and the countdown timer.</summary>
    public sealed class Match3GameHUD : MonoBehaviour
    {
        [SerializeField] public TMP_Text turnText;
        [SerializeField] public TMP_Text roundText;
        [SerializeField] public TMP_Text timerText;
        [Tooltip("Подпись под таймером: «Время на решение» / «Анимация хода»")]
        [SerializeField] public TMP_Text timerPhaseText;
        [SerializeField] public TMP_Text extraTurnText;
        [Tooltip("«Спуск»: баннер last-turn наверху экрана")]
        [SerializeField] public TMP_Text raceLastTurnText;
        [Tooltip("«Спуск»: бонус маны чуть выше секундомера")]
        [SerializeField] public TMP_Text raceManaBonusText;
        [Tooltip("«Спуск»: постоянная подпись цели маны")]
        [SerializeField] public TMP_Text raceGoalText;

        [SerializeField] public Button affixButton;
        [SerializeField] public Image affixButtonIconImage;
        [SerializeField] public TMP_Text affixButtonLabel;
        [SerializeField] public RectTransform affixTooltipRoot;
        [SerializeField] public TMP_Text affixTooltipText;
        [SerializeField] public Button affixTooltipCloseButton;

        [SerializeField] public TMP_Text affixIconText;   // Legacy.
        [SerializeField] public TMP_Text affixEffectText; // Legacy.

        private Coroutine _extraTurnRoutine;
        private Canvas _affixTooltipCanvas;
        private TMP_Text _affixTooltipTitle;
        private TMP_Text _affixBadgeTitle;
        private Button _testBoostButton;
        public bool ShowsPvpAffix => _affixBadgeTitle != null && _affixBadgeTitle.gameObject.activeSelf;
        internal RectTransform TestBoostRect => _testBoostButton != null ? _testBoostButton.transform as RectTransform : null;

        private float _timerFontSizeBase = 26f;
        private Color _timerNeutralColor = Color.white;
        private bool _expeditionStyle;
        private bool _moveResolving;
        private TMP_Text _compactTurnSeparator;
        private TMP_Text _arenaStageText;
        private int _roundNumber;
        public int RoundNumber => _roundNumber;

        public void UseExpeditionStyle()
        {
            _expeditionStyle = true;
            EnsureRoundText();
            _timerFontSizeBase = 52f;
            _timerNeutralColor = Project.UI.ExpeditionTheme.Amber;
            if (turnText != null) SetTurn(turnText.text);
            if (timerText != null) timerText.text = CompactTimerText(timerText.text);
            ApplyAffixTooltipChrome();
            LayoutAffixTooltip();
            ApplyCompactPhaseVisibility();
        }

        public void SetTournamentStage(string round)
        {
            var stage = round switch
            {
                "qf" => "1/4 финала",
                "sf" => "Полуфинал",
                "final" => "Финал",
                _ => string.Empty
            };
            if (_arenaStageText == null)
            {
                if (stage.Length == 0) return;
                EnsureRoundText();
                _arenaStageText = ExpeditionUi.Text(transform, "ArenaStageText", "", 20, .05f, .80f, .53f, .99f,
                    TextAlignmentOptions.Center);
                _arenaStageText.color = ExpeditionTheme.Amber;
                _arenaStageText.fontStyle = FontStyles.Bold;
                _arenaStageText.margin = Vector4.zero;
                _arenaStageText.textWrappingMode = TextWrappingModes.NoWrap;
                _arenaStageText.enableAutoSizing = true;
                _arenaStageText.fontSizeMin = 13;
                _arenaStageText.fontSizeMax = 20;
            }

            var showStage = stage.Length > 0;
            if (_expeditionStyle)
            {
                var rect = roundText.rectTransform;
                rect.anchorMin = new Vector2(showStage ? .53f : .05f, rect.anchorMin.y);
            }
            _arenaStageText.text = stage;
            _arenaStageText.gameObject.SetActive(showStage);
        }

        private void EnsureRoundText()
        {
            if (roundText != null) return;
            roundText = transform.Find("RoundText")?.GetComponent<TMP_Text>();
            if (roundText == null)
                roundText = ExpeditionUi.Text(transform, "RoundText", "", 20, .05f, .80f, .95f, .99f, TextAlignmentOptions.Center);
            roundText.color = ExpeditionTheme.Amber;
            roundText.raycastTarget = false;
            RefreshRoundText();
        }

        public void ResetRoundNumber()
        {
            _roundNumber = 0;
            RefreshRoundText();
        }

        public void SetRoundNumber(int number)
        {
            // The server owns the count. Repeated/reordered checkpoints and legacy
            // zero fields cannot rewind a round already displayed in this match.
            if (number < 1) return;
            _roundNumber = Mathf.Max(_roundNumber, number);
            EnsureRoundText();
            RefreshRoundText();
        }

        private void RefreshRoundText()
        {
            if (roundText == null) return;
            roundText.text = _roundNumber > 0 ? _roundNumber + " ход" : string.Empty;
            roundText.gameObject.SetActive(_roundNumber > 0);
        }

        public void BindCompactTurnSeparator(TMP_Text separator)
        {
            _compactTurnSeparator = separator;
            ApplyCompactPhaseVisibility();
        }

        private static string CompactTimerText(string text) => int.TryParse(text, out _) ? text + " сек" : text;

        private void ApplyCompactPhaseVisibility()
        {
            if (!_expeditionStyle) return;
            if (turnText != null) turnText.gameObject.SetActive(!_moveResolving);
            if (timerText != null) timerText.gameObject.SetActive(!_moveResolving);
            if (_compactTurnSeparator != null) _compactTurnSeparator.gameObject.SetActive(!_moveResolving);
            if (timerPhaseText != null) timerPhaseText.gameObject.SetActive(_moveResolving);
        }

        private static readonly Color TimerGreen = new Color(0.22f, 0.88f, 0.42f, 1f);
        private static readonly Color TimerOrange = new Color(1f, 0.52f, 0.12f, 1f);
        private static readonly Color TimerOrangeDeep = new Color(1f, 0.34f, 0.10f, 1f);
        private static readonly Color TimerRed = new Color(0.93f, 0.16f, 0.14f, 1f);

        private const float TimerStressScaleMax = 2.12f;

        private void Awake()
        {
            ResolveReferences();
            EnsureExtraTurnText();
            EnsureRaceBanners();
            EnsureAffixUi();
        }

        private void ResolveReferences()
        {
            turnText ??= transform.Find("TurnText")?.GetComponent<TMP_Text>();
            timerText ??= transform.Find("TimerText")?.GetComponent<TMP_Text>();
            timerPhaseText ??= transform.Find("TimerPhaseText")?.GetComponent<TMP_Text>();
            extraTurnText ??= transform.Find("ExtraTurnText")?.GetComponent<TMP_Text>();
            raceLastTurnText ??= transform.Find("RaceLastTurnText")?.GetComponent<TMP_Text>();
            raceManaBonusText ??= transform.Find("RaceManaBonusText")?.GetComponent<TMP_Text>();
            raceGoalText ??= transform.Find("RaceGoalText")?.GetComponent<TMP_Text>();

            affixButton ??= transform.Find("AffixButton")?.GetComponent<Button>();
            affixButtonIconImage ??= transform.Find("AffixButton/Icon")?.GetComponent<Image>();
            affixButtonLabel ??= transform.Find("AffixButton/Label")?.GetComponent<TMP_Text>();
            affixTooltipRoot ??= transform.Find("AffixTooltip") as RectTransform;
            affixTooltipText ??= transform.Find("AffixTooltip/Text")?.GetComponent<TMP_Text>();
            affixTooltipCloseButton ??= transform.Find("AffixTooltip/Close")?.GetComponent<Button>();

            affixIconText ??= transform.Find("AffixIconText")?.GetComponent<TMP_Text>();
            affixEffectText ??= transform.Find("AffixEffectText")?.GetComponent<TMP_Text>();

            CacheTimerStyleBaseline();
        }

        private void CacheTimerStyleBaseline()
        {
            if (timerText == null) return;
            _timerFontSizeBase = timerText.fontSize;
            _timerNeutralColor = timerText.color;
        }

        private void EnsureExtraTurnText()
        {
            if (extraTurnText != null) return;

            var go = new GameObject("ExtraTurnText");
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.anchorMin = new Vector2(0f, -0.35f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;

            extraTurnText = go.AddComponent<TextMeshProUGUI>();
            extraTurnText.font = TMP_Settings.defaultFontAsset;
            extraTurnText.fontSize = 22;
            extraTurnText.alignment = TextAlignmentOptions.Center;
            extraTurnText.text = string.Empty;
            extraTurnText.gameObject.SetActive(false);
        }

        private void EnsureRaceBanners()
        {
            if (raceLastTurnText == null)
            {
                var go = new GameObject("RaceLastTurnText", typeof(RectTransform));
                var rt = go.GetComponent<RectTransform>();
                // Наверх экрана относительно HUD-полосы.
                var parent = transform.parent != null ? transform.parent : transform;
                rt.SetParent(parent, false);
                rt.anchorMin = new Vector2(0.05f, 0.92f);
                rt.anchorMax = new Vector2(0.95f, 0.99f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                raceLastTurnText = go.AddComponent<TextMeshProUGUI>();
                raceLastTurnText.font = TMP_Settings.defaultFontAsset;
                raceLastTurnText.fontSize = 30;
                raceLastTurnText.fontStyle = FontStyles.Bold;
                raceLastTurnText.alignment = TextAlignmentOptions.Center;
                raceLastTurnText.color = new Color(1f, 0.82f, 0.28f, 1f);
                raceLastTurnText.outlineWidth = 0.22f;
                raceLastTurnText.outlineColor = new Color32(0, 0, 0, 220);
                raceLastTurnText.raycastTarget = false;
                raceLastTurnText.text = string.Empty;
                go.SetActive(false);
            }

            if (raceManaBonusText == null)
            {
                var go = new GameObject("RaceManaBonusText", typeof(RectTransform));
                var rt = go.GetComponent<RectTransform>();
                var parent = timerText != null && timerText.transform.parent != null
                    ? timerText.transform.parent
                    : transform;
                rt.SetParent(parent, false);
                ApplyRaceManaBonusLayout(rt);

                raceManaBonusText = go.AddComponent<TextMeshProUGUI>();
                raceManaBonusText.font = TMP_Settings.defaultFontAsset;
                raceManaBonusText.fontStyle = FontStyles.Bold;
                raceManaBonusText.alignment = TextAlignmentOptions.Center;
                raceManaBonusText.color = new Color(0.45f, 0.9f, 1f, 1f);
                raceManaBonusText.outlineWidth = 0.18f;
                raceManaBonusText.outlineColor = new Color32(0, 0, 0, 210);
                raceManaBonusText.raycastTarget = false;
                raceManaBonusText.enableAutoSizing = true;
                raceManaBonusText.fontSizeMin = 18f;
                raceManaBonusText.fontSizeMax = _expeditionStyle ? 25f : 72f;
                raceManaBonusText.text = string.Empty;
                go.SetActive(false);
            }
            else
            {
                ApplyRaceManaBonusLayout(raceManaBonusText.rectTransform);
                raceManaBonusText.enableAutoSizing = true;
                raceManaBonusText.fontSizeMin = 18f;
                raceManaBonusText.fontSizeMax = _expeditionStyle ? 25f : 72f;
                raceManaBonusText.alignment = TextAlignmentOptions.Center;
            }

            if (raceGoalText == null)
                raceGoalText = FindOrCreateRaceGoalText();

            ApplyRaceGoalTextLayout(raceGoalText);
        }

        public void SetRaceGoalBanner(bool show, string text)
        {
            EnsureRaceBanners();
            if (raceGoalText == null) return;
            ApplyRaceGoalTextLayout(raceGoalText);
            if (!show || string.IsNullOrWhiteSpace(text))
            {
                raceGoalText.text = string.Empty;
                raceGoalText.gameObject.SetActive(false);
                return;
            }
            raceGoalText.text = text;
            raceGoalText.gameObject.SetActive(true);
        }

        private TMP_Text FindOrCreateRaceGoalText()
        {
            var canvasTr = ResolveMatchCanvasTransform();
            if (canvasTr == null) return null;

            // Уже на нужном Canvas.
            var existing = canvasTr.Find("RaceGoalText");
            // Старый баг: мог оказаться в корне сцены или под BoardCol.
            if (existing == null && transform.parent != null)
                existing = transform.parent.Find("RaceGoalText");
            if (existing == null)
            {
                var scene = gameObject.scene;
                if (scene.IsValid())
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        if (root != null && root.name == "RaceGoalText")
                        {
                            existing = root.transform;
                            break;
                        }
                    }
                }
            }
            if (existing == null)
            {
                foreach (var t in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (t != null && t.name == "RaceGoalText" && t.GetComponent<TMP_Text>() != null)
                    {
                        existing = t;
                        break;
                    }
                }
            }

            TMP_Text label = existing != null ? existing.GetComponent<TMP_Text>() : null;
            if (label == null)
            {
                var go = new GameObject("RaceGoalText", typeof(RectTransform));
                go.transform.SetParent(canvasTr, false);
                label = go.AddComponent<TextMeshProUGUI>();
                label.font = TMP_Settings.defaultFontAsset;
                label.fontSize = 40;
                label.fontStyle = FontStyles.Bold;
                label.alignment = TextAlignmentOptions.Center;
                label.color = new Color(0.92f, 0.95f, 1f, 1f);
                label.outlineWidth = 0.18f;
                label.outlineColor = new Color32(0, 0, 0, 210);
                label.raycastTarget = false;
                label.text = string.Empty;
                go.SetActive(false);
            }

            return label;
        }

        private Transform ResolveMatchCanvasTransform()
        {
            // Нужен Canvas под DuelMatch3Manager (с Bg), не Overlay-canvas инвайтов и т.п.
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null && canvas.transform.Find("Bg") != null)
                return canvas.transform;

            var t = transform;
            while (t != null)
            {
                var c = t.GetComponent<Canvas>();
                if (c != null && t.Find("Bg") != null)
                    return t;
                t = t.parent;
            }

            // Fallback: любой Canvas с Bg в сцене матча.
            foreach (var c in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (c != null && c.transform.Find("Bg") != null)
                    return c.transform;
            }

            return canvas != null ? canvas.transform : null;
        }

        /// <summary>
        /// DuelMatch3Manager/Canvas → сразу под Bg (второй child); top-stretch, Pos Y = -50.
        /// </summary>
        private void ApplyRaceGoalTextLayout(TMP_Text label)
        {
            if (label == null) return;
            if (_expeditionStyle)
            {
                ExpeditionBattleLayout.LayoutRaceBanner(label, false);
                return;
            }
            var rt = label.rectTransform;
            var canvasTr = ResolveMatchCanvasTransform();
            if (canvasTr == null) return;

            if (rt.parent != canvasTr)
                rt.SetParent(canvasTr, false);

            var bg = canvasTr.Find("Bg");
            if (bg != null)
                rt.SetSiblingIndex(bg.GetSiblingIndex() + 1);
            else
                rt.SetSiblingIndex(Mathf.Min(1, canvasTr.childCount - 1));

            // top-stretch, Pos Y = -70
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -70f);
            rt.sizeDelta = new Vector2(0f, 48f);
            label.fontSize = 40;
            label.enableAutoSizing = false;
        }

        private static void ApplyRaceManaBonusLayout(RectTransform rt)
        {
            if (rt == null) return;
            if (rt.GetComponentInParent<ExpeditionBattleLayout>() != null)
            {
                ExpeditionBattleLayout.LayoutRaceBonus(rt);
                return;
            }
            // middle-stretch, height 50, Pos Y 100, left 10
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(10f, 100f);
            rt.sizeDelta = new Vector2(-10f, 50f);
        }

        public void SetRaceLastTurnBanner(bool show, string text)
        {
            EnsureRaceBanners();
            if (raceLastTurnText == null) return;
            if (!show || string.IsNullOrWhiteSpace(text))
            {
                raceLastTurnText.text = string.Empty;
                raceLastTurnText.gameObject.SetActive(false);
                return;
            }
            raceLastTurnText.text = text;
            raceLastTurnText.gameObject.SetActive(true);
            raceLastTurnText.transform.SetAsLastSibling();
        }

        public void SetRaceManaBonusBanner(bool show, string text)
        {
            EnsureRaceBanners();
            if (raceManaBonusText == null) return;
            if (!show || string.IsNullOrWhiteSpace(text))
            {
                raceManaBonusText.text = string.Empty;
                raceManaBonusText.gameObject.SetActive(false);
                return;
            }
            ApplyRaceManaBonusLayout(raceManaBonusText.rectTransform);
            raceManaBonusText.enableAutoSizing = true;
            raceManaBonusText.fontSizeMin = 18f;
            raceManaBonusText.fontSizeMax = _expeditionStyle ? 25f : 72f;
            raceManaBonusText.text = text;
            raceManaBonusText.gameObject.SetActive(true);
        }

        private void EnsureAffixUi()
        {
            if (affixIconText != null) affixIconText.gameObject.SetActive(false);
            if (affixEffectText != null) affixEffectText.gameObject.SetActive(false);

            if (affixButton == null)
            {
                var btnGo = new GameObject("AffixButton", typeof(RectTransform), typeof(Image), typeof(Button));
                var btnRt = btnGo.GetComponent<RectTransform>();
                btnRt.SetParent(transform, false);
                btnRt.anchorMin = new Vector2(0.82f, 0.14f);
                btnRt.anchorMax = new Vector2(0.90f, 0.86f);
                btnRt.offsetMin = Vector2.zero;
                btnRt.offsetMax = Vector2.zero;
                var bg = btnGo.GetComponent<Image>();
                bg.color = new Color(0.14f, 0.17f, 0.24f, 0.96f);
                affixButton = btnGo.GetComponent<Button>();
            }

            if (affixButtonIconImage == null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                var iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.SetParent(affixButton.transform, false);
                iconRt.anchorMin = new Vector2(0.10f, 0.10f);
                iconRt.anchorMax = new Vector2(0.90f, 0.90f);
                iconRt.offsetMin = Vector2.zero;
                iconRt.offsetMax = Vector2.zero;
                affixButtonIconImage = iconGo.GetComponent<Image>();
                affixButtonIconImage.preserveAspect = true;
                affixButtonIconImage.raycastTarget = false;
                affixButtonIconImage.color = new Color(1f, 1f, 1f, 0f);
            }

            if (affixButtonLabel == null)
            {
                var txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                var txtRt = txtGo.GetComponent<RectTransform>();
                txtRt.SetParent(affixButton.transform, false);
                txtRt.anchorMin = Vector2.zero;
                txtRt.anchorMax = Vector2.one;
                txtRt.offsetMin = Vector2.zero;
                txtRt.offsetMax = Vector2.zero;
                affixButtonLabel = txtGo.GetComponent<TextMeshProUGUI>();
                affixButtonLabel.font = TMP_Settings.defaultFontAsset;
                affixButtonLabel.fontSize = 20;
                affixButtonLabel.alignment = TextAlignmentOptions.Center;
                affixButtonLabel.text = string.Empty;
                affixButtonLabel.raycastTarget = false;
            }

            if (affixTooltipRoot == null)
            {
                var tipGo = new GameObject("AffixTooltip", typeof(RectTransform), typeof(Image));
                affixTooltipRoot = tipGo.GetComponent<RectTransform>();
                affixTooltipRoot.SetParent(transform, false);
                ApplyAffixTooltipTopStretch(affixTooltipRoot, height: 120f);
                tipGo.GetComponent<Image>().color = new Color(0x3e / 255f, 0x73 / 255f, 0xdd / 255f, 0.96f);
            }

            if (affixTooltipText == null)
            {
                var txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
                var txtRt = txtGo.GetComponent<RectTransform>();
                txtRt.SetParent(affixTooltipRoot, false);
                txtRt.anchorMin = new Vector2(0.06f, 0.06f);
                txtRt.anchorMax = new Vector2(0.88f, 0.94f);
                txtRt.offsetMin = Vector2.zero;
                txtRt.offsetMax = Vector2.zero;
                affixTooltipText = txtGo.GetComponent<TextMeshProUGUI>();
                affixTooltipText.font = TMP_Settings.defaultFontAsset;
                affixTooltipText.fontSize = 30;
                affixTooltipText.alignment = TextAlignmentOptions.TopLeft;
                affixTooltipText.text = string.Empty;
                affixTooltipText.textWrappingMode = TextWrappingModes.Normal;
                affixTooltipText.overflowMode = TextOverflowModes.Overflow;
            }

            if (affixTooltipCloseButton == null)
            {
                var closeGo = new GameObject("Close", typeof(RectTransform), typeof(Image), typeof(Button));
                var closeRt = closeGo.GetComponent<RectTransform>();
                closeRt.SetParent(affixTooltipRoot, false);
                closeRt.anchorMin = new Vector2(0.90f, 0.82f);
                closeRt.anchorMax = new Vector2(0.98f, 0.98f);
                closeRt.offsetMin = Vector2.zero;
                closeRt.offsetMax = Vector2.zero;
                var closeImg = closeGo.GetComponent<Image>();
                closeImg.color = new Color(0.45f, 0.18f, 0.18f, 0.96f);
                closeImg.raycastTarget = true;
                affixTooltipCloseButton = closeGo.GetComponent<Button>();
                affixTooltipCloseButton.targetGraphic = closeImg;

                var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                var labelRt = labelGo.GetComponent<RectTransform>();
                labelRt.SetParent(closeGo.transform, false);
                labelRt.anchorMin = Vector2.zero;
                labelRt.anchorMax = Vector2.one;
                labelRt.offsetMin = Vector2.zero;
                labelRt.offsetMax = Vector2.zero;
                var label = labelGo.GetComponent<TextMeshProUGUI>();
                label.font = TMP_Settings.defaultFontAsset;
                label.fontSize = 16;
                label.alignment = TextAlignmentOptions.Center;
                label.text = "x";
                label.raycastTarget = false;
            }

            ApplyAffixTooltipChrome();
            EnsureAffixTooltipOnTop();

            affixTooltipRoot.gameObject.SetActive(false);
            affixButton.onClick.RemoveAllListeners();
            affixButton.onClick.AddListener(OnAffixButtonClicked);
            WireAffixTooltipCloseButton();
            affixButton.gameObject.SetActive(false);
        }

        private void OnAffixButtonClicked()
        {
            if (affixTooltipRoot == null) return;
            var show = !affixTooltipRoot.gameObject.activeSelf;
            affixTooltipRoot.gameObject.SetActive(show);
            if (show)
            {
                EnsureAffixTooltipOnTop();
                LayoutAffixTooltip();
            }
        }

        private void EnsureAffixTooltipOnTop()
        {
            if (affixTooltipRoot == null) return;
            affixTooltipRoot.SetAsLastSibling();
            if (_affixTooltipCanvas == null)
                _affixTooltipCanvas = affixTooltipRoot.GetComponent<Canvas>();
            if (_affixTooltipCanvas == null)
            {
                _affixTooltipCanvas = affixTooltipRoot.gameObject.AddComponent<Canvas>();
                _affixTooltipCanvas.overrideSorting = true;
                _affixTooltipCanvas.sortingOrder = 32000;
            }
            else
            {
                _affixTooltipCanvas.overrideSorting = true;
                _affixTooltipCanvas.sortingOrder = 32000;
            }
            if (affixTooltipRoot.GetComponent<GraphicRaycaster>() == null)
                affixTooltipRoot.gameObject.AddComponent<GraphicRaycaster>();
        }

        private void WireAffixTooltipCloseButton()
        {
            if (affixTooltipCloseButton == null) return;
            affixTooltipCloseButton.onClick.RemoveAllListeners();
            affixTooltipCloseButton.onClick.AddListener(CloseAffixTooltip);
        }

        private void CloseAffixTooltip()
        {
            if (affixTooltipRoot != null)
                affixTooltipRoot.gameObject.SetActive(false);
        }

        /// <summary>Unity preset Top-Stretch: anchors (0,1)-(1,1), Left/Right insets, Height.</summary>
        private static void ApplyAffixTooltipTopStretch(RectTransform rt, float height, float left = 16f, float right = 16f, float top = 0f)
        {
            if (rt == null) return;
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.sizeDelta = new Vector2(-(left + right), Mathf.Max(1f, height));
            rt.anchoredPosition = new Vector2((left - right) * 0.5f, -top);
        }

        private void LayoutAffixTooltip()
        {
            if (affixTooltipRoot == null || affixTooltipText == null) return;

            var parent = affixTooltipRoot.parent as RectTransform;
            if (parent == null) return;

            if (_expeditionStyle)
            {
                LayoutExpeditionAffixTooltip(parent);
                return;
            }

            Canvas.ForceUpdateCanvases();

            const float padL = 10f;
            const float padR = 10f;
            const float padTop = 6f;
            const float padBottom = 10f;
            var closeReserve = _expeditionStyle ? 54f : 40f;
            const float panelLeft = 16f;
            const float panelRight = 16f;
            const float panelTop = 0f;

            float parentW = Mathf.Max(1f, parent.rect.width);
            float panelW = Mathf.Max(40f, parentW - panelLeft - panelRight);
            float maxTextW = Mathf.Max(40f, panelW - padL - padR);

            affixTooltipText.fontSize = _expeditionStyle ? 28 : 30;
            var pref = affixTooltipText.GetPreferredValues(affixTooltipText.text, maxTextW, 0f);
            float textH = Mathf.Max(pref.y, 30f);
            float totalH = padTop + closeReserve + textH + padBottom;

            // Только высота под текст; якоря всегда Top-Stretch (не top-custom).
            ApplyAffixTooltipTopStretch(affixTooltipRoot, totalH, panelLeft, panelRight, panelTop);

            var textRt = affixTooltipText.rectTransform;
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = new Vector2(padL, padBottom);
            textRt.offsetMax = new Vector2(-padR, -(padTop + closeReserve));

            if (affixTooltipCloseButton != null)
            {
                var closeRt = affixTooltipCloseButton.GetComponent<RectTransform>();
                closeRt.anchorMin = new Vector2(1f, 1f);
                closeRt.anchorMax = new Vector2(1f, 1f);
                closeRt.pivot = new Vector2(1f, 1f);
                closeRt.sizeDelta = _expeditionStyle ? new Vector2(52f, 48f) : new Vector2(36f, 32f);
                closeRt.anchoredPosition = new Vector2(-6f, -6f);
                affixTooltipCloseButton.transform.SetAsLastSibling();
                if (_expeditionStyle) Project.UI.ExpeditionCloseButton.Apply(affixTooltipCloseButton);
            }
        }

        private void LayoutExpeditionAffixTooltip(RectTransform parent)
        {
            const float inset = 28f;
            const float padding = 26f;
            const float titleHeight = 52f;
            const float gap = 12f;
            var width = Mathf.Max(120, parent.rect.width - inset * 2);
            var textWidth = Mathf.Max(80, width - padding * 2);
            affixTooltipText.fontSize = 28;
            var bodyHeight = Mathf.Max(38, affixTooltipText.GetPreferredValues(affixTooltipText.text, textWidth, 0).y);
            var height = padding * 2 + titleHeight + gap + bodyHeight;
            ApplyAffixTooltipTopStretch(affixTooltipRoot, height, inset, inset, parent.rect.height * .145f);
            var body = affixTooltipText.rectTransform;
            body.anchorMin = Vector2.zero;
            body.anchorMax = Vector2.one;
            body.offsetMin = new Vector2(padding, padding);
            body.offsetMax = new Vector2(-padding, -(padding + titleHeight + gap));
            affixTooltipText.alignment = TextAlignmentOptions.TopLeft;
            affixTooltipText.margin = Vector4.zero;
            if (_affixTooltipTitle != null)
            {
                var title = _affixTooltipTitle.rectTransform;
                title.anchorMin = new Vector2(0, 1);
                title.anchorMax = Vector2.one;
                title.pivot = new Vector2(.5f, 1);
                title.offsetMin = new Vector2(padding, -(padding + titleHeight));
                title.offsetMax = new Vector2(-(padding + 64), -padding);
            }
            if (affixTooltipCloseButton != null)
            {
                var close = (RectTransform)affixTooltipCloseButton.transform;
                close.anchorMin = close.anchorMax = close.pivot = Vector2.one;
                close.sizeDelta = new Vector2(48, 48);
                close.anchoredPosition = new Vector2(-padding, -padding);
                close.SetAsLastSibling();
            }
        }

        private void ApplyAffixTooltipChrome()
        {
            if (affixTooltipRoot == null) return;

            if (_expeditionStyle)
            {
                var battle = GetComponentInParent<ExpeditionBattleLayout>();
                var safe = battle != null ? battle.transform.Find("ExpeditionBattleSafeArea") : null;
                if (safe != null && affixTooltipRoot.parent != safe) affixTooltipRoot.SetParent(safe, false);
                if (_affixTooltipTitle == null)
                {
                    var existing = affixTooltipRoot.Find("ExpeditionAffixTitle");
                    _affixTooltipTitle = existing != null ? existing.GetComponent<TMP_Text>() : null;
                    if (_affixTooltipTitle == null)
                        _affixTooltipTitle = ExpeditionUi.Text(affixTooltipRoot, "ExpeditionAffixTitle", "Аффикс", 32, 0, 0, 1, 1);
                    _affixTooltipTitle.font = ExpeditionTheme.Font;
                    _affixTooltipTitle.color = ExpeditionTheme.Amber;
                    _affixTooltipTitle.alignment = TextAlignmentOptions.MidlineLeft;
                    _affixTooltipTitle.textWrappingMode = TextWrappingModes.NoWrap;
                    _affixTooltipTitle.enableAutoSizing = true;
                    _affixTooltipTitle.fontSizeMin = 24;
                    _affixTooltipTitle.fontSizeMax = 32;
                    _affixTooltipTitle.margin = Vector4.zero;
                }
            }

            if (affixTooltipCloseButton == null)
            {
                foreach (var b in affixTooltipRoot.GetComponentsInChildren<Button>(true))
                {
                    if (b != null && string.Equals(b.gameObject.name, "Close", StringComparison.OrdinalIgnoreCase))
                    {
                        affixTooltipCloseButton = b;
                        break;
                    }
                }
            }

            var bg = affixTooltipRoot.GetComponent<Image>();
            if (bg != null)
            {
                if (_expeditionStyle) Project.UI.ExpeditionUi.StylePanel(bg, Project.UI.ExpeditionTheme.Panel);
                else bg.color = new Color(0x3e / 255f, 0x73 / 255f, 0xdd / 255f, 0.96f);
                bg.raycastTarget = true;
            }

            if (affixTooltipText != null)
            {
                affixTooltipText.fontSize = _expeditionStyle ? 28 : 30;
                if (_expeditionStyle)
                {
                    affixTooltipText.font = Project.UI.ExpeditionTheme.Font;
                    affixTooltipText.color = Project.UI.ExpeditionTheme.Ivory;
                }
                affixTooltipText.raycastTarget = false;
                affixTooltipText.textWrappingMode = TextWrappingModes.Normal;
                affixTooltipText.overflowMode = TextOverflowModes.Overflow;
            }

            if (affixTooltipCloseButton != null)
            {
                if (_expeditionStyle) Project.UI.ExpeditionUi.StyleButton(affixTooltipCloseButton, false, 25);
                affixTooltipCloseButton.interactable = true;
                var closeImg = affixTooltipCloseButton.GetComponent<Image>();
                if (closeImg != null)
                {
                    closeImg.raycastTarget = true;
                    affixTooltipCloseButton.targetGraphic = closeImg;
                }
                var cg = affixTooltipCloseButton.GetComponent<CanvasGroup>();
                if (cg != null)
                {
                    cg.blocksRaycasts = true;
                    cg.interactable = true;
                }
                affixTooltipCloseButton.transform.SetAsLastSibling();
            }
        }

        public void SetTurn(string text)
        {
            if (turnText != null) turnText.text = _expeditionStyle && text != null ? text.TrimEnd('!', '…', '.') : text;
        }

        /// <param name="remainingSeconds">
        /// Секунды до конца хода для градиента и лёгкого увеличения шрифта; &lt; 0 — нейтральный цвет/размер (пусто, «—», нет дедлайна).
        /// </param>
        public void SetTimer(string text, float remainingSeconds = -1f)
        {
            if (timerText == null) return;
            timerText.text = _expeditionStyle ? CompactTimerText(text) : text;
            ApplyTimerCountdownStyle(text, remainingSeconds);
        }

        private void ApplyTimerCountdownStyle(string text, float remainingSeconds)
        {
            if (timerText == null) return;

            var neutral = string.IsNullOrEmpty(text) || text == "—" || remainingSeconds < 0f;
            if (neutral)
            {
                timerText.color = _timerNeutralColor;
                timerText.fontSize = _timerFontSizeBase;
                return;
            }

            var t = Mathf.Max(0f, remainingSeconds);
            Color c;
            if (t >= 30f)
                c = TimerGreen;
            else if (t >= 20f)
            {
                var k = (t - 20f) / 10f;
                c = Color.Lerp(TimerOrange, TimerGreen, k);
            }
            else if (t >= 10f)
            {
                var k = (t - 10f) / 10f;
                c = Color.Lerp(TimerOrangeDeep, TimerOrange, k);
            }
            else
            {
                var k = t / 10f;
                c = Color.Lerp(TimerRed, TimerOrangeDeep, k);
            }

            timerText.color = c;

            if (t < 10f)
            {
                var sizeMul = Mathf.Lerp(_expeditionStyle ? 1.08f : TimerStressScaleMax, 1f, t / 10f);
                timerText.fontSize = _timerFontSizeBase * sizeMul;
            }
            else
                timerText.fontSize = _timerFontSizeBase;
        }

        /// <param name="isMoveResolving">true — идёт откат чужого/своего хода (каскады); false — идёт отсчёт времени на решение.</param>
        public void SetTimerPhase(bool isMoveResolving)
        {
            _moveResolving = isMoveResolving;
            if (timerPhaseText == null) return;
            timerPhaseText.text = isMoveResolving ? "Анимация хода" : "Время на решение";
            ApplyCompactPhaseVisibility();
        }

        public void ShowExtraTurnMessage(string message, Color color, float duration)
        {
            if (extraTurnText == null) return;
            if (_extraTurnRoutine != null) StopCoroutine(_extraTurnRoutine);
            _extraTurnRoutine = StartCoroutine(ShowExtraTurnRoutine(message, color, duration));
        }

        internal void SetTestBoostButton(bool visible, bool interactable, UnityEngine.Events.UnityAction useBoost)
        {
            if (visible && _testBoostButton == null)
            {
                _testBoostButton = ExpeditionUi.Button(transform, "TestBoostButton", "+100 урона\n+20 п.п. крита",
                    .08f, .08f, .24f, .91f, useBoost, true, 20);
                _testBoostButton.gameObject.AddComponent<CanvasGroup>().alpha = .55f;
                var label = _testBoostButton.GetComponentInChildren<TMP_Text>();
                label.enableAutoSizing = true;
                label.fontSizeMin = 13;
                label.fontSizeMax = 20;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.margin = Vector4.zero;
                GetComponentInParent<ExpeditionBattleLayout>()?.RefreshTurnBadgeLayout();
            }
            if (_testBoostButton == null) return;
            _testBoostButton.gameObject.SetActive(visible);
            _testBoostButton.interactable = interactable;
        }

        public void SetAffixInfo(string iconText, string effectText, Sprite iconSprite = null, string visibleTitle = null)
        {
            var has = !string.IsNullOrWhiteSpace(effectText);
            var hasIcon = iconSprite != null;
            if (affixButton != null)
                affixButton.gameObject.SetActive(has);
            if (affixTooltipRoot != null && !has)
                affixTooltipRoot.gameObject.SetActive(false);
            SetAffixBadge(has ? visibleTitle : null);
            if (!has) return;

            if (affixTooltipText != null)
            {
                if (_expeditionStyle)
                {
                    ApplyAffixTooltipChrome();
                    var separator = effectText.IndexOf(':');
                    if (_affixTooltipTitle != null) _affixTooltipTitle.text = separator > 0 ? effectText.Substring(0, separator).Trim() : "Аффикс";
                    affixTooltipText.text = separator > 0 ? effectText.Substring(separator + 1).Trim() : effectText;
                }
                else affixTooltipText.text = effectText;
            }
            EnsureAffixTooltipOnTop();
            LayoutAffixTooltip();
            WireAffixTooltipCloseButton();
            if (affixButtonLabel != null)
            {
                affixButtonLabel.gameObject.SetActive(!hasIcon && !ShowsPvpAffix);
                if (!hasIcon && !ShowsPvpAffix)
                    affixButtonLabel.text = string.IsNullOrWhiteSpace(iconText) ? "?" : iconText;
            }
            if (affixButtonIconImage != null)
            {
                affixButtonIconImage.sprite = iconSprite;
                affixButtonIconImage.color = hasIcon ? Color.white : new Color(1f, 1f, 1f, 0f);
            }
        }

        private void SetAffixBadge(string title)
        {
            if (affixButton == null) return;
            var showTitle = !string.IsNullOrWhiteSpace(title);
            var wasShowingTitle = ShowsPvpAffix;
            if (showTitle && _affixBadgeTitle == null)
            {
                _affixBadgeTitle = ExpeditionUi.Text(affixButton.transform, "AffixName", string.Empty, 23,
                    .05f, .02f, .95f, .38f, TextAlignmentOptions.Center);
                _affixBadgeTitle.color = ExpeditionTheme.Ivory;
                _affixBadgeTitle.fontStyle = FontStyles.Bold;
                _affixBadgeTitle.margin = Vector4.zero;
                _affixBadgeTitle.enableAutoSizing = true;
                _affixBadgeTitle.fontSizeMin = 15;
                _affixBadgeTitle.fontSizeMax = 23;
                _affixBadgeTitle.textWrappingMode = TextWrappingModes.NoWrap;
            }
            if (_affixBadgeTitle != null)
            {
                _affixBadgeTitle.text = title ?? string.Empty;
                _affixBadgeTitle.gameObject.SetActive(showTitle);
            }
            if (wasShowingTitle == showTitle) return;
            if (affixButtonIconImage != null)
                ExpeditionUi.SetRect(affixButtonIconImage.rectTransform, .10f, showTitle ? .41f : .10f, .90f, .95f);
            GetComponentInParent<ExpeditionBattleLayout>()?.RefreshTurnBadgeLayout();
        }

        private IEnumerator ShowExtraTurnRoutine(string message, Color color, float duration)
        {
            extraTurnText.text = message;
            extraTurnText.color = color;
            extraTurnText.gameObject.SetActive(true);
            yield return new WaitForSeconds(Mathf.Max(0.2f, duration));
            extraTurnText.gameObject.SetActive(false);
            _extraTurnRoutine = null;
        }
    }
}
