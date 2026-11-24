using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.Nakama;
using Project.UI;
using Project.Utils;
using Project.Character;
using Project.Achievements;
using Project.Friends;
using Project.Audio;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Project.Match3
{
    /// <summary>
    /// Main controller for the DuelMatch3 scene.
    ///
    /// SETUP (one-time):
    ///  1. Create scene "DuelMatch3" (empty).
    ///  2. Add empty GameObject → attach this component.
    ///  3. Run Tools → Match3 → Создать префабы UI (creates prefabs in Assets/_Project/Prefabs/Match3).
    ///  4. Assign prefabs on DuelMatch3Manager (optional — procedural fallback if null).
    ///  5. Run Tools → Match3 → Собрать UI в сцене DuelMatch3 — builds the same hierarchy in the
    ///     scene for edit-time layout; at play mode it is detected and wired (no duplicate Canvas).
    ///  6. Add scene to Build Settings.
    ///
    /// Nakama owns board state, timers, outcomes and rewards. This client
    /// sends actions and presents authoritative snapshots and acknowledgements.
    /// </summary>
    public sealed partial class DuelMatch3Manager : MonoBehaviour
    {
        // ─── Prefab Fields ────────────────────────────────────────────────────────
        [Header("Prefabs — assign after running Tools → Match3 → Создать префабы UI")]
        [Tooltip("Player panel (avatar, HP, mana) — MY side")]
        [SerializeField] private Match3PlayerPanel  myPanelPrefab;
        [Tooltip("Player panel — OPPONENT side")]
        [SerializeField] private Match3PlayerPanel  opPanelPrefab;
        [Tooltip("Ability buttons (Cross / Square)")]
        [SerializeField] private Match3AbilityPanel abilityPanelPrefab;
        [Tooltip("6×6 board with frame and GridLayout container")]
        [SerializeField] private Match3BoardView    boardViewPrefab;
        [Tooltip("Turn label + countdown timer")]
        [SerializeField] private Match3GameHUD      hudPrefab;
        [Tooltip("'Searching for opponent' overlay")]
        [SerializeField] private Match3SearchingPanel searchingPanelPrefab;
        [Tooltip("Game-over result overlay")]
        [SerializeField] private Match3GameOverPanel  gameOverPanelPrefab;
        [Tooltip("Реальные портреты противников для 12 этажей шахты.")]
        [SerializeField] private MonsterCatalog presentationMonsterCatalog;
        private Sprite _expeditionHeroPortrait;

        [Header("Audio (Match3 SFX)")]
        [SerializeField] private AudioSource sfxSource;
        [SerializeField] private AudioClip sfxLineClear;
        [SerializeField] private AudioClip sfxAbilitySquare;
        [SerializeField] private AudioClip sfxAbilityCross;
        [SerializeField] private AudioClip sfxAbilityPetard;
        [SerializeField] private AudioClip sfxAbilityFury;
        [SerializeField] private AudioClip sfxAbilityShield;
        [SerializeField] private AudioClip sfxCascadeFall;
        [SerializeField] private AudioClip sfxExtraTurn;
        [SerializeField] private AudioClip sfxTimerEnd;
        [SerializeField] private AudioClip sfxDamageHit;
        [SerializeField] private AudioClip sfxDamageCrit;
        [SerializeField] private AudioClip sfxVictory;
        [SerializeField] private AudioClip sfxDefeat;
        private string _audioBattleStartedMatchId;

        [Header("Ability Icon Sprites")]
        [SerializeField] private Sprite petardAbilitySprite;
        [SerializeField] private Sprite crossAbilitySprite;
        [SerializeField] private Sprite squareAbilitySprite;
        [SerializeField] private Sprite shieldAbilitySprite;
        [SerializeField] private Sprite furyAbilitySprite;
        [Tooltip("Полноразмерная подложка поверх иконки при КД (крест, квадрат, ярость).")]
        [SerializeField] private Sprite cdBlockSprite;

        [Header("Reward Icon Sprites")]
        [SerializeField] private Sprite rewardExpSprite;
        [SerializeField] private Sprite rewardOreSprite;
        [SerializeField] private Sprite rewardGoldSprite;
        [SerializeField] private Sprite rewardMatterSprite;
        [SerializeField] private Sprite rewardIngotsSprite;
        [SerializeField] private Sprite rewardKeySprite;
        [SerializeField] private Sprite rewardBlueprintSprite;
        [SerializeField] private Sprite rewardTesseractSprite;
        [Tooltip("Иконки слитков/свитков в панели награды. Пусто — в редакторе подставляется MainItemCatalog.asset.")]
        [SerializeField] private ItemCatalog itemCatalog;

        [Header("UI Prefabs")]
        [SerializeField] private DamagePopupView damagePopupPrefab;
        [SerializeField] private AffixCatalog affixCatalog;

        [Header("Cheat Overlay (optional)")]
        [Tooltip("Optional prefab for the overlay cells container (CheatRowsOverlayCells). If null, created at runtime.")]
        [SerializeField] private Transform cheatRowsOverlayCellsPrefab;

        // ─── OpCodes (match-3) ─────
        private static class M3Op
        {
            public const long BoardSync     = 10;
            public const long GameOver      = 11;
            public const long PlayerLeft    = 12;
            public const long ActionRequest = 13;
            public const long ActionReject  = 14;
            public const long LegacySelectionSync = 15; // Reserved for older clients and servers.
            public const long SnapshotRequest = 16;
            /// <summary>Сервер запускает turn_deadline после анимаций на клиенте (см. duel_match3 turn_deadline_paused).</summary>
            public const long TurnInputReady = 17;
            public const long PeerDisconnect = 18;
            public const long TestBoostStats = 19;
        }

        private const string RpcMatch3AchievementSync = "duel_match3_achievement_sync";
        private const string RpcMatch3PveCreate = "duel_match3_pve_create";
        private const string RpcMatch3RaceCreate = "duel_match3_race_create";
        private const string RpcMatch3RaceCancel = "duel_match3_race_cancel";
        private const string RpcMatch3RaceInfo = "duel_match3_race_info";
        private const string DefaultPveBotId = "mine_1";
        private const string RewardExpIconPath = "Assets/_Project/img/resources_hud/exp.png";
        private const string RewardOreIconPath = "Assets/_Project/img/resources_hud/ore.png";
        private const string RewardGoldIconPath = "Assets/_Project/img/resources_hud/gold.png";
        private const string RewardMatterIconPath = "Assets/_Project/img/resources_hud/matter.png";
        private const string RewardIngotsIconPath = "Assets/_Project/img/resources_hud/ingots.png";
        private const string RewardKeyIconPath = "Assets/_Project/img/resources_hud/key.png";
        private const string RewardBlueprintIconPath = "Assets/_Project/img/resources_hud/blueprint.png";
        private const string RewardTesseractIconPath = "Assets/_Project/Resources/Expedition/Items/tesseract.png";
        /// <summary>Resources.Load без расширения: Assets/_Project/Resources/UI/Match3GameHUD.prefab</summary>
        private const string Match3HudResourcesPath = "UI/Match3GameHUD";
        private const int DefaultRewardCellsPerLine = 2;
        private int FrozenAffixAbilityPenalty => _combatRules?.FROZEN_ABILITY_COST_BONUS ?? 10;
        private const int DefaultLossXpReward = 10;

        // ─── Game Constants ───────────────────────────────────────────────────────
        private const int   MaxHp           = 150;
        private const int   MaxMana         = 100;
        private const int   RaceMaxManaDefault  = 240;
        private const int   RaceGoalManaDefault = 200;
        private float TurnDuration => _combatRules?.TURN_SECONDS ?? 30;
        private int CrossAbilityCost => _combatRules?.CROSS_ABILITY_COST ?? 20;
        private int SquareAbilityCost => _combatRules?.SQUARE_ABILITY_COST ?? 20;
        private int PetardAbilityCost => _combatRules?.PETARD_ABILITY_COST ?? 30;
        private int ShieldAbilityCost => _combatRules?.SHIELD_ABILITY_COST ?? 40;
        private int FuryAbilityCost => _combatRules?.FURY_ABILITY_COST ?? 30;
        private const float AbilityCostFontSize = 40f;
        private int CrossCooldownTurns => _combatRules?.CROSS_ABILITY_COOLDOWN ?? 2;
        private int SquareCooldownTurns => _combatRules?.SQUARE_ABILITY_COOLDOWN ?? 2;
        private int PetardCooldownTurns => _combatRules?.PETARD_ABILITY_COOLDOWN ?? 1;
        private int ShieldCooldownTurns => _combatRules?.SHIELD_ABILITY_COOLDOWN ?? 1;
        private int FuryCooldownTurns => _combatRules?.FURY_ABILITY_COOLDOWN ?? 2;
        private int AbilityBaseDamage => _combatRules?.ABILITY_BASE_DAMAGE ?? 3;
        private int PetardDamage => _combatRules?.PETARD_DAMAGE ?? 15;
        private int SkullDamage => _combatRules?.SKULL_DAMAGE ?? 5;
        private int AnkhHeal => _combatRules?.ANKH_HEAL ?? 1;
        [Header("Balance Tweaks (can adjust before launch)")]
        [SerializeField, Range(0f, 1f)] private float furyCritChance = 0.25f; // 1.0 = 100%

        private int ShieldDurationTurns => _combatRules?.SHIELD_DURATION_TURNS ?? 3;
        private int ShieldMaxStacks => _combatRules?.SHIELD_MAX_STACKS ?? 3;
        private int ShieldArmorPerStack => _combatRules?.SHIELD_ARMOR_PER_STACK ?? 4;
        private int ShieldHealPerStack => _combatRules?.SHIELD_HEAL_PER_STACK ?? 3;
        private float FuryCritChance => _combatRules?.FURY_CRIT_CHANCE ?? furyCritChance;
        private M3CombatRules _combatRules;
#if UNITY_EDITOR
        internal static Func<CancellationToken, Task<string>> EditorRaceInfoOverride;
        internal static Func<float> EditorMatchmakerClockOverride;
#endif
        private static float MatchmakerNow
        {
            get
            {
#if UNITY_EDITOR
                if (EditorMatchmakerClockOverride != null) return EditorMatchmakerClockOverride();
#endif
                return Time.realtimeSinceStartup;
            }
        }
        private const string LocalPlayerId = "a-local-player";
        private const string BotPlayerId = "z-bot-player";

        // ─── Nakama ───────────────────────────────────────────────────────────────
        private IMatch    _match;
        private string    _myUserId;
        private string    _opUserId;
        private string    _opDisplayName;
        private string    _matchmakerTicket;
        private ISocket   _matchmakerSocket;
        private bool      _matchmakerTicketMissing;
        private bool      _isLeavingToMenu;
        private CancellationTokenSource _cts, _capacityLifetime;
        private string _capacitySearchId;
        private string _lastFailureNotification;
        private EnergyHeaderPurchaseController _energyPurchase;
        private TaskCompletionSource<IMatchmakerMatched> _mmTcs;
        private ISocket _hookedSocket;
        private bool _reconnectInFlight;
        private float _socketDownAccum;

        // ─── Game State ───────────────────────────────────────────────────────────
        private Match3BoardLogic _board;
        private PlayerStats      _myStats;
        private PlayerStats      _opStats;
        private bool  _isMyTurn;
        private float _turnTimer;
        /// <summary>Абсолютный дедлайн текущего хода (UTC ms). Приходит из BoardSync; иначе локальная оценка.</summary>
        private long _turnEndsAtUnixMs;
        /// <summary>PvE/арена: соперник — серверный бот (user_id с префиксом zz-bot-), нужен OP 17 от владельца, когда ход у бота.</summary>
        private bool _opponentIsServerBot;
        /// <summary>Смещение клиентских UTC ms относительно сервера (serverNow - clientNow), задаётся из BoardSync.</summary>
        private long _serverClockOffsetMs;
        private bool _hasServerClockSample;
        private bool _localTurnTimeoutDispatched;
        private bool  _gameEnded;
        private Coroutine _remoteSyncRoutine;
        private readonly Queue<(M3BoardSyncMsg Board, M3TestBoostMsg Boost)> _pendingBoardSyncs = new();
        private bool _canUseTestBoost;
        private readonly HashSet<M3BoardSyncMsg> _silentBoardSyncs = new();
        private readonly Match3PresentationSyncGate _presentationSyncGate = new();
        private Match3AbilityFx _abilityFx;
        private bool _awaitingPresentationSnapshot;
        private long _consumableBountyEndsAt,_consumableServerNow;
        private float _consumableBountyMultiplier = 1.5f;
        private Coroutine _snapshotRetryRoutine;
        private bool _hasInitialBoardSync;
        private bool _matchRevealPending;
        private string _revealedMatchId;
        private PublicPlayerAppearance.State _remoteAppearance;
        private string _lastRewardText;
        private int _lastRewardXp;
        private int _lastRewardGold;
        private int _lastRewardOre;
        private int _lastRewardMatter;
        private int _lastRewardIngots;
        private string _lastRewardIngotDef;
        private int _arenaCraftPendingCount;
#if UNITY_EDITOR
        // Enabled only by the isolated Editor fixture; never compiled into a player.
        private bool _offlinePresentationQa;
#endif
        private string _lastRewardKeyId = string.Empty;
        private int _lastRewardKeyAmount;
        private string _lastRewardBlueprint = string.Empty;
        private string _lastRewardRecipeItemId = string.Empty;
        private int _lastRewardTesseract;
        private bool _lastRewardPending;
        private long _lastRewardItemLootPendingCount;
        private M3ItemLoot[] _lastRewardPendingItems = Array.Empty<M3ItemLoot>();
        private M3ItemLoot[] _lastRewardDeliveredItems = Array.Empty<M3ItemLoot>();
        private bool _pendingGameOver;
        private bool _pendingGameOverWon;
        private bool _endedByTurnTimeouts;
        private bool _isArenaTournamentMatch;
        private string _arenaGameOverRound = string.Empty;
        private string _arenaGameOverBetTier = string.Empty;
        private string _arenaGameOverKind = string.Empty;
        /// <summary>actionType добивания (2/3/4) или 0, если не было.</summary>
        private int _pendingFinisherActionTypeForAchievement;
        /// <summary>Счётчик сегментов линий 5+ за один локальный ход (swap / крест / квадрат).</summary>
        private int _fivePlusLinesThisAction;
        private int _line5ThisAction;
        private int _line6ThisAction;
        private Match3LaunchMode _launchMode = Match3LaunchMode.Multiplayer;
        private bool _pvpProQueue;
        private bool _pvpRaceQueue;
        private bool _isFriendlyMatch;
        private bool _raceHudApplied;
        private int _raceMaxMana = RaceMaxManaDefault;
        private int _raceGoalMana = RaceGoalManaDefault;
        private int _raceManaBonusEvery = 5;
        private string _raceLastTurnUserId = string.Empty;
        private int _myRaceActions;
        private int _opRaceActions;
        private bool _pendingGameOverDraw;
        private bool _isSoloBotMode;
        private bool _useLocalBotSimulation;
        private System.Random _botRandom;
        private Coroutine _botTurnRoutine;
        private string _preferredSoloBotId;
        private int _preferredSoloFloor;
        private string _preferredSoloDifficulty;
        private bool _autoStartPreferredSolo;
        private string _activePveAffix = string.Empty;
        private bool _activePvpAuraAffix, _raceAffixRules, _raceBombTurnBonus;
        /// <summary>Локальная симуляция: суммарный «плоский» урон за один resolve (бомбы + урон способности), один DealDamage в конце — как на сервере.</summary>
        private int _localActionOutgoingFlat;
        /// <summary>Локально: капсулы за ход (крест/каскады) — одно лечение в конце resolve.</summary>
        private int _localPendingAnkhCount;

        // Input
        private int          _selX = -1, _selY = -1;
        private AbilityType? _pendingAbility;
        private Vector2Int   _abilityAimCell = new Vector2Int(-1, -1);
        private bool         _inputBlocked;
        private bool _connectionInputPaused, _matchCancelled;
        private bool CanSendGameplayInput => _useLocalBotSimulation || ServerConnectionGuard.CanPlay &&
            BattleOwnerIsCurrent && !_networkSnapshotPending && !_cancelPreparationIntent && !_isLeavingToMenu &&
            !_mineTurnBusy && !_mineDispatchPending;

        // ─── UI Component Instances ───────────────────────────────────────────────
        private Match3PlayerPanel   _myPanel;
        private Match3PlayerPanel   _opPanel;
        private Match3AbilityPanel  _abilityPanel;
        private Match3BoardView     _boardView;
        private Match3CheatRowsOverlayView _cheatRowsOverlayView;
        private Match3LongPressActivator _cheatRowsLongPressActivator;
        private int[] _latestCheatRows;
        private bool _hasCheatRowsAccess;
        private Match3GameHUD       _hud;
        private Match3SearchingPanel  _searchingPanel;
        private Match3GameOverPanel   _gameOverPanel;
        /// <summary>Корень Canvas матча — для оверлея подтверждения выхода.</summary>
        private Transform _matchCanvasRoot;
        private GameObject _quitConfirmRoot;
        private RectTransform _gameOverRewardRowsRoot;
        private RectTransform _gameOverRewardLineRoot;
        private int _gameOverRewardSlotsInLine;
        private GameObject _pveSelectorRoot;
        private TMP_Text _pveBotTitleText;
        private TMP_Text _pveBotStatsText;
        private Button _pvePrevButton;
        private Button _pveNextButton;
        private Button _pveStartButton;
        private TMP_Text _pveErrorToastText;
        private CanvasGroup _pveErrorToastCanvasGroup;
        private Coroutine _pveErrorToastRoutine;
        private List<PveBotInfo> _pveBots = new();
        private int _selectedPveBotIndex;
        private int _activePveBotFloor = 1;
        private int _myProgressionLevel = -1;
        private int _opProgressionLevel = -1;
        private PveProgressInfo _pveProgress;
        private string _pvePriceDifficulty;
        private const float CheatRowsHoldSeconds = 3f;

        // ─── Lifecycle ────────────────────────────────────────────────────────────

        private async void Start()
        {
            _cts     = new CancellationTokenSource();
            _capacityLifetime = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _board   = new Match3BoardLogic();
            _myStats = new PlayerStats();
            _opStats = new PlayerStats();
            _launchMode = Match3LaunchContext.ConsumeMode();
            _isSoloBotMode = _launchMode == Match3LaunchMode.SoloBot;
            _matchRevealPending = true;
            _pvpProQueue = !_isSoloBotMode && Match3LaunchContext.ConsumePvpPro();
            _pvpRaceQueue = !_isSoloBotMode && Match3LaunchContext.ConsumePvpRace();
            _capacitySearchId = (_pvpRaceQueue ? Match3LaunchContext.TakeRaceCapacityAttempt() : null) ?? BattleCapacity.NewAttempt();
            if (_pvpRaceQueue) _pvpProQueue = false;
            Match3LaunchContext.ConsumeSoloMine(out _preferredSoloBotId, out _preferredSoloFloor, out _preferredSoloDifficulty, out _autoStartPreferredSolo);
            _useLocalBotSimulation = false;
            _botRandom = new System.Random(Environment.TickCount);
            if (affixCatalog == null)
                affixCatalog = Resources.Load<AffixCatalog>("Match3/AffixCatalog");

            EnsureCamera();
            BuildUI();
            if (_pveStartButton != null) GameplayConnectionButton.Bind(_pveStartButton);
            RefreshSearchModeLabel();
            // Любой вход в DuelMatch3 (поиск/PvE/друзья) снимает висящие предложения Спуска.
            _isGlobalBossPractice = Match3LaunchContext.PeekGlobalBoss()?.Practice == true;
            if (!_isGlobalBossPractice)
            {
                FriendsRaceInviteHost.InvalidatePendingForMatchEntry();
                _ = LoadMyProgressionLevelAsync(_cts.Token);
            }
            EnsureAudioSource();
            TryAutoAssignSfxInEditor();
            string friendlyMatchId = null;
            var friendRacePending = !_isSoloBotMode && Match3LaunchContext.TryPeekFriendRaceJoin(
                out friendlyMatchId, out _, out _, out _);
            if (friendRacePending)
                _admissionMatchId = friendlyMatchId;
            _searchingPanel?.Show(_isSoloBotMode
                ? "Подготовка боя с ботом…"
                : (friendRacePending
                    ? (_pvpRaceQueue ? "Телепортируемся в шахту с другом…" : "Подготовка дуэли с другом…")
                    : (_pvpRaceQueue ? "Поиск соперника (Спуск)…" : (_pvpProQueue ? "Поиск соперника (Pro)…" : "Поиск соперника…"))));

            if (_isSoloBotMode)
            {
                try
                {
                    await PreparePveLobbyAsync(_cts.Token);
                }
                catch (OperationCanceledException) { /* destroyed */ }
                catch (Exception e)
                {
                    Debug.LogError("[Match3] Не удалось запустить PVE матч: " + e.Message);
                    MainThreadDispatcher.Enqueue(() =>
                        _searchingPanel?.Show("Ошибка PVE сервера.\nПроверьте подключение и попробуйте снова."));
                }
                return;
            }

            try
            {
                _pendingLaunchTask = LaunchMultiplayerAsync(_cts.Token);
                await _pendingLaunchTask;
            }
            catch (OperationCanceledException) { /* destroyed or cancelled */ }
            catch (Exception e)
            {
                if (_cancelPreparationIntent) return;
                Debug.LogException(e);
                MainThreadDispatcher.Enqueue(() =>
                {
                    if (this == null || _cancelPreparationIntent) return;
                    ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                    _searchingPanel?.Show("Ошибка подключения: " + e.Message);
                });
            }
        }

        private void RefreshSearchModeLabel() => _searchingPanel?.SetModeLabel(_isArenaTournamentMatch ? "Турнир" :
            _isSoloBotMode ? "Экспедиция" : _pvpRaceQueue ? "Спуск" : _pvpProQueue ? "Дуэль Pro" : "Дуэль");

        private async Task LaunchMultiplayerAsync(CancellationToken ct)
        {
            Match3LaunchContext.TryPeekArenaJoin(out var arenaMatchId, out _, out _, out _);
            if (string.IsNullOrEmpty(arenaMatchId) && Match3LaunchContext.TryPeekRecoveredMatch(out var savedArena) &&
                !string.IsNullOrEmpty(savedArena.arena_tournament_id))
                arenaMatchId = savedArena.match_id;
            if (!string.IsNullOrEmpty(arenaMatchId))
            {
                _isArenaTournamentMatch = true;
                _pvpProQueue = _pvpRaceQueue = false;
                RefreshSearchModeLabel();
                _admissionMatchId = arenaMatchId;
                _hud?.SetTournamentStage(Match3LaunchContext.PeekArenaRound(arenaMatchId));
                _myUserId = NakamaBootstrap.Instance?.Session?.UserId;
                BindCurrentBattleOwner();
                await JoinPendingArenaMatchAsync(ct);
                return;
            }
            await ServerConnectionGuard.RequireAsync(ct);
            _myUserId = NakamaBootstrap.Instance.Session.UserId;
            BindCurrentBattleOwner();
            ReplaceMatchSocketHooks(NakamaBootstrap.Instance.Socket);
            if (_cancelPreparationIntent || await TryRestoreExistingMatchAsync(ct, true) || _cancelPreparationIntent) return;
            if (_launchMode == Match3LaunchMode.Multiplayer &&
                Match3LaunchContext.TryPeekFriendRaceJoin(out var raceMatchId, out var raceOppHint, out var raceOppUserId, out _))
            {
                _pvpProQueue = false;
                _isArenaTournamentMatch = false;
                _mmTcs?.TrySetCanceled();
                await CleanupMatchmakerTicketAsync();
                if (_cancelPreparationIntent) return;
                _admissionMatchId = raceMatchId;
                if (!string.IsNullOrEmpty(raceOppUserId) && raceOppUserId != _myUserId)
                    _opUserId = raceOppUserId;
                if (!string.IsNullOrWhiteSpace(raceOppHint))
                    _opDisplayName = raceOppHint;
                _opponentIsServerBot = false;

                try
                {
                    await ServerConnectionGuard.RequireAsync(ct);
                    if (_cancelPreparationIntent) return;
                    _match = await NakamaBootstrap.Instance.Socket.JoinMatchAsync(raceMatchId);
                }
                catch (Exception joinEx)
                {
                    Match3LaunchContext.ClearFriendRaceJoinArm();
                    Debug.LogWarning("[Match3] FriendRace JoinMatchAsync: " + joinEx.Message);
                    MainThreadDispatcher.Enqueue(() =>
                    {
                        ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                        _searchingPanel?.Show("Не удалось войти в матч.\n" + joinEx.Message);
                    });
                    return;
                }

                Match3LaunchContext.ConsumeFriendRaceJoinArm();
                if (_match?.Presences != null)
                    foreach (var p in _match.Presences)
                        if (p.UserId != _myUserId)
                        {
                            _opUserId = p.UserId;
                            _opDisplayName = ReadPresenceUsername(p);
                            break;
                        }
                if (!string.IsNullOrWhiteSpace(raceOppHint))
                    _opDisplayName = raceOppHint;
                MainThreadDispatcher.Enqueue(OnMatchFound);
            }
            else
            {
                _isArenaTournamentMatch = false;
                await FindMatchAsync(ct);
                if (_match != null) MainThreadDispatcher.Enqueue(OnMatchFound);
            }
        }

        private void OnDestroy()
        {
            _capacityLifetime?.Cancel();
            _capacityLifetime?.Dispose();
            _abilityFx?.CancelTransient();
            if (_botTurnRoutine != null)
            {
                StopCoroutine(_botTurnRoutine);
                _botTurnRoutine = null;
            }
            _mmTcs?.TrySetCanceled();
            _ = CleanupMatchmakerTicketAsync();
            _cts?.Cancel();
            _cts?.Dispose();
            if (_hookedSocket != null)
            {
                UnhookSocket(_hookedSocket);
                _hookedSocket = null;
            }
        }

        private void Update()
        {
            if (_gameEnded || _pendingGameOver) return;
            if (!_useLocalBotSimulation)
            {
                var paused = !ServerConnectionGuard.CanPlay || !BattleOwnerIsCurrent;
                if (paused != _connectionInputPaused)
                {
                    var recovered = _connectionInputPaused && !paused;
                    _connectionInputPaused = paused;
                    _boardView?.SetDimmed(paused || !_hasInitialBoardSync);
                    RefreshAbilityUi(_isMyTurn && !_inputBlocked, _gameEnded);
                    if (recovered && ActiveMatchId != null) TryRecoverMatchNetworkFireAndForget();
                }
            }
            if (HasPendingArenaJoin && BattleOwnerIsCurrent && !_cancelPreparationIntent && !_isLeavingToMenu &&
                !_reconnectInFlight && Time.unscaledTime >= _nextMatchRecovery && ServerConnectionGuard.CanPlay)
                _pendingLaunchTask = JoinPendingArenaMatchAsync(_cts.Token);
            if (!_useLocalBotSimulation && ActiveMatchId != null && BattleOwnerIsCurrent)
            {
                var socket = NakamaBootstrap.Instance?.Socket;
                if ((socket == null || !socket.IsConnected || !ReferenceEquals(socket, _hookedSocket) || !ServerConnectionGuard.CanPlay ||
                     _networkSnapshotPending && Time.unscaledTime >= _nextMatchRecovery) && !_reconnectInFlight)
                {
                    _socketDownAccum += Time.unscaledDeltaTime;
                    if (_socketDownAccum >= 1.25f)
                    {
                        _socketDownAccum = 0f;
                        if (_cancelPreparationIntent) _ = CancelPreparationAsync();
                        else TryRecoverMatchNetworkFireAndForget();
                    }
                }
                else
                    _socketDownAccum = 0f;
            }
            CheckMineTurnWakeup();
            UpdateHudTimerAndPhase();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus || _gameEnded || _pendingGameOver || _useLocalBotSimulation || ActiveMatchId == null)
                return;
            TryRecoverMatchNetworkFireAndForget();
        }

        private void TryRecoverMatchNetworkFireAndForget()
        {
            if (_reconnectInFlight || _gameEnded || _pendingGameOver || _useLocalBotSimulation || ActiveMatchId == null)
                return;
            _ = RecoverMatchNetworkAsync();
        }

        private Task RecoverMatchNetworkAsync() => RecoverCurrentMatchAsync();

        private void ReplaceMatchSocketHooks(ISocket socket)
        {
            if (socket == null) return;
            if (ReferenceEquals(_hookedSocket, socket)) return;
            if (_hookedSocket != null)
            {
                try { UnhookSocket(_hookedSocket); }
                catch { /* ignore */ }
                _hookedSocket = null;
            }
            HookSocket(socket);
            _hookedSocket = socket;
        }

        private static long UtcNowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private long AlignedUtcNowMsForHud() => _hasServerClockSample ? UtcNowMs() + _serverClockOffsetMs : UtcNowMs();

        private float GetTurnDurationSeconds() => HasAffix("scree") ? Mathf.Max(1, Mathf.Floor(TurnDuration / 3f)) : TurnDuration;

        private float GetRemainingTurnSecondsForHud()
        {
            if (_turnEndsAtUnixMs > 0)
                return Mathf.Max(0f, (_turnEndsAtUnixMs - AlignedUtcNowMsForHud()) / 1000f);
            // turnEndsAtUnixMs == 0: сервер ждёт OP 17 или локальный бот — не считать как «время вышло».
            if (_isGlobalBoss && _hasInitialBoardSync) return _bossDecisionDuration;
            if (_hasInitialBoardSync)
                return 999f;
            return Mathf.Max(0f, _turnTimer);
        }

        /// <summary>Таймер с дедлайном из BoardSync; подпись «решение» vs «анимация». Истечение — только когда можно ходить и не ждём синк.</summary>
        private void UpdateHudTimerAndPhase()
        {
            if (!_hasInitialBoardSync)
            {
                _hud?.SetTimerPhase(false);
                return;
            }

            if (_turnEndsAtUnixMs <= 0)
            {
                var resolvingPending = _remoteSyncRoutine != null || (_isMyTurn && _inputBlocked);
                _hud?.SetTimerPhase(resolvingPending || _isGlobalBoss && _bossTurnPaused);
                if (_isGlobalBoss)
                {
                    _hud?.SetTimer(Mathf.CeilToInt(_bossDecisionDuration).ToString(), _bossDecisionDuration);
                    return;
                }
                // Пусто вместо «—»: иначе при каждой смене хода на кадр мелькает чёрточка до прихода дедлайна.
                _hud?.SetTimer(string.Empty, -1f);
                return;
            }

            var resolving = _remoteSyncRoutine != null || (_isMyTurn && _inputBlocked);
            _hud?.SetTimerPhase(resolving);

            var rem = GetRemainingTurnSecondsForHud();
            _hud?.SetTimer(Mathf.CeilToInt(rem).ToString(), rem);

            if (!_isMyTurn || _inputBlocked || _remoteSyncRoutine != null) return;
            if (!CanSendGameplayInput) return;
            if (rem > 0.05f) _localTurnTimeoutDispatched = false;
            if (rem <= 0f && !_localTurnTimeoutDispatched)
            {
                _localTurnTimeoutDispatched = true;
                OnTurnTimerExpired();
            }
        }

        private void ApplyTurnDeadlineFromBoardSync(M3BoardSyncMsg msg)
        {
            if (msg == null) return;
            if (msg.globalBoss)
            {
                _bossTurnPaused = msg.turnPaused;
                if (msg.turnDurationSeconds > 0) _bossDecisionDuration = Mathf.Max(1, msg.turnDurationSeconds);
            }
            _localTurnTimeoutDispatched = false;
            if (msg.turnEndsAtUnixMs > 0)
                _turnEndsAtUnixMs = msg.turnEndsAtUnixMs;
            else
                _turnEndsAtUnixMs = 0;
        }

        private void SampleServerClockOnReceive(M3BoardSyncMsg msg)
        {
            if (msg == null || msg.serverNowUnixMs <= 1_000_000_000_000L) return;
            // Sample before presentation can queue or animate the packet. Otherwise
            // a free ability's animation would be added back to the remaining turn.
            _serverClockOffsetMs = msg.serverNowUnixMs - UtcNowMs();
            _hasServerClockSample = true;
        }

        /// <summary>Сервер стартует дедлайн хода только после этого (анимации на клиенте уже отыграны).</summary>
        private async void SendTurnInputReadyToServerFireAndForget()
        {
            if (_gameEnded || _useLocalBotSimulation || ActiveMatchId == null || _matchRevealPending ||
                _cancelPreparationIntent || _isLeavingToMenu || !BattleOwnerIsCurrent || !ServerConnectionGuard.CanPlay) return;
            if (_mineTurnId != null)
            {
                _mineReadyPending = true;
                return;
            }
            var socket = NakamaBootstrap.Instance?.Socket;
            if (socket == null) return;
            try
            {
                await SendStateAsync(M3Op.TurnInputReady, Array.Empty<byte>());
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"TurnInputReady send failed: {ex.Message}");
                TryRecoverMatchNetworkFireAndForget();
            }
        }

        private void StampLocalBoardSyncTurnDeadline(M3BoardSyncMsg msg, bool keepTurn, M3ActionRequest req)
        {
            if (msg == null) return;
            if (keepTurn && req != null && req.actionType == 6 && _turnEndsAtUnixMs > 0)
            {
                msg.turnEndsAtUnixMs = _turnEndsAtUnixMs;
                return;
            }
            msg.turnEndsAtUnixMs = UtcNowMs() + (long)(GetTurnDurationSeconds() * 1000);
        }

        // ─── Matchmaking ──────────────────────────────────────────────────────────

        private async Task FindMatchAsync(CancellationToken ct)
        {
            while (!await FindMatchOrBotAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (_cancelPreparationIntent) return;
                _searchingPanel?.Show("Ищем игрока…");
            }
        }

        private async Task<bool> FindMatchOrBotAsync(CancellationToken ct)
        {
            await Match3RecoveryService.RequireConnectionAsync(ct);
            if (_cancelPreparationIntent) return true;
            ct.ThrowIfCancellationRequested();
            var raceInfo = _pvpRaceQueue ? await ReadRaceSearchInfoAsync(ct) : null;
            if (_cancelPreparationIntent) return true;
            ct.ThrowIfCancellationRequested();

            // Очереди: classic / pro / race («Спуск») — не смешиваются.
            var rules = _pvpRaceQueue ? "race" : (_pvpProQueue ? "pro" : "classic");
            var query = $"+properties.mode:match3 +properties.rules:{rules}";
            var socket = NakamaBootstrap.Instance.Socket;
            ReplaceMatchSocketHooks(socket);
            _waitingFreeAdmission = !_pvpRaceQueue;
            _mmTcs = new TaskCompletionSource<IMatchmakerMatched>(TaskCreationOptions.RunContinuationsAsynchronously);
            IMatchmakerMatched matched;
            try
            {
                var ticket = await BattleCapacity.RunAsync(NakamaBootstrap.Instance.Session, rules, _capacitySearchId, async token =>
                {
                    token.ThrowIfCancellationRequested();
                    _waitingFreeAdmission = false;
                    _matchmakerSocket = socket;
                    try
                    {
                        return await socket.AddMatchmakerAsync(query: query, minCount: 2, maxCount: 2,
                            stringProperties: new Dictionary<string, string>
                            {
                                { "mode", "match3" }, { "rules", rules }, { "capacity_request_id", _capacitySearchId },
                            });
                    }
                    catch (Exception e) when (BattleCapacityQueue.IsQueueRejection(e))
                    {
                        _matchmakerSocket = null;
                        _waitingFreeAdmission = !_pvpRaceQueue;
                        throw;
                    }
                }, null, _capacityLifetime.Token, () => _ = CancelPreparationAsync());
                _matchmakerTicket = ticket?.Ticket;
                if (string.IsNullOrEmpty(_matchmakerTicket)) throw new InvalidOperationException("matchmaker_ticket_unavailable");
                if (_mmTcs.Task.Status == TaskStatus.RanToCompletion && _mmTcs.Task.Result.Ticket != _matchmakerTicket)
                    _mmTcs = new TaskCompletionSource<IMatchmakerMatched>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (_cancelPreparationIntent) return true;
                ct.ThrowIfCancellationRequested();
                ExpeditionAudio.Play(ExpeditionCue.QueueEnter);

                var pending = _mmTcs.Task;
                var nextBotCheck = MatchmakerNow + (raceInfo?.BotWaitSeconds ?? 20);
                while (!pending.IsCompleted)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_cancelPreparationIntent) return true;
                    if (!CanSendGameplayInput) throw new InvalidOperationException(ServerConnectionGuard.UnavailableMessage);
                    if (_pvpRaceQueue && MatchmakerNow >= nextBotCheck)
                    {
                        // Recheck before removing the ticket. An administrator can
                        // disable fallback while this player is searching.
                        raceInfo = await ReadRaceSearchInfoAsync(ct);
                        if (_cancelPreparationIntent) return true;
                        ct.ThrowIfCancellationRequested();
                        if (pending.IsCompleted) break;
                        if (raceInfo.BotAvailable) break;
                        nextBotCheck = MatchmakerNow + raceInfo.BotWaitSeconds;
                    }
                    await Task.WhenAny(pending, Task.Delay(200, ct));
                }
                if (_cancelPreparationIntent) return true;
                if (!pending.IsCompleted)
                {
                    var removed = await RemoveMatchmakerTicketAsync();
                    // A missing ticket can mean that a player match is still being assigned.
                    if (!removed && !pending.IsCompleted && !_cancelPreparationIntent)
                        await Task.WhenAny(pending, Task.Delay(1500, ct));
                    if (_cancelPreparationIntent) return true;
                    if (!pending.IsCompleted)
                    {
                        if (!removed && await TryRestoreExistingMatchAsync(ct, true)) return true;
                        if (_cancelPreparationIntent) return true;
                        ClearMatchmakerTicket();
                        _searchingPanel?.Show("Соперник не найден.\nПодключаем бота…");
                        return await CreateRaceVsBotAndJoinAsync(ct);
                    }
                }
                matched = await pending;
            }
            catch (AssignmentFailure failure)
            {
                // The matchmaker consumed the ticket before notifying both players.
                ClearMatchmakerTicket();
                if (_cancelPreparationIntent) return true;
                if (failure.Message == "capacity_queued") return false;
                throw;
            }
            catch
            {
                if (_cancelPreparationIntent) return true;
                await CleanupMatchmakerTicketAsync();
                throw;
            }

            _admissionMatchId = matched.MatchId;
            ClearMatchmakerTicket(); // Consumed by the authoritative matchmaker assignment.
            ct.ThrowIfCancellationRequested();
            if (_cancelPreparationIntent) return true;
            await Match3RecoveryService.RequireConnectionAsync(ct);
            if (_cancelPreparationIntent || !BattleOwnerIsCurrent) return true;
            _match = await NakamaBootstrap.Instance.Socket.JoinMatchAsync(matched);

            if (matched?.Users != null)
                foreach (var u in matched.Users)
                    if (u.Presence.UserId != _myUserId)
                    {
                        _opUserId = u.Presence.UserId;
                        _opDisplayName = ReadPresenceUsername(u.Presence);
                    }

            _opponentIsServerBot = !string.IsNullOrEmpty(_opUserId) &&
                                  _opUserId.StartsWith("zz-bot-", StringComparison.Ordinal);
            return true;
        }

        private async Task<RaceSearchInfo> ReadRaceSearchInfoAsync(CancellationToken ct)
        {
            var owner = Match3AccountOperation.Capture();
            string json;
#if UNITY_EDITOR
            if (EditorRaceInfoOverride != null) json = await EditorRaceInfoOverride(ct);
            else
#endif
            {
                var payload = JsonUtility.ToJson(new SessionEpochRpcPayload { session_epoch = NakamaBootstrap.GetLocalSessionEpoch() });
                var response = await owner.Bootstrap.Client.RpcAsync(owner.Session, RpcMatch3RaceInfo, payload, canceller: ct);
                json = response?.Payload ?? "{}";
            }
            ct.ThrowIfCancellationRequested();
            if (!BattleOwnerIsCurrent || !owner.IsSameAuthentication)
                throw new OperationCanceledException("Authentication changed.", ct);
            var info = JsonUtility.FromJson<RaceSearchInfo>(json);
            if (info == null || !info.ok) throw new InvalidOperationException(info?.err ?? "race_info_unavailable");
            return info;
        }

        private async Task<bool> CreateRaceVsBotAndJoinAsync(CancellationToken ct)
        {
            if (string.IsNullOrEmpty(_admissionRequestId)) _admissionRequestId = Guid.NewGuid().ToString("N");
            var payload = JsonUtility.ToJson(new RaceCreateRpcRequest
            {
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                request_id = _admissionRequestId,
                keep_entry_for_human = true,
            });
            var rpc = await BattleCapacity.RpcAsync(NakamaBootstrap.Instance.Session, "race", _capacitySearchId,
                RpcMatch3RaceCreate, payload, _capacityLifetime.Token, () => _ = CancelPreparationAsync());
            var model = JsonUtility.FromJson<RaceCreateRpcResponse>(rpc?.Payload ?? "");
            if (!BattleOwnerIsCurrent) throw new OperationCanceledException("Authentication changed.", ct);
            if (model == null || !model.ok || string.IsNullOrEmpty(model.match_id))
            {
                if (model != null && model.bots_disabled && !model.entry_refunded) return false;
                var detail = model != null && !string.IsNullOrEmpty(model.err) ? model.err : "unknown";
                throw new Exception("race_create_failed: " + detail);
            }

            if (model.race_goal_mana > 0)
                _raceGoalMana = model.race_goal_mana;
            _admissionMatchId = model.match_id;
            if (_cancelPreparationIntent) return true;

            _opUserId = string.IsNullOrEmpty(model.bot_user_id) ? "zz-bot-race_bot" : model.bot_user_id;
            _opDisplayName = string.IsNullOrEmpty(model.bot_name) ? "Странник" : model.bot_name;
            _opponentIsServerBot = true;
            var socket = NakamaBootstrap.Instance.Socket;
            var joined = await socket.JoinMatchAsync(model.match_id);
            if (!BattleOwnerIsCurrent || !ReferenceEquals(socket, NakamaBootstrap.Instance.Socket)) throw new OperationCanceledException("Transport changed.", ct);
            _match = joined;
            return true;
        }

        private void OnMatchFound()
        {
            if (_cancelPreparationIntent || !BattleOwnerIsCurrent) return;
            EnsureRaceHudApplied();
            _myPanel?.SetPlayerName(ResolveMyDisplayName());
            _opPanel?.SetPlayerName(!string.IsNullOrWhiteSpace(_opDisplayName) ? _opDisplayName : "Соперник");
            _lastRewardText = null;
            ClearLastPveRewards();
            BeginConfirmedMatchPresentation();
        }

        private void BeginConfirmedMatchPresentation()
        {
            if (ActiveMatchId == null || _revealedMatchId == ActiveMatchId || _gameEnded || _cancelPreparationIntent || !BattleOwnerIsCurrent) return;
            _revealedMatchId = ActiveMatchId;
            _matchRevealPending = true;
            StartGameWaitingServer();
            _searchingPanel?.SetCancelState("Отмена", true);
            _matchRevealRoutine = StartCoroutine(PresentConfirmedMatch());
        }

        private IEnumerator PresentConfirmedMatch()
        {
            if (_isArenaTournamentMatch)
            {
                _searchingPanel?.ShowConnecting("Ждём подтверждения соперника и поля боя от сервера…");
                while (!_hasInitialBoardSync && !_pendingGameOver && !_gameEnded && !_cancelPreparationIntent && BattleOwnerIsCurrent)
                    yield return null;
            }
            // Keep OP 17 (turn-ready) behind this reveal by queuing BoardSyncs.
            // The authoritative initial turn remains paused during the two seconds.
            if (!_pendingGameOver && !_isSoloBotMode && !_opponentIsServerBot && !string.IsNullOrEmpty(_opUserId))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(1500);
                var appearance = PublicPlayerAppearance.GetAsync(_opUserId, timeout.Token);
                while (!appearance.IsCompleted && !_gameEnded && !_cancelPreparationIntent && BattleOwnerIsCurrent) yield return null;
                if (appearance.Status == TaskStatus.RanToCompletion) _remoteAppearance = appearance.Result;
            }
            ApplyExpeditionPortraits();
            for (var left = 2; left > 0 && !_pendingGameOver && !_gameEnded && !_cancelPreparationIntent && !_isLeavingToMenu && BattleOwnerIsCurrent; left--)
            {
                if (_isArenaTournamentMatch && !ServerConnectionGuard.CanPlay)
                {
                    _searchingPanel?.ShowConnecting("Восстанавливаем связь с турнирным боем…");
                    _matchRevealRoutine = null;
                    yield break;
                }
                _searchingPanel?.ShowReady(_opPanel?.avatarImage != null ? _opPanel.avatarImage.sprite : null,
                    !string.IsNullOrWhiteSpace(_opDisplayName) ? _opDisplayName : "Соперник", !_isSoloBotMode,
                    $"До боя · {left}", _isSoloBotMode && !_isArenaTournamentMatch, ResolveMyDisplayName());
                if (_isArenaTournamentMatch) ExpeditionAudio.Play(ExpeditionCue.TournamentCountdown);
                yield return new WaitForSecondsRealtime(1);
            }
            _matchRevealRoutine = null;
            if (_gameEnded || _cancelPreparationIntent || _isLeavingToMenu || !BattleOwnerIsCurrent) yield break;
            _matchRevealPending = false;
            if (!_networkSnapshotPending) _searchingPanel?.Hide();
            TryStartNextBoardSync();
            TryShowDeferredGameOver();
        }

        private async Task PreparePveLobbyAsync(CancellationToken ct)
        {
            var boot = NakamaBootstrap.Instance;
            if (boot == null)
                throw new Exception("NakamaBootstrap отсутствует. Запустите игру с MainMenu (не с MineScene3D напрямую).");

            if (Match3LaunchContext.PeekGlobalBoss()?.Practice == true)
            {
                if (!boot.IsReady || !ServerConnectionGuard.CanPlay) throw new InvalidOperationException(ServerConnectionGuard.UnavailableMessage);
            }
            else await ServerConnectionGuard.RequireAsync(ct);
            if (boot.Session == null || boot.Client == null)
                throw new Exception("Нет сессии Nakama. Сначала войдите через MainMenu.");

            _myUserId = boot.Session.UserId;
            BindCurrentBattleOwner();
            ReplaceMatchSocketHooks(boot.Socket);
            if (await TryRestoreExistingMatchAsync(ct, true)) return;
            var bossJoin = Match3LaunchContext.PeekGlobalBoss();
            if (bossJoin != null)
            {
                await JoinGlobalBossAsync(bossJoin, ct);
                return;
            }
            await LoadPveCatalogAsync(ct);
            ApplyPreferredPveSelection();
            MainThreadDispatcher.Enqueue(() =>
            {
                _searchingPanel?.Hide();
                ShowPveSelector(true);
                RefreshPveSelectorTexts();
                if (_autoStartPreferredSolo)
                    StartSelectedPveBot();
            });
        }

        private void ApplyPreferredPveSelection()
        {
            if (_pveBots == null || _pveBots.Count == 0) return;

            if (!string.IsNullOrWhiteSpace(_preferredSoloDifficulty))
            {
                if (_pveProgress == null) _pveProgress = new PveProgressInfo();
                if (_pveProgress.mine == null) _pveProgress.mine = new MineProgressInfo();
                _pveProgress.mine.current_difficulty = _preferredSoloDifficulty;
            }

            var idx = -1;
            if (!string.IsNullOrWhiteSpace(_preferredSoloBotId))
                idx = _pveBots.FindIndex(x => x != null && x.id == _preferredSoloBotId);
            if (idx < 0 && _preferredSoloFloor > 0)
                idx = _pveBots.FindIndex(x => x != null && x.floor == _preferredSoloFloor);
            if (idx >= 0)
                _selectedPveBotIndex = idx;
        }

        private async Task StartSoloBotServerAsync(CancellationToken ct, string botId)
        {
            if (await TryRestoreExistingMatchAsync(ct)) return;
            if (_cancelPreparationIntent) return;
            var requestId = BattleCapacity.NewAttempt();
            _waitingFreeAdmission = true;
            var safeBotId = string.IsNullOrWhiteSpace(botId) ? DefaultPveBotId : botId;
            var bot = _pveBots != null ? _pveBots.Find(x => x != null && x.id == safeBotId) : null;
            _activePveBotFloor = bot != null ? Mathf.Max(1, bot.floor) : 1;
            var difficulty = _pveProgress?.mine?.current_difficulty;
            if (string.IsNullOrWhiteSpace(difficulty)) difficulty = "easy";
            var payload = JsonUtility.ToJson(new PveCreateRpcRequest
            {
                bot_id = safeBotId,
                floor = bot != null ? Mathf.Max(1, bot.floor) : 1,
                difficulty = difficulty,
                relic_catalog_version = 2,
                turn_protocol = 1,
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                request_id = requestId,
            });
            var boot = NakamaBootstrap.Instance;
            var session = boot.Session;
            var owner = LocalAccountCacheScope.Current;
            var epoch = NakamaBootstrap.GetLocalSessionEpoch();
            var generation = boot.AuthenticationGeneration;
            bool SameOwner() => ReferenceEquals(session, boot.Session) && boot.AuthenticationGeneration == generation &&
                epoch == NakamaBootstrap.GetLocalSessionEpoch() && LocalAccountCacheScope.IsCurrent(owner);
            PlayerResourcesService.Preview preview = null;
            long sequence = 0;
            bool sent = false, reconciled = false;
            PveCreateRpcResponse model;
            try
            {
                var rpc = await BattleCapacity.RpcAsync(session, "mine_turn", requestId, RpcMatch3PveCreate, payload, _capacityLifetime.Token,
                    () => _ = CancelPreparationAsync(), submitted =>
                    {
                        sent = submitted; _waitingFreeAdmission = !submitted; _admissionRequestId = submitted ? requestId : null;
                        preview?.Dispose(); preview = null;
                        if (!submitted) return;
                        sequence = PlayerResourcesService.NextRequestSequence();
                        if (difficulty == _pvePriceDifficulty) preview = PlayerResourcesService.PreviewMineAdmission(bot?.cost_attack);
                    });
                if (!SameOwner() || !BattleOwnerIsCurrent) throw new OperationCanceledException("Authentication changed.", ct);
                model = JsonUtility.FromJson<PveCreateRpcResponse>(rpc?.Payload ?? "");
                if (model?.ok == true)
                {
                    reconciled = PlayerResourcesService.ApplyMineAdmission(owner, sequence, model.admission_wallet, model.energy_max);
                    if (!string.IsNullOrEmpty(model.request_id)) _admissionRequestId = model.request_id;
                }
            }
            finally
            {
                preview?.Dispose();
                if (sent && !reconciled && SameOwner()) _ = PlayerResourcesService.RefreshAfterUncertainReplyAsync();
            }
            if (model == null || !model.ok || string.IsNullOrEmpty(model.match_id))
            {
                var detail = model != null && !string.IsNullOrEmpty(model.err) ? model.err : "unknown";
                if ((detail == "active_match_exists" || detail == "active_match" || detail == "match_in_progress") &&
                    await TryRestoreExistingMatchAsync(ct)) return;
                throw new PveCreateFailedException(detail, model);
            }

            _activePveAffix = string.IsNullOrWhiteSpace(model.affix) ? string.Empty : model.affix;
            _admissionMatchId = model.match_id;
            if (_cancelPreparationIntent) return;
            UpdateAffixHud();

            _opUserId = string.IsNullOrEmpty(model.bot_user_id) ? ("zz-bot-" + DefaultPveBotId) : model.bot_user_id;
            await JoinBattleTransportAsync(model.match_id, ct);
            var botName = string.IsNullOrEmpty(model.bot_name) ? "Бот" : model.bot_name;
            MainThreadDispatcher.Enqueue(() => OnBotMatchFound(botName));
        }

        private async Task LoadPveCatalogAsync(CancellationToken ct)
        {
            var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                NakamaBootstrap.Instance.Session, "duel_match3_pve_catalog_get", "{}");
            var payload = rpc?.Payload ?? string.Empty;
            var model = JsonUtility.FromJson<PveCatalogRpcResponse>(payload);
            if (model == null || !model.ok || model.bots == null || model.bots.Length == 0)
                throw new Exception("pve_catalog_empty");

            _pveBots = new List<PveBotInfo>(model.bots);
            _pveProgress = model.progression ?? new PveProgressInfo();
            _pvePriceDifficulty = _pveProgress.mine?.current_difficulty;
            _myProgressionLevel = Mathf.Max(1, _pveProgress.level);
            _selectedPveBotIndex = Mathf.Clamp(_selectedPveBotIndex, 0, _pveBots.Count - 1);
            ct.ThrowIfCancellationRequested();
        }

        private void OnBotMatchFound(string botName)
        {
            if (_cancelPreparationIntent || !BattleOwnerIsCurrent) return;
            ShowPveSelector(false);
            if (!_isGlobalBoss)
                botName = MonsterNames.Resolve(botName, presentationMonsterCatalog != null ? presentationMonsterCatalog.GetByFloor(_activePveBotFloor) : null, _activePveBotFloor);
            _opDisplayName = botName;
            _myPanel?.SetPlayerName(ResolveMyDisplayName());
            _opPanel?.SetPlayerName(botName);
            _lastRewardText = null;
            ClearLastPveRewards();
            BeginConfirmedMatchPresentation();
        }

        private void PlayBattleStartSound()
        {
            if (string.IsNullOrEmpty(ActiveMatchId) || ActiveMatchId == _audioBattleStartedMatchId) return;
            _audioBattleStartedMatchId = ActiveMatchId;
            ExpeditionAudio.Play(ExpeditionCue.BattleStart);
        }

        private void PlayCascadeLandingSound() => PlaySfx(sfxCascadeFall);

        private void ShowPveSelector(bool visible)
        {
            if (_pveSelectorRoot != null)
                _pveSelectorRoot.SetActive(visible);
        }

        private void RefreshPveSelectorTexts()
        {
            if (_pveBots == null || _pveBots.Count == 0) return;
            _selectedPveBotIndex = Mathf.Clamp(_selectedPveBotIndex, 0, _pveBots.Count - 1);
            var bot = _pveBots[_selectedPveBotIndex];
            if (bot == null) return;
            if (_pveBotTitleText != null)
                _pveBotTitleText.text = MonsterNames.Resolve(bot.name, presentationMonsterCatalog != null ? presentationMonsterCatalog.GetByFloor(bot.floor) : null, bot.floor);
            if (_pveBotStatsText != null)
            {
                var difficulty = _pveProgress?.mine?.current_difficulty ?? "easy";
                var difficultyRu = difficulty == "hard" ? "Тяжёлая" : difficulty == "medium" ? "Средняя" : "Лёгкая";
                _pveBotStatsText.text =
                    $"Этаж {Mathf.Max(1, bot.floor)} / {difficultyRu}{(bot.is_boss ? " / Хранитель" : "")}\n" +
                    $"Здоровье: {150 + Mathf.Max(0, bot.hp_bonus)}\n" +
                    $"Начальная мана: {bot.start_mana}\n" +
                    $"Награда: {bot.reward_xp} опыта\n" +
                    $"{bot.reward_gold} золота / {bot.reward_ore} руды";
            }
            var definition = presentationMonsterCatalog != null ? presentationMonsterCatalog.GetByFloor(Mathf.Max(1, bot.floor)) : null;
            ExpeditionBattleLayout.SetPveOpponentPreview(_pveSelectorRoot != null ? _pveSelectorRoot.transform : null,
                definition != null ? definition.Icon : null);
        }

        private void SelectPrevPveBot()
        {
            if (_pveBots == null || _pveBots.Count == 0) return;
            _selectedPveBotIndex--;
            if (_selectedPveBotIndex < 0) _selectedPveBotIndex = _pveBots.Count - 1;
            RefreshPveSelectorTexts();
        }

        private void SelectNextPveBot()
        {
            if (_pveBots == null || _pveBots.Count == 0) return;
            _selectedPveBotIndex = (_selectedPveBotIndex + 1) % _pveBots.Count;
            RefreshPveSelectorTexts();
        }

        private async void StartSelectedPveBot()
        {
            if (_pendingLaunchTask != null && !_pendingLaunchTask.IsCompleted) return;
            _pendingLaunchTask = StartSelectedPveBotAsync();
            await _pendingLaunchTask;
        }

        private async Task StartSelectedPveBotAsync()
        {
            if (!ServerConnectionGuard.CanPlay) { ServerConnectionGuard.ShowUnavailable(); return; }
            if (_pveBots == null || _pveBots.Count == 0) return;
            if (_pveStartButton != null) _pveStartButton.interactable = false;
            _searchingPanel?.Show("Создание боя с боссом...");
            try
            {
                await ServerConnectionGuard.RequireAsync(_cts != null ? _cts.Token : CancellationToken.None);
                var bot = _pveBots[Mathf.Clamp(_selectedPveBotIndex, 0, _pveBots.Count - 1)];
                await StartSoloBotServerAsync(_cts != null ? _cts.Token : CancellationToken.None, bot.id);
            }
            catch (PveCreateFailedException e)
            {
                if (_cancelPreparationIntent || !BattleOwnerIsCurrent) return;
                ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                _searchingPanel?.Hide();
                ShowPveSelector(true);
                ShowPveCreateErrorToast(e);
                if (_pveStartButton != null) _pveStartButton.interactable = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (_cancelPreparationIntent || !BattleOwnerIsCurrent) return;
                Debug.LogException(e);
                _searchingPanel?.Hide();
                ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                ShowPveSelector(true);
                ShowPveErrorToast("Не удалось создать PVE бой.\nПопробуйте ещё раз.");
                if (_pveStartButton != null) _pveStartButton.interactable = true;
            }
        }

        // ─── Game Flow ────────────────────────────────────────────────────────────

        private void StartGameWaitingServer()
        {
            SuspendBattlePresentation();
            _snapshotTransportReady = true;
            _nextMatchRecovery = Time.unscaledTime + 8;
            _hud?.ResetRoundNumber();
            _hasInitialBoardSync = false;
            _canUseTestBoost = false;
            HideCheatRowsOverlay();
            _pendingBoardSyncs.Clear();
            _silentBoardSyncs.Clear();
            _presentationSyncGate.Reset();
            _awaitingPresentationSnapshot = true;
            _abilityFx?.CancelTransient();
            _pendingGameOver = false;
            _pendingGameOverWon = false;
            _pendingGameOverDraw = false;
            _endedByTurnTimeouts = false;
            _boardView?.RefreshAll(_board);
            RefreshStatsUI();
            RefreshAbilityUi(false, _gameEnded);
            _hud?.SetTurn("Ожидание синхронизации…");
            _hud?.SetTimer("—", -1f);
            _turnEndsAtUnixMs = 0;
            _serverClockOffsetMs = 0;
            _hasServerClockSample = false;
            _turnTimer = 0f;
            _localTurnTimeoutDispatched = false;
            _hud?.SetTimerPhase(false);
            _boardView?.SetDimmed(true);
            _inputBlocked = true;
            UpdateAffixHud();
            if (_snapshotRetryRoutine != null) StopCoroutine(_snapshotRetryRoutine);
#if UNITY_EDITOR
            if (_offlinePresentationQa) return;
#endif
            _snapshotRetryRoutine = StartCoroutine(RequestSnapshotUntilSynced());
        }

        private void BeginMyTurn()
        {
            var turnDuration = GetTurnDurationSeconds();
            if (_botTurnRoutine != null)
            {
                StopCoroutine(_botTurnRoutine);
                _botTurnRoutine = null;
            }
            _isMyTurn    = true;
            _turnTimer   = turnDuration;
            if (_turnEndsAtUnixMs <= 0 && _useLocalBotSimulation)
                _turnEndsAtUnixMs = UtcNowMs() + (long)(turnDuration * 1000);
            _inputBlocked = false;
            _pendingAbility = null;
            ClearAbilityAim();
            _selX = _selY = -1;
            _boardView?.ClearSelections();
            _abilityPanel?.ShowHint(false);
            _abilityPanel?.SetSelectedAbility(null);

            _hud?.SetTurn("Ваш ход!");
            UpdateAffixHud();
            _boardView?.SetDimmed(false);

            RefreshAbilityUi(true, false);
        }

        private void BeginOpponentTurn()
        {
            var turnDuration = GetTurnDurationSeconds();
            _isMyTurn    = false;
            _turnTimer   = turnDuration;
            if (_turnEndsAtUnixMs <= 0 && _useLocalBotSimulation)
                _turnEndsAtUnixMs = UtcNowMs() + (long)(turnDuration * 1000);
            _inputBlocked = true;
            _pendingAbility = null;
            _selX = _selY = -1;
            _boardView?.ClearSelections();
            _abilityPanel?.ShowHint(false);
            _abilityPanel?.SetSelectedAbility(null);

            _hud?.SetTurn("Ход соперника…");
            UpdateAffixHud();
            _boardView?.SetDimmed(true);
            RefreshAbilityUi(false, _gameEnded);

            if (_useLocalBotSimulation && !_gameEnded)
            {
                if (_botTurnRoutine != null) StopCoroutine(_botTurnRoutine);
                _botTurnRoutine = StartCoroutine(BotTurnRoutine());
            }
        }

        private void OnTurnTimerExpired()
        {
            if (_gameEnded) return;
            PlaySfx(sfxTimerEnd);
            _inputBlocked = true; // ждём серверный тик/обновление
            ClearAbilityAim();
        }

        // ─── Input ────────────────────────────────────────────────────────────────

        private void OnCellAimChanged(int x, int y, bool aiming)
        {
            var cell = new Vector2Int(x, y);
            if (!aiming)
            {
                if (_abilityAimCell == cell) ClearAbilityAim();
                return;
            }
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput ||
                !_pendingAbility.HasValue || _abilityAimCell == cell)
                return;

            _abilityAimCell = cell;
            _boardView?.SetAbilityPreview(_pendingAbility, x, y);
            if (_cheatRowsOverlayView != null && _cheatRowsOverlayView.IsVisible)
                _cheatRowsOverlayView.SetAbilityPreview(_pendingAbility, x, y);
        }

        private void ClearAbilityAim()
        {
            if (_abilityAimCell.x < 0) return;
            _abilityAimCell = new Vector2Int(-1, -1);
            _boardView?.SetAbilityPreview(null);
            _cheatRowsOverlayView?.SetAbilityPreview(null);
        }

        private void OnCellClicked(int x, int y)
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;

            if (_pendingAbility.HasValue)
            {
                ExecuteAbility(_pendingAbility.Value, x, y);
                return;
            }

            if (_selX < 0)
            {
                _selX = x; _selY = y;
                _boardView?.SetCellSelected(x, y, true);
            }
            else if (_selX == x && _selY == y)
            {
                _boardView?.SetCellSelected(x, y, false);
                _selX = _selY = -1;
            }
            else
            {
                int px = _selX, py = _selY;
                _boardView?.SetCellSelected(px, py, false);
                _selX = _selY = -1;
                TrySwapCells(px, py, x, y);
            }
        }

        private void OnCellSwiped(int fromX, int fromY, int toX, int toY)
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            if (_pendingAbility.HasValue) return;
            if (Mathf.Abs(fromX - toX) + Mathf.Abs(fromY - toY) != 1) return;

            if (_selX >= 0 && _selY >= 0)
            {
                _boardView?.SetCellSelected(_selX, _selY, false);
                _selX = _selY = -1;
            }

            TrySwapCells(fromX, fromY, toX, toY);
        }

        private void TrySwapCells(int x1, int y1, int x2, int y2)
        {
            if (Math.Abs(x1 - x2) + Math.Abs(y1 - y2) != 1)
            {
                // Not adjacent → select new cell.
                _selX = x2; _selY = y2;
                _boardView?.SetCellSelected(x2, y2, true);
                return;
            }

            _inputBlocked = true;
            var req = new M3ActionRequest
            {
                actionType = 1,
                fromX = x1, fromY = y1,
                toX = x2, toY = y2,
                cx = -1, cy = -1,
            };
            SendActionRequest(req);
        }

        private void ExecuteAbility(AbilityType ability, int cx, int cy)
        {
            _pendingAbility = null;
            ClearAbilityAim();
            _abilityPanel?.SetSelectedAbility(null);
            _abilityPanel?.ShowHint(false);

            if (!CanSendGameplayInput || !IsAbilityAvailable(ability))
            {
                RefreshAbilityUi(_isMyTurn, false);
                return;
            }

            _inputBlocked = true;
            bool usesCell = ability == AbilityType.Cross || ability == AbilityType.Square;
            if (usesCell) ExpeditionAudio.Play(ExpeditionCue.UiClick);
            var req = new M3ActionRequest
            {
                actionType = ability == AbilityType.Cross ? 2 :
                             ability == AbilityType.Square ? 3 :
                             ability == AbilityType.Petard ? 4 :
                             ability == AbilityType.Shield ? 5 : 6,
                fromX = -1, fromY = -1, toX = -1, toY = -1,
                cx = usesCell ? cx : -1,
                cy = usesCell ? cy : -1,
            };
            SendActionRequest(req);
        }

        // ─── Game Over ────────────────────────────────────────────────────────────

        private static string BuildRewardLinesText(int xp, int gold, int ore, int matter)
            => BuildRewardLinesTextFull(xp, gold, ore, matter, 0, string.Empty, 0, string.Empty, string.Empty, 0);

        private static string BuildRewardLinesTextFull(
            int xp, int gold, int ore, int matter,
            int ingots, string keyId, int keyAmount, string blueprint, string recipeItemId, int tesseract)
        {
            var sb = new StringBuilder(128);
            if (xp > 0) sb.Append("+").Append(xp).Append(" опыта");
            if (gold > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(gold).Append(" золота");
            }
            if (ore > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(ore).Append(" руды");
            }
            if (matter > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(matter).Append(" материи");
            }
            if (ingots > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(ingots).Append(" слитков");
            }
            if (!string.IsNullOrWhiteSpace(keyId) && keyAmount > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(keyAmount).Append(" ").Append(keyId.Trim());
            }
            if (!string.IsNullOrWhiteSpace(blueprint) && string.IsNullOrWhiteSpace(recipeItemId))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("Рецепт: ").Append(blueprint.Trim());
            }
            if (!string.IsNullOrWhiteSpace(recipeItemId))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+1 рецепт (").Append(recipeItemId.Trim()).Append(")");
            }
            if (tesseract > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("+").Append(tesseract).Append(" тессеракт");
            }
            return sb.ToString();
        }

        private void ClearLastPveRewards()
        {
            _lastRewardXp = _lastRewardGold = _lastRewardOre = _lastRewardMatter = 0;
            _lastRewardIngots = _lastRewardKeyAmount = _lastRewardTesseract = 0;
            _lastRewardKeyId = string.Empty;
            _lastRewardBlueprint = string.Empty;
            _lastRewardRecipeItemId = string.Empty;
            _lastRewardPending = false; _lastRewardItemLootPendingCount = 0;
            _lastRewardPendingItems = Array.Empty<M3ItemLoot>();
            _lastRewardDeliveredItems = Array.Empty<M3ItemLoot>();
            _lastRewardIngotDef = string.Empty; _arenaCraftPendingCount = 0;
            _arenaMeadReward = null;
        }

        private string ResolveMyDisplayName()
        {
            var session = NakamaBootstrap.Instance != null ? NakamaBootstrap.Instance.Session : null;
            if (session == null || !string.IsNullOrEmpty(_myUserId) && session.UserId != _myUserId) return "Вы";
            var name = Project.Character.NicknameService.CachedUsername();
            if (!string.IsNullOrWhiteSpace(name)) return name;
            var sessionUsername = ReadUsernameFromObject(session);
            if (!string.IsNullOrWhiteSpace(sessionUsername))
                return sessionUsername;

            return "Вы";
        }

        private static string ReadPresenceUsername(IUserPresence presence)
            => ReadUsernameFromObject(presence);

        private static string ReadUsernameFromObject(object source)
        {
            if (source == null) return string.Empty;

            var type = source.GetType();
            var prop = type.GetProperty("Username");
            if (prop == null || prop.PropertyType != typeof(string))
                return string.Empty;

            var value = prop.GetValue(source, null) as string;
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value;
        }

        private void EnsureGameOverRewardRowsUI()
        {
            if (_gameOverPanel == null || _gameOverPanel.rewardText == null)
                return;

            var rewardRt = _gameOverPanel.rewardText.rectTransform;
            var parent = rewardRt.parent as RectTransform;
            if (parent == null)
                return;

            var existing = parent.Find("RewardRows") as RectTransform;
            if (existing != null && existing.GetComponent<VerticalLayoutGroup>() == null)
            {
                Destroy(existing.gameObject);
                _gameOverRewardRowsRoot = null;
            }
            else if (existing != null && existing.GetComponent<VerticalLayoutGroup>() != null)
            {
                _gameOverRewardRowsRoot = existing;
                return;
            }

            if (_gameOverRewardRowsRoot != null)
                return;

            var go = new GameObject("RewardRows", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = rewardRt.anchorMin;
            rt.anchorMax = rewardRt.anchorMax;
            rt.pivot = rewardRt.pivot;
            rt.offsetMin = rewardRt.offsetMin;
            rt.offsetMax = rewardRt.offsetMax;
            rt.localScale = Vector3.one;

            var v = go.GetComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(0, 0, 0, 0);
            v.spacing = 10f;
            v.childAlignment = TextAnchor.MiddleCenter;
            v.childControlHeight = true;
            v.childControlWidth = true;
            v.childForceExpandHeight = false;
            v.childForceExpandWidth = true;

            var rootFitter = go.GetComponent<ContentSizeFitter>();
            rootFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            rootFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _gameOverRewardRowsRoot = rt;
            _gameOverRewardRowsRoot.gameObject.SetActive(false);
        }

        private string GetActiveMineDifficultyForRewardIcons()
        {
            if (_pveProgress != null && _pveProgress.mine != null &&
                !string.IsNullOrWhiteSpace(_pveProgress.mine.current_difficulty))
                return _pveProgress.mine.current_difficulty;
            if (!string.IsNullOrWhiteSpace(_preferredSoloDifficulty))
                return _preferredSoloDifficulty;
            return "easy";
        }

        private Sprite ResolvePveIngotRewardRowSprite()
            => !string.IsNullOrEmpty(_lastRewardIngotDef)
                ? MineRewardFormat.ItemIconOrFallback(itemCatalog, _lastRewardIngotDef, rewardIngotsSprite)
                : MineRewardFormat.IngotIconForDifficulty(
                GetActiveMineDifficultyForRewardIcons(),
                itemCatalog,
                rewardIngotsSprite);

        private void RefreshGameOverRewardRows(bool won)
        {
            EnsureRewardSpritesAssigned();
            EnsureGameOverRewardRowsUI();
            if (_gameOverPanel == null || _gameOverPanel.rewardText == null)
                return;

            var fallback = _gameOverPanel.rewardText;
            if (_gameOverRewardRowsRoot == null)
            {
                fallback.text = !string.IsNullOrEmpty(_lastRewardText) ? _lastRewardText : string.Empty;
                fallback.gameObject.SetActive(!string.IsNullOrEmpty(fallback.text));
                return;
            }

            ClearRewardRows();
            fallback.gameObject.SetActive(false);
            var rewardXp = _lastRewardXp;
            var rewardGold = _lastRewardGold;
            var rewardOre = _lastRewardOre;
            var rewardMatter = _lastRewardMatter;
            var noNumericRewards = rewardXp <= 0 && rewardGold <= 0 && rewardOre <= 0 && rewardMatter <= 0 &&
                                   _lastRewardIngots <= 0 &&
                                   (string.IsNullOrWhiteSpace(_lastRewardKeyId) || _lastRewardKeyAmount <= 0) &&
                                   string.IsNullOrWhiteSpace(_lastRewardBlueprint) &&
                                   string.IsNullOrWhiteSpace(_lastRewardRecipeItemId) &&
                                   _lastRewardTesseract <= 0 && _lastRewardItemLootPendingCount <= 0 && _arenaCraftPendingCount <= 0 && !_lastRewardPending;
            if (!won && noNumericRewards && string.IsNullOrWhiteSpace(_lastRewardText))
                rewardXp = DefaultLossXpReward;

            var count = 0;
            count += AddRewardRow(rewardExpSprite, rewardXp);
            var mead = won ? _arenaMeadReward : null;
            count += AddRewardRow(rewardGoldSprite, rewardGold, mead?.goldBefore ?? 0, mead?.goldBonus ?? 0);
            count += AddRewardRow(rewardOreSprite, rewardOre, mead?.oreBefore ?? 0, mead?.oreBonus ?? 0);
            count += AddRewardRow(rewardMatterSprite, rewardMatter);
            count += AddRewardRow(ResolvePveIngotRewardRowSprite(), _lastRewardIngots, mead?.ingotsBefore ?? 0, mead?.ingotsBonus ?? 0);
            if (!string.IsNullOrWhiteSpace(_lastRewardKeyId) && _lastRewardKeyAmount > 0)
                count += AddRewardRowDisplay(rewardKeySprite, "+" + _lastRewardKeyAmount);
            if (!string.IsNullOrWhiteSpace(_lastRewardBlueprint) && string.IsNullOrWhiteSpace(_lastRewardRecipeItemId))
                count += AddRewardRowDisplay(
                    rewardBlueprintSprite,
                    MineRewardFormat.LegacyBlueprintShortLabel(_lastRewardBlueprint));
            if (!string.IsNullOrWhiteSpace(_lastRewardRecipeItemId))
            {
                var rIcon = MineRewardFormat.ItemIconOrFallback(
                    itemCatalog, _lastRewardRecipeItemId, rewardBlueprintSprite);
                var slotRu = MineRewardFormat.RecipeSlotNameRuFromRecipeItemId(_lastRewardRecipeItemId);
                var rText = string.IsNullOrEmpty(slotRu) ? "Рецепт ×1" : "Рецепт " + slotRu;
                count += AddRewardRowDisplay(rIcon, rText);
            }
            if (_lastRewardTesseract > 0)
                count += AddRewardRow(rewardTesseractSprite, _lastRewardTesseract);
            foreach (var item in _lastRewardDeliveredItems)
            {
                if (item == null || item.amount <= 0 || item.def_id is not ("craft_boost_15" or "craft_boost_30" or "craft_boost_60")) continue;
                var def = itemCatalog != null ? itemCatalog.Get(item.def_id) : null;
                var icon = def?.Icon ?? Resources.Load<Sprite>("Expedition/ItemIcons/" + item.def_id);
                count += AddRewardRowDisplay(icon, $"×{item.amount}");
            }

            if (_lastRewardPending)
            {
                AddPendingLootNotice("Награда подтверждается сервером. Она сохранится после завершения операции.");
                count++;
            }
            if (_lastRewardItemLootPendingCount > 0)
            {
                // These rows describe durable pending items, never a credited +reward.
                foreach (var item in _lastRewardPendingItems)
                {
                    if (item == null || item.amount <= 0 || string.IsNullOrEmpty(item.def_id)) continue;
                    var icon = MineRewardFormat.ItemIconOrFallback(itemCatalog, item.def_id, rewardBlueprintSprite);
                    count += AddRewardRowDisplay(icon, item.amount + "\nОжидает места");
                }
                AddPendingLootNotice("Предметы сохранены: " + _lastRewardItemLootPendingCount +
                    ". Освободите место в инвентаре — они появятся автоматически.");
                count++;
            }
            if (_arenaCraftPendingCount > 0)
            {
                AddPendingLootNotice("Ожидает места в инвентаре: " + _arenaCraftPendingCount +
                    ". Награда сохранена и поступит после освобождения ячеек.");
                count++;
            }

            if (count == 0 && !string.IsNullOrEmpty(_lastRewardText))
            {
                fallback.text = _lastRewardText;
                fallback.gameObject.SetActive(true);
                _gameOverRewardRowsRoot.gameObject.SetActive(false);
                return;
            }

            _gameOverRewardRowsRoot.gameObject.SetActive(count > 0);
            StartArenaMeadRewardsAnimation();
        }

        private void AddPendingLootNotice(string message)
        {
            // A full-width notice stays readable alongside the normal reward grid.
            _gameOverRewardLineRoot = null; _gameOverRewardSlotsInLine = 0;
            var go = new GameObject("PendingLootNotice", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.transform.SetParent(_gameOverRewardRowsRoot, false);
            var label = go.GetComponent<TextMeshProUGUI>();
            label.font = Project.UI.ExpeditionTheme.Font; label.text = message;
            label.fontSize = label.fontSizeMax = 34; label.fontSizeMin = 25; label.enableAutoSizing = true;
            label.color = Project.UI.ExpeditionTheme.Amber; label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.Normal; label.raycastTarget = false;
            var layout = go.GetComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = 132; layout.flexibleWidth = 1;
        }

        private void ClearRewardRows()
        {
            ClearArenaMeadRewardsAnimation();
            _gameOverRewardLineRoot = null;
            _gameOverRewardSlotsInLine = 0;
            if (_gameOverRewardRowsRoot == null)
                return;
            for (var i = _gameOverRewardRowsRoot.childCount - 1; i >= 0; i--)
                Destroy(_gameOverRewardRowsRoot.GetChild(i).gameObject);
        }

        private int GetRewardCellsPerLine()
        {
            if (_gameOverPanel != null)
                return _gameOverPanel.RewardCellsPerLine;
            return DefaultRewardCellsPerLine;
        }

        private void EnsureCurrentRewardLine()
        {
            if (_gameOverRewardRowsRoot == null)
                return;
            if (_gameOverRewardLineRoot != null && _gameOverRewardSlotsInLine < GetRewardCellsPerLine())
                return;

            var line = new GameObject("RewardLine", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            var rowRt = line.GetComponent<RectTransform>();
            rowRt.SetParent(_gameOverRewardRowsRoot, false);
            var lineFitter = line.GetComponent<ContentSizeFitter>();
            lineFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            lineFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var h = line.GetComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset(0, 0, 0, 0);
            h.spacing = 18f;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandHeight = false;
            h.childForceExpandWidth = false;

            _gameOverRewardLineRoot = rowRt;
            _gameOverRewardSlotsInLine = 0;
        }

        private int AddRewardRow(Sprite icon, int value, int beforeMead = 0, int meadBonus = 0)
        {
            if (value <= 0)
                return 0;
            if (meadBonus > 0 && beforeMead >= 0 && (long)beforeMead + meadBonus == value)
            {
                _gameOverRewardLineRoot = null;
                var count = AddRewardRowDisplay(icon, "+" + beforeMead, beforeMead, meadBonus);
                _gameOverRewardLineRoot = null;
                return count;
            }
            return AddRewardRowDisplay(icon, "+" + value);
        }

        private int AddRewardRowDisplay(Sprite icon, string valueText, int beforeMead = 0, int meadBonus = 0)
        {
            if (_gameOverRewardRowsRoot == null || string.IsNullOrEmpty(valueText))
                return 0;

            EnsureCurrentRewardLine();
            if (_gameOverRewardLineRoot == null)
                return 0;

            var row = new GameObject("RewardRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            var rowRt = row.GetComponent<RectTransform>();
            rowRt.SetParent(_gameOverRewardLineRoot, false);
            var fitter = row.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var h = row.GetComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset(0, 0, 0, 0);
            h.spacing = 8f;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandHeight = false;
            h.childForceExpandWidth = false;

            var iconSize = _gameOverPanel != null ? _gameOverPanel.RewardIconPreferredSize : 60f;
            var valueFontSize = _gameOverPanel != null ? _gameOverPanel.RewardValueFontSize : 50f;

            if (icon != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                var iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.SetParent(rowRt, false);
                var iconImg = iconGo.GetComponent<Image>();
                iconImg.sprite = icon;
                iconImg.preserveAspect = true;
                iconImg.raycastTarget = false;
                iconImg.color = Color.white;
                var iconLe = iconGo.GetComponent<LayoutElement>();
                iconLe.preferredWidth = iconSize;
                iconLe.preferredHeight = iconSize;
                iconLe.minWidth = iconSize;
                iconLe.minHeight = iconSize;
            }

            var textGo = new GameObject("Value", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            var textRt = textGo.GetComponent<RectTransform>();
            textRt.SetParent(rowRt, false);
            var text = textGo.GetComponent<TextMeshProUGUI>();
            if (_gameOverPanel != null && _gameOverPanel.rewardText != null)
                text.font = _gameOverPanel.rewardText.font;
            text.fontSize = valueFontSize;
            text.color = new Color(1f, 0.90f, 0.30f);
            text.alignment = TextAlignmentOptions.Center;
            text.text = valueText;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            var textLe = textGo.GetComponent<LayoutElement>();
            textLe.preferredWidth = -1f;
            textLe.minWidth = 0f;
            textLe.flexibleWidth = 0f;

            if (meadBonus > 0) PrepareArenaMeadRewardRow(rowRt, text, beforeMead, meadBonus);
            _gameOverRewardSlotsInLine++;
            return 1;
        }

        private void ShowGameOver(bool won)
        {
            ClearAbilityAim();
            _boardView?.ClearAbilityImpact();
            if (_isGlobalBoss) { ShowGlobalBossOutcome(); return; }
            var isDraw = _pendingGameOverDraw;
            if (!isDraw && !_isFriendlyMatch)
                ReportAchievementProgressAfterGameOver(won);

            if (ActiveMatchId != null && !_isFriendlyMatch)
                _ = PullAchievementsAuthoritativeSyncAsync();

            _isMyTurn    = false;
            _inputBlocked = true;
            _boardView?.SetDimmed(false);
            if (!_matchCancelled) PlaySfx(isDraw ? sfxVictory : (won ? sfxVictory : sfxDefeat));
            string arenaTitle = null;
            if (_matchCancelled)
                arenaTitle = "Бой отменён";
            else if (isDraw)
                arenaTitle = "Ничья!";
            else if (_isArenaTournamentMatch)
            {
                if (!won)
                    arenaTitle = "Вы выбыли из турнира";
                else if (string.Equals(_arenaGameOverRound, "final", StringComparison.Ordinal))
                    arenaTitle = "Победа в турнире!";
            }
            if (_hud != null && _hud.affixTooltipRoot != null) _hud.affixTooltipRoot.gameObject.SetActive(false);
            var timeoutNotice = _endedByTurnTimeouts
                ? (won ? "Соперник пропустил два хода подряд." : "Вы пропустили два хода подряд.")
                : null;
            _gameOverPanel?.Show(won, _lastRewardText, arenaTitle, _matchCancelled, timeoutNotice);
            // Ничья в Спуске тоже с наградой (refund entry + XP) — не подменять на fake loss XP.
            RefreshGameOverRewardRows(won || isDraw);
            if (_gameOverPanel != null && won && _arenaMeadReward != null)
                Match3RecoveryService.RememberArenaMeadOutcome(_arenaMeadOutcomeMatchId, _battleOwnerScope);
        }

        private void ReportAchievementProgressAfterGameOver(bool won)
        {
#if UNITY_EDITOR
            if (_offlinePresentationQa) return;
#endif
            if (!won)
            {
                _pendingFinisherActionTypeForAchievement = 0;
                return;
            }

            // Финал турнира арены: ключ по виду турнира (сервер шлёт arenaKind).
            if (_isArenaTournamentMatch &&
                string.Equals(_arenaGameOverRound, "final", StringComparison.Ordinal))
            {
                var k = (_arenaGameOverKind ?? string.Empty).Trim().ToLowerInvariant();
                if (k == "ore")
                    AchievementTracker.NotifyOreTournamentFinalWin();
                else if (k == "gold")
                    AchievementTracker.NotifyGoldTournamentFinalWin();
                else
                    AchievementTracker.NotifyBlacksmithTournamentFinalWin();
            }

            // Solo PvE (шахта / выбор бота): не считаем ключи slaughter.duel_tri_win / *_finish.
            // Арена турнир и живая дуэль matchmaking против игрока — считаются.
            var soloPvEMineVersusBots = _isSoloBotMode;

            var countSlaughterDuelChains =
                !soloPvEMineVersusBots &&
                !_pvpRaceQueue &&
                (_isArenaTournamentMatch || (_match != null && !_opponentIsServerBot));

            if (countSlaughterDuelChains)
            {
                AchievementTracker.NotifyTriMatchDuelWin();

                if (_pendingFinisherActionTypeForAchievement > 0)
                    AchievementTracker.NotifyAbilityFinisherWin(_pendingFinisherActionTypeForAchievement);
            }

            if (_myStats.hp == 1)
                AchievementTracker.NotifyWinAtOneHp();

            _pendingFinisherActionTypeForAchievement = 0;
        }

        private async Task PullAchievementsAuthoritativeSyncAsync()
        {
            try
            {
                if (NakamaBootstrap.Instance?.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;
                await NakamaBootstrap.Instance.EnsureConnectedAsync(_cts != null ? _cts.Token : CancellationToken.None);
                var sessionEpoch = await MainThreadDispatcher.RunAsync(NakamaBootstrap.GetLocalSessionEpoch)
                    .ConfigureAwait(false);
                var rpc = JsonUtility.ToJson(new SessionEpochRpcPayload { session_epoch = sessionEpoch });
                var result =
                    await NakamaBootstrap.Instance.Client.RpcAsync(
                        NakamaBootstrap.Instance.Session, RpcMatch3AchievementSync, rpc);
                var parsed = JsonUtility.FromJson<AchievementSyncRpcResponse>(result.Payload ?? "");
                if (parsed == null || !parsed.ok)
                    return;
                // RpcAsync продолжает на пуле потоков — PlayerPrefs / UI только с main thread.
                await MainThreadDispatcher.RunAsync(() =>
                {
                    AchievementProgressStorage.MergeFromAuthoritativeSnapshot(
                        parsed.achievement_stats_flat, parsed.achievement_claimed);
                }).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Match3] achievement sync: " + e.Message);
            }
        }

        private void TryReportAchievementsFromBoardSync(M3BoardSyncMsg msg, int prevMyHp, int prevOpHp)
        {
#if UNITY_EDITOR
            if (_offlinePresentationQa) return;
#endif
            if (msg == null || string.IsNullOrEmpty(_myUserId)) return;
            var actedAs = string.IsNullOrEmpty(msg.actionActorUserId) ? msg.activeUserId : msg.actionActorUserId;
            if (!string.Equals(actedAs, _myUserId, StringComparison.Ordinal)) return;
            if (_gameEnded) return;

            if (msg.actionType >= 2 && msg.actionType <= 6)
                AchievementTracker.NotifyAbilityUsedMatch3(msg.actionType);

            // Добивание: 2=крест, 3=квадрат, 4=петарда.
            if ((msg.actionType == 2 || msg.actionType == 3 || msg.actionType == 4)
                && prevOpHp > 0 && _opStats.hp <= 0 && _myStats.hp > 0)
                _pendingFinisherActionTypeForAchievement = msg.actionType;
        }

        // ─── Networking — Send ────────────────────────────────────────────────────

        private void SendActionRequest(M3ActionRequest req)
        {
            if (_gameEnded || !CanSendGameplayInput) return;
            if (_useLocalBotSimulation)
            {
                HandleLocalActionRequest(req, _myUserId);
                return;
            }
            if (ActiveMatchId == null) return;
            _ = SendStateAsync(M3Op.ActionRequest,
                Encoding.UTF8.GetBytes(JsonUtility.ToJson(req)));
        }

        private void RequestTestBoost()
        {
            if (!CanShowTestBoost() || !CanSendGameplayInput || ActiveMatchId == null) return;
            _ = SendStateAsync(M3Op.ActionRequest, Encoding.UTF8.GetBytes("{\"actionType\":\"test_boost\"}"));
        }

        private void RequestSnapshot()
        {
            if (_useLocalBotSimulation || ActiveMatchId == null || _gameEnded || _networkSnapshotPending && !_snapshotTransportReady) return;
            if (_mineTurnId != null && (_mineTurnBusy || _hasInitialBoardSync && _matchRevealPending)) return;
            _awaitingPresentationSnapshot = true;
            _ = SendStateAsync(M3Op.SnapshotRequest, Encoding.UTF8.GetBytes("{}"));
        }

        private IEnumerator RequestSnapshotUntilSynced()
        {
            const int maxAttempts = 25;
            for (int i = 0; i < maxAttempts && (!_hasInitialBoardSync || _networkSnapshotPending) && !_gameEnded && !_cancelPreparationIntent; i++)
            {
                RequestSnapshot();
                yield return new WaitForSecondsRealtime(1.0f);
            }
            _snapshotRetryRoutine = null;
            if (!_hasInitialBoardSync && !_gameEnded && !_pendingGameOver)
                _searchingPanel?.ShowConnecting("Бой ещё не подтверждён сервером.\nПроверяем подключение и состояние матча…");
        }

        private async Task SendStateAsync(long opCode, byte[] data)
        {
            try
            {
                if (_useLocalBotSimulation) return;
                if (!BattleOwnerIsCurrent || _cancelPreparationIntent || _isLeavingToMenu) return;
                if (_mineTurnId != null)
                {
                    await SendMineTurnAsync(opCode == M3Op.SnapshotRequest ? 0 : opCode, data);
                    return;
                }
                if (_match != null && NakamaBootstrap.Instance?.Socket?.IsConnected == true)
                {
#if UNITY_EDITOR
                    if (EditorStateTransportOverride != null) { await EditorStateTransportOverride(_match.Id, opCode, data); return; }
#endif
                    await NakamaBootstrap.Instance.Socket.SendMatchStateAsync(_match.Id, opCode, data);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Match3] SendState op={opCode}: {e.Message}");
                TryRecoverMatchNetworkFireAndForget();
            }
        }

        // ─── Networking — Receive ─────────────────────────────────────────────────

        private void HookSocket(ISocket socket)
        {
            _socketMatchmakerHandler = value => MainThreadDispatcher.Enqueue(() => OnMatchmakerMatched(socket, value));
            _socketAssignmentFailureHandler = value =>
            {
                if (value?.Code == 10048) MainThreadDispatcher.Enqueue(() => OnAssignmentFailure(socket, value));
            };
            _socketStateHandler = value => { if (ReferenceEquals(socket, _hookedSocket) && BattleOwnerIsCurrent) OnMatchState(value); };
            _socketPresenceHandler = value => { if (ReferenceEquals(socket, _hookedSocket) && BattleOwnerIsCurrent) OnMatchPresence(value); };
            socket.ReceivedMatchmakerMatched += _socketMatchmakerHandler;
            socket.ReceivedNotification += _socketAssignmentFailureHandler;
            socket.ReceivedMatchState += _socketStateHandler;
            socket.ReceivedMatchPresence += _socketPresenceHandler;
        }

        private void UnhookSocket(ISocket socket)
        {
            socket.ReceivedMatchmakerMatched -= _socketMatchmakerHandler;
            socket.ReceivedNotification -= _socketAssignmentFailureHandler;
            socket.ReceivedMatchState -= _socketStateHandler;
            socket.ReceivedMatchPresence -= _socketPresenceHandler;
        }

        private void OnMatchmakerMatched(ISocket socket, IMatchmakerMatched matched)
        {
            if (this == null || !BattleOwnerIsCurrent || !ReferenceEquals(socket, _matchmakerSocket) || string.IsNullOrEmpty(matched?.MatchId)) return;
            if (string.IsNullOrEmpty(_matchmakerTicket) || matched.Ticket == _matchmakerTicket)
                _mmTcs?.TrySetResult(matched);
        }

        [Serializable] private sealed class AssignmentNotice { public string request_id, mode, ticket, reason; }
        private sealed class AssignmentFailure : Exception { public AssignmentFailure(string reason) : base(reason) { } }

        private void OnAssignmentFailure(ISocket socket, IApiNotification message)
        {
            if (this == null || _match != null || _cancelPreparationIntent || !BattleOwnerIsCurrent ||
                !ReferenceEquals(socket, _matchmakerSocket) || _mmTcs == null || _mmTcs.Task.IsCompleted ||
                (!string.IsNullOrEmpty(message.SenderId) && message.SenderId != Guid.Empty.ToString()) ||
                (!string.IsNullOrEmpty(message.Id) && message.Id == _lastFailureNotification)) return;
            AssignmentNotice notice;
            try { notice = JsonUtility.FromJson<AssignmentNotice>(message.Content); }
            catch (ArgumentException) { return; }
            if (notice == null || notice.request_id != _capacitySearchId || string.IsNullOrEmpty(notice.reason) ||
                notice.mode != (_pvpRaceQueue ? "race" : _pvpProQueue ? "pro" : "classic") ||
                !string.IsNullOrEmpty(_matchmakerTicket) && !string.IsNullOrEmpty(notice.ticket) && notice.ticket != _matchmakerTicket) return;
            _lastFailureNotification = message.Id;
            _mmTcs.TrySetException(new AssignmentFailure(notice.reason));
        }

        private void OnMatchPresence(IMatchPresenceEvent e)
        {
            var matchId = e.MatchId;
            QueueMatchCallback(matchId, () =>
            {
                if (_match == null || matchId != _match.Id || _gameEnded) return;

                if (e.Joins != null)
                {
                    foreach (var p in e.Joins)
                    {
                        if (p.UserId == _myUserId) continue;

                        // Арена: часто входим первыми — соперник приходит позже. Без _opUserId
                        // GetSortedIds() даёт amA=true всегда и HP/мана/CD маппятся на чужой слот.
                        var learnedOpponent = false;
                        if (string.IsNullOrEmpty(_opUserId))
                        {
                            _opUserId = p.UserId;
                            if (string.IsNullOrWhiteSpace(_opDisplayName))
                                _opDisplayName = ReadPresenceUsername(p);
                            _opponentIsServerBot = _opUserId.StartsWith("zz-bot-", StringComparison.Ordinal);
                            learnedOpponent = true;
                            Debug.Log($"[Match3] Opponent presence learned late: {_opUserId}");
                        }

                        if (!string.IsNullOrEmpty(_opUserId) && p.UserId == _opUserId)
                        {
                            if (learnedOpponent)
                                RequestSnapshot();
                        }
                    }
                }

                if (e.Leaves == null) return;

                foreach (var p in e.Leaves)
                {
                    if (p.UserId == _myUserId) continue;
                    if (_useLocalBotSimulation) continue;
                    // PvP: сервер даёт окно на переподключение; итог — только OP_GAME_OVER / явный уход.
                    if (!string.IsNullOrEmpty(_opUserId) && p.UserId == _opUserId) continue;

                    // Presence loss is never proof of victory. Only the
                    // authoritative terminal message may finish this match.
                }
            });
        }

        private void OnMatchState(IMatchState state)
        {
            if (_match == null || state.MatchId != _match.Id || state.OpCode == M3Op.LegacySelectionSync) return;
            string json;
            try { json = Encoding.UTF8.GetString(state.State); } catch { return; }
            ReceiveBattleEvent(state.MatchId, state.OpCode, json);
        }

        private void ReceiveBattleEvent(string matchId, long opCode, string json, bool checkpoint = false)
        {
            // Capture readiness at receive time, before dispatching callbacks for this transport generation.
            if (opCode == M3Op.BoardSync && _networkSnapshotPending && !_snapshotTransportReady) return;
            if (opCode == M3Op.BoardSync)
            {
                M3BoardSyncMsg msg;
                try { msg = JsonUtility.FromJson<M3BoardSyncMsg>(json); } catch { return; }
                // On resume the most recent full board includes any move settled while the phone was away.
                if (checkpoint && msg != null) msg.actionType = 0;
                QueueMatchCallback(matchId, () => OnBoardSyncReceived(msg));
            }
            else if (opCode == M3Op.TestBoostStats)
            {
                M3TestBoostMsg msg;
                try { msg = JsonUtility.FromJson<M3TestBoostMsg>(json); } catch { return; }
                QueueMatchCallback(matchId, () => OnTestBoostStatsReceived(msg));
            }
            else if (opCode == M3Op.GameOver)
            {
                M3GameOverMsg msg;
                try { msg = JsonUtility.FromJson<M3GameOverMsg>(json); } catch { return; }
                QueueMatchCallback(matchId, () =>
                {
                    if (msg == null || _gameEnded || _pendingGameOver) return;
                    Match3RecoveryService.RememberTerminal(matchId);
                    _matchCancelled = msg.matchCancelled;
                    _endedByTurnTimeouts = msg.endReason == "consecutive_turn_timeouts";
                    _isFriendlyMatch |= msg.friendlyMatch;
                    if (msg.globalBoss)
                    {
                        _isGlobalBoss = true; _bossGameOver = msg; ClearLastPveRewards();
                        _pendingGameOver = true; _pendingGameOverDraw = false;
                        _pendingGameOverWon = msg.bossGlobalHp <= 0;
                        TryShowDeferredGameOver(); return;
                    }
                    var receivesOwnReward = _isSoloBotMode || msg.isDraw || msg.entryRefund || string.Equals(msg.winnerUserId, _myUserId, StringComparison.Ordinal);
                    _lastRewardPending = receivesOwnReward && msg.rewardPending;
                    _lastRewardItemLootPendingCount = receivesOwnReward ? Math.Max(0L, msg.itemLootPendingCount) : 0;
                    _lastRewardPendingItems = receivesOwnReward && msg.pendingItems != null ? msg.pendingItems : Array.Empty<M3ItemLoot>();
                    _lastRewardDeliveredItems = receivesOwnReward && msg.deliveredItems != null ? msg.deliveredItems : Array.Empty<M3ItemLoot>();
                    if (_isFriendlyMatch)
                    {
                        ClearLastPveRewards();
                        _lastRewardText = _matchCancelled ? string.Empty : "Товарищеский матч · без наград";
                    }
                    else if (_isSoloBotMode)
                    {
                        var rxp = Mathf.Max(0, msg.rewardXp);
                        var rgold = Mathf.Max(0, msg.rewardGold);
                        var rore = Mathf.Max(0, msg.rewardOre);
                        var rmatter = Mathf.Max(0, msg.rewardMatter);
                        var ringots = Mathf.Max(0, msg.rewardIngots);
                        var rkeyAmt = Mathf.Max(0, msg.rewardKeyAmount);
                        var rkeyId = msg.rewardKeyId ?? string.Empty;
                        var rblueprint = msg.rewardBlueprint ?? string.Empty;
                        var rrecipe = msg.rewardRecipeItemId ?? string.Empty;
                        var rtess = Mathf.Max(0, msg.rewardTesseract);
                        _lastRewardXp = rxp;
                        _lastRewardGold = rgold;
                        _lastRewardOre = rore;
                        _lastRewardMatter = rmatter;
                        _lastRewardIngots = ringots;
                        _lastRewardKeyAmount = rkeyAmt;
                        _lastRewardKeyId = rkeyId;
                        _lastRewardBlueprint = rblueprint;
                        _lastRewardRecipeItemId = rrecipe;
                        _lastRewardTesseract = rtess;
                        _pveProgress.xp += rxp;
                        _pveProgress.gold += rgold;
                        if (msg.newLevel > 0)
                        {
                            _pveProgress.level = msg.newLevel;
                            _myProgressionLevel = msg.newLevel;
                        }
                        _lastRewardText = BuildRewardLinesTextFull(rxp, rgold, rore, rmatter, ringots, rkeyId, rkeyAmt, rblueprint, rrecipe, rtess);
                    }
                    else if (!_isSoloBotMode &&
                             (msg.isDraw || msg.entryRefund || string.Equals(msg.winnerUserId, _myUserId, StringComparison.Ordinal)))
                    {
                        var rxp = Mathf.Max(0, msg.rewardXp);
                        var rgold = Mathf.Max(0, msg.rewardGold);
                        var rore = Mathf.Max(0, msg.rewardOre);
                        var rmatter = Mathf.Max(0, msg.rewardMatter);
                        var ringots = Mathf.Max(0, msg.rewardIngots);
                        var rkeyAmt = Mathf.Max(0, msg.rewardKeyAmount);
                        var rkeyId = msg.rewardKeyId ?? string.Empty;
                        var rblueprint = msg.rewardBlueprint ?? string.Empty;
                        var rrecipe = msg.rewardRecipeItemId ?? string.Empty;
                        var rtess = Mathf.Max(0, msg.rewardTesseract);
                        _lastRewardXp = rxp;
                        _lastRewardGold = rgold;
                        _lastRewardOre = rore;
                        _lastRewardMatter = rmatter;
                        _lastRewardIngots = ringots;
                        _lastRewardKeyAmount = rkeyAmt;
                        _lastRewardKeyId = rkeyId;
                        _lastRewardBlueprint = rblueprint;
                        _lastRewardRecipeItemId = rrecipe;
                        _lastRewardTesseract = rtess;
                        if (msg.newLevel > 0)
                            _myProgressionLevel = msg.newLevel;
                        _lastRewardText = BuildRewardLinesTextFull(
                            rxp, rgold, rore, rmatter, ringots, rkeyId, rkeyAmt, rblueprint, rrecipe, rtess);
                        if (msg.entryRefund) _lastRewardText = "Бой с ботом · взнос возвращён\n" + _lastRewardText;
                    }
                    _pendingGameOver = true;
                    _pendingGameOverDraw = msg.isDraw || msg.matchCancelled;
                    _pendingGameOverWon = !_pendingGameOverDraw && !string.IsNullOrEmpty(_myUserId) &&
                                          string.Equals(msg.winnerUserId, _myUserId, StringComparison.Ordinal);
                    ApplyArenaGameOverRewards(msg);
                    if (_arenaMeadReward != null) _arenaMeadOutcomeMatchId = matchId;
                    TryShowDeferredGameOver();
                });
            }
            else if (opCode == M3Op.PeerDisconnect)
            {
                M3PeerDisconnectMsg msg;
                try { msg = JsonUtility.FromJson<M3PeerDisconnectMsg>(json); } catch { return; }
                QueueMatchCallback(matchId, () =>
                {
                    if (_gameEnded) return;
                    if (string.IsNullOrEmpty(msg.disconnectedUserId) || msg.disconnectedUserId == _myUserId)
                        return;
                    var sec = msg.reconnectGraceSeconds > 0 ? msg.reconnectGraceSeconds : 300;
                    _hud?.SetTurn("Соперник потерял связь. Ожидаем до " + sec + " сек.");
                });
            }
            else if (opCode == M3Op.PlayerLeft)
            {
                // Сервер уже шлёт OP_GAME_OVER с winner и (для финала турнира) наградами.
                // Мгновенный ShowGameOver здесь гонится с тем же сообщением → пустые строки награды.
            }
            else if (opCode == M3Op.ActionReject)
            {
                M3ActionRejectMsg msg;
                try { msg = JsonUtility.FromJson<M3ActionRejectMsg>(json); } catch { return; }
                QueueMatchCallback(matchId, () =>
                {
                    if (msg == null) return;
                    if (msg.reason == "test_boost_forbidden")
                    {
                        _canUseTestBoost = false;
                        RefreshTestBoostButton();
                        return;
                    }
                    if (msg.reason == "test_boost_unavailable") return;
                    _inputBlocked = true;
                    RefreshAbilityUi(false, _gameEnded);
                    if (!string.IsNullOrEmpty(msg.reason))
                        Debug.Log($"[Match3] Ход отклонён сервером: {msg.reason}");
                    if (msg.reason == "stale_session" || msg.reason == "player_disconnected" || msg.reason == "not_joined")
                        TryRecoverMatchNetworkFireAndForget();
                    else RequestSnapshot();
                });
            }
        }

        private void ApplyOwnArenaCraftRewards(M3GameOverMsg result)
        {
            if (!_isArenaTournamentMatch) return;
            var receipt = M3ArenaCraftReward.ForUser(result, _myUserId);
            if (receipt == null) return; // Legacy v1 results have no crafting receipt.
            _lastRewardIngots += Mathf.Max(0, receipt.ingots);
            _lastRewardIngotDef = receipt.ingotDef ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(receipt.recipeItemId)) _lastRewardRecipeItemId = receipt.recipeItemId;
            _arenaCraftPendingCount = Mathf.Max(0, receipt.pendingCount);
            _lastRewardText = BuildRewardLinesTextFull(_lastRewardXp, _lastRewardGold, _lastRewardOre,
                _lastRewardMatter, _lastRewardIngots, _lastRewardKeyId, _lastRewardKeyAmount,
                _lastRewardBlueprint, _lastRewardRecipeItemId, _lastRewardTesseract);
        }

        private void OnBoardSyncReceived(M3BoardSyncMsg msg)
        {
            if (_gameEnded || _cancelPreparationIntent || !BattleOwnerIsCurrent) return;
            var recovering = _awaitingPresentationSnapshot && msg != null && msg.actionType == 0;
            if (_networkSnapshotPending && !_snapshotTransportReady) return;
            if (!_presentationSyncGate.TryAccept(msg, recovering)) return;
            if (msg.combatRules != null) _combatRules = msg.combatRules;
            SampleServerClockOnReceive(msg);
            var silent = !_hasInitialBoardSync || _awaitingPresentationSnapshot ||
                         (msg.actionType == 0 && !HasBossAbilityAction(msg));
            if (recovering)
            {
                // The fresh authoritative checkpoint supersedes interrupted presentation, never replays it.
                if (_remoteSyncRoutine != null) StopCoroutine(_remoteSyncRoutine);
                _remoteSyncRoutine = null;
                _pendingBoardSyncs.Clear(); _silentBoardSyncs.Clear();
                _abilityFx?.CancelTransient();
                _boardView?.ClearAbilityImpact();
                _awaitingPresentationSnapshot = false;
            }
            if (silent) _silentBoardSyncs.Add(msg);

            EnsureCheatRowsOverlay(msg);
            _canUseTestBoost = msg.canUseTestBoost;

            _hasInitialBoardSync = true;
            if (_snapshotRetryRoutine != null && !_networkSnapshotPending) { StopCoroutine(_snapshotRetryRoutine); _snapshotRetryRoutine = null; }
            _pendingBoardSyncs.Enqueue((msg, null));
            _inputBlocked = true;
            RefreshAbilityUi(false, _gameEnded);
            TryStartNextBoardSync();
        }

        private void OnTestBoostStatsReceived(M3TestBoostMsg msg)
        {
            if (!_hasInitialBoardSync || _gameEnded || _cancelPreparationIntent || msg == null ||
                string.IsNullOrEmpty(msg.userId) || msg.baseDamage < 0 || !(msg.baseCrit >= 0f) || float.IsInfinity(msg.baseCrit)) return;
            _pendingBoardSyncs.Enqueue((null, msg));
            TryStartNextBoardSync();
        }

        private void ApplyTestBoostStats(M3TestBoostMsg msg)
        {
            var stats = msg.userId == _myUserId ? _myStats : msg.userId == _opUserId ? _opStats : null;
            if (stats == null) return;
            stats.baseDamage = msg.baseDamage;
            stats.baseCrit = msg.baseCrit;
            RefreshCombatStatsUI();
        }

        private void EnsureCheatRowsOverlay(M3BoardSyncMsg msg)
        {
            bool shouldShow = msg != null && msg.cheatRows != null && msg.cheatRows.Length >= Match3BoardLogic.Size * 2;
            if (!shouldShow)
            {
                _hasCheatRowsAccess = false;
                _latestCheatRows = null;
                if (_cheatRowsLongPressActivator != null)
                {
                    Destroy(_cheatRowsLongPressActivator.gameObject);
                    _cheatRowsLongPressActivator = null;
                }
                HideCheatRowsOverlay();
                return;
            }

            _hasCheatRowsAccess = true;
            _latestCheatRows = (int[])msg.cheatRows.Clone();
            EnsureCheatRowsLongPressActivator();

            if (_boardView == null || _boardView.cellContainer == null) return;

            if (_cheatRowsOverlayView == null)
            {
                var go = new GameObject("Match3CheatRowsOverlay");
                go.transform.SetParent(_boardView.transform, false);
                _cheatRowsOverlayView = go.AddComponent<Match3CheatRowsOverlayView>();
                if (cheatRowsOverlayCellsPrefab != null)
                    _cheatRowsOverlayView.SetCellContainerPrefab(cheatRowsOverlayCellsPrefab);
                _cheatRowsOverlayView.Build(_boardView);
                _cheatRowsOverlayView.SetVisible(false);
            }

            _cheatRowsOverlayView.RefreshAll(msg.cheatRows);
        }

        private void TryStartNextBoardSync()
        {
            if (_matchRevealPending) return;
            if (_remoteSyncRoutine != null) return;
            // Process stat notices in receive order, after any older board animation.
            // A stat notice does not block input or touch turn state.
            while (_pendingBoardSyncs.Count > 0)
            {
                var next = _pendingBoardSyncs.Dequeue();
                if (next.Boost != null)
                {
                    ApplyTestBoostStats(next.Boost);
                    continue;
                }
                _inputBlocked = true;
                RefreshAbilityUi(false, _gameEnded);
                _remoteSyncRoutine = StartCoroutine(ApplyRemoteBoardSync(next.Board));
                return;
            }
            TryShowDeferredGameOver();
        }

        private void TryShowDeferredGameOver()
        {
            if (_matchRevealPending) return;
            if (_gameEnded || !_pendingGameOver) return;
            if (_remoteSyncRoutine != null || _pendingBoardSyncs.Count > 0) return;
            _pendingGameOver = false;
            _gameEnded = true;
            RefreshTestBoostButton();
            if (_isArenaTournamentMatch)
            {
                // Arena tournament:
                // - show defeat modal always
                // - show victory modal only on final win
                // - otherwise auto return to ArenaMenu
                var showModal = !_pendingGameOverWon ||
                                (_pendingGameOverWon && string.Equals(_arenaGameOverRound, "final", StringComparison.Ordinal));
                if (!showModal)
                {
                    try
                    {
                        if (_match != null)
                            ArenaMatch8Bridge.BlockArenaJoinMatchId(_match.Id);
                    }
                    catch { /* ignore */ }
                    if (_pendingGameOverWon)
                        Match3LaunchContext.RequestArenaMenuAwaitBracketOverlay();
                    ReturnFromGameOver();
                    return;
                }
            }
            ShowGameOver(_pendingGameOverWon);
        }

        private IEnumerator ApplyRemoteBoardSync(M3BoardSyncMsg msg)
        {
            // Ensure StartCoroutine has published its handle even for an instantaneous snapshot.
            yield return null;
            _isFriendlyMatch |= msg.friendlyMatch;
            if (msg.arenaRound is "qf" or "sf" or "final")
            {
                _isArenaTournamentMatch = true;
                _hud?.SetTournamentStage(msg.arenaRound);
            }
            PlayBattleStartSound();
            var silent = _silentBoardSyncs.Remove(msg);
            var presentAction = !silent && msg.actionType > 0;
            if (silent) _boardView?.ClearAbilityImpact();
            AbilityType? boardImpact = presentAction ? msg.actionType switch
            {
                2 => AbilityType.Cross,
                3 => AbilityType.Square,
                _ => null
            } : null;
            var actor = string.Equals(msg.actionActorUserId, _myUserId, StringComparison.Ordinal) ? _myPanel
                : string.Equals(msg.actionActorUserId, _opUserId, StringComparison.Ordinal) ? _opPanel : null;
            var target = actor == _myPanel ? _opPanel : _myPanel;
            var petardPresented = false;
            if (msg.pvpRace && !_pvpRaceQueue)
            {
                _pvpRaceQueue = true;
                _pvpProQueue = false;
            }
            EnsureRaceHudApplied();

            var beforeBoard = _board.ToArray();
            int[] currentBoard = beforeBoard;
            int prevMyHp = _myStats.hp;
            int prevOpHp = _opStats.hp;
            int prevMyMana = _myStats.mana;
            int prevOpMana = _opStats.mana;
            var ownBossDamage = msg.globalBoss ? Math.Max(0L, msg.globalBossMyDamage - _bossDamagePresented) : 0;
            if (msg.globalBoss) _bossDamagePresented = msg.globalBossMyDamage;

            if (presentAction && msg.actionType == 4 && actor != null)
            {
                _abilityFx = Match3AbilityFx.Ensure(actor);
                if (_abilityFx != null)
                {
                    yield return _abilityFx.FlyPetard(actor, target, _pvpRaceQueue || msg.pvpRace);
                    petardPresented = _abilityFx.ImpactIsActive;
                }
                // The existing selected explosion clip and authoritative HP/drain appear at contact.
                PlaySfx(sfxAbilityPetard != null ? sfxAbilityPetard : sfxAbilitySquare);
            }
            else if (presentAction && msg.actionType == 5 && actor != null)
            {
                _abilityFx = Match3AbilityFx.Ensure(actor);
                _abilityFx?.PlayShield(actor);
                PlaySfx(sfxAbilityShield);
            }
            else if (presentAction && msg.actionType == 6) PlaySfx(sfxAbilityFury);

            if (_boardView != null && presentAction)
            {
                if (msg.actionType == 1 &&
                    msg.fromX >= 0 && msg.fromY >= 0 && msg.toX >= 0 && msg.toY >= 0)
                {
                    yield return _boardView.AnimateSwap(msg.fromX, msg.fromY, msg.toX, msg.toY, 0.30f);
                    currentBoard = SwapCellsInBoard(currentBoard, msg.fromX, msg.fromY, msg.toX, msg.toY);
                    _board.FromArray(currentBoard);
                    _boardView.RefreshAll(_board);
                }
                else if (boardImpact.HasValue && msg.abilityX >= 0 && msg.abilityY >= 0)
                {
                    PlaySfx(msg.actionType == 2 ? sfxAbilityCross : sfxAbilitySquare);
                }
            }

            bool usedAnimSteps = presentAction && msg.animSteps != null && msg.animSteps.Count > 0;
            if (usedAnimSteps && _boardView != null)
            {
                for (int i = 0; i < msg.animSteps.Count; i++)
                {
                    var step = msg.animSteps[i];
                    if (step?.board == null || step.board.Length < Match3BoardLogic.Size * Match3BoardLogic.Size)
                        continue;

                    if (step.phase == 1)
                    {
                        PlaySfx(sfxLineClear);
                        var impact = boardImpact;
                        boardImpact = null; // Later clears in the cascade are ordinary matches.
                        yield return _boardView.AnimateClearByBoardDiff(currentBoard, step.board, 0.125f,
                            impact, msg.abilityX, msg.abilityY);
                        _board.FromArray(step.board);
                        _boardView.RefreshAll(_board);
                        currentBoard = _board.ToArray();
                    }
                    else if (step.phase == 2)
                    {
                        _board.FromArray(step.board);
                        _boardView.RefreshAll(_board);
                        yield return _boardView.AnimateDrop(currentBoard, _board, 0.25f, playbackSpeed: 1.10f,
                            onLanded: PlayCascadeLandingSound);
                        currentBoard = _board.ToArray();
                    }
                }
            }

            _board.FromArray(msg.board);
            _activePveAffix = AffixCatalog.Normalize(string.IsNullOrWhiteSpace(msg.pvpAuraAffix) ? msg.pveAffix : msg.pvpAuraAffix);
            _activePvpAuraAffix = _activePveAffix.Length > 0 &&
                (!string.IsNullOrWhiteSpace(msg.pvpAuraAffix) || !_isSoloBotMode || msg.pvpRace || _isArenaTournamentMatch);
            _raceAffixRules = msg.pvpRace || _pvpRaceQueue;
            _raceBombTurnBonus = msg.raceBombTurnBonus;
            UpdateAffixHud();

            var ids  = GetSortedIds();
            bool amA = ids.Count > 0 && _myUserId == ids[0];

            int capA = msg.aMaxHp > 0 ? msg.aMaxHp : MaxHp;
            int capB = msg.bMaxHp > 0 ? msg.bMaxHp : MaxHp;
            _myStats.maxHp          = amA ? capA : capB;
            _opStats.maxHp          = amA ? capB : capA;
            _myStats.hp            = amA ? msg.aHp       : msg.bHp;
            _myStats.mana          = amA ? msg.aMana      : msg.bMana;
            _myStats.crossCooldown  = amA ? msg.aCrossCd  : msg.bCrossCd;
            _myStats.squareCooldown = amA ? msg.aSquareCd : msg.bSquareCd;
            _myStats.petardCooldown = amA ? msg.aPetardCd : msg.bPetardCd;
            _myStats.racePetardBank = amA ? msg.aPetardBank : msg.bPetardBank;
            _myStats.shieldCooldown = amA ? msg.aShieldCd : msg.bShieldCd;
            _myStats.furyCooldown   = amA ? msg.aFuryCd   : msg.bFuryCd;
            _myStats.baseDamage = amA ? msg.aBaseDamage : msg.bBaseDamage;
            _myStats.baseArmor  = amA ? msg.aBaseArmor  : msg.bBaseArmor;
            _myStats.baseCrit   = amA ? msg.aBaseCrit   : msg.bBaseCrit;
            _myStats.baseHeal   = amA ? msg.aBaseHeal   : msg.bBaseHeal;
            _myStats.shieldT1 = amA ? msg.aShieldT1 : msg.bShieldT1;
            _myStats.shieldT2 = amA ? msg.aShieldT2 : msg.bShieldT2;
            _myStats.shieldT3 = amA ? msg.aShieldT3 : msg.bShieldT3;
            _myStats.furyTurnsRemaining = amA ? msg.aFuryTurns : msg.bFuryTurns;
            _myStats.furyDamageBonus    = amA ? msg.aFuryBonus : msg.bFuryBonus;
            if (msg.aLevel > 0 || msg.bLevel > 0)
            {
                _myProgressionLevel = Mathf.Max(1, amA ? msg.aLevel : msg.bLevel);
                _opProgressionLevel = Mathf.Max(1, amA ? msg.bLevel : msg.aLevel);
            }
            _opStats.hp             = amA ? msg.bHp       : msg.aHp;
            _opStats.mana           = amA ? msg.bMana      : msg.aMana;
            _opStats.crossCooldown  = amA ? msg.bCrossCd  : msg.aCrossCd;
            _opStats.squareCooldown = amA ? msg.bSquareCd : msg.aSquareCd;
            _opStats.petardCooldown = amA ? msg.bPetardCd : msg.aPetardCd;
            _opStats.racePetardBank = amA ? msg.bPetardBank : msg.aPetardBank;
            _opStats.shieldCooldown = amA ? msg.bShieldCd : msg.aShieldCd;
            _opStats.furyCooldown   = amA ? msg.bFuryCd   : msg.aFuryCd;
            _opStats.baseDamage = amA ? msg.bBaseDamage : msg.aBaseDamage;
            _opStats.baseArmor  = amA ? msg.bBaseArmor  : msg.aBaseArmor;
            _opStats.baseCrit   = amA ? msg.bBaseCrit   : msg.aBaseCrit;
            _opStats.baseHeal   = amA ? msg.bBaseHeal   : msg.aBaseHeal;
            _opStats.shieldT1 = amA ? msg.bShieldT1 : msg.aShieldT1;
            _opStats.shieldT2 = amA ? msg.bShieldT2 : msg.aShieldT2;
            _opStats.shieldT3 = amA ? msg.bShieldT3 : msg.aShieldT3;
            _opStats.furyTurnsRemaining = amA ? msg.bFuryTurns : msg.aFuryTurns;
            _opStats.furyDamageBonus    = amA ? msg.bFuryBonus : msg.aFuryBonus;
            _myStats.consumableId=amA?msg.aConsumableId:msg.bConsumableId;
            _opStats.consumableId=amA?msg.bConsumableId:msg.aConsumableId;
            _myStats.damageMultiplier=ServerEffectMultiplier(amA?msg.aDamageMultiplier:msg.bDamageMultiplier);
            _opStats.damageMultiplier=ServerEffectMultiplier(amA?msg.bDamageMultiplier:msg.aDamageMultiplier);
            _myStats.armorMultiplier=ServerEffectMultiplier(amA?msg.aArmorMultiplier:msg.bArmorMultiplier);
            _opStats.armorMultiplier=ServerEffectMultiplier(amA?msg.bArmorMultiplier:msg.aArmorMultiplier);
            _myStats.healingMultiplier=ServerEffectMultiplier(amA?msg.aHealingMultiplier:msg.bHealingMultiplier);
            _opStats.healingMultiplier=ServerEffectMultiplier(amA?msg.bHealingMultiplier:msg.aHealingMultiplier);
            _myStats.consumableCritAdd=amA?msg.aConsumableCritAdd:msg.bConsumableCritAdd;
            _opStats.consumableCritAdd=amA?msg.bConsumableCritAdd:msg.aConsumableCritAdd;
            _consumableBountyEndsAt=msg.bountyEndsAt;_consumableServerNow=msg.serverNowUnixMs/1000;
            _consumableBountyMultiplier = msg.bountyMultiplier > 0 ? msg.bountyMultiplier : 1.5f;

            RecalcDerivedBuffs(_myStats);
            RecalcDerivedBuffs(_opStats);

            // Боевые статы (уровень + экип + достижения + аура PvE) приходят с сервера в baseDamage/maxHp и т.д.

            if (_pvpRaceQueue || msg.pvpRace)
            {
                if (msg.aMaxMana > 0 || msg.bMaxMana > 0)
                {
                    var manaCapA = msg.aMaxMana > 0 ? msg.aMaxMana : RaceMaxManaDefault;
                    var manaCapB = msg.bMaxMana > 0 ? msg.bMaxMana : RaceMaxManaDefault;
                    _raceMaxMana = Mathf.Max(1, amA ? manaCapA : manaCapB);
                    _myStats.maxMana = _raceMaxMana;
                    _opStats.maxMana = Mathf.Max(1, amA ? manaCapB : manaCapA);
                }
                if (msg.raceGoalMana > 0)
                    _raceGoalMana = msg.raceGoalMana;
                if (msg.raceManaBonusEvery > 0)
                    _raceManaBonusEvery = Mathf.Max(1, msg.raceManaBonusEvery);
                _myRaceActions = amA ? msg.aRaceActions : msg.bRaceActions;
                _opRaceActions = amA ? msg.bRaceActions : msg.aRaceActions;
                _raceLastTurnUserId = msg.raceLastTurnUserId ?? string.Empty;
                EnsureRaceHudApplied();
                RefreshRaceInfoBanners(msg.activeUserId);
            }
            else
            {
                _hud?.SetRaceLastTurnBanner(false, null);
                _hud?.SetRaceManaBonusBanner(false, null);
            }

            _boardView?.RefreshAll(_board);
            if (presentAction && !usedAnimSteps && _boardView != null && msg.board != null && !BoardArraysEqual(beforeBoard, msg.board))
                yield return _boardView.AnimateBoardTransition(beforeBoard, _board, 0.45f);
            RefreshStatsUI();
            if (msg.globalBoss) UpdateGlobalBossPresentation(msg, !silent);

            if (presentAction && msg.critTriggered && _boardView != null)
                _boardView.ShowCenterAnnouncement("Критический урон!", new Color(1f, 0.8f, 0.25f), 1.3f);

            if (presentAction && !string.IsNullOrWhiteSpace(msg.boardPopup) && _boardView != null)
                _boardView.ShowCenterAnnouncement(msg.boardPopup, new Color(0.75f, 0.9f, 1f), 2.2f);

            // Damage / mana-drain popups.
            if (presentAction)
            {
            if (_pvpRaceQueue || msg.pvpRace)
            {
                var drain = Mathf.Max(0, msg.manaDrain);
                if (drain <= 0)
                {
                    var myLoss = Mathf.Max(0, prevMyMana - _myStats.mana - AbilityManaSpentForUser(msg, _myUserId));
                    var opLoss = Mathf.Max(0, prevOpMana - _opStats.mana - AbilityManaSpentForUser(msg, _opUserId));
                    if (myLoss > 0) _myPanel?.ShowDamagePopup(myLoss, false, true);
                    if (opLoss > 0) _opPanel?.ShowDamagePopup(opLoss, false, true);
                }
                else if (!string.IsNullOrEmpty(msg.actionActorUserId) && msg.actionActorUserId == _myUserId)
                    _opPanel?.ShowDamagePopup(drain, false, true);
                else if (!string.IsNullOrEmpty(msg.actionActorUserId) && msg.actionActorUserId == _opUserId)
                    _myPanel?.ShowDamagePopup(drain, false, true);
                else
                {
                    var myLoss = Mathf.Max(0, prevMyMana - _myStats.mana);
                    var opLoss = Mathf.Max(0, prevOpMana - _opStats.mana);
                    if (myLoss > 0) _myPanel?.ShowDamagePopup(Mathf.Max(drain, myLoss), false, true);
                    else if (opLoss > 0) _opPanel?.ShowDamagePopup(Mathf.Max(drain, opLoss), false, true);
                }
            }
            else
            {
                var myDamageTaken = Mathf.Max(0, prevMyHp - _myStats.hp);
                var opDamageTaken = msg.globalBoss ? (int)Math.Min(int.MaxValue, ownBossDamage) : Mathf.Max(0, prevOpHp - _opStats.hp);
                if (myDamageTaken > 0 && _myPanel != null)
                    _myPanel.ShowDamagePopup(myDamageTaken, msg.critTriggered && opDamageTaken == 0);
                if (opDamageTaken > 0 && _opPanel != null)
                    _opPanel.ShowDamagePopup(opDamageTaken, msg.critTriggered && myDamageTaken == 0);
            }

            // Heal / mana gain popups (net positive). Для способностей стоимость маны
            // вычитается до каскадов — возвращаем её в расчёт, иначе «полученная» мана пропадает.
            var myHeal = Mathf.Max(0, _myStats.hp - prevMyHp);
            var opHeal = Mathf.Max(0, _opStats.hp - prevOpHp);
            var myManaSpent = AbilityManaSpentForUser(msg, _myUserId);
            var opManaSpent = AbilityManaSpentForUser(msg, _opUserId);
            var myManaGain = Mathf.Max(0, (_myStats.mana - prevMyMana) + myManaSpent);
            var opManaGain = Mathf.Max(0, (_opStats.mana - prevOpMana) + opManaSpent);
            _myPanel?.ShowGainPopups(myHeal, myManaGain);
            _opPanel?.ShowGainPopups(opHeal, opManaGain);

            if (_myStats.hp < prevMyHp || _opStats.hp < prevOpHp)
            {
                if (msg.critTriggered) PlaySfx(sfxDamageCrit);
                else                   PlaySfx(sfxDamageHit);
            }
            if (msg.extraTurn)
            {
                PlaySfx(sfxExtraTurn);
                _boardView?.ShowCenterAnnouncement("Дополнительный ход\nза 5+ камней", new Color(0.35f, 1f, 0.35f), 2f);
            }
            }

            ApplyTurnDeadlineFromBoardSync(msg);

            if (presentAction && !msg.globalBoss && !_isFriendlyMatch) TryReportAchievementsFromBoardSync(msg, prevMyHp, prevOpHp);
            if (petardPresented && _abilityFx != null) yield return _abilityFx.WaitForImpact();
            // A lethal free boss ability has no board move. Let its impact remain visible
            // before the queued outcome modal replaces combat presentation.
            if (!silent && msg.actionType == 0 && HasBossAbilityAction(msg))
                yield return new WaitForSecondsRealtime(BossAbilityPresentationDuration(msg));

            _hud?.SetRoundNumber(msg.roundNumber);
            if (silent && msg.actionType == 0) CompleteNetworkCheckpoint();
            bool keepTurnWithoutTimerReset = (msg.actionType == 4 || msg.actionType == 5 || msg.actionType == 6 || KeepsBossTurnWithoutTimerReset(msg))
                                             && ((msg.activeUserId == _myUserId) == _isMyTurn);
            if (keepTurnWithoutTimerReset)
            {
                _inputBlocked = !_isMyTurn;
                RefreshAbilityUi(_isMyTurn, _gameEnded);
                if (_useLocalBotSimulation && !_isMyTurn && !_gameEnded)
                {
                    if (_botTurnRoutine != null) StopCoroutine(_botTurnRoutine);
                    _botTurnRoutine = StartCoroutine(BotTurnRoutine());
                }
                _remoteSyncRoutine = null;
                TryStartNextBoardSync();
                yield break;
            }

            bool isMyTurnNow = msg.activeUserId == _myUserId;
            if (isMyTurnNow) BeginMyTurn();
            else             BeginOpponentTurn();

            // Онлайн PVP и PVE: сервер ждёт OP 17 после анимаций. Активный игрок шлёт при своём ходе;
            // в PVE/арене против zz-bot- владелец шлёт OP 17, когда ход у бота (как в соло PvE).
            if (_turnEndsAtUnixMs <= 0 && !_gameEnded && (_mineTurnId == null || _pendingBoardSyncs.Count == 0 && !_pendingGameOver))
            {
                if (isMyTurnNow)
                    SendTurnInputReadyToServerFireAndForget();
                else if (_isSoloBotMode || _opponentIsServerBot)
                    SendTurnInputReadyToServerFireAndForget();
            }

            _remoteSyncRoutine = null;
            TryStartNextBoardSync();
        }

        private static bool BoardArraysEqual(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static float ServerEffectMultiplier(float value)=>value>0?Mathf.Clamp(value,.1f,3f):1;

        private IEnumerator BotTurnRoutine()
        {
            _botTurnRoutine = null;
            yield return new WaitForSeconds(UnityEngine.Random.Range(0.85f, 1.45f));
            if (_gameEnded || !_isSoloBotMode || _isMyTurn) yield break;

            var action = BuildBotAction();
            if (action == null)
            {
                AdvanceTurnWithoutAction(_opUserId);
                yield break;
            }

            HandleLocalActionRequest(action, _opUserId);
        }

        private M3ActionRequest BuildBotAction()
        {
            var availableAbilities = new List<AbilityType>(5);
            if (CanUseAbility(_opStats, AbilityType.Petard)) availableAbilities.Add(AbilityType.Petard);
            if (CanUseAbility(_opStats, AbilityType.Cross)) availableAbilities.Add(AbilityType.Cross);
            if (CanUseAbility(_opStats, AbilityType.Square)) availableAbilities.Add(AbilityType.Square);
            if (CanUseAbility(_opStats, AbilityType.Shield)) availableAbilities.Add(AbilityType.Shield);
            if (CanUseAbility(_opStats, AbilityType.Fury))   availableAbilities.Add(AbilityType.Fury);

            if (availableAbilities.Count > 0 && _botRandom.NextDouble() < 0.35d)
            {
                var ability = availableAbilities[_botRandom.Next(availableAbilities.Count)];
                return ability switch
                {
                    AbilityType.Petard => new M3ActionRequest
                    {
                        actionType = 4, fromX = -1, fromY = -1, toX = -1, toY = -1, cx = -1, cy = -1,
                    },
                    AbilityType.Cross => new M3ActionRequest
                    {
                        actionType = 2, fromX = -1, fromY = -1, toX = -1, toY = -1,
                        cx = _botRandom.Next(0, Match3BoardLogic.Size),
                        cy = _botRandom.Next(0, Match3BoardLogic.Size),
                    },
                    AbilityType.Square => new M3ActionRequest
                    {
                        actionType = 3, fromX = -1, fromY = -1, toX = -1, toY = -1,
                        cx = _botRandom.Next(0, Match3BoardLogic.Size),
                        cy = _botRandom.Next(0, Match3BoardLogic.Size),
                    },
                    AbilityType.Shield => new M3ActionRequest
                    {
                        actionType = 5, fromX = -1, fromY = -1, toX = -1, toY = -1, cx = -1, cy = -1,
                    },
                    _ => new M3ActionRequest
                    {
                        actionType = 6, fromX = -1, fromY = -1, toX = -1, toY = -1, cx = -1, cy = -1,
                    },
                };
            }

            var swaps = EnumerateValidSwaps();
            if (swaps.Count == 0) return null;
            var pick = swaps[_botRandom.Next(swaps.Count)];
            return new M3ActionRequest
            {
                actionType = 1,
                fromX = pick.fromX,
                fromY = pick.fromY,
                toX = pick.toX,
                toY = pick.toY,
                cx = -1,
                cy = -1,
            };
        }

        private List<(int fromX, int fromY, int toX, int toY)> EnumerateValidSwaps()
        {
            var list = new List<(int fromX, int fromY, int toX, int toY)>();
            var snapshot = _board.ToArray();
            for (var y = 0; y < Match3BoardLogic.Size; y++)
            {
                for (var x = 0; x < Match3BoardLogic.Size; x++)
                {
                    if (x + 1 < Match3BoardLogic.Size && IsSwapValid(snapshot, x, y, x + 1, y))
                        list.Add((x, y, x + 1, y));
                    if (y + 1 < Match3BoardLogic.Size && IsSwapValid(snapshot, x, y, x, y + 1))
                        list.Add((x, y, x, y + 1));
                }
            }
            return list;
        }

        private bool IsSwapValid(int[] boardArray, int x1, int y1, int x2, int y2)
        {
            var sim = new Match3BoardLogic();
            sim.FromArray(boardArray);
            return sim.TrySwap(x1, y1, x2, y2, out _);
        }

        private void HandleLocalActionRequest(M3ActionRequest req, string actorId)
        {
            if (!_isSoloBotMode || _gameEnded || req == null) return;
            if (!_hasInitialBoardSync) return;
            if (!string.Equals(actorId, _myUserId, StringComparison.Ordinal) &&
                !string.Equals(actorId, _opUserId, StringComparison.Ordinal))
                return;
            if (!string.Equals(actorId, GetActiveUserId(), StringComparison.Ordinal)) return;

            var actorStats = string.Equals(actorId, _myUserId, StringComparison.Ordinal) ? _myStats : _opStats;
            var oppStats = ReferenceEquals(actorStats, _myStats) ? _opStats : _myStats;
            if (!ValidateLocalAction(req, actorStats)) return;
            var beforeBoard = _board.ToArray();
            var simBoard = new Match3BoardLogic();
            simBoard.FromArray(beforeBoard);

            var msg = new M3BoardSyncMsg();
            msg.actionType = req.actionType;
            msg.fromX = req.fromX;
            msg.fromY = req.fromY;
            msg.toX = req.toX;
            msg.toY = req.toY;
            msg.abilityX = req.cx;
            msg.abilityY = req.cy;

            bool keepTurn;
            bool extraTurn;
            var actionApplied = ResolveLocalAction(simBoard, req, actorStats, oppStats, msg, out extraTurn, out keepTurn, actorId);
            if (!actionApplied)
            {
                if (string.Equals(actorId, _myUserId, StringComparison.Ordinal))
                {
                    _inputBlocked = false;
                    RefreshAbilityUi(_isMyTurn, _gameEnded);
                }
                return;
            }

            if (actorStats.hp <= 0 || oppStats.hp <= 0)
            {
                var winnerUserId = actorStats.hp > 0 ? actorId : OpponentOf(actorId);
                _gameEnded = true;
                msg.actionActorUserId = actorId;
                msg.activeUserId = winnerUserId;
                FillSyncStats(msg);
                StampLocalBoardSyncTurnDeadline(msg, false, req);
                msg.board = simBoard.ToArray();
                OnBoardSyncReceived(msg);
                ShowGameOver(string.Equals(winnerUserId, _myUserId, StringComparison.Ordinal));
                return;
            }

            if (!keepTurn)
            {
                if (!extraTurn)
                {
                    // Серия «3 хода подряд» сбрасывается при передаче хода сопернику.
                    if (string.Equals(actorId, _myUserId, StringComparison.Ordinal))
                        AchievementTracker.ClearFivePlusStreak();
                    SwitchActiveUser();
                    TickEndOfTurnForActive();
                }
                // Доп. ход (5+): как на сервере — активный игрок прежний, баффы/КД этого хода не «дотикаются» здесь.
            }

            msg.extraTurn = extraTurn;
            msg.actionActorUserId = actorId;
            msg.activeUserId = GetActiveUserId();
            msg.board = simBoard.ToArray();
            FillSyncStats(msg);
            StampLocalBoardSyncTurnDeadline(msg, keepTurn, req);
            OnBoardSyncReceived(msg);
        }

        private bool ValidateLocalAction(M3ActionRequest req, PlayerStats actorStats)
        {
            if (req.actionType == 1)
            {
                if (!InBounds(req.fromX, req.fromY) || !InBounds(req.toX, req.toY)) return false;
                return Mathf.Abs(req.fromX - req.toX) + Mathf.Abs(req.fromY - req.toY) == 1;
            }

            if (req.actionType == 2)
            {
                return InBounds(req.cx, req.cy) &&
                       actorStats.mana >= GetCrossAbilityCost() &&
                       actorStats.crossCooldown <= 0;
            }
            if (req.actionType == 3)
            {
                return InBounds(req.cx, req.cy) &&
                       actorStats.mana >= GetSquareAbilityCost() &&
                       actorStats.squareCooldown <= 0;
            }
            if (req.actionType == 4)
            {
                return actorStats.mana >= GetPetardAbilityCost() &&
                       actorStats.petardCooldown <= 0;
            }
            if (req.actionType == 5)
            {
                return actorStats.mana >= GetShieldAbilityCost() &&
                       actorStats.shieldCooldown <= 0;
            }
            if (req.actionType == 6)
            {
                return actorStats.mana >= GetFuryAbilityCost() &&
                       actorStats.furyCooldown <= 0;
            }
            return false;
        }

        private bool ResolveLocalAction(
            Match3BoardLogic board,
            M3ActionRequest req,
            PlayerStats actorStats,
            PlayerStats oppStats,
            M3BoardSyncMsg msg,
            out bool extraTurn,
            out bool keepTurn,
            string achievementActorId)
        {
            extraTurn = false;
            keepTurn = false;
            msg.animSteps = new List<M3AnimStep>();
            _fivePlusLinesThisAction = 0;
            _line5ThisAction = 0;
            _line6ThisAction = 0;
            _localPendingAnkhCount = 0;

            if (req.actionType == 1)
            {
                if (!board.TrySwap(req.fromX, req.fromY, req.toX, req.toY, out var initialMatches))
                    return false;

                _localActionOutgoingFlat = 0;
                if (initialMatches != null && initialMatches.Count > 0)
                {
                    extraTurn = ApplyMatchEffects(board, actorStats, oppStats, initialMatches, extraTurn);
                    board.ClearMatchedCells(initialMatches);
                    msg.animSteps.Add(new M3AnimStep { phase = 1, board = board.ToArray() });
                }

                ResolveCascades(board, actorStats, oppStats, msg, ref extraTurn);
                FlushLocalOutgoingDamage(board, actorStats, oppStats);
                ApplyPendingLocalAnkhHeal(actorStats);
                NotifyLineAndStreakAchievementsIfEligible(achievementActorId);
                NotifyDoubleFiveAchievementIfEligible(achievementActorId);
                return true;
            }

            if (req.actionType == 2 || req.actionType == 3 || req.actionType == 4 || req.actionType == 5 || req.actionType == 6)
            {
                SpendAbility(actorStats, req.actionType);

                if (req.actionType == 4)
                {
                    var crit = DealDamage(board, actorStats, oppStats, PetardDamage);
                    if (crit && _boardView != null) _boardView.ShowCenterAnnouncement("Критический урон!", new Color(1f, 0.8f, 0.25f), 1.3f);
                    keepTurn = true;
                    // Ярость/петарда/щит не считаются ходом для dnn.triple_extra (сервер так же).
                    return true;
                }

                if (req.actionType == 5)
                {
                    ApplyShield(actorStats);
                    if (_boardView != null) _boardView.ShowCenterAnnouncement("Щит", new Color(0.65f, 0.85f, 1f), 1.2f);
                    keepTurn = true;
                    return true;
                }

                if (req.actionType == 6)
                {
                    ApplyFury(actorStats, board);
                    keepTurn = true;
                    if (_boardView != null) _boardView.ShowCenterAnnouncement("Ярость", new Color(1f, 0.55f, 0.25f), 1.2f);
                    return true;
                }

                _localActionOutgoingFlat = 0;
                ApplyAbilityRewards(board, req.actionType, req.cx, req.cy, actorStats, oppStats);
                var ability = req.actionType == 2 ? AbilityType.Cross : AbilityType.Square;
                board.ApplyAbility(ability, req.cx, req.cy);
                msg.animSteps.Add(new M3AnimStep { phase = 1, board = board.ToArray() });
                ResolveCascades(board, actorStats, oppStats, msg, ref extraTurn);
                FlushLocalOutgoingDamage(board, actorStats, oppStats);
                ApplyPendingLocalAnkhHeal(actorStats);
                NotifyLineAndStreakAchievementsIfEligible(achievementActorId);
                NotifyDoubleFiveAchievementIfEligible(achievementActorId);
                return true;
            }

            return false;
        }

        private void NotifyDoubleFiveAchievementIfEligible(string achievementActorId)
        {
            if (string.IsNullOrEmpty(achievementActorId) || string.IsNullOrEmpty(_myUserId))
                return;
            if (!string.Equals(achievementActorId, _myUserId, StringComparison.Ordinal))
                return;
            if (_fivePlusLinesThisAction < 2)
                return;
            AchievementTracker.NotifyDoubleFivePlusLinesSameTurn();
        }

        private void NotifyLineAndStreakAchievementsIfEligible(string achievementActorId)
        {
            if (string.IsNullOrEmpty(achievementActorId) || string.IsNullOrEmpty(_myUserId))
                return;
            if (!string.Equals(achievementActorId, _myUserId, StringComparison.Ordinal))
                return;

            if (_line5ThisAction > 0 || _line6ThisAction > 0)
                AchievementTracker.NotifyLineMatches(_line5ThisAction, _line6ThisAction);

            AchievementTracker.NotifyConsecutiveOwnTurn();
        }

        private void ResolveCascades(Match3BoardLogic board, PlayerStats actorStats, PlayerStats oppStats, M3BoardSyncMsg msg, ref bool extraTurn)
        {
            while (true)
            {
                var cascade = board.ApplyGravityAndRefill();
                msg.animSteps.Add(new M3AnimStep { phase = 2, board = board.ToArray() });
                if (cascade == null || cascade.Count == 0) break;

                extraTurn = ApplyMatchEffects(board, actorStats, oppStats, cascade, extraTurn);
                board.ClearMatchedCells(cascade);
                msg.animSteps.Add(new M3AnimStep { phase = 1, board = board.ToArray() });
            }
        }

        private bool ApplyMatchEffects(Match3BoardLogic board, PlayerStats actorStats, PlayerStats oppStats, List<MatchResult> matches, bool extraTurn)
        {
            foreach (var match in matches)
            {
                if (match.count >= 5)
                {
                    extraTurn = true;
                    _fivePlusLinesThisAction++;
                    _line5ThisAction++;
                }
                if (match.count >= 6)
                    _line6ThisAction++;
                if (match.type == PieceType.GemRed || match.type == PieceType.GemYellow || match.type == PieceType.GemGreen)
                {
                    actorStats.mana = Mathf.Min(EffectiveMaxMana(), actorStats.mana + GetManaByGemType(match.type) * match.count);
                }
                else if (match.type == PieceType.Skull)
                {
                    _localActionOutgoingFlat += SkullDamage * match.count;
                }
                else if (match.type == PieceType.Ankh)
                {
                    _localPendingAnkhCount += match.count;
                    if (HasAffix("mana_vampire") && oppStats != null)
                        oppStats.mana = Mathf.Min(EffectiveMaxMana(), oppStats.mana + GetManaByGemType(PieceType.GemYellow) * match.count);
                }
            }

            return extraTurn;
        }

        private void ApplyAbilityRewards(Match3BoardLogic board, int actionType, int cx, int cy, PlayerStats actorStats, PlayerStats oppStats)
        {
            var skulls = 0;
            var cells = CollectAbilityCells(actionType, cx, cy);
            foreach (var (x, y) in cells)
            {
                var type = board[x, y];
                if (type == PieceType.GemRed || type == PieceType.GemYellow || type == PieceType.GemGreen)
                    actorStats.mana = Mathf.Min(EffectiveMaxMana(), actorStats.mana + GetManaByGemType(type));
                else if (type == PieceType.Ankh)
                {
                    _localPendingAnkhCount++;
                    if (HasAffix("mana_vampire") && oppStats != null)
                        oppStats.mana = Mathf.Min(EffectiveMaxMana(), oppStats.mana + GetManaByGemType(PieceType.GemYellow));
                }
                else if (type == PieceType.Skull)
                    skulls++;
            }

            _localActionOutgoingFlat += AbilityBaseDamage + SkullDamage * skulls;
        }

        private bool UseFullHealBonusForLocalSim() => _isSoloBotMode || _pvpProQueue;

        private int GetHealFlatBonusForTurn(PlayerStats s, bool fullHealBonus)
        {
            if (s == null) return 0;
            var shield = GetShieldHealBonus(s);
            if (!fullHealBonus) return shield;
            return Mathf.Max(0, s.baseHeal) + shield;
        }

        private void ApplyPendingLocalAnkhHeal(PlayerStats actor)
        {
            if (actor == null || _localPendingAnkhCount <= 0) return;
            var add = AnkhHeal * _localPendingAnkhCount + GetHealFlatBonusForTurn(actor, UseFullHealBonusForLocalSim());
            actor.hp = Mathf.Min(EffectiveMaxHp(actor), actor.hp + add);
            _localPendingAnkhCount = 0;
        }

        private void FlushLocalOutgoingDamage(Match3BoardLogic board, PlayerStats actorStats, PlayerStats oppStats)
        {
            if (_localActionOutgoingFlat <= 0) return;
            var flat = _localActionOutgoingFlat;
            _localActionOutgoingFlat = 0;
            var crit = DealDamage(board, actorStats, oppStats, flat);
            if (crit && _boardView != null) _boardView.ShowCenterAnnouncement("Критический урон!", new Color(1f, 0.8f, 0.25f), 1.3f);
        }

        private List<(int x, int y)> CollectAbilityCells(int actionType, int cx, int cy)
        {
            var cells = new List<(int x, int y)>(12);
            var used = new HashSet<int>();
            void Add(int x, int y)
            {
                if (!InBounds(x, y)) return;
                var key = y * Match3BoardLogic.Size + x;
                if (!used.Add(key)) return;
                cells.Add((x, y));
            }

            if (actionType == 2)
            {
                for (var dx = -2; dx <= 2; dx++) Add(cx + dx, cy);
                for (var dy = -2; dy <= 2; dy++) Add(cx, cy + dy);
            }
            else if (actionType == 3)
            {
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                        Add(cx + dx, cy + dy);
            }
            else if (actionType == 4)
            {
                Add(cx, cy);
            }
            return cells;
        }

        private int GetManaByGemType(PieceType type)
        {
            var index = (int)type - (int)PieceType.GemRed;
            if (_combatRules?.GEM_MANA is {Length: 3} mana && index >= 0 && index < mana.Length)
                return mana[index];
            return type switch
            {
                PieceType.GemRed => 5,
                PieceType.GemYellow => 3,
                PieceType.GemGreen => 1,
                _ => 0,
            };
        }

        private bool CanUseAbility(PlayerStats stats, AbilityType ability)
        {
            return ability switch
            {
                AbilityType.Petard => stats.mana >= GetPetardAbilityCost() && stats.petardCooldown <= 0,
                AbilityType.Cross => stats.mana >= GetCrossAbilityCost() && stats.crossCooldown <= 0,
                AbilityType.Square => stats.mana >= GetSquareAbilityCost() && stats.squareCooldown <= 0,
                AbilityType.Shield => !_pvpRaceQueue && stats.mana >= GetShieldAbilityCost() && stats.shieldCooldown <= 0,
                AbilityType.Fury => !_pvpRaceQueue && stats.mana >= GetFuryAbilityCost() && stats.furyCooldown <= 0,
                _ => false,
            };
        }

        private static bool InBounds(int x, int y)
        {
            return x >= 0 && x < Match3BoardLogic.Size && y >= 0 && y < Match3BoardLogic.Size;
        }

        private void SpendAbility(PlayerStats stats, int actionType)
        {
            if (actionType == 2)
            {
                stats.mana = Mathf.Max(0, stats.mana - GetAbilityCostByActionType(actionType));
                stats.crossCooldown = CrossCooldownTurns;
            }
            else if (actionType == 3)
            {
                stats.mana = Mathf.Max(0, stats.mana - GetAbilityCostByActionType(actionType));
                stats.squareCooldown = SquareCooldownTurns;
            }
            else if (actionType == 4)
            {
                stats.mana = Mathf.Max(0, stats.mana - GetAbilityCostByActionType(actionType));
                stats.petardCooldown = PetardCooldownTurns;
            }
            else if (actionType == 5)
            {
                stats.mana = Mathf.Max(0, stats.mana - GetAbilityCostByActionType(actionType));
                stats.shieldCooldown = ShieldCooldownTurns;
            }
            else if (actionType == 6)
            {
                stats.mana = Mathf.Max(0, stats.mana - GetAbilityCostByActionType(actionType));
                stats.furyCooldown = FuryCooldownTurns;
            }
        }

        private void TickEndOfTurnForActive()
        {
            var active = GetActiveStats();
            if (active == null) return;
            if (active.crossCooldown > 0) active.crossCooldown--;
            if (active.squareCooldown > 0) active.squareCooldown--;
            if (active.petardCooldown > 0) active.petardCooldown--;
            if (active.shieldCooldown > 0) active.shieldCooldown--;
            if (active.furyCooldown > 0) active.furyCooldown--;
            TickBuffDurations(active);
            RecalcDerivedBuffs(active);
        }

        private void FillSyncStats(M3BoardSyncMsg msg)
        {
            var ids = GetSortedIds();
            if (ids.Count < 2)
            {
                msg.aHp = _myStats.hp;
                msg.aMaxHp = EffectiveMaxHp(_myStats);
                msg.aMana = _myStats.mana;
                msg.aCrossCd = _myStats.crossCooldown;
                msg.aSquareCd = _myStats.squareCooldown;
                msg.aPetardCd = _myStats.petardCooldown;
                msg.aShieldCd = _myStats.shieldCooldown;
                msg.aFuryCd = _myStats.furyCooldown;
                msg.aBaseDamage = _myStats.baseDamage;
                msg.aBaseArmor = _myStats.baseArmor;
                msg.aBaseCrit = _myStats.baseCrit;
                msg.aBaseHeal = _myStats.baseHeal;
                msg.aShieldT1 = _myStats.shieldT1;
                msg.aShieldT2 = _myStats.shieldT2;
                msg.aShieldT3 = _myStats.shieldT3;
                msg.aFuryTurns = _myStats.furyTurnsRemaining;
                msg.aFuryBonus = _myStats.furyDamageBonus;
                msg.bHp = _opStats.hp;
                msg.bMaxHp = EffectiveMaxHp(_opStats);
                msg.bMana = _opStats.mana;
                msg.bCrossCd = _opStats.crossCooldown;
                msg.bSquareCd = _opStats.squareCooldown;
                msg.bPetardCd = _opStats.petardCooldown;
                msg.bShieldCd = _opStats.shieldCooldown;
                msg.bFuryCd = _opStats.furyCooldown;
                msg.bBaseDamage = _opStats.baseDamage;
                msg.bBaseArmor = _opStats.baseArmor;
                msg.bBaseCrit = _opStats.baseCrit;
                msg.bBaseHeal = _opStats.baseHeal;
                msg.bShieldT1 = _opStats.shieldT1;
                msg.bShieldT2 = _opStats.shieldT2;
                msg.bShieldT3 = _opStats.shieldT3;
                msg.bFuryTurns = _opStats.furyTurnsRemaining;
                msg.bFuryBonus = _opStats.furyDamageBonus;
                return;
            }

            bool myFirst = string.Equals(_myUserId, ids[0], StringComparison.Ordinal);
            var first = myFirst ? _myStats : _opStats;
            var second = myFirst ? _opStats : _myStats;
            msg.aHp = first.hp;
            msg.aMaxHp = EffectiveMaxHp(first);
            msg.aMana = first.mana;
            msg.aCrossCd = first.crossCooldown;
            msg.aSquareCd = first.squareCooldown;
            msg.aPetardCd = first.petardCooldown;
            msg.aShieldCd = first.shieldCooldown;
            msg.aFuryCd = first.furyCooldown;
            msg.aBaseDamage = first.baseDamage;
            msg.aBaseArmor = first.baseArmor;
            msg.aBaseCrit = first.baseCrit;
            msg.aBaseHeal = first.baseHeal;
            msg.aShieldT1 = first.shieldT1;
            msg.aShieldT2 = first.shieldT2;
            msg.aShieldT3 = first.shieldT3;
            msg.aFuryTurns = first.furyTurnsRemaining;
            msg.aFuryBonus = first.furyDamageBonus;
            msg.bHp = second.hp;
            msg.bMaxHp = EffectiveMaxHp(second);
            msg.bMana = second.mana;
            msg.bCrossCd = second.crossCooldown;
            msg.bSquareCd = second.squareCooldown;
            msg.bPetardCd = second.petardCooldown;
            msg.bShieldCd = second.shieldCooldown;
            msg.bFuryCd = second.furyCooldown;
            msg.bBaseDamage = second.baseDamage;
            msg.bBaseArmor = second.baseArmor;
            msg.bBaseCrit = second.baseCrit;
            msg.bBaseHeal = second.baseHeal;
            msg.bShieldT1 = second.shieldT1;
            msg.bShieldT2 = second.shieldT2;
            msg.bShieldT3 = second.shieldT3;
            msg.bFuryTurns = second.furyTurnsRemaining;
            msg.bFuryBonus = second.furyDamageBonus;
        }

        private void AdvanceTurnWithoutAction(string actorId)
        {
            if (!string.Equals(actorId, GetActiveUserId(), StringComparison.Ordinal)) return;
            var actorStats = GetActiveStats();
            if (actorStats != null)
            {
                TickBuffDurations(actorStats);
                RecalcDerivedBuffs(actorStats);
            }
            if (string.Equals(actorId, _myUserId, StringComparison.Ordinal))
                AchievementTracker.ClearFivePlusStreak();
            SwitchActiveUser();
            var nextStats = GetActiveStats();
            if (nextStats != null)
            {
                if (nextStats.crossCooldown > 0) nextStats.crossCooldown--;
                if (nextStats.squareCooldown > 0) nextStats.squareCooldown--;
                if (nextStats.petardCooldown > 0) nextStats.petardCooldown--;
                if (nextStats.shieldCooldown > 0) nextStats.shieldCooldown--;
                if (nextStats.furyCooldown > 0) nextStats.furyCooldown--;
            }
            var msg = new M3BoardSyncMsg
            {
                actionType = 0,
                fromX = -1,
                fromY = -1,
                toX = -1,
                toY = -1,
                abilityX = -1,
                abilityY = -1,
                activeUserId = GetActiveUserId(),
                extraTurn = false,
                board = _board.ToArray(),
            };
            FillSyncStats(msg);
            StampLocalBoardSyncTurnDeadline(msg, false, null);
            OnBoardSyncReceived(msg);
        }

        private string GetActiveUserId() => _isMyTurn ? _myUserId : _opUserId;
        private PlayerStats GetActiveStats() => _isMyTurn ? _myStats : _opStats;
        private string OpponentOf(string userId) =>
            string.Equals(userId, _myUserId, StringComparison.Ordinal) ? _opUserId : _myUserId;

        private void SwitchActiveUser()
        {
            _isMyTurn = !_isMyTurn;
        }

        // ─── Helpers ──────────────────────────────────────────────────────────────

        private List<string> GetSortedIds()
        {
            var ids = new List<string>();
            if (!string.IsNullOrEmpty(_myUserId)) ids.Add(_myUserId);
            if (!string.IsNullOrEmpty(_opUserId)) ids.Add(_opUserId);
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        private void EnsureRaceHudApplied()
        {
            if (!_pvpRaceQueue || _raceHudApplied) return;
            _raceHudApplied = true;
            _myPanel?.SetRaceHudMode(true);
            _opPanel?.SetRaceHudMode(true);
            if (_raceMaxMana <= 0) _raceMaxMana = RaceMaxManaDefault;
            if (_raceGoalMana <= 0) _raceGoalMana = RaceGoalManaDefault;
            _myStats.maxMana = _raceMaxMana;
            _opStats.maxMana = _raceMaxMana;
            _myPanel?.SetRaceGoalMana(_raceGoalMana);
            _opPanel?.SetRaceGoalMana(_raceGoalMana);
            _hud?.SetRaceGoalBanner(true, $"Цель: {_raceGoalMana} маны");
        }

        private void RefreshRaceInfoBanners(string activeUserId)
        {
            if (!_pvpRaceQueue || _hud == null) return;

            if (!string.IsNullOrEmpty(_raceLastTurnUserId))
            {
                var mine = string.Equals(_raceLastTurnUserId, _myUserId, StringComparison.Ordinal);
                _hud.SetRaceLastTurnBanner(true, mine
                    ? "Последний ход! Соперник достиг цели."
                    : "Последний ход соперника!");
            }
            else
                _hud.SetRaceLastTurnBanner(false, null);

            var every = Mathf.Max(1, _raceManaBonusEvery);
            var activeIsMe = !string.IsNullOrEmpty(activeUserId)
                && string.Equals(activeUserId, _myUserId, StringComparison.Ordinal);
            var actions = activeIsMe ? _myRaceActions : _opRaceActions;
            // Бонус действует на текущем ходе игрока: floor((actions+1)/every) в серверной логике хода.
            // После записанных actions бонус уже «включён», когда actions >= every.
            var bonus = actions / every;
            if (bonus > 0)
                _hud.SetRaceManaBonusBanner(true, _raceBombTurnBonus
                    ? $"+{bonus} к мане с камней и списанию за бомбу"
                    : $"+{bonus} к мане с камней");
            else
                _hud.SetRaceManaBonusBanner(false, null);
        }

        private int EffectiveMaxMana()
            => _pvpRaceQueue ? Mathf.Max(1, _raceMaxMana) : MaxMana;

        private void RefreshAbilityUi(bool isMyTurn, bool gameEnded)
        {
            RefreshTestBoostButton();
            isMyTurn = isMyTurn && CanSendGameplayInput;
            if (!isMyTurn || gameEnded || _inputBlocked) ClearAbilityAim();
            _abilityPanel?.Refresh(
                _myStats,
                isMyTurn,
                gameEnded,
                GetCrossAbilityCost(),
                GetSquareAbilityCost(),
                GetPetardAbilityCost(),
                GetShieldAbilityCost(),
                GetFuryAbilityCost(),
                _pvpRaceQueue,
                _pvpRaceQueue ? _myStats.racePetardBank : -1);
        }

        private void RefreshTestBoostButton()
        {
            if (_hud == null) return;
            var visible = CanShowTestBoost();
            _hud.SetTestBoostButton(visible, visible && CanSendGameplayInput, RequestTestBoost);
        }

        private bool CanShowTestBoost() => _canUseTestBoost && _hasCheatRowsAccess &&
            _cheatRowsOverlayView != null && _cheatRowsOverlayView.IsVisible &&
            _hasInitialBoardSync && !_useLocalBotSimulation && !_matchRevealPending && !_gameEnded && !_pendingGameOver;

        private void RefreshStatsUI()
        {
            EnsureRaceHudApplied();
            var maxMana = EffectiveMaxMana();
            if (_pvpRaceQueue && _raceGoalMana > 0)
            {
                _myPanel?.SetRaceGoalMana(_raceGoalMana);
                _opPanel?.SetRaceGoalMana(_raceGoalMana);
                _hud?.SetRaceGoalBanner(true, $"Цель: {_raceGoalMana} маны");
            }
            _myPanel?.UpdateStats(_myStats.hp, EffectiveMaxHp(_myStats), _myStats.mana, maxMana);
            _opPanel?.UpdateStats(_opStats.hp, EffectiveMaxHp(_opStats), _opStats.mana, maxMana);
            _myPanel?.SetConsumableVisual(_myStats.consumableId);_opPanel?.SetConsumableVisual(_opStats.consumableId);
            Match3ConsumableBountyBadge.Ensure(_myPanel)?.Bind(_consumableBountyEndsAt,_consumableServerNow,_consumableBountyMultiplier);
            RefreshAvatarLevelUI();
            if (!_pvpRaceQueue)
                RefreshCombatStatsUI();
        }

        private void RefreshAvatarLevelUI()
        {
            if (_myPanel != null)
                _myPanel.UpdateAvatarLevel(ResolveMyAvatarLevel());
            if (_opPanel != null)
                _opPanel.UpdateAvatarLevel(ResolveOpAvatarLevel());
            ApplyExpeditionPortraits();
        }

        private void ApplyExpeditionPortraits()
        {
#if UNITY_EDITOR
            if (_offlinePresentationQa) return; // The disposable fixture pins a shipped portrait; it never fakes account gender/cosmetics.
#endif
            if (_expeditionHeroPortrait == null)
                _expeditionHeroPortrait = Resources.Load<Sprite>("Expedition/Art/hero");
            if (_myPanel != null && _myPanel.avatarImage != null && _expeditionHeroPortrait != null)
            {
                _myPanel.avatarImage.sprite = _expeditionHeroPortrait;
                Project.Character.UI.CharacterAppearanceImage.Bind(_myPanel.avatarImage);
                ExpeditionBattlePortrait.MarkLocalPlayer(_myPanel.avatarImage);
                _myPanel.avatarImage.color = Color.white;
                if (_myPanel.avatarPlaceholderText != null) _myPanel.avatarPlaceholderText.gameObject.SetActive(false);
            }
            if (_opPanel == null || _opPanel.avatarImage == null) return;
            ExpeditionBattleLayout.SetMineDifficulty(_opPanel, _isSoloBotMode && !_isGlobalBoss ? GetActiveMineDifficultyForRewardIcons() : null);
            if (_isGlobalBoss)
            {
                var bossArt = Resources.Load<Sprite>(GlobalBossService.Art);
                if (bossArt != null) { _opPanel.avatarImage.sprite = bossArt; ExpeditionBattlePortrait.MarkFullBody(_opPanel.avatarImage, .62f); }
                _opPanel.avatarImage.color = Color.white;
                if (_opPanel.avatarPlaceholderText != null) _opPanel.avatarPlaceholderText.gameObject.SetActive(false);
                return;
            }
            var monster = _isSoloBotMode && presentationMonsterCatalog != null
                ? presentationMonsterCatalog.GetByFloor(Mathf.Clamp(_activePveBotFloor, 1, 12)) : null;
            var portrait = _isSoloBotMode ? (monster != null ? monster.Icon : null) : _remoteAppearance?.Body(_expeditionHeroPortrait) ?? _expeditionHeroPortrait;
            if (portrait == null) return;
            _opPanel.avatarImage.sprite = portrait;
            if (!_isSoloBotMode)
            {
                ExpeditionBattlePortrait.MarkRemotePlayer(_opPanel.avatarImage, _remoteAppearance?.Avatar());
            }
            else if (monster != null && monster.Avatar != null)
                ExpeditionBattlePortrait.MarkAvatar(_opPanel.avatarImage, monster.Avatar);
            else if (monster != null && (monster.Floor == 1 || monster.Floor == 2 || monster.Floor == 4))
                ExpeditionBattlePortrait.MarkFullBody(_opPanel.avatarImage, monster.Floor == 4 ? .5f : .6f);
            _opPanel.avatarImage.color = Color.white;
            if (_opPanel.avatarPlaceholderText != null) _opPanel.avatarPlaceholderText.gameObject.SetActive(false);
        }

        private int ResolveMyAvatarLevel()
        {
            if (_myProgressionLevel > 0) return _myProgressionLevel;
            if (_pveProgress != null && _pveProgress.level > 0) return Mathf.Max(1, _pveProgress.level);
            var fromStats = EstimateCharacterLevelFromStats(_myStats);
            return fromStats > 0 ? fromStats : -1;
        }

        private int ResolveOpAvatarLevel()
        {
            if (_isGlobalBoss) return -1;
            if (_opProgressionLevel > 0) return _opProgressionLevel;
            if (_isSoloBotMode) return Mathf.Max(1, _activePveBotFloor);
            var fromStats = EstimateCharacterLevelFromStats(_opStats);
            return fromStats > 0 ? fromStats : -1;
        }

        private static int EstimateCharacterLevelFromStats(PlayerStats stats)
        {
            if (stats == null) return -1;
            if (stats.maxHp > 150)
            {
                var bonusLevels = (stats.maxHp - 150) / 30;
                if (bonusLevels >= 0) return bonusLevels + 1;
            }
            if (stats.baseDamage > 0) return stats.baseDamage + 1;
            if (stats.maxHp >= 150) return 1;
            return -1;
        }

        private async Task LoadMyProgressionLevelAsync(CancellationToken ct)
        {
            try
            {
                if (_pveProgress != null && _pveProgress.level > 0)
                {
                    _myProgressionLevel = Mathf.Max(1, _pveProgress.level);
                    MainThreadDispatcher.Enqueue(RefreshAvatarLevelUI);
                    return;
                }

                var profile = await CharacterProfileService.GetAsync(ct).ConfigureAwait(false);
                if (profile != null && profile.ok && profile.progression != null)
                {
                    _myProgressionLevel = Mathf.Max(1, profile.progression.level);
                    MainThreadDispatcher.Enqueue(RefreshAvatarLevelUI);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Debug.LogWarning("[Match3] Не удалось загрузить уровень игрока: " + e.Message);
            }
        }

        private void RefreshCombatStatsUI()
        {
            if (_myPanel != null)
            {
                var myFury = _myStats.furyTurnsRemaining > 0;
                var dmg = Mathf.FloorToInt((Mathf.Max(0, _myStats.baseDamage) + (myFury ? Mathf.Max(0, _myStats.furyDamageBonus) : 0))*_myStats.damageMultiplier+.5f);
                var armor = Mathf.FloorToInt((Mathf.Max(0, _myStats.baseArmor) + GetShieldArmor(_myStats))*_myStats.armorMultiplier+.5f);
                var crit = Mathf.Max(0f, _myStats.baseCrit) + (myFury ? FuryCritChance : 0f)+_myStats.consumableCritAdd;
                _myPanel.UpdateCombatStats(dmg, armor, Mathf.FloorToInt(GetTotalHealBonus(_myStats)*_myStats.healingMultiplier), Mathf.Clamp01(crit) * 100f);
                _myPanel.UpdateBuffState(GetShieldStacks(_myStats), Mathf.Max(_myStats.shieldT1, Mathf.Max(_myStats.shieldT2, _myStats.shieldT3)));
                _myPanel.SetFuryVisual(myFury);
            }

            if (_opPanel != null)
            {
                var opFury = _opStats.furyTurnsRemaining > 0;
                var dmg = Mathf.FloorToInt((Mathf.Max(0, _opStats.baseDamage) + (opFury ? Mathf.Max(0, _opStats.furyDamageBonus) : 0))*_opStats.damageMultiplier+.5f);
                var armor = Mathf.FloorToInt((Mathf.Max(0, _opStats.baseArmor) + GetShieldArmor(_opStats))*_opStats.armorMultiplier+.5f);
                var crit = Mathf.Max(0f, _opStats.baseCrit) + (opFury ? FuryCritChance : 0f)+_opStats.consumableCritAdd;
                _opPanel.UpdateCombatStats(dmg, armor, Mathf.FloorToInt(GetTotalHealBonus(_opStats)*_opStats.healingMultiplier), Mathf.Clamp01(crit) * 100f, !_isGlobalBoss);
                _opPanel.UpdateBuffState(GetShieldStacks(_opStats), Mathf.Max(_opStats.shieldT1, Mathf.Max(_opStats.shieldT2, _opStats.shieldT3)));
                _opPanel.SetFuryVisual(opFury);
            }
        }

        private static int EffectiveMaxHp(PlayerStats s) => s != null && s.maxHp > 0 ? s.maxHp : MaxHp;

        private static int GetShieldStacks(PlayerStats s)
        {
            if (s == null) return 0;
            var c = 0;
            if (s.shieldT1 > 0) c++;
            if (s.shieldT2 > 0) c++;
            if (s.shieldT3 > 0) c++;
            return c;
        }

        private static int CountSkulls(Match3BoardLogic board)
        {
            if (board == null) return 0;
            var skulls = 0;
            for (var y = 0; y < Match3BoardLogic.Size; y++)
            for (var x = 0; x < Match3BoardLogic.Size; x++)
                if (board[x, y] == PieceType.Skull) skulls++;
            return skulls;
        }

        private int GetShieldArmor(PlayerStats s) => GetShieldStacks(s) * ShieldArmorPerStack;
        private int GetShieldHealBonus(PlayerStats s) => GetShieldStacks(s) * ShieldHealPerStack;

        private int GetTotalHealBonus(PlayerStats s)
        {
            if (s == null) return 0;
            return Mathf.Max(0, s.baseHeal) + GetShieldHealBonus(s);
        }

        private static void RecalcDerivedBuffs(PlayerStats s)
        {
            if (s == null) return;
            if (s.shieldT1 < 0) s.shieldT1 = 0;
            if (s.shieldT2 < 0) s.shieldT2 = 0;
            if (s.shieldT3 < 0) s.shieldT3 = 0;
            if (s.furyTurnsRemaining < 0) s.furyTurnsRemaining = 0;
            if (s.furyTurnsRemaining == 0) s.furyDamageBonus = 0;
        }

        private static void TickBuffDurations(PlayerStats s)
        {
            if (s == null) return;
            if (s.shieldT1 > 0) s.shieldT1--;
            if (s.shieldT2 > 0) s.shieldT2--;
            if (s.shieldT3 > 0) s.shieldT3--;
            if (s.furyTurnsRemaining > 0) s.furyTurnsRemaining--;
            if (s.furyTurnsRemaining <= 0)
            {
                s.furyTurnsRemaining = 0;
                s.furyDamageBonus = 0;
            }
        }

        private void ApplyShield(PlayerStats actor)
        {
            if (actor == null) return;

            // Add stack up to 3.
            if (actor.shieldT1 <= 0) actor.shieldT1 = ShieldDurationTurns;
            else if (ShieldMaxStacks >= 2 && actor.shieldT2 <= 0) actor.shieldT2 = ShieldDurationTurns;
            else if (ShieldMaxStacks >= 3 && actor.shieldT3 <= 0) actor.shieldT3 = ShieldDurationTurns;

            // Refresh duration for ALL existing stacks on every cast.
            if (actor.shieldT1 > 0) actor.shieldT1 = ShieldDurationTurns;
            if (actor.shieldT2 > 0) actor.shieldT2 = ShieldDurationTurns;
            if (actor.shieldT3 > 0) actor.shieldT3 = ShieldDurationTurns;

            RecalcDerivedBuffs(actor);
        }

        private static void ApplyFury(PlayerStats actor, Match3BoardLogic board)
        {
            if (actor == null) return;
            // Бонус к урону и криту держится до конца хода актёра (включая доп. ход за 5+); число бомб фиксируется при активации.
            actor.furyTurnsRemaining = 1;
            actor.furyDamageBonus = board != null ? CountSkulls(board) : 0;
            RecalcDerivedBuffs(actor);
        }

        private int RollOutgoingDamage(Match3BoardLogic board, PlayerStats attacker, int baseDamage, out bool critTriggered)
        {
            critTriggered = false;
            var dmg = Mathf.Max(0, baseDamage);
            if (attacker != null)
            {
                dmg += Mathf.Max(0, attacker.baseDamage);
                if (attacker.furyTurnsRemaining > 0)
                    dmg += Mathf.Max(0, attacker.furyDamageBonus);
                var p = Mathf.Clamp01(attacker.baseCrit + (attacker.furyTurnsRemaining > 0 ? FuryCritChance : 0f));
                if (p > 0f && UnityEngine.Random.value < p)
                {
                    dmg *= 2;
                    critTriggered = true;
                }
                if (HasAffix("bare_current"))
                    dmg *= 2;
            }
            return dmg;
        }

        private bool DealDamage(Match3BoardLogic board, PlayerStats attacker, PlayerStats target, int baseDamage)
        {
            if (target == null) return false;
            var raw = RollOutgoingDamage(board, attacker, baseDamage, out var critTriggered);
            var reduced = Mathf.Max(0, raw - GetTotalArmorForDamage(target));
            target.hp = Mathf.Max(0, target.hp - reduced);
            return critTriggered;
        }

        private int GetTotalArmorForDamage(PlayerStats s)
        {
            if (s == null) return 0;
            return Mathf.Max(0, s.baseArmor) + GetShieldArmor(s);
        }

        private static int[] SwapCellsInBoard(int[] board, int x1, int y1, int x2, int y2)
        {
            if (board == null || board.Length < Match3BoardLogic.Size * Match3BoardLogic.Size)
                return board;
            var clone = new int[board.Length];
            Array.Copy(board, clone, board.Length);
            int i1 = y1 * Match3BoardLogic.Size + x1;
            int i2 = y2 * Match3BoardLogic.Size + x2;
            int t = clone[i1];
            clone[i1] = clone[i2];
            clone[i2] = t;
            return clone;
        }

        private void EnsureAudioSource()
        {
            if (sfxSource == null) sfxSource = GetComponent<AudioSource>();
            if (sfxSource == null) sfxSource = gameObject.AddComponent<AudioSource>();
            sfxSource.playOnAwake = false;
            sfxSource.loop = false;
            sfxSource.spatialBlend = 0f;
            ExpeditionAudioRouting.RegisterSource(sfxSource, ExpeditionAudioBus.Sound);
        }

        private void PlaySfx(AudioClip clip, float volume = 1f)
        {
            if (clip == null || !AudioPreferences.SoundEnabled) return;
            EnsureAudioSource();
            if (sfxSource == null) return;
            sfxSource.PlayOneShot(clip, Mathf.Clamp01(volume));
        }

        private void TryAutoAssignSfxInEditor()
        {
#if UNITY_EDITOR
            if (sfxLineClear == null)    sfxLineClear    = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_line_clear.wav");
            if (sfxAbilitySquare == null) sfxAbilitySquare = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_ability_square.wav");
            if (sfxAbilityCross == null) sfxAbilityCross = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_ability_cross.wav");
            if (sfxAbilityPetard == null) sfxAbilityPetard = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_ability_petard.wav");
            if (sfxAbilityFury == null)   sfxAbilityFury   = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Bloodlust_cast.ogg");
            if (sfxAbilityShield == null) sfxAbilityShield = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Heroism_Cast.ogg");
            if (sfxCascadeFall == null)  sfxCascadeFall  = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/fall.wav");
            if (sfxExtraTurn == null)    sfxExtraTurn    = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/5++.wav");
            if (sfxTimerEnd == null)     sfxTimerEnd     = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_timer_end.wav");
            if (sfxDamageHit == null)    sfxDamageHit    = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_damage_hit.wav");
            if (sfxDamageCrit == null)   sfxDamageCrit   = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_damage_crit.wav");
            if (sfxVictory == null)      sfxVictory      = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_victory.wav");
            if (sfxDefeat == null)       sfxDefeat       = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Audio/SFX/Match3/m3_defeat.wav");
#endif
        }

        private void TryAutoAssignAbilitySpritesInEditor()
        {
#if UNITY_EDITOR
            if (petardAbilitySprite == null) petardAbilitySprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/butt_spells/1_spell.png");
            if (crossAbilitySprite == null) crossAbilitySprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/butt_spells/3_spell.png");
            if (squareAbilitySprite == null) squareAbilitySprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/butt_spells/2_spell.png");
            if (shieldAbilitySprite == null) shieldAbilitySprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/butt_spells/4_spell.png");
            if (furyAbilitySprite == null) furyAbilitySprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/_Project/img/butt_spells/5_spell.png");
#endif
        }

        private void TryAutoAssignRewardSpritesInEditor()
        {
#if UNITY_EDITOR
            if (rewardExpSprite == null) rewardExpSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardExpIconPath);
            if (rewardOreSprite == null) rewardOreSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardOreIconPath);
            if (rewardGoldSprite == null) rewardGoldSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardGoldIconPath);
            if (rewardMatterSprite == null) rewardMatterSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardMatterIconPath);
            if (rewardIngotsSprite == null) rewardIngotsSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardIngotsIconPath);
            if (rewardKeySprite == null) rewardKeySprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardKeyIconPath);
            if (rewardBlueprintSprite == null) rewardBlueprintSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardBlueprintIconPath);
            if (rewardTesseractSprite == null) rewardTesseractSprite = AssetDatabase.LoadAssetAtPath<Sprite>(RewardTesseractIconPath);
            if (itemCatalog == null) itemCatalog = AssetDatabase.LoadAssetAtPath<ItemCatalog>(MineRewardFormat.MainItemCatalogAssetPath);
#endif
        }

        private void EnsureRewardSpritesAssigned()
        {
            if (rewardExpSprite == null) rewardExpSprite = LoadRewardSprite(RewardExpIconPath);
            if (rewardOreSprite == null) rewardOreSprite = LoadRewardSprite(RewardOreIconPath);
            if (rewardGoldSprite == null) rewardGoldSprite = LoadRewardSprite(RewardGoldIconPath);
            if (rewardMatterSprite == null) rewardMatterSprite = LoadRewardSprite(RewardMatterIconPath);
            if (rewardIngotsSprite == null) rewardIngotsSprite = LoadRewardSprite(RewardIngotsIconPath);
            if (rewardKeySprite == null) rewardKeySprite = LoadRewardSprite(RewardKeyIconPath);
            if (rewardBlueprintSprite == null) rewardBlueprintSprite = LoadRewardSprite(RewardBlueprintIconPath);
            if (rewardTesseractSprite == null) rewardTesseractSprite = LoadRewardSprite(RewardTesseractIconPath);
            if (rewardBlueprintSprite == null) rewardBlueprintSprite = rewardIngotsSprite;
            if (rewardTesseractSprite == null) rewardTesseractSprite = rewardMatterSprite;
#if UNITY_EDITOR
            if (itemCatalog == null) itemCatalog = AssetDatabase.LoadAssetAtPath<ItemCatalog>(MineRewardFormat.MainItemCatalogAssetPath);
#endif
        }

        private static Sprite LoadRewardSprite(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;
#if UNITY_EDITOR
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
            if (sprite != null)
                return sprite;
#endif
            return null;
        }

        private void TryAutoAssignUiPrefabsInEditor()
        {
#if UNITY_EDITOR
            if (presentationMonsterCatalog == null)
                presentationMonsterCatalog = AssetDatabase.LoadAssetAtPath<MonsterCatalog>("Assets/_Project/Data/Match3/Monsters/MainMonsterCatalog.asset");
            if (damagePopupPrefab == null)
                damagePopupPrefab = AssetDatabase.LoadAssetAtPath<DamagePopupView>("Assets/_Project/Prefabs/UI/DamagePopup.prefab");
            if (hudPrefab == null)
                hudPrefab = AssetDatabase.LoadAssetAtPath<Match3GameHUD>("Assets/_Project/Resources/UI/Match3GameHUD.prefab");
#endif
        }

        /// <summary>
        /// Если в инспекторе не назначен префаб HUD — подставляем из Resources (сборки без ссылки на ассет).
        /// </summary>
        private void EnsureHudPrefabLoaded()
        {
            if (hudPrefab != null) return;
            hudPrefab = Resources.Load<Match3GameHUD>(Match3HudResourcesPath);
        }

        /// <summary>
        /// HUD из сцены под BoardCol: сначала прямой дочерний Match3GameHUD, иначе первый с именем Match3GameHUD.
        /// </summary>
        private static Match3GameHUD ResolveMatch3GameHudFromBoardCol(Transform boardCol)
        {
            if (boardCol == null) return null;

            var direct = boardCol.Find("Match3GameHUD");
            if (direct != null)
            {
                var h = direct.GetComponent<Match3GameHUD>();
                if (h != null) return h;
            }

            var all = boardCol.GetComponentsInChildren<Match3GameHUD>(true);
            if (all == null || all.Length == 0) return null;
            if (all.Length == 1) return all[0];

            foreach (var a in all)
            {
                if (a != null && string.Equals(a.gameObject.name, "Match3GameHUD", StringComparison.Ordinal))
                    return a;
            }

            return all[0];
        }

        private void ConfigureAbilityButtonsVisuals()
        {
            if (_abilityPanel == null) return;
            EnsureAllAbilityButtonsExist();
            ConfigureAbilityButtonVisual(_abilityPanel.petardButton, petardAbilitySprite, cooldownOverlay: false);
            ConfigureAbilityButtonVisual(_abilityPanel.crossButton, crossAbilitySprite, cooldownOverlay: true);
            ConfigureAbilityButtonVisual(_abilityPanel.squareButton, squareAbilitySprite, cooldownOverlay: true);
            ConfigureAbilityButtonVisual(_abilityPanel.shieldButton, shieldAbilitySprite, cooldownOverlay: false);
            ConfigureAbilityButtonVisual(_abilityPanel.furyButton, furyAbilitySprite, cooldownOverlay: true);
        }

        private void EnsureAllAbilityButtonsExist()
        {
            if (_abilityPanel == null) return;
            var panelRt = _abilityPanel.transform as RectTransform;
            if (panelRt == null) return;

            // Layout 5 abilities in one row.
            const float x0 = 0.02f;
            const float w  = 0.18f;
            const float g  = 0.015f;
            Vector2 AMin(int i) => V2(x0 + i * (w + g), 0.18f);
            Vector2 AMax(int i) => V2(x0 + i * (w + g) + w, 0.92f);

            if (_abilityPanel.petardButton == null)
            {
                _abilityPanel.petardButton = MakeButton(panelRt, "PetardBtn", string.Empty, Color.white, Color.white, AMin(0), AMax(0));
                _abilityPanel.petardCooldownText = MakeTxt(_abilityPanel.petardButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
                _abilityPanel.petardCooldownText.gameObject.SetActive(false);
                ReanchorButton(_abilityPanel.petardButton, AMin(0), AMax(0));
            }
            if (_abilityPanel.crossButton == null)
            {
                _abilityPanel.crossButton = MakeButton(panelRt, "CrossBtn", string.Empty, Color.white, Color.white, AMin(1), AMax(1));
                _abilityPanel.crossCooldownText = MakeTxt(_abilityPanel.crossButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
                _abilityPanel.crossCooldownText.gameObject.SetActive(false);
                ReanchorButton(_abilityPanel.crossButton, AMin(1), AMax(1));
            }
            if (_abilityPanel.squareButton == null)
            {
                _abilityPanel.squareButton = MakeButton(panelRt, "SquareBtn", string.Empty, Color.white, Color.white, AMin(2), AMax(2));
                _abilityPanel.squareCooldownText = MakeTxt(_abilityPanel.squareButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
                _abilityPanel.squareCooldownText.gameObject.SetActive(false);
                ReanchorButton(_abilityPanel.squareButton, AMin(2), AMax(2));
            }
            if (_abilityPanel.shieldButton == null)
            {
                _abilityPanel.shieldButton = MakeButton(panelRt, "ShieldBtn", string.Empty, Color.white, Color.white, AMin(3), AMax(3));
                _abilityPanel.shieldCooldownText = MakeTxt(_abilityPanel.shieldButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
                _abilityPanel.shieldCooldownText.gameObject.SetActive(false);
                ReanchorButton(_abilityPanel.shieldButton, AMin(3), AMax(3));
            }
            if (_abilityPanel.furyButton == null)
            {
                _abilityPanel.furyButton = MakeButton(panelRt, "FuryBtn", string.Empty, Color.white, Color.white, AMin(4), AMax(4));
                _abilityPanel.furyCooldownText = MakeTxt(_abilityPanel.furyButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
                _abilityPanel.furyCooldownText.gameObject.SetActive(false);
                ReanchorButton(_abilityPanel.furyButton, AMin(4), AMax(4));
            }
        }

        private static void ReanchorButton(Button button, Vector2 aMin, Vector2 aMax)
        {
            if (button == null) return;
            var rt = button.transform as RectTransform;
            if (rt == null) return;
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private static Material _liberationSansDropShadowMaterial;

        private static Material LiberationSansDropShadowMaterial
        {
            get
            {
                if (_liberationSansDropShadowMaterial == null)
                {
                    _liberationSansDropShadowMaterial =
                        Resources.Load<Material>("Fonts & Materials/LiberationSans SDF - Drop Shadow");
                }

                return _liberationSansDropShadowMaterial;
            }
        }

        private static void ApplyTmpDropShadowMaterial(TextMeshProUGUI tmp)
        {
            if (tmp == null) return;
            var m = LiberationSansDropShadowMaterial;
            if (m != null)
                tmp.fontSharedMaterial = m;
        }

        private void ConfigureAbilityButtonVisual(Button button, Sprite iconSprite, bool cooldownOverlay)
        {
            if (button == null) return;

            foreach (var text in button.GetComponentsInChildren<TMP_Text>(true))
            {
                if (text.gameObject.name == "AbilityCost" || text.gameObject.name == "CooldownCenterText")
                    continue;
                text.gameObject.SetActive(false);
            }

            var root = button.transform as RectTransform;
            if (root == null) return;

            // Корневой Image только держит RectTransform кнопки; клики и подсветка — на иконке.
            var bgImg = button.GetComponent<Image>();
            if (bgImg != null)
            {
                bgImg.sprite = null;
                bgImg.type = Image.Type.Simple;
                bgImg.color = Color.clear;
                bgImg.raycastTarget = false;
            }

            var iconTf = root.Find("AbilityIcon");
            Image iconImg;
            if (iconTf == null)
            {
                var go = new GameObject("AbilityIcon");
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(root, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                iconImg = go.AddComponent<Image>();
                iconImg.raycastTarget = true;
            }
            else
            {
                iconImg = iconTf.GetComponent<Image>();
                if (iconImg == null) iconImg = iconTf.gameObject.AddComponent<Image>();
                var rt = iconTf as RectTransform;
                if (rt != null)
                {
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = rt.offsetMax = Vector2.zero;
                }

                iconImg.raycastTarget = true;
            }

            iconImg.sprite = iconSprite;
            iconImg.preserveAspect = true;
            iconImg.color = Color.white;
            iconImg.type = Image.Type.Simple;
            iconImg.transform.localScale = Vector3.one;

            button.targetGraphic = iconImg;

            var cb = button.colors;
            var neutral = Color.white;
            cb.normalColor = neutral;
            cb.highlightedColor = Color.Lerp(neutral, Color.white, 0.12f);
            cb.pressedColor = Color.Lerp(neutral, new Color(0.75f, 0.75f, 0.75f), 0.35f);
            cb.selectedColor = neutral;
            cb.disabledColor = new Color(0.45f, 0.45f, 0.45f, 1f);
            cb.colorMultiplier = 1f;
            button.colors = cb;

            if (cooldownOverlay)
                EnsureCooldownOverlayWidgets(button);

            EnsureAbilityCostLabel(button);
        }

        private void EnsureCooldownOverlayWidgets(Button button)
        {
            if (button == null) return;
            var root = button.transform as RectTransform;
            if (root == null) return;

            var iconIdx = 0;
            var iconTf = root.Find("AbilityIcon");
            if (iconTf != null)
                iconIdx = iconTf.GetSiblingIndex();

            if (cdBlockSprite != null)
            {
                var blockTf = root.Find("CooldownBlock");
                if (blockTf == null)
                {
                    var go = new GameObject("CooldownBlock");
                    var rt = go.AddComponent<RectTransform>();
                    rt.SetParent(root, false);
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = rt.offsetMax = Vector2.zero;
                    var img = go.AddComponent<Image>();
                    img.sprite = cdBlockSprite;
                    img.type = Image.Type.Simple;
                    img.preserveAspect = false;
                    img.color = Color.white;
                    img.raycastTarget = false;
                    img.enabled = true;
                    go.SetActive(false);
                    go.transform.SetSiblingIndex(iconIdx + 1);
                }
                else
                {
                    var img = blockTf.GetComponent<Image>();
                    if (img != null)
                    {
                        img.sprite = cdBlockSprite;
                        img.type = Image.Type.Simple;
                        img.preserveAspect = false;
                    }
                }
            }

            var centerTf = root.Find("CooldownCenterText");
            if (centerTf == null)
            {
                var go = new GameObject("CooldownCenterText");
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(root, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                var tmp = go.AddComponent<TextMeshProUGUI>();
                tmp.font = DefaultFont;
                tmp.fontSize = 22;
                tmp.fontStyle = FontStyles.Bold;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.verticalAlignment = VerticalAlignmentOptions.Middle;
                tmp.color = new Color(1f, 86f / 255f, 0f, 1f);
                tmp.raycastTarget = false;
                tmp.enableAutoSizing = true;
                tmp.fontSizeMin = 14;
                tmp.fontSizeMax = 22;
                ApplyTmpDropShadowMaterial(tmp);
                go.SetActive(false);
                var blockNow = root.Find("CooldownBlock");
                var ins = blockNow != null ? blockNow.GetSiblingIndex() + 1 : iconIdx + 1;
                go.transform.SetSiblingIndex(ins);
            }
            else
            {
                var tmp = centerTf.GetComponent<TextMeshProUGUI>();
                if (tmp != null)
                {
                    tmp.color = new Color(1f, 86f / 255f, 0f, 1f);
                    ApplyTmpDropShadowMaterial(tmp);
                }
            }
        }

        private static void EnsureAbilityCostLabel(Button button)
        {
            if (button == null) return;
            var root = button.transform as RectTransform;
            if (root == null) return;
            var tr = root.Find("AbilityCost");
            TextMeshProUGUI tmp;
            if (tr == null)
            {
                var go = new GameObject("AbilityCost");
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(root, false);
                rt.anchorMin = new Vector2(1f, 0f);
                rt.anchorMax = new Vector2(1f, 0f);
                rt.pivot = new Vector2(1f, 0f);
                rt.anchoredPosition = new Vector2(-3f, 0f);
                rt.sizeDelta = new Vector2(80f, 48f);
                tmp = go.AddComponent<TextMeshProUGUI>();
                tmp.font = DefaultFont;
                tmp.fontSize = AbilityCostFontSize;
                tmp.enableAutoSizing = false;
                tmp.fontStyle = FontStyles.Bold;
                tmp.alignment = TextAlignmentOptions.BottomRight;
                tmp.color = new Color(0f, 0f, 0f, 0.98f);
                //tmp.color = new Color(34f / 255f, 88f / 255f, 207f / 255f, 1f);
                tmp.raycastTarget = false;
                ApplyTmpDropShadowMaterial(tmp);
                go.transform.SetAsLastSibling();
            }
            else
            {
                tmp = tr.GetComponent<TextMeshProUGUI>();
                if (tmp == null) tmp = tr.gameObject.AddComponent<TextMeshProUGUI>();
                tr.gameObject.SetActive(true);
                var rt = tr as RectTransform;
                if (rt != null)
                    rt.anchoredPosition = new Vector2(-3f, 0f);
                tmp.fontSize = AbilityCostFontSize;
                tmp.enableAutoSizing = false;
                tmp.color = new Color(34f / 255f, 88f / 255f, 207f / 255f, 1f);
                ApplyTmpDropShadowMaterial(tmp);
                tr.SetAsLastSibling();
            }
        }

        private async void QuitToMenu()
        {
            if (!_gameEnded && (_matchRevealPending || ActiveMatchId == null) && !_isGlobalBossPractice)
            { await CancelPreparationAsync(); return; }
            if (_isLeavingToMenu) return;
            if (!BattleOwnerIsCurrent) return;
            _isLeavingToMenu = true;
            var leaveConfirmed = _gameEnded;
            try
            {
                _mmTcs?.TrySetCanceled();
                await CleanupMatchmakerTicketAsync();
                if (_isGlobalBossPractice)
                {
                    // A disposable practice cannot need a durable HTTP forfeit
                    // receipt or trigger normal RPC reward-recovery maintenance.
                    leaveConfirmed = true;
                    var socket = NakamaBootstrap.Instance?.Socket;
                    if (_match != null && socket?.IsConnected == true)
                        await socket.SendMatchStateAsync(_match.Id, M3Op.PlayerLeft, Array.Empty<byte>());
                }
                else if (ActiveMatchId != null && !leaveConfirmed)
                    leaveConfirmed = await ConfirmForfeitAsync(ActiveMatchId);
                else if (ActiveMatchId == null)
                    leaveConfirmed = !_pvpRaceQueue || await RefundRaceEntryAsync();
                if (!leaveConfirmed)
                {
                    _searchingPanel?.Show("Не удалось подтвердить выход на сервере.\nПроверьте связь и повторите выход.");
                    return;
                }
                _gameEnded = true;
                if (ActiveMatchId != null) Match3RecoveryService.RememberTerminal(ActiveMatchId);
                Match3LaunchContext.ClearRecoveredMatch();
                if (_isArenaTournamentMatch) Match3LaunchContext.RequestArenaMenuAwaitBracketOverlay();
                else Match3LaunchContext.ClearArenaMenuAwaitBracketOverlay();
                if (_match != null && NakamaBootstrap.Instance?.Socket?.IsConnected == true)
                    await NakamaBootstrap.Instance.Socket.LeaveMatchAsync(_match.Id);
            }
            catch
            {
                if (!leaveConfirmed) _searchingPanel?.Show("Сдача не подтверждена сервером.\nВосстановите связь и повторите выход.");
            }
            finally
            {
                _isLeavingToMenu = false;
                if (leaveConfirmed && BattleOwnerIsCurrent)
                {
                    Match3LaunchContext.ClearArenaJoinArm();
                    Match3LaunchContext.ClearFriendRaceJoinArm();
                    LoadMatchReturnScene();
                }
                else if (_mineTurnId != null && BattleOwnerIsCurrent)
                    TryRecoverMatchNetworkFireAndForget();
            }
        }
        [Serializable] private sealed class ForfeitRequest { public string match_id; public int session_epoch; }
        [Serializable] private sealed class ForfeitReply { public bool ok, accepted, terminal; public string err; }
        private async Task<bool> ConfirmForfeitAsync(string matchId)
        {
            var boot = NakamaBootstrap.Instance;
            if (boot?.Client == null || boot.Session == null) return false;
            var owner = LocalAccountCacheScope.Current;
            var authenticationGeneration = boot.AuthenticationGeneration;
            var session = boot.Session;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var payload = JsonUtility.ToJson(new ForfeitRequest { match_id = matchId, session_epoch = NakamaBootstrap.GetLocalSessionEpoch() });
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var response = await boot.Client.RpcAsync(session, "duel_match3_forfeit", payload, canceller: timeout.Token);
                if (!LocalAccountCacheScope.IsCurrent(owner) || authenticationGeneration != boot.AuthenticationGeneration || !ReferenceEquals(session, boot.Session)) return false;
                var reply = JsonUtility.FromJson<ForfeitReply>(response?.Payload ?? "{}");
                if (reply != null && reply.ok && reply.accepted && reply.terminal) return true;
                if (reply?.err != "result_pending" && !IsTransientMineError(reply?.err)) return false;
                await Task.Delay(200 * (attempt + 1), timeout.Token);
            }
            return false;
        }
        private async Task<bool> RefundRaceEntryAsync()
        {
            try
            {
                var boot = NakamaBootstrap.Instance;
                if (boot?.Client == null || boot.Session == null) return false;
                await boot.EnsureConnectedAsync(CancellationToken.None);
                var payload = JsonUtility.ToJson(new SessionEpochRpcPayload
                {
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                });
                var rpc = await boot.Client.RpcAsync(boot.Session, RpcMatch3RaceCancel, payload);
                var model = JsonUtility.FromJson<PlayerResourcesRpcResponse>(rpc?.Payload ?? "");
                if (model != null && model.ok)
                {
                    PlayerResourcesService.PatchCachedFromProgression(new Progression
                    {
                        gold = model.gold,
                        ore = model.ore,
                        ingots = model.ingots,
                        matter = model.matter,
                        keys = model.keys,
                        energy = model.energy,
                        energy_max = model.energy_max,
                        energy_regen_cap = model.energy_regen_cap,
                    });
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Match3] Race entry refund failed: " + ex.Message);
            }
            return false;
        }

        private void ClearMatchmakerTicket()
        {
            _matchmakerTicket = null;
            _matchmakerSocket = null;
            _matchmakerTicketMissing = false;
            _mmTcs = null;
        }

        private async Task<bool> RemoveMatchmakerTicketAsync()
        {
            var socket = _matchmakerSocket;
            if (socket == null || _matchmakerTicketMissing) return false;
            var ticket = _matchmakerTicket;
            if (!socket.IsConnected || string.IsNullOrEmpty(ticket))
            {
                // An unacknowledged add may have succeeded. End its owning socket session if still open.
                if (socket.IsConnected) await socket.CloseAsync();
                _matchmakerTicketMissing = true;
                return false;
            }
            try
            {
                await socket.RemoveMatchmakerAsync(ticket);
            }
            catch (WebSocketException e) when (e.Message == "Matchmaker ticket not found")
            {
                _matchmakerTicketMissing = true;
                return false;
            }
            ClearMatchmakerTicket();
            return true;
        }

        private async Task CleanupMatchmakerTicketAsync()
        {
            try { await RemoveMatchmakerTicketAsync(); }
            catch (Exception e) { Debug.LogWarning("[Match3] Matchmaker ticket removal: " + e.Message); }
        }

        // ═════════════════════════════════════════════════════════════════════════
        // UI — Build  (prefab-first, procedural fallback)
        // ═════════════════════════════════════════════════════════════════════════

        private static void EnsureCamera()
        {
            if (Camera.main != null) return;
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = go.AddComponent<Camera>();
            cam.clearFlags      = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.08f, 0.15f);
            cam.orthographic    = true;
            cam.depth           = -1;
        }

        private void BuildUI()
        {
            EnsureCamera();
            EnsureHudPrefabLoaded();
            if (TryBindPrebuiltSceneCanvas(out var root))
            {
                CompleteUiSetupAfterPanelsReady(root);
                return;
            }

            // Сцена уже содержит Canvas — не пересобираем UI, сохраняем расстановку из редактора.
            if (transform.Find("Canvas") != null)
            {
                Debug.LogError(
                    "[DuelMatch3] Canvas в сцене найден, но не все UI-компоненты привязаны. " +
                    "Проверьте наличие Match3PlayerPanel (×2), Match3AbilityPanel, Match3BoardView, " +
                    "Match3GameHUD, Match3SearchingPanel и Match3GameOverPanel под Canvas.");
                return;
            }

            BuildUiRuntimeProcedural();
        }

        private static Transform FindDescendant(Transform root, string childName)
        {
            if (root == null || string.IsNullOrEmpty(childName)) return null;
            if (string.Equals(root.name, childName, StringComparison.Ordinal))
                return root;

            for (var i = 0; i < root.childCount; i++)
            {
                var found = FindDescendant(root.GetChild(i), childName);
                if (found != null) return found;
            }

            return null;
        }

        private static void ResolvePlayerPanelsFromCanvas(
            Transform canvasTr, ref Match3PlayerPanel myPanel, ref Match3PlayerPanel opPanel)
        {
            var all = canvasTr.GetComponentsInChildren<Match3PlayerPanel>(true);
            if (all == null || all.Length == 0) return;

            if (all.Length == 1)
            {
                if (myPanel == null) myPanel = all[0];
                else if (opPanel == null && !ReferenceEquals(all[0], myPanel)) opPanel = all[0];
                return;
            }

            Array.Sort(all, (a, b) =>
            {
                var ax = ((RectTransform)a.transform).position.x;
                var bx = ((RectTransform)b.transform).position.x;
                return ax.CompareTo(bx);
            });

            if (myPanel == null) myPanel = all[0];
            if (opPanel == null) opPanel = all[all.Length - 1];
        }

        /// <summary>
        /// Binds references when the scene already contains Canvas with match-3 UI prefabs
        /// (layout may differ from the default LeftCol / BoardCol / RightCol under Canvas root).
        /// </summary>
        private bool TryBindPrebuiltSceneCanvas(out Transform root)
        {
            root = null;
            var canvasTr = transform.Find("Canvas");
            if (canvasTr == null) return false;

            var canvas = canvasTr.GetComponent<Canvas>();
            if (canvas == null) return false;

            var leftCol = FindDescendant(canvasTr, "LeftCol");
            var boardCol = FindDescendant(canvasTr, "BoardCol");
            var rightCol = FindDescendant(canvasTr, "RightCol");

            _myPanel = leftCol != null
                ? leftCol.GetComponentInChildren<Match3PlayerPanel>(true)
                : null;
            _opPanel = rightCol != null
                ? rightCol.GetComponentInChildren<Match3PlayerPanel>(true)
                : null;
            if (_myPanel == null || _opPanel == null)
                ResolvePlayerPanelsFromCanvas(canvasTr, ref _myPanel, ref _opPanel);

            _abilityPanel = canvasTr.GetComponentInChildren<Match3AbilityPanel>(true);
            _boardView = canvasTr.GetComponentInChildren<Match3BoardView>(true);

            _hud = boardCol != null ? ResolveMatch3GameHudFromBoardCol(boardCol) : null;
            if (_hud == null)
                _hud = canvasTr.GetComponentInChildren<Match3GameHUD>(true);

            _searchingPanel = canvasTr.GetComponentInChildren<Match3SearchingPanel>(true);
            _gameOverPanel = canvasTr.GetComponentInChildren<Match3GameOverPanel>(true);

            if (_myPanel == null || _abilityPanel == null || _hud == null || _boardView == null ||
                _opPanel == null || _searchingPanel == null || _gameOverPanel == null)
                return false;

            root = canvasTr;
            EnsureCanvasComponents(canvasTr.gameObject);
            EnsureEventSystemForUi();
            return true;
        }

        /// <summary>
        /// Adds missing UI components without overriding Canvas / CanvasScaler values set in the scene.
        /// </summary>
        private static void EnsureCanvasComponents(GameObject canvasGo)
        {
            var canvas = canvasGo.GetComponent<Canvas>();
            if (canvas.renderMode == RenderMode.ScreenSpaceCamera)
            {
                if (canvas.worldCamera == null)
                    canvas.worldCamera = Camera.main;
                if (canvas.planeDistance <= 0f)
                    canvas.planeDistance = 10f;
            }

            if (canvasGo.GetComponent<CanvasScaler>() == null)
            {
                var scaler = canvasGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1080, 1920);
                scaler.matchWidthOrHeight = 0.5f;
            }

            if (canvasGo.GetComponent<GraphicRaycaster>() == null)
                canvasGo.AddComponent<GraphicRaycaster>();
        }

        /// <summary>
        /// Defaults when the whole Canvas is created at runtime (no prebuilt scene hierarchy).
        /// </summary>
        private static void ApplyProceduralCanvasDefaults(GameObject canvasGo)
        {
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler == null) scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0.5f;

            EnsureCanvasComponents(canvasGo);
        }

        private void EnsureEventSystemForUi()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
            esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            esGo.AddComponent<StandaloneInputModule>();
#endif
        }

        private bool TryBindPveSelectorFromHierarchy(Transform canvasRoot)
        {
            var pve = canvasRoot.Find("PveSelector");
            if (pve == null) return false;
            var card = pve.Find("Card");
            if (card == null) return false;

            _pveSelectorRoot = pve.gameObject;
            _pveBotTitleText = card.Find("BossName")?.GetComponent<TMP_Text>();
            _pveBotStatsText = card.Find("BossStats")?.GetComponent<TMP_Text>();
            _pvePrevButton = card.Find("PrevBoss")?.GetComponent<Button>();
            _pveNextButton = card.Find("NextBoss")?.GetComponent<Button>();
            _pveStartButton = card.Find("StartBoss")?.GetComponent<Button>();

            var toast = card.Find("ErrorToast");
            if (toast != null)
            {
                _pveErrorToastCanvasGroup = toast.GetComponent<CanvasGroup>();
                _pveErrorToastText = toast.Find("Text")?.GetComponent<TMP_Text>();
            }

            if (_pveBotTitleText == null || _pveBotStatsText == null ||
                _pvePrevButton == null || _pveNextButton == null || _pveStartButton == null)
                return false;

            _pvePrevButton.onClick.RemoveAllListeners();
            _pveNextButton.onClick.RemoveAllListeners();
            _pveStartButton.onClick.RemoveAllListeners();
            _pvePrevButton.onClick.AddListener(SelectPrevPveBot);
            _pveNextButton.onClick.AddListener(SelectNextPveBot);
            _pveStartButton.onClick.AddListener(StartSelectedPveBot);
            return true;
        }

        private void WireQuitButton(Transform canvasRoot)
        {
            var quitTr = FindDescendant(canvasRoot, "QuitBtn");
            // Presentation may have moved the button into a safe-area container
            // under the actual canvas. Resolve from the board's canvas as needed.
            if (quitTr == null && _boardView != null)
            {
                var canvas = _boardView.GetComponentInParent<Canvas>();
                if (canvas != null)
                {
                    canvasRoot = canvas.rootCanvas.transform;
                    quitTr = FindDescendant(canvasRoot, "QuitBtn");
                }
            }
            if (quitTr == null) return;
            var btn = quitTr.GetComponent<Button>();
            if (btn == null) return;
            btn.onClick.RemoveAllListeners();
            _matchCanvasRoot = canvasRoot;
            EnsureQuitConfirmDialog(canvasRoot);
            btn.onClick.AddListener(ShowQuitConfirmDialog);
        }

        private void OnEnable()
        {
            // Runtime UnityEvent listeners are not restored by a Play-mode script
            // reload. Rebind the existing UI without restarting combat setup.
            if (_matchCanvasRoot != null) WireQuitButton(_matchCanvasRoot);
        }

        private void EnsureQuitConfirmDialog(Transform canvasRoot)
        {
            if (_quitConfirmRoot != null || canvasRoot == null) return;

            var overlayGo = new GameObject("QuitConfirmOverlay");
            var overlayRt = overlayGo.AddComponent<RectTransform>();
            overlayRt.SetParent(canvasRoot, false);
            overlayRt.anchorMin = Vector2.zero;
            overlayRt.anchorMax = Vector2.one;
            overlayRt.offsetMin = overlayRt.offsetMax = Vector2.zero;

            var backdrop = MakeImg(overlayGo.transform, "Backdrop",
                new Color(0f, 0f, 0f, 0.62f), V2(0f, 0f), V2(1f, 1f));
            var bdImg = backdrop.GetComponent<Image>();
            var bdBtn = backdrop.gameObject.AddComponent<Button>();
            bdBtn.targetGraphic = bdImg;
            bdBtn.onClick.AddListener(HideQuitConfirmDialog);

            var card = MakePanel(overlayGo.transform, "Card",
                new Color(0.12f, 0.12f, 0.18f, 0.97f), V2(0.28f, 0.30f), V2(0.72f, 0.70f));
            var cardOutline = card.gameObject.GetComponent<Outline>();
            if (cardOutline == null) cardOutline = card.gameObject.AddComponent<Outline>();
            cardOutline.effectColor = new Color(0.85f, 0.85f, 0.95f, 0.45f);
            cardOutline.effectDistance = new Vector2(2f, -2f);

            var msg = MakeTxt(card, "Message", "Точно выйти \n из боя?", 22, Color.white,
                V2(0.06f, 0.40f), V2(0.94f, 0.90f));
            msg.alignment = TextAlignmentOptions.Center;

            var yesBtn = MakeButton(card, "BtnYes", "Да",
                new Color(0.42f, 0.12f, 0.12f), Color.white, V2(0.08f, 0.08f), V2(0.48f, 0.32f));
            yesBtn.onClick.AddListener(OnQuitConfirmYesClicked);

            var stayBtn = MakeButton(card, "BtnStay", "Остаться",
                new Color(0.18f, 0.22f, 0.32f), Color.white, V2(0.52f, 0.08f), V2(0.92f, 0.32f));
            stayBtn.onClick.AddListener(HideQuitConfirmDialog);

            overlayGo.SetActive(false);
            _quitConfirmRoot = overlayGo;
        }

        private void ShowQuitConfirmDialog()
        {
            if (_hud != null && _hud.affixTooltipRoot != null) _hud.affixTooltipRoot.gameObject.SetActive(false);
            if (_matchCanvasRoot != null)
                EnsureQuitConfirmDialog(_matchCanvasRoot);
            if (_quitConfirmRoot == null) return;
            _quitConfirmRoot.SetActive(true);
            _quitConfirmRoot.transform.SetAsLastSibling();
        }

        private void HideQuitConfirmDialog()
        {
            if (_quitConfirmRoot != null)
                _quitConfirmRoot.SetActive(false);
        }

        private void OnQuitConfirmYesClicked()
        {
            HideQuitConfirmDialog();
            QuitToMenu();
        }

        private void ReturnFromGameOver()
        {
            Match3LaunchContext.ClearArenaJoinArm();
            LoadMatchReturnScene();
        }

        private void CompleteUiSetupAfterPanelsReady(Transform root)
        {
            EnsureCombatWidgets(_myPanel);
            TryAutoAssignAbilitySpritesInEditor();
            TryAutoAssignRewardSpritesInEditor();
            EnsureRewardSpritesAssigned();
            TryAutoAssignUiPrefabsInEditor();
            EnsureDamagePopupWidgets(_myPanel);
            EnsureGainPopupWidgets(_myPanel);
            ConfigureAbilityButtonsVisuals();

            _abilityPanel.OnPetardClicked += OnPetardClicked;
            _abilityPanel.OnCrossClicked += OnCrossClicked;
            _abilityPanel.OnSquareClicked += OnSquareClicked;
            _abilityPanel.OnShieldClicked += OnShieldClicked;
            _abilityPanel.OnFuryClicked += OnFuryClicked;

            _boardView.CellClicked += OnCellClicked;
            _boardView.CellSwiped += OnCellSwiped;
            _boardView.CellAimChanged += OnCellAimChanged;
            _boardView.Build();

            EnsureCombatWidgets(_opPanel);
            EnsureDamagePopupWidgets(_opPanel);
            EnsureGainPopupWidgets(_opPanel);

            _searchingPanel.OnCancelClicked -= OnSearchCancelClicked;
            _searchingPanel.OnCancelClicked += OnSearchCancelClicked;

            _gameOverPanel.OnBackClicked -= ReturnFromGameOver;
            _gameOverPanel.OnBackClicked += ReturnFromGameOver;

            EnsureGameOverRewardRowsUI();
            _gameOverPanel.Hide();

            if (_isSoloBotMode)
            {
                if (!TryBindPveSelectorFromHierarchy(root))
                    BuildPveSelector(root);
                ShowPveSelector(false);
            }

            RefreshAvatarLevelUI();
            // Create the dialog before presentation styles existing overlays.
            EnsureQuitConfirmDialog(root);
            ExpeditionBattleLayout.Install(gameObject.scene);
            // Bind after presentation has finished reparenting the visible button.
            WireQuitButton(root);
        }

        private void BuildUiRuntimeProcedural()
        {
            var cvGo = new GameObject("Canvas");
            cvGo.transform.SetParent(transform);
            cvGo.AddComponent<Canvas>();
            EnsureCamera();
            ApplyProceduralCanvasDefaults(cvGo);

            EnsureEventSystemForUi();

            var root = cvGo.transform;

            MakeImg(root, "Bg", new Color(0.08f, 0.08f, 0.15f), V2(0, 0), V2(1, 1));

            var leftTr = MakePanel(root, "LeftCol", Color.clear, V2(0f, 0f), V2(0.26f, 1f));
            _myPanel = BuildOrInstantiate(myPanelPrefab, leftTr, V2(0f, 0.27f), V2(1f, 1f));
            if (_myPanel == null) _myPanel = BuildPlayerPanelProcedural(leftTr, isLeft: true);

            _abilityPanel = BuildOrInstantiate(abilityPanelPrefab, leftTr, V2(0f, 0f), V2(1f, 0.26f));
            if (_abilityPanel == null) _abilityPanel = BuildAbilityPanelProcedural(leftTr);

            var boardColTr = MakePanel(root, "BoardCol", Color.clear, V2(0.26f, 0f), V2(0.74f, 1f));

            EnsureHudPrefabLoaded();
            _hud = BuildOrInstantiate(hudPrefab, boardColTr, V2(0.02f, 0.90f), V2(0.98f, 0.99f));
            if (_hud == null) _hud = BuildHUDProcedural(boardColTr);

            _boardView = BuildOrInstantiate(boardViewPrefab, boardColTr, V2(0.04f, 0.04f), V2(0.96f, 0.89f));
            if (_boardView == null) _boardView = BuildBoardProcedural(boardColTr);

            var rightTr = MakePanel(root, "RightCol", Color.clear, V2(0.74f, 0f), V2(1f, 1f));
            _opPanel = BuildOrInstantiate(opPanelPrefab, rightTr, V2(0f, 0.27f), V2(1f, 1f));
            if (_opPanel == null) _opPanel = BuildPlayerPanelProcedural(rightTr, isLeft: false);

            MakeButton(root, "QuitBtn", "← Выйти",
                new Color(0.42f, 0.12f, 0.12f), Color.white,
                V2(0.75f, 0f), V2(1f, 0.07f));

            _searchingPanel = BuildOrInstantiate(searchingPanelPrefab, root, V2(0f, 0f), V2(1f, 1f));
            if (_searchingPanel == null) _searchingPanel = BuildSearchingPanelProcedural(root);

            _gameOverPanel = BuildOrInstantiate(gameOverPanelPrefab, root, V2(0.22f, 0.24f), V2(0.78f, 0.76f));
            if (_gameOverPanel == null) _gameOverPanel = BuildGameOverPanelProcedural(root);

            CompleteUiSetupAfterPanelsReady(root);
        }

        // ─── Generic helper: instantiate prefab or return null ────────────────────

        private static T BuildOrInstantiate<T>(T prefab, Transform parent, Vector2 aMin, Vector2 aMax)
            where T : MonoBehaviour
        {
            if (prefab == null) return null;
            var instance = UnityEngine.Object.Instantiate(prefab, parent, false);
            var rt = instance.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = aMin; rt.anchorMax = aMax;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
            }
            return instance;
        }

        // ═════════════════════════════════════════════════════════════════════════
        // Procedural fallbacks (used when prefab fields are null)
        // ═════════════════════════════════════════════════════════════════════════

        private Match3PlayerPanel BuildPlayerPanelProcedural(Transform parent, bool isLeft)
        {
            var bg = MakePanel(parent, isLeft ? "MyPanel" : "OpPanel",
                new Color(0.11f, 0.11f, 0.20f, 0.97f), V2(0f, 0f), V2(1f, 1f));

            var avatar = MakeImg(bg, "Avatar", new Color(0.22f, 0.22f, 0.33f), V2(0.1f, 0.67f), V2(0.9f, 0.96f));
            var txt = MakeTxt(avatar, "T", "?", 52, new Color(0.5f, 0.5f, 0.6f), V2(0, 0), V2(1, 1));
            txt.alignment = TextAlignmentOptions.Center;
            var lvlTxt = MakeTxt(avatar, "lvl", "1", 16, Color.white, V2(0.72f, 0.04f), V2(0.98f, 0.28f));
            lvlTxt.alignment = TextAlignmentOptions.Center;

            var go = bg.gameObject;
            var panel = go.AddComponent<Match3PlayerPanel>();
            panel.avatarImage = avatar.GetComponent<Image>();
            panel.avatarPlaceholderText = txt;
            panel.avatarLevelText = lvlTxt;

            panel.nameText = MakeTxt(bg, "NameText", isLeft ? "Вы" : "Соперник", 17,
                Color.white, V2(0.05f, 0.62f), V2(0.95f, 0.67f));
            panel.nameText.alignment = TextAlignmentOptions.Center;

            MakeTxt(bg, "HpLbl", "HP", 13, new Color(1f, 0.45f, 0.45f), V2(0.05f, 0.57f), V2(0.25f, 0.62f));
            panel.hpText = MakeTxt(bg, "HpVal", "150/150", 12, Color.white, V2(0.60f, 0.57f), V2(0.97f, 0.62f));
            panel.hpFill = BuildBar(bg, "HpBar", new Color(0.78f, 0.14f, 0.14f), V2(0.05f, 0.52f), V2(0.95f, 0.57f));

            MakeTxt(bg, "MpLbl", "МП", 13, new Color(0.45f, 0.65f, 1f), V2(0.05f, 0.47f), V2(0.25f, 0.52f));
            panel.manaText = MakeTxt(bg, "MpVal", "0/100", 12, Color.white, V2(0.60f, 0.47f), V2(0.97f, 0.52f));
            panel.manaFill = BuildBar(bg, "MpBar", new Color(0.14f, 0.35f, 0.82f), V2(0.05f, 0.42f), V2(0.95f, 0.47f));

            BuildCombatStatsFrame(panel, bg, V2(0.05f, 0.20f), V2(0.95f, 0.40f));
            if (isLeft) BuildLegend(bg, V2(0.03f, 0.02f), V2(0.97f, 0.18f));

            return panel;
        }

        private static void BuildCombatStatsFrame(Match3PlayerPanel panel, RectTransform parent, Vector2 aMin, Vector2 aMax)
        {
            if (panel == null || parent == null) return;
            var frame = MakePanel(parent, "CombatStatsFrame", new Color(0.07f, 0.08f, 0.15f, 0.72f), aMin, aMax);
            var outline = frame.gameObject.GetComponent<Outline>();
            if (outline == null) outline = frame.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0.85f, 0.85f, 0.95f, 0.35f);
            outline.effectDistance = new Vector2(1f, -1f);

            panel.combatStatsName = MakeTxt(frame, "CombatStatsName",
                "Урон:\nБроня:\nЛечение:\nКрит:", 18, Color.white, V2(0.06f, 0.10f), V2(0.50f, 0.92f));
            panel.combatStatsName.alignment = TextAlignmentOptions.TopLeft;
            panel.combatStatsValue = MakeTxt(frame, "CombatStatsValue",
                "0\n0\n0\n0%", 18, Color.white, V2(0.52f, 0.10f), V2(0.94f, 0.92f));
            panel.combatStatsValue.alignment = TextAlignmentOptions.TopRight;

            panel.buffStateText = MakeTxt(frame, "BuffStateText", string.Empty, 11, new Color(0.62f, 0.86f, 1f), V2(0.45f, 0.76f), V2(0.95f, 0.98f));
            panel.buffStateText.alignment = TextAlignmentOptions.Right;
        }

        private static void EnsureCombatWidgets(Match3PlayerPanel panel)
        {
            if (panel == null) return;
            if (panel.combatStatsName != null && panel.buffStateText != null) return;
            var root = panel.transform as RectTransform;
            if (root == null) return;

            var existing = root.Find("CombatStatsFrame") as RectTransform;
            if (existing != null)
            {
                if (panel.combatStatsName == null)
                    panel.combatStatsName = existing.Find("CombatStatsName")?.GetComponent<TMP_Text>()
                        ?? existing.Find("CombatStatsText")?.GetComponent<TMP_Text>();
                if (panel.combatStatsValue == null)
                    panel.combatStatsValue = existing.Find("CombatStatsValue")?.GetComponent<TMP_Text>();
                if (panel.buffStateText == null)
                    panel.buffStateText = existing.Find("BuffStateText")?.GetComponent<TMP_Text>();
            }

            if (panel.combatStatsName == null || panel.buffStateText == null)
                BuildCombatStatsFrame(panel, root, V2(0.05f, 0.20f), V2(0.95f, 0.40f));
        }

        private void EnsureCheatRowsLongPressActivator()
        {
            if (_opPanel?.avatarImage == null) return;
            if (_cheatRowsLongPressActivator != null)
            {
                if (!_cheatRowsLongPressActivator.gameObject.activeSelf)
                    _cheatRowsLongPressActivator.gameObject.SetActive(true);
                return;
            }
            var avatarRt = _opPanel.avatarImage.rectTransform;
            if (avatarRt == null) return;

            var triggerGo = new GameObject("CheatRowsHoldArea");
            var triggerRt = triggerGo.AddComponent<RectTransform>();
            triggerRt.SetParent(avatarRt, false);
            triggerRt.anchorMin = Vector2.zero;
            triggerRt.anchorMax = Vector2.one;
            triggerRt.offsetMin = Vector2.zero;
            triggerRt.offsetMax = Vector2.zero;

            var image = triggerGo.AddComponent<Image>();
            image.color = new Color(1f, 1f, 1f, 0f);
            image.raycastTarget = true;

            _cheatRowsLongPressActivator = triggerGo.AddComponent<Match3LongPressActivator>();
            _cheatRowsLongPressActivator.Configure(CheatRowsHoldSeconds, ShowCheatRowsOverlay, HideCheatRowsOverlay);
        }

        private void ShowCheatRowsOverlay()
        {
            if (!_hasCheatRowsAccess || _cheatRowsOverlayView == null) return;
            _cheatRowsOverlayView.SetVisible(true);
            if (_latestCheatRows != null)
                _cheatRowsOverlayView.RefreshAll(_latestCheatRows);
            if (_abilityAimCell.x >= 0)
                _cheatRowsOverlayView.SetAbilityPreview(_pendingAbility, _abilityAimCell.x, _abilityAimCell.y);
            RefreshTestBoostButton();
        }

        private void HideCheatRowsOverlay()
        {
            _cheatRowsOverlayView?.SetVisible(false);
            RefreshTestBoostButton();
        }

        private void EnsureDamagePopupWidgets(Match3PlayerPanel panel)
        {
            if (panel == null) return;

            // Сначала сцена/префаб панели: DamagePopup уже лежит под Avatar — не дублировать.
            panel.ResolveDamagePopupFromHierarchy();
            if (panel.damagePopupAnchor != null && panel.damagePopup != null) return;
            if (panel.avatarImage == null) return;

            var avatarRt = panel.avatarImage.rectTransform;
            if (avatarRt == null) return;

            var anchor = panel.damagePopupAnchor ?? avatarRt.Find("DamagePopupAnchor") as RectTransform;
            if (anchor == null)
            {
                var go = new GameObject("DamagePopupAnchor");
                anchor = go.AddComponent<RectTransform>();
                anchor.SetParent(avatarRt, false);
                anchor.anchorMin = new Vector2(0.5f, 0.5f);
                anchor.anchorMax = new Vector2(0.5f, 0.5f);
                anchor.pivot = new Vector2(0.5f, 0.5f);
                anchor.anchoredPosition = new Vector2(0f, 0f);
                anchor.sizeDelta = new Vector2(0f, 0f);
            }
            panel.damagePopupAnchor = anchor;

            if (panel.damagePopup == null && damagePopupPrefab != null)
            {
                var inst = Instantiate(damagePopupPrefab, anchor, false);
                inst.name = "DamagePopup";
                var rt = inst.transform as RectTransform;
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0.5f, 0.5f);
                    rt.anchorMax = new Vector2(0.5f, 0.5f);
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.anchoredPosition = new Vector2(0f, 40f);
                }
                panel.damagePopup = inst;
            }

            // Runtime fallback for builds where prefab wasn't assigned in Inspector.
            if (panel.damagePopup == null)
                panel.damagePopup = BuildDamagePopupProcedural(anchor);
        }

        private void EnsureGainPopupWidgets(Match3PlayerPanel panel)
        {
            if (panel == null) return;

            panel.ResolveGainPopupFromHierarchy();
            if (panel.gainPopup != null)
            {
                if (panel.gainPopupAnchor == null && panel.gainPopup.transform.parent is RectTransform parentRt)
                    panel.gainPopupAnchor = parentRt;
                return;
            }
            if (panel.avatarImage == null) return;

            var avatarRt = panel.avatarImage.rectTransform;
            if (avatarRt == null) return;

            // Можно жить рядом с DamagePopup; отдельный якорь — чуть ниже, чтобы не перекрывать урон.
            var anchor = panel.gainPopupAnchor
                         ?? avatarRt.Find("GainPopupAnchor") as RectTransform
                         ?? panel.damagePopupAnchor
                         ?? avatarRt.Find("DamagePopupAnchor") as RectTransform;
            if (anchor == null)
            {
                var go = new GameObject("GainPopupAnchor");
                anchor = go.AddComponent<RectTransform>();
                anchor.SetParent(avatarRt, false);
                anchor.anchorMin = new Vector2(0.5f, 0.5f);
                anchor.anchorMax = new Vector2(0.5f, 0.5f);
                anchor.pivot = new Vector2(0.5f, 0.5f);
                anchor.anchoredPosition = new Vector2(0f, 0f);
                anchor.sizeDelta = new Vector2(0f, 0f);
            }
            panel.gainPopupAnchor = anchor;

            if (panel.gainPopup == null)
                panel.gainPopup = BuildGainPopupProcedural(anchor);
        }

        private DamagePopupView BuildDamagePopupProcedural(RectTransform anchor)
        {
            if (anchor == null) return null;

            var rootGo = new GameObject("DamagePopup");
            var rootRt = rootGo.AddComponent<RectTransform>();
            rootRt.SetParent(anchor, false);
            rootRt.anchorMin = new Vector2(0.5f, 0.5f);
            rootRt.anchorMax = new Vector2(0.5f, 0.5f);
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            rootRt.anchoredPosition = new Vector2(0f, 40f);
            rootRt.sizeDelta = new Vector2(100f, 100f);

            var canvasGroup = rootGo.AddComponent<CanvasGroup>();
            var view = rootGo.AddComponent<DamagePopupView>();

            var critBgRt = MakeImg(rootRt, "CritBg", new Color(1f, 1f, 1f, 0.65f), V2(0f, 0f), V2(1f, 1f));
            var critBg = critBgRt.GetComponent<Image>();
            if (critBg != null) critBg.enabled = false;

            var txt = MakeTxt(rootRt, "Value", "-15", 22, new Color(1f, 0.22f, 0.22f, 1f), V2(0f, 0f), V2(1f, 1f));
            txt.alignment = TextAlignmentOptions.Center;

            // Wire private serialized fields on runtime-built instance.
            var viewType = typeof(DamagePopupView);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            viewType.GetField("valueText", flags)?.SetValue(view, txt);
            viewType.GetField("critBackground", flags)?.SetValue(view, critBg);
            viewType.GetField("canvasGroup", flags)?.SetValue(view, canvasGroup);

            return view;
        }

        private GainPopupView BuildGainPopupProcedural(RectTransform anchor)
        {
            if (anchor == null) return null;

            var rootGo = new GameObject("GainPopup");
            var rootRt = rootGo.AddComponent<RectTransform>();
            rootRt.SetParent(anchor, false);
            rootRt.anchorMin = new Vector2(0.5f, 0.5f);
            rootRt.anchorMax = new Vector2(0.5f, 0.5f);
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            // Чуть ниже DamagePopup (y=40), без CritBg.
            rootRt.anchoredPosition = new Vector2(0f, 8f);
            rootRt.sizeDelta = new Vector2(100f, 100f);

            var canvasGroup = rootGo.AddComponent<CanvasGroup>();
            var view = rootGo.AddComponent<GainPopupView>();

            var txt = MakeTxt(rootRt, "Value", "+12", 22, new Color(0.25f, 0.95f, 0.35f, 1f), V2(0f, 0f), V2(1f, 1f));
            txt.alignment = TextAlignmentOptions.Center;

            var viewType = typeof(GainPopupView);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            viewType.GetField("valueText", flags)?.SetValue(view, txt);
            viewType.GetField("canvasGroup", flags)?.SetValue(view, canvasGroup);

            return view;
        }

        private Match3AbilityPanel BuildAbilityPanelProcedural(Transform parent)
        {
            var bg = MakePanel(parent, "AbilityPanel",
                new Color(0.09f, 0.09f, 0.17f, 0.97f), V2(0f, 0f), V2(1f, 1f));
            var ap = bg.gameObject.AddComponent<Match3AbilityPanel>();

            // 5 abilities in one line.
            const float x0 = 0.02f;
            const float w  = 0.18f;
            const float g  = 0.015f;
            Vector2 AMin(int i) => V2(x0 + i * (w + g), 0.18f);
            Vector2 AMax(int i) => V2(x0 + i * (w + g) + w, 0.92f);

            ap.petardButton = MakeButton(bg, "PetardBtn", string.Empty, Color.white, Color.white, AMin(0), AMax(0));
            ap.petardCooldownText = MakeTxt(ap.petardButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
            ap.petardCooldownText.gameObject.SetActive(false);

            ap.crossButton = MakeButton(bg, "CrossBtn", string.Empty, Color.white, Color.white, AMin(1), AMax(1));
            ap.crossCooldownText = MakeTxt(ap.crossButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
            ap.crossCooldownText.gameObject.SetActive(false);

            ap.squareButton = MakeButton(bg, "SquareBtn", string.Empty, Color.white, Color.white, AMin(2), AMax(2));
            ap.squareCooldownText = MakeTxt(ap.squareButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
            ap.squareCooldownText.gameObject.SetActive(false);

            ap.shieldButton = MakeButton(bg, "ShieldBtn", string.Empty, Color.white, Color.white, AMin(3), AMax(3));
            ap.shieldCooldownText = MakeTxt(ap.shieldButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
            ap.shieldCooldownText.gameObject.SetActive(false);

            ap.furyButton = MakeButton(bg, "FuryBtn", string.Empty, Color.white, Color.white, AMin(4), AMax(4));
            ap.furyCooldownText = MakeTxt(ap.furyButton.transform, "Cd", string.Empty, 11, new Color(0.9f, 0.85f, 0.5f), V2(0f, 0f), V2(0f, 0f));
            ap.furyCooldownText.gameObject.SetActive(false);

            // Hint (without text)
            var hintGo = new GameObject("AbilityHint");
            var hintRt = hintGo.AddComponent<RectTransform>();
            hintRt.SetParent(bg, false);
            hintRt.anchorMin = V2(0.05f, 0.02f); hintRt.anchorMax = V2(0.95f, 0.24f);
            hintRt.offsetMin = hintRt.offsetMax = Vector2.zero;
            hintGo.AddComponent<Image>().color = new Color(0.8f, 0.9f, 1f, 0.08f);
            hintGo.SetActive(false);
            ap.abilityHint = hintGo;

            return ap;
        }

        private Match3GameHUD BuildHUDProcedural(Transform parent)
        {
            var bg  = MakePanel(parent, "HUD", Color.clear, V2(0f, 0f), V2(1f, 1f));
            var hud = bg.gameObject.AddComponent<Match3GameHUD>();
            hud.turnText  = MakeTxt(bg, "TurnText",  "Поиск...", 20, Color.white, V2(0f, 0f), V2(0.55f, 1f));
            hud.timerText = MakeTxt(bg, "TimerText", "—", 26, new Color(1f, 0.85f, 0.2f), V2(0.56f, 0f), V2(0.70f, 1f));
            hud.timerText.alignment = TextAlignmentOptions.Right;
            hud.turnText.alignment  = TextAlignmentOptions.Left;
            return hud;
        }

        private Match3BoardView BuildBoardProcedural(Transform parent)
        {
            var frame = MakeImg(parent, "Frame", new Color(0.38f, 0.32f, 0.18f), V2(0f, 0f), V2(1f, 1f));
            var inner = MakeImg(frame, "Inner", new Color(0.17f, 0.15f, 0.11f), V2(0f, 0f), V2(1f, 1f));

            const int cells = Match3BoardLogic.Size, cellPx = 74, gapPx = -1;
            int total = cells * cellPx + (cells - 1) * gapPx;

            var gridGo = new GameObject("CellContainer");
            var gridRt = gridGo.AddComponent<RectTransform>();
            gridRt.SetParent(inner, false);
            gridRt.anchorMin = new Vector2(0.5f, 0.5f); gridRt.anchorMax = new Vector2(0.5f, 0.5f);
            gridRt.pivot     = new Vector2(0.5f, 0.5f); gridRt.sizeDelta = new Vector2(total, total);
            var glg = gridGo.AddComponent<GridLayoutGroup>();
            glg.cellSize = new Vector2(cellPx, cellPx); glg.spacing = new Vector2(gapPx, gapPx);
            glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount; glg.constraintCount = cells;
            glg.startCorner = GridLayoutGroup.Corner.UpperLeft; glg.startAxis = GridLayoutGroup.Axis.Horizontal;
            glg.childAlignment = TextAnchor.UpperLeft;

            var bv = frame.gameObject.AddComponent<Match3BoardView>();
            bv.cellContainer = gridGo.transform;
            return bv;
        }

        private void BuildPveSelector(Transform root)
        {
            _pveSelectorRoot = MakePanel(root, "PveSelector", new Color(0f, 0f, 0f, 0.92f), V2(0f, 0f), V2(1f, 1f)).gameObject;
            var card = MakePanel(_pveSelectorRoot.transform, "Card", new Color(0.08f, 0.10f, 0.18f, 0.98f), V2(0.22f, 0.18f), V2(0.78f, 0.82f));
            MakeTxt(card, "Title", "Выбор босса", 28, new Color(0.8f, 0.95f, 1f), V2(0.05f, 0.84f), V2(0.95f, 0.96f)).alignment = TextAlignmentOptions.Center;
            _pveBotTitleText = MakeTxt(card, "BossName", "Босс", 22, new Color(1f, 0.9f, 0.45f), V2(0.08f, 0.62f), V2(0.92f, 0.74f));
            _pveBotTitleText.alignment = TextAlignmentOptions.Center;
            _pveBotStatsText = MakeTxt(card, "BossStats", "—", 16, Color.white, V2(0.10f, 0.26f), V2(0.90f, 0.62f));
            _pveBotStatsText.alignment = TextAlignmentOptions.TopLeft;

            _pvePrevButton = MakeButton(card, "PrevBoss", "←", new Color(0.18f, 0.28f, 0.55f), Color.white, V2(0.10f, 0.08f), V2(0.28f, 0.18f));
            _pveNextButton = MakeButton(card, "NextBoss", "→", new Color(0.18f, 0.28f, 0.55f), Color.white, V2(0.30f, 0.08f), V2(0.48f, 0.18f));
            _pveStartButton = MakeButton(card, "StartBoss", "В бой", new Color(0.14f, 0.42f, 0.18f), Color.white, V2(0.52f, 0.08f), V2(0.90f, 0.18f));

            _pvePrevButton.onClick.AddListener(SelectPrevPveBot);
            _pveNextButton.onClick.AddListener(SelectNextPveBot);
            _pveStartButton.onClick.AddListener(StartSelectedPveBot);

            var toast = MakePanel(card, "ErrorToast", new Color(0.16f, 0.02f, 0.03f, 0.94f), V2(0.08f, 0.02f), V2(0.92f, 0.16f));
            _pveErrorToastCanvasGroup = toast.gameObject.AddComponent<CanvasGroup>();
            _pveErrorToastCanvasGroup.alpha = 0f;
            _pveErrorToastCanvasGroup.blocksRaycasts = false;
            _pveErrorToastCanvasGroup.interactable = false;
            _pveErrorToastText = MakeTxt(toast, "Text", string.Empty, 15, Color.white, V2(0.04f, 0.10f), V2(0.96f, 0.90f));
            _pveErrorToastText.alignment = TextAlignmentOptions.Center;
        }

        private void ShowPveCreateErrorToast(PveCreateFailedException e)
        {
            if (e == null)
            {
                ShowPveErrorToast("Не удалось создать PVE бой.");
                return;
            }

            switch (e.ErrorCode)
            {
                case "not_enough_energy":
                    ShowPveErrorToast($"Не хватает энергии: нужно {Mathf.Max(0, e.Required)}, доступно {Mathf.Max(0, e.Energy)}.");
                    OpenEnergyBuyDialog();
                    break;
                case "not_enough_gold":
                    ShowPveErrorToast($"Не хватает золота: нужно {Mathf.Max(0, e.Required)}, доступно {Mathf.Max(0, e.Gold)}.");
                    break;
                case "not_enough_ore":
                    ShowPveErrorToast($"Не хватает руды: нужно {Mathf.Max(0, e.Required)}, доступно {Mathf.Max(0, e.Ore)}.");
                    break;
                case "not_enough_matter":
                    ShowPveErrorToast($"Не хватает материи: нужно {Mathf.Max(0, e.Required)}, доступно {Mathf.Max(0, e.Matter)}.");
                    break;
                case "not_enough_ingots":
                    ShowPveErrorToast($"Не хватает слитков: нужно {Mathf.Max(0, e.Required)}, доступно {Mathf.Max(0, e.Ingots)}.");
                    break;
                case "not_enough_key_item":
                    ShowPveErrorToast($"Не хватает ключа {e.KeyId}: нужно {Mathf.Max(0, e.Required)}, есть {Mathf.Max(0, e.KeyHave)}.");
                    break;
                case "barrier_locked":
                    ShowPveErrorToast("Этаж закрыт барьером. Вернитесь в шахту и разбейте барьер.");
                    break;
                case "monster_respawn_pending":
                    ShowPveErrorToast("Монстр ещё не возродился. Подождите или используйте Призвать.");
                    break;
                default:
                    ShowPveErrorToast("Не удалось создать PVE бой.\nПопробуйте ещё раз.");
                    break;
            }
        }

        private void ShowPveErrorToast(string message)
        {
            if (_pveErrorToastCanvasGroup == null || _pveErrorToastText == null)
                return;

            _pveErrorToastText.text = string.IsNullOrWhiteSpace(message) ? "Ошибка." : message;
            if (_pveErrorToastRoutine != null)
                StopCoroutine(_pveErrorToastRoutine);
            _pveErrorToastRoutine = StartCoroutine(PveErrorToastRoutine());
        }

        private void OpenEnergyBuyDialog()
        {
            var canvas = GetComponentInChildren<Canvas>(true);
            if (canvas == null) return;
            if (_energyPurchase == null)
            {
                _energyPurchase = new EnergyHeaderPurchaseController(
                    canvas.transform,
                    null,
                    rewardMatterSprite,
                    rewardGoldSprite,
                    _ => Task.CompletedTask,
                    _cts != null ? _cts.Token : CancellationToken.None);
            }

            _energyPurchase.ShowPurchaseDialog();
        }

        private IEnumerator PveErrorToastRoutine()
        {
            if (_pveErrorToastCanvasGroup == null) yield break;
            _pveErrorToastCanvasGroup.alpha = 1f;
            yield return new WaitForSecondsRealtime(2.6f);
            var t = 0f;
            const float fade = 0.22f;
            while (t < fade)
            {
                t += Time.unscaledDeltaTime;
                var k = 1f - Mathf.Clamp01(t / fade);
                if (_pveErrorToastCanvasGroup != null)
                    _pveErrorToastCanvasGroup.alpha = k;
                yield return null;
            }
            if (_pveErrorToastCanvasGroup != null)
                _pveErrorToastCanvasGroup.alpha = 0f;
            _pveErrorToastRoutine = null;
        }

        private Match3SearchingPanel BuildSearchingPanelProcedural(Transform parent)
        {
            var bg = MakePanel(parent, "SearchingPanel", new Color(0f, 0f, 0f, 0.97f),
                V2(0f, 0f), V2(1f, 1f));
            var sp = bg.gameObject.AddComponent<Match3SearchingPanel>();
            sp.statusText = MakeTxt(bg, "ST", "Поиск соперника…", 22, Color.white,
                V2(0.25f, 0.52f), V2(0.75f, 0.62f));
            sp.statusText.alignment = TextAlignmentOptions.Center;
            var btn = MakeButton(bg, "Cancel", "Отмена",
                new Color(0.45f, 0.12f, 0.12f), Color.white, V2(0.35f, 0.40f), V2(0.65f, 0.47f));
            sp.cancelButton = btn;
            return sp;
        }

        private Match3GameOverPanel BuildGameOverPanelProcedural(Transform parent)
        {
            var bg = MakePanel(parent, "GameOverPanel", new Color(0.05f, 0.05f, 0.10f, 0.96f),
                V2(0.22f, 0.24f), V2(0.78f, 0.76f));
            var gop = bg.gameObject.AddComponent<Match3GameOverPanel>();
            MakeImg(bg, "Stripe", new Color(0.35f, 0.28f, 0.12f), V2(0f, 0.85f), V2(1f, 1f));
            gop.titleText = MakeTxt(bg, "Title", "Победа!", 38, Color.white,
                V2(0.05f, 0.60f), V2(0.95f, 0.88f));
            gop.titleText.alignment = TextAlignmentOptions.Center;
            gop.rewardText = MakeTxt(bg, "Reward", "+100 опыта\n+50 золота", 19,
                new Color(1f, 0.90f, 0.30f), V2(0.05f, 0.33f), V2(0.95f, 0.60f));
            gop.rewardText.alignment = TextAlignmentOptions.Center;
            var backBtn = MakeButton(bg, "Back", "В главное меню",
                new Color(0.18f, 0.28f, 0.55f), Color.white, V2(0.15f, 0.06f), V2(0.85f, 0.28f));
            gop.backButton = backBtn;
            return gop;
        }

        private static void BuildLegend(RectTransform parent, Vector2 aMin, Vector2 aMax)
        {
            var bg = MakePanel(parent, "Legend", new Color(0.09f, 0.09f, 0.16f, 0.6f), aMin, aMax);
            var rows = new[]
            {
                ("♦", new Color(0.90f, 0.18f, 0.18f), "+5 мп/камень"),
                ("♦", new Color(0.95f, 0.82f, 0.12f), "+3 мп/камень"),
                ("●", new Color(0.18f, 0.80f, 0.18f), "+1 мп/камень"),
                ("☠", new Color(0.60f, 0.60f, 0.62f), "-5 жзн сопернику"),
                ("✝", new Color(0.90f, 0.75f, 0.15f), "+1 жзнь вам"),
            };
            float rh = 1f / rows.Length;
            for (int i = 0; i < rows.Length; i++)
            {
                var (sym, col, desc) = rows[i];
                float y0 = 1f - (i + 1) * rh, y1 = 1f - i * rh;
                var s = MakeTxt(bg, $"S{i}", sym,  13, col,        V2(0.02f, y0), V2(0.16f, y1));
                s.alignment = TextAlignmentOptions.Center;
                MakeTxt(bg, $"D{i}", desc, 10, Color.white, V2(0.18f, y0), V2(0.98f, y1));
            }
        }

        // ─── Ability Callbacks ────────────────────────────────────────────────────

        private bool IsAbilityAvailable(AbilityType ability)
        {
            return _myStats.mana >= GetAbilityCost(ability) && GetAbilityCooldown(ability) == 0;
        }

        private bool HasAffix(string affixId)
        {
            return !string.IsNullOrWhiteSpace(_activePveAffix) &&
                   string.Equals(_activePveAffix, affixId, StringComparison.OrdinalIgnoreCase);
        }

        private int AbilityCostBonus()
        {
            return HasAffix("frozen") ? FrozenAffixAbilityPenalty : 0;
        }

        private int GetCrossAbilityCost() => CrossAbilityCost + AbilityCostBonus();
        private int GetSquareAbilityCost() => SquareAbilityCost + AbilityCostBonus();
        private int GetPetardAbilityCost() => PetardAbilityCost + AbilityCostBonus();
        private int GetShieldAbilityCost() => ShieldAbilityCost + AbilityCostBonus();
        private int GetFuryAbilityCost() => FuryAbilityCost + AbilityCostBonus();

        private int GetAbilityCostByActionType(int actionType)
        {
            return actionType switch
            {
                2 => GetCrossAbilityCost(),
                3 => GetSquareAbilityCost(),
                4 => GetPetardAbilityCost(),
                5 => GetShieldAbilityCost(),
                6 => GetFuryAbilityCost(),
                _ => 0,
            };
        }

        /// <summary>
        /// Сколько маны актёр потратил на способность в этом синке.
        /// Нужно, чтобы попап показывал ману с камней, а не net после вычета cost.
        /// </summary>
        private int AbilityManaSpentForUser(M3BoardSyncMsg msg, string userId)
        {
            if (msg == null || string.IsNullOrEmpty(userId)) return 0;
            if (msg.actionType < 2 || msg.actionType > 6) return 0;
            var actor = string.IsNullOrEmpty(msg.actionActorUserId) ? msg.activeUserId : msg.actionActorUserId;
            if (!string.Equals(actor, userId, StringComparison.Ordinal)) return 0;
            return Mathf.Max(0, GetAbilityCostByActionType(msg.actionType));
        }

        private int GetAbilityCost(AbilityType ability)
        {
            return ability switch
            {
                AbilityType.Petard => GetPetardAbilityCost(),
                AbilityType.Cross => GetCrossAbilityCost(),
                AbilityType.Square => GetSquareAbilityCost(),
                AbilityType.Shield => GetShieldAbilityCost(),
                AbilityType.Fury => GetFuryAbilityCost(),
                _ => 0,
            };
        }

        private void UpdateAffixHud()
        {
            if (_hud == null)
                return;

            string title = string.Empty;
            string effect = string.Empty;
            Sprite iconSprite = null;
            var found = affixCatalog != null && affixCatalog.TryGet(_activePveAffix, out title, out effect, out iconSprite);
            if (!found)
            {
                found = AffixCatalog.TryGetBuiltin(_activePveAffix, out title, out effect);
                iconSprite = null;
            }
            if (_raceAffixRules)
            {
                if (HasAffix("bare_current"))
                    effect = "Камни дают вдвое меньше маны, минимум 1. Бомбочки снимают вдвое больше маны.";
                else if (HasAffix("mana_vampire"))
                    effect = "Каждый уничтоженный анкх даёт сопернику 2 маны и по-прежнему заряжает петарду.";
                else if (HasAffix("overload"))
                    effect = "Камни дают по 1 мане до прибавки за ходы.";
            }
            var icon = string.IsNullOrWhiteSpace(title) ? string.Empty : title.Substring(0, 1).ToUpperInvariant();
            _hud.SetAffixInfo(icon, found && !string.IsNullOrWhiteSpace(title) ? (title + ": " + effect) : string.Empty,
                iconSprite, _activePvpAuraAffix && found ? title : null);
        }

        private int GetAbilityCooldown(AbilityType ability)
        {
            return ability switch
            {
                AbilityType.Petard => _myStats.petardCooldown,
                AbilityType.Cross => _myStats.crossCooldown,
                AbilityType.Square => _myStats.squareCooldown,
                AbilityType.Shield => _myStats.shieldCooldown,
                AbilityType.Fury => _myStats.furyCooldown,
                _ => 0,
            };
        }

        private void SelectOrToggleAbility(AbilityType ability)
        {
            if (_pendingAbility.HasValue && _pendingAbility.Value == ability)
            {
                _pendingAbility = null;
                ClearAbilityAim();
                _abilityPanel?.SetSelectedAbility(null);
                _abilityPanel?.ShowHint(false);
                RefreshAbilityUi(_isMyTurn, _gameEnded);
                return;
            }

            if (!IsAbilityAvailable(ability)) return;
            ClearAbilityAim();
            _pendingAbility = ability;
            _abilityPanel?.SetSelectedAbility(ability);
            _selX = _selY = -1;
            _boardView?.ClearSelections();
            _abilityPanel?.ShowHint(true);
            RefreshAbilityUi(_isMyTurn, _gameEnded);
        }

        private void OnPetardClicked()
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            ExecuteAbility(AbilityType.Petard, -1, -1);
        }

        private void OnCrossClicked()
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            SelectOrToggleAbility(AbilityType.Cross);
        }

        private void OnSquareClicked()
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            SelectOrToggleAbility(AbilityType.Square);
        }

        private void OnShieldClicked()
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            ExecuteAbility(AbilityType.Shield, -1, -1);
        }

        private void OnFuryClicked()
        {
            if (!_isMyTurn || _gameEnded || _inputBlocked || !CanSendGameplayInput) return;
            ExecuteAbility(AbilityType.Fury, -1, -1);
        }

        // ═════════════════════════════════════════════════════════════════════════
        // UI Factory Helpers
        // ═════════════════════════════════════════════════════════════════════════

        private static Vector2 V2(float x, float y) => new Vector2(x, y);

        private static TMP_FontAsset _defaultFont;
        private static TMP_FontAsset DefaultFont
        {
            get
            {
                if (_defaultFont != null) return _defaultFont;
                _defaultFont = TMP_Settings.defaultFontAsset;
                return _defaultFont;
            }
        }

        private static RectTransform MakePanel(Transform p, string name, Color color,
            Vector2 aMin, Vector2 aMax)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(p, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            if (color.a > 0.001f) go.AddComponent<Image>().color = color;
            return rt;
        }

        private static RectTransform MakeImg(Transform p, string name, Color color,
            Vector2 aMin, Vector2 aMax)
        {
            var rt = MakePanel(p, name, Color.clear, aMin, aMax);
            rt.gameObject.AddComponent<Image>().color = color;
            return rt;
        }

        private static RectTransform MakeImg(RectTransform p, string name, Color color,
            Vector2 aMin, Vector2 aMax) => MakeImg((Transform)p, name, color, aMin, aMax);

        private static TMP_Text MakeTxt(Transform p, string name, string text,
            int size, Color color, Vector2 aMin, Vector2 aMax)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(p, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var t = go.AddComponent<TextMeshProUGUI>();
            t.text = text; t.font = DefaultFont; t.fontSize = size; t.color = color;
            t.alignment = TextAlignmentOptions.Left;
            return t;
        }

        private static TMP_Text MakeTxt(RectTransform p, string name, string text,
            int size, Color color, Vector2 aMin, Vector2 aMax)
            => MakeTxt((Transform)p, name, text, size, color, aMin, aMax);

        private static Button MakeButton(Transform p, string name, string label,
            Color bgColor, Color textColor, Vector2 aMin, Vector2 aMax)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(p, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var img = go.AddComponent<Image>(); img.color = bgColor;
            var btn = go.AddComponent<Button>(); btn.targetGraphic = img;
            var cb = btn.colors;
            cb.highlightedColor = Color.Lerp(bgColor, Color.white, 0.15f);
            cb.pressedColor     = Color.Lerp(bgColor, Color.black, 0.18f);
            cb.disabledColor    = new Color(bgColor.r * 0.45f, bgColor.g * 0.45f, bgColor.b * 0.45f, 0.7f);
            btn.colors = cb;
            if (!string.IsNullOrEmpty(label))
            {
                var lbl = MakeTxt(go.transform, "Lbl", label, 15, textColor, V2(0.04f, 0), V2(0.96f, 1));
                lbl.alignment = TextAlignmentOptions.Center;
            }
            return btn;
        }

        private static Button MakeButton(RectTransform p, string name, string label,
            Color bgColor, Color textColor, Vector2 aMin, Vector2 aMax)
            => MakeButton((Transform)p, name, label, bgColor, textColor, aMin, aMax);

        private static Image BuildBar(Transform p, string name, Color fillColor,
            Vector2 aMin, Vector2 aMax)
        {
            var frameGo = new GameObject(name + "Frame");
            var frameRt = frameGo.AddComponent<RectTransform>();
            frameRt.SetParent(p, false);
            frameRt.anchorMin = aMin; frameRt.anchorMax = aMax;
            frameRt.offsetMin = frameRt.offsetMax = Vector2.zero;
            frameGo.AddComponent<Image>().color = new Color(0.02f, 0.02f, 0.03f, 0.98f);

            var trackGo = new GameObject(name + "Track");
            var trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.SetParent(frameGo.transform, false);
            trackRt.anchorMin = Vector2.zero; trackRt.anchorMax = Vector2.one;
            trackRt.offsetMin = new Vector2(2, 2); trackRt.offsetMax = new Vector2(-2, -2);
            trackGo.AddComponent<Image>().color = new Color(0.10f, 0.10f, 0.12f, 0.95f);

            var fillGo = new GameObject(name + "Fill");
            var fillRt = fillGo.AddComponent<RectTransform>();
            fillRt.SetParent(trackGo.transform, false);
            fillRt.anchorMin = Vector2.zero; fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = new Vector2(1, 1); fillRt.offsetMax = new Vector2(-1, -1);
            var fillImg = fillGo.AddComponent<Image>();
            fillImg.color = fillColor; fillImg.type = Image.Type.Filled;
            fillImg.fillMethod = Image.FillMethod.Horizontal; fillImg.fillAmount = 1f;
            return fillImg;
        }

        private static Image BuildBar(RectTransform p, string name, Color fillColor,
            Vector2 aMin, Vector2 aMax) => BuildBar((Transform)p, name, fillColor, aMin, aMax);

        [Serializable]
        private sealed class PveCreateRpcResponse
        {
            public bool ok;
            public string request_id;
            public MineAdmissionWallet admission_wallet;
            public string match_id;
            public string bot_id;
            public string bot_name;
            public string bot_user_id;
            public string affix;
            public string err;
            public int required;
            public int energy;
            public int energy_max;
            public int gold;
            public long ore;
            public long matter;
            public long ingots;
            public string key_id;
            public long have;
        }

        private sealed class PveCreateFailedException : Exception
        {
            public string ErrorCode { get; }
            public int Required { get; }
            public int Energy { get; }
            public int Gold { get; }
            public long Ore { get; }
            public long Matter { get; }
            public long Ingots { get; }
            public string KeyId { get; }
            public long KeyHave { get; }

            public PveCreateFailedException(string errorCode, PveCreateRpcResponse response)
                : base("pve_create_failed (" + (string.IsNullOrWhiteSpace(errorCode) ? "unknown" : errorCode) + ")")
            {
                ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "unknown" : errorCode;
                Required = response != null ? response.required : 0;
                Energy = response != null ? response.energy : 0;
                Gold = response != null ? response.gold : 0;
                Ore = response != null ? response.ore : 0;
                Matter = response != null ? response.matter : 0;
                Ingots = response != null ? response.ingots : 0;
                KeyId = response != null ? response.key_id : null;
                KeyHave = response != null ? response.have : 0;
            }
        }

        [Serializable]
        private sealed class PveCreateRpcRequest
        {
            public int relic_catalog_version, turn_protocol;
            public string request_id;
            public string bot_id;
            public int floor;
            public string difficulty;
            public int session_epoch;
        }

        [Serializable]
        private sealed class SessionEpochRpcPayload
        {
            public int session_epoch;
        }

        [Serializable]
        private sealed class RaceCreateRpcResponse
        {
            public bool ok;
            public bool bots_disabled, entry_refunded;
            public string match_id;
            public string bot_id;
            public string bot_name;
            public string bot_user_id;
            public int race_goal_mana;
            public string err;
        }

        [Serializable]
        private sealed class RaceSearchInfo
        {
            public bool ok, bot_available;
            public int bot_wait_seconds;
            public string err;
            // Servers before configurable bot substitution omit both fields.
            public bool BotAvailable => bot_wait_seconds <= 0 || bot_available;
            public int BotWaitSeconds => bot_wait_seconds > 0 ? bot_wait_seconds : 20;
        }

        [Serializable] private sealed class RaceCreateRpcRequest { public int session_epoch; public string request_id; public bool keep_entry_for_human; }

        [Serializable]
        private sealed class AchievementSyncRpcResponse
        {
            public bool ok;
            public AchievementProgressStorage.StringIntPair[] achievement_stats_flat;
            public string[] achievement_claimed;
            public string err;
        }

        [Serializable]
        private sealed class PveCatalogRpcResponse
        {
            public bool ok;
            public PveProgressInfo progression;
            public PveBotInfo[] bots;
            public string err;
        }

        [Serializable]
        private sealed class PveProgressInfo
        {
            public int level = 1;
            public int xp;
            public int gold;
            public MineProgressInfo mine;
        }

        [Serializable]
        private sealed class MineProgressInfo
        {
            public string current_difficulty = "easy";
        }

        [Serializable]
        private sealed class PveBotInfo
        {
            public MineAdmissionCost[] cost_attack;
            public string id;
            public string name;
            public int difficulty;
            public int floor;
            public bool is_boss;
            public int hp_bonus;
            public int start_mana;
            public int reward_xp;
            public int reward_gold;
            public int reward_ore;
        }
    }
}
