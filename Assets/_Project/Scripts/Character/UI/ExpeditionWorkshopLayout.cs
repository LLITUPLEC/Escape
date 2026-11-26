using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    [DisallowMultipleComponent]
    public sealed class ExpeditionWorkshopLayout : MonoBehaviour
    {
        public static readonly Color Ink = new Color32(11, 27, 31, 255);
        private static readonly Color Panel = new Color32(24, 49, 56, 255);
        public static readonly Color Ivory = new Color32(235, 223, 198, 255);
        private static readonly Color Muted = new Color32(166, 192, 189, 255);
        public static readonly Color Amber = new Color32(237, 170, 83, 255);
        private static readonly Color Teal = new Color32(82, 218, 201, 255);
        private static readonly Color Red = new Color32(243, 144, 113, 255);
        private static readonly Color Ready = new Color32(180, 223, 147, 255);
        private static readonly Color LockedText = new Color32(174, 181, 181, 255);
        private static readonly Color LockedFrame = new Color32(114, 123, 124, 255);
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private const float MaterialsBottom = .268f;
        private const float MaterialsTop = .414f;

        public struct MaterialState { public Sprite icon; public string name; public long owned, required; }
        public struct PrerequisiteState { public Sprite icon; public string name; public ItemQualityTier quality; public int tier; public bool owned; }
        public struct Blueprint
        {
            public string outputId, name, category, ownership;
            public int slot, tier;
            public Sprite icon;
            public Color accent;
            public bool learned, unread, owned, craftable;
        }
        public struct RushChoice
        {
            public string definitionId, title, cost;
            public Sprite icon;
            public int seconds, maxCount, goldPerUse;
            public long availableGold;
            public bool legacyGold;
        }
        public struct Job
        {
            public int slot, tier;
            public string title, remaining;
            public Sprite icon;
            public ItemQualityTier? quality;
            public float progress;
            public bool ready;
        }

        private sealed class MaterialCard
        {
            public RectTransform root;
            public Image icon;
            public TMP_Text name, amount, owned;
        }

        private sealed class JobRow
        {
            public Button button;
            public Image icon;
            public TMP_Text title, status;
            public int slot;
        }

        private sealed class RushRow
        {
            public Button button;
            public Image icon, frame, selectedRail;
            public TMP_Text title, cost, duration, selected;
        }

        private readonly MaterialCard[] _materials = new MaterialCard[4];
        private readonly JobRow[] _jobs = new JobRow[EquipmentSlots.Count];
        private readonly (RectTransform Root, Image Icon, TMP_Text Value)[] _jobStats = new (RectTransform, Image, TMP_Text)[5];
        private readonly RushRow[] _rushRows = new RushRow[4];
        private IReadOnlyList<Blueprint> _blueprints = Array.Empty<Blueprint>();
        private IReadOnlyList<RushChoice> _rushChoices = Array.Empty<RushChoice>();
        private static readonly string[] BlueprintGroups = { "Шлемы", "Наплечники", "Нагрудники", "Перчатки", "Поножи", "Обувь", "Левое оружие", "Правое оружие", "Реликвии" };
        private readonly Button[] _filters = new Button[EquipmentSlots.Count + 1];
        private readonly Image[] _filterFrames = new Image[EquipmentSlots.Count + 1];
        private int _filter = -1, _activeSlot = -1, _selectedRush = -1, _rushCount, _rushRemaining;
        private bool _built, _showBlueprints, _catalogOpened, _craftableOnly;
        private RectTransform _recipePanel, _recipeScroll, _shelf, _workbench, _jobDetail, _jobShelf, _ribbonTrack, _ribbonFill, _prerequisite;
        private RectTransform _catalogContent, _recipeOverlay, _rushOverlay;
        private RectTransform _forgeStage;
        private Image _forgeAnvil;
        private Text _recipeHeader;
        private TMP_Text _shelfTitle, _emptyShelf, _itemTitle, _stats, _details, _duration, _note, _recipeFeedback;
        private TMP_Text _jobTitle, _jobTimer, _readyLabel, _prerequisiteText, _activeItemTitle, _activeDescription, _jobNote;
        private TMP_Text _rushItem, _rushBefore, _rushAfter, _rushCountLabel, _rushUnavailable, _rushLegacyNote;
        private RectTransform _rushQuantity;
        private Image _itemIcon, _itemAccent, _jobIcon, _activeItemIcon, _prerequisiteIcon, _workbenchUnderline, _blueprintsUnderline;
        private Button _openCraft, _claimReady, _workbenchTab, _blueprintsTab, _confirmRush, _browseBlueprints;
        private Button _craftableFilter, _rushLess, _rushMore;
        private ScrollRect _catalogScroll;
        private Action<string> _chooseBlueprint;
        private Action<int> _chooseJob;
        private Action<bool> _changedTab;
        private Action<string, int> _acceptedRush;
        private string _jobActionFeedback;

        public RectTransform RecipePanel => _recipePanel;
        public RectTransform RecipeScroll => _recipeScroll;
        public Text RecipeHeader => _recipeHeader;
        public Button JobClaimButton { get; private set; }
        public Button JobRushButton { get; private set; }
        public bool ShowingBlueprints => _showBlueprints;

        public static ExpeditionWorkshopLayout Install(RectTransform background, Transform slots, Action claimReady = null)
        {
            if (background == null || slots == null) return null;
            var existing = background.GetComponent<ExpeditionWorkshopLayout>();
            if (existing != null && existing._built) return existing;
            if (background.Find("WorkshopRecipePanel") == null) return null;
            var view = ExpeditionUi.Ensure<ExpeditionWorkshopLayout>(background.gameObject);
            view.Build(background, slots, claimReady);
            return view;
        }

        public void BindSelection(Action<string> chooseBlueprint, Action<int> chooseJob, Action<bool> changedTab = null)
        {
            _chooseBlueprint = chooseBlueprint;
            _chooseJob = chooseJob;
            _changedTab = changedTab;
        }

        private void Build(RectTransform background, Transform slots, Action claimReady)
        {
            _built = true;
            var safe = ExpeditionUi.Rect(background, "WorkbenchSafeArea", 0, 0, 1, 1);
            safe.gameObject.AddComponent<ExpeditionSafeArea>();
            slots.gameObject.SetActive(false);
            var back = background.Find("BackButton")?.GetComponent<Button>();
            var title = background.Find("Title");
            if (title != null) title.gameObject.SetActive(false);
            if (back != null)
            {
                back.gameObject.SetActive(false);
                var returnButton = ExpeditionUi.Button(safe, "WorkshopReturn", "‹", .027f, .915f, .139f, .987f, null, false, 62);
                returnButton.gameObject.AddComponent<SceneLoadButton>();
            }
            Label(safe, "WorkbenchTitle", "Мастерская", 59, Ivory, .16f, .92f, .95f, .985f, bold: true);
            var oldHint = background.Find("Hint")?.GetComponent<Text>();
            if (oldHint != null)
            {
                oldHint.transform.SetParent(safe, false);
                ExpeditionUi.SetRect(oldHint.rectTransform, .035f, .112f, .965f, .135f);
                StyleLegacy(oldHint, 20, Muted);
            }

            _workbenchTab = ExpeditionUi.Button(safe, "WorkbenchTab", "Верстак", .027f, .843f, .491f, .903f,
                () => SetTab(false), false, 38);
            _blueprintsTab = ExpeditionUi.Button(safe, "BlueprintsTab", "Чертежи", .509f, .843f, .973f, .903f,
                () => SetTab(true), false, 38);
            _workbenchUnderline = ExpeditionUi.Fill(_workbenchTab.transform, "Selected", .035f, .025f, .965f, .075f, Teal);
            _blueprintsUnderline = ExpeditionUi.Fill(_blueprintsTab.transform, "Selected", .035f, .025f, .965f, .075f, Teal);
            _workbench = ExpeditionUi.Rect(safe, "WorkbenchView", 0, 0, 1, 1);
            BuildRibbon(_workbench, claimReady);
            BuildJobShelf(_workbench);
            BuildSelectedJob(_workbench);
            BuildBlueprintShelf(safe);
            BuildDetails(background, safe);
            BuildRushConfirmation(safe);
            SetJobPreview(null, null, null, null, null, "Загружаем мастерскую…");
            SetTab(false);
        }

        private void BuildRibbon(Transform safe, Action claimReady)
        {
            var ribbon = Plate(safe, "WorkbenchStatus", .024f, .786f, .976f, .84f);
            _openCraft = ExpeditionUi.Button(ribbon, "OpenRunningCraft", "", .012f, .075f, .695f, .935f,
                () => { if (_activeSlot >= 0) _chooseJob?.Invoke(_activeSlot); }, false, 24);
            var hit = _openCraft.targetGraphic as Image;
            hit.sprite = null;
            hit.color = Color.clear;
            _openCraft.transition = Selectable.Transition.None;
            _jobIcon = Picture(_openCraft.transform, "JobIcon", ExpeditionTheme.Icon("anvil"), .01f, .12f, .12f, .88f);
            _jobTitle = Label(_openCraft.transform, "JobTitle", "Верстак свободен", 27, Ivory, .14f, .42f, .97f, .96f, bold: true);
            _jobTitle.richText = true;
            _jobTimer = Label(_openCraft.transform, "JobTimer", "", 24, Teal, .14f, .04f, .45f, .42f, bold: true);
            _ribbonTrack = ExpeditionUi.Fill(_openCraft.transform, "ProgressTrack", .46f, .134f, .974f, .279f, Ink).rectTransform;
            _ribbonFill = ExpeditionUi.Fill(_ribbonTrack, "Progress", 0, .08f, 0, .92f, Teal).rectTransform;
            _claimReady = ExpeditionUi.Button(ribbon, "ClaimReady", "Забрать", .704f, .105f, .98f, .895f,
                () => claimReady?.Invoke(), true, 25);
            _readyLabel = _claimReady.GetComponentInChildren<TMP_Text>();
            SetWorkState(default, 0, 0, true);
            _jobTitle.text = "Загрузка мастерской…";
        }

        private void BuildBlueprintShelf(Transform safe)
        {
            _shelf = Plate(safe, "BlueprintShelf", .024f, .142f, .976f, .833f);
            _shelfTitle = Label(_shelf, "BlueprintHeading", "Каталог чертежей", 30, Ivory, .036f, .927f, .665f, .985f, bold: true);
            _craftableFilter = ExpeditionUi.Button(_shelf, "BlueprintFilterCraftable", "Можно создать",
                .685f, .928f, .969f, .983f, () =>
                {
                    _craftableOnly = !_craftableOnly;
                    DrawCatalog(true);
                }, false, 22);
            for (var i = 0; i < _filters.Length; i++)
            {
                var slot = i - 1;
                var x = .035f + i % 5 * .187f;
                var y = i < 5 ? .869f : .815f;
                _filters[i] = ExpeditionUi.Button(_shelf, "BlueprintFilter_" + slot, slot < 0 ? "Все" : BlueprintGroups[slot],
                    x, y, x + .18f, y + .047f, () => SetFilter(slot), false, 23);
                var background = (Image)_filters[i].targetGraphic;
                background.sprite = null;
                background.type = Image.Type.Simple;
                _filterFrames[i] = Rim(_filters[i].transform, .012f, .027f, .988f, .973f);
                _filterFrames[i].name = "ThinFilterFrame";
                _filterFrames[i].pixelsPerUnitMultiplier = 18f;
                var text = _filters[i].GetComponentInChildren<TMP_Text>();
                text.margin = new Vector4(8, 2, 8, 2);
                text.enableAutoSizing = true;
                text.fontSizeMin = 16;
                text.fontSizeMax = 23;
            }
            var viewport = ExpeditionUi.Fill(_shelf, "BlueprintViewport", .035f, .039f, .950f, .795f, new Color32(11, 27, 31, 210));
            _catalogScroll = BuildScroll(viewport, "BlueprintCatalog", 10, out _catalogContent);
            var rail = ExpeditionUi.Fill(_shelf, "BlueprintScrollRail", .954f, .042f, .970f, .792f, Ink);
            rail.raycastTarget = true;
            var handle = ExpeditionUi.Fill(rail.transform, "Handle", .15f, 0, .85f, 1, Teal);
            var bar = rail.gameObject.AddComponent<Scrollbar>();
            bar.targetGraphic = handle;
            bar.handleRect = handle.rectTransform;
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.SetValueWithoutNotify(1f);
            _catalogScroll.verticalScrollbar = bar;
            _catalogScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            _emptyShelf = Label(_shelf, "NoBlueprints", "Каталог чертежей пока недоступен.", 27, Muted,
                .10f, .14f, .90f, .75f, TextAlignmentOptions.Center);
            DrawCatalog(true);
        }

        private void BuildDetails(RectTransform background, Transform safe)
        {
            _recipePanel = background.Find("WorkshopRecipePanel") as RectTransform;
            _recipeHeader = _recipePanel.Find("RecipeHeader")?.GetComponent<Text>();
            _recipeScroll = _recipePanel.Find("RecipeScroll") as RectTransform;
            var legacyStats = _recipePanel.Find("ItemStatsText");
            var legacyDetail = _recipePanel.Find("DetailText");
            foreach (var legacy in new Transform[] { _recipeHeader != null ? _recipeHeader.transform : null, _recipeScroll, legacyStats, legacyDetail })
                if (legacy != null) legacy.gameObject.SetActive(false);

            _recipeOverlay = CreateOverlay(safe, "RecipeDetailOverlay", CloseBlueprintDetails);
            _recipeFeedback = Label(_recipeOverlay, "RecipeFeedback", "", 24, Red, .043f, .112f, .957f, .154f, TextAlignmentOptions.Center);
            _recipePanel.SetParent(_recipeOverlay, false);
            ExpeditionUi.SetRect(_recipePanel, .035f, .154f, .965f, .862f);
            var panelImage = ExpeditionUi.Ensure<Image>(_recipePanel.gameObject);
            ExpeditionUi.StylePanel(panelImage, Panel);
            panelImage.raycastTarget = true;
            var inset = ExpeditionUi.Fill(_recipePanel, "WorkbenchSurface", .022f, .025f, .978f, .976f, new Color32(12, 31, 37, 228));
            inset.transform.SetAsFirstSibling();
            _itemTitle = Label(_recipePanel, "WorkbenchItemTitle", "", 50, Ivory, .045f, .859f, .838f, .976f, bold: true);
            ExpeditionUi.Button(_recipePanel, "CloseRecipeDetails", "×", .852f, .889f, .961f, .969f, CloseBlueprintDetails, false, 40);
            var art = ExpeditionUi.Fill(_recipePanel, "BlueprintArt", .043f, .432f, .44f, .85f, new Color32(22, 55, 63, 255));
            _itemAccent = Rim(art.transform, .01f, .013f, .99f, .987f);
            _itemIcon = Picture(art.transform, "ActualItemIcon", null, .055f, .035f, .945f, .965f);
            _stats = Label(_recipePanel, "WorkbenchStats", "", 33, Ivory, .47f, .61f, .958f, .84f, TextAlignmentOptions.TopLeft, true);
            _details = Label(_recipePanel, "WorkbenchDescription", "", 25, Muted, .47f, .49f, .958f, .605f, TextAlignmentOptions.TopLeft);
            ExpeditionUi.Fill(_recipePanel, "DurationRule", .47f, .48f, .955f, .485f, new Color32(81, 116, 118, 255));
            _duration = Label(_recipePanel, "CraftDuration", "", 35, Amber, .47f, .423f, .955f, .48f, bold: true);
            for (var i = 0; i < _materials.Length; i++)
            {
                var root = Plate(_recipePanel, "Material_" + i, .043f, MaterialsBottom, .27f, MaterialsTop);
                _materials[i] = new MaterialCard
                {
                    root = root,
                    icon = Picture(root, "Icon", null, .06f, .36f, .39f, .91f),
                    amount = Label(root, "Required", "", 34, Ivory, .40f, .44f, .965f, .925f, TextAlignmentOptions.Center, true),
                    name = Label(root, "Name", "", 23, Ivory, .055f, .253f, .945f, .475f, TextAlignmentOptions.Center),
                    owned = Label(root, "OwnedRequired", "", 18, Muted, .055f, .092f, .945f, .253f, TextAlignmentOptions.Center),
                };
                root.gameObject.SetActive(false);
            }
            _prerequisite = ExpeditionUi.Rect(_recipePanel, "PrerequisiteItem", .048f, .137f, .953f, .257f);
            _prerequisiteIcon = Picture(_prerequisite, "PrerequisiteIcon", null, 0, .035f, .13f, .965f);
            _prerequisiteText = Label(_prerequisite, "FodderRequirement", "", 44, Ivory, .153f, .035f, 1f, .965f);
            _prerequisiteText.richText = true;
            _prerequisite.gameObject.SetActive(false);
            _note = Label(_recipePanel, "WorkbenchNotice", "", 30, Ivory, .055f, .024f, .945f, .132f, TextAlignmentOptions.MidlineLeft);
            var buttons = _recipePanel.Find("Buttons") as RectTransform;
            if (buttons != null)
            {
                ExpeditionUi.SetRect(buttons, .045f, .027f, .955f, .129f);
                foreach (var button in buttons.GetComponentsInChildren<Button>(true))
                {
                    if (button.name != "CreateButton")
                    {
                        button.gameObject.SetActive(false);
                        continue;
                    }
                    var element = button.GetComponent<LayoutElement>();
                    if (element != null) element.preferredWidth = -1;
                    ExpeditionUi.StyleButton(button, button.name != "RushButton", 39);
                    foreach (var text in button.GetComponentsInChildren<Text>(true)) StyleLegacy(text, 38, Ink);
                }
            }
            CloseBlueprintDetails();
        }

        private void BuildSelectedJob(Transform workbench)
        {
            _jobDetail = Plate(workbench, "WorkbenchJobDetail", .024f, .145f, .976f, .777f);
            _activeItemTitle = Label(_jobDetail, "ActiveItemTitle", "", 50, Ivory, .04f, .852f, .96f, .968f, TextAlignmentOptions.Center, true);
            var stage = ExpeditionUi.Fill(_jobDetail, "JobArt", .055f, .455f, .945f, .837f, new Color32(12, 31, 37, 228));
            _forgeStage = ExpeditionUi.Rect(stage.transform, "ActiveForge", 0, 0, 1, 1);
            _forgeAnvil = Picture(_forgeStage, "Anvil", ExpeditionTheme.Icon("anvil"), .37f, .027f, .63f, .33f);
            ExpeditionLocalAtmosphere.Install(_forgeStage, true);
            _forgeStage.gameObject.SetActive(false);
            _activeItemIcon = Picture(stage.transform, "ActiveItemIcon", null, .025f, .035f, .975f, .965f);
            var stats = ExpeditionUi.Rect(_jobDetail, "ActiveStats", .055f, .33f, .945f, .449f);
            for (var i = 0; i < _jobStats.Length; i++)
            {
                var cell = ExpeditionUi.Rect(stats, "Stat_" + i, 0, 0, 1, 1);
                var icon = Picture(cell, "Icon", null, .03f, .12f, .38f, .88f);
                var value = Label(cell, "Value", "", 35, Ivory, .405f, .055f, .99f, .945f, bold: true);
                value.textWrappingMode = TextWrappingModes.NoWrap;
                _jobStats[i] = (cell, icon, value);
            }
            _activeDescription = Label(_jobDetail, "ActiveDescription", "", 26, Muted, .06f, .205f, .94f, .324f, TextAlignmentOptions.Center);
            _jobNote = Label(_jobDetail, "JobNote", "", 28, Muted, .06f, .137f, .94f, .205f, TextAlignmentOptions.Center);
            JobRushButton = ExpeditionUi.Button(_jobDetail, "RushJob", "Ускорить", .12f, .045f, .88f, .128f, null, false, 33);
            JobClaimButton = ExpeditionUi.Button(_jobDetail, "ClaimJob", "Забрать в сундук", .12f, .045f, .88f, .128f, null, true, 33);
            _browseBlueprints = ExpeditionUi.Button(_jobDetail, "BrowseBlueprints", "Открыть чертежи", .12f, .045f, .88f, .128f,
                () => SetTab(true), false, 33);
        }

        private RectTransform CreateOverlay(Transform safe, string name, Action dismiss)
        {
            var overlay = ExpeditionUi.Rect(safe, name, 0, 0, 1, 1);
            var canvas = overlay.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 245;
            overlay.gameObject.AddComponent<GraphicRaycaster>();
            var shade = ExpeditionUi.Fill(overlay, "Shade", 0, 0, 1, 1, new Color(0, 0, 0, .78f));
            shade.raycastTarget = true;
            var backdrop = shade.gameObject.AddComponent<Button>();
            backdrop.transition = Selectable.Transition.None;
            backdrop.onClick.AddListener(() => dismiss());
            return overlay;
        }

        private void BuildRushConfirmation(Transform safe)
        {
            _rushOverlay = CreateOverlay(safe, "RushConfirmation", CloseRushConfirmation);
            var card = Plate(_rushOverlay, "RushCard", .055f, .181f, .945f, .819f);
            card.GetComponent<Image>().raycastTarget = true;
            Label(card, "RushTitle", "Ускорить изготовление", 43, Ivory, .06f, .906f, .94f, .975f,
                TextAlignmentOptions.Center, true);
            _rushItem = Label(card, "RushItem", "", 29, Muted, .075f, .842f, .925f, .906f, TextAlignmentOptions.Center);
            for (var i = 0; i < _rushRows.Length; i++)
            {
                var choice = i;
                var top = .827f - .115f * i;
                var button = ExpeditionUi.Button(card, "RushOption_" + i, "", .06f, top - .103f, .94f, top,
                    () => SelectRush(choice), false, 30);
                button.transition = Selectable.Transition.None;
                _rushRows[i] = new RushRow
                {
                    button = button,
                    icon = Picture(button.transform, "Icon", null, .020f, .165f, .136f, .835f),
                    title = Label(button.transform, "Name", "", 33, Ivory, .159f, .45f, .742f, .92f, bold: true),
                    cost = Label(button.transform, "Cost", "", 24, Muted, .160f, .10f, .735f, .46f),
                    duration = Label(button.transform, "Duration", "", 31, Amber, .754f, .36f, .958f, .91f,
                        TextAlignmentOptions.MidlineRight, true),
                    selected = Label(button.transform, "Selected", "ВЫБРАНО", 21, Teal,
                        .72f, .07f, .958f, .36f, TextAlignmentOptions.MidlineRight, true),
                    selectedRail = ExpeditionUi.Fill(button.transform, "SelectedRail", .017f, .20f, .025f, .80f, Teal),
                    frame = Rim(button.transform, .006f, .041f, .994f, .959f),
                };
            }
            _rushQuantity = ExpeditionUi.Rect(card, "RushQuantity", .185f, .275f, .815f, .357f);
            _rushLess = ExpeditionUi.Button(_rushQuantity, "RushLess", "−", 0, 0, .23f, 1, () => ChangeRushCount(-1), false, 43);
            _rushMore = ExpeditionUi.Button(_rushQuantity, "RushMore", "+", .77f, 0, 1, 1, () => ChangeRushCount(1), false, 43);
            _rushCountLabel = Label(_rushQuantity, "RushCount", "", 40, Ivory, .24f, 0, .76f, 1, TextAlignmentOptions.Center, true);
            _rushLegacyNote = Label(_rushQuantity, "RushLegacyNote", "Платежи по очереди", 18, Muted,
                .24f, 0, .76f, .27f, TextAlignmentOptions.Center);
            _rushLegacyNote.gameObject.SetActive(false);
            _rushUnavailable = Label(card, "RushUnavailable", "Не хватает золота или ускорителей.", 25, Muted,
                .06f, .275f, .94f, .357f, TextAlignmentOptions.Center);
            Label(card, "RushBeforeCaption", "Оставшееся время", 23, Muted, .06f, .22f, .47f, .257f, TextAlignmentOptions.Center);
            Label(card, "RushAfterCaption", "После ускорения", 23, Muted, .53f, .22f, .94f, .257f, TextAlignmentOptions.Center);
            _rushBefore = Label(card, "RushBefore", "", 51, Ivory, .06f, .126f, .46f, .222f, TextAlignmentOptions.Center, true);
            Label(card, "RushArrow", "→", 35, Muted, .465f, .126f, .535f, .222f, TextAlignmentOptions.Center);
            _rushAfter = Label(card, "RushAfter", "", 51, Teal, .54f, .126f, .94f, .222f, TextAlignmentOptions.Center, true);
            ExpeditionUi.Button(card, "RushCancel", "Отмена", .06f, .042f, .484f, .119f, CloseRushConfirmation, false, 30);
            _confirmRush = ExpeditionUi.Button(card, "RushConfirm", "Ускорить", .515f, .042f, .94f, .119f, AcceptRush, true, 30);
            CloseRushConfirmation();
        }

        private void BuildJobShelf(Transform safe)
        {
            _jobShelf = Plate(safe, "WorkbenchJobs", .024f, .620f, .976f, .781f);
            Label(_jobShelf, "JobHeading", "Изготовление", 30, Ivory, .042f, .747f, .955f, .988f, bold: true);
            var viewport = ExpeditionUi.Fill(_jobShelf, "JobsViewport", .026f, .046f, .975f, .739f, Color.clear);
            BuildScroll(viewport, "JobsContent", 5f, out var content);
            for (var i = 0; i < _jobs.Length; i++)
            {
                var button = ExpeditionUi.Button(content, "Job_" + i, "", 0, 0, 1, 1, null, false, 26);
                button.gameObject.AddComponent<LayoutElement>().preferredHeight = 70;
                var row = new JobRow
                {
                    button = button,
                    icon = Picture(button.transform, "JobIcon", null, .017f, .09f, .083f, .91f),
                    title = Label(button.transform, "JobName", "", 28, Ivory, .096f, .045f, .687f, .955f),
                    status = Label(button.transform, "JobStatus", "", 26, Teal, .69f, .045f, .965f, .955f, TextAlignmentOptions.MidlineRight, true)
                };
                button.onClick.AddListener(() => _chooseJob?.Invoke(row.slot));
                button.gameObject.SetActive(false);
                _jobs[i] = row;
            }
            _jobShelf.gameObject.SetActive(false);
        }

        public void SetTab(bool blueprints)
        {
            var changed = _showBlueprints != blueprints;
            _showBlueprints = blueprints;
            _blueprintsUnderline.enabled = blueprints;
            _workbenchUnderline.enabled = !blueprints;
            _blueprintsTab.GetComponentInChildren<TMP_Text>().color = blueprints ? Teal : Ivory;
            _workbenchTab.GetComponentInChildren<TMP_Text>().color = blueprints ? Ivory : Teal;
            _shelf.gameObject.SetActive(blueprints);
            _workbench.gameObject.SetActive(!blueprints);
            if (blueprints && !_catalogOpened)
            {
                _catalogOpened = true;
                RestoreCatalogOffset(0f);
            }
            if (changed)
            {
                CloseBlueprintDetails();
                CloseRushConfirmation();
                _changedTab?.Invoke(blueprints);
            }
        }

        public void SetBlueprints(IReadOnlyList<Blueprint> blueprints, bool resetScroll)
        {
            _blueprints = blueprints ?? Array.Empty<Blueprint>();
            if (resetScroll) _craftableOnly = false;
            if (resetScroll || _filter >= 0 && !_blueprints.Any(row => row.slot == _filter)) _filter = -1;
            DrawCatalog(resetScroll);
        }

        private void SetFilter(int slot)
        {
            if (_filter == slot) return;
            _filter = slot;
            DrawCatalog(true);
        }

        private void DrawCatalog(bool resetScroll)
        {
            var offset = resetScroll ? 0f : _catalogContent.anchoredPosition.y;
            for (var i = _catalogContent.childCount - 1; i >= 0; i--)
            {
                var child = _catalogContent.GetChild(i);
                child.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(child.gameObject);
                else DestroyImmediate(child.gameObject);
            }
            var highlighted = _blueprints.Count(recipe => recipe.unread);
            var learned = _blueprints.Count(recipe => recipe.learned);
            _shelfTitle.text = $"Изучено {learned} из {_blueprints.Count}" + (highlighted > 0 ? $"    Новые · {highlighted}" : "");
            _blueprintsTab.GetComponentInChildren<TMP_Text>().text = highlighted > 0 ? $"Чертежи · {highlighted}" : "Чертежи";
            ExpeditionUi.StyleButton(_craftableFilter, _craftableOnly, 22);
            var entries = _blueprints.Where(row => (!_craftableOnly || row.craftable) && (_filter < 0 || row.slot == _filter));
            _emptyShelf.text = _craftableOnly ? "Сейчас нет доступных рецептов." : "Каталог чертежей пока недоступен.";
            _emptyShelf.gameObject.SetActive(!entries.Any());
            for (var i = 0; i < _filters.Length; i++)
            {
                var slot = i - 1;
                var button = _filters[i];
                button.interactable = slot < 0 || _blueprints.Any(row => row.slot == slot);
                var selected = _filter == slot;
                button.targetGraphic.color = selected ? new Color32(17, 67, 68, 255) : new Color32(17, 36, 40, 255);
                _filterFrames[i].color = selected ? Teal : button.interactable ? Muted : new Color32(86, 107, 106, 255);
                button.GetComponentInChildren<TMP_Text>().color = selected ? Teal : button.interactable ? Ivory : Muted;
            }
            var groups = entries.GroupBy(row => row.slot).OrderBy(group => group.Key);
            foreach (var group in groups)
            {
                var heading = Label(_catalogContent, "BlueprintCategory_" + group.Key, $"{BlueprintGroups[group.Key]} · {group.Count()}",
                    30, Amber, 0, 0, 1, 1, bold: true);
                heading.gameObject.AddComponent<LayoutElement>().preferredHeight = 54;
                foreach (var entry in group)
                {
                    var row = ExpeditionUi.Rect(_catalogContent, "RecipeRow", 0, 0, 1, 1);
                    row.gameObject.AddComponent<LayoutElement>().preferredHeight = 104;
                    AddRecipeCard(row, entry);
                }
            }
            RestoreCatalogOffset(offset);
        }

        private void RestoreCatalogOffset(float offset)
        {
            _catalogScroll.StopMovement();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_catalogContent);
            var max = Mathf.Max(0f, _catalogContent.rect.height - _catalogScroll.viewport.rect.height);
            var clamped = Mathf.Clamp(offset, 0f, max);
            _catalogContent.anchoredPosition = new Vector2(0f, clamped);
            if (_catalogScroll.verticalScrollbar != null)
                _catalogScroll.verticalScrollbar.SetValueWithoutNotify(max > 0f ? 1f - clamped / max : 1f);
        }

        private void AddRecipeCard(Transform row, Blueprint recipe)
        {
            var button = ExpeditionUi.Button(row, "Blueprint_" + recipe.outputId, "", 0, 0, 1, 1,
                () => _chooseBlueprint?.Invoke(recipe.outputId), false, 28);
            if (!recipe.learned) button.targetGraphic.color = new Color32(140, 149, 149, 255);
            var icon = Picture(button.transform, "RecipeResultIcon", recipe.icon, .024f, .095f, .136f, .905f);
            EquipmentItemGlow.Present(icon, recipe.accent, recipe.tier);
            if (!recipe.learned) icon.color = new Color32(182, 186, 186, 208);
            Label(button.transform, "ItemName", recipe.name, 32, recipe.learned ? RarityNameColor(recipe.accent) : LockedText,
                .153f, .394f, .703f, .94f, bold: true);
            Label(button.transform, "ItemCategory", recipe.category, 22, recipe.learned ? Muted : LockedText, .155f, .085f, .697f, .425f);
            Label(button.transform, "RecipeOwnership", recipe.ownership, 23, recipe.learned && recipe.owned ? Ready : LockedText,
                .708f, recipe.unread ? .413f : .105f, .967f, .917f, TextAlignmentOptions.MidlineRight);
            Rim(button.transform, .006f, .041f, .994f, .959f).color = recipe.learned ? recipe.accent : LockedFrame;
            if (recipe.unread)
                Label(button.transform, "Unread", "Новый чертёж", 20, Teal, .707f, .085f, .967f, .420f, TextAlignmentOptions.MidlineRight, true);
        }

        public void OpenBlueprintDetails()
        {
            _recipeFeedback.text = "";
            _recipeOverlay.gameObject.SetActive(true);
            _recipeOverlay.SetAsLastSibling();
        }

        public void CloseBlueprintDetails() => _recipeOverlay.gameObject.SetActive(false);

        public void SetRecipeFeedback(string message)
        {
            if (_recipeOverlay.gameObject.activeSelf) _recipeFeedback.text = message;
        }

        public void OpenRushConfirmation(string item, ItemQualityTier? quality, IReadOnlyList<RushChoice> choices,
            int remaining, Action<string, int> accept)
        {
            _rushItem.text = item;
            _rushItem.color = ItemNameColor(quality);
            _acceptedRush = accept;
            _rushChoices = choices;
            _rushRemaining = remaining;
            SetJobFeedback(null);
            var firstAvailable = -1;
            for (var i = 0; i < _rushRows.Length; i++)
            {
                var row = _rushRows[i];
                var choice = choices[i];
                var available = choice.maxCount > 0;
                row.button.interactable = available;
                row.icon.sprite = choice.icon;
                row.icon.enabled = choice.icon != null;
                row.title.text = choice.title;
                row.title.color = available ? Ivory : LockedText;
                row.cost.text = choice.cost;
                row.cost.color = available ? Muted : LockedText;
                row.duration.text = "−" + WorkshopSceneController.FormatJobTime(choice.seconds);
                row.duration.color = available ? Amber : LockedText;
                if (firstAvailable < 0 && available) firstAvailable = i;
            }
            SelectRush(firstAvailable);
            _rushOverlay.gameObject.SetActive(true);
            _rushOverlay.SetAsLastSibling();
        }

        private void SelectRush(int index)
        {
            if (index >= 0 && (index >= _rushChoices.Count || _rushChoices[index].maxCount <= 0)) return;
            if (_selectedRush != index) _rushCount = 1;
            _selectedRush = index;
            for (var i = 0; i < _rushRows.Length; i++)
            {
                var row = _rushRows[i];
                var selected = i == index;
                row.frame.color = selected ? Teal : Color.clear;
                row.selected.gameObject.SetActive(selected);
                row.selectedRail.enabled = selected;
                row.button.targetGraphic.color = selected ? new Color32(181, 255, 244, 255) :
                    row.button.interactable ? Color.white : new Color32(120, 134, 136, 255);
            }
            RefreshRushPreview();
        }

        public void SetRushRemaining(int remaining)
        {
            if (!_rushOverlay.gameObject.activeSelf || _rushRemaining == remaining) return;
            _rushRemaining = remaining;
            RefreshRushPreview();
        }

        private void ChangeRushCount(int delta)
        {
            if (_selectedRush < 0) return;
            _rushCount += delta;
            RefreshRushPreview();
        }

        private void RefreshRushPreview()
        {
            var choice = _selectedRush < 0 ? default : _rushChoices[_selectedRush];
            var useful = choice.seconds <= 0 || _rushRemaining <= 0 ? 0 : 1 + (_rushRemaining - 1) / choice.seconds;
            var limit = Mathf.Min(choice.maxCount, useful);
            _rushCount = Mathf.Clamp(_rushCount, 1, Mathf.Max(1, limit));
            _rushQuantity.gameObject.SetActive(_selectedRush >= 0);
            _rushCountLabel.text = choice.goldPerUse > 0 ? $"×{_rushCount}" : $"{_rushCount} шт.";
            var showLegacyNote = choice.legacyGold && _rushCount > 1;
            if (_rushLegacyNote.gameObject.activeSelf != showLegacyNote)
            {
                _rushLegacyNote.gameObject.SetActive(showLegacyNote);
                ExpeditionUi.SetRect(_rushCountLabel.rectTransform, .24f, showLegacyNote ? .24f : 0, .76f, 1);
            }
            _rushLess.interactable = _rushCount > 1;
            _rushMore.interactable = _rushCount < limit;
            _rushUnavailable.gameObject.SetActive(_selectedRush < 0);
            _rushBefore.text = WorkshopSceneController.FormatJobTime(_rushRemaining);
            var future = Math.Max(0, _rushRemaining - (long)choice.seconds * _rushCount);
            _rushAfter.text = _selectedRush < 0 ? "—" : WorkshopSceneController.FormatJobTime((int)future);
            _confirmRush.interactable = limit > 0;

            for (var i = 0; i < _rushChoices.Count; i++)
            {
                var offer = _rushChoices[i];
                if (offer.goldPerUse <= 0) continue;
                var selected = i == _selectedRush;
                var row = _rushRows[i];
                row.cost.text = selected
                    ? $"{((long)offer.goldPerUse * _rushCount).ToString("N0", Russian)} золота · есть {offer.availableGold.ToString("N0", Russian)}"
                    : offer.cost;
                row.duration.text = "−" + WorkshopSceneController.FormatJobTime(selected ? _rushRemaining - (int)future : offer.seconds);
            }
        }

        public void CloseRushConfirmation()
        {
            _acceptedRush = null;
            _rushChoices = Array.Empty<RushChoice>();
            _selectedRush = -1;
            _rushOverlay.gameObject.SetActive(false);
        }

        private void AcceptRush()
        {
            if (_selectedRush < 0 || !_confirmRush.interactable) return;
            var accept = _acceptedRush;
            var definition = _rushChoices[_selectedRush].definitionId;
            var count = _rushCount;
            CloseRushConfirmation();
            accept?.Invoke(definition, count);
        }

        private static ScrollRect BuildScroll(Image viewport, string contentName, float spacing, out RectTransform content)
        {
            viewport.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            content = ExpeditionUi.Rect(viewport.transform, contentName, 0, 1, 1, 1);
            content.pivot = new Vector2(.5f, 1);
            var list = content.gameObject.AddComponent<VerticalLayoutGroup>();
            list.spacing = spacing;
            list.padding = new RectOffset(8, 8, 4, 8);
            list.childControlWidth = list.childControlHeight = true;
            list.childForceExpandWidth = true;
            list.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport.rectTransform;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 40;
            return scroll;
        }

        public void SetWorkState(Job active, int running, int ready, bool interactable)
        {
            _activeSlot = running + ready > 0 ? active.slot : -1;
            _openCraft.interactable = _activeSlot >= 0;
            _jobIcon.sprite = active.icon != null ? active.icon : ExpeditionTheme.Icon("anvil");
            _jobIcon.enabled = _jobIcon.sprite != null;
            ApplyJobGlow(_jobIcon, active.quality, active.tier);
            _jobTitle.text = running > 0 ? "В работе · " + StyledItemName(active.title, active.quality) + (running > 1 ? $" +{running - 1}" : "") :
                ready > 0 ? "Готово к получению" : "Верстак свободен";
            _jobTimer.text = active.remaining ?? "";
            _ribbonTrack.gameObject.SetActive(running > 0);
            _ribbonFill.anchorMax = new Vector2(Mathf.Clamp01(active.progress), .92f);
            _claimReady.gameObject.SetActive(ready > 0 && running + ready > 1);
            _claimReady.interactable = interactable;
            _readyLabel.text = ready > 1 ? "Забрать ×" + ready : "Забрать";
            _jobTitle.color = ready > 0 && running == 0 ? Ready : Ivory;
        }

        public void SetJobs(IReadOnlyList<Job> jobs, int selectedSlot)
        {
            var craftingSelected = false;
            var showJobList = jobs.Count > 1;
            if (_jobShelf.gameObject.activeSelf != showJobList)
            {
                _jobShelf.gameObject.SetActive(showJobList);
                ExpeditionUi.SetRect(_jobDetail, .024f, .145f, .976f, showJobList ? .614f : .777f);
            }
            for (var i = 0; i < _jobs.Length; i++)
            {
                var row = _jobs[i];
                row.button.gameObject.SetActive(i < jobs.Count);
                if (i >= jobs.Count) continue;
                var job = jobs[i];
                craftingSelected |= job.slot == selectedSlot && !job.ready;
                row.slot = job.slot;
                row.icon.sprite = job.icon;
                row.icon.enabled = job.icon != null;
                ApplyJobGlow(row.icon, job.quality, job.tier);
                row.title.text = job.title;
                row.title.color = ItemNameColor(job.quality);
                row.title.fontStyle = job.slot == selectedSlot ? FontStyles.Bold : FontStyles.Normal;
                row.status.text = job.ready ? "Готово" : job.remaining;
                row.status.color = job.ready ? Ready : Teal;
            }
            if (_forgeStage.gameObject.activeSelf != craftingSelected)
            {
                _forgeStage.gameObject.SetActive(craftingSelected);
                ExpeditionUi.SetRect(_activeItemIcon.rectTransform, .025f, craftingSelected ? .30f : .035f, .975f, .965f);
            }
        }

        private void Update()
        {
            if (_forgeStage == null || !_forgeStage.gameObject.activeInHierarchy) return;
            var time = Time.unscaledTime;
            var heat = .5f + .5f * Mathf.Sin(time * 3f);
            _forgeAnvil.color = Color.Lerp(new Color(.72f, .56f, .44f), Amber, heat);
            _activeItemIcon.rectTransform.anchoredPosition = new Vector2(0, 6f * Mathf.Sin(time * 2f));
            _activeItemIcon.rectTransform.localRotation = Quaternion.Euler(0, 0, 2f * Mathf.Sin(time * 1.7f));
        }

        public void SetJobPreview(Sprite icon, string title, ItemQualityTier? quality,
            IReadOnlyList<(string Icon, string Value)> stats, string description, string note, int tier = 0)
        {
            _activeItemTitle.text = title ?? "Верстак свободен";
            _activeItemTitle.color = ItemNameColor(quality);
            _activeItemIcon.sprite = icon != null ? icon : ExpeditionTheme.Icon("anvil");
            _activeItemIcon.color = icon != null ? Color.white : new Color(1, 1, 1, .55f);
            _activeItemIcon.enabled = _activeItemIcon.sprite != null;
            ApplyJobGlow(_activeItemIcon, quality, tier);
            SetJobStats(stats);
            _activeDescription.text = description ?? "";
            _jobNote.text = _jobActionFeedback ?? note ?? "";
            _jobNote.color = _jobActionFeedback == null ? Muted : Red;
            _browseBlueprints.gameObject.SetActive(title == null);
            JobClaimButton.gameObject.SetActive(false);
            JobRushButton.gameObject.SetActive(false);
        }

        private static void ApplyJobGlow(Image icon, ItemQualityTier? quality, int tier) =>
            EquipmentItemGlow.Present(icon, quality.HasValue ? EquipmentSlotView.QualitySlotColor(quality.Value) : Color.clear, tier);

        private void SetJobStats(IReadOnlyList<(string Icon, string Value)> stats)
        {
            var count = Mathf.Min(stats?.Count ?? 0, _jobStats.Length);
            var width = 1f / _jobStats.Length;
            var left = (1f - count * width) * .5f;
            for (var i = 0; i < _jobStats.Length; i++)
            {
                var cell = _jobStats[i];
                cell.Root.gameObject.SetActive(i < count);
                if (i >= count) continue;
                ExpeditionUi.SetRect(cell.Root, left + i * width, 0, left + (i + 1) * width, 1);
                cell.Icon.sprite = ExpeditionTheme.Icon(stats[i].Icon);
                cell.Icon.enabled = cell.Icon.sprite != null;
                cell.Value.text = stats[i].Value;
            }
        }

        public void SetJobFeedback(string message)
        {
            _jobActionFeedback = message;
            _jobNote.text = message ?? "";
            _jobNote.color = message == null ? Muted : Red;
        }

        public void SetPreview(Sprite icon, Color quality, string title, string stats, string description, string duration,
            string note = null, int tier = 0)
        {
            _itemTitle.text = title ?? "Выберите рецепт";
            _itemTitle.color = title == null ? Ivory : RarityNameColor(quality);
            _itemAccent.color = icon != null ? quality : Panel;
            _itemIcon.sprite = icon != null ? icon : ExpeditionTheme.Icon("blueprint");
            _itemIcon.color = icon != null ? Color.white : new Color(1, 1, 1, .42f);
            _itemIcon.enabled = _itemIcon.sprite != null;
            EquipmentItemGlow.Present(_itemIcon, quality, tier);
            _stats.text = stats ?? "";
            _details.text = description ?? "";
            _duration.text = duration ?? "";
            _note.text = note ?? "";
            foreach (var material in _materials) material.root.gameObject.SetActive(false);
            _prerequisite.gameObject.SetActive(false);
        }

        public void SetMaterials(IReadOnlyList<MaterialState> materials, PrerequisiteState prerequisite)
        {
            var count = Mathf.Min(materials?.Count ?? 0, _materials.Length);
            for (var i = 0; i < _materials.Length; i++)
            {
                var card = _materials[i];
                card.root.gameObject.SetActive(i < count);
                if (i >= count) continue;
                var material = materials[i];
                var width = .913f / count;
                var x = .043f + i * width;
                ExpeditionUi.SetRect(card.root, x, MaterialsBottom, x + width - .011f, MaterialsTop);
                card.icon.sprite = material.icon;
                card.icon.enabled = material.icon != null;
                card.name.text = material.name;
                card.amount.text = material.required.ToString("N0", Russian);
                card.owned.text = "Есть " + material.owned.ToString("N0", Russian);
                card.owned.color = material.owned >= material.required ? Ready : Red;
            }
            var hasPrerequisite = !string.IsNullOrWhiteSpace(prerequisite.name);
            _prerequisite.gameObject.SetActive(hasPrerequisite);
            if (!hasPrerequisite) return;
            _prerequisiteIcon.sprite = prerequisite.icon;
            _prerequisiteIcon.enabled = prerequisite.icon != null;
            ApplyJobGlow(_prerequisiteIcon, prerequisite.quality, prerequisite.tier);
            _prerequisiteText.text = StyledItemName(prerequisite.name, prerequisite.quality) +
                (prerequisite.owned ? " · будет поглощён" : " · требуется для ковки");
            _prerequisiteText.color = prerequisite.owned ? Ivory : Red;
        }

        // Serialized scenes retain the original bindings for the controller's actions.
        public static bool TryApplyRecipePanel(RectTransform background)
        {
            var view = background != null ? background.GetComponent<ExpeditionWorkshopLayout>() : null;
            return view != null && view._built;
        }

        public static void SetRecipeArtwork(GameObject row, Sprite icon, ItemQualityTier quality, int tier)
        {
            if (row == null) return;
            var accent = EquipmentSlotView.QualitySlotColor(quality);
            Rim(row.transform, .002f, .015f, .998f, .985f).color = accent;
            var itemIcon = Picture(row.transform, "RecipeResultIcon", icon, .022f, .13f, .125f, .88f);
            EquipmentItemGlow.Present(itemIcon, accent, tier);
        }

        private static RectTransform Plate(Transform parent, string name, float x0, float y0, float x1, float y1) =>
            ExpeditionUi.Panel(parent, name, x0, y0, x1, y1, Panel).rectTransform;

        private static Image Picture(Transform parent, string name, Sprite sprite, float x0, float y0, float x1, float y1)
        {
            var image = ExpeditionUi.Fill(parent, name, x0, y0, x1, y1, Color.white);
            image.sprite = sprite;
            image.preserveAspect = true;
            image.enabled = sprite != null;
            return image;
        }

        private static Image Rim(Transform parent, float x0, float y0, float x1, float y1)
        {
            var image = ExpeditionUi.Panel(parent, "RarityBorder", x0, y0, x1, y1);
            image.fillCenter = false;
            image.pixelsPerUnitMultiplier = 7;
            return image;
        }

        private static Color RarityNameColor(Color quality)
        {
            quality.a = 1f;
            return Color.Lerp(quality, Color.white, .28f);
        }

        private static Color ItemNameColor(ItemQualityTier? quality) =>
            quality.HasValue ? RarityNameColor(EquipmentSlotView.QualitySlotColor(quality.Value)) : Ivory;

        private static string StyledItemName(string name, ItemQualityTier? quality)
        {
            var plain = $"<noparse>{name}</noparse>";
            return quality.HasValue ? $"<color=#{ColorUtility.ToHtmlStringRGB(ItemNameColor(quality))}>{plain}</color>" : plain;
        }

        private static TMP_Text Label(Transform parent, string name, string text, float size, Color color,
            float x0, float y0, float x1, float y1, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft, bool bold = false)
        {
            var label = ExpeditionUi.Text(parent, name, text, size, x0, y0, x1, y1, alignment);
            label.color = color;
            label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            label.enableAutoSizing = true;
            label.fontSizeMin = size * .70f;
            label.fontSizeMax = size;
            label.margin = Vector4.zero;
            label.richText = false;
            return label;
        }

        private static void StyleLegacy(Text text, int size, Color color)
        {
            text.font = ExpeditionTheme.LegacyFont;
            text.color = color;
            text.fontSize = size;
            text.alignment = TextAnchor.MiddleCenter;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = Mathf.RoundToInt(size * .7f);
            text.resizeTextMaxSize = size;
        }
    }
}
