using System;
using System.Collections.Generic;
using System.Globalization;
using Project.Nakama;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Project.Achievements
{
    /// <summary>The selected medal, its reward and the other stages of the same achievement.</summary>
    [DisallowMultipleComponent]
    public sealed class AchievementStepDetailModal : MonoBehaviour
    {
        private sealed class ChainStepRow
        {
            public Button Button;
            public Image Border, Surface, Icon;
            public TMP_Text Title, Target;
            public RectTransform Chevron;
            public GameObject Check;
        }

        private readonly List<ChainStepRow> _rows = new List<ChainStepRow>();
        private TMP_FontAsset _font;
        private Image _medalIcon;
        private TMP_Text _title, _category, _stage, _condition, _progress;
        private AchievementRewardDisplay _reward;
        private RectTransform _progressFill, _panel, _content, _details;
        private ScrollRect _scroll;
        private Button _close, _claim;
        private AchievementChainDefinition _chain;
        private int _stepIndex = -1;
        private string _accountScope;
        private Action<string, int> _onClaim;
        private GameObject _previousSelection;
        private static readonly string[] Numerals = { "I", "II", "III", "IV", "V" };
        private static readonly Color32[] Rarity = {
            new(228,230,223,255), new(126,196,137,255), new(112,173,243,255),
            new(194,147,242,255), new(233,178,79,255)
        };
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly Color32 Brass = new(157,132,91,255);
        private const float CoverHeight = 191;

        public string ChainId => _chain?.ChainId;
        public int StepIndex => _stepIndex;
        public bool IsVisible => gameObject.activeSelf;

        public static AchievementStepDetailModal Ensure(Transform parent, TMP_FontAsset font)
        {
            if (parent == null) return null;
            var existing = parent.GetComponentInChildren<AchievementStepDetailModal>(true);
            if (existing != null) return existing;
            var root = ExpeditionUi.Rect(parent, "AchievementStepDetailModal", 0, 0, 1, 1);
            root.gameObject.SetActive(false);
            var modal = root.gameObject.AddComponent<AchievementStepDetailModal>();
            modal._font = AchievementUiFontLoader.Resolve(font);
            modal.Build();
            return modal;
        }

        public void Show(AchievementChainDefinition chain, int stepIndex, Sprite icon, Action<string, int> onClaim)
        {
            if (!ValidStep(chain, stepIndex)) return;
            if (!IsVisible) _previousSelection = EventSystem.current?.currentSelectedGameObject;
            _accountScope = LocalAccountCacheScope.Current;
            _chain = chain;
            _stepIndex = stepIndex;
            _onClaim = onClaim;
            BindIcon(icon);
            transform.SetAsLastSibling();
            gameObject.SetActive(true);
            Render();
            _scroll.verticalNormalizedPosition = 1;
            RevealSelectedRow();
            if (Application.isPlaying) _close.Select();
        }

        public void Refresh(AchievementChainDefinition chain, Sprite icon)
        {
            if (!IsVisible) return;
            if (!ValidStep(chain, _stepIndex) || !string.Equals(ChainId, chain.ChainId, StringComparison.Ordinal)
                || !IsCurrentAccount())
            {
                Hide();
                return;
            }

            _chain = chain;
            BindIcon(icon);
            Render();
        }

        public void Hide()
        {
            if (!IsVisible) return;
            var events = EventSystem.current;
            var selected = events?.currentSelectedGameObject;
            var restoreSelection = selected != null && selected.transform.IsChildOf(transform);
            gameObject.SetActive(false);
            if (restoreSelection)
                events.SetSelectedGameObject(_previousSelection != null && _previousSelection.activeInHierarchy
                    ? _previousSelection : null);
            _previousSelection = null;
            _onClaim = null;
            _accountScope = null;
            _chain = null;
            _stepIndex = -1;
        }

        private void Build()
        {
            var dim = ExpeditionUi.Fill(transform, "Dimmer", 0, 0, 1, 1, new Color(0, 0, 0, .75f));
            dim.raycastTarget = true;
            var dimButton = dim.gameObject.AddComponent<Button>();
            dimButton.targetGraphic = dim;
            dimButton.transition = Selectable.Transition.None;
            dimButton.navigation = new Navigation { mode = Navigation.Mode.None };
            dimButton.onClick.AddListener(Hide);

            var panel = ExpeditionUi.Panel(transform, "Panel", .055f, .5f, .945f, .5f);
            panel.raycastTarget = true;
            _panel = panel.rectTransform;
            if (Application.isPlaying) _panel.gameObject.AddComponent<ExpeditionPanelArrival>();
            var paper = ExpeditionUi.Fill(_panel, "Paper", 0, 0, 1, 1, new Color32(24, 31, 32, 255));
            Inset(paper.rectTransform, 10, 10, 10, 10);

            var cover = ExpeditionShelterSurface.Illustration(_panel, "MedalCover", "medal-album", 0, 1, 1, 1);
            Inset(cover, 13, -CoverHeight, 13, 13);
            ExpeditionUi.Fill(cover, "CoverShade", 0, 0, 1, 1, new Color32(31, 24, 20, 170));
            var rule = ExpeditionUi.Fill(cover, "CoverRule", 0, 0, 1, 0, Brass);
            rule.rectTransform.sizeDelta = new Vector2(0, 2);
            var mount = ExpeditionUi.Fill(cover, "MedalIconFrame", 0, .5f, 0, .5f, Brass);
            mount.rectTransform.sizeDelta = new Vector2(112, 144);
            mount.rectTransform.anchoredPosition = new Vector2(88, 0);
            ExpeditionUi.Fill(mount.transform, "MedalBacking", .018f, .014f, .982f, .986f, ExpeditionShelterSurface.Iron);
            _medalIcon = ExpeditionUi.Fill(mount.transform, "MedalIcon", .05f, .036f, .95f, .964f, Color.white);
            _medalIcon.preserveAspect = true;
            var heading = ExpeditionUi.Rect(cover, "Heading", 0, 0, 1, 1);
            Inset(heading, 168, 8, 82, 8);
            _category = Label(heading, "MedalCategory", "", 23, 0, .73f, 1, .96f, ExpeditionTheme.Amber, FontStyles.Bold);
            _title = Label(heading, "MedalTitle", "", 46, 0, .27f, 1, .77f, ExpeditionTheme.Ivory, FontStyles.Bold);
            _title.enableAutoSizing = true; _title.fontSizeMin = 29; _title.fontSizeMax = 46;
            _stage = Label(heading, "MedalStage", "", 28, 0, .025f, 1, .29f, ExpeditionTheme.Muted);
            _close = ExpeditionUi.Button(cover, "Close", "×", 1, 1, 1, 1, Hide, false, 38);
            var closeRect = (RectTransform)_close.transform;
            closeRect.sizeDelta = new Vector2(68, 68);
            closeRect.anchoredPosition = new Vector2(-47, -47);

            var scrollArea = ExpeditionUi.Fill(_panel, "MedalScroll", 0, 0, 1, 1, Color.clear);
            scrollArea.raycastTarget = true;
            var viewport = ExpeditionUi.Rect(scrollArea.transform, "Viewport", 0, 0, 1, 1);
            viewport.gameObject.AddComponent<RectMask2D>();
            _content = ExpeditionUi.Rect(viewport, "Content", 0, 1, 1, 1);
            _content.pivot = new Vector2(.5f, 1f);
            BuildStack(_content, new RectOffset(4, 4, 7, 7), 10);
            _content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
            _scroll.viewport = viewport;
            _scroll.content = _content;
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 42;
            var listTitle = Label(_content, "ChainHeading", "Ступени медали", 36, 0, 0, 1, 1, ExpeditionTheme.Ivory);
            listTitle.gameObject.AddComponent<LayoutElement>().preferredHeight = 61;

            _details = ExpeditionUi.Rect(_content, "StepDetails", 0, 0, 1, 1);
            BuildStack(_details, new RectOffset(24, 24, 3, 15), 7);
            _condition = BodyLabel("MedalCondition", "", 32, ExpeditionTheme.Ivory);
            var meter = ExpeditionUi.Rect(_details, "MeterHeader", 0, 0, 1, 1);
            meter.gameObject.AddComponent<LayoutElement>().preferredHeight = 56;
            Label(meter, "ProgressCaption", "Прогресс", 25, 0, 0, .36f, 1, ExpeditionTheme.Muted);
            _progress = Label(meter, "MedalProgress", "", 31, .31f, 0, 1, 1,
                ExpeditionTheme.Ivory, FontStyles.Bold, TextAlignmentOptions.MidlineRight);
            FitSingleLine(_progress, 24, 31);
            _progress.overflowMode = TextOverflowModes.Overflow;
            var track = ExpeditionUi.Fill(_details, "MedalProgressTrack", 0, 0, 1, 1, new Color32(9, 16, 16, 255));
            track.gameObject.AddComponent<LayoutElement>().preferredHeight = 9;
            _progressFill = ExpeditionUi.Fill(track.transform, "Fill", 0, 0, 0, 1, ExpeditionTheme.Amber).rectTransform;
            var separator = ExpeditionUi.Fill(_details, "RewardRule", 0, 0, 1, 1, new Color32(106, 92, 65, 255));
            separator.gameObject.AddComponent<LayoutElement>().preferredHeight = 1;
            var footer = ExpeditionUi.Rect(_details, "RewardFooter", 0, 0, 1, 1);
            var line = footer.gameObject.AddComponent<HorizontalLayoutGroup>();
            line.childControlWidth = line.childControlHeight = true;
            line.childForceExpandWidth = line.childForceExpandHeight = false;
            line.childAlignment = TextAnchor.MiddleLeft;
            line.spacing = 12;
            var rewardCaption = Label(footer, "RewardCaption", "Награда", 25, 0, 0, 1, 1, ExpeditionTheme.Muted);
            rewardCaption.gameObject.AddComponent<LayoutElement>().preferredWidth = 105;
            var rewards = ExpeditionUi.Rect(footer, "MedalRewards", 0, 0, 1, 1);
            rewards.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _reward = new AchievementRewardDisplay(rewards, 30, _font, alignRight: true);
            _claim = ExpeditionUi.Button(_panel, "ClaimReward", "Получить награду", .065f, 0, .935f, 0, Claim, true, 32);
            Inset((RectTransform)_claim.transform, 0, 19, 0, -91);
            var claimLabel = _claim.GetComponentInChildren<TMP_Text>();
            if (_font != null) claimLabel.font = _font;
            claimLabel.fontStyle = FontStyles.Bold;
        }

        private void Render()
        {
            var selectedControl = EventSystem.current?.currentSelectedGameObject;
            var selectionWasInModal = selectedControl != null && selectedControl.transform.IsChildOf(transform);
            var total = AchievementProgressStorage.GetStat(_chain.StatKey);
            var count = _chain.Thresholds.Length;
            var target = AchievementUiRules.StepTarget(_chain, _stepIndex);
            var claimed = AchievementProgressStorage.IsStepClaimed(ChainId, _stepIndex);
            var progress = claimed ? target : AchievementUiRules.StepProgress(_chain, _stepIndex, total);
            _title.text = _chain.TitleRu;
            foreach (var section in AchievementSections.All)
                if (section.Tab == _chain.Tab) _category.text = section.TitleRu.ToUpperInvariant();
            _stage.text = $"Ступень {Roman(_stepIndex)} из {Roman(count - 1)}";
            _condition.text = TextAt(_chain.Descriptions, _stepIndex);
            _progress.text = $"{progress.ToString("N0", Russian)} / {target.ToString("N0", Russian)}";
            ExpeditionUi.SetRect(_progressFill, 0, 0, claimed ? 1 : AchievementUiRules.SliderRatio(_chain, _stepIndex, total), 1);
            _reward.Bind(_chain, _stepIndex);
            var showClaim = AchievementRewardClaim.CanClaimStep(_chain, _stepIndex) && _onClaim != null;
            _claim.gameObject.SetActive(showClaim);

            while (_rows.Count < count) BuildStepRow(_rows.Count);
            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                row.Button.gameObject.SetActive(i < count);
                if (i >= count) continue;
                var selected = i == _stepIndex;
                row.Border.color = selected ? Brass : new Color32(75, 73, 60, 255);
                row.Surface.color = selected ? new Color32(49, 48, 41, 255) : new Color32(32, 39, 39, 255);
                row.Title.color = selected ? ExpeditionTheme.Ivory : RarityColor(i);
                row.Target.text = TargetLabel(AchievementUiRules.StepTarget(_chain, i));
                row.Check.SetActive(AchievementProgressStorage.IsStepClaimed(ChainId, i));
                row.Chevron.localRotation = Quaternion.Euler(0, 0, selected ? 180 : 0);
                row.Icon.sprite = _medalIcon.sprite;
                row.Icon.enabled = row.Icon.sprite != null;
                var previous = i == 0 ? _close : _rows[i - 1].Button;
                var next = i + 1 < count ? _rows[i + 1].Button : showClaim ? _claim : _close;
                SetNavigation(row.Button, previous, next);
            }
            if (_details.parent != _rows[_stepIndex].Button.transform)
                _details.SetParent(_rows[_stepIndex].Button.transform, false);
            var last = _rows[count - 1].Button;
            SetNavigation(_close, showClaim ? _claim : last, _rows[0].Button);
            SetNavigation(_claim, last, _close);
            FitPanel();
            if (Application.isPlaying && selectionWasInModal && !selectedControl.activeInHierarchy)
                _close.Select();
        }

        private void BuildStepRow(int index)
        {
            var rarity = RarityColor(index);
            var border = ExpeditionUi.Fill(_content, "ChainStep" + (index + 1), 0, 0, 1, 1, Brass);
            border.raycastTarget = true;
            var button = border.gameObject.AddComponent<Button>();
            var layout = new RectOffset(6, 4, 3, 3);
            BuildStack(border.rectTransform, layout, 0);
            var surface = ExpeditionUi.Fill(border.transform, "Surface", 0, 0, 1, 1, ExpeditionShelterSurface.Iron);
            Inset(surface.rectTransform, 2, 2, 2, 2);
            surface.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            button.targetGraphic = surface;
            var ribbon = ExpeditionUi.Fill(border.transform, "TierStripe", 0, 0, 0, 1, rarity);
            ribbon.rectTransform.offsetMax = new Vector2(4, 0);
            ribbon.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            button.onClick.AddListener(() => SelectStep(index));
            Project.Audio.ExpeditionAudio.BindButton(button);
            var head = ExpeditionUi.Rect(border.transform, "StepHeading", 0, 0, 1, 1);
            head.gameObject.AddComponent<LayoutElement>().preferredHeight = 148;
            var frame = ExpeditionUi.Fill(head, "TierFrame", 0, .5f, 0, .5f, rarity);
            frame.rectTransform.sizeDelta = new Vector2(91, 91);
            frame.rectTransform.anchoredPosition = new Vector2(72, 0);
            ExpeditionUi.Fill(frame.transform, "InnerMat", .043f, .043f, .957f, .957f, ExpeditionShelterSurface.Iron);
            var icon = ExpeditionUi.Fill(frame.transform, "StageSeal", .074f, .074f, .926f, .926f, Color.white);
            icon.preserveAspect = true;
            var check = ExpeditionUi.Rect(frame.transform, "ClaimedCheck", .60f, -.045f, 1.08f, .435f);
            var backing = check.gameObject.AddComponent<ExpeditionCircleGraphic>();
            backing.color = new Color32(24, 60, 41, 255);
            backing.raycastTarget = false;
            var rim = ExpeditionUi.Rect(check, "Rim", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionCircleGraphic>();
            rim.Ring = true; rim.color = new Color32(153, 205, 159, 255); rim.raycastTarget = false;
            var tick = ExpeditionAchievementCard.MakeCheck(check);
            ExpeditionUi.SetRect((RectTransform)tick.transform, .13f, .17f, .87f, .83f);
            var title = Label(head, "ChainStepTitle", Roman(index), 39, 0, 0, 0, 1, rarity);
            Inset(title.rectTransform, 148, 0, -227, 0);
            var target = Label(head, "ChainStepTarget", "", 38, 0, 0, 1, 1, ExpeditionTheme.Ivory);
            Inset(target.rectTransform, 244, 0, 61, 0);
            FitSingleLine(target, 27, 38);
            var arrow = ExpeditionUi.Rect(head, "Chevron", 1, .5f, 1, .5f);
            arrow.sizeDelta = new Vector2(25, 17);
            arrow.anchoredPosition = new Vector2(-31, 0);
            var left = ExpeditionUi.Fill(arrow, "Left", .03f, .43f, .58f, .56f, ExpeditionTheme.Amber);
            left.rectTransform.localRotation = Quaternion.Euler(0, 0, -40);
            var right = ExpeditionUi.Fill(arrow, "Right", .42f, .43f, .97f, .56f, ExpeditionTheme.Amber);
            right.rectTransform.localRotation = Quaternion.Euler(0, 0, 40);
            _rows.Add(new ChainStepRow { Button = button, Border = border, Surface = surface, Icon = icon,
                Title = title, Target = target, Chevron = arrow, Check = check.gameObject });
        }

        private static string Roman(int index) =>
            index >= 0 && index < Numerals.Length ? Numerals[index] : (index + 1).ToString();

        private static Color32 RarityColor(int index) => Rarity[Mathf.Min(index, Rarity.Length - 1)];

        private string TargetLabel(int target)
        {
            var number = target.ToString("N0", Russian);
            if (ChainId == "dnn.win_1hp")
            {
                var word = target % 100 >= 11 && target % 100 <= 14 ? "побед" :
                    target % 10 == 1 ? "победа" : target % 10 >= 2 && target % 10 <= 4 ? "победы" : "побед";
                return number + " " + word;
            }
            return _chain.StatKey.StartsWith("uses.", StringComparison.Ordinal) ? number + " раз" : "Цель · " + number;
        }

        private void SelectStep(int index)
        {
            if (!IsCurrentAccount()) { Hide(); return; }
            if (index == _stepIndex || !ValidStep(_chain, index)) return;
            _stepIndex = index;
            Render();
            RevealSelectedRow();
        }

        private void FitPanel()
        {
            var claimSpace = _claim.gameObject.activeSelf ? 107 : 20;
            Inset((RectTransform)_scroll.transform, 23, claimSpace, 23, CoverHeight + 8);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
            var preferred = CoverHeight + 8 + LayoutUtility.GetPreferredHeight(_content) + claimSpace + 3;
            var available = ((RectTransform)transform).rect.height * .9f;
            if (available > 0)
                _panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Min(available, preferred));
        }

        private void RevealSelectedRow()
        {
            _scroll.StopMovement();
            var overflow = _content.rect.height - _scroll.viewport.rect.height;
            if (overflow <= 1) return;
            var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(_scroll.viewport, _rows[_stepIndex].Button.transform);
            var viewport = _scroll.viewport.rect;
            var shift = bounds.max.y > viewport.yMax || bounds.size.y > viewport.height ? bounds.max.y - viewport.yMax
                : Mathf.Min(0, bounds.min.y - viewport.yMin);
            _scroll.verticalNormalizedPosition = Mathf.Clamp01(_scroll.verticalNormalizedPosition + shift / overflow);
        }

        private static void Inset(RectTransform rect, float left, float bottom, float right, float top)
        {
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        private void Claim()
        {
            if (!IsCurrentAccount()) { Hide(); return; }
            if (_onClaim == null || !AchievementRewardClaim.CanClaimStep(_chain, _stepIndex)) return;
            var action = _onClaim;
            var chainId = ChainId;
            var step = _stepIndex;
            Hide();
            action(chainId, step);
        }

        private bool IsCurrentAccount() => string.Equals(_accountScope, LocalAccountCacheScope.Current, StringComparison.Ordinal);

        private void BindIcon(Sprite icon)
        {
            _medalIcon.sprite = icon;
            _medalIcon.enabled = _medalIcon.sprite != null;
        }

        private void OnRectTransformDimensionsChange()
        {
            if (_chain != null && _claim != null && IsVisible) FitPanel();
        }

        private static void BuildStack(RectTransform host, RectOffset padding, float spacing)
        {
            var layout = host.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = padding;
            layout.spacing = spacing;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = true;
        }

        private TMP_Text BodyLabel(string name, string value, float size, Color color, FontStyles style = FontStyles.Normal)
        {
            var label = Label(_details, name, value, size, 0, 0, 1, 1, color, style, TextAlignmentOptions.TopLeft);
            label.overflowMode = TextOverflowModes.Overflow;
            return label;
        }

        private TMP_Text Label(Transform parent, string name, string value, float size, float x0, float y0, float x1, float y1,
            Color color, FontStyles style = FontStyles.Normal, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var label = ExpeditionUi.Text(parent, name, value, size, x0, y0, x1, y1, alignment);
            if (_font != null) label.font = _font;
            label.richText = false;
            label.margin = Vector4.zero;
            label.color = color;
            label.fontStyle = style;
            return label;
        }

        private static void FitSingleLine(TMP_Text label, float min, float max)
        {
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.enableAutoSizing = true;
            label.fontSizeMin = min;
            label.fontSizeMax = max;
        }

        private static void SetNavigation(Button button, Selectable up, Selectable down)
        {
            button.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = up, selectOnDown = down, selectOnLeft = up, selectOnRight = down,
            };
        }

        private static bool ValidStep(AchievementChainDefinition chain, int stepIndex) =>
            chain?.Thresholds != null && stepIndex >= 0 && stepIndex < chain.Thresholds.Length;

        private static string TextAt(string[] values, int index) =>
            values != null && index < values.Length ? values[index] ?? string.Empty : string.Empty;

        private void Update()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                Hide();
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.Escape))
                Hide();
#endif
        }
    }
}
