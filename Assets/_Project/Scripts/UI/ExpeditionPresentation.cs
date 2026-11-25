using System;
using System.Collections;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Project.Achievements;
using Project.Character;
using Project.Character.UI;
using Project.Friends;
using Project.Leaderboard;
using Project.Match3;
using Project.Nakama;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Scene composition for the shipped Expedition presentation. Gameplay keeps its original controllers.</summary>
    [DefaultExecutionOrder(9000)]
    public sealed class ExpeditionPresentation : MonoBehaviour
    {
        private static bool _registered;
        private Scene _scene;
        private RectTransform _content;
        private Canvas _canvas;
        private RectTransform _modalHost;
        private MainMenuController _menu;
        private RectTransform _sceneBody;
        private bool _tournamentVisible;
        private bool _arenaParticipationLocked;
        private GameObject _startupCover;
        private RectTransform _characterHost;
        private CharacterScreenController _character;
        private AchievementsPanelController _achievements;
        private LeaderboardPanelController _rating;
        private FriendsPanelController _friends;
        private ExpeditionSceneWorld _world;
        private ExpeditionAmbientWorld _ambient;
        private readonly Button[] _navButtons = new Button[5];
        private readonly Image[] _navRules = new Image[5];
        private static bool _openHeroAfterLoad;
        private static string _starterItemAfterLoad, _starterItemOwner;
        private Button _starterButton;
        private static bool _openAchievementsAfterLoad, _openSettingsAfterLoad;

        private void OnEnable()
        {
            _scene = gameObject.scene;
            Register(); // Keep editor hot reloads subscribed for the next scene as well.
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            _registered = false;
            _openHeroAfterLoad = false;
            _starterItemAfterLoad = _starterItemOwner = null;
            _openAchievementsAfterLoad = _openSettingsAfterLoad = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            if (_registered) return;
            _registered = true;
            SceneManager.sceneLoaded += OnLoaded;
        }

        private static void OnLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name != "MainMenu" && scene.name != "ArenaMenu" && scene.name != "MineScene" && scene.name != "WorkshopScene" && scene.name != "DuelMatch3") return;
            foreach (var root in scene.GetRootGameObjects()) if (root.GetComponent<ExpeditionPresentation>() != null) return;
            var host = new GameObject("ExpeditionPresentation");
            SceneManager.MoveGameObjectToScene(host, scene);
            var presentation = host.AddComponent<ExpeditionPresentation>();
            presentation._scene = scene;
            presentation._startupCover = ExpeditionStartupCover.Show(scene);
        }

        private IEnumerator Start()
        {
            yield return null; // Original Awake/Start bindings, including modal factories, must settle first.
            if (_scene.name == "DuelMatch3")
            {
                ExpeditionBattleLayout.Install(_scene);
                if (_startupCover != null) Destroy(_startupCover);
                yield break;
            }
            _menu = InScene<MainMenuController>();
            _canvas = NewCanvas("ExpeditionUi", 70);
            _content = ExpeditionUi.Rect(_canvas.transform, "ExpeditionSafeArea", 0, 0, 1, 1);
            _content.gameObject.AddComponent<ExpeditionSafeArea>();
            _modalHost = NewCanvas("ExpeditionModalHost", 250).transform as RectTransform;
            var waitForInitialHydration = _scene.name == "MainMenu" && !ExpeditionResourceHeader.AccountHasHydratedThisSession;
            var header = _content.gameObject.AddComponent<ExpeditionResourceHeader>();
            header.Build(_content, _modalHost, _menu, _scene.name == "MainMenu");
            _sceneBody = ExpeditionUi.Rect(_content, "ExpeditionScenePageHost", 0, 0, 1, 1);
            _characterHost = ExpeditionUi.Rect(_content, "ExpeditionCharacterPageHost", 0, .105f, 1, .922f);
            var achievementsHost = ExpeditionUi.Rect(_content, "ExpeditionAchievementsPageHost", 0, .105f, 1, .922f);
            var ratingHost = ExpeditionUi.Rect(_content, "ExpeditionRatingPageHost", 0, .105f, 1, .922f);
            var friendsHost = ExpeditionUi.Rect(_content, "ExpeditionFriendsPageHost", 0, .105f, 1, .922f);

            if (_scene.name == "MainMenu") BuildShelter();
            else if (_scene.name == "ArenaMenu") BuildArena();
            else BuildSceneBack();
            _character = InScene<CharacterScreenController>();
            if (_character != null)
            {
                _character.AttachToShell(_characterHost);
                var heroFigure = ExpeditionUi.Find(_characterHost, "ExpeditionHero") as RectTransform;
                if (_world != null && heroFigure != null) _world.Ground("character-backdrop", heroFigure, new Vector2(.5f, .015f), new Vector2(.5f, .48f));
                _character.VisibilityChanged += CharacterVisibility;
                if (_openHeroAfterLoad)
                {
                    _openHeroAfterLoad = false;
                    var starter = LocalAccountCacheScope.IsCurrent(_starterItemOwner) ? _starterItemAfterLoad : null;
                    _starterItemAfterLoad = _starterItemOwner = null;
                    if (starter != null) _character.OpenStarterItem(starter);
                    else _character.Open();
                }
            }
            _achievements = InScene<AchievementsPanelController>();
            _rating = InScene<LeaderboardPanelController>();
            _friends = InScene<FriendsPanelController>();
            if (_achievements != null) { _achievements.AttachToShell(achievementsHost, _modalHost); _achievements.VisibilityChanged += AchievementsVisibility; }
            if (_rating != null) { _rating.AttachToShell(ratingHost); _rating.VisibilityChanged += RatingVisibility; }
            if (_friends != null) { _friends.AttachToShell(friendsHost); _friends.VisibilityChanged += FriendsVisibility; }
            FriendsNavigationBadge.Bind(FindButton("ExpeditionOpenFriends"), _friends);
            if (_openAchievementsAfterLoad && _achievements != null) { _openAchievementsAfterLoad = false; _achievements.Open(); }
            if (_openSettingsAfterLoad && _scene.name == "MainMenu") { _openSettingsAfterLoad = false; Invoke(FindButton("SettingsButton")); }
            _characterHost.SetAsLastSibling();
            var nav = _content.Find("ExpeditionNavigation");
            if (nav != null) nav.SetAsLastSibling();
            var top = _content.Find("ExpeditionResourceHeader");
            if (top != null) top.SetAsLastSibling();
            if (_scene.name == "ArenaMenu") _arenaParticipationLocked = ArenaMatch8Bridge.IsParticipationLocked;
            RefreshPageVisibility();
            PlayerGuidanceService.Changed += RefreshStarterShortcut;
            foreach (var root in _scene.GetRootGameObjects()) ExpeditionCloseButton.StyleWithin(root.transform);
            while (waitForInitialHydration && _startupCover != null && (!header.HydratedCurrentAccount ||
                NakamaBootstrap.Instance == null || !NakamaBootstrap.Instance.InitialSetupCompleted || !ServerConnectionGuard.CanPlay))
            {
                var failed = header.HydrationFailed || NakamaBootstrap.Instance != null && NakamaBootstrap.Instance.InitialSetupFailed;
                ExpeditionStartupCover.SetLoadingState(_startupCover, failed, header.RetryHydration);
                yield return null;
            }
            if (_startupCover != null) Destroy(_startupCover);
            if (_scene.name == "MainMenu") PlayerGuidanceCoordinator.ShelterReady();
        }

        private Canvas NewCanvas(string name, int order)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            SceneManager.MoveGameObjectToScene(go, _scene);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = .5f;
            return canvas;
        }

        private void Background(string art)
        {
            if (_world == null)
            {
                var canvas = NewCanvas("ExpeditionWorld", 5);
                ExpeditionUi.Fill(canvas.transform, "WorldFill", 0, 0, 1, 1, new Color(.02f, .04f, .05f));
                _world = canvas.gameObject.AddComponent<ExpeditionSceneWorld>();
                _world.Build(canvas.transform as RectTransform);
                _ambient = ExpeditionUi.Rect(_world.Illustration.transform, "WorldAtmosphere", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionAmbientWorld>();
                _ambient.raycastTarget = false;
            }
            _world.Show(art);
            _ambient.SetArt(_world.Art);
        }

        private void BuildShelter()
        {
            Background("shelter-mine-light");
            var oldHud = _menu != null ? _menu.transform : null;
            var rating = FindButton("RatingButton", "LeaderboardButton", "BottomButtonRating");
            var friends = FindButton("FriendsButton", "BottomButtonFriends");
            var aura = Find("aura_btn") as RectTransform;
            if (oldHud != null)
            {
                var redirector = ExpeditionUi.Ensure<ExpeditionLegacyHudRedirector>(oldHud.gameObject);
                redirector.Configure(_modalHost);
                var group = ExpeditionUi.Ensure<CanvasGroup>(oldHud.gameObject);
                group.alpha = 0;
                group.blocksRaycasts = false;
                group.interactable = false;
            }

            var shadow = ExpeditionUi.Fill(_sceneBody, "ShelterContactShadow", .6f, .345f, .9f, .355f, new Color(0, 0, 0, .30f));
            shadow.sprite = ExpeditionCombatantFigure.ContactShadow; shadow.raycastTarget = false;
            var hero = ExpeditionUi.Rect(_sceneBody, "ShelterHero", .56f, .35f, .94f, .735f).gameObject.AddComponent<Image>();
            hero.sprite = Resources.Load<Sprite>("Expedition/Art/hero");
            CharacterAppearanceImage.Bind(hero);
            hero.preserveAspect = true;
            hero.raycastTarget = false;
            _world.PlaceShelterFigure(hero.rectTransform, new Vector2(.76f, .35f));
            hero.gameObject.AddComponent<ShelterBookmakerIdle>();
            hero.gameObject.AddComponent<ShelterOutfitIdle>();

            BindShortcut(ExpeditionShelterShortcut.Create(_sceneBody, "ExpeditionOpenRating", "Рейтинг", "shelter-rating", .025f, .325f, () => Invoke(rating), .710f, .768f), rating);
            BindShortcut(ExpeditionShelterShortcut.Create(_sceneBody, "ExpeditionOpenFriends", "Друзья", "shelter-friends", .025f, .325f, () => Invoke(friends), .645f, .703f), friends);
            DailyShortcut("ExpeditionDailyLogin", "Награда за вход", "daily-login", .15f, .495f, false);
            DailyShortcut("ExpeditionDailyQuests", "Задания дня", "daily-quests", .515f, .86f, true);
            EventShortcut("ExpeditionOpenShop", "Магазин", "Expedition/Shop/0313/global_boss_teleport", .135f, .485f, () => ExpeditionShopPanel.Open());
            EventShortcut("ExpeditionOpenGlobalBoss", "Мировой босс", GlobalBossService.Art, .515f, .865f, () => ExpeditionGlobalBossPanel.Open(_modalHost));
            var mail = ExpeditionShelterShortcut.Create(_sceneBody, "ExpeditionOpenMail", "Почта", "shelter-mail", .025f, .325f, () => ExpeditionMailPanel.Open(_modalHost), .580f, .638f);
            ExpeditionMailBadge.Bind(mail);
            if (aura != null)
            {
                aura.SetParent(_sceneBody, false);
                ExpeditionUi.Ensure<ServerAuraButtonView>(aura.gameObject).InstallReadout();
            }
            var card = ExpeditionShelterStyle.ThinFrame(ExpeditionUi.Panel(_sceneBody, "ShelterJourney", .025f, .113f, .975f, .264f));
            var preview = ExpeditionUi.Rect(card.transform, "MinePreview", .015f, .055f, .505f, .945f).gameObject.AddComponent<RawImage>();
            var mineArt = Resources.Load<Sprite>("Expedition/Art/mine-backdrop");
            preview.texture = mineArt != null ? mineArt.texture : null;
            preview.uvRect = new Rect(0, .36f, 1, .36f);
            preview.raycastTarget = false;
            var journeyTitle = ExpeditionUi.Text(card.transform, "Title", "Шахта ждёт", 43, .525f, .66f, .975f, .90f);
            journeyTitle.fontStyle = FontStyles.Bold; journeyTitle.margin = Vector4.zero;
            journeyTitle.enableAutoSizing = true; journeyTitle.fontSizeMin = 36; journeyTitle.fontSizeMax = 43;
            journeyTitle.textWrappingMode = TextWrappingModes.NoWrap;
            ExpeditionUi.Text(card.transform, "Hint", "Новые этажи и редкая руда", 26, .525f, .45f, .975f, .67f);
            PaintedIcon(card.transform, "OreReward", "ore", .53f, .07f, .69f, .46f).sprite = ExpeditionResourceIcons.Get("ore");
            var enter = ExpeditionUi.Button(card.transform, "ExpeditionOpenMine", "В ШАХТУ ›", .705f, .105f, .97f, .43f, () => Load("MineScene"), true, 31);
            ExpeditionButtonSheen.Attach(enter, .35f);
            ExpeditionShelterStyle.ThinFrame(enter.GetComponent<Image>());
            enter.GetComponentInChildren<TMP_Text>().fontStyle = FontStyles.Bold;
            var border = ExpeditionUi.Panel(card.transform, "JourneySteelRim", 0, 0, 1, 1, new Color(1, 1, 1, 1));
            border.fillCenter = false;
            ExpeditionShelterStyle.ThinFrame(border);
            _starterButton = ExpeditionUi.Button(card.transform, "StarterJourney", "", .025f, .07f, .495f, .39f,
                PlayerGuidanceCoordinator.OpenStarterStep, true, 25);

            BuildNavigation();
        }

        private void DailyShortcut(string name, string title, string icon, float x0, float x1, bool quests)
        {
            var button = ExpeditionShelterStyle.Pill(_sceneBody, name, title, Resources.Load<Sprite>("Expedition/Daily/039/" + icon),
                x0, .790f, x1, .840f, () => ExpeditionDailyPanel.Open(_modalHost, quests), 29);
            button.transform.Find("Icon").name = "DailyIcon";
            if (!quests) ExpeditionButtonSheen.Attach(button, 2.65f);
            if (quests) DailyQuestBadge.Bind(button);
            else ExpeditionDailyLoginBadge.Bind(button);
        }

        private void EventShortcut(string name, string title, string resource, float x0, float x1, UnityEngine.Events.UnityAction action)
        {
            var button = ExpeditionShelterStyle.Pill(_sceneBody, name, title, Resources.Load<Sprite>(resource), x0, .276f, x1, .334f, action, 32);
            button.transform.Find("Icon").name = "EventIcon";
            if (name == "ExpeditionOpenShop") ExpeditionButtonSheen.Attach(button, 4.80f);
        }

        private void WorldSign(string name, string text, string icon, float x0, float y0, float x1, float y1, UnityEngine.Events.UnityAction action)
        {
            var button = ExpeditionUi.Button(_sceneBody, name, text, x0, y0, x1, y1, action, false, 29);
            var label = button.GetComponentInChildren<TMP_Text>();
            ExpeditionUi.SetRect(label.rectTransform, .27f, .05f, .97f, .95f);
            PaintedIcon(button.transform, "SignIcon", icon, .025f, .16f, .26f, .84f);
        }

        private static Image PaintedIcon(Transform parent, string name, string key, float x0, float y0, float x1, float y1)
        {
            var image = ExpeditionUi.Rect(parent, name, x0, y0, x1, y1).gameObject.AddComponent<Image>();
            image.sprite = ExpeditionTheme.Icon(key);
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.color = Color.white;
            return image;
        }

        private static void BindShortcut(Button target, Button source) => target.gameObject.AddComponent<ExpeditionShortcutBinding>().Bind(source);

        private void BuildNavigation()
        {
            var tray = ExpeditionUi.Panel(_content, "ExpeditionNavigation", .005f, .008f, .995f, .103f);
            if (_scene.name == "MainMenu") ExpeditionShelterStyle.ThinFrame(tray);
            var labels = new[] { "Убежище", "Достижения", "Герой", "Арена", "Мастерская" };
            var icons = new[] { "home", "", "hero", "swords", "anvil" };
            for (var i = 0; i < labels.Length; i++)
            {
                var index = i;
                var button = ExpeditionUi.Button(tray.transform, "ExpeditionNav" + i, labels[i], i / 5f + .006f, .04f, (i + 1) / 5f - .006f, .96f, () =>
                {
                    if (index == 0) { if (_scene.name == "MainMenu") ClosePages(); else Load("MainMenu"); }
                    else if (index == 1) ShowAchievements();
                    else if (index == 2)
                    {
                        if (ShowStarterEquipShortcut) PlayerGuidanceCoordinator.OpenStarterStep();
                        else ShowCharacter();
                    }
                    else if (index == 3) Load("ArenaMenu");
                    else if (PlayerGuidanceService.WorkshopUnlocked) Load("WorkshopScene");
                }, false, 28);
                _navButtons[i] = button;
                if (_scene.name == "MainMenu") ExpeditionShelterStyle.ThinFrame(button.GetComponent<Image>());
                if (i == 4) ProgressiveContentButton.Bind(button, true);
                if (i == 1) AchievementNavigationBadge.Bind(button);
                var text = button.GetComponentInChildren<TMP_Text>();
                ExpeditionUi.SetRect(text.rectTransform, .01f, .105f, .99f, .37f);
                text.margin = new Vector4(1, 0, 1, 0);
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.enableAutoSizing = true;
                text.fontSizeMin = 16;
                text.fontSizeMax = i == 1 || i == 4 ? 24 : 28;
                text.margin = Vector4.zero;
                if (i == 1 && ExpeditionArt.Icon("trophy") == null)
                {
                    var award = ExpeditionUi.Rect(button.transform, "Icon", .20f, .38f, .80f, .91f).gameObject.AddComponent<ExpeditionNavigationIcon>();
                    award.Kind = 5; award.color = ExpeditionTheme.Amber; award.raycastTarget = false;
                }
                else PaintedIcon(button.transform, "Icon", i == 1 ? "trophy" : icons[i], .20f, .38f, .80f, .91f);
                var rule = ExpeditionUi.Rect(button.transform, "ActiveAmberRim", .12f, .025f, .88f, .047f).gameObject.AddComponent<Image>();
                rule.raycastTarget = false;
                rule.color = ExpeditionTheme.Amber;
                _navRules[i] = rule;
                if (i == 4 && _scene.name == "MainMenu")
                    button.gameObject.AddComponent<WorkshopNavigationBadge>();
            }
            SetNavigation(_scene.name == "MineScene" ? -1 : _scene.name == "WorkshopScene" ? 4 : _scene.name == "ArenaMenu" ? 3 : 0);
        }

        private void ShowAchievements()
        {
            if (ArenaMatch8Bridge.IsParticipationLocked) return;
            if (_achievements != null) _achievements.Open();
            else { _openAchievementsAfterLoad = true; Load("MainMenu"); }
        }
        public static void OpenSettings()
        {
            if (ArenaMatch8Bridge.IsParticipationLocked) return;
            var presentation = UnityEngine.Object.FindFirstObjectByType<ExpeditionPresentation>();
            if (presentation == null) return;
            if (presentation._scene.name == "MainMenu") Invoke(presentation.FindButton("SettingsButton"));
            else { _openSettingsAfterLoad = true; Load("MainMenu"); }
        }

        private void ShowCharacter()
        {
            if (ArenaMatch8Bridge.IsParticipationLocked) return;
            if (_character != null) _character.Open();
            else { _openHeroAfterLoad = true; Load("MainMenu"); }
        }
        public static void OpenCharacter()
        {
            var presentation = UnityEngine.Object.FindFirstObjectByType<ExpeditionPresentation>();
            if (presentation != null) presentation.ShowCharacter();
        }
        internal static void OpenStarterItem(string itemId)
        {
            var presentation = UnityEngine.Object.FindFirstObjectByType<ExpeditionPresentation>();
            if (presentation == null || ArenaMatch8Bridge.IsParticipationLocked) return;
            if (presentation._character != null) presentation._character.OpenStarterItem(itemId);
            else
            {
                _starterItemAfterLoad = itemId;
                _starterItemOwner = LocalAccountCacheScope.Current;
                _openHeroAfterLoad = true;
                Load("MainMenu");
            }
        }
        private bool ShowStarterEquipShortcut => _scene.name == "WorkshopScene" && PlayerGuidanceService.Current?.starter_stage == "equip";
        private void RefreshStarterShortcut()
        {
            PlayerGuidanceCoordinator.RefreshStarterButton(_starterButton, true);
            if (_navButtons[2] != null) ExpeditionUi.Label(_navButtons[2], ShowStarterEquipShortcut ? "Надеть каску" : "Герой");
            var readyToCraft = _character != null && _character.IsVisible && PlayerGuidanceService.Current?.starter_stage == "craft";
            if (_navButtons[4] != null) ExpeditionUi.Label(_navButtons[4], readyToCraft ? "Создать каску" : "Мастерская");
        }
        private void CharacterVisibility(bool visible)
        {
            if (visible) { _achievements?.Close(); _rating?.Close(); _friends?.Close(); }
            RefreshPageVisibility();
        }
        private void AchievementsVisibility(bool visible) { if (visible) { _character?.Close(); _rating?.Close(); _friends?.Close(); } RefreshPageVisibility(); }
        private void RatingVisibility(bool visible) { if (visible) { _character?.Close(); _achievements?.Close(); _friends?.Close(); } RefreshPageVisibility(); }
        private void FriendsVisibility(bool visible) { if (visible) { _character?.Close(); _achievements?.Close(); _rating?.Close(); } RefreshPageVisibility(); }
        private void ClosePages() { _character?.Close(); _achievements?.Close(); _rating?.Close(); _friends?.Close(); }
        /// <summary>Hide scene menu content while its separate tournament overlay is visible.</summary>
        public static void SetTournamentVisible(bool visible)
        {
            var activeScene = SceneManager.GetActiveScene();
            foreach (var root in activeScene.GetRootGameObjects())
            {
                var presentation = root.GetComponent<ExpeditionPresentation>();
                if (presentation == null) continue;
                if (presentation._tournamentVisible == visible) return;
                presentation._tournamentVisible = visible;
                presentation.RefreshPageVisibility();
                return;
            }
        }

        /// <summary>Only the tournament-owned exit/bracket controls remain available during participation.</summary>
        public static void SetArenaParticipationLocked(bool locked)
        {
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            {
                var presentation = root.GetComponent<ExpeditionPresentation>();
                if (presentation == null) continue;
                presentation._arenaParticipationLocked = locked;
                presentation.RefreshPageVisibility();
                return;
            }
        }

        private void RefreshPageVisibility()
        {
            var hero = _character != null && _character.IsVisible;
            var any = hero || (_achievements != null && _achievements.IsVisible) || (_rating != null && _rating.IsVisible) || (_friends != null && _friends.IsVisible);
            if (_sceneBody != null) _sceneBody.gameObject.SetActive(!any && !_tournamentVisible && !_arenaParticipationLocked);
            if (_content != null)
            {
                _content.GetComponent<ExpeditionResourceHeader>()?.SetShelterExpanded(!any && !_tournamentVisible && !_arenaParticipationLocked);
                foreach (var name in new[] { "ExpeditionResourceHeader", "ExpeditionNavigation" })
                {
                    var chrome = _content.Find(name);
                    if (chrome == null) continue;
                    var group = ExpeditionUi.Ensure<CanvasGroup>(chrome.gameObject);
                    group.alpha = _arenaParticipationLocked ? 0 : 1;
                    group.interactable = group.blocksRaycasts = !_arenaParticipationLocked;
                }
            }
            Background(hero ? "character-backdrop" : _achievements != null && _achievements.IsVisible ? "achievements-backdrop" :
                _rating != null && _rating.IsVisible ? "arena-backdrop" : _friends != null && _friends.IsVisible ? "friends-backdrop" :
                _scene.name == "MainMenu" ? "shelter-mine-light" : _scene.name == "MineScene" ? "mine-backdrop" : _scene.name == "WorkshopScene" ? "workshop-backdrop" : "arena-backdrop");
            SetNavigation(hero ? 2 : _achievements != null && _achievements.IsVisible ? 1 : _scene.name == "MineScene" ? -1 : _scene.name == "WorkshopScene" ? 4 : _scene.name == "ArenaMenu" ? 3 : 0);
            RefreshStarterShortcut();
        }
        private void SetNavigation(int active)
        {
            for (var i = 0; i < _navButtons.Length; i++)
            {
                if (_navButtons[i] == null) continue;
                var label = _navButtons[i].GetComponentInChildren<TMP_Text>();
                if (label != null) label.color = i == active ? ExpeditionTheme.Amber : ExpeditionTheme.Ivory;
                if (_navRules[i] != null) _navRules[i].enabled = i == active;
            }
        }
        private void OnDestroy()
        {
            PlayerGuidanceService.Changed -= RefreshStarterShortcut;
            if (_character != null) _character.VisibilityChanged -= CharacterVisibility;
            if (_achievements != null) _achievements.VisibilityChanged -= AchievementsVisibility;
            if (_rating != null) _rating.VisibilityChanged -= RatingVisibility;
            if (_friends != null) _friends.VisibilityChanged -= FriendsVisibility;
        }

        private void BuildSceneBack()
        {
            Background(_scene.name == "MineScene" ? "mine-backdrop" : "workshop-backdrop");
            var oldBackground = Find(_scene.name == "MineScene" ? "MineBackground" : "WorkshopBackground")?.GetComponent<Image>();
            if (oldBackground != null)
            {
                oldBackground.enabled = false; oldBackground.raycastTarget = false;
                // Overlay worlds must share the render mode with scene UI; overlay
                // canvases otherwise cover camera-space UI regardless of sortingOrder.
                var sceneCanvas = oldBackground.GetComponentInParent<Canvas>();
                if (sceneCanvas != null)
                {
                    sceneCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    sceneCanvas.worldCamera = null;
                    sceneCanvas.sortingOrder = 20;
                }
            }
            // The mine and workshop presenters own their complete content area.
            foreach (var button in SceneObjects<Button>())
                if (button.name == "BackButton") button.gameObject.SetActive(false);
            BuildNavigation();
        }

        private void BuildArena()
        {
            Background("arena-backdrop");
            var mode = Find("ModePanel") as RectTransform;
            if (mode == null) return;
            var courtyard = ExpeditionUi.Panel(_sceneBody, "ArenaCourtyard", .024f, .57f, .976f, .896f);
            var art = ExpeditionUi.Fill(courtyard.transform, "CourtyardPainting", .013f, .02f, .987f, .98f, Color.white);
            art.sprite = Resources.Load<Sprite>("Expedition/Art/encounter-arena") ?? Resources.Load<Sprite>("Expedition/Art/arena-backdrop");
            ExpeditionLocalAtmosphere.Install(art.transform, true);
            var buttons = new[] { FindButton("match3Button"), FindButton("match3ProButton"), FindButton("match3Arena_Race"), FindButton("match3Arena"), FindButton("match3Arena_Ore"), FindButton("match3Arena_Gold") };
            mode.SetParent(_sceneBody, false);
            mode.SetAsLastSibling();
            ExpeditionUi.SetRect(mode, .024f, .259f, .976f, .722f);
            var grounds = ExpeditionUi.Rect(mode, "ArenaGrounds", 0, 0, 1, 1);
            var placement = new[]
            {
                Rect.MinMaxRect(0, .665f, .33f, 1),
                Rect.MinMaxRect(.67f, .665f, 1, 1),
                Rect.MinMaxRect(.335f, .435f, .665f, .765f),
                Rect.MinMaxRect(0, 0, .322f, .334f),
                Rect.MinMaxRect(.339f, 0, .661f, .334f),
                Rect.MinMaxRect(.678f, 0, 1, .334f),
            };
            var titles = new[] { "КЛАССИКА", "PRO", "СПУСК", "ТУРНИР КУЗНЕЦА", "ТУРНИР РУДЫ", "ТУРНИР ЗОЛОТА" };
            var notes = new[] { "Бой на равных", "Бой со своим снаряжением", "Гонка за маной", "От 10 слитков · слитки и рецепты", "8 участников · приз рудой", "8 участников · приз золотом" };
            var icons = new[] { "swords", "shield", "mana-drop", "anvil", "ore", "gold" };
            var accents = new[]
            {
                new Color32(212, 130, 87, 255), new Color32(230, 154, 98, 255), new Color32(95, 208, 214, 255),
                new Color32(231, 147, 82, 255), new Color32(134, 197, 198, 255), new Color32(245, 198, 104, 255),
            };
            var entry = ExpeditionUi.Panel(grounds, "TournamentRegistration", .015f, .347f, .985f, .418f);
            ExpeditionUi.Text(entry.transform, "TournamentRegistrationTitle", "ТУРНИРНЫЕ ВОРОТА", 28, .04f, .02f, .96f, .98f,
                TextAlignmentOptions.Center).color = ExpeditionTheme.Amber;
            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (button == null) continue;
                button.transform.SetParent(grounds, false);
                var gate = placement[i];
                ExpeditionUi.SetRect(button.transform as RectTransform, gate.xMin, gate.yMin, gate.xMax, gate.yMax);
                foreach (var graphic in button.GetComponentsInChildren<Graphic>(true)) if (graphic.transform != button.transform) graphic.enabled = false;
                ExpeditionUi.StyleButton(button, false, 28);
                var accent = accents[i];
                var frame = ExpeditionUi.Rect(button.transform, "GateFrame", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionArenaGateFrame>();
                frame.Configure(i < 2 ? ExpeditionArenaGateFrame.Shape.Arch : i == 2
                    ? ExpeditionArenaGateFrame.Shape.Shaft : ExpeditionArenaGateFrame.Shape.Shield, accent);
                frame.raycastTarget = true;
                var oldPlate = button.targetGraphic;
                if (oldPlate != null) oldPlate.enabled = false;
                button.targetGraphic = frame;
                var colors = button.colors;
                colors.normalColor = Color.white;
                colors.selectedColor = new Color(.85f, 1f, .96f);
                button.colors = colors;

                var crest = ExpeditionUi.Rect(button.transform, "GateCrest", .33f, .49f, .67f, .914f);
                var inset = crest.gameObject.AddComponent<ExpeditionCircleGraphic>();
                inset.color = new Color32(10, 20, 25, 255);
                inset.raycastTarget = false;
                var rim = ExpeditionUi.Rect(crest, "Rim", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionCircleGraphic>();
                rim.Ring = true;
                rim.color = accent;
                rim.raycastTarget = false;
                PaintedIcon(button.transform, "ExpeditionModeIcon", icons[i], .35f, .51f, .65f, .89f);
                if (i == 3)
                {
                    ArenaMatch8Bridge.ApplySmithTournamentButtonIcons(button.transform);
                    var ingots = new[] { "Green", "Blue", "Purple" };
                    for (var j = 0; j < ingots.Length; j++)
                    {
                        var ingot = button.transform.Find("ExpeditionSmithIngot" + ingots[j]) as RectTransform;
                        ExpeditionUi.SetRect(ingot, .35f + j * .102f, .56f, .45f + j * .102f, .85f);
                    }
                }
                GameplayConnectionButton.Bind(button);
                var title = ExpeditionUi.Text(button.transform, "ExpeditionModeTitle", titles[i], i < 3 ? 37 : 27,
                    .071f, .265f, .929f, .49f, TextAlignmentOptions.Center);
                title.fontStyle = FontStyles.Bold;
                title.color = accent;
                title.enableAutoSizing = true;
                title.fontSizeMin = 22;
                title.fontSizeMax = title.fontSize;
                var note = ExpeditionUi.Text(button.transform, "ExpeditionModeDescription", notes[i], 26,
                    .076f, i < 3 ? .066f : .102f, .924f, .275f, TextAlignmentOptions.Center);
                note.margin = Vector4.zero;
                note.enableAutoSizing = true;
                note.fontSizeMin = 19;
                note.fontSizeMax = 26;
                note.color = ExpeditionTheme.Muted;
                if (i >= 3) ProgressiveContentButton.Bind(button, false, note);
            }
            for (var i = mode.childCount - 1; i >= 0; i--)
                if (mode.GetChild(i) != grounds) mode.GetChild(i).gameObject.SetActive(false);
            var modeImage = mode.GetComponent<Image>();
            if (modeImage != null) { modeImage.color = Color.clear; modeImage.raycastTarget = false; }

            var sign = ExpeditionUi.Panel(_sceneBody, "ArenaSign", .24f, .808f, .76f, .884f);
            var arenaTitle = ExpeditionUi.Text(sign.transform, "ArenaTitle", "АРЕНА", 62, .06f, .03f, .94f, .97f, TextAlignmentOptions.Center);
            arenaTitle.fontStyle = FontStyles.Bold;
            arenaTitle.color = ExpeditionTheme.Amber;
            var queue = Find("queue") as RectTransform;
            if (queue != null)
            {
                queue.SetParent(_sceneBody, false);
                ExpeditionUi.SetRect(queue, .045f, .119f, .955f, .16f);
                var queueText = queue.GetComponent<TMP_Text>();
                if (queueText != null) { queueText.font = ExpeditionTheme.Font; queueText.fontSize = 32; queueText.color = ExpeditionTheme.Ivory; }
            }
            var oldBack = FindButton("BackButton");
            if (oldBack != null)
            {
                oldBack.gameObject.SetActive(false);
            }
            var toggle = Find("BettingToggle") as RectTransform;
            if (toggle != null)
            {
                toggle.SetParent(_sceneBody, false);
                ExpeditionUi.SetRect(toggle, .055f, .194f, .945f, .24f);
                ExpeditionUi.Ensure<ExpeditionBettingToggle>(toggle.gameObject).Build(_modalHost);
            }
            // Other decoration belongs to the retired world canvas; its actual modal children can still be raised.
            var oldCanvas = Find("Background2D")?.GetComponent<Canvas>();
            if (oldCanvas != null)
            {
                var redirect = oldCanvas.gameObject.AddComponent<ExpeditionLegacyHudRedirector>();
                redirect.Configure(_modalHost);
                var retired = ExpeditionUi.Ensure<CanvasGroup>(oldCanvas.gameObject);
                retired.alpha = 0;
                retired.blocksRaycasts = false;
            }
            BuildNavigation();
        }

        private Button FindButton(params string[] names)
        {
            foreach (var name in names) { var found = Find(name); if (found != null && found.TryGetComponent<Button>(out var button)) return button; }
            return null;
        }
        private Transform Find(string name)
        {
            foreach (var root in _scene.GetRootGameObjects()) { var found = ExpeditionUi.Find(root.transform, name); if (found != null) return found; }
            return null;
        }
        private T InScene<T>() where T : Component { foreach (var component in SceneObjects<T>()) return component; return null; }
        private T[] SceneObjects<T>() where T : Component
        {
            var all = UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            return Array.FindAll(all, component => component.gameObject.scene == _scene);
        }
        private static void Load(string scene)
        {
            if (!ArenaMatch8Bridge.IsParticipationLocked) ExpeditionSceneTransition.Load(scene);
        }
        private static void Invoke(Button button) { if (button != null && button.interactable) button.onClick.Invoke(); }
    }

    /// <summary>Moves modal children out of the retired HUD without touching its live gameplay bindings.</summary>
    public sealed class ExpeditionLegacyHudRedirector : MonoBehaviour
    {
        private RectTransform _host;
        private bool _dirty;
        public void Configure(RectTransform host) { _host = host; _dirty = true; MoveModals(); }
        private void OnTransformChildrenChanged() => _dirty = true;
        private void LateUpdate() { if (_dirty) MoveModals(); }
        private void MoveModals()
        {
            if (_host == null) return;
            _dirty = false;
            for (var i = transform.childCount - 1; i >= 0; i--)
            {
                var child = transform.GetChild(i);
                var name = child.name;
                if (child.GetComponent<AchievementsPanelController>() != null || child.GetComponent<LeaderboardPanelController>() != null || child.GetComponent<FriendsPanelController>() != null || name.IndexOf("Modal", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Dialog", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("PanelRoot", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Toast", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Confirm", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Overlay", StringComparison.OrdinalIgnoreCase) >= 0)
                    child.SetParent(_host, false);
            }
        }
    }

    /// <summary>Presentation for the existing arena preference toggle; its listeners remain intact.</summary>
    public sealed class ExpeditionBettingToggle : MonoBehaviour
    {
        private Toggle _toggle;
        private Image _track, _thumb;
        private TMP_Text _state;
        private RectTransform _modalHost;
        private GameObject _help;
        private bool _last;
        public void Build(RectTransform modalHost)
        {
            _modalHost = modalHost;
            _toggle = GetComponent<Toggle>();
            if (_toggle == null || _track != null) return;
            var legacy = GetComponent<SwitchToggleVisual>();
            if (legacy != null) legacy.enabled = false;
            foreach (Transform child in transform) child.gameObject.SetActive(false);
            var plate = ExpeditionUi.Ensure<Image>(gameObject);
            plate.enabled = true;
            plate.sprite = plate.overrideSprite = null;
            plate.type = Image.Type.Simple;
            plate.color = new Color32(9, 27, 31, 210);
            plate.raycastTarget = true;
            plate.canvasRenderer.cullTransparentMesh = false;
            _toggle.targetGraphic = plate;
            _toggle.graphic = null;
            _toggle.transition = Selectable.Transition.None;
            var label = ExpeditionUi.Text(transform, "ExpeditionBettingLabel", "Ставки на бои", 30, .025f, .08f, .43f, .92f);
            label.enableAutoSizing = true;
            label.fontSizeMin = 22f;
            label.fontSizeMax = 30f;
            ExpeditionUi.Button(transform, "ExpeditionBettingHelp", "?", .44f, .035f, .54f, .965f, OpenHelp, false, 32f);
            _state = ExpeditionUi.Text(transform, "ExpeditionBettingState", "", 23, .55f, .08f, .78f, .92f, TextAlignmentOptions.Right);
            _state.margin = Vector4.zero;
            _track = ExpeditionUi.Fill(transform, "ExpeditionBettingTrack", .82f, .32f, .975f, .68f, ExpeditionTheme.Teal);
            _thumb = ExpeditionUi.Fill(_track.transform, "Thumb", .06f, .13f, .46f, .87f, ExpeditionTheme.Ivory);
            _track.raycastTarget = _thumb.raycastTarget = false;
            _toggle.onValueChanged.AddListener(Refresh);
            Refresh(_toggle.isOn);
        }

        private void OpenHelp()
        {
            if (_modalHost == null) return;
            if (_help == null)
            {
                var dim = ExpeditionUi.Fill(_modalHost, "ExpeditionBettingHelpModal", 0, 0, 1, 1, new Color(.015f, .025f, .03f, .87f));
                dim.raycastTarget = true;
                _help = dim.gameObject;
                var safe = ExpeditionUi.Rect(dim.transform, "SafeArea", 0, 0, 1, 1);
                safe.gameObject.AddComponent<ExpeditionSafeArea>();
                var panel = ExpeditionUi.Panel(safe, "BettingHelpPanel", .075f, .25f, .925f, .75f);
                var title = HelpText(panel.transform, "Title", "Как работают ставки", 42f, .81f, .95f);
                title.color = ExpeditionTheme.Amber;
                title.fontStyle = FontStyles.Bold;

                HelpText(panel.transform, "Rules", "Перед четвертьфиналом и полуфиналом выберите победителя в чужих парах. Прогнозы бесплатны. До начала боя их можно изменить или снять.\n\nВерный прогноз увеличивает приз чемпиона в золоте и руде, неверный уменьшает. Проценты указаны под сеткой.", 31f, .42f, .79f);

                var example = ExpeditionUi.Fill(panel.transform, "ExamplePanel", .055f, .18f, .945f, .41f, new Color32(14, 37, 42, 230));
                var exampleTitle = HelpText(example.transform, "ExampleTitle", "Пример при +10% и −10%", 29f, .62f, .92f);
                exampleTitle.color = ExpeditionTheme.Amber;
                exampleTitle.fontStyle = FontStyles.Bold;
                HelpText(example.transform, "Example", "Три верных прогноза и один неверный дают +20%. Приз чемпиона вырастет с 1 200 до 1 440 золота.", 29f, .07f, .62f);
                ExpeditionUi.Button(panel.transform, "Continue", "Понятно", .29f, .045f, .71f, .155f, CloseHelp, false, 31f);
                if (Application.isPlaying) panel.gameObject.AddComponent<ExpeditionPanelArrival>();
            }

            _help.transform.SetAsLastSibling();
            _help.SetActive(true);
        }

        private static TMP_Text HelpText(Transform parent, string name, string value, float size, float lower, float upper)
        {
            var text = ExpeditionUi.Text(parent, name, value, size, .055f, lower, .945f, upper);
            text.margin = Vector4.zero;
            text.enableAutoSizing = true;
            text.fontSizeMin = size * .70f;
            text.fontSizeMax = size;
            return text;
        }

        private void CloseHelp() { if (_help != null) _help.SetActive(false); }
        private void OnDisable() => CloseHelp();

        private void LateUpdate()
        {
            // Some arena flows restore the saved preference with SetIsOnWithoutNotify.
            if (_toggle != null && _last != _toggle.isOn) Refresh(_toggle.isOn);
        }
        private void Refresh(bool value)
        {
            _last = value;
            if (_track == null) return;
            _track.color = value ? ExpeditionTheme.Amber : ExpeditionTheme.Teal;
            _thumb.color = value ? ExpeditionTheme.Panel : ExpeditionTheme.Ivory;
            ExpeditionUi.SetRect(_thumb.rectTransform, value ? .54f : .06f, .13f, value ? .94f : .46f, .87f);
            _state.text = value ? "ВКЛ." : "ВЫКЛ.";
            _state.color = value ? ExpeditionTheme.Amber : ExpeditionTheme.Muted;
        }
        private void OnDestroy() { if (_toggle != null) _toggle.onValueChanged.RemoveListener(Refresh); }
    }

    public sealed class ExpeditionSafeArea : MonoBehaviour
    {
        private Rect _last;
        private Vector2Int _screen;
        private void OnEnable() => Apply();
        private void Update() { if (_last != Screen.safeArea || _screen.x != Screen.width || _screen.y != Screen.height) Apply(); }
        private void Apply()
        {
            if (Screen.width <= 0 || Screen.height <= 0) return;
            var safe = Screen.safeArea;
            if (safe.width <= 0 || safe.height <= 0 || safe.xMin < 0 || safe.yMin < 0 || safe.xMax > Screen.width || safe.yMax > Screen.height)
                safe = new Rect(0, 0, Screen.width, Screen.height);
            _last = safe;
            _screen = new Vector2Int(Screen.width, Screen.height);
            var rt = (RectTransform)transform;
            rt.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            rt.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }
    }

    public sealed class ExpeditionResourceHeader : MonoBehaviour
    {
        private static readonly (string Id, string Title, Color32 Metal)[] SupplyCompartments =
        {
            ("gold", "Золото", new Color32(221, 158, 72, 255)),
            ("ore", "Руда", new Color32(191, 112, 98, 255)),
            ("matter", "Материя", new Color32(178, 132, 218, 255)),
            ("energy", "Энергия", new Color32(120, 187, 145, 255)),
            ("ingots", "Слитки", new Color32(134, 168, 187, 255)),
        };
        private TMP_Text _name, _energy, _gold, _ore, _level, _matter, _xpValue;
        private RectTransform _headerRoot, _profileBar, _resourceRow, _avatarRoot, _suppliesRoot, _settingsRoot, _xpTrack;
        private bool _shelterStyle, _shelterExpanded = true;
        private Vector2 _profileSize;
        public bool ShelterStyle => _shelterStyle;
#if UNITY_EDITOR
        internal Action<string> EditorResourceClickOverride;
#endif
        private TMP_Text _drawer;
        private readonly TMP_Text[] _drawerValues = new TMP_Text[SupplyCompartments.Length];
        private Image _xp;
        private RectTransform _modalHost;
        private MainMenuController _menu;
        private GameObject _drawerRoot;
        private CancellationTokenSource _cts;
        private CancellationTokenSource _profileCts;
        private string _accountScope;
        private float _nextScopeCheck;
        private float _nextProfileRefresh;
        private int _accountGeneration, _sessionEpoch;
        private int _nameRevision, _characterRevision;
        private string _confirmedName;
        private CharacterGetRpcResponse _confirmedCharacter;
        private ShelterSnapshot _snapshot;
        private int _profileVersion;
        private EnergyHeaderPurchaseController _energyPurchase;
        private bool _hydrated, _hydrating, _hydrationFailed;
        private static string _hydratedAccountScope;
        private static int _hydratedGeneration, _hydratedEpoch;
        public static bool AccountHasHydratedThisSession => Project.Nakama.LocalAccountCacheScope.IsCurrent(_hydratedAccountScope) &&
            _hydratedGeneration == NakamaBootstrap.Instance.AuthenticationGeneration && _hydratedEpoch == NakamaBootstrap.GetLocalSessionEpoch();
        public bool HydratedCurrentAccount => _hydrated && Project.Nakama.LocalAccountCacheScope.IsCurrent(_accountScope) &&
            _accountGeneration == NakamaBootstrap.Instance.AuthenticationGeneration && _sessionEpoch == NakamaBootstrap.GetLocalSessionEpoch();
        public bool HydrationFailed => _hydrationFailed;

        public void Build(RectTransform parent, RectTransform modalHost, MainMenuController menu, bool shelterStyle = false)
        {
            _menu = menu;
            _modalHost = modalHost;
            _cts = new CancellationTokenSource();
            _shelterStyle = shelterStyle;
            if (shelterStyle) BuildShelterHeader(parent);
            else
            {
            var header = ExpeditionUi.Panel(parent, "ExpeditionResourceHeader", .014f, .929f, .986f, .995f);
            var avatar = ExpeditionUi.Button(header.transform, "ExpeditionOpenHero", "", .004f, -.035f, .135f, 1.035f, ExpeditionPresentation.OpenCharacter);
            var portrait = ExpeditionUi.Rect(avatar.transform, "Portrait", .04f, .04f, .96f, .96f).gameObject.AddComponent<Image>();
            portrait.sprite = ExpeditionTheme.Icon("hero");
            CharacterAppearanceImage.Bind(portrait, true);
            portrait.preserveAspect = true;
            portrait.raycastTarget = false;
            _name = ExpeditionUi.Text(header.transform, "ProfileName", "Загрузка…", 26, .146f, .53f, .315f, .88f);
            _name.margin = Vector4.zero;
            _name.textWrappingMode = TextWrappingModes.NoWrap;
            _name.enableAutoSizing = true;
            _name.fontSizeMin = 20;
            _name.fontSizeMax = 26;
            _level = ExpeditionUi.Text(header.transform, "Level", "Уровень —", 19, .146f, .28f, .315f, .51f);
            _level.margin = Vector4.zero;
            _level.textWrappingMode = TextWrappingModes.NoWrap;
            _level.color = ExpeditionTheme.Muted;
            var track = ExpeditionUi.Fill(header.transform, "XpTrack", .146f, .16f, .309f, .205f, new Color32(5, 19, 22, 255));
            track.gameObject.AddComponent<RectMask2D>();
            _xp = ExpeditionUi.Fill(track.transform, "XpFill", 0, 0, 0, 1, ExpeditionTheme.Amber);
            _energy = Resource(header.transform, "Энергия +", .325f, .496f, OpenEnergy);
            _gold = Resource(header.transform, "Золото", .498f, .669f, OpenDrawer);
            _ore = Resource(header.transform, "Руда", .671f, .842f, OpenDrawer);
            var supplies = ExpeditionUi.Button(header.transform, "ExpeditionOpenSupplies", "Запасы", .846f, .17f, .916f, .83f, OpenDrawer, false, 18);
            var suppliesLabel = supplies.GetComponentInChildren<TMP_Text>();
            suppliesLabel.gameObject.SetActive(false);
            var bag = ExpeditionUi.Rect(supplies.transform, "Bag", .02f, .02f, .98f, .98f).gameObject.AddComponent<Image>();
            bag.sprite = ExpeditionTheme.Icon("bag"); bag.preserveAspect = true; bag.raycastTarget = false;
            IconOnly(supplies, bag);
            var settings = ExpeditionUi.Button(header.transform, "ExpeditionOpenSettings", "", .922f, .17f, .992f, .83f, ExpeditionPresentation.OpenSettings, false, 18);
            var gearRect = ExpeditionUi.Rect(settings.transform, "SettingsIcon", .02f, .02f, .98f, .98f);
            var settingsSprite = ExpeditionArt.Icon("settings");
            if (settingsSprite != null)
            {
                var gear = gearRect.gameObject.AddComponent<Image>();
                gear.sprite = settingsSprite; gear.preserveAspect = true; gear.raycastTarget = false;
                IconOnly(settings, gear);
            }
            else
            {
                var gear = gearRect.gameObject.AddComponent<ExpeditionNavigationIcon>();
                gear.Kind = 6; gear.color = ExpeditionTheme.Ivory; gear.raycastTarget = false;
                IconOnly(settings, gear);
            }
            }
            PlayerResourcesService.CachedResourcesChanged += Refresh;
            PlayerResourcesService.DisplayChanged += Refresh;
            CharacterAppearanceService.UnlockRewardsGranted += OnUnlockRewardsGranted;
            CharacterProfileService.MutationConfirmed += OnCharacterMutation;
            NicknameService.UsernameChanged += OnName;
            ServerConnectionGuard.Changed += OnConnectionChanged;
            Refresh();
        }

        private void BuildShelterHeader(RectTransform parent)
        {
            _headerRoot = ExpeditionUi.Rect(parent, "ExpeditionResourceHeader", .014f, .852f, .986f, .995f);
            _profileBar = ExpeditionShelterStyle.ThinFrame(ExpeditionUi.Panel(_headerRoot, "ProfileBar", 0, .40f, 1, 1)).rectTransform;
            var avatar = ExpeditionUi.Button(_profileBar, "ExpeditionOpenHero", "", 0, 0, .16f, 1, ExpeditionPresentation.OpenCharacter);
            _avatarRoot = avatar.transform as RectTransform;
            var hit = avatar.GetComponent<Image>(); hit.sprite = null; hit.color = Color.clear;
            avatar.GetComponentInChildren<TMP_Text>().gameObject.SetActive(false);
            var maskRoot = ExpeditionUi.Rect(avatar.transform, "PortraitMask", .035f, .035f, .965f, .965f);
            var disc = maskRoot.gameObject.AddComponent<ExpeditionCircleGraphic>(); disc.raycastTarget = false;
            maskRoot.gameObject.AddComponent<Mask>().showMaskGraphic = false;
            var portrait = ExpeditionUi.Fill(maskRoot, "Portrait", 0, 0, 1, 1, Color.white);
            portrait.sprite = ExpeditionTheme.Icon("hero"); portrait.preserveAspect = true;
            CharacterAppearanceImage.Bind(portrait, true);
            var rim = ExpeditionUi.Rect(avatar.transform, "PortraitRim", 0, 0, 1, 1).gameObject.AddComponent<ExpeditionCircleGraphic>();
            rim.Ring = true; rim.color = new Color32(208, 162, 83, 255); rim.raycastTarget = false;
            avatar.targetGraphic = rim;
            _name = ExpeditionUi.Text(_profileBar, "ProfileName", "Загрузка…", 39, .18f, .51f, .69f, .91f);
            _name.fontStyle = FontStyles.Bold; _name.margin = Vector4.zero;
            _name.textWrappingMode = TextWrappingModes.NoWrap; _name.enableAutoSizing = true; _name.fontSizeMin = 25; _name.fontSizeMax = 39;
            _level = ExpeditionUi.Text(_profileBar, "Level", "Уровень —", 26, .18f, .27f, .46f, .52f);
            _level.margin = Vector4.zero; _level.textWrappingMode = TextWrappingModes.NoWrap;
            _level.enableAutoSizing = true; _level.fontSizeMin = 19; _level.fontSizeMax = 26;
            _xpValue = ExpeditionUi.Text(_profileBar, "XpValue", "—", 21, .48f, .22f, .70f, .45f, TextAlignmentOptions.MidlineRight);
            _xpValue.margin = Vector4.zero; _xpValue.color = ExpeditionTheme.Muted;
            _xpValue.enableAutoSizing = true; _xpValue.fontSizeMin = 15; _xpValue.fontSizeMax = 21;
            var track = ExpeditionUi.Fill(_profileBar, "XpTrack", .18f, .14f, .69f, .205f, new Color32(5, 19, 22, 255));
            _xpTrack = track.rectTransform; track.gameObject.AddComponent<RectMask2D>();
            _xp = ExpeditionUi.Fill(track.transform, "XpFill", 0, 0, 0, 1, ExpeditionTheme.Amber);
            var supplies = SquareIcon(_profileBar, "ExpeditionOpenSupplies", "bag", OpenDrawer);
            _suppliesRoot = supplies.transform as RectTransform;
            var settings = SquareIcon(_profileBar, "ExpeditionOpenSettings", "settings", ExpeditionPresentation.OpenSettings);
            _settingsRoot = settings.transform as RectTransform;
            _resourceRow = ExpeditionUi.Rect(_headerRoot, "ResourceRow", 0, 0, 1, .34f);
            _ore = ResourceCard("ore", 0); _gold = ResourceCard("gold", 1); _matter = ResourceCard("matter", 2); _energy = ResourceCard("energy", 3);
            LayoutShelterHeader();
        }

        private static Button SquareIcon(Transform parent, string name, string resource, UnityEngine.Events.UnityAction action)
        {
            var button = ExpeditionUi.Button(parent, name, "", 0, 0, 1, 1, action);
            button.GetComponentInChildren<TMP_Text>().gameObject.SetActive(false);
            ExpeditionShelterStyle.ThinFrame(button.GetComponent<Image>());
            var icon = ExpeditionUi.Fill(button.transform, "Icon", .12f, .12f, .88f, .88f, Color.white);
            icon.sprite = ExpeditionTheme.Icon(resource); icon.preserveAspect = true; icon.raycastTarget = false;
            return button;
        }

        private TMP_Text ResourceCard(string key, int index)
        {
            var cell = ExpeditionShelterStyle.ThinFrame(ExpeditionUi.Panel(_resourceRow, "Resource_" + key, index / 4f + .002f, 0, (index + 1) / 4f - .002f, 1));
            var icon = ExpeditionUi.Fill(cell.transform, "ResourceIcon", .025f, .10f, .275f, .90f, Color.white);
            icon.sprite = ExpeditionResourceIcons.Get(key); icon.preserveAspect = true;
            var value = ExpeditionUi.Text(cell.transform, "Value", "—", 30, .28f, .12f, .775f, .88f, TextAlignmentOptions.Center);
            value.margin = Vector4.zero; value.textWrappingMode = TextWrappingModes.NoWrap;
            value.enableAutoSizing = true; value.fontSizeMin = 20; value.fontSizeMax = 30;
            ExpeditionShelterStyle.ResourcePlus(cell.transform,
                () => { if (key == "energy") OpenEnergy(); else OpenResourceShop(key); });
            return value;
        }

        private void OpenResourceShop(string resource)
        {
#if UNITY_EDITOR
            if (EditorResourceClickOverride != null) { EditorResourceClickOverride(resource); return; }
#endif
            var shop = UnityEngine.Object.FindFirstObjectByType<ExpeditionShopPanel>();
            if (shop == null && _modalHost != null) shop = ExpeditionShopPanel.Open(_modalHost);
            shop?.SelectTab(resource == "matter" ? "rub" : "resources");
        }

        public void SetShelterExpanded(bool expanded)
        {
            if (!_shelterStyle || _headerRoot == null || expanded == _shelterExpanded) return;
            _shelterExpanded = expanded;
            ExpeditionUi.SetRect(_headerRoot, .014f, expanded ? .852f : .929f, .986f, .995f);
            ExpeditionUi.SetRect(_profileBar, 0, expanded ? .40f : 0, 1, 1);
            _resourceRow.gameObject.SetActive(expanded);
            _profileSize = Vector2.zero; LayoutShelterHeader();
        }

        private void LateUpdate() { if (_shelterStyle) LayoutShelterHeader(); }
        private void LayoutShelterHeader()
        {
            if (_profileBar == null) return;
            var size = _profileBar.rect.size; if (size.x <= 0 || size.y <= 0 || size == _profileSize) return;
            _profileSize = size;
            var side = size.y * .82f; var gap = size.y * .11f; var pad = size.y * .07f;
            void Square(RectTransform rect, float x, float edge)
            {
                rect.anchorMin = rect.anchorMax = new Vector2(0, .5f); rect.pivot = Vector2.one * .5f;
                rect.sizeDelta = Vector2.one * edge; rect.anchoredPosition = new Vector2(x, 0);
            }
            Square(_avatarRoot, size.y * .52f, size.y * 1.04f);
            Square(_settingsRoot, size.x - pad - side * .5f, side);
            Square(_suppliesRoot, size.x - pad - side * 1.5f - gap, side);
            var left = size.y * 1.13f / size.x; var right = (size.x - pad * 2 - side * 2 - gap) / size.x;
            ExpeditionUi.SetRect(_name.rectTransform, left, .51f, right, .91f);
            ExpeditionUi.SetRect(_level.rectTransform, left, .27f, Mathf.Lerp(left, right, .52f), .53f);
            ExpeditionUi.SetRect(_xpValue.rectTransform, Mathf.Lerp(left, right, .51f), .23f, right, .45f);
            ExpeditionUi.SetRect(_xpTrack, left, .14f, right, .205f);
        }

        private static void IconOnly(Button button, Graphic icon)
        {
            var hitArea = button.GetComponent<Image>();
            hitArea.sprite = null; hitArea.overrideSprite = null; hitArea.color = Color.clear;
            hitArea.raycastTarget = true;
            button.targetGraphic = icon;
        }

        private void Update()
        {
            if (_cts == null || Time.unscaledTime < _nextScopeCheck) return;
            _nextScopeCheck = Time.unscaledTime + .5f;
            if (SyncAccountScope()) Refresh();
            if (!_hydrating && _accountScope != null && ServerConnectionGuard.CanPlay && Time.unscaledTime >= _nextProfileRefresh)
                BeginProfileRefresh();
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused) _nextProfileRefresh = 0;
        }

        private bool SyncAccountScope()
        {
            var scope = Project.Nakama.LocalAccountCacheScope.Current;
            var generation = NakamaBootstrap.Instance?.AuthenticationGeneration ?? 0;
            var epoch = NakamaBootstrap.GetLocalSessionEpoch();
            if (scope == _accountScope && generation == _accountGeneration && epoch == _sessionEpoch) return false;
            _accountScope = scope;
            _accountGeneration = generation;
            _sessionEpoch = epoch;
            _profileVersion++;
            _profileCts?.Cancel();
            _snapshot = null;
            _confirmedCharacter = null;
            _confirmedName = null;
            _hydrating = false;
            _nextProfileRefresh = 0;
            _hydrated = _hydrationFailed = false;
            _name.text = "Загрузка…";
            _level.text = "Уровень —";
            if (_xpValue != null) _xpValue.text = "—";
            SetXpFraction(0);
            _menu?.ClearShelterSnapshot();
            return true;
        }

        private void BeginProfileRefresh()
        {
            _profileCts?.Cancel();
            _profileCts?.Dispose();
            _profileCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _hydrationFailed = false;
            _ = RefreshProfile(_profileCts.Token, _accountScope, ++_profileVersion);
        }
        public void RetryHydration()
        {
            if (_hydrating || _cts == null || _cts.IsCancellationRequested) return;
            _ = RetryInitialSetup();
            _nextProfileRefresh = 0;
        }
        private async Task RetryInitialSetup()
        {
            try { if (NakamaBootstrap.Instance != null) await NakamaBootstrap.Instance.CompleteInitialSetupAsync(_cts.Token); }
            catch { /* The explicit loading error remains visible; the connection guard retries independently. */ }
        }
        private void OnConnectionChanged(bool available) { if (available) _nextProfileRefresh = 0; }

        private bool CanApplyProfile(CancellationToken token, string scope, int version) =>
            !token.IsCancellationRequested && this != null && version == _profileVersion &&
            string.Equals(scope, _accountScope, StringComparison.Ordinal) &&
            Project.Nakama.LocalAccountCacheScope.IsCurrent(scope);

        private TMP_Text Resource(Transform parent, string title, float left, float right, UnityEngine.Events.UnityAction action)
        {
            var button = ExpeditionUi.Button(parent, "ExpeditionOpen" + title.Replace(" ", ""), "", left, .07f, right, .93f, action, false, 34);
            var label = button.GetComponentInChildren<TMP_Text>();
            label.gameObject.SetActive(false);
            var contents = ExpeditionUi.Rect(button.transform, "ResourceContents", .13f, .19f, .87f, .81f);
            var row = contents.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.childAlignment = TextAnchor.MiddleCenter;
            row.spacing = 6;
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = row.childForceExpandHeight = false;
            var icon = ExpeditionUi.Rect(contents, "ResourceIcon", 0, 0, 1, 1).gameObject.AddComponent<Image>();
            icon.sprite = ExpeditionResourceIcons.Get(title.StartsWith("Энергия") ? "energy" : title == "Золото" ? "gold" : "ore");
            icon.preserveAspect = true; icon.raycastTarget = false;
            var iconSize = icon.gameObject.AddComponent<LayoutElement>();
            iconSize.minWidth = iconSize.preferredWidth = 34;
            iconSize.minHeight = iconSize.preferredHeight = 42;
            var value = ExpeditionUi.Text(contents, "Value", "—", 29, 0, 0, 1, 1, TextAlignmentOptions.Center);
            value.margin = Vector4.zero;
            value.textWrappingMode = TextWrappingModes.NoWrap;
            value.enableAutoSizing = true;
            value.fontSizeMin = 23;
            value.fontSizeMax = 29;
            value.overflowMode = TextOverflowModes.Overflow;
            var valueSize = value.gameObject.AddComponent<LayoutElement>();
            valueSize.minWidth = 0;
            valueSize.flexibleWidth = 1;
            valueSize.minHeight = valueSize.preferredHeight = 42;
            return value;
        }

        private async Task RefreshResources(CancellationToken token)
        {
            try { await PlayerResourcesService.GetAsync(token); }
            catch (OperationCanceledException) { }
            catch (Exception) { /* Keep the last account-scoped cached snapshot visible while offline. */ }
        }
        private void OnUnlockRewardsGranted(int matter)
        {
            if (matter > 0 && _cts != null && !_cts.IsCancellationRequested) _ = RefreshResources(_cts.Token);
        }
        private async Task RefreshProfile(CancellationToken token, string scope, int version)
        {
            _hydrating = true;
            _nextProfileRefresh = Time.unscaledTime + 5;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var bootstrap = NakamaBootstrap.Instance;
                var session = bootstrap.Session;
                var socket = bootstrap.Socket;
                var sequence = PlayerResourcesService.NextRequestSequence();
                var nameRevision = _nameRevision;
                var characterRevision = _characterRevision;
                var snapshot = await ShelterSnapshot.ReadAsync(bootstrap, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                if (!CanApplyProfile(token, scope, version) || !ReferenceEquals(bootstrap, NakamaBootstrap.Instance) ||
                    !ReferenceEquals(session, bootstrap.Session) || !ReferenceEquals(socket, bootstrap.Socket) ||
                    !bootstrap.GameplaySessionAllowed || _accountGeneration != bootstrap.AuthenticationGeneration ||
                    _sessionEpoch != NakamaBootstrap.GetLocalSessionEpoch()) return;
                if (snapshot?.Complete != true)
                    throw new InvalidOperationException("Initial account snapshot is incomplete.");
                snapshot.resources = PlayerResourcesService.ApplySnapshot(scope, sequence, snapshot.resources);
                ApplyConcurrentChanges(snapshot, nameRevision, characterRevision);
                if (!TryApplyHydration(snapshot, scope, version, token)) return;
                NicknameService.RememberUsername(scope, snapshot.username);
                _nextProfileRefresh = Time.unscaledTime + UnityEngine.Random.Range(60f, 75f);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (CanApplyProfile(token, scope, version))
                {
                    _hydrationFailed = !_hydrated;
                    _nextProfileRefresh = Time.unscaledTime + UnityEngine.Random.Range(5f, 10f);
                }
            }
            finally { if (version == _profileVersion) _hydrating = false; }
        }
        private bool TryApplyHydration(ShelterSnapshot snapshot, string scope, int version, CancellationToken token)
        {
            if (!CanApplyProfile(token, scope, version) || snapshot?.Complete != true ||
                _accountGeneration != NakamaBootstrap.Instance.AuthenticationGeneration || _sessionEpoch != NakamaBootstrap.GetLocalSessionEpoch()) return false;
            _snapshot = snapshot;
            ApplyHeaderValues(snapshot.level, snapshot.xp, snapshot.username, snapshot.resources, scope);
            WorkshopNavigationBadge.Remember(scope, snapshot.workshop_ready_at);
            _menu?.DisplayShelterSnapshot(snapshot);
            return true;
        }
        private void ApplyConcurrentChanges(ShelterSnapshot snapshot, int nameRevision, int characterRevision)
        {
            if (nameRevision != _nameRevision) snapshot.username = _confirmedName;
            if (characterRevision != _characterRevision) MergeCharacter(snapshot, _confirmedCharacter);
        }
        private void ApplyHeaderValues(int playerLevel, int xp, string username, PlayerResourcesRpcResponse resources, string scope)
        {
            _level.text = "Уровень " + playerLevel;
            PlayerLevelXpTable.GetBarState(xp, out _, out var fraction, out _);
            if (_xpValue != null)
            {
                var level = Mathf.Clamp(playerLevel, 1, PlayerLevelXpTable.MaxLevel);
                if (level == PlayerLevelXpTable.MaxLevel) { _xpValue.text = "MAX"; fraction = 1; }
                else
                {
                    var start = PlayerLevelXpTable.Thresholds[level - 1]; var span = PlayerLevelXpTable.Thresholds[level] - start;
                    _xpValue.text = Mathf.Clamp(xp - start, 0, span) + " / " + span;
                }
            }
            SetXpFraction(fraction); _name.text = username;
            _hydrated = true; _hydrationFailed = false; _hydratedAccountScope = scope;
            _hydratedGeneration = _accountGeneration; _hydratedEpoch = _sessionEpoch;
            RenderResources(resources);
        }
        private void OnName(string value)
        {
            SyncAccountScope();
            _confirmedName = value;
            _nameRevision++;
            if (_snapshot == null) return;
            _snapshot.username = value;
            _name.text = value;
            _menu?.DisplayShelterSnapshot(_snapshot);
        }
        private static void MergeCharacter(ShelterSnapshot snapshot, CharacterGetRpcResponse profile)
        {
            snapshot.level = profile.progression.level;
            snapshot.xp = profile.progression.xp;
            if (profile.workshop_output_def_ids != null)
                snapshot.workshop_ready_at = ShelterSnapshot.WorkshopDeadlines(profile);
        }
        private void OnCharacterMutation(CharacterGetRpcResponse profile)
        {
            SyncAccountScope();
            if (profile?.progression == null || !LocalAccountCacheScope.IsCurrent(profile.progression.localAccountScope)) return;
            _confirmedCharacter = profile;
            _characterRevision++;
            if (_snapshot == null) return;
            MergeCharacter(_snapshot, profile);
            ApplyHeaderValues(_snapshot.level, _snapshot.xp, _snapshot.username, _snapshot.resources, _accountScope);
            WorkshopNavigationBadge.Remember(_accountScope, _snapshot.workshop_ready_at);
            _menu?.DisplayShelterSnapshot(_snapshot);
        }
        private void SetXpFraction(float fraction)
        {
            if (_xp == null) return;
            ExpeditionUi.SetRect(_xp.rectTransform, 0, 0, float.IsNaN(fraction) ? 0 : Mathf.Clamp01(fraction), 1);
        }
        private void Refresh()
        {
            if (_energy == null) return;
            SyncAccountScope();
            if (!HydratedCurrentAccount || !PlayerResourcesService.TryReadCached(out var value))
            {
                RenderResources(null);
                return;
            }
            if (_snapshot != null) _snapshot.resources = value;
            RenderResources(value);
        }
        private void RenderResources(PlayerResourcesRpcResponse value)
        {
            value = PlayerResourcesService.ForDisplay(value);
            if (value == null)
            {
                _energy.text = _gold.text = _ore.text = "—";
                if (_matter != null) _matter.text = "—";
                if (_drawer != null)
                {
                    _drawer.text = "Загрузка запасов…";
                    foreach (var amount in _drawerValues) amount.text = "—";
                }
                return;
            }
            _energy.text = Short(value.energy);
            _gold.text = Short(value.gold);
            _ore.text = Short(value.ore);
            if (_matter != null) _matter.text = Short(value.matter);
            if (_drawer != null)
            {
                _drawer.text = "";
                _drawerValues[0].text = _gold.text;
                _drawerValues[1].text = _ore.text;
                _drawerValues[2].text = Short(value.matter);
                _drawerValues[3].text = _energy.text;
                _drawerValues[4].text = value.ingots.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"));
            }
        }
        private static string Short(long value) => CompactResourceAmount.Format(value);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetHydratedAccount() => _hydratedAccountScope = null;
        private void OpenDrawer()
        {
            if (_drawerRoot == null)
            {
                var scrim = ExpeditionUi.Fill(_modalHost, "ExpeditionSupplies", 0, 0, 1, 1, new Color(.015f, .021f, .022f, .87f));
                scrim.raycastTarget = true;
                _drawerRoot = scrim.gameObject;
                var safe = ExpeditionUi.Rect(scrim.transform, "SuppliesSafeArea", 0, 0, 1, 1);
                safe.gameObject.AddComponent<ExpeditionSafeArea>();
                var panel = ExpeditionShelterSurface.Inset(safe, "SuppliesPanel", ExpeditionShelterSurface.Timber, .06f, .118f, .94f, .887f);
                ExpeditionShelterSurface.Illustration(panel, "QuartermasterChest", "shelter-supplies", .012f, .605f, .988f, .99f);
                var plate = ExpeditionShelterSurface.Inset(panel, "ChestNameplate", ExpeditionShelterSurface.Timber, .055f, .595f, .55f, .66f);
                ExpeditionUi.Text(plate, "Title", "ЗАПАСЫ", 49, .04f, .02f, .96f, .98f, TextAlignmentOptions.Center).fontStyle = FontStyles.Bold;
                ExpeditionUi.Button(panel, "ExpeditionOpenSuppliesClose", "×", .871f, .918f, .961f, .975f, () => _drawerRoot.SetActive(false), false, 42);
                for (var i = 0; i < SupplyCompartments.Length; i++)
                {
                    var supply = SupplyCompartments[i];
                    var last = i == SupplyCompartments.Length - 1;
                    var left = last ? .20f : i % 2 == 0 ? .055f : .513f;
                    var top = .569f - i / 2 * .166f;
                    var cell = ExpeditionSupplyFrame.Build(panel, "Supply_" + supply.Id, ExpeditionSupplyFrame.Silhouette.Compartment,
                        supply.Metal, left, top - .145f, last ? .80f : left + .432f, top).rectTransform;
                    var icon = ExpeditionUi.Fill(cell, "Icon", .135f, .13f, .435f, .88f, Color.white);
                    icon.sprite = ExpeditionResourceIcons.Get(supply.Id);
                    icon.enabled = icon.sprite != null;
                    icon.preserveAspect = true;
                    _drawerValues[i] = ExpeditionUi.Text(cell, "Value", "—", 38, .455f, .47f, .86f, .86f);
                    _drawerValues[i].enableAutoSizing = true;
                    _drawerValues[i].fontSizeMin = last ? 16 : 24;
                    _drawerValues[i].fontSizeMax = 38;
                    _drawerValues[i].fontStyle = FontStyles.Bold;
                    var label = ExpeditionUi.Text(cell, "ResourceName", supply.Title, 26, .455f, .15f, .86f, .47f);
                    label.color = Color.Lerp(supply.Metal, ExpeditionTheme.Ivory, .50f);
                    label.enableAutoSizing = true;
                    label.fontSizeMin = 20;
                    label.fontSizeMax = 26;
                }
                _drawer = ExpeditionUi.Text(panel, "Resources", "Загрузка запасов…", 26, .07f, .012f, .93f, .052f, TextAlignmentOptions.Center);
                _drawer.color = ExpeditionTheme.Muted;
                if (Application.isPlaying) panel.gameObject.AddComponent<ExpeditionPanelArrival>();
            }
            _drawerRoot.SetActive(true);
            _drawerRoot.transform.SetAsLastSibling();
            Refresh();
        }
        private void OpenEnergy()
        {
#if UNITY_EDITOR
            if (EditorResourceClickOverride != null) { EditorResourceClickOverride("energy"); return; }
#endif
            if (_menu != null) { _menu.OpenEnergyBuyDialog(); return; }
            _energyPurchase ??= new EnergyHeaderPurchaseController(_modalHost, ExpeditionResourceIcons.Get("energy"), ExpeditionResourceIcons.Get("matter"), ExpeditionResourceIcons.Get("gold"), null, _cts.Token);
            _energyPurchase.ShowPurchaseDialog();
        }
        private void OnDestroy()
        {
            PlayerResourcesService.CachedResourcesChanged -= Refresh;
            PlayerResourcesService.DisplayChanged -= Refresh;
            CharacterAppearanceService.UnlockRewardsGranted -= OnUnlockRewardsGranted;
            CharacterProfileService.MutationConfirmed -= OnCharacterMutation;
            NicknameService.UsernameChanged -= OnName;
            ServerConnectionGuard.Changed -= OnConnectionChanged;
            _profileCts?.Cancel();
            _profileCts?.Dispose();
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
