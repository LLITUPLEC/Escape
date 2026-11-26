using System;
using System.Collections;
using Project.Character;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>The karst cutaway presents the existing mine catalog, barriers and timers.</summary>
    [DisallowMultipleComponent]
    public sealed class ExpeditionMinePresentation : MonoBehaviour
    {
        public struct FloorState
        {
            public int floor;
            public bool unlocked, boss, current, hasCatalog;
            public int respawnSeconds, wins;
            public string name, rewards, barrierCost;
            public Sprite portrait;
        }

        private static readonly Color Ink = new Color32(10, 25, 29, 255);
        private static readonly Color Ivory = new Color32(235, 223, 198, 255);
        private static readonly Color Muted = new Color32(165, 184, 174, 255);
        private static readonly Color Amber = new Color32(237, 170, 83, 255);
        private Vector2 _viewportSize;
        private ExpeditionKarstRoute _route;
        private float _nextAnimationFrame;
        private readonly Landing[] _landings = new Landing[ExpeditionKarstRoute.FloorCount];
        private readonly Image[] _floorMarks = new Image[ExpeditionKarstRoute.FloorCount];
        private readonly Text[] _floorLabels = new Text[ExpeditionKarstRoute.FloorCount];
        private Action<int> _openDossier, _summon;
        private ScrollRect _scroll;
        private RectTransform _content, _safeContent;
        private RectTransform _liftCarrier;
        private Coroutine _tapTravel;
        private Text _selectionTitle, _selectionName, _selectionInfo, _selectionRewards, _actionLabel, _summonLabel;
        private Image _selectionPortrait, _selectionGate;
        private Button _action, _summonButton;
        private Sprite _blockedArt, _cabinArt, _gateArt;
        private int _selectedFloor = 1;
        private string _difficulty = "easy";
        private bool _selectedInitialProgress, _built, _summonBusy;
        public int SelectedFloor => _selectedFloor;

        private IEnumerator Start()
        {
            yield return null;
            ReflowRoute();
        }

        private void OnDisable() { CancelTapTravel(); }

        public static ExpeditionMinePresentation Install(Transform background, Action<int> openDossier, Action<int> summon)
        {
            if (background == null) return null;
            var view = background.GetComponentInChildren<ExpeditionMinePresentation>(true);
            if (view == null)
            {
                var go = new GameObject("ExpeditionMinePresentation", typeof(RectTransform));
                go.transform.SetParent(background, false);
                view = go.AddComponent<ExpeditionMinePresentation>();
            }
            view._openDossier = openDossier;
            view._summon = summon;
            if (!view._built) view.Build();
            return view;
        }

        private void Build()
        {
            _built = true;
            Rect((RectTransform)transform, 0, 0, 1, 1);
            transform.SetAsFirstSibling();
            foreach (var name in new[] { "CardsScrollView", "FloorLift", "Title", "BackButton" })
            {
                var old = transform.parent.Find(name);
                if (old != null) old.gameObject.SetActive(false);
            }
            // The shared scene shell owns the full-bleed world; only local rooms belong to this view.
            _blockedArt = Resources.Load<Sprite>("Expedition/Art/mine-blocked-v3");
            _cabinArt = Resources.Load<Sprite>("Expedition/Art/mine-lift-cabin-v3");
            _gateArt = Resources.Load<Sprite>("Expedition/Art/mine-gate-v2");
            _safeContent = ExpeditionUi.Rect(transform, "MineSafeArea", 0, 0, 1, 1);
            _safeContent.gameObject.AddComponent<ExpeditionSafeArea>();
            var tabs = transform.parent.Find("DifficultyTabs");
            if (tabs != null) { tabs.SetParent(_safeContent, false); StyleDifficultyTabs(tabs); }
            BuildRoute();
            BuildFloorShortcuts();
            BuildSelection();
            SelectFloor(1, false);
        }

        private void BuildRoute()
        {
            var viewport = Image(_safeContent, "MineCutawayViewport", Color.clear, .012f, .309f, .938f, .874f);
            viewport.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ExpeditionMineRouteScroll>();
            scroll.owner = this;
            _scroll = scroll;
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.viewport = viewport.rectTransform;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 52f;
            _scroll.decelerationRate = .08f;
            _content = ExpeditionUi.Rect(viewport.transform, "ConnectedLandings", 0, 1, 1, 1);
            _content.pivot = new Vector2(.5f, 1);
            _scroll.content = _content;
            _route = new ExpeditionKarstRoute(_content);
            BuildLift();
            for (var floor = 1; floor <= _landings.Length; floor++) BuildLanding(floor);
            ReflowRoute();
            for (var floor = 1; floor <= _landings.Length; floor++)
                SetFloor(new FloorState { floor = floor, boss = floor % 4 == 0 });
        }

        private void BuildLanding(int floor)
        {
            var row = ExpeditionUi.Rect(_content, $"Landing_{floor:00}", 0, 1, 1, 1);
            row.pivot = new Vector2(.5f, 1f);
            var room = ExpeditionUi.Rect(row, "ChamberBounds", 0, 0, 1, 1);
            var hit = Image(room, "LandingTouch", Color.clear, 0, 0, 1, 1);
            WireLandingButton(hit, floor);
            var landscape = KarstAmbientEffects.CreateLandscapeSpill(row, floor);
            var backlight = floor == 1 || floor == 7 ? KarstCreatureBacklight.Create(row, floor) : null;
            var ambience = floor == 10 ? null : KarstAmbientEffects.Create(room, floor);
            var slime = floor == 10 ? KarstRoomEffects.CreateSlime(room) : null;
            var creature = Image(row, "CreatureInChamber", Color.white, 0, 0, 1, 1);
            var idle = KarstMonsterIdle.Attach(creature, floor);
            var effects = KarstMonsterEffects.Create(creature.rectTransform, floor);
            var barrier = ExpeditionUi.Rect(room, "ChainedUnknownPassage", 0, .05f, 1, 1);
            Image(barrier, "UnknownDepth", new Color32(3, 12, 16, 210), 0, 0, 1, 1);
            var rubble = Image(barrier, "PaintedRubbleAndMist", Color.white, 0, 0, 1, 1);
            rubble.sprite = _blockedArt;
            if (_blockedArt == null) rubble.color = new Color32(5, 16, 19, 245);
            var cost = Plate(barrier, "BarrierPlaque", .045f, .055f, .955f, .35f);
            var costLabel = Text(cost.transform, "ActualCost", "", 23, Ivory, TextAnchor.MiddleCenter, .04f, .08f, .96f, .92f);

            var plate = Image(row, "LiftFloorPlate", new Color32(47, 30, 22, 255), 0, 0, 1, 1);
            WireLandingButton(plate, floor);
            Image(plate.transform, "OxidizedRim", new Color32(119, 76, 46, 255), .025f, .035f, .975f, .965f);
            Image(plate.transform, "FrontMetal", new Color32(80, 53, 37, 255), .057f, .105f, .943f, .915f);
            Image(plate.transform, "Bevel", new Color32(131, 91, 63, 255), .057f, .855f, .943f, .915f);
            for (var i = 0; i < 4; i++)
            {
                var x = i % 2 == 0 ? .11f : .89f;
                var y = i < 2 ? .22f : .78f;
                Image(plate.transform, "RivetSocket_" + i, new Color32(45, 27, 20, 255), x - .023f, y - .055f, x + .023f, y + .055f);
                Image(plate.transform, "RivetHead_" + i, new Color32(158, 119, 81, 255), x - .013f, y - .034f, x + .013f, y + .034f);
            }
            var number = Text(plate.transform, "FloorNumber", floor.ToString("D2"), 40, Ivory,
                TextAnchor.MiddleCenter, .09f, .025f, .91f, .98f, true);

            var banner = Plate(row, "BossMarker", 0, 0, 1, 1);
            Text(banner.transform, "BossSymbol", "ХРАНИТЕЛЬ", 23, Amber, TextAnchor.MiddleCenter, .16f, .09f, .92f, .91f, true);
            var bossIcon = Image(banner.transform, "BossIcon", new Color(1f, .67f, .42f), .04f, .24f, .18f, .76f);
            bossIcon.sprite = ExpeditionTheme.Icon("swords");
            bossIcon.preserveAspect = true;
            var timer = Plate(row, "RespawnTimerOnLanding", 0, 0, 1, 1);
            var status = Text(timer.transform, "WorldStatus", "", 26, Ivory, TextAnchor.MiddleCenter, .07f, .1f, .93f, .9f);
            _landings[floor - 1] = new Landing
            {
                state = new FloorState { floor = floor, boss = floor % 4 == 0 },
                rect = row, room = room, portrait = creature, plate = plate.rectTransform, number = number,
                barrier = barrier.gameObject, cost = cost, costLabel = costLabel,
                bossBanner = banner.rectTransform, timerPlate = timer.rectTransform, status = status,
                backlight = backlight, ambience = ambience, landscape = landscape, slime = slime, idle = idle, effects = effects
            };
        }

        private void BuildFloorShortcuts()
        {
            var strip = Image(_safeContent, "MineFloorShortcuts", new Color32(10, 21, 22, 245), .943f, .309f, .994f, .874f);
            for (var i = 0; i < _floorMarks.Length; i++)
            {
                var floor = i + 1;
                var top = 1f - i / (float)_floorMarks.Length;
                var bottom = top - 1f / _floorMarks.Length;
                var plate = Image(strip.transform, $"FloorShortcut_{floor:00}", Color.white, .055f, bottom + .002f, .945f, top - .002f);
                WireLandingButton(plate, floor);
                var number = Text(plate.transform, "Number", floor.ToString("D2"), 26, Ivory,
                    TextAnchor.MiddleCenter, 0, .03f, 1, .97f, true);
                if (floor % 4 == 0)
                    Image(plate.transform, "GuardianMark", new Color32(167, 101, 55, 225), .06f, .13f, .11f, .87f);
                _floorMarks[i] = plate;
                _floorLabels[i] = number;
            }
        }

        private void WireLandingButton(Image face, int floor)
        {
            face.raycastTarget = true;
            var button = face.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(() => SelectFloor(floor, true));
        }

        private void BuildLift()
        {
            _liftCarrier = ExpeditionUi.Rect(_content, "TravellingLift", 0, 1, 1, 1);
            var cabin = ExpeditionUi.Rect(_liftCarrier, "LiftCabin", 0, 0, 1, 1);
            var hero = Image(cabin, "ExplorerAtLift", Color.white, .19f, .09f, .81f, .85f);
            hero.sprite = Resources.Load<Sprite>("Expedition/Art/hero");
            Project.Character.UI.CharacterAppearanceImage.Bind(hero);
            hero.preserveAspect = true;
            var cage = Image(cabin, "PhysicalHoistCage", Color.white, 0, 0, 1, 1);
            cage.sprite = _cabinArt;
            if (_cabinArt == null) cage.color = new Color32(45, 66, 68, 80);
            _liftCarrier.gameObject.SetActive(false);
        }

        private float CabinHeight => _cabinArt != null
            ? ExpeditionKarstRoute.CabinWidth * _cabinArt.rect.height / _cabinArt.rect.width
            : 240f;

        private Button _starterShortcut;

        private void BuildSelection()
        {
            var panel = Plate(_safeContent, "SelectedFloor", .018f, .112f, .982f, .307f);
            var picture = Image(panel.transform, "PortraitWell", new Color32(11, 24, 27, 255), .018f, .055f, .37f, .94f);
            picture.gameObject.AddComponent<RectMask2D>();
            _selectionPortrait = Image(picture.transform, "MonsterPortrait", Color.white, -.1f, -.42f, 1.1f, 1.15f);
            _selectionPortrait.preserveAspect = true;
            _selectionGate = Image(picture.transform, "GatePortrait", Color.white, .03f, .06f, .97f, .94f);
            _selectionGate.sprite = _gateArt;
            _selectionGate.preserveAspect = true;
            _selectionTitle = Text(panel.transform, "FloorTitle", "Этаж 1", 35, Ivory, TextAnchor.MiddleLeft, .39f, .77f, .975f, .96f, true);
            _selectionName = Text(panel.transform, "MonsterName", "", 29, Ivory, TextAnchor.MiddleLeft, .39f, .60f, .975f, .79f, true);
            _selectionInfo = Text(panel.transform, "Context", "", 23, Muted, TextAnchor.UpperLeft, .39f, .34f, .97f, .61f);
            _selectionRewards = Text(panel.transform, "Rewards", "", 21, Ivory, TextAnchor.MiddleLeft, .39f, .07f, .65f, .33f);
            _action = Button(panel.transform, "DossierAction", "ПРОДОЛЖИТЬ ›", true, .66f, .07f, .975f, .315f);
            _actionLabel = _action.GetComponentInChildren<Text>();
            _action.onClick.AddListener(() => _openDossier?.Invoke(_selectedFloor));
            _summonButton = Button(panel.transform, "SummonAction", "ПРИЗВАТЬ", false, .39f, .07f, .65f, .315f);
            _summonLabel = _summonButton.GetComponentInChildren<Text>();
            _summonButton.onClick.AddListener(() => _summon?.Invoke(_selectedFloor));
            _summonButton.gameObject.SetActive(false);
            _starterShortcut = ExpeditionUi.Button(panel.transform, "MineStarterShortcut", "", .031f, .074f, .355f, .33f,
                PlayerGuidanceCoordinator.OpenStarterStep, true, 19);
            PlayerGuidanceService.Changed += RefreshStarterShortcut;
            RefreshStarterShortcut();
        }

        private void RefreshStarterShortcut() => PlayerGuidanceCoordinator.RefreshStarterButton(_starterShortcut, false);
        private void OnDestroy()
        {
            PlayerGuidanceService.Changed -= RefreshStarterShortcut;
            foreach (var row in _landings)
                if (row != null) ReleaseChamberSprite(row, row.state.portrait);
        }

        private static void ReleaseChamberSprite(Landing row, Sprite original)
        {
            if (row.portrait == null) return;
            var sprite = row.portrait.sprite;
            if (sprite == null || sprite == original) return;
            if (Application.isPlaying) Destroy(sprite);
            else DestroyImmediate(sprite);
        }

        public void SetFloor(FloorState state)
        {
            if (!_built || state.floor < 1 || state.floor > 12) return;
            var row = _landings[state.floor - 1];
            var previousPortrait = row.state.portrait;
            row.state = state;
            if (previousPortrait != state.portrait)
            {
                ReleaseChamberSprite(row, previousPortrait);
                row.portrait.sprite = ExpeditionKarstRoute.CreateChamberSprite(state.portrait, state.floor);
                if (_route.Unit > 0) LayoutCreature(row);
            }
            var visible = state.hasCatalog && state.unlocked && row.portrait.sprite != null;
            var ready = visible && state.respawnSeconds <= 0;
            row.portrait.enabled = visible;
            row.portrait.color = state.respawnSeconds > 0 ? new Color(.56f, .65f, .63f, .22f) : Color.white;
            row.effects.enabled = ready;
            row.idle.enabled = ready;
            if (row.backlight != null) row.backlight.enabled = ready;
            row.barrier.SetActive(!state.unlocked);
            row.cost.gameObject.SetActive(state.hasCatalog && !state.unlocked);
            SetText(row.costLabel, state.barrierCost);
            SetText(row.status, !state.hasCatalog ? "Связь с шахтой…" : !state.unlocked ? "" : state.respawnSeconds > 0
                ? "Возвращение · " + FormatTime(state.respawnSeconds) : "");
            row.timerPlate.gameObject.SetActive(!state.hasCatalog || state.unlocked && state.respawnSeconds > 0);
            row.bossBanner.gameObject.SetActive(state.boss && state.unlocked);
            row.status.color = state.boss ? Amber : Muted;
            row.number.color = state.unlocked ? Ivory : Muted;
            RefreshLandingSelection(row);
            if (state.floor == _selectedFloor) RefreshSelection();
        }

        public void SetProgress(int deepestOpenFloor, bool hasCatalog)
        {
            if (_selectedInitialProgress || !hasCatalog) return;
            _selectedInitialProgress = true;
            var floor = Project.Match3.Match3LaunchContext.TryConsumeMineReturnFloor(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, out var foughtFloor)
                ? foughtFloor : deepestOpenFloor;
            SelectFloor(Mathf.Clamp(floor, 1, 12), false);
            SnapRouteToFloor(_selectedFloor);
        }

        public void SetSummonBusy(bool busy) { _summonBusy = busy; RefreshSelection(); }

        public void SelectFloor(int floor, bool scrollToFloor = true)
        {
            _selectedFloor = Mathf.Clamp(floor, 1, 12);
            foreach (var row in _landings) if (row != null) RefreshLandingSelection(row);
            if (scrollToFloor) TravelToFloor(_selectedFloor);
            else if (_liftCarrier != null) SetLiftDepth(_route.Ledge(_selectedFloor));
            RefreshSelection();
        }

        private void RefreshLandingSelection(Landing row)
        {
            var selected = row.state.floor == _selectedFloor;
            row.number.color = selected ? new Color32(255, 233, 180, 255) : row.state.unlocked
                ? new Color32(222, 188, 141, 255) : Muted;
            var index = row.state.floor - 1;
            if (_floorMarks[index] != null)
            {
                _floorMarks[index].color = selected ? Amber : row.state.unlocked
                    ? new Color32(34, 47, 44, 245) : new Color32(24, 30, 29, 225);
                _floorLabels[index].color = selected ? Ink : row.state.unlocked ? row.state.boss ? Amber : Ivory
                    : new Color32(132, 145, 137, 255);
            }
            if (selected && _liftCarrier != null) _liftCarrier.gameObject.SetActive(row.state.hasCatalog);
        }

        public void ReflowRoute()
        {
            if (_content == null || _scroll == null || _landings[11] == null || _liftCarrier == null) return;
            var size = _scroll.viewport.rect.size;
            if (size.x <= 1 || size.y <= 1 || (size - _viewportSize).sqrMagnitude < 1) return;
            CancelTapTravel();
            _viewportSize = size;
            _route.Reflow(size.x, size.y);
            _content.sizeDelta = new Vector2(0, _route.Height);
            foreach (var row in _landings) LayoutLanding(row);
            ExpeditionKarstRoute.Place(_liftCarrier, ExpeditionKarstRoute.ShaftX, _route.Ledge(_selectedFloor),
                ExpeditionKarstRoute.CabinWidth * _route.Unit, CabinHeight * _route.Unit, 0);
            SnapRouteToFloor(_selectedFloor);
            SampleRoute(0);
        }

        private void LayoutLanding(Landing row)
        {
            var floor = row.state.floor;
            var top = _route.Top(floor);
            var ledge = _route.Ledge(floor) - top;
            var unit = _route.Unit;
            var center = ExpeditionKarstRoute.ChamberCenter;
            var height = _route.ChamberHeight(floor);
            row.rect.sizeDelta = new Vector2(0, _route.Bottom(floor) - top);
            row.rect.anchoredPosition = new Vector2(0, -top);
            ExpeditionKarstRoute.Place(row.room, center, ledge - 3 * unit,
                ExpeditionKarstRoute.ChamberWidth * unit, height, 0);
            ExpeditionKarstRoute.Place(row.landscape.rectTransform, center, ledge + 100 * unit,
                ExpeditionKarstRoute.ChamberWidth * unit, height + 200 * unit, 0);
            ExpeditionKarstRoute.Place(row.plate, ExpeditionKarstRoute.ShaftX,
                ledge - (CabinHeight + ExpeditionKarstRoute.PlateClearance) * unit, 130 * unit, 58 * unit, 0);
            ExpeditionKarstRoute.Place(row.timerPlate, center, ledge - 98 * unit, 345 * unit, 58 * unit, 0);
            ExpeditionKarstRoute.Place(row.bossBanner, .775f, ledge - height + 57 * unit, 230 * unit, 42 * unit, 0);
            LayoutCreature(row);
        }

        private void LayoutCreature(Landing row)
        {
            var floor = row.state.floor;
            var center = ExpeditionKarstRoute.MonsterX(floor);
            var ledge = _route.Ledge(floor) - _route.Top(floor);
            var unit = _route.Unit;
            var sprite = row.portrait.sprite;
            var ratio = sprite != null ? sprite.rect.width / sprite.rect.height : 1f;
            var desiredHeight = ExpeditionKarstRoute.MonsterHeight + (row.state.boss ? 20 : 0);
            var height = Mathf.Min(desiredHeight, _route.ChamberHeight(floor) / unit * .94f);
            var width = height * ratio;
            ExpeditionKarstRoute.Place(row.portrait.rectTransform, center, ledge - 5 * unit, width * unit, height * unit, 0);
            if (row.backlight != null)
                ExpeditionKarstRoute.Place(row.backlight.rectTransform, center, ledge - 8 * unit,
                    Mathf.Min(530, width + 165) * unit, height * 1.14f * unit, 0);
        }

        private void LateUpdate()
        {
            var now = Time.unscaledTime;
            if (now < _nextAnimationFrame || _route == null || _route.Unit <= 0) return;
            _nextAnimationFrame = now + 1f / 30f;
            SampleRoute(now);
        }

        private void SampleRoute(float seconds)
        {
            var top = _content.anchoredPosition.y;
            var bottom = top + _viewportSize.y;
            foreach (var row in _landings)
            {
                var floor = row.state.floor;
                var ledge = _route.Ledge(floor);
                var spillMargin = 140 * _route.Unit;
                if (ledge - _route.ChamberHeight(floor) - spillMargin >= bottom || ledge + spillMargin <= top) continue;
                row.landscape.Sample(seconds);
                row.ambience?.Sample(seconds);
                row.slime?.Sample(seconds);
                if (!row.effects.enabled) continue;
                row.idle.Sample(seconds);
                row.effects.Sample(seconds);
            }
        }

        private float ScrollRange => Mathf.Max(0, _route.Height - _scroll.viewport.rect.height);
        private float FloorScrollOffset(int floor) => Mathf.Clamp(_route.Ledge(floor) - _scroll.viewport.rect.height * .60f, 0, ScrollRange);

        private void SetLiftDepth(float depth) => _liftCarrier.anchoredPosition = new Vector2(0, -depth);

        private void SnapRouteToFloor(int floor)
        {
            if (_scroll == null || _liftCarrier == null) return;
            CancelTapTravel();
            _content.anchoredPosition = new Vector2(0, FloorScrollOffset(floor));
            SetLiftDepth(_route.Ledge(floor));
        }

        private void TravelToFloor(int floor)
        {
            if (_scroll == null || _liftCarrier == null) return;
            CancelTapTravel();
            if (!isActiveAndEnabled) { SnapRouteToFloor(floor); return; }
            _tapTravel = StartCoroutine(CoTravelToFloor(floor));
        }

        private IEnumerator CoTravelToFloor(int floor)
        {
            var startView = _content.anchoredPosition.y;
            var startLift = _liftCarrier.anchoredPosition.y;
            var targetView = FloorScrollOffset(floor);
            var targetLift = -_route.Ledge(floor);
            var duration = .42f + Mathf.Min(.58f, Mathf.Abs(targetLift - startLift) / _route.FloorPitch * .09f);
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                var eased = t * t * (3 - 2 * t);
                _content.anchoredPosition = new Vector2(0, Mathf.Lerp(startView, targetView, eased));
                _liftCarrier.anchoredPosition = new Vector2(0, Mathf.Lerp(startLift, targetLift, eased));
                yield return null;
            }
            _content.anchoredPosition = new Vector2(0, targetView);
            SetLiftDepth(-targetLift);
            _tapTravel = null;
        }

        public void CancelTapTravel()
        {
            if (_tapTravel != null) { StopCoroutine(_tapTravel); _tapTravel = null; }
            if (_scroll != null) _scroll.StopMovement();
        }

        private void RefreshSelection()
        {
            if (_selectionTitle == null) return;
            var state = _landings[_selectedFloor - 1].state;
            SetText(_selectionTitle, "Этаж " + _selectedFloor + (state.boss ? " · Хранитель" : ""));
            SetText(_selectionName, !state.hasCatalog ? "Неизведанная глубина" : state.unlocked ? state.name : "Запечатанный проход");
            SetText(_selectionInfo, !state.hasCatalog ? "Устанавливаем связь с шахтой…" : !state.unlocked
                ? "Откройте проход, чтобы продолжить экспедицию. Условия — в досье барьера."
                : state.respawnSeconds > 0 ? "Этаж исследован. Противник вернётся через " + FormatTime(state.respawnSeconds)
                : state.boss ? "Хранитель перекрывает путь в глубину. Изучите его силы и награды перед боем."
                : "Противник на площадке. Осмотрите его характеристики и награды перед боем.");
            SetText(_selectionRewards, !state.hasCatalog ? "" : !state.unlocked ? state.barrierCost : "Награды:\n" + state.rewards);
            _selectionPortrait.sprite = state.portrait;
            _selectionPortrait.enabled = state.unlocked && state.portrait != null;
            ExpeditionDifficultyAura.Set(_selectionPortrait, _difficulty, state.hasCatalog && state.unlocked && state.respawnSeconds <= 0);
            _selectionGate.gameObject.SetActive(state.hasCatalog && !state.unlocked);
            _action.interactable = state.hasCatalog;
            SetText(_actionLabel, !state.hasCatalog ? "ОЖИДАНИЕ…" : !state.unlocked ? "ОТКРЫТЬ ›" : "ПРОДОЛЖИТЬ ›");
            var summon = state.hasCatalog && state.unlocked && state.respawnSeconds > 0 && !state.boss;
            _summonButton.gameObject.SetActive(summon);
            _selectionRewards.gameObject.SetActive(!summon);
            _summonButton.interactable = !_summonBusy;
            SetText(_summonLabel, _summonBusy ? "ПРИЗЫВ…" : "ПРИЗВАТЬ");
        }

        public static void ApplyDifficultyStyle(Transform tabsRoot, string selectedDifficulty)
        {
            if (tabsRoot == null) return;
            tabsRoot.GetComponentInParent<ExpeditionMinePresentation>()?.SetDifficulty(selectedDifficulty);
            foreach (var id in new[] { "easy", "medium", "hard" })
            {
                var tab = tabsRoot.Find("Diff_" + id);
                if (tab == null) continue;
                var selected = string.Equals(id, selectedDifficulty, StringComparison.OrdinalIgnoreCase);
                var pulse = tab.GetComponent<UiNeonPulseOutline>();
                if (pulse != null) { pulse.SetHighlight(false); pulse.enabled = false; }
                var button = tab.GetComponent<Button>();
                if (button != null) ExpeditionUi.StyleButton(button, selected, 27);
                var label = tab.GetComponentInChildren<Text>(true);
                if (label != null) { label.font = ExpeditionTheme.LegacyFont; label.fontSize = 27; label.color = selected ? Ink : Ivory; label.fontStyle = FontStyle.Bold; }
            }
        }

        public void SetDifficulty(string difficulty)
        {
            _difficulty = ExpeditionDifficultyAura.Normalize(difficulty);
            RefreshSelection();
        }

        private static void StyleDifficultyTabs(Transform tabs)
        {
            Rect(tabs as RectTransform, .13f, .88f, .88f, .925f);
            var image = tabs.GetComponent<Image>();
            if (image != null) { image.sprite = null; image.color = Color.clear; image.raycastTarget = false; }
            var layout = tabs.GetComponent<HorizontalLayoutGroup>();
            if (layout != null) { layout.spacing = 8; layout.padding = new RectOffset(); }
        }

        private static Image Plate(Transform parent, string name, float x0, float y0, float x1, float y1)
        {
            return ExpeditionUi.StylePanel(Image(parent, name, Color.white, x0, y0, x1, y1), ExpeditionTheme.Panel);
        }

        private static Image Image(Transform parent, string name, Color color, float x0, float y0, float x1, float y1)
        {
            var rect = ExpeditionUi.Rect(parent, name, x0, y0, x1, y1);
            var image = rect.gameObject.AddComponent<UnityEngine.UI.Image>();
            image.color = color; image.raycastTarget = false;
            return image;
        }

        private static Text Text(Transform parent, string name, string value, int size, Color color, TextAnchor align,
            float x0, float y0, float x1, float y1, bool bold = false)
        {
            var text = ExpeditionUi.Rect(parent, name, x0, y0, x1, y1).gameObject.AddComponent<UnityEngine.UI.Text>();
            text.font = ExpeditionTheme.LegacyFont;
            text.text = value; text.fontSize = size; text.color = color; text.alignment = align;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.raycastTarget = false; text.horizontalOverflow = HorizontalWrapMode.Wrap; text.verticalOverflow = VerticalWrapMode.Truncate;
            text.resizeTextForBestFit = true; text.resizeTextMinSize = Mathf.Max(16, size - 5); text.resizeTextMaxSize = size;
            return text;
        }

        private static Button Button(Transform parent, string name, string label, bool primary, float x0, float y0, float x1, float y1)
        {
            var image = Image(parent, name, Color.white, x0, y0, x1, y1);
            image.raycastTarget = true;
            var button = image.gameObject.AddComponent<UnityEngine.UI.Button>();
            Text(image.transform, "Label", label, 25, primary ? Ink : Ivory, TextAnchor.MiddleCenter, .035f, .06f, .965f, .94f, true);
            ExpeditionUi.StyleButton(button, primary, 25);
            return button;
        }

        private static void Rect(RectTransform rect, float x0, float y0, float x1, float y1) => ExpeditionUi.SetRect(rect, x0, y0, x1, y1);
        private static void SetText(Text text, string value) { if (text != null && text.text != value) text.text = value ?? ""; }
        private static string FormatTime(int seconds) => seconds >= 3600 ? (seconds / 3600).ToString("00") + ":" + (seconds / 60 % 60).ToString("00") + ":" + (seconds % 60).ToString("00") : (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        private sealed class Landing
        {
            public FloorState state;
            public RectTransform rect, room, plate, bossBanner, timerPlate;
            public Image portrait, cost;
            public GameObject barrier;
            public Text number, status, costLabel;
            public KarstCreatureBacklight backlight;
            public KarstAmbientEffects ambience, landscape;
            public KarstRoomEffects slime;
            public KarstMonsterIdle idle;
            public KarstMonsterEffects effects;
        }
    }

    /// <summary>Transfers ownership of the current scroll position to a finger immediately.</summary>
    public sealed class ExpeditionMineRouteScroll : ScrollRect
    {
        public ExpeditionMinePresentation owner;
        public override void OnInitializePotentialDrag(PointerEventData eventData)
        { owner?.CancelTapTravel(); base.OnInitializePotentialDrag(eventData); }
        public override void OnBeginDrag(PointerEventData eventData)
        { owner?.CancelTapTravel(); base.OnBeginDrag(eventData); }
        public override void OnScroll(PointerEventData eventData)
        { owner?.CancelTapTravel(); base.OnScroll(eventData); }
        protected override void OnRectTransformDimensionsChange()
        { base.OnRectTransformDimensionsChange(); owner?.ReflowRoute(); }
    }

}
