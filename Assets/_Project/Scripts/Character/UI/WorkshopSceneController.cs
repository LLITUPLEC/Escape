using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Audio;
using Project.Nakama;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    /// <summary>
    /// Чертежи, изготовление и получение снаряжения в мастерской.
    /// Сервер: duel_workshop_craft_start / duel_workshop_craft_claim, таймер по тиру (CFG).
    /// </summary>
    public sealed class WorkshopSceneController : MonoBehaviour
    {
        private static readonly string[] SlotRu =
        {
            "Шлем", "Плечи", "Тело", "Перчатки", "Ноги", "Ступни", "Оружие (Л)", "Оружие (П)", "Реликвия",
        };
        private static readonly (string Id, string Icon)[] WorkshopStats =
        {
            (StatId.Hp, "stat-health"),
            (StatId.Damage, "stat-damage"),
            (StatId.Armor, "stat-armor"),
            (StatId.Healing, "stat-healing"),
            (StatId.CritChance, "stat-critical"),
        };

        [Header("Data")]
        [SerializeField] private ItemCatalog itemCatalog;
        [Tooltip("Подсветка слота во время крафта (TorchLightRadial).")]
        [SerializeField] private Sprite craftSlotBusyGlowSprite;

        [Header("Optional (авто-поиск по имени)")]
        [SerializeField] private Text hintText;
        [SerializeField] private Transform craftSlotsRoot;
        [SerializeField] private RectTransform workshopBackground;

        [Header("Layout")]
        [Tooltip("Если выключено — не трогаем якоря CraftSlots/Hint из кода (остаётся настройка сцены).")]
        [SerializeField] private bool applyDefaultWorkshopAnchors;
        [Tooltip("Слоты в раскладке как EquipmentRoot (колонны + центр + оружие снизу).")]
        [SerializeField] private bool applyEquipmentStyleCraftLayout = true;
        [Tooltip("Перезаписывать размер шрифта подписей слотов (иначе только текст SlotRu).")]
        [SerializeField] private bool overrideSlotLabelStyle = true;

        private CancellationTokenSource _cts;
        private CharacterGetRpcResponse _profile;
        private readonly Dictionary<string, int> _serverIngotQuotes = new();
        private string _quoteAccountScope;
        private int _craftQuoteGeneration, _craftRequestSerial, _activeCraftRequest;

        private int _selectedSlot = -1;
        private string _selectedOutputDefId;
        private string _starterFocusScope, _starterFocusStage;

        private RectTransform _recipeContent;
        private Text _recipeHeader;
        private Text _itemStatsText;
        private Text _detailText;
        private Button _createButton;
        private Text _createButtonLabel;
        private Text _createButtonStatusIcon;
        private Button _claimButton;
        private Button _rushButton;
        private RectTransform _buttonsRoot;
        private readonly List<GameObject> _recipeRows = new();
        private readonly List<ExpeditionWorkshopLayout.Blueprint> _blueprints = new();
        private readonly List<ExpeditionWorkshopLayout.Job> _workbenchJobs = new();
        private readonly HashSet<string> _currentVisitHighlights = new(StringComparer.Ordinal);
        private readonly HashSet<string> _knownVisitRecipes = new(StringComparer.Ordinal);
        private ExpeditionWorkshopLayout _expeditionLayout;
        private string _blueprintScope;
        private bool _inspectingWorkshopJob, _hasRunningWorkshopCraft, _workbenchOpened;
        private int _lastTimerSecond = -1;
        private int _lastSelectedDetailState = -1;
        private bool _craftRequestInFlight;
        private readonly ExpeditionCraftReadyTracker _craftReadyAudio = new ExpeditionCraftReadyTracker();
        private const int RushGold = 500;
        private const int RushSeconds = 20 * 60;
        private static readonly (string id, string name, int seconds)[] CraftBoosts =
        {
            ("craft_boost_15", "Кузнечная искра", 15 * 60),
            ("craft_boost_30", "Маятник горна", 30 * 60),
            ("craft_boost_60", "Хронометр горна", 60 * 60),
        };
        private int _rushTimerEnd;
        private (string scope, int slot, int endsAt, string output, string boost, int count, string request) _lastRush;

        private const float WorkshopSlotSquareSize = 200f;
        private const float WorkshopColumnWidth = 220f;
        private const float WorkshopWeaponsRowWidth = 660f;
        private const float WorkshopWeaponsRowHeight = 220f;
        private const float WorkshopCharacterPlaceholderSize = 400f;
        private const string CraftSlotBusyGlowAssetPath = "Assets/_Project/Art/UI/Generated/TorchLightRadial.png";
        private static readonly Color WorkshopShortfallColor = new Color(204f / 255f, 0.2f, 0.2f, 1f);
        private static readonly Color WorkshopCanCraftColor = new Color(0.35f, 0.92f, 0.4f, 1f);
        private static readonly Color WorkshopCannotCraftColor = new Color(0.92f, 0.28f, 0.24f, 1f);
        private static readonly Color WorkshopNeutralTextColor = new Color(0.94f, 0.92f, 0.86f, 1f);
        private static readonly Color RecipeOwnedGreen = new Color(0.32f, 0.86f, 0.38f, 1f);
        private static readonly Color RecipeMissingOrange = new Color(1f, 0.55f, 0.18f, 1f);

        private Image[] _slotIcons;
        private Image[] _slotBgImages;
        private Sprite[] _slotBgDefaultSprites;
        private Color[] _slotBgDefaultColors;
        private Text[] _slotTimers;
        private Outline[] _slotSelectionOutlines;

        private void Awake()
        {
            Project.Nakama.NakamaBootstrap.EnsureExists();
            ResolveRefs();
            applyDefaultWorkshopAnchors = false;
            applyEquipmentStyleCraftLayout = false;
            BuildExtraUiIfNeeded();
            WireCraftSlots();
            InstallExpeditionLayout();
        }

        private void InstallExpeditionLayout()
        {
            _expeditionLayout = ExpeditionWorkshopLayout.Install(workshopBackground, craftSlotsRoot, OnClaimReadyClicked);
            if (_expeditionLayout == null) return;
            _expeditionLayout.BindSelection(SelectBlueprint, InspectWorkshopJob, OnWorkshopTabChanged);
            PlayerGuidanceService.Changed += FocusStarterStep;
            _claimButton = _expeditionLayout.JobClaimButton;
            _rushButton = _expeditionLayout.JobRushButton;
            _inspectingWorkshopJob = true;
            WireRecipePanelButtons();
        }


        private void OnDestroy()
        {
            PlayerGuidanceService.Changed -= FocusStarterStep;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }

        private void Update()
        {
            if (_profile == null || !_profile.ok) return;
            var now = NowUnix();
            if (_lastTimerSecond == now) return;
            _lastTimerSecond = now;
            _expeditionLayout?.SetRushRemaining(Math.Max(0, _rushTimerEnd - now));
            UpdateSlotTimersAndIcons();
        }

        private void ResolveRefs()
        {
            if (workshopBackground == null)
            {
                var t = transform.Find("WorkshopBackground");
                workshopBackground = t as RectTransform;
            }

            if (craftSlotsRoot == null && workshopBackground != null)
                craftSlotsRoot = workshopBackground.Find("CraftSlots");

            if (hintText == null && workshopBackground != null)
            {
                var hintTr = workshopBackground.Find("Hint");
                if (hintTr != null) hintText = hintTr.GetComponent<Text>();
            }
        }

        private void BuildExtraUiIfNeeded()
        {
            if (workshopBackground == null || craftSlotsRoot == null) return;

            EnsureEquipmentStyleCraftSlots();

            var slotsRt = craftSlotsRoot as RectTransform;
            if (applyDefaultWorkshopAnchors && slotsRt != null)
            {
                slotsRt.anchorMin = new Vector2(0.02f, 0.22f);
                slotsRt.anchorMax = new Vector2(0.48f, 0.88f);
                slotsRt.offsetMin = Vector2.zero;
                slotsRt.offsetMax = Vector2.zero;
            }

            if (applyDefaultWorkshopAnchors && hintText != null)
            {
                var hr = hintText.rectTransform;
                hr.anchorMin = new Vector2(0.02f, 0.02f);
                hr.anchorMax = new Vector2(0.98f, 0.18f);
                hr.offsetMin = Vector2.zero;
                hr.offsetMax = Vector2.zero;
            }

            WorkshopRecipePanelSetup.NormalizeRecipePanelLayout(workshopBackground);

            WorkshopRecipePanelSetup.Refs r;
            if (WorkshopRecipePanelSetup.TryBindExisting(workshopBackground, out r))
                ApplyWorkshopPanelRefs(r, workshopBackground);
            else
                ApplyWorkshopPanelRefs(WorkshopRecipePanelSetup.Build(workshopBackground), workshopBackground);

            WireRecipePanelButtons();
        }

        private void ApplyWorkshopPanelRefs(WorkshopRecipePanelSetup.Refs r, RectTransform workshopBackground)
        {
            _recipeHeader = r.recipeHeader;
            _itemStatsText = r.itemStatsText;
            _recipeContent = r.recipeContent;
            _detailText = r.detailText;
            _createButton = r.createButton;
            _claimButton = r.claimButton;
            _rushButton = r.rushButton;
            _buttonsRoot = _createButton != null ? _createButton.transform.parent as RectTransform : null;
            WorkshopRecipePanelSetup.EnsureCreateButtonStatusUi(_createButton, out _createButtonLabel, out _createButtonStatusIcon);
            if (_itemStatsText != null)
            {
                WorkshopRecipePanelSetup.ApplyItemStatsTextLayout(_itemStatsText.rectTransform);
                _itemStatsText.fontSize = 33;
                _itemStatsText.supportRichText = true;
            }
            if (_detailText != null)
                _detailText.supportRichText = true;
            if (_rushButton == null)
                _rushButton = WorkshopRecipePanelSetup.EnsureRushButton(workshopBackground);
            UpdateButtonsRootVisibility();
        }

        private void WireRecipePanelButtons()
        {
            if (_createButton != null)
            {
                _createButton.onClick.RemoveAllListeners();
                _createButton.onClick.AddListener(() => _ = OnCreateClicked());
            }
            if (_claimButton != null)
            {
                _claimButton.onClick.RemoveAllListeners();
                _claimButton.onClick.AddListener(() => _ = OnClaimClicked());
            }
            if (_rushButton != null)
            {
                _rushButton.onClick.RemoveAllListeners();
                _rushButton.onClick.AddListener(OnRushClicked);
            }
        }

        private static Text CreateUiText(string name, Transform parent, string msg, int size, TextAnchor align,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 offMin, Vector2 offMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offMin;
            rt.offsetMax = offMax;
            var tx = go.GetComponent<Text>();
            tx.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            tx.text = msg;
            tx.fontSize = size;
            tx.color = new Color(0.94f, 0.92f, 0.86f);
            tx.alignment = align;
            tx.horizontalOverflow = HorizontalWrapMode.Wrap;
            tx.verticalOverflow = VerticalWrapMode.Overflow;
            tx.raycastTarget = false;
            return tx;
        }

        private static Button CreateUiButton(RectTransform parent, string name, string label, Vector2 aMin, Vector2 aMax, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            go.GetComponent<Image>().color = new Color(0.28f, 0.22f, 0.2f, 1f);
            var b = go.GetComponent<Button>();
            b.onClick.AddListener(onClick);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = 40f;
            CreateUiText("Label", go.transform, label, 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return b;
        }

        private void EnsureEquipmentStyleCraftSlots()
        {
            if (craftSlotsRoot == null || !applyEquipmentStyleCraftLayout) return;

            var root = craftSlotsRoot as RectTransform;
            if (root == null) return;

            var grid = root.GetComponent<GridLayoutGroup>();
            if (grid != null)
                Destroy(grid);

            const string layoutName = "EquipmentWorkshopLayout";
            RectTransform layoutRt;
            var existing = root.Find(layoutName) as RectTransform;
            if (existing != null)
            {
                layoutRt = existing;
            }
            else
            {
                var layoutGo = new GameObject(layoutName, typeof(RectTransform));
                layoutRt = layoutGo.GetComponent<RectTransform>();
                layoutRt.SetParent(root, false);
                layoutRt.anchorMin = Vector2.zero;
                layoutRt.anchorMax = Vector2.one;
                layoutRt.offsetMin = new Vector2(6f, 6f);
                layoutRt.offsetMax = new Vector2(-6f, -6f);

                var center = new GameObject("CharacterPlaceholder", typeof(RectTransform), typeof(Image));
                center.GetComponent<RectTransform>().SetParent(layoutRt, false);
                center.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.15f, 0.55f);
                CreateUiText("Ph", center.transform, "?", 52, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

                CreateWorkshopColumn(layoutRt, "LeftColumn");
                CreateWorkshopColumn(layoutRt, "RightColumn");
                CreateWorkshopWeaponsRow(layoutRt, "WeaponsRow");

                void MoveUnder(string slotName, Transform parent)
                {
                    var s = root.Find(slotName);
                    if (s == null || parent == null) return;
                    s.SetParent(parent, false);
                }

                var left = layoutRt.Find("LeftColumn");
                var right = layoutRt.Find("RightColumn");
                var bottom = layoutRt.Find("WeaponsRow");
                MoveUnder("Slot_0", left);
                MoveUnder("Slot_1", left);
                MoveUnder("Slot_2", left);
                MoveUnder("Slot_3", right);
                MoveUnder("Slot_4", right);
                MoveUnder("Slot_5", right);
                MoveUnder("Slot_6", bottom);
                MoveUnder("Slot_7", bottom);
                MoveUnder("Slot_8", bottom);
            }

            ApplyEquipmentWorkshopLayoutSettings(layoutRt);
        }

        private void ApplyEquipmentWorkshopLayoutSettings(RectTransform layoutRt)
        {
            if (layoutRt == null) return;

            ApplyTopCenterRect(layoutRt.Find("CharacterPlaceholder") as RectTransform, WorkshopCharacterPlaceholderSize, WorkshopCharacterPlaceholderSize);

            ApplyStretchLeftRect(layoutRt.Find("LeftColumn") as RectTransform, WorkshopColumnWidth);
            ApplyStretchRightRect(layoutRt.Find("RightColumn") as RectTransform, WorkshopColumnWidth);
            ApplyBottomCenterRect(layoutRt.Find("WeaponsRow") as RectTransform, WorkshopWeaponsRowWidth, WorkshopWeaponsRowHeight);

            ConfigureWorkshopColumnLayout(layoutRt.Find("LeftColumn"));
            ConfigureWorkshopColumnLayout(layoutRt.Find("RightColumn"));
            ConfigureWorkshopWeaponsRowLayout(layoutRt.Find("WeaponsRow"));
        }

        private static void ApplyTopCenterRect(RectTransform rt, float width, float height)
        {
            if (rt == null) return;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(width, height);
            rt.anchoredPosition = Vector2.zero;
            rt.offsetMin = new Vector2(-width * 0.5f, -height);
            rt.offsetMax = new Vector2(width * 0.5f, 0f);
        }

        private static void ApplyStretchLeftRect(RectTransform rt, float width)
        {
            if (rt == null) return;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = new Vector2(width, 0f);
        }

        private static void ApplyStretchRightRect(RectTransform rt, float width)
        {
            if (rt == null) return;
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.offsetMin = new Vector2(-width, 0f);
            rt.offsetMax = Vector2.zero;
        }

        private static void ApplyBottomCenterRect(RectTransform rt, float width, float height)
        {
            if (rt == null) return;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(width, height);
            rt.anchoredPosition = Vector2.zero;
            rt.offsetMin = new Vector2(-width * 0.5f, 0f);
            rt.offsetMax = new Vector2(width * 0.5f, height);
        }

        private static RectTransform CreateWorkshopColumn(RectTransform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            go.AddComponent<VerticalLayoutGroup>();
            return rt;
        }

        private static RectTransform CreateWorkshopWeaponsRow(RectTransform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            go.AddComponent<HorizontalLayoutGroup>();
            return rt;
        }

        private static void ConfigureWorkshopColumnLayout(Transform column)
        {
            if (column == null) return;
            var v = column.GetComponent<VerticalLayoutGroup>();
            if (v == null) v = column.gameObject.AddComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(0, 0, 0, 0);
            v.spacing = 0f;
            v.childAlignment = TextAnchor.UpperCenter;
            v.childControlHeight = true;
            v.childControlWidth = true;
            v.childForceExpandHeight = true;
            v.childForceExpandWidth = true;
        }

        private static void ConfigureWorkshopWeaponsRowLayout(Transform row)
        {
            if (row == null) return;
            var h = row.GetComponent<HorizontalLayoutGroup>();
            if (h == null) h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset(0, 0, 0, 0);
            h.spacing = 0f;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandHeight = true;
            h.childForceExpandWidth = true;
        }

        private static void ApplyWorkshopSlotLayout(RectTransform slotRt)
        {
            if (slotRt == null) return;
            var le = slotRt.GetComponent<LayoutElement>();
            if (le == null) le = slotRt.gameObject.AddComponent<LayoutElement>();
            le.minWidth = le.preferredWidth = WorkshopSlotSquareSize;
            le.minHeight = le.preferredHeight = WorkshopSlotSquareSize;
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;

            var aspect = slotRt.GetComponent<AspectRatioFitter>();
            if (aspect == null) aspect = slotRt.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;
            aspect.aspectRatio = 1f;
        }

        private static void ApplyWorkshopSlotIconLayout(RectTransform iconRt)
        {
            if (iconRt == null) return;
            iconRt.anchorMin = Vector2.zero;
            iconRt.anchorMax = Vector2.one;
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.offsetMin = new Vector2(20f, 20f);
            iconRt.offsetMax = new Vector2(-20f, -20f);
        }

        private void WireCraftSlots()
        {
            if (craftSlotsRoot == null) return;
            EnsureCraftSlotBusyGlowSprite();
            if (FindSlotRecursive(craftSlotsRoot, "Slot_8") == null)
            {
                var weapon = FindSlotRecursive(craftSlotsRoot, "Slot_7");
                if (weapon != null)
                    Instantiate(weapon.gameObject, weapon.parent, false).name = "Slot_8";
            }
            _slotIcons = new Image[EquipmentSlots.Count];
            _slotBgImages = new Image[EquipmentSlots.Count];
            _slotBgDefaultSprites = new Sprite[EquipmentSlots.Count];
            _slotBgDefaultColors = new Color[EquipmentSlots.Count];
            _slotTimers = new Text[EquipmentSlots.Count];
            _slotSelectionOutlines = new Outline[EquipmentSlots.Count];

            for (var i = 0; i < EquipmentSlots.Count; i++)
            {
                var slot = craftSlotsRoot.Find("Slot_" + i);
                if (slot == null)
                    slot = FindSlotRecursive(craftSlotsRoot, "Slot_" + i);
                if (slot == null) continue;

                if (applyEquipmentStyleCraftLayout)
                    ApplyWorkshopSlotLayout(slot as RectTransform);

                var labelTr = slot.Find("SlotLabel");
                var label = labelTr != null ? labelTr.GetComponent<Text>() : null;
                if (label != null)
                {
                    label.text = SlotRu[i];
                    if (overrideSlotLabelStyle)
                    {
                        label.fontSize = 18;
                        label.alignment = TextAnchor.UpperCenter;
                    }
                }

                var iconTr = slot.Find("Icon");
                Image iconImg;
                if (iconTr == null)
                {
                    var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                    var irt = iconGo.GetComponent<RectTransform>();
                    irt.SetParent(slot, false);
                    iconImg = iconGo.GetComponent<Image>();
                    iconImg.color = new Color(1f, 1f, 1f, 0.15f);
                }
                else
                {
                    iconImg = iconTr.GetComponent<Image>();
                }

                if (applyEquipmentStyleCraftLayout)
                    ApplyWorkshopSlotIconLayout(iconTr != null ? iconTr as RectTransform : iconImg.rectTransform);

                _slotIcons[i] = iconImg;

                var timerTr = slot.Find("Timer");
                Text timerTx;
                if (timerTr == null)
                {
                    var timerGo = new GameObject("Timer", typeof(RectTransform), typeof(Text));
                    var trt = timerGo.GetComponent<RectTransform>();
                    trt.SetParent(slot, false);
                    trt.anchorMin = new Vector2(0f, 0f);
                    trt.anchorMax = new Vector2(1f, 0.26f);
                    trt.offsetMin = Vector2.zero;
                    trt.offsetMax = Vector2.zero;
                    timerTx = timerGo.GetComponent<Text>();
                    timerTx.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    timerTx.fontSize = overrideSlotLabelStyle ? 15 : 14;
                    timerTx.alignment = TextAnchor.MiddleCenter;
                    timerTx.color = new Color(0.9f, 0.85f, 0.6f);
                }
                else
                {
                    timerTx = timerTr.GetComponent<Text>();
                    if (overrideSlotLabelStyle && timerTx.fontSize < 15)
                        timerTx.fontSize = 15;
                }

                _slotTimers[i] = timerTx;

                var img = slot.GetComponent<Image>();
                _slotBgImages[i] = img;
                if (img != null)
                {
                    _slotBgDefaultSprites[i] = img.sprite;
                    _slotBgDefaultColors[i] = img.color;
                }

                var btn = slot.GetComponent<Button>();
                if (btn == null) btn = slot.gameObject.AddComponent<Button>();
                btn.targetGraphic = img;

                var outline = slot.GetComponent<Outline>();
                if (outline == null)
                    outline = slot.gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(0.98f, 0.82f, 0.22f, 1f);
                outline.effectDistance = new Vector2(4f, -4f);
                outline.useGraphicAlpha = true;
                outline.enabled = false;
                _slotSelectionOutlines[i] = outline;

                var idx = i;
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(() => OnSlotClicked(idx));
            }
        }

        private static Transform FindSlotRecursive(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (var i = 0; i < root.childCount; i++)
            {
                var f = FindSlotRecursive(root.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }

        private void Start()
        {
            _ = RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            try
            {
                var resp = await CharacterProfileService.GetAsync(ct).ConfigureAwait(true);
                if (this == null || ct.IsCancellationRequested) return;
                _profile = resp;
                ApplyProfile(resp);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (this == null || ct.IsCancellationRequested) return;
                if (hintText != null) hintText.text = "Не удалось загрузить мастерскую. Проверьте соединение.";
                Debug.LogWarning("[Workshop] Profile refresh failed: " + e.Message);
            }
        }

        private void ApplyProfile(CharacterGetRpcResponse resp)
        {
            WorkshopNavigationBadge.Remember(resp);
            if (hintText != null && (resp == null || !resp.ok))
                hintText.text = "Профиль: " + (resp == null ? "null" : resp.err);

            if (resp != null && resp.ok)
            {
                var p = resp.progression;
                if (hintText != null && p != null)
                {
                    hintText.text = _expeditionLayout != null
                        ? string.Empty
                        : $"Руда: {p.ore}   Золото: {p.gold}   Слитки: зел. {CountDef(resp, "ingot_green")}, син. {CountDef(resp, "ingot_blue")}, фиол. {CountDef(resp, "ingot_purple")}, тесс. {CountDef(resp, "tesseract")}\n" +
                          "Крафт по таймеру; готовое — «Забрать в сундук».";
                }
            }

            if (_expeditionLayout != null)
            {
                RebuildBlueprints();
                UpdateSlotTimersAndIcons();
                UpdateDetailPanel();
                FocusStarterStep();
                return;
            }

            UpdateSlotTimersAndIcons();
            if (_selectedSlot < 0 && resp != null && resp.ok)
            {
                _selectedSlot = 0;
                if (_recipeHeader != null) _recipeHeader.text = "Рецепты / " + SlotRu[0];
            }
            if (_selectedSlot >= 0) RebuildRecipeList();
            UpdateDetailPanel();
            UpdateSlotSelectionVisual();
            UpdateItemStatsVisibility();
        }

        private void OnSlotClicked(int slotIndex)
        {
            _selectedSlot = slotIndex;
            _selectedOutputDefId = null;
            if (_recipeHeader != null)
                _recipeHeader.text = (_expeditionLayout != null ? "Рецепты / " : "Слот: ") + SlotRu[slotIndex];
            RebuildRecipeList();
            UpdateDetailPanel();
            UpdateSlotSelectionVisual();
            UpdateItemStatsVisibility();
            UpdateButtonsRootVisibility();
        }

        private void RebuildBlueprints()
        {
            var scope = LocalAccountCacheScope.Current;
            if (!string.Equals(scope, _blueprintScope, StringComparison.Ordinal))
            {
                _blueprintScope = scope;
                _currentVisitHighlights.Clear();
                _knownVisitRecipes.Clear();
                _selectedOutputDefId = null;
                _selectedSlot = -1;
                _workbenchOpened = false;
                _lastRush = default;
                _expeditionLayout.CloseBlueprintDetails();
                _expeditionLayout.CloseRushConfirmation();
                _expeditionLayout.SetJobFeedback(null);
            }
            _blueprints.Clear();
            if (itemCatalog == null || _profile == null || !_profile.ok)
            {
                _expeditionLayout.SetBlueprints(_blueprints, true);
                return;
            }

            var learned = _profile.learned_recipe_ids ?? Array.Empty<string>();
            var firstProfile = !_workbenchOpened;
            if (firstProfile) WorkshopRecipeHighlights.BeginVisit(scope, learned, _currentVisitHighlights);
            var learnedSomething = false;
            foreach (var id in learned)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (_knownVisitRecipes.Add(id) && !firstProfile) learnedSomething |= _currentVisitHighlights.Add(id);
            }
            if (learnedSomething) WorkshopRecipeHighlights.SaveKnown(scope, learned);
            var outputs = new List<ItemDefinition>();
            foreach (var item in itemCatalog.EnumerateDefinitions())
                if (item != null && item.Kind == ItemKind.Equipment && item.Tier >= 1 && item.Tier <= 3 &&
                    (int)item.Slot >= 0 && (int)item.Slot < EquipmentSlots.Count &&
                    !string.IsNullOrEmpty(item.CraftRecipeId) && itemCatalog.Get(item.CraftRecipeId)?.Kind == ItemKind.Recipe)
                    outputs.Add(item);
            outputs.Sort((left, right) =>
            {
                var rarity = left.Quality.CompareTo(right.Quality);
                if (rarity != 0) return rarity;
                var tier = left.Tier.CompareTo(right.Tier);
                return tier != 0 ? tier : StringComparer.Ordinal.Compare(left.ItemId, right.ItemId);
            });
            var workshopFree = !HasRunningWorkshopCraft();
            foreach (var item in outputs)
            {
                var known = IsRecipeLearnedForCraft(item.CraftRecipeId);
                var equipped = known && _profile.equipment_def_ids != null &&
                    Array.IndexOf(_profile.equipment_def_ids, item.ItemId) >= 0;
                var inChest = known ? CountDef(_profile, item.ItemId) : 0;
                string ownership;
                if (!known)
                    ownership = CountDef(_profile, item.CraftRecipeId) > 0 ? "Чертёж в сундуке" : "Не получен";
                else if (equipped)
                    ownership = inChest > 0 ? $"На герое · в сундуке ×{inChest}" : "На герое";
                else
                    ownership = inChest > 0 ? $"В сундуке ×{inChest}" : "Нет предмета";
                _blueprints.Add(new ExpeditionWorkshopLayout.Blueprint
                {
                    outputId = item.ItemId,
                    name = string.IsNullOrWhiteSpace(item.DisplayName) ? item.ItemId : item.DisplayName,
                    category = $"Тир {item.Tier} · {WorkshopCraftRules.QualityRu(item.Quality)}",
                    slot = (int)item.Slot,
                    tier = item.Tier,
                    icon = itemCatalog.GetDisplayIcon(item),
                    accent = EquipmentSlotView.QualitySlotColor(item.Quality),
                    learned = known,
                    unread = known && _currentVisitHighlights.Contains(item.CraftRecipeId),
                    ownership = ownership,
                    owned = equipped || inChest > 0,
                    craftable = CanOfferCraft(item, known, workshopFree) && ReadCraftInputs(item, (int)item.Slot).Enough,
                });
            }
            _expeditionLayout.SetBlueprints(_blueprints, firstProfile);
            if (firstProfile)
            {
                var openBlueprints = _blueprints.Exists(row => row.unread);
                _expeditionLayout.SetTab(openBlueprints);
                _inspectingWorkshopJob = !openBlueprints;
            }
            _workbenchOpened = true;
        }

        private void RefreshBlueprintAvailability()
        {
            if (_expeditionLayout == null || _blueprints.Count == 0) return;
            var workshopFree = !HasRunningWorkshopCraft();
            var changed = false;
            for (var i = 0; i < _blueprints.Count; i++)
            {
                var row = _blueprints[i];
                var item = itemCatalog?.Get(row.outputId);
                var available = CanOfferCraft(item, row.learned, workshopFree) && ReadCraftInputs(item, row.slot).Enough;
                if (row.craftable == available) continue;
                row.craftable = available;
                _blueprints[i] = row;
                changed = true;
            }
            if (changed) _expeditionLayout.SetBlueprints(_blueprints, false);
        }

        private bool CanOfferCraft(ItemDefinition item, bool learned, bool workshopFree) =>
            item != null && !string.IsNullOrEmpty(item.ItemId) && learned && workshopFree &&
            WorkshopState((int)item.Slot) == WorkshopSlotState.Empty &&
            !item.ItemId.StartsWith("eq_t2_", StringComparison.Ordinal) &&
            !item.ItemId.StartsWith("eq_t3_", StringComparison.Ordinal);

        private void OnWorkshopTabChanged(bool blueprints)
        {
            _expeditionLayout.SetJobFeedback(null);
            _inspectingWorkshopJob = !blueprints;
            _selectedOutputDefId = null;
            _selectedSlot = -1;
            UpdateWorkbenchJobs();
            UpdateDetailPanel();
        }

        private void SelectBlueprint(string outputId)
        {
            var item = itemCatalog != null ? itemCatalog.Get(outputId) : null;
            if (_profile == null || !_profile.ok || item == null || !_blueprints.Exists(row => row.outputId == outputId)) return;
            var scope = LocalAccountCacheScope.Current;
            if (!string.Equals(scope, _blueprintScope, StringComparison.Ordinal)) return;
            _inspectingWorkshopJob = false;
            _selectedOutputDefId = item.ItemId;
            _selectedSlot = (int)item.Slot;
            UpdateDetailPanel();
            _expeditionLayout.OpenBlueprintDetails();
        }

        private void FocusStarterStep()
        {
            if (_expeditionLayout == null || _profile?.ok != true) return;
            var scope = LocalAccountCacheScope.Current;
            var stage = PlayerGuidanceService.Current?.starter_stage;
            if (scope == null || scope != _blueprintScope || scope == _starterFocusScope && stage == _starterFocusStage) return;
            if (stage == "craft" && IsRecipeLearnedForCraft(PlayerGuidanceService.StarterRecipe))
            {
                _expeditionLayout.SetTab(true);
                SelectBlueprint(PlayerGuidanceService.StarterItem);
            }
            else if (stage == "collect" && GetWorkshopOut((int)EquipmentSlotId.Helmet) == PlayerGuidanceService.StarterItem)
                InspectWorkshopJob((int)EquipmentSlotId.Helmet);
            else
                return;
            _starterFocusScope = scope;
            _starterFocusStage = stage;
        }

        private void InspectWorkshopJob(int slotIndex)
        {
            if (WorkshopState(slotIndex) == WorkshopSlotState.Empty) return;
            _expeditionLayout.SetTab(false);
            _expeditionLayout.SetJobFeedback(null);
            _inspectingWorkshopJob = true;
            _selectedSlot = slotIndex;
            _selectedOutputDefId = GetWorkshopOut(slotIndex);
            UpdateSlotTimersAndIcons();
            UpdateDetailPanel();
        }

        private void OnClaimReadyClicked()
        {
            if (_craftRequestInFlight || _profile == null || !_profile.ok) return;
            for (var i = 0; i < EquipmentSlots.Count; i++)
            {
                if (WorkshopState(i) != WorkshopSlotState.Ready) continue;
                _ = ClaimAtSlot(i);
                return;
            }
        }

        private enum WorkshopSlotState { Empty, Busy, Ready }

        private WorkshopSlotState WorkshopState(int slotIndex)
        {
            var wOut = GetWorkshopOut(slotIndex);
            var wEnd = GetWorkshopEnd(slotIndex);
            if (string.IsNullOrEmpty(wOut)) return WorkshopSlotState.Empty;
            if (wEnd > NowUnix()) return WorkshopSlotState.Busy;
            return WorkshopSlotState.Ready;
        }

        private bool HasRunningWorkshopCraft()
        {
            var now = NowUnix();
            for (var i = 0; i < EquipmentSlots.Count; i++)
                if (!string.IsNullOrEmpty(GetWorkshopOut(i)) && GetWorkshopEnd(i) > now)
                    return true;
            return false;
        }

        private async Task OnCreateClicked()
        {
            if (_craftRequestInFlight || _profile == null || !_profile.ok || _selectedSlot < 0 || string.IsNullOrEmpty(_selectedOutputDefId))
                return;
            var slot = _selectedSlot;
            var output = _selectedOutputDefId;
            if (_inspectingWorkshopJob || HasRunningWorkshopCraft() || WorkshopState(slot) != WorkshopSlotState.Empty)
            {
                UpdateDetailPanel();
                return;
            }
            var definition = itemCatalog != null ? itemCatalog.Get(output) : null;
            if (!CanOfferCraft(definition, IsRecipeLearnedForCraft(definition?.CraftRecipeId), true)) return;
            var inputs = ReadCraftInputs(definition, slot);
            if (!inputs.Enough) return;
            await RunCraftRequestAsync(ct => CharacterProfileService.WorkshopCraftStartAsync(slot, output, inputs.Required.Ingots, ct),
                ExpeditionCue.CraftStart, output, () =>
                {
                    if (_expeditionLayout == null || GetWorkshopOut(slot) != output) return;
                    _expeditionLayout.CloseBlueprintDetails();
                    InspectWorkshopJob(slot);
                });
        }

        private async Task OnClaimClicked()
        {
            if (_craftRequestInFlight || _profile == null || !_profile.ok || WorkshopState(_selectedSlot) != WorkshopSlotState.Ready) return;
            await ClaimAtSlot(_selectedSlot);
        }

        private void OnRushClicked()
        {
            var slot = _selectedSlot;
            if (_expeditionLayout == null || !CanOpenRush(slot)) return;
            var output = GetWorkshopOut(slot);
            var end = GetWorkshopEnd(slot);
            var scope = LocalAccountCacheScope.Current;
            var item = itemCatalog != null ? itemCatalog.Get(output) : null;
            var title = item?.DisplayName ?? output;
            var remaining = Math.Max(0, end - NowUnix());
            var gold = _profile.progression?.gold ?? 0;
            var terms = _profile.workshop_rush;
            var rushGold = Math.Max(1, terms?.gold ?? RushGold);
            var rushSeconds = Math.Max(1, terms?.seconds ?? RushSeconds);
            var batchMax = Math.Clamp(terms?.max_boost_count ?? 0, 1, CharacterProfileService.WorkshopRushMaxBatch);
            var legacyGold = terms?.max_gold_count is not > 0;
            var goldBatchMax = legacyGold ? CharacterProfileService.WorkshopLegacyGoldMaxBatch :
                Math.Min(terms.max_gold_count, CharacterProfileService.WorkshopRushMaxBatch);
            var price = rushGold.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"));
            var choices = new List<ExpeditionWorkshopLayout.RushChoice>(4)
            {
                RushOption("", "Золото", $"{price} золота · есть {gold.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"))}",
                    ExpeditionResourceIcons.Get("gold"), (int)Math.Clamp(gold / rushGold, 0, goldBatchMax),
                    rushSeconds, rushGold, gold, legacyGold),
            };
            foreach (var boost in CraftBoosts)
            {
                var definition = itemCatalog != null ? itemCatalog.Get(boost.id) : null;
                var quantity = CountDef(_profile, boost.id);
                choices.Add(RushOption(boost.id, definition?.DisplayName ?? boost.name, $"В сундуке {quantity} шт.",
                    itemCatalog != null ? itemCatalog.GetDisplayIcon(definition) : null, Math.Min(quantity, batchMax),
                    RushBoostSeconds(terms, boost.id, boost.seconds)));
            }
            _rushTimerEnd = end;
            _expeditionLayout.OpenRushConfirmation(title, item?.Quality, choices, remaining, (boostId, count) =>
            {
                if (!string.Equals(scope, LocalAccountCacheScope.Current, StringComparison.Ordinal) ||
                    !CanOpenRush(slot) || GetWorkshopOut(slot) != output || GetWorkshopEnd(slot) != end)
                {
                    _expeditionLayout.SetJobFeedback("Изготовление изменилось. Проверьте верстак.");
                    return;
                }
                var payingGold = string.IsNullOrEmpty(boostId);
                var canPay = payingGold ? (_profile.progression?.gold ?? 0) >= (long)rushGold * count
                    : CountDef(_profile, boostId) >= count;
                if (!canPay)
                {
                    _expeditionLayout.SetJobFeedback("Не хватает выбранного ресурса для ускорения.");
                    return;
                }
                if (_lastRush.scope != scope || _lastRush.slot != slot || _lastRush.endsAt != end ||
                    _lastRush.output != output || _lastRush.boost != boostId || _lastRush.count != count || string.IsNullOrEmpty(_lastRush.request))
                    _lastRush = (scope, slot, end, output, boostId, count, Guid.NewGuid().ToString());
                var requestId = _lastRush.request;
                var expectedSeconds = payingGold ? rushSeconds : RushBoostSeconds(terms, boostId, 0);
                if (expectedSeconds <= 0) expectedSeconds = Array.Find(CraftBoosts, x => x.id == boostId).seconds;
                _ = RunCraftRequestAsync(ct => payingGold && legacyGold && count > 1
                    ? CharacterProfileService.WorkshopLegacyGoldRushAsync(slot, output, end, requestId, rushGold, expectedSeconds, count, ct)
                    : CharacterProfileService.WorkshopCraftRushAsync(slot, boostId, output, end, requestId,
                        payingGold ? rushGold : 0, expectedSeconds, count, ct),
                    ExpeditionCue.CraftStart);
            });
        }

        private static int RushBoostSeconds(WorkshopRushTerms terms, string id, int fallback)
        {
            if (terms?.boosts != null)
                foreach (var row in terms.boosts)
                    if (row != null && row.def_id == id && row.seconds > 0) return row.seconds;
            return fallback;
        }

        private static ExpeditionWorkshopLayout.RushChoice RushOption(string id, string title, string cost, Sprite icon,
            int maxCount, int seconds, int goldPerUse = 0, long availableGold = 0, bool legacyGold = false)
        {
            return new ExpeditionWorkshopLayout.RushChoice
            {
                definitionId = id, title = title, cost = cost, icon = icon, maxCount = maxCount, seconds = seconds,
                goldPerUse = goldPerUse, availableGold = availableGold, legacyGold = legacyGold,
            };
        }

        private bool CanOpenRush(int slot) => !_craftRequestInFlight && _profile != null && _profile.ok &&
            WorkshopState(slot) == WorkshopSlotState.Busy;

        private async Task ClaimAtSlot(int slotIndex)
        {
            await RunCraftRequestAsync(ct => CharacterProfileService.WorkshopCraftClaimAsync(slotIndex, ct), ExpeditionCue.RewardClaim);
        }

        private async Task RunCraftRequestAsync(Func<CancellationToken, Task<CharacterGetRpcResponse>> request, ExpeditionCue successCue,
            string quoteOutputId = null, Action afterSuccess = null)
        {
            if (_craftRequestInFlight) return;
            SyncCraftQuoteScope();
            var requestScope = _quoteAccountScope;
            var requestGeneration = ++_craftQuoteGeneration;
            var requestOwner = _activeCraftRequest = ++_craftRequestSerial;
            _craftRequestInFlight = true;
            if (_expeditionLayout != null) UpdateWorkbenchJobs();
            foreach (var button in new[] { _createButton, _claimButton, _rushButton })
                if (button != null) button.interactable = false;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var craftConfirmed = false;
            try
            {
                var resp = await request(ct).ConfigureAwait(true);
                if (this == null || ct.IsCancellationRequested) return;
                SyncCraftQuoteScope();
                if (requestOwner != _activeCraftRequest || requestGeneration != _craftQuoteGeneration ||
                    !string.Equals(requestScope, _quoteAccountScope, StringComparison.Ordinal)) return;
                if (resp == null || !resp.ok)
                {
                    if (resp?.err == "craft_quote_changed" && !ApplyChangedCraftQuote(resp.craft_quote, quoteOutputId, requestScope, requestGeneration)) return;
                    if (resp?.err == "workshop_rush_quote_changed" && resp.workshop_rush != null && _profile != null)
                        _profile.workshop_rush = resp.workshop_rush;
                    if (resp?.local_gold_rush_requested > 1 ||
                        resp?.err == "workshop_busy" || resp?.err == "workshop_slot_changed" || resp?.err == "craft_already_ready" ||
                        resp?.err == "workshop_rush_quote_changed" || resp?.err == "rush_batch_exceeds_remaining")
                    {
                        var latest = await CharacterProfileService.GetAsync(ct).ConfigureAwait(true);
                        if (this == null || ct.IsCancellationRequested || requestOwner != _activeCraftRequest ||
                            !string.Equals(requestScope, LocalAccountCacheScope.Current, StringComparison.Ordinal)) return;
                        if (latest != null && latest.ok)
                        {
                            _profile = latest;
                            ApplyProfile(latest);
                        }
                    }
                    ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                    var reason = resp == null ? "нет ответа от мастерской" : ErrToRu(resp.err);
                    var message = resp?.local_gold_rush_applied > 0
                        ? $"Подтверждено ускорений: {resp.local_gold_rush_applied} из {resp.local_gold_rush_requested}. {reason}"
                        : "Ошибка: " + reason;
                    if (hintText != null) hintText.text = message;
                    if (_inspectingWorkshopJob) _expeditionLayout?.SetJobFeedback(message);
                    else _expeditionLayout?.SetRecipeFeedback(message);
                    return;
                }
                craftConfirmed = true;
                ExpeditionAudio.Play(successCue);
                _profile = resp;
                ApplyProfile(resp);
                PlayerGuidanceService.RequestRefresh(true);
                afterSuccess?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (this == null || ct.IsCancellationRequested) return;
                SyncCraftQuoteScope();
                if (requestOwner != _activeCraftRequest || requestGeneration != _craftQuoteGeneration ||
                    !string.Equals(requestScope, _quoteAccountScope, StringComparison.Ordinal)) return;
                const string ConnectionLost = "Связь с мастерской прервана. Попробуйте ещё раз.";
                if (hintText != null) hintText.text = ConnectionLost;
                if (_inspectingWorkshopJob) _expeditionLayout?.SetJobFeedback(ConnectionLost);
                else _expeditionLayout?.SetRecipeFeedback(ConnectionLost);
                if (!craftConfirmed) ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                Debug.LogWarning("[Workshop] Craft request failed: " + e.Message);
            }
            finally
            {
                if (this != null && requestOwner == _activeCraftRequest)
                {
                    _craftRequestInFlight = false;
                    _activeCraftRequest = 0;
                    if (_expeditionLayout != null) UpdateWorkbenchJobs();
                    UpdateDetailPanel();
                }
            }
        }

        private void RebuildRecipeList()
        {
            if (_recipeContent == null || itemCatalog == null || _profile == null || !_profile.ok || _selectedSlot < 0)
                return;

            foreach (var row in _recipeRows)
            {
                if (row == null) continue;
                row.SetActive(false);
                if (Application.isPlaying) Destroy(row); else DestroyImmediate(row);
            }
            _recipeRows.Clear();

            var learnedRecipes = new List<ItemDefinition>();
            foreach (var def in itemCatalog.EnumerateDefinitions())
            {
                if (def == null || def.Kind != ItemKind.Equipment) continue;
                if ((int)def.Slot != _selectedSlot) continue;
                if (string.IsNullOrEmpty(def.CraftRecipeId)) continue;
                if (!IsRecipeLearnedForCraft(def.CraftRecipeId)) continue;
                if (def.Tier < 1 || def.Tier > 3) continue;
                learnedRecipes.Add(def);
            }
            learnedRecipes.Sort((left, right) =>
            {
                var quality = right.Quality.CompareTo(left.Quality);
                if (quality != 0) return quality;
                var tier = right.Tier.CompareTo(left.Tier);
                return tier != 0 ? tier : StringComparer.Ordinal.Compare(left.ItemId, right.ItemId);
            });

            string firstLearnedId = null;
            foreach (var def in learnedRecipes)
            {

                if (firstLearnedId == null)
                    firstLearnedId = def.ItemId;

                var line = new GameObject("Recipe_" + def.ItemId, typeof(RectTransform), typeof(Image), typeof(Button));
                var rt = line.GetComponent<RectTransform>();
                rt.SetParent(_recipeContent, false);
                line.GetComponent<Image>().color = RecipeRowQualityTint(def.Quality);
                ExpeditionWorkshopLayout.SetRecipeArtwork(line, itemCatalog.GetDisplayIcon(def), def.Quality, def.Tier);
                var le = line.AddComponent<LayoutElement>();
                le.minHeight = 48f;
                var bt = line.GetComponent<Button>();
                var title = string.IsNullOrEmpty(def.DisplayName) ? def.ItemId : def.DisplayName;
                var lineTitle = title + " (T" + def.Tier + ", " + WorkshopCraftRules.QualityRu(def.Quality) + ")";
                CreateUiText("Txt", line.transform, lineTitle, 30, TextAnchor.MiddleLeft,
                    new Vector2(.15f, 0f), new Vector2(1f, 1f), new Vector2(10f, 3f), new Vector2(-270f, -3f));
                AddRecipeOwnedStatusLabel(line.transform, def);
                var idCopy = def.ItemId;
                bt.onClick.AddListener(() =>
                {
                    _selectedOutputDefId = idCopy;
                    UpdateDetailPanel();
                });
                _recipeRows.Add(line);
            }

            if (_recipeRows.Count == 0 && _recipeHeader != null)
            {
                _recipeHeader.text = SlotRu[_selectedSlot] + ": нет изученных рецептов для этого слота";
                if (_expeditionLayout != null)
                {
                    var empty = new GameObject("NoRecipes", typeof(RectTransform), typeof(LayoutElement));
                    empty.transform.SetParent(_recipeContent, false);
                    empty.GetComponent<LayoutElement>().minHeight = 130f;
                    CreateUiText("Hint", empty.transform,
                        "Изучайте рецепты, найденные в шахте. Здесь появятся доступные варианты снаряжения.",
                        24, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one,
                        new Vector2(20f, 8f), new Vector2(-20f, -8f));
                    _recipeRows.Add(empty);
                }
            }

            AutoSelectFirstLearnedRecipe(firstLearnedId);
            UpdateItemStatsVisibility();
        }

        private void AddRecipeOwnedStatusLabel(Transform recipeLine, ItemDefinition def)
        {
            if (recipeLine == null || def == null) return;

            var go = new GameObject("OwnedStatus", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(recipeLine, false);
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.sizeDelta = new Vector2(260f, 0f);
            rt.anchoredPosition = new Vector2(-8f, 0f);

            var le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 260f;
            le.minWidth = 260f;
            le.flexibleWidth = 0f;
            le.ignoreLayout = true;

            var owned = PlayerOwnsEquipmentItem(def.ItemId);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.font = TMP_Settings.defaultFontAsset;
            tmp.fontSize = 24;
            tmp.alignment = TextAlignmentOptions.MidlineRight;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.raycastTarget = false;
            tmp.text = owned ? "есть в наличии" : "нет в наличии";
            tmp.color = owned ? RecipeOwnedGreen : RecipeMissingOrange;
        }

        private bool PlayerOwnsEquipmentItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId) || _profile == null || !_profile.ok)
                return false;

            if (_profile.equipment_def_ids != null)
            {
                for (var i = 0; i < _profile.equipment_def_ids.Length; i++)
                {
                    if (string.Equals(_profile.equipment_def_ids[i], itemId, StringComparison.Ordinal))
                        return true;
                }
            }

            if (_profile.inventory_def_ids == null || _profile.inventory_counts == null)
                return false;

            var len = Math.Min(_profile.inventory_def_ids.Length, _profile.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (_profile.inventory_counts[i] < 1) continue;
                if (string.Equals(_profile.inventory_def_ids[i], itemId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>При выборе слота сразу фокусируем первый выученный рецепт.</summary>
        private void AutoSelectFirstLearnedRecipe(string firstLearnedId)
        {
            if (_selectedSlot < 0)
            {
                _selectedOutputDefId = null;
                return;
            }

            if (!string.IsNullOrEmpty(_selectedOutputDefId) && itemCatalog != null)
            {
                var cur = itemCatalog.Get(_selectedOutputDefId);
                if (cur != null && cur.Kind == ItemKind.Equipment &&
                    (int)cur.Slot == _selectedSlot &&
                    !string.IsNullOrEmpty(cur.CraftRecipeId) &&
                    IsRecipeLearnedForCraft(cur.CraftRecipeId) &&
                    cur.Tier >= 1 && cur.Tier <= 3)
                    return;
            }

            _selectedOutputDefId = firstLearnedId;
        }

        private void UpdateButtonsRootVisibility()
        {
            if (_buttonsRoot != null)
                _buttonsRoot.gameObject.SetActive(_selectedSlot >= 0);
        }

        private bool SlotHasLearnedRecipes(int slotIndex)
        {
            if (itemCatalog == null || _profile == null || !_profile.ok || slotIndex < 0)
                return false;

            foreach (var def in itemCatalog.EnumerateDefinitions())
            {
                if (def == null || def.Kind != ItemKind.Equipment) continue;
                if ((int)def.Slot != slotIndex) continue;
                if (string.IsNullOrEmpty(def.CraftRecipeId)) continue;
                if (!IsRecipeLearnedForCraft(def.CraftRecipeId)) continue;
                if (def.Tier < 1 || def.Tier > 3) continue;
                return true;
            }

            return false;
        }

        private void UpdateItemStatsVisibility()
        {
            if (_itemStatsText == null) return;
            var show = _selectedSlot >= 0 && (WorkshopState(_selectedSlot) != WorkshopSlotState.Empty || SlotHasLearnedRecipes(_selectedSlot));
            _itemStatsText.gameObject.SetActive(show);
        }

        private void UpdateSlotSelectionVisual()
        {
            if (_slotSelectionOutlines == null) return;
            for (var i = 0; i < _slotSelectionOutlines.Length; i++)
            {
                var outline = _slotSelectionOutlines[i];
                if (outline != null)
                    outline.enabled = i == _selectedSlot;
            }
        }

        private void UpdateDetailPanel()
        {
            if (_detailText == null) return;
            UpdateButtonsRootVisibility();
            if (_profile == null || !_profile.ok || _selectedSlot < 0)
            {
                _lastSelectedDetailState = -1;
                _detailText.text = "";
                UpdateItemStatsPreview(null);
                UpdateCreateButtonVisual(false, null, false, null);
                if (_createButton != null) _createButton.interactable = false;
                if (_claimButton != null) _claimButton.gameObject.SetActive(false);
                if (_rushButton != null) _rushButton.gameObject.SetActive(false);
                return;
            }

            var st = WorkshopState(_selectedSlot);
            _lastSelectedDetailState = (int)st;
            if (st == WorkshopSlotState.Ready && (_expeditionLayout == null || _inspectingWorkshopJob))
            {
                var oid = GetWorkshopOut(_selectedSlot);
                var def = itemCatalog != null ? itemCatalog.Get(oid) : null;
                _detailText.text = "Готово: " + (def != null ? def.DisplayName : oid) + " — заберите в сундук.";
                UpdateItemStatsPreview(def, "Изделие готово. Заберите его в сундук.");
                UpdateCreateButtonVisual(false, null, false, null);
                if (_createButton != null) _createButton.interactable = false;
                if (_rushButton != null) _rushButton.gameObject.SetActive(false);
                if (_claimButton != null)
                {
                    _claimButton.gameObject.SetActive(true);
                    _claimButton.interactable = !_craftRequestInFlight;
                }
                return;
            }

            if (st == WorkshopSlotState.Busy && (_expeditionLayout == null || _inspectingWorkshopJob))
            {
                var oid = GetWorkshopOut(_selectedSlot);
                var def = itemCatalog != null ? itemCatalog.Get(oid) : null;
                var craftTitle = (def != null && !string.IsNullOrEmpty(def.DisplayName)) ? def.DisplayName : (def != null ? def.ItemId : oid);
                _detailText.text = "Идёт крафт: " + craftTitle;
                UpdateItemStatsPreview(def, "Ускорить можно за золото или предмет из сундука.");
                UpdateCreateButtonVisual(false, null, false, null);
                if (_createButton != null) _createButton.interactable = false;
                if (_claimButton != null) _claimButton.gameObject.SetActive(false);
                if (_rushButton != null)
                {
                    _rushButton.gameObject.SetActive(_expeditionLayout != null);
                    _rushButton.interactable = CanOpenRush(_selectedSlot);
                }
                return;
            }

            if (_claimButton != null) _claimButton.gameObject.SetActive(false);
            if (_rushButton != null) _rushButton.gameObject.SetActive(false);

            if (string.IsNullOrEmpty(_selectedOutputDefId))
            {
                _detailText.text = "Выберите рецепт в списке.";
                UpdateItemStatsPreview(null);
                UpdateCreateButtonVisual(false, null, false, null);
                if (_createButton != null) _createButton.interactable = false;
                return;
            }

            var od = itemCatalog.Get(_selectedOutputDefId);
            var recipeLearned = od != null && IsRecipeLearnedForCraft(od.CraftRecipeId);
            var inputs = ReadCraftInputs(od, _selectedSlot);
            var (needOre, needGold, needIngotN, ingotId, needTess) = inputs.Required;

            var sb = new StringBuilder();
            sb.AppendLine("Требования:");
            sb.AppendLine($"Руда × {needOre}, золото × {needGold}");
            if (needIngotN > 0 && !string.IsNullOrEmpty(ingotId))
                sb.AppendLine($"{ResolveItemDisplayName(ingotId)} × {needIngotN}");
            if (needTess > 0)
                sb.AppendLine($"{ResolveItemDisplayName("tesseract")} × {needTess}");

            AppendFodderLines(sb, od);

            sb.Append($"Время: {FormatDuration(DisplayedCraftDuration(od))}");
            _detailText.supportRichText = true;
            _detailText.text = sb.ToString();
            var acquisition = recipeLearned || od == null ? null : WorkshopCraftRules.RecipeAcquisition(od);
            if (acquisition != null)
            {
                var next = CountDef(_profile, od.CraftRecipeId) > 0
                    ? "Чертёж уже в сундуке. Изучите его на экране «Герой»."
                    : "Изучите чертёж, чтобы начать изготовление.";
                acquisition = next + "\n" + acquisition;
            }
            UpdateItemStatsPreview(od, acquisition);

            var ore = inputs.OreOwned;
            var gold = inputs.GoldOwned;
            var ing = inputs.IngotsOwned;
            var tess = inputs.TesseractsOwned;
            var fodderOk = inputs.FodderReady;
            var resOk = inputs.ResourcesReady;
            var canCraft = inputs.Enough && CanOfferCraft(od, recipeLearned, !HasRunningWorkshopCraft());
            UpdateCreateButtonVisual(canCraft, od, true, BuildCraftShortfallLines(od, ore, gold, ing, tess, needOre, needGold, needIngotN, ingotId, needTess, fodderOk, resOk));
            if (_createButton != null)
                _createButton.interactable = canCraft && !_craftRequestInFlight;
            if (_expeditionLayout != null)
            {
                var materials = new List<ExpeditionWorkshopLayout.MaterialState>(4)
                {
                    new() { icon = Project.UI.ExpeditionResourceIcons.Get("ore"), name = "Руда", owned = ore, required = needOre },
                    new() { icon = Project.UI.ExpeditionResourceIcons.Get("gold"), name = "Золото", owned = gold, required = needGold }
                };
                if (needIngotN > 0)
                    materials.Add(new ExpeditionWorkshopLayout.MaterialState { icon = itemCatalog.GetDisplayIcon(itemCatalog.Get(ingotId)),
                        name = ResolveItemDisplayName(ingotId), owned = ing, required = needIngotN });
                if (needTess > 0)
                    materials.Add(new ExpeditionWorkshopLayout.MaterialState { icon = itemCatalog.GetDisplayIcon(itemCatalog.Get("tesseract")),
                        name = "Тессеракт", owned = tess, required = needTess });
                var fodderDef = FindFodderDefinition(od);
                var prerequisite = fodderDef != null ? new ExpeditionWorkshopLayout.PrerequisiteState
                { icon = itemCatalog.GetDisplayIcon(fodderDef), name = fodderDef.DisplayName, quality = fodderDef.Quality, tier = fodderDef.Tier, owned = fodderOk } : default;
                _expeditionLayout.SetMaterials(materials.ToArray(), prerequisite);
            }
        }

        private void UpdateCreateButtonVisual(bool canCraft, ItemDefinition od, bool recipeSelected, string shortfallText)
        {
            if (_createButton == null) return;
            WorkshopRecipePanelSetup.EnsureCreateButtonStatusUi(_createButton, out _createButtonLabel, out _createButtonStatusIcon);

            if (_expeditionLayout != null)
            {
                _createButton.gameObject.SetActive(!_inspectingWorkshopJob && recipeSelected && od != null &&
                    IsRecipeLearnedForCraft(od.CraftRecipeId));
                if (_createButtonStatusIcon != null) _createButtonStatusIcon.gameObject.SetActive(false);
                if (_createButtonLabel != null)
                {
                    _createButtonLabel.text = canCraft ? "Создать" : HasRunningWorkshopCraft() ? "Верстак занят" :
                        _selectedSlot >= 0 && WorkshopState(_selectedSlot) == WorkshopSlotState.Ready ? "Заберите готовое изделие" : "Не хватает материалов";
                    _createButtonLabel.color = canCraft && !_craftRequestInFlight
                        ? ExpeditionWorkshopLayout.Ink : ExpeditionWorkshopLayout.Ivory;
                }
                return;
            }

            var showStatus = recipeSelected && od != null;
            if (_createButtonStatusIcon != null)
            {
                _createButtonStatusIcon.gameObject.SetActive(showStatus);
                if (showStatus)
                {
                    _createButtonStatusIcon.text = canCraft ? "✓" : "✗";
                    _createButtonStatusIcon.color = canCraft ? WorkshopCanCraftColor : WorkshopCannotCraftColor;
                }
            }

            if (_createButtonLabel == null) return;
            if (!showStatus)
            {
                _createButtonLabel.text = "Создать";
                _createButtonLabel.color = new Color(0.94f, 0.92f, 0.86f);
                return;
            }

            if (canCraft)
            {
                _createButtonLabel.text = "Создать";
                _createButtonLabel.color = new Color(0.94f, 0.92f, 0.86f);
                return;
            }

            if (string.IsNullOrEmpty(shortfallText))
            {
                _createButtonLabel.text = "Создать";
                _createButtonLabel.color = new Color(0.94f, 0.92f, 0.86f);
                return;
            }

            var shortfallHex = ColorUtility.ToHtmlStringRGB(WorkshopShortfallColor);
            _createButtonLabel.supportRichText = true;
            _createButtonLabel.text = $"Создать\n<color=#{shortfallHex}>{shortfallText}</color>";
            _createButtonLabel.color = new Color(0.94f, 0.92f, 0.86f);
        }

        private void SyncCraftQuoteScope()
        {
            var scope = Project.Nakama.LocalAccountCacheScope.Current;
            if (string.Equals(scope, _quoteAccountScope, StringComparison.Ordinal)) return;
            _quoteAccountScope = scope; _serverIngotQuotes.Clear(); _craftQuoteGeneration++;
        }
        private bool ApplyChangedCraftQuote(WorkshopCraftQuote quote, string requestedOutput, string requestedScope, int requestGeneration)
        {
            SyncCraftQuoteScope();
            if (!string.Equals(requestedScope, _quoteAccountScope, StringComparison.Ordinal) || requestGeneration != _craftQuoteGeneration ||
                _selectedOutputDefId != requestedOutput || quote == null || quote.schema != 1 || quote.output_def_id != requestedOutput || string.IsNullOrEmpty(requestedOutput) ||
                itemCatalog == null || itemCatalog.Get(requestedOutput) == null || quote.ingot_n < 0 || quote.ingot_n > 1000000000) return false;
            _serverIngotQuotes[requestedOutput] = quote.ingot_n;
            RefreshBlueprintAvailability();
            return true;
        }
        private void GetDisplayedCraftCost(ItemDefinition item, out int ore, out int gold, out int ingots, out string ingotId, out int tesseracts)
        {
            SyncCraftQuoteScope();
            WorkshopCraftRules.GetCraftCost(item, out ore, out gold, out ingots, out ingotId, out tesseracts);
            if (item != null && _serverIngotQuotes.TryGetValue(item.ItemId, out var quoted)) ingots = quoted;
        }

        private readonly struct CraftInputs
        {
            public readonly long OreOwned, GoldOwned;
            public readonly int IngotsOwned, TesseractsOwned;
            public readonly (int Ore, int Gold, int Ingots, string IngotId, int Tesseracts) Required;
            public readonly bool FodderReady, ResourcesReady;
            public bool Enough => FodderReady && ResourcesReady;

            public CraftInputs(long ore, long gold, int ingots, int tesseracts,
                (int Ore, int Gold, int Ingots, string IngotId, int Tesseracts) required, bool fodderReady)
            {
                OreOwned = ore;
                GoldOwned = gold;
                IngotsOwned = ingots;
                TesseractsOwned = tesseracts;
                Required = required;
                FodderReady = fodderReady;
                ResourcesReady = ore >= required.Ore && gold >= required.Gold && ingots >= required.Ingots &&
                    tesseracts >= required.Tesseracts;
            }
        }

        private CraftInputs ReadCraftInputs(ItemDefinition item, int slot)
        {
            GetDisplayedCraftCost(item, out var needOre, out var needGold, out var needIngots, out var ingotId, out var needTesseracts);
            var ore = _profile.progression?.ore ?? 0;
            var gold = _profile.progression?.gold ?? 0;
            var ingots = string.IsNullOrEmpty(ingotId) ? 0 : CountDef(_profile, ingotId);
            var tesseracts = CountDef(_profile, "tesseract");
            return new CraftInputs(ore, gold, ingots, tesseracts, (needOre, needGold, needIngots, ingotId, needTesseracts),
                CraftFodderOk(item, slot));
        }

        private string BuildCraftShortfallLines(
            ItemDefinition od,
            long ore, long gold, int ing, int tess,
            int needOre, int needGold, int needIngotN, string ingotId, int needTess,
            bool fodderOk, bool resOk)
        {
            if (od == null) return "";
            var parts = new List<string>();
            if (!resOk)
            {
                if (ore < needOre) parts.Add($"руда {ore}/{needOre}");
                if (gold < needGold) parts.Add($"золото {gold}/{needGold}");
                if (needIngotN > 0 && !string.IsNullOrEmpty(ingotId) && ing < needIngotN)
                    parts.Add($"{IngotShortRu(ingotId)} {ing}/{needIngotN}");
                if (needTess > 0 && tess < needTess)
                    parts.Add($"тесс. {tess}/{needTess}");
            }

            if (!fodderOk)
                parts.Add(FodderShortRu(od));

            return parts.Count == 0 ? "" : string.Join(", ", parts);
        }

        private static string IngotShortRu(string ingotId) => ingotId switch
        {
            "ingot_green" => "слиток зел.",
            "ingot_blue" => "слиток син.",
            "ingot_purple" => "слиток фиол.",
            _ => ingotId
        };

        private string FodderShortRu(ItemDefinition od)
        {
            if (od == null) return "нет поглощаемого предмета";
            var fodder = FindFodderDefinition(od);
            if (fodder != null)
            {
                var name = string.IsNullOrEmpty(fodder.DisplayName) ? fodder.ItemId : fodder.DisplayName;
                return $"нужен: {name}";
            }

            var t = od.Tier < 1 ? 1 : od.Tier > 3 ? 3 : od.Tier;
            return od.Quality switch
            {
                ItemQualityTier.Normal when t == 2 => "нужна легенда T1",
                ItemQualityTier.Normal when t == 3 => "нужна легенда T2",
                ItemQualityTier.Rare => $"нужен обычный T{t}",
                ItemQualityTier.Epic => $"нужен редкий T{t}",
                ItemQualityTier.Legendary => $"нужен эпик T{t}",
                _ => "нет поглощаемого предмета"
            };
        }

        private void UpdateItemStatsPreview(ItemDefinition def, string note = null)
        {
            if (_expeditionLayout != null)
            {
                var icon = def != null && itemCatalog != null ? itemCatalog.GetDisplayIcon(def) : null;
                if (_inspectingWorkshopJob)
                {
                    var title = def?.DisplayName ?? _selectedOutputDefId;
                    var message = title != null ? note : _profile == null ? "Загружаем мастерскую…" : "Выберите изученный рецепт в чертежах.";
                    var stats = DescribeWorkshopStats(def).Where(s => s.Icon != null).Select(s => (s.Icon, s.Value)).ToArray();
                    _expeditionLayout.SetJobPreview(icon, title, def?.Quality, stats, def?.Description, message, def?.Tier ?? 0);
                    return;
                }
                var summary = string.Join(" · ", DescribeWorkshopStats(def).Select(s => s.BlueprintText));
                _expeditionLayout.SetPreview(icon, def != null ? EquipmentSlotView.QualitySlotColor(def.Quality) : Color.clear,
                    def != null ? def.DisplayName : null, summary, def?.Description,
                    def != null ? "Время · " + FormatDuration(DisplayedCraftDuration(def)) : null,
                    note ?? (def == null ? "Откройте изученный рецепт во вкладке «Чертежи»." : null), def?.Tier ?? 0);
                return;
            }
            if (_itemStatsText == null) return;
            UpdateItemStatsVisibility();
            if (!_itemStatsText.gameObject.activeSelf) return;
            _itemStatsText.supportRichText = true;
            _itemStatsText.color = WorkshopNeutralTextColor;
            if (def == null)
            {
                _itemStatsText.text = "Выберите рецепт — здесь будут характеристики создаваемого предмета.";
                return;
            }

            _itemStatsText.text = BuildCraftStatsSummary(def);
        }

        private static IEnumerable<(string Icon, string Value, string BlueprintText)> DescribeWorkshopStats(ItemDefinition item)
        {
            if (item == null) yield break;
            if (item.Slot == EquipmentSlotId.Relic)
            {
                var amount = System.Text.RegularExpressions.Regex.Match(item.Description ?? "", @"\d+").Value;
                var id = item.ItemId ?? "";
                if (amount.Length > 0 && id.StartsWith("relic_capacitor_", StringComparison.Ordinal))
                    yield return ("stat-mana", "+" + amount, "+" + amount + " маны за ход");
                else if (amount.Length > 0 && id.StartsWith("relic_bastion_", StringComparison.Ordinal))
                    yield return ("stat-armor", "−" + amount + "%", "−" + amount + "% входящего урона");
                else if (amount.Length > 0 && id.StartsWith("relic_echo_", StringComparison.Ordinal))
                    yield return ("stat-healing", "+" + amount + "%", "+" + amount + "% к лечению");
                else
                    yield return (null, "", "Эффект реликвии");
                yield break;
            }
            foreach (var (id, icon) in WorkshopStats)
            {
                var points = id == StatId.CritChance;
                var value = item.GetStatValue(id) * (points ? 100f : 1f);
                if (Mathf.Abs(value) < .0001f) continue;
                var formatted = value.ToString("+0.##;-0.##", CultureInfo.GetCultureInfo("ru-RU"));
                yield return (icon, formatted + (points ? "%" : ""), StatNameRu(id) + " " + formatted + (points ? " п.п." : ""));
            }
        }

        private string BuildCraftStatsSummary(ItemDefinition def)
        {
            if (def == null) return "";
            var order = new[] { StatId.Hp, StatId.Damage, StatId.Armor, StatId.Healing, StatId.CritChance };
            var lines = new List<string>();
            foreach (var sid in order)
            {
                var v = def.GetStatValue(sid);
                if (Mathf.Abs(v) < 0.0001f) continue;
                lines.Add(FormatCraftStatLine(sid, v));
            }

            var title = string.IsNullOrEmpty(def.DisplayName) ? def.ItemId : def.DisplayName;
            var qualityRu = WorkshopCraftRules.QualityRu(def.Quality);
            var previewColor = def.ColorDisplayName;
            if (_expeditionLayout != null)
                previewColor = def.Quality switch
                {
                    ItemQualityTier.Normal => new Color32(146, 195, 167, 255),
                    ItemQualityTier.Rare => new Color32(135, 184, 213, 255),
                    ItemQualityTier.Epic => new Color32(187, 157, 209, 255),
                    _ => ExpeditionWorkshopLayout.Amber
                };
            var coloredTitle = ColorizeRichText(title, previewColor);
            var coloredQuality = ColorizeRichText(qualityRu, previewColor);
            var head = $"{coloredTitle}  ·  T{def.Tier}, {coloredQuality}";
            if (def.Slot == EquipmentSlotId.Relic)
                return head + "\n" + def.Description;
            if (lines.Count == 0)
                return head + "\n— в каталоге нет бонусов к статам (или они нулевые).";
            return head + "\n" + string.Join("\n", lines);
        }

        private static string FormatCraftStatLine(string statId, float value)
        {
            var title = StatNameRu(statId);
            if (statId == StatId.CritChance)
                return $"{title}: {Mathf.RoundToInt(value * 100f)}%";
            return $"{title}: {Mathf.RoundToInt(value)}";
        }

        private static string StatNameRu(string statId) => statId switch
        {
            StatId.Hp => "Здоровье",
            StatId.Damage => "Урон",
            StatId.Armor => "Броня",
            StatId.Healing => "Лечение",
            StatId.CritChance => "Шанс крита",
            _ => statId
        };

        private static Color RecipeRowQualityTint(ItemQualityTier q) => q switch
        {
            ItemQualityTier.Normal => new Color(0.14f, 0.22f, 0.16f, 0.92f),
            ItemQualityTier.Rare => new Color(0.13f, 0.17f, 0.26f, 0.92f),
            ItemQualityTier.Epic => new Color(0.22f, 0.15f, 0.26f, 0.92f),
            ItemQualityTier.Legendary => new Color(0.26f, 0.20f, 0.12f, 0.92f),
            _ => new Color(0.20f, 0.17f, 0.16f, 0.95f),
        };

        private static string ColorizeRichText(string text, Color color)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var hex = ColorUtility.ToHtmlStringRGB(color);
            return $"<color=#{hex}>{text}</color>";
        }

        private string ResolveItemDisplayName(string itemId)
        {
            if (string.IsNullOrEmpty(itemId) || itemCatalog == null)
                return itemId ?? "";
            var def = itemCatalog.Get(itemId);
            if (def == null || string.IsNullOrEmpty(def.DisplayName))
                return itemId;
            return def.DisplayName;
        }

        private ItemDefinition FindEquipmentDef(int slotIndex, int tier, ItemQualityTier quality)
        {
            if (itemCatalog == null) return null;

            // 1) То, что сервер реально поглотит первым: экип слота, затем инвентарь.
            var owned = FindOwnedFodderDef(slotIndex, tier, quality);
            if (owned != null) return owned;

            // 2) Каноническая линейка крафта (eq_*), иначе старые тестовые helm_rusty / gloves_basic.
            ItemDefinition anyMatch = null;
            ItemDefinition craftLineMatch = null;
            foreach (var def in itemCatalog.EnumerateDefinitions())
            {
                if (!EquipmentMatchesSlotTierQuality(def, slotIndex, tier, quality))
                    continue;
                anyMatch ??= def;
                var id = def.ItemId ?? "";
                if (id.StartsWith("eq_", StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrEmpty(def.CraftRecipeId))
                {
                    craftLineMatch = def;
                    break;
                }
            }

            return craftLineMatch ?? anyMatch;
        }

        private ItemDefinition FindOwnedFodderDef(int slotIndex, int tier, ItemQualityTier quality)
        {
            if (_profile == null || !_profile.ok || itemCatalog == null) return null;

            if (_profile.equipment_def_ids != null &&
                slotIndex >= 0 && slotIndex < _profile.equipment_def_ids.Length)
            {
                var eqId = _profile.equipment_def_ids[slotIndex];
                var eqDef = itemCatalog.Get(eqId);
                if (EquipmentMatchesSlotTierQuality(eqDef, slotIndex, tier, quality))
                    return eqDef;
            }

            if (_profile.inventory_def_ids == null || _profile.inventory_counts == null)
                return null;

            var len = Math.Min(_profile.inventory_def_ids.Length, _profile.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (_profile.inventory_counts[i] < 1) continue;
                var invDef = itemCatalog.Get(_profile.inventory_def_ids[i]);
                if (EquipmentMatchesSlotTierQuality(invDef, slotIndex, tier, quality))
                    return invDef;
            }

            return null;
        }

        private static bool EquipmentMatchesSlotTierQuality(
            ItemDefinition def, int slotIndex, int tier, ItemQualityTier quality)
        {
            if (def == null || def.Kind != ItemKind.Equipment) return false;
            if ((int)def.Slot != slotIndex) return false;
            if (def.Tier != tier) return false;
            return def.Quality == quality;
        }

        private ItemDefinition FindFodderDefinition(ItemDefinition od)
        {
            if (od == null || od.Kind != ItemKind.Equipment) return null;
            if (!string.IsNullOrEmpty(od.CraftItemId) && itemCatalog != null)
                return itemCatalog.Get(od.CraftItemId);

            var t = od.Tier < 1 ? 1 : od.Tier > 3 ? 3 : od.Tier;
            var q = od.Quality;
            if (q == ItemQualityTier.Normal)
            {
                if (t == 2) return FindEquipmentDef((int)od.Slot, 1, ItemQualityTier.Legendary);
                if (t == 3) return FindEquipmentDef((int)od.Slot, 2, ItemQualityTier.Legendary);
                return null;
            }

            if (q == ItemQualityTier.Rare)
                return FindEquipmentDef((int)od.Slot, t, ItemQualityTier.Normal);
            if (q == ItemQualityTier.Epic)
                return FindEquipmentDef((int)od.Slot, t, ItemQualityTier.Rare);
            if (q == ItemQualityTier.Legendary)
                return FindEquipmentDef((int)od.Slot, t, ItemQualityTier.Epic);
            return null;
        }

        private void AppendFodderLines(StringBuilder sb, ItemDefinition od)
        {
            if (od == null || od.Kind != ItemKind.Equipment) return;
            var fodder = FindFodderDefinition(od);
            if (fodder == null) return;

            var name = string.IsNullOrEmpty(fodder.DisplayName) ? fodder.ItemId : fodder.DisplayName;
            sb.AppendLine($"Поглощение: {ColorizeRichText(name, fodder.ColorDisplayName)}.");
        }

        private bool CraftFodderOk(ItemDefinition od, int slotIndex)
        {
            if (od == null || od.Kind != ItemKind.Equipment) return false;
            if (!string.IsNullOrEmpty(od.CraftItemId))
                return HasExactFodder(od.CraftItemId);

            var q = od.Quality;
            var t = od.Tier < 1 ? 1 : od.Tier > 3 ? 3 : od.Tier;
            if (q == ItemQualityTier.Normal)
            {
                if (t == 1) return true;
                if (t == 2) return HasLegendFodder(slotIndex, 1);
                if (t == 3) return HasLegendFodder(slotIndex, 2);
                return false;
            }

            if (q == ItemQualityTier.Rare) return HasQualityFodder(slotIndex, t, ItemQualityTier.Normal);
            if (q == ItemQualityTier.Epic) return HasQualityFodder(slotIndex, t, ItemQualityTier.Rare);
            if (q == ItemQualityTier.Legendary) return HasQualityFodder(slotIndex, t, ItemQualityTier.Epic);
            return false;
        }

        private bool HasExactFodder(string craftItemId)
        {
            if (string.IsNullOrEmpty(craftItemId) || _profile == null) return false;
            if (_profile.equipment_def_ids != null)
            {
                for (var i = 0; i < _profile.equipment_def_ids.Length; i++)
                {
                    if (string.Equals(_profile.equipment_def_ids[i], craftItemId, StringComparison.Ordinal))
                        return true;
                }
            }

            if (_profile.inventory_def_ids == null || _profile.inventory_counts == null) return false;
            var len = Math.Min(_profile.inventory_def_ids.Length, _profile.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (_profile.inventory_counts[i] < 1) continue;
                if (string.Equals(_profile.inventory_def_ids[i], craftItemId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private bool HasQualityFodder(int slotIndex, int tier, ItemQualityTier needQuality)
        {
            if (_profile == null || itemCatalog == null) return false;
            if (_profile.equipment_def_ids != null && slotIndex >= 0 && slotIndex < _profile.equipment_def_ids.Length)
            {
                var id = _profile.equipment_def_ids[slotIndex];
                if (QualityFodderMatches(id, slotIndex, tier, needQuality)) return true;
            }

            if (_profile.inventory_def_ids == null || _profile.inventory_counts == null) return false;
            var len = Math.Min(_profile.inventory_def_ids.Length, _profile.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (_profile.inventory_counts[i] < 1) continue;
                var id = _profile.inventory_def_ids[i];
                if (QualityFodderMatches(id, slotIndex, tier, needQuality)) return true;
            }

            return false;
        }

        private bool QualityFodderMatches(string defId, int slotIndex, int tier, ItemQualityTier needQuality)
        {
            if (string.IsNullOrEmpty(defId)) return false;
            var def = itemCatalog.Get(defId);
            if (def == null || def.Kind != ItemKind.Equipment) return false;
            if (def.Quality != needQuality) return false;
            if (def.Tier != tier) return false;
            return (int)def.Slot == slotIndex;
        }

        private bool HasLegendFodder(int slotIndex, int legendTier)
        {
            if (_profile == null || itemCatalog == null) return false;
            if (_profile.equipment_def_ids != null && slotIndex >= 0 && slotIndex < _profile.equipment_def_ids.Length)
            {
                var id = _profile.equipment_def_ids[slotIndex];
                if (LegendFodderMatches(id, slotIndex, legendTier)) return true;
            }
            if (_profile.inventory_def_ids == null || _profile.inventory_counts == null) return false;
            var len = Math.Min(_profile.inventory_def_ids.Length, _profile.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (_profile.inventory_counts[i] < 1) continue;
                var id = _profile.inventory_def_ids[i];
                if (LegendFodderMatches(id, slotIndex, legendTier)) return true;
            }
            return false;
        }

        private bool LegendFodderMatches(string defId, int slotIndex, int legendTier)
        {
            if (string.IsNullOrEmpty(defId)) return false;
            var def = itemCatalog.Get(defId);
            if (def == null || def.Kind != ItemKind.Equipment) return false;
            if (def.Quality != ItemQualityTier.Legendary) return false;
            if (def.Tier != legendTier) return false;
            return (int)def.Slot == slotIndex;
        }

        private void UpdateSlotTimersAndIcons()
        {
            if (_expeditionLayout != null)
            {
                UpdateWorkbenchJobs();
                return;
            }
            if (_slotTimers == null || _profile == null || !_profile.ok) return;
            if (_expeditionLayout == null) EnsureCraftSlotBusyGlowSprite();
            var becameReady = false;

            for (var i = 0; i < EquipmentSlots.Count; i++)
            {
                var wOut = GetWorkshopOut(i);
                var wEnd = GetWorkshopEnd(i);
                var crafting = !string.IsNullOrEmpty(wOut);
                if (_craftReadyAudio.Observe(i, crafting, crafting && wEnd <= NowUnix())) becameReady = true;
                ItemDefinition outDef = null;
                if (crafting && itemCatalog != null)
                    outDef = itemCatalog.Get(wOut);

                if (_slotIcons != null && _slotIcons[i] != null)
                {
                    if (crafting && itemCatalog != null)
                    {
                        var ic = outDef != null ? itemCatalog.GetDisplayIcon(outDef) : null;
                        _slotIcons[i].sprite = ic;
                        _slotIcons[i].color = Color.white;
                        _slotIcons[i].enabled = ic != null;
                    }
                    else
                    {
                        _slotIcons[i].sprite = null;
                        _slotIcons[i].color = new Color(1f, 1f, 1f, 0.12f);
                        if (_expeditionLayout != null) _slotIcons[i].enabled = false;
                    }
                }

                if (_slotBgImages != null && _slotBgImages[i] != null)
                {
                    if (crafting && craftSlotBusyGlowSprite != null)
                    {
                        _slotBgImages[i].sprite = craftSlotBusyGlowSprite;
                        var glow = outDef != null ? outDef.ColorDisplayName : Color.white;
                        if (glow.a < 0.01f) glow.a = 1f;
                        _slotBgImages[i].color = glow;
                    }
                    else
                    {
                        _slotBgImages[i].sprite = _slotBgDefaultSprites != null ? _slotBgDefaultSprites[i] : null;
                        _slotBgImages[i].color = _slotBgDefaultColors != null
                            ? _slotBgDefaultColors[i]
                            : new Color(0.12f, 0.12f, 0.14f, 0.95f);
                    }
                }

                if (_slotTimers[i] == null) continue;
                if (!crafting)
                    _slotTimers[i].text = _expeditionLayout != null ? "Пусто" : "";
                else if (wEnd > NowUnix())
                    _slotTimers[i].text = FormatRemaining(wEnd - NowUnix());
                else
                    _slotTimers[i].text = "Готово!";
            }

            if (becameReady) ExpeditionAudio.Play(ExpeditionCue.CraftReady);
        }

        private void UpdateWorkbenchJobs()
        {
            _workbenchJobs.Clear();
            var now = NowUnix();
            var running = 0;
            var ready = 0;
            var becameReady = false;
            var active = default(ExpeditionWorkshopLayout.Job);
            var first = -1;
            for (var i = 0; i < EquipmentSlots.Count; i++)
            {
                var outputId = _profile != null && _profile.ok ? GetWorkshopOut(i) : "";
                var occupied = !string.IsNullOrEmpty(outputId);
                var deadline = GetWorkshopEnd(i);
                var finished = occupied && deadline <= now;
                if (_craftReadyAudio.Observe(i, occupied, finished)) becameReady = true;
                if (!occupied) continue;
                var item = itemCatalog != null ? itemCatalog.Get(outputId) : null;
                var job = new ExpeditionWorkshopLayout.Job
                {
                    slot = i,
                    title = string.IsNullOrWhiteSpace(item?.DisplayName) ? outputId : item.DisplayName,
                    icon = itemCatalog != null && item != null ? itemCatalog.GetDisplayIcon(item) : null,
                    quality = item?.Quality,
                    tier = item?.Tier ?? 0,
                    ready = finished,
                    remaining = finished ? null : FormatJobTime(deadline - now),
                    progress = finished ? 1f : 1f - Mathf.Clamp01((float)(deadline - now) / JobCraftDuration(item, i, deadline)),
                };
                _workbenchJobs.Add(job);
                if (finished) ready++;
                else running++;
                if (first >= 0 && (finished || !active.ready && (!_inspectingWorkshopJob || i != _selectedSlot))) continue;
                first = i;
                active = job;
            }
            var selectionChanged = false;
            if (!_expeditionLayout.ShowingBlueprints)
            {
                _inspectingWorkshopJob = true;
                var selectedOutput = GetWorkshopOut(_selectedSlot);
                if (string.IsNullOrEmpty(selectedOutput))
                {
                    selectionChanged = _selectedSlot != first;
                    _selectedSlot = first;
                    selectedOutput = GetWorkshopOut(first);
                }
                selectionChanged |= !string.Equals(_selectedOutputDefId, selectedOutput, StringComparison.Ordinal);
                _selectedOutputDefId = string.IsNullOrEmpty(selectedOutput) ? null : selectedOutput;
            }
            _expeditionLayout.SetWorkState(active, running, ready, !_craftRequestInFlight);
            _expeditionLayout.SetJobs(_workbenchJobs, _inspectingWorkshopJob ? _selectedSlot : -1);
            if (becameReady) ExpeditionAudio.Play(ExpeditionCue.CraftReady);
            var hasRunning = running > 0;
            var selectedState = _selectedSlot >= 0 ? (int)WorkshopState(_selectedSlot) : -1;
            if (!selectionChanged && _hasRunningWorkshopCraft == hasRunning && _lastSelectedDetailState == selectedState) return;
            if (_hasRunningWorkshopCraft != hasRunning) RefreshBlueprintAvailability();
            _hasRunningWorkshopCraft = hasRunning;
            UpdateDetailPanel();
        }

        internal static string FormatJobTime(int seconds)
        {
            var span = TimeSpan.FromSeconds(Mathf.Max(0, seconds));
            return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        }

        private void EnsureCraftSlotBusyGlowSprite()
        {
            if (craftSlotBusyGlowSprite != null) return;
#if UNITY_EDITOR
            craftSlotBusyGlowSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(CraftSlotBusyGlowAssetPath);
#endif
        }

        private string GetWorkshopOut(int i)
        {
            if (_profile?.workshop_output_def_ids == null || i < 0 || i >= _profile.workshop_output_def_ids.Length)
                return "";
            return _profile.workshop_output_def_ids[i] ?? "";
        }

        private int GetWorkshopEnd(int i)
        {
            if (_profile?.workshop_ends_at == null || i < 0 || i >= _profile.workshop_ends_at.Length)
                return 0;
            return _profile.workshop_ends_at[i];
        }

        private bool IsLearned(string recipeId)
        {
            if (_profile?.learned_recipe_ids == null || string.IsNullOrEmpty(recipeId)) return false;
            for (var i = 0; i < _profile.learned_recipe_ids.Length; i++)
            {
                if (string.Equals(_profile.learned_recipe_ids[i], recipeId, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>craft_recipe_id совпадает с def_id свитка: recipe_drop_t{тир}_{цвет|gold}_{Slot}.</summary>
        private bool IsRecipeLearnedForCraft(string craftRecipeId)
        {
            return IsLearned(craftRecipeId);
        }

        private static int CountDef(CharacterGetRpcResponse resp, string defId)
        {
            if (resp.inventory_def_ids == null || resp.inventory_counts == null) return 0;
            var n = 0;
            var len = Math.Min(resp.inventory_def_ids.Length, resp.inventory_counts.Length);
            for (var i = 0; i < len; i++)
            {
                if (resp.inventory_def_ids[i] == defId)
                    n += resp.inventory_counts[i];
            }
            return n;
        }

        private static int NowUnix() => (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private static string FormatRemaining(int sec)
        {
            if (sec < 0) sec = 0;
            var m = sec / 60;
            var s = sec % 60;
            return $"{m}:{s:00}";
        }

        private static int DisplayedCraftDuration(ItemDefinition item, long jobDeadline = 0)
        {
            var duration = WorkshopCraftRules.CraftDurationSeconds(item);
            if (item?.ItemId != PlayerGuidanceService.StarterItem) return duration;
            var guidance = PlayerGuidanceService.Current;
            var isStarterCraft = jobDeadline == 0 ? guidance?.starter_fast_craft == true : guidance?.starter_craft_ends_at == jobDeadline;
            return isStarterCraft
                ? Math.Min(duration, PlayerGuidanceService.StarterCraftSeconds) : duration;
        }

        private int JobCraftDuration(ItemDefinition item, int slot, int deadline)
        {
            var persisted = _profile?.workshop_duration_seconds;
            if (persisted != null && slot < persisted.Length && persisted[slot] > 0)
                return persisted[slot];

            var duration = DisplayedCraftDuration(item, deadline);
            if (item?.ItemId?.StartsWith("eq_t1_", StringComparison.Ordinal) != true) return duration;
            // Existing equipment jobs predate the saved duration and used a fixed timer by quality.
            var oldMinutes = item.Quality switch
            {
                ItemQualityTier.Rare => 120,
                ItemQualityTier.Epic => 180,
                ItemQualityTier.Legendary => 300,
                _ => 60,
            };
            return Math.Min(duration, oldMinutes * 60);
        }

        private static string FormatDuration(int sec)
        {
            if (sec < 60) return sec + " с";
            var hours = sec / 3600;
            var minutes = sec % 3600 / 60;
            if (hours == 0) return minutes + " мин";
            return minutes == 0 ? hours + " ч" : $"{hours} ч {minutes} мин";
        }

        private static string ErrToRu(string err)
        {
            if (string.IsNullOrEmpty(err)) return err;
            switch (err)
            {
                case "recipe_not_learned": return "рецепт не изучен";
                case "workshop_busy": return "дождитесь окончания текущего изготовления";
                case "not_enough_ore": return "мало руды";
                case "not_enough_gold": return "мало золота";
                case "not_enough_ingots": return "мало слитков";
                case "craft_quote_changed": return "цена рецепта обновлена. Проверьте стоимость и нажмите «Создать» снова.";
                case "invalid_craft_quote": return "не удалось проверить цену рецепта. Обновите клиент игры.";
                case "inventory_full": return "сундук полон";
                case "not_craftable": return "предмет не крафтится";
                case "unknown_item": return "неизвестный предмет";
                case "unsupported_craft_tier": return "этот тир пока не поддержан";
                case "bad_output": return "не указан предмет";
                case "bad_slot_index": return "неверный слот";
                case "wrong_workshop_slot": return "предмет не для этого слота";
                case "claim_first": return "заберите готовое из слота";
                case "empty_workshop_slot": return "слот пуст";
                case "craft_not_ready": return "ещё не готово";
                case "missing_legend_fodder_t1": return "нужна легенда T1 в этом слоте";
                case "missing_legend_fodder_t2": return "нужна легенда T2 в этом слоте";
                case "unsupported_craft_quality": return "этот тип качества пока не крафтится в мастерской";
                case "missing_normal_fodder": return "нужен обычный предмет этого тира в слоте";
                case "missing_rare_fodder": return "нужен редкий предмет этого тира в слоте";
                case "missing_epic_fodder": return "нужен эпический предмет этого тира в слоте";
                case "missing_craft_item_fodder": return "нужен предмет для поглощения";
                case "not_enough_tesseract": return "мало тессерактов";
                case "bad_craft_cost": return "некорректная стоимость крафта в каталоге";
                case "session_stale": return "сессия устарела";
                case "session_epoch_required": return "нужен session_epoch";
                case "craft_already_ready": return "уже готово — заберите предмет";
                case "workshop_rush_update_required": return "этот способ ускорения станет доступен после обновления сервера";
                case "workshop_rush_payment_unconfirmed": return "ответ на платёж не получен. Сверьте баланс и таймер верстака";
                case "workshop_rush_quote_changed": return "условия ускорения обновились; откройте ускорение ещё раз и проверьте цену и время";
                case "workshop_slot_changed": return "изготовление изменилось. Проверьте верстак";
                case "not_enough_boost": return "ускорителя больше нет в сундуке";
                case "rush_batch_exceeds_remaining": return "времени осталось меньше. Проверьте количество ускорений.";
                case "bad_rush_request":
                case "request_id_reused": return "не удалось подтвердить ускорение. Откройте выбор ещё раз";
                case "not_enough_matter": return "мало материи";
                case "energy_full": return "энергия на максимуме";
                case "bad_mode": return "неверный режим покупки";
                default: return err;
            }
        }
    }

    /// <summary>Согласовано с duel_match3_config (стоимость T1 и длительности по тиру).</summary>
    internal static class WorkshopRecipeHighlights
    {
        private static string KnownKey(string scope) => "workbench.known.recipes." + scope;
        private static string PendingKey(string scope) => "workbench.pending.recipes." + scope;

        public static void RecordLearned(string scope, string recipeId)
        {
            if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(recipeId)) return;
            var pending = Read(PendingKey(scope));
            if (!pending.Add(recipeId)) return;
            PlayerPrefs.SetString(PendingKey(scope), string.Join("\n", pending));
            PlayerPrefs.Save();
        }

        public static void BeginVisit(string scope, string[] learned, HashSet<string> highlights)
        {
            highlights.Clear();
            if (string.IsNullOrEmpty(scope)) return;
            var knownKey = KnownKey(scope);
            var hadSnapshot = PlayerPrefs.HasKey(knownKey);
            var known = Read(knownKey);
            var pendingKey = PendingKey(scope);
            var pending = Read(pendingKey);
            var legacySeen = !hadSnapshot ? Read("workbench.viewed." + scope) : null;
            var lastLegacySeen = -1;
            if (legacySeen != null)
                for (var i = 0; i < learned.Length; i++)
                    if (legacySeen.Contains(learned[i])) lastLegacySeen = i;
            for (var i = 0; i < learned.Length; i++)
            {
                var id = learned[i];
                if (string.IsNullOrEmpty(id)) continue;
                if (pending.Remove(id) || (hadSnapshot ? !known.Contains(id) : lastLegacySeen >= 0 && i > lastLegacySeen))
                    highlights.Add(id);
            }
            PlayerPrefs.SetString(pendingKey, string.Join("\n", pending));
            SaveKnown(scope, learned);
        }

        public static void SaveKnown(string scope, string[] learned)
        {
            if (string.IsNullOrEmpty(scope)) return;
            PlayerPrefs.SetString(KnownKey(scope), string.Join("\n", learned));
            PlayerPrefs.Save();
        }

        private static HashSet<string> Read(string key) =>
            new(PlayerPrefs.GetString(key, "").Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    }

    public static class WorkshopCraftRules
    {
        public const int T1NormalOreCost = 40;
        public const int T1NormalGoldCost = 20;
        public const int T1NormalIngotCount = 3;
        public const string T1NormalIngotDefId = "ingot_green";

        /// <summary>Синхронно с duel_match3_config WORKSHOP_T*_NORMAL_COST.</summary>
        public static void GetGreenNormalCost(int tier, out int ore, out int gold, out int ingotN, out string ingotId)
        {
            ingotId = T1NormalIngotDefId;
            switch (tier)
            {
                case 1:
                    ore = T1NormalOreCost;
                    gold = T1NormalGoldCost;
                    ingotN = T1NormalIngotCount;
                    return;
                case 2:
                    ore = 80;
                    gold = 40;
                    ingotN = 6;
                    return;
                case 3:
                    ore = 160;
                    gold = 80;
                    ingotN = 9;
                    return;
                default:
                    ore = T1NormalOreCost;
                    gold = T1NormalGoldCost;
                    ingotN = T1NormalIngotCount;
                    return;
            }
        }

        public static int CraftDurationSecondsForTier(int tier)
        {
            switch (tier)
            {
                case 1: return 60 * 60;
                case 2: return 120 * 60;
                case 3: return 240 * 60;
                default: return 60 * 60;
            }
        }

        /// <summary>Синхронно с duel_match3.lua workshop_craft_duration_seconds (craft_minutes или тир).</summary>
        public static int CraftDurationSeconds(ItemDefinition od)
        {
            if (od != null && od.CraftMinutes > 0)
                return od.CraftMinutes * 60;
            var tier = od == null ? 1 : (od.Tier < 1 ? 1 : od.Tier > 3 ? 3 : od.Tier);
            return CraftDurationSecondsForTier(tier);
        }

        public static string QualityRu(ItemQualityTier q)
        {
            return q switch
            {
                ItemQualityTier.Normal => "обычный",
                ItemQualityTier.Rare => "редкий",
                ItemQualityTier.Epic => "эпический",
                ItemQualityTier.Legendary => "легендарный",
                _ => "обычный"
            };
        }

        internal static string RecipeAcquisition(ItemDefinition item)
        {
            var recipe = item.CraftRecipeId;
            // The relic recipe tiers follow the floor 12 boss table. The first tier is a shop offer.
            if (recipe.StartsWith("recipe_relic_", StringComparison.Ordinal))
            {
                return item.Quality switch
                {
                    ItemQualityTier.Normal => "Магазин → Запасы · за материю.",
                    ItemQualityTier.Rare => "Босс 12-го этажа · лёгкая шахта.",
                    ItemQualityTier.Epic => "Босс 12-го этажа · средняя шахта.",
                    ItemQualityTier.Legendary => "Босс 12-го этажа · сложная шахта.",
                    _ => "Источник этого чертежа пока неизвестен.",
                };
            }
            if (!recipe.StartsWith("recipe_drop_t1_", StringComparison.Ordinal))
                return "Источник этого чертежа пока неизвестен.";
            if (item.Quality == ItemQualityTier.Legendary)
                return "Мировой босс «Сердце Разлома» · награда за вклад.";

            // Keep the floor mapping aligned with duel_mine_recipe_drops.lua.
            var floor = item.Slot switch
            {
                EquipmentSlotId.Helmet => 1,
                EquipmentSlotId.Chest => 2,
                EquipmentSlotId.Gloves => 3,
                EquipmentSlotId.WeaponLeft => 5,
                EquipmentSlotId.WeaponRight => 6,
                EquipmentSlotId.Legs => 7,
                EquipmentSlotId.Shoulders => 9,
                EquipmentSlotId.Feet => 11,
                _ => 0,
            };
            var difficulty = item.Quality switch
            {
                ItemQualityTier.Normal => "лёгкая",
                ItemQualityTier.Rare => "средняя",
                ItemQualityTier.Epic => "сложная",
                _ => null,
            };
            return floor == 0 || difficulty == null ? "Источник этого чертежа пока неизвестен."
                : $"Шахта · {difficulty}, этаж {floor}. Также за победу в турнире на слитки после прохождения этажа.";
        }

        /// <summary>Синхронно с duel_match3.lua workshop_craft_cost_from_def (каталог craft_* или масштаб от зелёного normal).</summary>
        public static void GetCraftCost(ItemDefinition od, out int ore, out int gold, out int ingotN, out string ingotId, out int tessN)
        {
            tessN = 0;
            ingotId = T1NormalIngotDefId;
            ore = gold = ingotN = 0;
            if (od == null || od.Kind != ItemKind.Equipment)
            {
                GetGreenNormalCost(1, out ore, out gold, out ingotN, out ingotId);
                return;
            }

            var tier = od.Tier < 1 ? 1 : od.Tier > 3 ? 3 : od.Tier;
            var hasCatalog =
                od.CraftOre > 0 ||
                od.CraftGold > 0 ||
                od.CraftIngotN > 0 ||
                od.CraftTesseractN > 0 ||
                !string.IsNullOrEmpty(od.CraftIngotDef);

            if (hasCatalog)
            {
                ore = od.CraftOre;
                gold = od.CraftGold;
                ingotN = od.CraftIngotN;
                ingotId = od.CraftIngotDef ?? "";
                tessN = od.CraftTesseractN;
                return;
            }

            GetGreenNormalCost(tier, out ore, out gold, out ingotN, out ingotId);
            var qm = od.Quality switch
            {
                ItemQualityTier.Normal => 1.0,
                ItemQualityTier.Rare => 1.45,
                ItemQualityTier.Epic => 1.95,
                ItemQualityTier.Legendary => 2.6,
                _ => 1.0
            };
            ore = Mathf.RoundToInt(ore * (float)qm);
            gold = Mathf.RoundToInt(gold * (float)qm);
            if (od.Quality == ItemQualityTier.Legendary)
            {
                ingotN = 0;
                ingotId = "";
                tessN = 1;
            }
            else
            {
                ingotN = Mathf.Max(1, Mathf.RoundToInt(ingotN * (float)qm));
                if (od.Quality == ItemQualityTier.Rare) ingotId = "ingot_blue";
                else if (od.Quality == ItemQualityTier.Epic) ingotId = "ingot_purple";
                else ingotId = "ingot_green";
            }
        }
    }
}
