using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.Character;
using Project.Match3;
using Project.Mine3D;
using Project.Nakama;
using Project.Audio;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.UI
{
    [DisallowMultipleComponent]
    public sealed class MineSceneController : MonoBehaviour
    {
        [SerializeField] private MonsterCatalog monsterCatalog;
        [SerializeField] private MonsterFrameCatalog monsterFrameCatalog;
        [SerializeField] private AffixCatalog affixCatalog;
        [Tooltip("Иконки ingot_*/свитков в превью наград (как в мастерской). Пусто — в редакторе грузится MainItemCatalog.asset.")]
        [SerializeField] private ItemCatalog itemCatalog;
        [SerializeField] private Sprite keyIconSprite;
        [SerializeField] private Sprite oreIconSprite;
        [SerializeField] private Sprite goldIconSprite;
        [SerializeField] private Sprite matterIconSprite;
        [SerializeField] private Sprite ingotsIconSprite;
        [SerializeField] private Sprite expIconSprite;
        [Tooltip("Иконка энергии (стоимость боя/прогона). Если пусто — energy.png из resources_hud.")]
        [SerializeField] private Sprite energyIconSprite;
        [Tooltip("Награды модалки: рецепт (blueprint), общий fallback.")]
        [SerializeField] private Sprite blueprintIconSprite;
        [Tooltip("Иконка рецепта зелёного качества (награда reward_blueprint = green).")]
        [SerializeField] private Sprite recipeGreenSprite;
        [Tooltip("Иконка рецепта синего качества (reward_blueprint = blue).")]
        [SerializeField] private Sprite recipeBlueSprite;
        [Tooltip("Иконка рецепта фиолетового качества (reward_blueprint = purple).")]
        [SerializeField] private Sprite recipePurpleSprite;
        [Tooltip("Иконка золотого рецепта (reward_blueprint = gold).")]
        [SerializeField] private Sprite recipeGoldSprite;
        [Header("Иконки слотов экипировки (8 слотов, порядок как EquipmentSlotId)")]
        [SerializeField] private Sprite slotHelmetSprite;
        [SerializeField] private Sprite slotShouldersSprite;
        [SerializeField] private Sprite slotChestSprite;
        [SerializeField] private Sprite slotGlovesSprite;
        [SerializeField] private Sprite slotLegsSprite;
        [SerializeField] private Sprite slotFeetSprite;
        [SerializeField] private Sprite slotWeaponLeftSprite;
        [SerializeField] private Sprite slotWeaponRightSprite;
        [Tooltip("Награды модалки: шанс тессеракта. Если пусто — matter или tesseract.png.")]
        [SerializeField] private Sprite tesseractIconSprite;
        [Tooltip("Необязательно: если пусто, загружается Resources/UI/MonsterModal.")]
        [SerializeField] private GameObject monsterModalPrefab;
        [Tooltip("Иконка свистка у таймера респауна на этаже. Если пусто — символ в тексте.")]
        [SerializeField] private Sprite summonWhistleIconSprite;
        private const string RpcPveCatalogGet = "duel_match3_pve_catalog_get";
        private const string RpcMineSummon = "duel_mine_summon";
        private const string RpcMineAffixReroll = "duel_mine_affix_reroll";
        private const string RpcMineBarrierUnlock = "duel_mine_barrier_unlock";
        private const string RpcMineSetDifficulty = "duel_mine_set_difficulty";
        private const string MineCatalogCacheKey = "nakama.cache.mine_catalog_pve_v1";
        private const string DifficultyTabsRootName = "DifficultyTabs";
        private const int SummonEnergyCost = 5;
        private const int SummonGoldCost = 50;
        private const float CountdownTickSeconds = 1f;
        private const float ServerRefreshIntervalSeconds = 15f;
        private const float ResourcesRefreshIntervalSeconds = 5f;
        private const string DuelMatch3SceneName = "DuelMatch3";
        private const string HudKeyIconAssetPath = "Assets/_Project/img/resources_hud/key.png";
        private const string HudOreIconAssetPath = "Assets/_Project/img/resources_hud/ore.png";
        private const string HudGoldIconAssetPath = "Assets/_Project/img/resources_hud/gold.png";
        private const string HudMatterIconAssetPath = "Assets/_Project/img/resources_hud/matter.png";
        private const string HudIngotsIconAssetPath = "Assets/_Project/img/resources_hud/ingots.png";
        private const string HudExpIconAssetPath = "Assets/_Project/img/resources_hud/exp.png";
        private const string HudEnergyIconAssetPath = "Assets/_Project/img/resources_hud/energy.png";
        private const string HudBlueprintIconAssetPath = "Assets/_Project/img/resources_hud/blueprint.png";
        private const string HudTesseractIconAssetPath = "Assets/_Project/Resources/Expedition/Items/tesseract.png";
        private const string HudWhistleIconAssetPath = "Assets/_Project/img/resources_hud/whistle.png";
        private const float BarrierDismissButtonMaxWidth = 450f;
        /// <summary>Пропорции кнопок футера модалки (как у спрайта 230×65).</summary>
        private const float ModalFooterButtonAspect = 230f / 65f;
        private const float InsufficientResourcesToastSeconds = 1.6f;
        private const string MineFooterRowName = "MineFooterRow";
        private static readonly Color BarrierDismissLabelColor = new Color(224f / 255f, 204f / 255f, 137f / 255f, 1f);
        /// <summary>Цвет фона кнопки монстра (#29781B).</summary>
        private static readonly Color MonsterButtonFrameColor = new Color(0x29 / 255f, 0x78 / 255f, 0x1B / 255f, 1f);
        private const float MonsterButtonInset = 40f;

        private readonly Dictionary<int, FloorRowRefs> _rows = new();
        private readonly Dictionary<int, Button> _liftButtons = new();
        private readonly Dictionary<int, PveBotInfo> _botByFloor = new();
        private readonly Dictionary<int, MineFloorInfo> _mineByFloor = new();
        private string _difficulty = "easy";
        private string _rewardRulesDifficulty;
        private bool _hasRewardRules;
        private float _rewardMultiplier = 1, _bossIngotMultiplier = 2;
        private MineSummonTerms _summonTerms, _modalSummonTerms, _summonConfirmTerms;
        private string _summonConfirmDifficulty;
        private readonly Dictionary<int, BarrierRequirement> _serverBarrierTerms = new();
        private string _barrierRulesDifficulty;
        private int _barrierMultiplier = 1;
        private BarrierRequirement _modalBarrierTerms;
        private int _unlockedEasy = 1;
        private int _unlockedMedium;
        private int _unlockedHard;
        private bool _setDifficultyInFlight;
        private Transform _difficultyTabsRoot;
        private readonly Dictionary<string, Button> _difficultyButtons = new();
        private readonly Dictionary<string, UiNeonPulseOutline> _difficultyNeon = new();
        private readonly Dictionary<string, CanvasGroup> _difficultyCanvasGroups = new();
        private readonly Dictionary<string, Text> _difficultyLabels = new();
        private CancellationTokenSource _cts;
        private ScrollRect _cardsScroll;
        private ExpeditionMinePresentation _expeditionPresentation;

        private GameObject _modalRoot;
        private Text _modalTitle;
        private Text _modalSupplementalInfo;
        private Text _modalBarrierInfo;
        private Button _modalFightButton;
        private Button _modalDismissButton;
        private Button _modalCloseButton;
        private Image _modalAffixIcon;
        private Text _modalAffixIconText;
        private Text _modalAffixTitleText;
        private Text _modalAffixDescriptionText;
        private Text[] _modalStatTexts;
        private GameObject _monsterContentRoot;
        private GameObject _barrierContentRoot;
        private Text _modalMonsterRewardsTitle;
        private RectTransform _modalMonsterRewardsColumnsRoot;
        private Font _modalMonsterRewardsValueFont;
        private RectTransform _modalBarrierRequirementsRoot;
        private Text _modalBarrierRequirementsTitle;
        private HorizontalLayoutGroup _modalFooterHorizontalLayout;
        private LayoutElement _modalDismissLayoutElement;
        private Text _modalDismissLabel;
        private bool _modalFooterLayoutCached;
        private TextAnchor _modalFooterDefaultChildAlignment;
        private bool _modalFooterDefaultChildForceExpandWidth;
        private float _modalDismissDefaultPreferredWidth;
        private float _modalDismissDefaultPreferredHeight;
        private float _modalDismissDefaultFlexibleWidth;
        private float _modalDismissDefaultFlexibleHeight;
        private Color _modalDismissDefaultLabelColor;
        private GameObject _summonConfirmRoot;
        private Text _summonConfirmMessageText;
        private int _summonConfirmFloor;
        private GameObject _insufficientResourcesToastRoot;
        private Text _insufficientResourcesToastText;
        private Coroutine _insufficientResourcesToastRoutine;
        private int _monsterModalPresentGeneration;
        private int _selectedFloor;
        private bool _modalCanSummon;
        private bool _modalCanUnlock;
        private bool _refreshInFlight;
        private bool _summonInFlight;
        private bool _rerollInFlight;
        private bool _unlockInFlight;
        private float _countdownAccumulator;
        private float _serverRefreshAccumulator;
        private float _resourcesRefreshAccumulator;
        private ProgressionInfo _progression;
        private PlayerResourcesRpcResponse _lastResources;
        /// <summary>Сервер: duel_character_get learned_recipe_ids — для скрытия строки рецепта в модалке монстра.</summary>
        private string[] _cachedLearnedRecipeIds = Array.Empty<string>();
        private EnergyHeaderPurchaseController _energyHeaderPurchase;
        private RectTransform _expeditionEnergyModalHost;
        private Transform _headerResourcesRoot;
        private Sprite _lockSprite;
        private Sprite _oreSprite;
        private Sprite _goldSprite;
        private Sprite _matterSprite;
        private Sprite _ingotsSprite;
        private Sprite _expSprite;
        private Sprite _blueprintSprite;
        private Sprite _tesseractSprite;
        private Sprite _energySprite;
        private readonly ResourceValueBinding _energyBinding = new("Energy");
        private readonly ResourceValueBinding _oreBinding = new("ore");
        private readonly ResourceValueBinding _goldBinding = new("Gold");
        private readonly ResourceValueBinding _ingotsBinding = new("ingots");
        private readonly ResourceValueBinding _matterBinding = new("matter");
        private readonly ResourceValueBinding _keysBinding = new("keys");
        /// <summary>Синхрон с MINE_BARRIER_REQUIREMENTS в duel_match3.lua (solo.md × ~1,4).</summary>
        private static readonly Dictionary<int, BarrierRequirement> BarrierRequirements = new()
        {
            [2] = new BarrierRequirement { ore = 140 },
            [3] = new BarrierRequirement { ore = 490 },
            [4] = new BarrierRequirement { ore = 1120 },
            [5] = new BarrierRequirement { ore = 2100, gold = 2800 },
            [6] = new BarrierRequirement { ore = 3500 },
            [7] = new BarrierRequirement { ore = 5320, gold = 6500 },
            [8] = new BarrierRequirement { ore = 7700 },
            [9] = new BarrierRequirement { ore = 10500, gold = 14000 },
            [10] = new BarrierRequirement { ore = 14000, gold = 17000 },
            [11] = new BarrierRequirement { ore = 18200, gold = 22000 },
            [12] = new BarrierRequirement { ore = 23800, matter = 300, gold = 35000 },
        };

        /// <summary>Не-боссы: этажи 1,2,3,5,6,7,9,11 (10 без дропа — пересечение с босс-этажами). См. duel_match3.lua MINE_RECIPE_DROP_FLOORS.</summary>
        private static readonly int[] MineRecipeDropFloors = { 1, 2, 3, 5, 6, 7, 9, 11 };

        private static int MineRecipeDropChancePercent(int floor)
        {
            for (var i = 0; i < MineRecipeDropFloors.Length; i++)
            {
                if (MineRecipeDropFloors[i] == floor)
                    return 50 - i * 5;
            }

            return 0;
        }

        /// <summary>В id свитка всегда t1 (экип только T1). Сложность кодируется цветом green/blue/purple.</summary>
        private static int MineTierFromDifficulty(string difficulty) => 1;

        /// <summary>Ожидаемый def_id свитка с монстра этого этажа (сервер: mine_recipe_item_id_for_floor_index). Иначе null.</summary>
        private static string MineExpectedRecipeItemId(int floor, string difficulty)
        {
            var idx = -1;
            for (var i = 0; i < MineRecipeDropFloors.Length; i++)
            {
                if (MineRecipeDropFloors[i] == floor)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
                return null;
            var slots = new[]
            {
                "Helmet", "Chest", "Gloves", "WeaponLeft", "WeaponRight", "Legs", "Shoulders", "Feet"
            };
            if (idx >= slots.Length)
                return null;
            string color;
            if (string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                color = "blue";
            else if (string.Equals(difficulty, "hard", StringComparison.OrdinalIgnoreCase))
                color = "purple";
            else
                color = "green";
            var tier = MineTierFromDifficulty(difficulty);
            return "recipe_drop_t" + tier + "_" + color + "_" + slots[idx];
        }

        /// <summary>Точное совпадение def_id свитка: recipe_drop_t{тир}_{цвет}_{Slot}.</summary>
        private static bool MineRecipeDropLearned(string expectedRecipeItemId, string[] learned)
        {
            if (string.IsNullOrEmpty(expectedRecipeItemId) || learned == null || learned.Length == 0)
                return false;
            for (var i = 0; i < learned.Length; i++)
            {
                var x = learned[i];
                if (string.IsNullOrEmpty(x))
                    continue;
                if (string.Equals(x, expectedRecipeItemId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>Доля выпадения слитка с обычного монстра (§4.4 / ingot_drop_chance_non_boss в duel_match3.lua).</summary>
        private static float IngotDropChanceNonBoss(int floor)
        {
            var f = Mathf.Clamp(floor, 1, 12);
            var r = f % 4;
            if (r == 1) return 0.25f;
            if (r == 2) return 0.5f;
            if (r == 3) return 0.75f;
            return 1f;
        }

        private int ScaleMineReward(int amount)
        {
            var multiplier = _hasRewardRules && string.Equals(_rewardRulesDifficulty, _difficulty, StringComparison.Ordinal)
                ? _rewardMultiplier : MineRewardFormat.RewardMultiplier(_difficulty);
            return ScaleRewardFactor(amount, multiplier);
        }

        private static int ScaleRewardFactor(int amount, float multiplier) =>
            (int)Math.Min(int.MaxValue, Math.Max(0, Math.Ceiling((double)Math.Max(0, amount) * multiplier)));

        private bool IsMine3DScene =>
            string.Equals(SceneManager.GetActiveScene().name, "MineScene3D", StringComparison.OrdinalIgnoreCase);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void RegisterSceneHook()
        {
            SceneManager.sceneLoaded -= OnSceneLoadedInstall;
            SceneManager.sceneLoaded += OnSceneLoadedInstall;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoInstall()
        {
            // AfterSceneLoad срабатывает в основном для первой сцены; дальше — sceneLoaded.
            TryAutoInstallForActiveScene();
        }

        private static void OnSceneLoadedInstall(Scene scene, LoadSceneMode mode)
        {
            TryAutoInstallForActiveScene();
        }

        /// <summary>Ставит MineSceneController на MineScene / MineScene3D (в т.ч. после LoadScene с MainMenu).</summary>
        public static MineSceneController EnsureInstalled()
        {
            var existing = FindFirstObjectByType<MineSceneController>(FindObjectsInactive.Include);
            if (existing != null)
                return existing;

            var scene = SceneManager.GetActiveScene();
            var isMine2D = string.Equals(scene.name, "MineScene", StringComparison.OrdinalIgnoreCase);
            var isMine3D = string.Equals(scene.name, "MineScene3D", StringComparison.OrdinalIgnoreCase);
            if (!isMine2D && !isMine3D)
                return null;

            var go = new GameObject("MineSceneController");
            return go.AddComponent<MineSceneController>();
        }

        private static void TryAutoInstallForActiveScene() => EnsureInstalled();

        private void Awake()
        {
            if (affixCatalog == null)
                affixCatalog = Resources.Load<AffixCatalog>("Match3/AffixCatalog");
            EnsureHudIconReferences();
            _cardsScroll = FindFirstObjectByType<ScrollRect>(FindObjectsInactive.Include);
            CacheRows();
            EnsureModal();
            EnsureSummonConfirmDialog();
            EnsureDifficultyTabs();
            EnsureHeaderResources();
            EnsureExpeditionPresentation();
            TryApplyCachedMineCatalogSnapshot();
        }

        private void OnEnable()
        {
            _cts = new CancellationTokenSource();
            PlayerResourcesService.CachedResourcesChanged += RenderCachedWallet;
            PlayerResourcesService.DisplayChanged += RenderCachedWallet;
            _ = RefreshAsync(_cts.Token);
            _ = RefreshResourcesAsync(_cts.Token);
            _ = RefreshLearnedRecipesAsync(_cts.Token);
            TryInstallEnergyHeaderPurchase();
        }

        private void OnDisable()
        {
            PlayerResourcesService.CachedResourcesChanged -= RenderCachedWallet;
            PlayerResourcesService.DisplayChanged -= RenderCachedWallet;
            _energyHeaderPurchase = null;
            if (_expeditionEnergyModalHost != null)
            {
                Destroy(_expeditionEnergyModalHost.gameObject);
                _expeditionEnergyModalHost = null;
            }
            if (_insufficientResourcesToastRoutine != null)
            {
                StopCoroutine(_insufficientResourcesToastRoutine);
                _insufficientResourcesToastRoutine = null;
            }
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            _refreshInFlight = false;
            _summonInFlight = false;
            _rerollInFlight = false;
            _unlockInFlight = false;
            _setDifficultyInFlight = false;
            _countdownAccumulator = 0f;
            _serverRefreshAccumulator = 0f;
            _resourcesRefreshAccumulator = 0f;
        }

        private void Update()
        {
            if (_rows.Count == 0 || _cts == null || _cts.IsCancellationRequested)
                return;

            var dt = Mathf.Max(0f, Time.unscaledDeltaTime);
            _countdownAccumulator += dt;
            _serverRefreshAccumulator += dt;
            _resourcesRefreshAccumulator += dt;

            var changed = false;
            while (_countdownAccumulator >= CountdownTickSeconds)
            {
                _countdownAccumulator -= CountdownTickSeconds;
                foreach (var kv in _mineByFloor)
                {
                    var floorInfo = kv.Value;
                    if (floorInfo == null || floorInfo.respawn_left_seconds <= 0) continue;
                    floorInfo.respawn_left_seconds = Mathf.Max(0, floorInfo.respawn_left_seconds - 1);
                    changed = true;
                }
            }

            if (changed)
            {
                ApplyRows();
                if (_modalRoot != null && _modalRoot.activeSelf)
                    RefreshOpenMonsterModalRespawnOnly();
            }

            if (_serverRefreshAccumulator >= ServerRefreshIntervalSeconds && !_refreshInFlight)
            {
                _serverRefreshAccumulator = 0f;
                _ = RefreshAsync(_cts.Token);
            }

            if (_resourcesRefreshAccumulator >= ResourcesRefreshIntervalSeconds)
            {
                _resourcesRefreshAccumulator = 0f;
                _ = RefreshResourcesAsync(_cts.Token);
                _ = RefreshLearnedRecipesAsync(_cts.Token);
            }
        }

        private async Task RefreshAsync(CancellationToken ct)
        {
            if (_refreshInFlight) return;
            _refreshInFlight = true;
            try
            {
                if (NakamaBootstrap.Instance == null) return;
                await NakamaBootstrap.Instance.EnsureConnectedAsync(ct);
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;

                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    NakamaBootstrap.Instance.Session, RpcPveCatalogGet, "{}", canceller: ct);
                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload)) return;

                ApplyMineCatalogPayload(payload);
                PlayerPrefs.SetString(MineCatalogCacheKey, payload);
                PlayerPrefs.Save();
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Refresh failed: " + e.Message);
            }
            finally
            {
                _refreshInFlight = false;
            }
        }

        private void TryApplyCachedMineCatalogSnapshot()
        {
            try
            {
                var json = PlayerPrefs.GetString(MineCatalogCacheKey, "");
                if (string.IsNullOrWhiteSpace(json))
                    return;
                ApplyMineCatalogPayload(json);
            }
            catch
            {
                // ignored
            }
        }

        private void ApplyMineCatalogPayload(string payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
                return;
            var model = JsonUtility.FromJson<MineCatalogResponse>(payload);
            if (model == null || !model.ok)
                return;
            _progression = model.progression;

            _botByFloor.Clear();
            _mineByFloor.Clear();
            if (model.bots != null)
            {
                foreach (var b in model.bots)
                {
                    if (b == null) continue;
                    _botByFloor[Mathf.Max(1, b.floor)] = b;
                }
            }
            if (model.mine_floors != null)
            {
                foreach (var m in model.mine_floors)
                {
                    if (m == null) continue;
                    _mineByFloor[Mathf.Max(1, m.floor)] = m;
                }
            }
            _difficulty = model.mine_difficulty;
            if (string.IsNullOrWhiteSpace(_difficulty))
                _difficulty = model.progression != null && model.progression.mine != null ? model.progression.mine.current_difficulty : "easy";
            if (string.IsNullOrWhiteSpace(_difficulty))
                _difficulty = "easy";
            _rewardRulesDifficulty = _difficulty;
            _hasRewardRules = model.reward_rules_schema == 1;
            _rewardMultiplier = _hasRewardRules ? Mathf.Max(0, model.reward_mul) : MineRewardFormat.RewardMultiplier(_difficulty);
            _bossIngotMultiplier = _hasRewardRules ? Mathf.Max(0, model.boss_ingot_multiplier) : 2;
            _summonTerms = model.summon_terms;
            _barrierRulesDifficulty = _difficulty;
            _barrierMultiplier = model.reward_rules_schema == 1 ? Math.Max(0, model.barrier_cost_multiplier) : BarrierCostMultiplier(_difficulty);
            _serverBarrierTerms.Clear();
            if (model.barrier_terms != null)
                foreach (var term in model.barrier_terms)
                    if (term != null && term.schema == 1 && term.floor >= 2 && term.floor <= 12) _serverBarrierTerms[term.floor] = term;
            ApplyUnlockedFromCatalog(model);
            EnsureMissingFloorEntries();

            if (IsMine3DScene)
            {
                // Не откатываем optimistic-поворот, пока идёт SetDifficulty RPC.
                if (!_setDifficultyInFlight)
                {
                    SyncMine3DShaftDifficulty(_difficulty, animated: false);
                    RebindMine3DRowsAfterDifficultyChange();
                }
            }

            ApplyRows();
            ApplyDifficultyTabVisuals();
            ApplyResourcesFallbackFromProgression();
            if (_modalRoot != null && _modalRoot.activeSelf
                && _monsterContentRoot != null && _monsterContentRoot.activeSelf)
            {
                RefreshOpenMonsterModalRespawnOnly();
                if (_modalFightButton != null && _botByFloor.TryGetValue(_selectedFloor, out var currentBot))
                {
                    ApplyFightButtonCosts(currentBot);
                    ShowMineAbility(_modalRoot.GetComponent<MonsterModalView>(), currentBot);
                }
            }
        }

        /// <summary>
        /// Если в каталоге нет бота/этажа (дыра в Storage) — подставляем mine_N из MonsterCatalog,
        /// иначе открытый 1 этаж рисуется пустым.
        /// </summary>
        private void EnsureMissingFloorEntries()
        {
            for (var floor = 1; floor <= 12; floor++)
            {
                if (_botByFloor.ContainsKey(floor))
                    continue;
                if (floor > 1 && floor > GetUnlockedFloorForCurrentDifficulty())
                    continue;

                var def = monsterCatalog != null ? monsterCatalog.GetByFloor(floor) : null;
                var botId = "mine_" + floor;
                _botByFloor[floor] = new PveBotInfo
                {
                    id = botId,
                    name = def != null && !string.IsNullOrWhiteSpace(def.DisplayName)
                        ? def.DisplayName
                        : MonsterNames.Default(floor),
                    floor = floor,
                };

                if (!_mineByFloor.ContainsKey(floor))
                {
                    _mineByFloor[floor] = new MineFloorInfo
                    {
                        floor = floor,
                        bot_id = botId,
                        unlocked = true,
                        respawn_left_seconds = 0,
                        affix = string.Empty,
                        is_boss = IsMineBossFloor(floor),
                        wins = 0,
                    };
                }
            }
        }

        private void ApplyUnlockedFromCatalog(MineCatalogResponse model)
        {
            if (model == null)
                return;
            if (model.mine_unlocked != null)
            {
                _unlockedEasy = Mathf.Max(1, model.mine_unlocked.easy);
                _unlockedMedium = Mathf.Max(0, model.mine_unlocked.medium);
                _unlockedHard = Mathf.Max(0, model.mine_unlocked.hard);
                return;
            }

            ApplyUnlockedFromProgression(model.progression);
        }

        private void ApplyUnlockedFromProgression(ProgressionInfo progression)
        {
            _unlockedEasy = 1;
            _unlockedMedium = 0;
            _unlockedHard = 0;
            var unlocked = progression != null && progression.mine != null ? progression.mine.unlocked : null;
            if (unlocked == null)
                return;
            _unlockedEasy = Mathf.Max(1, unlocked.easy);
            _unlockedMedium = Mathf.Max(0, unlocked.medium);
            _unlockedHard = Mathf.Max(0, unlocked.hard);
        }

        private bool IsDifficultyUnlocked(string difficulty)
        {
            if (string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                return _unlockedMedium >= 1;
            if (string.Equals(difficulty, "hard", StringComparison.OrdinalIgnoreCase))
                return _unlockedHard >= 1;
            return true;
        }

        private void CacheRows()
        {
            if (IsMine3DScene)
            {
                CacheRows3D();
                return;
            }

            _rows.Clear();
            _liftButtons.Clear();
            for (var floor = 1; floor <= 12; floor++)
            {
                var rowGo = GameObject.Find("Floor_" + floor);
                if (rowGo == null) continue;

                var refs = new FloorRowRefs();
                refs.root = rowGo.transform;
                refs.stateText = FindTextByName(refs.root, "StateText") ?? FindTextByName(refs.root, "Barrier");
                var rowLayout = refs.root.GetComponent<LayoutElement>();
                if (rowLayout != null)
                    rowLayout.preferredHeight = 500f;
                var rewardsPanel = refs.root.Find("RewardsPanel");
                if (rewardsPanel != null)
                    Destroy(rewardsPanel.gameObject);
                refs.monsterButton = EnsureMonsterButton(refs.root);
                ApplyMonsterButtonChrome(refs.monsterButton);
                refs.monsterButton.onClick.RemoveAllListeners();
                refs.lockButton = EnsureLockButton(refs.root, floor);
                refs.lockButton.onClick.RemoveAllListeners();
                var lockImage = refs.lockButton.GetComponent<Image>();
                var lockLabel = refs.lockButton.GetComponentInChildren<Text>(true);
                ApplyLockButtonSprite(lockImage, lockLabel);
                var f = floor;
                refs.monsterButton.onClick.AddListener(() => OpenMonsterModal(f));
                refs.lockButton.onClick.AddListener(() => OpenMonsterModal(f));
                EnsureCooldownClusterForFloor(refs, f);
                EnsureTorchViewportCulling(refs.root);
                refs.root.SetSiblingIndex(floor - 1); // 1-й этаж вверху, глубже — ниже.
                _rows[floor] = refs;

                var lift = GameObject.Find("LiftFloor_" + floor);
                if (lift != null)
                {
                    var btn = lift.GetComponent<Button>();
                    if (btn != null)
                    {
                        btn.onClick.RemoveAllListeners();
                        btn.onClick.AddListener(() => FocusFloor(f));
                        _liftButtons[floor] = btn;
                    }
                }
            }
        }

        private void CacheRows3D()
        {
            _rows.Clear();
            _liftButtons.Clear();

            var face = FindMine3DFaceRoot(_difficulty);
            if (face == null)
                face = FindMine3DFaceRoot(Mine3DShaftController.Easy);
            if (face == null)
                return;

            var cam = Camera.main;
            for (var floor = 1; floor <= 12; floor++)
            {
                var floorT = face.Find("Floor_" + floor);
                if (floorT == null)
                    continue;

                var floorUi = floorT.Find("FloorUi");
                if (floorUi != null)
                {
                    var canvas = floorUi.GetComponent<Canvas>();
                    if (canvas != null)
                        canvas.worldCamera = cam;
                }

                var uiRoot = floorUi != null ? floorUi : floorT;
                var refs = new FloorRowRefs
                {
                    root = floorT,
                    stateText = FindTextByName(uiRoot, "StateText")
                };

                var monsterTr = uiRoot.Find("MonsterButton");
                refs.monsterButton = monsterTr != null
                    ? monsterTr.GetComponent<Button>() ?? monsterTr.gameObject.AddComponent<Button>()
                    : EnsureMonsterButton(uiRoot);
                refs.monsterButton.onClick.RemoveAllListeners();

                var lockTr = uiRoot.Find("LockButton");
                refs.lockButton = lockTr != null
                    ? lockTr.GetComponent<Button>() ?? lockTr.gameObject.AddComponent<Button>()
                    : EnsureLockButton(uiRoot, floor);
                refs.lockButton.onClick.RemoveAllListeners();

                var f = floor;
                refs.monsterButton.onClick.AddListener(() => OpenMonsterModal(f));
                refs.lockButton.onClick.AddListener(() => OpenMonsterModal(f));
                EnsureCooldownClusterForFloor(refs, f);
                if (floorUi != null && refs.cooldownClusterRt != null)
                {
                    refs.cooldownClusterRt.SetParent(floorUi, false);
                    // Не перекрываем весь этаж: whistle остаётся кликабельным, капсула — тоже.
                    var clusterRt = refs.cooldownClusterRt;
                    clusterRt.anchorMin = new Vector2(0.55f, 0.08f);
                    clusterRt.anchorMax = new Vector2(0.96f, 0.28f);
                    clusterRt.offsetMin = Vector2.zero;
                    clusterRt.offsetMax = Vector2.zero;
                }

                var view = floorT.GetComponent<Mine3DFloorView>();
                view?.BindInteractables();
                StripMine3DOverlayButtonVisuals(refs);
                _rows[floor] = refs;
            }

            SyncMine3DShaftDifficulty(_difficulty, animated: false);
        }

        private static Transform FindMine3DFaceRoot(string difficulty)
        {
            var shaft = FindFirstObjectByType<Mine3DShaftController>(FindObjectsInactive.Include);
            var root = shaft != null ? shaft.ShaftRoot : GameObject.Find("MineShaftRoot")?.transform;
            if (root == null)
                return null;
            var id = string.IsNullOrWhiteSpace(difficulty) ? Mine3DShaftController.Easy : difficulty.Trim().ToLowerInvariant();
            return root.Find("Face_" + id);
        }

        private void SyncMine3DShaftDifficulty(string difficulty, bool animated)
        {
            if (!IsMine3DScene)
                return;
            var shaft = FindFirstObjectByType<Mine3DShaftController>(FindObjectsInactive.Include);
            if (shaft == null)
                return;
            if (animated)
                shaft.SetDifficultyAnimated(difficulty);
            else
                shaft.SetDifficultyImmediate(difficulty);
        }

        private void RebindMine3DRowsAfterDifficultyChange()
        {
            if (!IsMine3DScene)
                return;
            CacheRows3D();
            ApplyRows();
            RefreshAllMine3DFaceGameplayVisuals();
        }

        private void SyncMine3DFloorVisuals(int floor, FloorRowRefs refs, bool unlocked, bool monsterReady)
        {
            if (!IsMine3DScene)
                return;
            // На каждой грани — свой прогресс unlock (иначе hard копирует easy и без барьеров).
            ApplyMine3DGameplayVisiblePerFace(floor, monsterReadyForCurrent: monsterReady);
        }

        private void ApplyMine3DGameplayVisiblePerFace(int floor, bool monsterReadyForCurrent)
        {
            var shaft = FindFirstObjectByType<Mine3DShaftController>(FindObjectsInactive.Include);
            var root = shaft != null ? shaft.ShaftRoot : GameObject.Find("MineShaftRoot")?.transform;
            if (root == null)
                return;

            for (var i = 0; i < root.childCount; i++)
            {
                var face = root.GetChild(i);
                if (face == null || !face.name.StartsWith("Face_", StringComparison.Ordinal))
                    continue;

                var faceDiff = face.name.Substring("Face_".Length);
                var unlockedCap = GetUnlockedFloorForDifficulty(faceDiff);
                var unlocked = floor <= 1 || floor <= unlockedCap;
                var isCurrent = string.Equals(faceDiff, _difficulty, StringComparison.OrdinalIgnoreCase);
                var monsterReady = unlocked && (isCurrent ? monsterReadyForCurrent : true);

                var floorT = face.Find("Floor_" + floor);
                if (floorT == null)
                    continue;
                var view = floorT.GetComponent<Mine3DFloorView>();
                if (view != null)
                    view.SetGameplayVisible(unlocked, monsterReady);
                else
                {
                    var monsterRoot = floorT.Find("MonsterRoot");
                    var barrierRoot = floorT.Find("BarrierRoot");
                    if (barrierRoot != null)
                        barrierRoot.gameObject.SetActive(!unlocked);
                    if (monsterRoot != null)
                        monsterRoot.gameObject.SetActive(unlocked && monsterReady);
                }
            }
        }

        private int GetUnlockedFloorForDifficulty(string difficulty)
        {
            if (string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                return Mathf.Max(0, _unlockedMedium);
            if (string.Equals(difficulty, "hard", StringComparison.OrdinalIgnoreCase))
                return Mathf.Max(0, _unlockedHard);
            return Mathf.Max(1, _unlockedEasy);
        }

        private Button EnsureMonsterButton(Transform rowRoot)
        {
            var existing = rowRoot.Find("MonsterButton");
            if (existing != null)
                return existing.GetComponent<Button>() ?? existing.gameObject.AddComponent<Button>();

            var go = new GameObject("MonsterButton", typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(rowRoot, false);
            ApplyMonsterButtonLayout(rt);
            go.GetComponent<Image>().color = MonsterButtonFrameColor;
            var btn = go.GetComponent<Button>();

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            var txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.SetParent(go.transform, false);
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;
            var txt = txtGo.GetComponent<Text>();
            txt.font = GetBuiltinFont();
            txt.fontSize = 16;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = Color.white;
            txt.text = string.Empty;
            txt.raycastTarget = false;

            return btn;
        }

        private static void ApplyMonsterButtonLayout(RectTransform rt)
        {
            if (rt == null)
                return;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(MonsterButtonInset, MonsterButtonInset);
            rt.offsetMax = new Vector2(-MonsterButtonInset, -MonsterButtonInset);
        }

        private static void ApplyMonsterButtonChrome(Button btn)
        {
            if (btn == null)
                return;
            ApplyMonsterButtonLayout(btn.GetComponent<RectTransform>());
            var img = btn.GetComponent<Image>();
            if (img != null)
                img.color = MonsterButtonFrameColor;
            var label = FindTextByName(btn.transform, "Label");
            if (label != null)
                label.text = string.Empty;
            var icon = FindImageByName(btn.transform, "Icon");
            if (icon != null)
                ApplyMonsterIconLayout(icon.GetComponent<RectTransform>());
        }

        private void EnsureCooldownClusterForFloor(FloorRowRefs refs, int floor)
        {
            if (refs?.root == null || refs.monsterButton == null || refs.cooldownClusterRt != null)
                return;

            var clusterGo = new GameObject("CooldownCluster", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            var clusterRt = clusterGo.GetComponent<RectTransform>();
            clusterRt.SetParent(refs.root, false);
            var h = clusterGo.GetComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset(4, 4, 0, 0);
            h.spacing = 10f;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandHeight = true;
            h.childForceExpandWidth = true;

            var textHost = new GameObject("TimerTextHost", typeof(RectTransform), typeof(LayoutElement));
            var textHostRt = textHost.GetComponent<RectTransform>();
            textHostRt.SetParent(clusterRt, false);
            var textHostLe = textHost.GetComponent<LayoutElement>();
            textHostLe.flexibleWidth = 1f;
            textHostLe.flexibleHeight = 1f;
            textHostLe.minWidth = 40f;
            textHostLe.minHeight = 44f;

            var whistleGo = new GameObject("SummonWhistle", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            whistleGo.GetComponent<RectTransform>().SetParent(clusterRt, false);
            var whistleImg = whistleGo.GetComponent<Image>();
            whistleImg.sprite = summonWhistleIconSprite ?? LoadSpriteAsset(HudWhistleIconAssetPath);
            whistleImg.preserveAspect = true;
            whistleImg.color = Color.white;
            if (whistleImg.sprite == null)
            {
                var glyph = CreateText(whistleGo.transform, "Glyph", "\u2606", 26, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
                glyph.color = new Color(1f, 0.92f, 0.35f, 1f);
                glyph.raycastTarget = false;
            }
            var whistleLe = whistleGo.GetComponent<LayoutElement>();
            whistleLe.preferredWidth = 44f;
            whistleLe.preferredHeight = 44f;
            whistleLe.minWidth = 44f;
            whistleLe.minHeight = 44f;
            var whistleBtn = whistleGo.GetComponent<Button>();
            var f = floor;
            whistleBtn.onClick.AddListener(() => OnSummonWhistleClicked(f));

            clusterRt.SetSiblingIndex(refs.monsterButton.transform.GetSiblingIndex());

            refs.cooldownClusterRt = clusterRt;
            refs.cooldownTextHostRt = textHostRt;
            refs.summonWhistleButton = whistleBtn;
            clusterGo.SetActive(false);
        }

        private static void CopyRectTransform(RectTransform from, RectTransform to)
        {
            if (from == null || to == null)
                return;
            to.anchorMin = from.anchorMin;
            to.anchorMax = from.anchorMax;
            to.pivot = from.pivot;
            to.offsetMin = from.offsetMin;
            to.offsetMax = from.offsetMax;
            to.localScale = from.localScale;
        }

        private void ApplyCooldownTimerLayout(FloorRowRefs refs, int floor)
        {
            if (refs.cooldownClusterRt == null || refs.monsterButton == null)
                return;
            if (!IsMine3DScene)
            {
                var monsterRt = refs.monsterButton.GetComponent<RectTransform>();
                CopyRectTransform(monsterRt, refs.cooldownClusterRt);
            }
            refs.cooldownClusterRt.gameObject.SetActive(true);

            var clusterH = refs.cooldownClusterRt.GetComponent<HorizontalLayoutGroup>();
            if (clusterH != null)
            {
                clusterH.childForceExpandWidth = true;
                clusterH.childForceExpandHeight = true;
            }

            if (refs.cooldownTextHostRt != null)
            {
                var textHostLe = refs.cooldownTextHostRt.GetComponent<LayoutElement>();
                if (textHostLe != null)
                {
                    textHostLe.flexibleHeight = 1f;
                    textHostLe.minHeight = Mathf.Max(textHostLe.minHeight, 44f);
                }
            }

            if (refs.stateText != null)
            {
                if (!refs.stateTextPlacementSaved)
                {
                    refs.stateTextOriginalParent = refs.stateText.transform.parent;
                    refs.stateTextOriginalSiblingIndex = refs.stateText.transform.GetSiblingIndex();
                    refs.stateTextPlacementSaved = true;
                }
                refs.stateText.transform.SetParent(refs.cooldownTextHostRt, false);
                var strt = refs.stateText.GetComponent<RectTransform>();
                strt.anchorMin = Vector2.zero;
                strt.anchorMax = Vector2.one;
                strt.offsetMin = Vector2.zero;
                strt.offsetMax = Vector2.zero;
                refs.stateText.gameObject.SetActive(true);
            }

            var canSummon = CanSummonOnFloor(floor);
            if (refs.summonWhistleButton != null)
            {
                refs.summonWhistleButton.gameObject.SetActive(canSummon);
                refs.summonWhistleButton.interactable = canSummon && !_summonInFlight;
            }
        }

        private static void HideCooldownCluster(FloorRowRefs refs)
        {
            if (refs?.cooldownClusterRt == null)
                return;
            refs.cooldownClusterRt.gameObject.SetActive(false);
        }

        private static void RestoreStateTextToOriginalSlot(FloorRowRefs refs)
        {
            if (refs?.stateText == null || !refs.stateTextPlacementSaved || refs.stateTextOriginalParent == null)
                return;
            if (refs.stateText.transform.parent == refs.stateTextOriginalParent)
                return;
            refs.stateText.transform.SetParent(refs.stateTextOriginalParent, false);
            refs.stateText.transform.SetSiblingIndex(refs.stateTextOriginalSiblingIndex);
        }

        private bool CanSummonOnFloor(int floor)
        {
            if (IsMineBossFloor(floor))
                return false;
            _botByFloor.TryGetValue(floor, out var bot);
            return bot != null;
        }

        private void OnSummonWhistleClicked(int floor)
        {
            if (!CanSummonOnFloor(floor) || _summonInFlight)
                return;
            ShowSummonConfirmDialog(floor);
        }

        private void ShowSummonConfirmDialog(int floor)
        {
            EnsureSummonConfirmDialog();
            if (_summonConfirmRoot == null || _summonConfirmMessageText == null)
                return;
            _summonConfirmFloor = floor;
            _summonConfirmTerms = CurrentSummonTerms();
            _summonConfirmDifficulty = _difficulty;
            _summonConfirmMessageText.text = $"Призвать противника на этаж {floor}?\nСтоимость: {_summonConfirmTerms.energy} энергии и {_summonConfirmTerms.gold} золота.";
            _summonConfirmRoot.transform.SetAsLastSibling();
            _summonConfirmRoot.SetActive(true);
        }

        private void EnsureSummonConfirmDialog()
        {
            if (_summonConfirmRoot != null)
                return;
            var parent = FindMonsterModalParent();
            if (parent == null)
                return;

            var root = new GameObject("SummonConfirmDialog", typeof(RectTransform), typeof(Image));
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.SetParent(parent, false);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            root.GetComponent<Image>().color = new Color(0.015f, 0.04f, 0.05f, 0.82f);
            root.GetComponent<Image>().raycastTarget = true;

            var safe = new GameObject("SummonSafeArea", typeof(RectTransform));
            safe.transform.SetParent(rootRt, false);
            var safeRt = safe.GetComponent<RectTransform>();
            safeRt.anchorMin = Vector2.zero;
            safeRt.anchorMax = Vector2.one;
            safeRt.offsetMin = safeRt.offsetMax = Vector2.zero;
            safe.AddComponent<ExpeditionSafeArea>();
            var panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            var panelRt = panel.GetComponent<RectTransform>();
            panelRt.SetParent(safeRt, false);
            ExpeditionUi.SetRect(panelRt, .07f, .38f, .93f, .62f);
            ExpeditionUi.StylePanel(panel.GetComponent<Image>(), ExpeditionTheme.Panel);
            var title = CreateText(panel.transform, "Title", "ПРИЗЫВ ПРОТИВНИКА", 34, TextAnchor.MiddleLeft,
                new Vector2(.065f, .72f), new Vector2(.935f, .92f));
            title.color = ExpeditionTheme.Amber;
            title.fontStyle = FontStyle.Bold;
            title.raycastTarget = false;
            _summonConfirmMessageText = CreateText(panel.transform, "Message", string.Empty, 28, TextAnchor.MiddleLeft,
                new Vector2(.065f, .36f), new Vector2(.935f, .70f));
            _summonConfirmMessageText.color = ExpeditionTheme.Ivory;
            _summonConfirmMessageText.raycastTarget = false;
            _summonConfirmMessageText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _summonConfirmMessageText.verticalOverflow = VerticalWrapMode.Truncate;

            var row = new GameObject("ButtonsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.GetComponent<RectTransform>().SetParent(panel.transform, false);
            ExpeditionUi.SetRect(row.GetComponent<RectTransform>(), .065f, .09f, .935f, .29f);
            var rowH = row.GetComponent<HorizontalLayoutGroup>();
            rowH.spacing = 18f;
            rowH.childAlignment = TextAnchor.MiddleCenter;
            rowH.childControlHeight = true;
            rowH.childControlWidth = true;
            rowH.childForceExpandHeight = true;
            rowH.childForceExpandWidth = true;

            MakeSummonConfirmButton(row.transform, "Нет", OnSummonConfirmNoClicked);
            MakeSummonConfirmButton(row.transform, "Да", OnSummonConfirmYesClicked);

            root.SetActive(false);
            _summonConfirmRoot = root;
        }

        private void MakeSummonConfirmButton(Transform parent, string label, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(label + "Button", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.GetComponent<RectTransform>().SetParent(parent, false);
            var img = go.GetComponent<Image>();
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            var le = go.GetComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minHeight = 56f;
            var txt = CreateText(go.transform, "Text", label == "Да" ? "ПРИЗВАТЬ" : "ОТМЕНА", 29, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            txt.raycastTarget = false;
            ExpeditionUi.StyleButton(btn, label == "Да", 29);
            btn.onClick.AddListener(onClick);
        }

        private async void OnSummonConfirmYesClicked()
        {
            if (_summonConfirmRoot != null)
                _summonConfirmRoot.SetActive(false);
            var floor = _summonConfirmFloor;
            _selectedFloor = floor;
            await SummonSelectedFloorAsync(_summonConfirmTerms, _summonConfirmDifficulty);
        }

        private void OnSummonConfirmNoClicked()
        {
            if (_summonConfirmRoot != null)
                _summonConfirmRoot.SetActive(false);
        }

        private Button EnsureLockButton(Transform rowRoot, int floor)
        {
            var existing = rowRoot.Find("LockButton");
            if (existing != null)
                return existing.GetComponent<Button>() ?? existing.gameObject.AddComponent<Button>();

            var go = new GameObject("LockButton", typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(rowRoot, false);
            rt.anchorMin = new Vector2(0.43f, 0.22f);
            rt.anchorMax = new Vector2(0.57f, 0.78f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            var img = go.GetComponent<Image>();
            img.color = new Color(0.26f, 0.22f, 0.16f, 0.95f);
            var btn = go.GetComponent<Button>();

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            var txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.SetParent(go.transform, false);
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;
            var txt = txtGo.GetComponent<Text>();
            txt.font = GetBuiltinFont();
            txt.fontSize = 30;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = new Color(1f, 0.94f, 0.75f, 1f);
            txt.text = "🔒";
            txt.raycastTarget = false;

            ApplyLockButtonSprite(img, txt);
            return btn;
        }

        private void ApplyLockButtonSprite(Image iconImage, Text fallbackLabel)
        {
            if (iconImage == null)
                return;

            _lockSprite ??= LoadSpriteAsset(HudKeyIconAssetPath);
            if (_lockSprite != null)
            {
                iconImage.sprite = _lockSprite;
                iconImage.type = Image.Type.Simple;
                iconImage.preserveAspect = true;
                iconImage.color = Color.white;
                if (fallbackLabel != null)
                    fallbackLabel.gameObject.SetActive(false);
                return;
            }

            iconImage.sprite = null;
            iconImage.color = new Color(0.26f, 0.22f, 0.16f, 0.95f);
            if (fallbackLabel != null)
                fallbackLabel.gameObject.SetActive(true);
        }

        private int GetUnlockedFloorForCurrentDifficulty()
        {
            return GetUnlockedFloorForDifficulty(_difficulty);
        }

        /// <summary>
        /// Этаж открыт по прогрессу сложности; запись каталога не должна открывать этажи выше cap
        /// (иначе после easy на hard «протекают» открытые этажи).
        /// 1-й этаж всегда открыт (барьеры с этажа 2).
        /// </summary>
        private bool IsFloorUnlocked(int floor)
        {
            if (floor <= 1)
                return true;

            var cap = GetUnlockedFloorForCurrentDifficulty();
            if (floor > cap)
                return false;

            if (_mineByFloor.TryGetValue(floor, out var mf) && mf != null)
                return mf.unlocked;
            return true;
        }

        private void ApplyRows()
        {
            if (_expeditionPresentation != null)
            {
                ApplyExpeditionRows();
                return;
            }

            foreach (var kv in _rows)
            {
                var floor = kv.Key;
                var refs = kv.Value;
                _mineByFloor.TryGetValue(floor, out var mf);
                var unlocked = IsFloorUnlocked(floor);
                var respawn = mf != null ? Mathf.Max(0, mf.respawn_left_seconds) : 0;
                ApplyFloorLightingState(refs.root, !unlocked);

                if (!unlocked)
                {
                    RestoreStateTextToOriginalSlot(refs);
                    HideCooldownCluster(refs);
                    if (refs.stateText != null)
                    {
                        refs.stateText.text = "Барьер";
                        refs.stateText.gameObject.SetActive(true);
                    }
                    SetButtonVisible(refs.monsterButton, false);
                    SetButtonVisible(refs.lockButton, true);
                    refs.lockButton.interactable = true;
                    SyncMine3DFloorVisuals(floor, refs, unlocked: false, monsterReady: false);
                    continue;
                }

                SetButtonVisible(refs.lockButton, false);

                if (respawn > 0)
                {
                    if (refs.stateText != null)
                        refs.stateText.text = "До появления: " + FormatSeconds(respawn);
                    SetButtonLabel(refs.monsterButton, string.Empty);
                    SetButtonVisible(refs.monsterButton, false);
                    ApplyCooldownTimerLayout(refs, floor);
                    SyncMine3DFloorVisuals(floor, refs, unlocked: true, monsterReady: false);
                }
                else
                {
                    RestoreStateTextToOriginalSlot(refs);
                    HideCooldownCluster(refs);
                    if (refs.stateText != null)
                        refs.stateText.gameObject.SetActive(false);
                    SetButtonLabel(refs.monsterButton, string.Empty);
                    SetButtonVisible(refs.monsterButton, true);
                    refs.monsterButton.interactable = true;
                    SyncMine3DFloorVisuals(floor, refs, unlocked: true, monsterReady: true);
                }

                _botByFloor.TryGetValue(floor, out var bot);
                if (!IsMine3DScene)
                    ApplyMonsterVisual(floor, refs, bot, mf);
                else
                    StripMine3DOverlayButtonVisuals(refs);
            }

            if (IsMine3DScene)
                RefreshAllMine3DFaceGameplayVisuals();
        }

        /// <summary>Проставляет барьеры/монстров на всех гранях по unlock каждой сложности.</summary>
        private void RefreshAllMine3DFaceGameplayVisuals()
        {
            for (var floor = 1; floor <= 12; floor++)
            {
                var monsterReady = true;
                if (string.Equals(_difficulty, Mine3DShaftController.Easy, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(_difficulty, Mine3DShaftController.Medium, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(_difficulty, Mine3DShaftController.Hard, StringComparison.OrdinalIgnoreCase))
                {
                    if (_mineByFloor.TryGetValue(floor, out var mf) && mf != null)
                        monsterReady = mf.respawn_left_seconds <= 0;
                }

                ApplyMine3DGameplayVisiblePerFace(floor, monsterReady);
            }
        }

        private static void StripMine3DOverlayButtonVisuals(FloorRowRefs refs)
        {
            if (refs == null) return;
            StripButtonVisual(refs.monsterButton);
            StripButtonVisual(refs.lockButton);
        }

        private static void StripButtonVisual(Button btn)
        {
            if (btn == null) return;
            btn.interactable = false;
            foreach (var img in btn.GetComponentsInChildren<Image>(true))
            {
                if (img == null) continue;
                img.sprite = null;
                img.raycastTarget = false;
                img.color = new Color(1f, 1f, 1f, 0f);
            }
        }

        /// <summary>Клик по 3D-капсуле / барьеру из MineScene3D.</summary>
        public void OpenFloorFromWorld(int floor, string difficulty = null)
        {
            if (!IsMine3DScene) return;
            if (!string.IsNullOrWhiteSpace(difficulty)
                && !string.Equals(difficulty, _difficulty, StringComparison.OrdinalIgnoreCase))
            {
                _difficulty = difficulty.Trim().ToLowerInvariant();
                SyncMine3DShaftDifficulty(_difficulty, animated: false);
                RebindMine3DRowsAfterDifficultyChange();
                ApplyDifficultyTabVisuals();
            }

            EnsureModal();
            if (_modalRoot == null)
            {
                Debug.LogError("[MineScene3D] Не удалось открыть MonsterModal (префаб/родитель).");
                return;
            }

            OpenMonsterModal(floor);
        }

        /// <summary>После сборки 3D-мира — перепривязать ряды и табы сложности.</summary>
        public void NotifyMine3DWorldReady()
        {
            if (!IsMine3DScene) return;
            _difficultyTabsRoot = null;
            EnsureDifficultyTabs();
            CacheRows3D();
            ApplyRows();
            RefreshAllMine3DFaceGameplayVisuals();
            ApplyDifficultyTabVisuals();
        }

        /// <summary>Клик по вкладке сложности из Mine3D HUD.</summary>
        public void RequestDifficultyFromUi(string difficulty) => OnDifficultyTabClicked(difficulty);

        private static void ApplyFloorLightingState(Transform rowRoot, bool isLocked)
        {
            if (rowRoot == null)
                return;

            var lighting = rowRoot.GetComponent<UiFloorTorchLighting>();
            if (lighting != null)
                lighting.SetLockedState(isLocked);
        }

        private void EnsureTorchViewportCulling(Transform rowRoot)
        {
            if (rowRoot == null)
                return;

            var torchRoot = rowRoot.Find("Torch_Prefab");
            if (torchRoot == null)
                return;

            var culler = torchRoot.GetComponent<UiViewportSpriteCuller>();
            if (culler == null)
                culler = torchRoot.gameObject.AddComponent<UiViewportSpriteCuller>();

            if (_cardsScroll != null && _cardsScroll.viewport != null)
                culler.SetViewport(_cardsScroll.viewport);
        }

        private void ApplyMonsterVisual(int floor, FloorRowRefs refs, PveBotInfo bot, MineFloorInfo floorInfo)
        {
            if (refs == null || refs.monsterButton == null) return;

            var frame = refs.monsterButton.GetComponent<Image>();
            var icon = FindImageByName(refs.monsterButton.transform, "Icon");
            if (icon == null) icon = EnsureIconImage(refs.monsterButton.transform);
            else
                ApplyMonsterIconLayout(icon.GetComponent<RectTransform>());

            var def = ResolveMonsterDefinition(bot, floor);
            if (icon != null)
            {
                icon.sprite = def != null ? def.Icon : null;
                icon.color = icon.sprite != null ? Color.white : new Color(1f, 1f, 1f, 0f);
            }

            if (frame != null)
            {
                var isBoss = (floorInfo != null && floorInfo.is_boss) || IsMineBossFloor(floor);
                var frameSprite = monsterFrameCatalog != null
                    ? monsterFrameCatalog.GetFrame(_difficulty, isBoss)
                    : (def != null ? def.GetFrame(_difficulty, isBoss) : null);
                frame.sprite = frameSprite;
                frame.type = frameSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            }
        }

        private MonsterDefinition ResolveMonsterDefinition(PveBotInfo bot, int floor = 0)
        {
            if (monsterCatalog == null) return null;
            if (bot != null)
            {
                var byId = monsterCatalog.GetByBotId(bot.id);
                if (byId != null) return byId;
                var byBotFloor = monsterCatalog.GetByFloor(bot.floor);
                if (byBotFloor != null) return byBotFloor;
            }
            return floor > 0 ? monsterCatalog.GetByFloor(floor) : null;
        }

        private void FocusFloor(int floor)
        {
            if (_expeditionPresentation != null)
            {
                _expeditionPresentation.SelectFloor(floor);
                return;
            }
            if (!_rows.ContainsKey(floor))
                return;

            if (_cardsScroll != null && _cardsScroll.content != null)
            {
                var normalized = 1f - Mathf.Clamp01((floor - 1f) / 11f);
                _cardsScroll.verticalNormalizedPosition = normalized;
            }

            OpenMonsterModal(floor);
        }

        private void EnsureExpeditionPresentation()
        {
            if (IsMine3DScene) return;
            var background = GameObject.Find("MineBackground");
            if (background == null) return;
            _expeditionPresentation = ExpeditionMinePresentation.Install(background.transform,
                OpenMonsterModal, OnSummonWhistleClicked);
            ExpeditionMinePresentation.ApplyDifficultyStyle(_difficultyTabsRoot, _difficulty);
            ApplyExpeditionRows();
        }

        /// <summary>The new route is a view of the same server catalog, barriers and respawn timers.</summary>
        private void ApplyExpeditionRows()
        {
            if (_expeditionPresentation == null) return;
            var hasCatalog = _botByFloor.Count > 0;
            var current = Mathf.Clamp(GetUnlockedFloorForCurrentDifficulty(), 1, 12);
            for (var floor = 1; floor <= 12; floor++)
            {
                _botByFloor.TryGetValue(floor, out var bot);
                _mineByFloor.TryGetValue(floor, out var mine);
                var definition = ResolveMonsterDefinition(bot, floor);
                var requirement = GetBarrierRequirement(floor);
                var barrier = new StringBuilder();
                if (requirement != null)
                {
                    if (requirement.ore > 0) barrier.Append("Руда ").Append(FormatCompact(requirement.ore));
                    if (requirement.gold > 0) barrier.Append("  ·  Золото ").Append(FormatCompact(requirement.gold));
                    if (requirement.matter > 0) barrier.Append("  ·  Материя ").Append(FormatCompact(requirement.matter));
                }
                var rewards = new StringBuilder();
                if (bot != null)
                {
                    if (bot.reward_ore > 0) rewards.Append("Руда ").Append(FormatCompact(ScaleMineReward(bot.reward_ore)));
                    if (bot.reward_gold > 0)
                    {
                        if (rewards.Length > 0) rewards.Append("  ·  ");
                        rewards.Append("Золото ").Append(FormatCompact(ScaleMineReward(bot.reward_gold)));
                    }
                    if (bot.reward_xp > 0 && rewards.Length == 0)
                        rewards.Append("Опыт ").Append(FormatCompact(ScaleMineReward(bot.reward_xp)));
                }
                _expeditionPresentation.SetFloor(new ExpeditionMinePresentation.FloorState
                {
                    floor = floor,
                    unlocked = IsFloorUnlocked(floor),
                    boss = IsMineBossFloor(floor) || (mine != null && mine.is_boss),
                    current = floor == current,
                    hasCatalog = hasCatalog,
                    respawnSeconds = mine != null ? Mathf.Max(0, mine.respawn_left_seconds) : 0,
                    wins = mine != null ? mine.wins : 0,
                    name = MonsterNames.Resolve(bot != null ? bot.name : null, definition, floor),
                    rewards = rewards.Length > 0 ? rewards.ToString() : "Награды и условия — в досье",
                    barrierCost = barrier.ToString(),
                    portrait = definition != null ? definition.Icon : null
                });
            }
            _expeditionPresentation.SetProgress(current, hasCatalog);
        }

        private void EnsureModal()
        {
            if (_modalRoot != null) return;

            var parent = FindMonsterModalParent();
            if (parent == null) return;

            var prefab = monsterModalPrefab != null
                ? monsterModalPrefab
                : Resources.Load<GameObject>("UI/MonsterModal");
            if (prefab == null)
            {
                Debug.LogError(
                    "[MineScene] Не найден префаб модалки. Выполните в редакторе: Tools/UI/Создать префаб Monster Modal " +
                    "(создаёт Assets/_Project/Resources/UI/MonsterModal.prefab) или назначьте поле Monster Modal Prefab на MineSceneController.");
                return;
            }

            _modalRoot = Instantiate(prefab, parent, false);
            var view = _modalRoot.GetComponent<MonsterModalView>();
            if (view == null)
            {
                Debug.LogError("[MineScene] У префаба MonsterModal нет компонента MonsterModalView.");
                Destroy(_modalRoot);
                _modalRoot = null;
                return;
            }

            if (!IsMine3DScene)
                view.ApplyExpeditionStyle();

            _modalTitle = view.TitleText;
            _modalCloseButton = view.CloseButton;
            _modalSupplementalInfo = view.SupplementalInfoText;
            _modalBarrierInfo = view.BarrierInfoText;
            _modalFightButton = view.FightButton;
            GameplayConnectionButton.Bind(_modalFightButton);
            _modalDismissButton = view.DismissButton;
            _modalAffixIcon = view.AffixIcon;
            _modalAffixIconText = view.AffixIconGlyph;
            _modalAffixTitleText = view.AffixTitleText;
            _modalAffixDescriptionText = view.AffixDescriptionText;
            _modalStatTexts = view.StatTexts;
            _monsterContentRoot = view.MonsterContentRoot;
            _barrierContentRoot = view.BarrierContentRoot;
            _modalMonsterRewardsTitle = view.RewardsSectionTitle;
            _modalMonsterRewardsColumnsRoot = view.RewardsDynamicRoot;
            _modalMonsterRewardsValueFont = view.MonsterRewardsValueFont;
            _modalBarrierRequirementsTitle = view.BarrierRequirementsSectionTitle;
            _modalBarrierRequirementsRoot = view.BarrierRequirementsRoot;

            _modalCloseButton.onClick.AddListener(CloseMonsterModal);
            _modalFightButton.onClick.AddListener(OnFightClicked);
            _modalDismissButton.onClick.AddListener(HandleSecondaryButtonClicked);
            EnsureFooterRowWithCostStrip(_modalFightButton, "В бой");
            EnsureFooterRowWithCostStrip(_modalDismissButton, "Прогнать");
            CacheModalFooterDefaultsIfNeeded();
            _modalRoot.SetActive(false);
        }

        private static Transform FindMonsterModalParent()
        {
            var canvas3D = GameObject.Find("Mine3DCanvas");
            if (canvas3D != null)
                return canvas3D.transform;
            var canvasGo = GameObject.Find("MineCanvas");
            if (canvasGo != null)
                return canvasGo.transform;
            var bg = GameObject.Find("MineBackground");
            if (bg != null)
                return bg.transform;
            return FindFirstObjectByType<Canvas>()?.transform;
        }

        private void CloseMonsterModal()
        {
            _monsterModalPresentGeneration++;
            if (_modalRoot != null)
                _modalRoot.SetActive(false);
        }

        /// <summary>Обновить только строку таймера респавна и кнопки — без ClearDynamicRows (секундный тик респавна).</summary>
        private void RefreshOpenMonsterModalRespawnOnly()
        {
            if (_modalRoot == null || !_modalRoot.activeSelf || _monsterContentRoot == null || !_monsterContentRoot.activeSelf)
                return;

            _mineByFloor.TryGetValue(_selectedFloor, out var mine);
            if (mine == null || !IsFloorUnlocked(_selectedFloor))
                return;

            var respawn = Mathf.Max(0, mine.respawn_left_seconds);
            if (_modalStatTexts != null && _modalStatTexts.Length >= 6 && _modalStatTexts[5] != null)
            {
                _modalStatTexts[5].text = respawn > 0 ? $"Появится: {FormatSeconds(respawn)}" : string.Empty;
                _modalStatTexts[5].gameObject.SetActive(respawn > 0);
            }

            _botByFloor.TryGetValue(_selectedFloor, out var bot);
            if (_modalFightButton != null)
                _modalFightButton.interactable = respawn <= 0 && bot != null;
            var canSummon = respawn > 0 && bot != null && !IsMineBossFloor(_selectedFloor);
            if (_modalCanSummon != canSummon)
            {
                _modalCanSummon = canSummon;
                ApplyDismissButtonCosts(_modalCanSummon, bot);
            }
        }

        private async void OpenMonsterModal(int floor)
        {
            if (_modalRoot == null) return;
            var presentGeneration = ++_monsterModalPresentGeneration;
            _selectedFloor = floor;
            _mineByFloor.TryGetValue(floor, out var mine);
            _botByFloor.TryGetValue(floor, out var bot);

            if (_modalSupplementalInfo != null)
                _modalSupplementalInfo.text = string.Empty;

            var unlocked = IsFloorUnlocked(floor);
            var respawn = mine != null ? Mathf.Max(0, mine.respawn_left_seconds) : 0;
            var dossierView = _modalRoot.GetComponent<MonsterModalView>();
            if (!IsMine3DScene && dossierView != null)
            {
                var definition = ResolveMonsterDefinition(bot, floor);
                dossierView.SetExpeditionContext(definition != null ? definition.Icon : null, floor,
                    _difficulty == "hard" ? "Тяжёлая" : _difficulty == "medium" ? "Средняя" : "Лёгкая", !unlocked);
            }
            ShowMineAbility(dossierView, unlocked ? bot : null);
            var affix = mine != null ? mine.affix : "";
            ApplyAffixVisual(affix);

            if (!unlocked)
            {
                var req = GetBarrierRequirement(floor);
                _modalBarrierTerms = req;
                if (_monsterContentRoot != null)
                    _monsterContentRoot.SetActive(false);
                if (_barrierContentRoot != null)
                    _barrierContentRoot.SetActive(true);
                _modalTitle.text = $"Барьер этажа {floor}";
                if (_modalBarrierInfo != null)
                    _modalBarrierInfo.text = BuildBarrierInfoText(floor, req);
                PopulateBarrierRequirements(floor, req);
                if (dossierView != null) dossierView.RefreshDynamicStyles();
                _modalCanUnlock = req != null;
                _modalCanSummon = false;
                ApplyModalFooterBarrierLayout(barrierMode: true);
                SetButtonLabel(_modalDismissButton, req != null ? "Разбить" : "Закрыть");
                PopulateCostStrip(_modalDismissButton, null);
                PopulateCostStrip(_modalFightButton, null);
                _modalDismissButton.interactable = true;
                _modalRoot.SetActive(true);
                return;
            }

            ApplyModalFooterBarrierLayout(barrierMode: false);

            if (_monsterContentRoot != null)
                _monsterContentRoot.SetActive(true);
            if (_barrierContentRoot != null)
                _barrierContentRoot.SetActive(false);

            var name = MonsterNames.Resolve(bot != null ? bot.name : null, ResolveMonsterDefinition(bot, floor), floor);
            var hp = 150 + Mathf.Max(0, bot != null ? bot.hp_bonus : 0);
            var dmg = bot != null ? bot.base_damage : 0;
            var armor = bot != null ? bot.base_armor : 0;
            var crit = bot != null ? bot.base_crit : 0f;
            var mana = bot != null ? bot.start_mana : 0;

            _modalTitle.text = name;
            ApplyMonsterStatTexts(hp, dmg, armor, crit, mana, respawn);
            StatsMap heroStats = null;

            try
            {
                if (_cts != null)
                    heroStats = await RefreshLearnedRecipesAsync(_cts.Token);
            }
            catch (Exception)
            {
                // оставляем кэш
            }

            // После await объект мог быть выключен (OnDisable → Destroy UI); RefreshLearnedRecipesAsync не пробрасывает отмену.
            // Если окно уже закрыли или успели открыть другой этаж — не трогаем UI (иначе «закрыл — снова вылезло»).
            if (this == null || _modalRoot == null || presentGeneration != _monsterModalPresentGeneration)
                return;

            PopulateMonsterRewards(bot, dossierView);
            var fragile = affix == "fragility";
            dossierView?.SetDanger(heroStats, fragile ? Mathf.RoundToInt(hp * .5f) : hp,
                dmg, armor, crit + (fragile ? .35f : 0), bot?.base_heal ?? 0, bot != null);
            if (dossierView != null) dossierView.RefreshDynamicStyles();

            _modalCanUnlock = false;
            _modalCanSummon = respawn > 0 && bot != null && !IsMineBossFloor(floor);
            _modalFightButton.interactable = respawn <= 0 && bot != null;
            ApplyFightButtonCosts(bot);
            ApplyDismissButtonCosts(_modalCanSummon, bot);
            _modalDismissButton.interactable = true;
            if (presentGeneration != _monsterModalPresentGeneration)
                return;
            _modalRoot.SetActive(true);
        }

        private void ApplyMonsterStatTexts(int hp, int dmg, int armor, float crit, int mana, int respawnSec)
        {
            if (_modalStatTexts == null || _modalStatTexts.Length < 6)
                return;
            _modalStatTexts[0].text = IsMine3DScene ? $"HP: {hp}" : hp.ToString();
            _modalStatTexts[1].text = IsMine3DScene ? $"Урон: {dmg}" : dmg.ToString();
            _modalStatTexts[2].text = IsMine3DScene ? $"Броня: {armor}" : armor.ToString();
            _modalStatTexts[3].text = (IsMine3DScene ? "Крит: " : "") + $"{Mathf.RoundToInt(crit * 100f)}%";
            _modalStatTexts[4].text = (IsMine3DScene ? "Мана: " : "") + mana;
            _modalStatTexts[5].text = respawnSec > 0 ? $"Появится: {FormatSeconds(respawnSec)}" : string.Empty;
            _modalStatTexts[5].gameObject.SetActive(respawnSec > 0);
        }

        private static void ShowMineAbility(MonsterModalView view, PveBotInfo bot) =>
            view?.SetMineAbility(bot?.mine_ability_id, bot?.mine_ability_title, bot?.mine_ability_description, bot?.mine_ability_mana_cost ?? 0);

        private async void OnFightClicked()
        {
            if (!ServerConnectionGuard.CanPlay) { ServerConnectionGuard.ShowUnavailable(); return; }
            _botByFloor.TryGetValue(_selectedFloor, out var bot);
            if (bot == null) return;

            try
            {
                await ServerConnectionGuard.RequireAsync(_cts != null ? _cts.Token : CancellationToken.None);
                if (_cts != null && !_cts.IsCancellationRequested)
                {
                    var resources = _lastResources ?? await PlayerResourcesService.GetAsync(_cts.Token);
                    if (resources != null && resources.ok)
                    {
                        _lastResources = resources;
                        ApplyHeaderResourceValues(resources);
                        var need = DescribeFirstMissingCost(CoalesceCost(bot.cost_attack, DefaultCostAttack()), resources);
                        if (need != null)
                        {
                            // A price seen before the aura changed can be too high.
                            await RefreshAsync(_cts.Token);
                            if (this == null || _cts == null || _cts.IsCancellationRequested) return;
                            if (_botByFloor.TryGetValue(_selectedFloor, out var refreshed) && refreshed.id == bot.id)
                            {
                                bot = refreshed;
                                need = DescribeFirstMissingCost(CoalesceCost(bot.cost_attack, DefaultCostAttack()), resources);
                                ApplyFightButtonCosts(bot);
                            }
                        }
                        if (need != null)
                        {
                            if (_modalSupplementalInfo != null)
                                _modalSupplementalInfo.text += "\n\n" + need;
                            if (IsEnergyShortageMessage(need))
                                OpenEnergyBuyDialog();
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                ServerConnectionGuard.ShowUnavailable();
                return;
            }

            if (this == null || _cts == null || _cts.IsCancellationRequested) return;
            Match3LaunchContext.SetSoloMine(
                bot.id,
                _selectedFloor,
                _difficulty,
                true,
                returnScene: IsMine3DScene ? "MineScene3D" : "MineScene");
            ExpeditionSceneTransition.Load(DuelMatch3SceneName);
        }

        private async void HandleSecondaryButtonClicked()
        {
            if (_modalCanUnlock)
            {
                if (_unlockInFlight) return;
                await UnlockSelectedFloorAsync();
                return;
            }

            _mineByFloor.TryGetValue(_selectedFloor, out var mineUnlocked);
            var unlockedFloor = mineUnlocked != null && mineUnlocked.unlocked;
            if (!unlockedFloor)
            {
                CloseMonsterModal();
                return;
            }

            if (_modalCanSummon)
            {
                if (_summonInFlight)
                    return;
                await SummonSelectedFloorAsync(_modalSummonTerms, _difficulty);
                return;
            }

            if (_rerollInFlight)
                return;

            await RerollAffixAsync();
        }

        private async Task SummonSelectedFloorAsync(MineSummonTerms quotedTerms = null, string quotedDifficulty = null)
        {
            if (_summonInFlight || NakamaBootstrap.Instance == null || _cts == null || _cts.IsCancellationRequested)
                return;
            if (quotedDifficulty != null && !string.Equals(quotedDifficulty, _difficulty, StringComparison.Ordinal)) return;

            var requestedFloor = _selectedFloor;
            var requestedDifficulty = _difficulty;
            quotedTerms ??= CurrentSummonTerms();
            var token = _cts.Token;
            _summonInFlight = true;
            if (_modalDismissButton != null) _modalDismissButton.interactable = false;
            if (_expeditionPresentation != null) _expeditionPresentation.SetSummonBusy(true);
            var summonConfirmed = false;

            try
            {
                await NakamaBootstrap.Instance.EnsureConnectedAsync(token);
                if (this == null || token.IsCancellationRequested) return;
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;

                var request = new SummonRequest
                {
                    floor = requestedFloor,
                    difficulty = requestedDifficulty,
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch(),
                    expected_summon_terms = quotedTerms,
                };
                var reqJson = JsonUtility.ToJson(request);
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    NakamaBootstrap.Instance.Session, RpcMineSummon, reqJson, canceller: token);
                if (this == null || token.IsCancellationRequested) return;
                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return;

                var model = JsonUtility.FromJson<SummonResponse>(payload);
                if (model == null)
                    return;

                if (!model.ok)
                {
                    ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                    if (model.err == "summon_quote_changed" && model.summon_terms != null)
                    {
                        _summonTerms = model.summon_terms;
                        _botByFloor.TryGetValue(_selectedFloor, out var currentBot);
                        ApplyDismissButtonCosts(_modalCanSummon, currentBot);
                        if (_summonConfirmFloor == requestedFloor && _summonConfirmMessageText != null)
                            _summonConfirmMessageText.text = "Условия призыва обновились. Проверьте стоимость перед повтором.";
                    }
                    if (string.Equals(model.err, "not_enough_energy", StringComparison.OrdinalIgnoreCase))
                        OpenEnergyBuyDialog();
                    if (IsSummonInsufficientResourcesError(model.err))
                        ShowInsufficientResourcesToast();
                    else if (_modalSupplementalInfo != null)
                        _modalSupplementalInfo.text += "\n\n" + DescribeSummonError(model);
                    return;
                }

                summonConfirmed = true;
                ExpeditionAudio.Play(ExpeditionCue.BarrierUnlock);
                if (string.Equals(_difficulty, requestedDifficulty, StringComparison.OrdinalIgnoreCase)
                    && _mineByFloor.TryGetValue(requestedFloor, out var mine) && mine != null)
                {
                    mine.respawn_left_seconds = 0;
                }

                ApplyRows();
                if (_selectedFloor == requestedFloor) CloseMonsterModal();
                try
                {
                    await RefreshResourcesAsync(token);
                }
                catch (OperationCanceledException)
                {
                    // ignored
                }
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Summon failed: " + e.Message);
                if (!summonConfirmed && this != null && !token.IsCancellationRequested) ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
            }
            finally
            {
                _summonInFlight = false;
                if (_expeditionPresentation != null) _expeditionPresentation.SetSummonBusy(false);
                if (_modalDismissButton != null)
                    _modalDismissButton.interactable = true;
            }
        }

        private static bool IsMineBossFloor(int floor) => floor == 4 || floor == 8 || floor == 12;

        private async Task RerollAffixAsync()
        {
            if (NakamaBootstrap.Instance == null || _cts == null || _cts.IsCancellationRequested)
                return;

            _rerollInFlight = true;
            _modalDismissButton.interactable = false;
            var rerollConfirmed = false;

            try
            {
                await NakamaBootstrap.Instance.EnsureConnectedAsync(_cts.Token);
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;

                var request = new AffixRerollRequest
                {
                    floor = _selectedFloor,
                    difficulty = _difficulty,
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch()
                };
                var reqJson = JsonUtility.ToJson(request);
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    NakamaBootstrap.Instance.Session, RpcMineAffixReroll, reqJson, canceller: _cts.Token);
                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return;

                var model = JsonUtility.FromJson<AffixRerollResponse>(payload);
                if (model == null)
                    return;

                if (!model.ok)
                {
                    ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                    if (string.Equals(model.err, "not_enough_energy", StringComparison.OrdinalIgnoreCase))
                        OpenEnergyBuyDialog();
                    if (IsSummonInsufficientResourcesError(model.err))
                        ShowInsufficientResourcesToast();
                    else if (_modalSupplementalInfo != null)
                        _modalSupplementalInfo.text += "\n\n" + DescribeAffixRerollError(model);
                    return;
                }

                rerollConfirmed = true;
                if (_mineByFloor.TryGetValue(_selectedFloor, out var mine) && mine != null && !string.IsNullOrWhiteSpace(model.affix))
                    mine.affix = model.affix;

                ApplyRows();
                await RefreshResourcesAsync(_cts.Token);
                OpenMonsterModal(_selectedFloor);
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Affix reroll failed: " + e.Message);
                if (!rerollConfirmed && this != null && _cts != null && !_cts.IsCancellationRequested) ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
            }
            finally
            {
                _rerollInFlight = false;
                if (_modalDismissButton != null)
                    _modalDismissButton.interactable = true;
            }
        }

        private static bool IsSummonInsufficientResourcesError(string err)
        {
            if (string.IsNullOrEmpty(err))
                return false;
            return string.Equals(err, "not_enough_energy", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(err, "not_enough_gold", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(err, "not_enough_ore", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(err, "not_enough_matter", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(err, "not_enough_ingots", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(err, "not_enough_key_item", StringComparison.OrdinalIgnoreCase);
        }

        private void EnsureInsufficientResourcesToast()
        {
            if (_insufficientResourcesToastRoot != null)
                return;
            var parent = FindMonsterModalParent();
            if (parent == null)
                return;

            var root = new GameObject("InsufficientResourcesToast", typeof(RectTransform), typeof(Image));
            var rt = root.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(720f, 72f);
            var img = root.GetComponent<Image>();
            img.color = new Color(0.1f, 0.11f, 0.15f, 0.96f);
            img.raycastTarget = false;

            _insufficientResourcesToastText = CreateText(root.transform, "Msg", "Недостаточно ресурсов", 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            _insufficientResourcesToastText.color = new Color(1f, 0.82f, 0.82f, 1f);

            root.SetActive(false);
            _insufficientResourcesToastRoot = root;
        }

        private void ShowInsufficientResourcesToast()
        {
            ShowMineToast("Недостаточно ресурсов");
        }

        private void ShowMineToast(string message)
        {
            EnsureInsufficientResourcesToast();
            if (_insufficientResourcesToastRoot == null)
                return;
            if (_insufficientResourcesToastText != null)
                _insufficientResourcesToastText.text = string.IsNullOrWhiteSpace(message) ? "—" : message;
            _insufficientResourcesToastRoot.transform.SetAsLastSibling();
            _insufficientResourcesToastRoot.SetActive(true);
            if (_insufficientResourcesToastRoutine != null)
                StopCoroutine(_insufficientResourcesToastRoutine);
            _insufficientResourcesToastRoutine = StartCoroutine(HideInsufficientResourcesToastAfterDelay());
        }

        private IEnumerator HideInsufficientResourcesToastAfterDelay()
        {
            yield return new WaitForSecondsRealtime(InsufficientResourcesToastSeconds);
            if (_insufficientResourcesToastRoot != null)
                _insufficientResourcesToastRoot.SetActive(false);
            _insufficientResourcesToastRoutine = null;
        }

        private static string DescribeSummonError(SummonResponse response)
        {
            if (response == null) return "Не удалось призвать монстра.";
            switch (response.err)
            {
                case "not_enough_energy":
                    return $"Не хватает энергии: нужно {response.required}, доступно {response.energy}.";
                case "not_enough_gold":
                    return $"Не хватает золота: нужно {response.required}, доступно {response.gold}.";
                case "barrier_locked":
                    return "Этаж пока закрыт барьером.";
                case "summon_quote_changed":
                    return "Стоимость призыва обновилась. Проверьте новые условия перед повтором.";
                case "boss_summon_forbidden":
                    return "Призыв недоступен на этажах с боссом (4, 8, 12): ждите окончания таймера.";
                default:
                    return "Не удалось призвать монстра.";
            }
        }

        private static string DescribeAffixRerollError(AffixRerollResponse response)
        {
            if (response == null) return "Не удалось сменить аффикс.";
            switch (response.err)
            {
                case "not_enough_gold":
                    return $"Не хватает золота: нужно {response.required}, доступно {response.gold}.";
                case "not_enough_energy":
                    return $"Не хватает энергии: нужно {response.required}, доступно {response.energy}.";
                case "not_enough_ore":
                    return $"Не хватает руды: нужно {response.required}, доступно {response.ore}.";
                case "not_enough_matter":
                    return $"Не хватает материи: нужно {response.required}, доступно {response.matter}.";
                case "not_enough_ingots":
                    return $"Не хватает слитков: нужно {response.required}, доступно {response.ingots}.";
                case "not_enough_key_item":
                    return $"Не хватает ключа {response.key_id}: нужно {response.required}, есть {response.have}.";
                case "barrier_locked":
                    return "Этаж пока закрыт барьером.";
                default:
                    return "Не удалось сменить аффикс.";
            }
        }

        private async Task UnlockSelectedFloorAsync()
        {
            if (NakamaBootstrap.Instance == null || _cts == null || _cts.IsCancellationRequested)
                return;

            _unlockInFlight = true;
            var requestedFloor = _selectedFloor;
            var requestedDifficulty = _difficulty;
            var expectedTerms = _modalBarrierTerms ?? GetBarrierRequirement(_selectedFloor);
            _modalDismissButton.interactable = false;
            var unlockConfirmed = false;
            try
            {
                await NakamaBootstrap.Instance.EnsureConnectedAsync(_cts.Token);
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;

                var request = new BarrierUnlockRequest
                {
                    floor = requestedFloor,
                    difficulty = requestedDifficulty,
                    expected_barrier_terms = expectedTerms,
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch()
                };
                var reqJson = JsonUtility.ToJson(request);
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    NakamaBootstrap.Instance.Session, RpcMineBarrierUnlock, reqJson, canceller: _cts.Token);
                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return;

                var model = JsonUtility.FromJson<BarrierUnlockResponse>(payload);
                if (model == null)
                    return;

                if (!model.ok)
                {
                    ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
                    if (model.err == "barrier_quote_changed" && model.barrier_term != null)
                    {
                        _serverBarrierTerms[requestedFloor] = model.barrier_term;
                        _barrierRulesDifficulty = requestedDifficulty;
                        _barrierMultiplier = Math.Max(0, model.barrier_cost_multiplier);
                        OpenMonsterModal(_selectedFloor);
                    }
                    if (_modalSupplementalInfo != null)
                        _modalSupplementalInfo.text += "\n\n" + DescribeUnlockError(model);
                    return;
                }

                unlockConfirmed = true;
                ExpeditionAudio.Play(ExpeditionCue.BarrierUnlock);
                await RefreshAsync(_cts.Token);
                await RefreshResourcesAsync(_cts.Token);
                OpenMonsterModal(_selectedFloor);
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Unlock failed: " + e.Message);
                if (!unlockConfirmed && this != null && _cts != null && !_cts.IsCancellationRequested) ExpeditionAudio.Play(ExpeditionCue.UiBlocked);
            }
            finally
            {
                _unlockInFlight = false;
                if (_modalDismissButton != null)
                    _modalDismissButton.interactable = true;
            }
        }

        private static string DescribeUnlockError(BarrierUnlockResponse response)
        {
            if (response == null) return "Не удалось разбить барьер.";
            switch (response.err)
            {
                case "level_too_low":
                    return $"Нужен уровень {response.required_level}.";
                case "barrier_quote_changed":
                    return "Стоимость барьера обновилась. Проверьте новые требования перед повтором.";
                case "prev_floor_locked":
                    return "Сначала разбейте барьер на предыдущем этаже.";
                case "prev_monster_not_defeated":
                    return $"Сначала победите монстра на этаже {Mathf.Max(1, response.required_prev_floor)}.";
                case "not_enough_ore":
                    return $"Не хватает руды: нужно {response.required}, есть {response.ore}.";
                case "not_enough_gold":
                    return $"Не хватает золота: нужно {response.required}, есть {response.gold}.";
                case "not_enough_matter":
                    return $"Не хватает материи: нужно {response.required}, есть {response.matter}.";
                case "not_enough_key_item":
                    return $"Не хватает ключа {response.key_id}: нужно {response.required}, есть {response.have}.";
                default:
                    return "Не удалось разбить барьер.";
            }
        }

        private async Task RefreshResourcesAsync(CancellationToken ct)
        {
            try
            {
                if (_lastResources == null && PlayerResourcesService.TryReadCached(out var cachedHdr))
                {
                    _lastResources = cachedHdr;
                    ApplyHeaderResourceValues(cachedHdr);
                }

                var model = await PlayerResourcesService.GetAsync(ct);
                if (model == null || !model.ok)
                    return;
                _lastResources = model;
                ApplyHeaderResourceValues(model);
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Resource refresh failed: " + e.Message);
            }
        }

        private async Task<StatsMap> RefreshLearnedRecipesAsync(CancellationToken ct)
        {
            try
            {
                var r = await CharacterProfileService.GetAsync(ct);
                if (r != null && r.ok && r.learned_recipe_ids != null)
                    _cachedLearnedRecipeIds = r.learned_recipe_ids;
                if (r != null && r.ok) return r.stats;
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] Learned recipes refresh failed: " + e.Message);
            }
            return null;
        }

        private void ApplyResourcesFallbackFromProgression()
        {
            if (_lastResources != null || _progression == null)
                return;

            var mk = _progression.key_items != null ? Mathf.Max(0, _progression.key_items.miner_key) : 0;
            var dk = _progression.key_items != null ? Mathf.Max(0, _progression.key_items.dark_key) : 0;
            _lastResources = new PlayerResourcesRpcResponse
            {
                ok = true,
                energy = _progression.energy,
                energy_max = _progression.energy_max,
                energy_regen_cap = _progression.energy_regen_cap,
                energy_regen_seconds = _progression.energy_regen_seconds,
                ore = _progression.ore,
                gold = _progression.gold,
                ingots = _progression.ingots,
                matter = _progression.matter,
                miner_key = mk,
                dark_key = dk,
                keys = mk + dk,
            };
            ApplyHeaderResourceValues(_lastResources);
        }

        private void TryInstallEnergyHeaderPurchase()
        {
            if (_energyHeaderPurchase != null) return;
            EnsureHudIconReferences();
            // Модалка не зависит от HeaderResources: в MineScene шапки ресурсов может не быть.
            Transform modalParent;
            if (!IsMine3DScene)
            {
                // This can run before the shared shell exists. A dedicated overlay root keeps
                // shortage purchases above the dossier (240), rather than inside MineCanvas's camera.
                if (_expeditionEnergyModalHost == null)
                {
                    var host = new GameObject("MineEnergyModalHost", typeof(RectTransform), typeof(Canvas),
                        typeof(CanvasScaler), typeof(GraphicRaycaster));
                    SceneManager.MoveGameObjectToScene(host, gameObject.scene);
                    _expeditionEnergyModalHost = host.GetComponent<RectTransform>();
                    var canvas = host.GetComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = 260;
                    var scaler = host.GetComponent<CanvasScaler>();
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution = new Vector2(1080, 1920);
                    scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                    scaler.matchWidthOrHeight = .5f;
                }
                modalParent = _expeditionEnergyModalHost;
            }
            else
            {
                modalParent = FindMonsterModalParent()
                              ?? GetComponentInParent<Canvas>()?.transform
                              ?? FindFirstObjectByType<Canvas>()?.transform;
            }
            if (modalParent == null) return;
            _energyHeaderPurchase = new EnergyHeaderPurchaseController(
                modalParent,
                _energySprite,
                _matterSprite,
                _goldSprite,
                null,
                _cts != null ? _cts.Token : CancellationToken.None);
            if (_headerResourcesRoot != null)
                _energyHeaderPurchase.EnsurePlusOnEnergyRow(_headerResourcesRoot);
        }

        private void OpenEnergyBuyDialog()
        {
            TryInstallEnergyHeaderPurchase();
            _energyHeaderPurchase?.ShowPurchaseDialog();
        }

        private static bool IsEnergyShortageMessage(string message)
        {
            return !string.IsNullOrEmpty(message) &&
                   message.IndexOf("энерг", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void EnsureHeaderResources()
        {
            if (_headerResourcesRoot == null)
                _headerResourcesRoot = FindHeaderResourcesRoot();
            if (_headerResourcesRoot == null)
                return;

            BindHeaderResource(_energyBinding, _headerResourcesRoot);
            BindHeaderResource(_oreBinding, _headerResourcesRoot);
            BindHeaderResource(_goldBinding, _headerResourcesRoot);
            BindHeaderResource(_ingotsBinding, _headerResourcesRoot);
            BindHeaderResource(_matterBinding, _headerResourcesRoot);
            BindHeaderResource(_keysBinding, _headerResourcesRoot);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            TryAutoAssignHudIconReferencesInEditor();
            if (itemCatalog == null)
                itemCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<ItemCatalog>(MineRewardFormat.MainItemCatalogAssetPath);
        }
#endif

        private void EnsureHudIconReferences()
        {
            _lockSprite = keyIconSprite;
            _oreSprite = oreIconSprite;
            _goldSprite = goldIconSprite;
            _matterSprite = matterIconSprite;
            _ingotsSprite = ingotsIconSprite;
            _expSprite = expIconSprite;
            _blueprintSprite = blueprintIconSprite;
            _tesseractSprite = tesseractIconSprite;

            if (_lockSprite == null) _lockSprite = LoadSpriteAsset(HudKeyIconAssetPath);
            if (_oreSprite == null) _oreSprite = LoadSpriteAsset(HudOreIconAssetPath);
            if (_goldSprite == null) _goldSprite = LoadSpriteAsset(HudGoldIconAssetPath);
            if (_matterSprite == null) _matterSprite = LoadSpriteAsset(HudMatterIconAssetPath);
            if (_ingotsSprite == null) _ingotsSprite = LoadSpriteAsset(HudIngotsIconAssetPath);
            if (_expSprite == null) _expSprite = LoadSpriteAsset(HudExpIconAssetPath);
            if (_blueprintSprite == null) _blueprintSprite = LoadSpriteAsset(HudBlueprintIconAssetPath);
            if (_blueprintSprite == null) _blueprintSprite = _ingotsSprite;
            if (_tesseractSprite == null) _tesseractSprite = LoadSpriteAsset(HudTesseractIconAssetPath);
            if (_tesseractSprite == null) _tesseractSprite = _matterSprite;
            _energySprite = energyIconSprite;
            if (_energySprite == null) _energySprite = LoadSpriteAsset(HudEnergyIconAssetPath);
        }

        /// <summary>Иконка рецепта по полю reward_blueprint бота (green / blue / purple / gold).</summary>
        private Sprite ResolveBlueprintRewardSprite(string rewardBlueprint)
        {
            if (string.IsNullOrWhiteSpace(rewardBlueprint))
                return _blueprintSprite;
            switch (rewardBlueprint.Trim().ToLowerInvariant())
            {
                case "green": return recipeGreenSprite != null ? recipeGreenSprite : _blueprintSprite;
                case "blue": return recipeBlueSprite != null ? recipeBlueSprite : _blueprintSprite;
                case "purple": return recipePurpleSprite != null ? recipePurpleSprite : _blueprintSprite;
                case "gold": return recipeGoldSprite != null ? recipeGoldSprite : _blueprintSprite;
                default: return _blueprintSprite;
            }
        }

        /// <summary>Спрайт слота экипировки по индексу 0..7 (как EquipmentSlotId).</summary>
        public Sprite GetEquipmentSlotSprite(int slotIndex)
        {
            switch (slotIndex)
            {
                case 0: return slotHelmetSprite;
                case 1: return slotShouldersSprite;
                case 2: return slotChestSprite;
                case 3: return slotGlovesSprite;
                case 4: return slotLegsSprite;
                case 5: return slotFeetSprite;
                case 6: return slotWeaponLeftSprite;
                case 7: return slotWeaponRightSprite;
                default: return null;
            }
        }

#if UNITY_EDITOR
        private void TryAutoAssignHudIconReferencesInEditor()
        {
            var changed = false;
            if (keyIconSprite == null)
            {
                keyIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudKeyIconAssetPath);
                changed |= keyIconSprite != null;
            }

            if (oreIconSprite == null)
            {
                oreIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudOreIconAssetPath);
                changed |= oreIconSprite != null;
            }

            if (goldIconSprite == null)
            {
                goldIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudGoldIconAssetPath);
                changed |= goldIconSprite != null;
            }

            if (matterIconSprite == null)
            {
                matterIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudMatterIconAssetPath);
                changed |= matterIconSprite != null;
            }

            if (ingotsIconSprite == null)
            {
                ingotsIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudIngotsIconAssetPath);
                changed |= ingotsIconSprite != null;
            }

            if (expIconSprite == null)
            {
                expIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudExpIconAssetPath);
                changed |= expIconSprite != null;
            }

            if (blueprintIconSprite == null)
            {
                blueprintIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudBlueprintIconAssetPath);
                changed |= blueprintIconSprite != null;
            }

            if (tesseractIconSprite == null)
            {
                tesseractIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudTesseractIconAssetPath);
                changed |= tesseractIconSprite != null;
            }

            if (energyIconSprite == null)
            {
                energyIconSprite = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(HudEnergyIconAssetPath);
                changed |= energyIconSprite != null;
            }

            if (changed)
                UnityEditor.EditorUtility.SetDirty(this);
        }
#endif

        private void EnsureDifficultyTabs()
        {
            if (_difficultyTabsRoot != null && _difficultyButtons.Count == 3)
            {
                WireDifficultyTabButtons();
                return;
            }

            var existing = GameObject.Find(DifficultyTabsRootName);
            if (existing != null)
            {
                _difficultyTabsRoot = existing.transform;
                CacheDifficultyTabRefs(_difficultyTabsRoot);
                if (_difficultyButtons.Count == 3)
                {
                    WireDifficultyTabButtons();
                    ApplyDifficultyTabVisuals();
                    return;
                }
            }

            var bg = GameObject.Find("MineBackground");
            var parent = bg != null ? bg.transform : FindFirstObjectByType<Canvas>()?.transform;
            if (parent == null)
                return;

            ShrinkMineContentForDifficultyTabs();

            var rootGo = new GameObject(DifficultyTabsRootName, typeof(RectTransform));
            var rootRt = rootGo.GetComponent<RectTransform>();
            rootRt.SetParent(parent, false);
            rootRt.anchorMin = new Vector2(0.20f, 0.885f);
            rootRt.anchorMax = new Vector2(0.96f, 0.945f);
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            var hl = rootGo.AddComponent<HorizontalLayoutGroup>();
            hl.spacing = 10f;
            hl.padding = new RectOffset(4, 4, 2, 2);
            hl.childAlignment = TextAnchor.MiddleCenter;
            hl.childControlHeight = true;
            hl.childControlWidth = true;
            hl.childForceExpandHeight = true;
            hl.childForceExpandWidth = true;

            CreateDifficultyTabButton(rootRt, "easy", "ЛЁГКАЯ");
            CreateDifficultyTabButton(rootRt, "medium", "СРЕДНЯЯ");
            CreateDifficultyTabButton(rootRt, "hard", "ТЯЖЁЛАЯ");

            _difficultyTabsRoot = rootRt;
            WireDifficultyTabButtons();
            ApplyDifficultyTabVisuals();

            var title = GameObject.Find("Title");
            if (title != null)
            {
                var titleRt = title.GetComponent<RectTransform>();
                if (titleRt != null)
                {
                    titleRt.anchorMin = new Vector2(0.34f, 0.945f);
                    titleRt.anchorMax = new Vector2(0.80f, 0.985f);
                }
            }
        }

        private static void ShrinkMineContentForDifficultyTabs()
        {
            SetRectAnchorMaxY(GameObject.Find("CardsScrollView"), 0.875f);
            SetRectAnchorMaxY(GameObject.Find("FloorLift"), 0.875f);
        }

        private static void SetRectAnchorMaxY(GameObject go, float maxY)
        {
            if (go == null)
                return;
            var rt = go.GetComponent<RectTransform>();
            if (rt == null)
                return;
            var max = rt.anchorMax;
            max.y = maxY;
            rt.anchorMax = max;
        }

        private void CreateDifficultyTabButton(Transform parent, string difficultyId, string label)
        {
            var go = new GameObject("Diff_" + difficultyId, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement), typeof(CanvasGroup));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = new Color(0.14f, 0.16f, 0.20f, 0.98f);
            var le = go.GetComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minHeight = 40f;
            le.preferredHeight = 44f;

            var txt = CreateText(rt, "Label", label, 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            txt.color = Color.white;
            txt.fontStyle = FontStyle.Bold;

            var neon = go.AddComponent<UiNeonPulseOutline>();
            neon.SetHighlight(false);

            _difficultyButtons[difficultyId] = go.GetComponent<Button>();
            _difficultyNeon[difficultyId] = neon;
            _difficultyCanvasGroups[difficultyId] = go.GetComponent<CanvasGroup>();
            _difficultyLabels[difficultyId] = txt;
        }

        private void CacheDifficultyTabRefs(Transform root)
        {
            _difficultyButtons.Clear();
            _difficultyNeon.Clear();
            _difficultyCanvasGroups.Clear();
            _difficultyLabels.Clear();
            if (root == null)
                return;

            CacheOneDifficultyTab(root, "easy");
            CacheOneDifficultyTab(root, "medium");
            CacheOneDifficultyTab(root, "hard");
        }

        private void CacheOneDifficultyTab(Transform root, string difficultyId)
        {
            var tr = root.Find("Diff_" + difficultyId);
            if (tr == null)
                return;
            var btn = tr.GetComponent<Button>();
            if (btn == null)
                return;
            _difficultyButtons[difficultyId] = btn;
            var neon = tr.GetComponent<UiNeonPulseOutline>() ?? tr.gameObject.AddComponent<UiNeonPulseOutline>();
            _difficultyNeon[difficultyId] = neon;
            var cg = tr.GetComponent<CanvasGroup>() ?? tr.gameObject.AddComponent<CanvasGroup>();
            _difficultyCanvasGroups[difficultyId] = cg;
            _difficultyLabels[difficultyId] = FindTextByName(tr, "Label");
        }

        private void WireDifficultyTabButtons()
        {
            foreach (var kv in _difficultyButtons)
            {
                var diff = kv.Key;
                var btn = kv.Value;
                if (btn == null)
                    continue;
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(() => OnDifficultyTabClicked(diff));
            }
        }

        private void OnDifficultyTabClicked(string difficulty)
        {
            if (string.IsNullOrWhiteSpace(difficulty))
                return;
            if (string.Equals(difficulty, _difficulty, StringComparison.OrdinalIgnoreCase))
                return;

            if (!IsDifficultyUnlocked(difficulty))
            {
                ShowMineToast(DescribeDifficultyLocked(difficulty));
                return;
            }

            // В 3D сразу крутим шахту (не ждём RPC) — иначе кажется, что кнопки «мёртвые».
            if (IsMine3DScene)
            {
                SyncMine3DShaftDifficulty(difficulty, animated: true);
                var prev = _difficulty;
                _difficulty = difficulty;
                RebindMine3DRowsAfterDifficultyChange();
                ApplyDifficultyTabVisuals();
                Mine3DUiBevel.ApplyDifficultySelection(difficulty);
                _ = SetDifficultyAsyncKeepingVisual(difficulty, prev);
                return;
            }

            _ = SetDifficultyAsync(difficulty);
        }

        private async Task SetDifficultyAsyncKeepingVisual(string difficulty, string previousDifficulty)
        {
            await SetDifficultyAsync(difficulty);
            // Если RPC не сменил сложность — откатываем визуал к фактической.
            if (!string.Equals(_difficulty, difficulty, StringComparison.OrdinalIgnoreCase))
            {
                SyncMine3DShaftDifficulty(_difficulty, animated: true);
                RebindMine3DRowsAfterDifficultyChange();
                ApplyDifficultyTabVisuals();
                return;
            }

            // RPC мог вернуть !ok, не тронув _difficulty (остался optimistic) — сверим с previous при failure toast.
            _ = previousDifficulty;
        }

        private static string DescribeDifficultyLocked(string difficulty)
        {
            if (string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                return "Средняя шахта откроется после победы над боссом 12 этажа на Лёгкой.";
            if (string.Equals(difficulty, "hard", StringComparison.OrdinalIgnoreCase))
                return "Тяжёлая шахта откроется после победы над боссом 12 этажа на Средней.";
            return "Сложность пока закрыта.";
        }

        private async Task SetDifficultyAsync(string difficulty)
        {
            if (_setDifficultyInFlight || _cts == null || _cts.IsCancellationRequested)
                return;
            if (NakamaBootstrap.Instance == null)
                return;

            _setDifficultyInFlight = true;
            SetDifficultyButtonsInteractable(false);
            try
            {
                await NakamaBootstrap.Instance.EnsureConnectedAsync(_cts.Token);
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return;

                var request = new SetDifficultyRequest
                {
                    difficulty = difficulty,
                    session_epoch = NakamaBootstrap.GetLocalSessionEpoch()
                };
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    NakamaBootstrap.Instance.Session, RpcMineSetDifficulty, JsonUtility.ToJson(request), canceller: _cts.Token);
                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return;

                var model = JsonUtility.FromJson<SetDifficultyResponse>(payload);
                if (model == null)
                    return;

                if (!model.ok)
                {
                    if (string.Equals(model.err, "difficulty_locked", StringComparison.OrdinalIgnoreCase))
                        ShowMineToast(DescribeDifficultyLocked(difficulty));
                    else
                        ShowMineToast("Не удалось сменить сложность шахты.");
                    if (model.progression != null)
                        ApplyUnlockedFromProgression(model.progression);
                    // Откат optimistic switch в 3D.
                    if (IsMine3DScene && model.progression?.mine != null &&
                        !string.IsNullOrWhiteSpace(model.progression.mine.current_difficulty))
                    {
                        _difficulty = model.progression.mine.current_difficulty;
                        SyncMine3DShaftDifficulty(_difficulty, animated: true);
                        RebindMine3DRowsAfterDifficultyChange();
                    }
                    ApplyDifficultyTabVisuals();
                    return;
                }

                _difficulty = string.IsNullOrWhiteSpace(model.difficulty) ? difficulty : model.difficulty;
                if (model.unlocked != null)
                {
                    _unlockedEasy = Mathf.Max(1, model.unlocked.easy);
                    _unlockedMedium = Mathf.Max(0, model.unlocked.medium);
                    _unlockedHard = Mathf.Max(0, model.unlocked.hard);
                }
                else if (model.progression != null)
                {
                    ApplyUnlockedFromProgression(model.progression);
                }

                if (model.progression != null)
                    _progression = model.progression;

                CloseMonsterModal();
                SyncMine3DShaftDifficulty(_difficulty, animated: true);
                RebindMine3DRowsAfterDifficultyChange();
                await RefreshAsync(_cts.Token);
                await RefreshResourcesAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MineScene] SetDifficulty failed: " + e.Message);
                ShowMineToast("Не удалось сменить сложность шахты.");
            }
            finally
            {
                _setDifficultyInFlight = false;
                SetDifficultyButtonsInteractable(true);
                ApplyDifficultyTabVisuals();
            }
        }

        private void SetDifficultyButtonsInteractable(bool interactable)
        {
            foreach (var kv in _difficultyButtons)
            {
                if (kv.Value != null)
                    kv.Value.interactable = interactable;
            }
        }

        private void ApplyDifficultyTabVisuals()
        {
            if (_difficultyButtons.Count == 0 && IsMine3DScene)
            {
                Mine3DUiBevel.ApplyDifficultySelection(_difficulty);
                return;
            }

            if (_difficultyButtons.Count == 0)
                return;

            ApplyOneDifficultyTabVisual("easy", "ЛЁГКАЯ");
            ApplyOneDifficultyTabVisual("medium", "СРЕДНЯЯ");
            ApplyOneDifficultyTabVisual("hard", "ТЯЖЁЛАЯ");

            if (_expeditionPresentation != null)
                ExpeditionMinePresentation.ApplyDifficultyStyle(_difficultyTabsRoot, _difficulty);

            if (IsMine3DScene)
                Mine3DUiBevel.ApplyDifficultySelection(_difficulty);
        }

        private void ApplyOneDifficultyTabVisual(string difficultyId, string baseLabel)
        {
            var selected = string.Equals(_difficulty, difficultyId, StringComparison.OrdinalIgnoreCase);
            var unlocked = IsDifficultyUnlocked(difficultyId);

            if (_difficultyNeon.TryGetValue(difficultyId, out var neon) && neon != null)
                neon.SetHighlight(selected);

            if (_difficultyCanvasGroups.TryGetValue(difficultyId, out var cg) && cg != null)
            {
                cg.alpha = unlocked ? (selected ? 1f : 0.72f) : 0.38f;
                cg.blocksRaycasts = true;
                cg.interactable = true;
            }

            if (_difficultyLabels.TryGetValue(difficultyId, out var label) && label != null)
            {
                label.text = unlocked ? baseLabel : (baseLabel + " ·");
                label.color = selected
                    ? new Color(0.55f, 1f, 0.55f, 1f)
                    : (unlocked ? Color.white : new Color(0.75f, 0.75f, 0.78f, 1f));
            }

            if (_difficultyButtons.TryGetValue(difficultyId, out var btn) && btn != null)
            {
                if (btn.transform.Find("Face") != null)
                {
                    Color faceOn;
                    Color faceOff;
                    if (string.Equals(difficultyId, "easy", StringComparison.OrdinalIgnoreCase))
                    {
                        faceOn = new Color(0.20f, 0.62f, 0.30f, 1f);
                        faceOff = new Color(0.20f, 0.22f, 0.20f, 1f);
                    }
                    else if (string.Equals(difficultyId, "medium", StringComparison.OrdinalIgnoreCase))
                    {
                        faceOn = new Color(0.62f, 0.55f, 0.22f, 1f);
                        faceOff = new Color(0.22f, 0.22f, 0.24f, 1f);
                    }
                    else
                    {
                        faceOn = new Color(0.70f, 0.22f, 0.18f, 1f);
                        faceOff = new Color(0.24f, 0.18f, 0.18f, 1f);
                    }

                    Mine3DUiBevel.SetFaceColor(btn, selected ? faceOn : faceOff, selected);
                }
                else
                {
                    var img = btn.GetComponent<Image>();
                    if (img != null)
                    {
                        img.color = selected
                            ? new Color(0.12f, 0.28f, 0.14f, 0.98f)
                            : new Color(0.14f, 0.16f, 0.20f, 0.98f);
                    }
                }
            }
        }

        private static Transform FindHeaderResourcesRoot()
        {
            var go = GameObject.Find("HeaderResources");
            return go != null ? go.transform : null;
        }

        private Transform CreateHeaderResourcesRoot()
        {
            var bg = GameObject.Find("MineBackground");
            var parent = bg != null ? bg.transform : FindFirstObjectByType<Canvas>()?.transform;
            if (parent == null) return null;

            var rootGo = new GameObject("HeaderResources", typeof(RectTransform), typeof(Image));
            var rt = rootGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.20f, 0.90f);
            rt.anchorMax = new Vector2(0.96f, 0.985f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rootGo.GetComponent<Image>().color = new Color(0.05f, 0.07f, 0.12f, 0.92f);

            var entries = new[] { "Energy", "ore", "Gold", "ingots", "matter", "keys" };
            var width = 1f / entries.Length;
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = new GameObject(entries[i], typeof(RectTransform));
                var entryRt = entry.GetComponent<RectTransform>();
                entryRt.SetParent(rt, false);
                entryRt.anchorMin = new Vector2(i * width, 0f);
                entryRt.anchorMax = new Vector2((i + 1) * width, 1f);
                entryRt.offsetMin = new Vector2(2f, 2f);
                entryRt.offsetMax = new Vector2(-2f, -2f);

                var label = CreateText(entryRt, "Label", entries[i], 12, TextAnchor.UpperCenter, new Vector2(0f, 0.48f), new Vector2(1f, 1f));
                label.color = new Color(0.82f, 0.88f, 0.98f);
                var value = CreateText(entryRt, "Value", "—", 15, TextAnchor.LowerCenter, new Vector2(0f, 0f), new Vector2(1f, 0.58f));
                value.color = Color.white;
            }

            return rt;
        }

        private void RenderCachedWallet()
        {
            if (!PlayerResourcesService.TryReadCached(out var confirmed)) return;
            _lastResources = confirmed;
            ApplyHeaderResourceValues(confirmed);
        }

        private void ApplyHeaderResourceValues(PlayerResourcesRpcResponse model)
        {
            model = PlayerResourcesService.ForDisplay(model);
            if (model == null) return;
            SetHeaderResourceText(_energyBinding, Mathf.Max(0, model.energy).ToString());
            SetHeaderResourceText(_oreBinding, FormatCompact(model.ore));
            SetHeaderResourceText(_goldBinding, FormatCompact(model.gold));
            SetHeaderResourceText(_ingotsBinding, FormatCompact(model.ingots));
            SetHeaderResourceText(_matterBinding, FormatCompact(model.matter));
            var keyTotal = model.miner_key + model.dark_key;
            if (keyTotal <= 0 && model.keys > 0)
                keyTotal = model.keys;
            SetHeaderResourceText(_keysBinding, FormatCompact(keyTotal));
        }

        private static void BindHeaderResource(ResourceValueBinding binding, Transform headerRoot)
        {
            if (binding == null || headerRoot == null || binding.IsBound) return;
            var entryRoot = FindChildByName(headerRoot, binding.entryName);
            if (entryRoot == null) return;
            var valueRoot = FindChildByName(entryRoot, "Value") ?? entryRoot;
            binding.uiText = FindAnyTextOnOrUnder(valueRoot);
        }

        private static void SetHeaderResourceText(ResourceValueBinding binding, string value)
        {
            if (binding?.uiText != null)
                binding.uiText.text = value;
        }

        private static Transform FindChildByName(Transform root, string name)
        {
            if (root == null || string.IsNullOrWhiteSpace(name)) return null;
            var all = root.GetComponentsInChildren<Transform>(true);
            foreach (var t in all)
                if (t != null && string.Equals(t.gameObject.name, name, StringComparison.OrdinalIgnoreCase))
                    return t;
            return null;
        }

        private static Text FindAnyTextOnOrUnder(Transform root)
        {
            if (root == null) return null;
            var self = root.GetComponent<Text>();
            return self != null ? self : root.GetComponentInChildren<Text>(true);
        }

        private static string FormatCompact(long value)
        {
            var safe = Math.Max(0L, value);
            if (safe < 1000) return safe.ToString();
            if (safe < 1000000) return (safe / 1000f).ToString("0.#") + "K";
            return (safe / 1000000f).ToString("0.#") + "M";
        }

        private static int BarrierCostMultiplier(string difficulty)
        {
            if (string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                return 3;
            if (string.Equals(difficulty, "hard", StringComparison.OrdinalIgnoreCase))
                return 5;
            return 1;
        }

        private BarrierRequirement GetBarrierRequirement(int floor)
        {
            if (string.Equals(_barrierRulesDifficulty, _difficulty, StringComparison.Ordinal) && _serverBarrierTerms.TryGetValue(floor, out var quoted))
                return CloneBarrierTerm(quoted);
            if (!BarrierRequirements.TryGetValue(Mathf.Clamp(floor, 1, 12), out var baseReq) || baseReq == null)
                return null;

            var mul = BarrierCostMultiplier(_difficulty);
            return new BarrierRequirement
            {
                schema = 1, floor = floor,
                level = baseReq.level,
                ore = baseReq.ore * mul,
                gold = baseReq.gold * mul,
                matter = baseReq.matter * mul,
                key_id = baseReq.key_id ?? "",
                key_amount = baseReq.key_amount,
            };
        }

        private static BarrierRequirement CloneBarrierTerm(BarrierRequirement value) => new()
        {
            schema = 1, floor = value.floor, level = value.level, ore = value.ore, gold = value.gold, matter = value.matter,
            key_id = value.key_id ?? "", key_amount = value.key_amount,
        };

        private bool IsPrevMonsterDefeatedForBarrier(int barrierFloor)
        {
            if (barrierFloor <= 1)
                return true;
            return _mineByFloor.TryGetValue(barrierFloor - 1, out var prev) && prev != null && prev.wins > 0;
        }

        private string BuildBarrierInfoText(int floor, BarrierRequirement req)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Этаж {floor} закрыт барьером.");
            var mul = string.Equals(_barrierRulesDifficulty, _difficulty, StringComparison.Ordinal) ? _barrierMultiplier : BarrierCostMultiplier(_difficulty);
            if (mul != 1)
                sb.AppendLine($"Стоимость ×{mul} для текущей сложности шахты.");
            return sb.ToString();
        }

        private void PopulateBarrierRequirements(int floor, BarrierRequirement req)
        {
            if (_modalBarrierRequirementsRoot == null)
                return;

            ClearDynamicRows(_modalBarrierRequirementsRoot);

            if (_modalBarrierRequirementsTitle != null)
                _modalBarrierRequirementsTitle.gameObject.SetActive(true);

            var entries = new List<RewardEntry>(8);

            if (req == null)
            {
                entries.Add(new RewardEntry
                {
                    icon = null,
                    text = floor <= 1 ? "Этаж открыт с начала (барьер не нужен)." : "Нет данных о стоимости барьера.",
                    color = Color.white
                });
                RenderBarrierRequirementsList(_modalBarrierRequirementsRoot, entries);
                _modalBarrierRequirementsRoot.gameObject.SetActive(true);
                return;
            }

            var hasAny = false;
            if (floor > 1)
            {
                var prevOk = IsPrevMonsterDefeatedForBarrier(floor);
                entries.Add(new RewardEntry
                {
                    icon = null,
                    text = prevOk
                        ? $"Победа на этаже {floor - 1}    да"
                        : $"Победа на этаже {floor - 1}    нет",
                    color = GetEnoughColor(prevOk),
                });
                hasAny = true;
            }

            if (req.level > 0)
            {
                var haveLevel = Mathf.Max(0, _progression != null ? _progression.level : 0);
                var levelOk = haveLevel >= req.level;
                entries.Add(new RewardEntry
                {
                    icon = null,
                    text = $"Уровень    {FormatAmountPair(haveLevel, req.level)}",
                    color = GetEnoughColor(levelOk),
                });
                hasAny = true;
            }

            if (req.ore > 0)
            {
                _oreSprite ??= LoadSpriteAsset(HudOreIconAssetPath);
                var haveOre = Math.Max(0L, _lastResources != null ? _lastResources.ore : (_progression != null ? _progression.ore : 0L));
                entries.Add(new RewardEntry
                {
                    icon = _oreSprite,
                    text = FormatAmountPair(haveOre, req.ore),
                    color = GetEnoughColor(haveOre >= req.ore),
                });
                hasAny = true;
            }

            if (req.gold > 0)
            {
                _goldSprite ??= LoadSpriteAsset(HudGoldIconAssetPath);
                var haveGold = Math.Max(0L, _lastResources != null ? _lastResources.gold : (_progression != null ? _progression.gold : 0L));
                entries.Add(new RewardEntry
                {
                    icon = _goldSprite,
                    text = FormatAmountPair(haveGold, req.gold),
                    color = GetEnoughColor(haveGold >= req.gold),
                });
                hasAny = true;
            }

            if (req.matter > 0)
            {
                _matterSprite ??= LoadSpriteAsset(HudMatterIconAssetPath);
                var haveMatter = Math.Max(0L, _lastResources != null ? _lastResources.matter : (_progression != null ? _progression.matter : 0L));
                entries.Add(new RewardEntry
                {
                    icon = _matterSprite,
                    text = FormatAmountPair(haveMatter, req.matter),
                    color = GetEnoughColor(haveMatter >= req.matter),
                });
                hasAny = true;
            }

            if (!string.IsNullOrWhiteSpace(req.key_id) && req.key_amount > 0)
            {
                _lockSprite ??= LoadSpriteAsset(HudKeyIconAssetPath);
                var haveKey = Math.Max(0, GetOwnedKeyAmount(req.key_id));
                entries.Add(new RewardEntry
                {
                    icon = _lockSprite,
                    text = FormatAmountPair(haveKey, req.key_amount),
                    color = GetEnoughColor(haveKey >= req.key_amount),
                });
                hasAny = true;
            }

            if (!hasAny)
                entries.Add(new RewardEntry { icon = null, text = "Без доп. условий", color = Color.white });

            RenderBarrierRequirementsList(_modalBarrierRequirementsRoot, entries);
            _modalBarrierRequirementsRoot.gameObject.SetActive(true);
        }

        private void PopulateMonsterRewards(PveBotInfo bot, MonsterModalView view)
        {
            if (_modalMonsterRewardsColumnsRoot == null)
                return;
            if (_modalMonsterRewardsTitle != null)
                _modalMonsterRewardsTitle.gameObject.SetActive(true);
            ClearDynamicRows(_modalMonsterRewardsColumnsRoot);

            var entries = new List<RewardEntry>(8);

            if (bot == null)
            {
                entries.Add(new RewardEntry { icon = null, text = "Награды: —", color = Color.white });
                _modalMonsterRewardsColumnsRoot.gameObject.SetActive(true);
                RenderIconValueGrid(_modalMonsterRewardsColumnsRoot, entries, IsMine3DScene ? 6 : MonsterModalView.ExpeditionRewardColumns, stackIconOverValue: true);
                return;
            }

            _oreSprite ??= LoadSpriteAsset(HudOreIconAssetPath);
            _goldSprite ??= LoadSpriteAsset(HudGoldIconAssetPath);
            _matterSprite ??= LoadSpriteAsset(HudMatterIconAssetPath);
            _ingotsSprite ??= LoadSpriteAsset(HudIngotsIconAssetPath);
            _lockSprite ??= LoadSpriteAsset(HudKeyIconAssetPath);

            _expSprite ??= LoadSpriteAsset(HudExpIconAssetPath);
            _blueprintSprite ??= LoadSpriteAsset(HudBlueprintIconAssetPath);
            if (_blueprintSprite == null) _blueprintSprite = _ingotsSprite;
            _tesseractSprite ??= LoadSpriteAsset(HudTesseractIconAssetPath);
            if (_tesseractSprite == null) _tesseractSprite = _matterSprite;

            var isBossFloor = bot.floor == 4 || bot.floor == 8 || bot.floor == 12;
            // Превью как award_pve_victory: base × mine_reward_multiplier(difficulty).
            var rewardXp = ScaleMineReward(bot.reward_xp);
            var rewardGold = ScaleMineReward(bot.reward_gold);
            var rewardOre = ScaleMineReward(bot.reward_ore);
            var rewardIngots = ScaleMineReward(bot.reward_ingots);
            if (isBossFloor) rewardIngots = ScaleRewardFactor(rewardIngots, _bossIngotMultiplier);
            var ingotChance = Mathf.Clamp01(_hasRewardRules ? bot.ingot_drop_chance : IngotDropChanceNonBoss(bot.floor));
            if (!isBossFloor && ingotChance <= 0) rewardIngots = 0;
            if (rewardXp > 0)
                entries.Add(new RewardEntry { icon = _expSprite, text = FormatCompact(rewardXp), color = Color.white,
                    hintTitle = "Опыт", hint = "Повышает уровень героя." });
            if (rewardGold > 0)
                entries.Add(new RewardEntry { icon = _goldSprite, text = FormatCompact(rewardGold), color = Color.white,
                    hintTitle = "Золото", hint = "Валюта для покупок и крафта." });
            if (rewardOre > 0)
                entries.Add(new RewardEntry { icon = _oreSprite, text = FormatCompact(rewardOre), color = Color.white,
                    hintTitle = "Руда", hint = "Ресурс для крафта снаряжения." });
            if (rewardIngots > 0)
            {
                var n = FormatCompact(rewardIngots);
                string ingotLabel;
                if (!isBossFloor)
                {
                    var pct = ingotChance * 100f;
                    ingotLabel = pct >= 100 ? n : $"{n}(~{pct:0.#}%)";
                }
                else
                {
                    ingotLabel = FormatCompact(rewardIngots);
                }

                var ingotIcon = MineRewardFormat.IngotIconForDifficulty(_difficulty, itemCatalog, _ingotsSprite);
                var ingot = itemCatalog != null ? itemCatalog.Get(MineRewardFormat.IngotDefIdForDifficulty(_difficulty)) : null;
                entries.Add(new RewardEntry { icon = ingotIcon, text = ingotLabel, color = Color.white,
                    hintTitle = ingot?.DisplayName ?? "Слиток", hint = "Ресурс для крафта снаряжения." });
            }
            if (!string.IsNullOrWhiteSpace(bot.reward_key_id) && bot.reward_key_amount > 0)
                entries.Add(new RewardEntry { icon = _lockSprite, text = $"{bot.reward_key_id} x{bot.reward_key_amount}", color = Color.white,
                    hintTitle = "Ключ шахты", hint = "Открывает проход на следующие этажи." });

            if (bot.reward_matter_min > 0 || bot.reward_matter_max > 0)
            {
                var minMatter = ScaleMineReward(Mathf.Max(0, bot.reward_matter_min));
                var maxMatter = ScaleMineReward(Mathf.Max(bot.reward_matter_min, bot.reward_matter_max));
                maxMatter = Mathf.Max(minMatter, maxMatter);
                var matterText = minMatter == maxMatter
                    ? FormatCompact(minMatter)
                    : $"{FormatCompact(minMatter)}-{FormatCompact(maxMatter)}";
                entries.Add(new RewardEntry { icon = _matterSprite, text = matterText, color = Color.white,
                    hintTitle = "Материя", hint = "Редкая валюта для покупок в магазине." });
            }

            var recipePct = _hasRewardRules ? Mathf.Clamp01(bot.recipe_drop_chance) * 100f : MineRecipeDropChancePercent(bot.floor);
            var v43RecipeFloor = !isBossFloor && !string.IsNullOrEmpty(MineExpectedRecipeItemId(bot.floor, _difficulty));

            if (!v43RecipeFloor && !string.IsNullOrWhiteSpace(bot.reward_blueprint))
            {
                var bp = bot.reward_blueprint.Trim();
                entries.Add(new RewardEntry
                {
                    icon = ResolveBlueprintRewardSprite(bp),
                    text = MineRewardFormat.LegacyBlueprintShortLabel(bp),
                    color = Color.white,
                    hintTitle = "Рецепт снаряжения",
                    hint = "Изучи, чтобы открыть чертёж в мастерской."
                });
            }

            if (v43RecipeFloor && recipePct > 0)
            {
                var expectedId = MineExpectedRecipeItemId(bot.floor, _difficulty);
                var already = !string.IsNullOrEmpty(expectedId) &&
                              MineRecipeDropLearned(expectedId, _cachedLearnedRecipeIds);
                if (!already)
                {
                    var slotRu = MineRewardFormat.RecipeSlotNameRuFromRecipeItemId(expectedId);
                    string recipeLabel;
                    if (recipePct >= 100)
                    {
                        recipeLabel = string.IsNullOrEmpty(slotRu) ? "Рецепт" : $"Рецепт {slotRu}";
                    }
                    else
                    {
                        recipeLabel = string.IsNullOrEmpty(slotRu)
                            ? $"Рецепт(~{recipePct:0.#}%)"
                            : $"Рецепт {slotRu}(~{recipePct:0.#}%)";
                    }
                    var recipeIcon = string.IsNullOrEmpty(expectedId)
                        ? _blueprintSprite
                        : MineRewardFormat.ItemIconOrFallback(itemCatalog, expectedId, _blueprintSprite);
                    entries.Add(new RewardEntry
                    {
                        icon = recipeIcon,
                        text = recipeLabel,
                        color = new Color(0.95f, 0.92f, 0.75f),
                        hintTitle = string.IsNullOrEmpty(slotRu) ? "Рецепт снаряжения" : $"Рецепт {slotRu}",
                        hint = "Изучи, чтобы открыть чертёж в мастерской."
                    });
                }
            }

            if (bot.relic_recipe_chance > 0 && bot.relic_recipe_ids != null &&
                System.Array.Exists(bot.relic_recipe_ids, id => !MineRecipeDropLearned(id, _cachedLearnedRecipeIds)))
            {
                entries.Add(new RewardEntry
                {
                    icon = ResolveBlueprintRewardSprite(bot.relic_recipe_rarity),
                    text = $"Рецепт реликвии ({bot.relic_recipe_chance:0.#}%)",
                    color = new Color(0.95f, 0.92f, 0.75f),
                    hintTitle = "Рецепт реликвии",
                    hint = "Изучи, чтобы открыть крафт реликвии."
                });
            }

            if (bot.reward_tesseract_chance > 0f)
            {
                var pct = Mathf.RoundToInt(bot.reward_tesseract_chance * 100f);
                entries.Add(new RewardEntry { icon = _tesseractSprite, text = $"Тессеракт: {pct}%", color = Color.white,
                    hintTitle = "Тессеракт", hint = "Редкий ресурс для крафта легендарного снаряжения." });
            }

            if (bot.craft_boost_amount > 0 && !string.IsNullOrEmpty(bot.craft_boost_id))
            {
                var boost = itemCatalog != null ? itemCatalog.Get(bot.craft_boost_id) : null;
                entries.Add(new RewardEntry
                {
                    icon = boost?.Icon ?? Resources.Load<Sprite>("Expedition/ItemIcons/" + bot.craft_boost_id),
                    text = $"×{bot.craft_boost_amount}",
                    color = ExpeditionTheme.Amber,
                    hintTitle = boost?.DisplayName ?? "Ускоритель",
                    hint = "Сокращает время запущенного крафта в мастерской."
                });
            }

            if (entries.Count == 0)
                entries.Add(new RewardEntry { icon = null, text = "Награды: —", color = Color.white });

            RenderIconValueGrid(_modalMonsterRewardsColumnsRoot, entries, IsMine3DScene ? 6 : MonsterModalView.ExpeditionRewardColumns, stackIconOverValue: true, view: view);
            _modalMonsterRewardsColumnsRoot.gameObject.SetActive(true);
        }

        /// <summary>
        /// Требования барьера — вертикальный список (по одной строке на условие),
        /// чтобы длинные числа have/need не ломались посередине.
        /// </summary>
        private void RenderBarrierRequirementsList(RectTransform verticalParent, List<RewardEntry> entries)
        {
            if (verticalParent == null || entries == null || entries.Count == 0)
                return;

            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                CreateBarrierRequirementRow(verticalParent, e.icon, e.text, e.color);
            }
        }

        private void RenderIconValueGrid(RectTransform verticalParent, List<RewardEntry> entries, int columns, bool stackIconOverValue, MonsterModalView view = null)
        {
            if (verticalParent == null || entries == null || entries.Count == 0)
                return;

            var rowPreferredHeight = stackIconOverValue ? 120f : 72f;
            var rowAlignment = stackIconOverValue ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;

            for (var i = 0; i < entries.Count; i += columns)
            {
                var rowGo = new GameObject("GridRow", typeof(RectTransform));
                var rowRt = rowGo.GetComponent<RectTransform>();
                rowRt.SetParent(verticalParent, false);
                var h = rowGo.AddComponent<HorizontalLayoutGroup>();
                h.spacing = stackIconOverValue ? 6f : 8f;
                h.padding = new RectOffset(0, 0, 0, 0);
                h.childAlignment = rowAlignment;
                h.childControlHeight = true;
                h.childControlWidth = true;
                h.childForceExpandHeight = false;
                h.childForceExpandWidth = true;
                var rowLe = rowGo.AddComponent<LayoutElement>();
                rowLe.preferredHeight = rowPreferredHeight;
                rowLe.flexibleWidth = 1f;

                for (var c = 0; c < columns && i + c < entries.Count; c++)
                {
                    var e = entries[i + c];
                    if (stackIconOverValue)
                        CreateRewardStackCell(rowRt, e, view);
                    else
                        CreateIconValueRow(rowRt, e.icon, e.text, e.color);
                }
            }
        }

        /// <summary>Иконка фиксированного размера сверху, значение снизу — для строки наград.</summary>
        private void CreateRewardStackCell(RectTransform parent, RewardEntry entry, MonsterModalView view)
        {
            if (parent == null)
                return;

            //const float iconSize = 36f;
            const float iconSize = 60f;

            var cell = new GameObject("RewardCell", typeof(RectTransform), typeof(LayoutElement));
            var cellRt = cell.GetComponent<RectTransform>();
            cellRt.SetParent(parent, false);
            var cellLe = cell.GetComponent<LayoutElement>();
            cellLe.flexibleWidth = 1f;
            cellLe.minWidth = 40f;
            if (view != null && !string.IsNullOrEmpty(entry.hintTitle))
            {
                var hitTarget = cell.AddComponent<Image>();
                hitTarget.color = Color.clear;
                var button = cell.AddComponent<Button>();
                button.targetGraphic = hitTarget;
                button.transition = Selectable.Transition.None;
                button.onClick.AddListener(() => view.ShowRewardHint(cellRt, entry.hintTitle, entry.hint));
            }

            var v = cell.AddComponent<VerticalLayoutGroup>();
            v.spacing = 4f;
            v.padding = new RectOffset(2, 2, 0, 0);
            v.childAlignment = TextAnchor.UpperCenter;
            v.childControlHeight = true;
            v.childControlWidth = true;
            v.childForceExpandHeight = false;
            v.childForceExpandWidth = true;

            if (entry.icon != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                var iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.SetParent(cellRt, false);
                var iconImage = iconGo.GetComponent<Image>();
                iconImage.sprite = entry.icon;
                iconImage.preserveAspect = true;
                iconImage.raycastTarget = false;
                iconImage.color = Color.white;
                var iconLe = iconGo.GetComponent<LayoutElement>();
                iconLe.minWidth = iconSize;
                iconLe.minHeight = iconSize;
                iconLe.preferredWidth = iconSize;
                iconLe.preferredHeight = iconSize;
                iconLe.flexibleWidth = 0f;
                iconLe.flexibleHeight = 0f;
            }

            var labelGo = new GameObject("Value", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            var labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.SetParent(cellRt, false);
            var label = labelGo.GetComponent<Text>();
            label.font = _modalMonsterRewardsValueFont != null ? _modalMonsterRewardsValueFont : GetBuiltinFont();
            label.fontStyle = FontStyle.Bold;
            label.fontSize = 30;
            label.color = entry.color;
            label.alignment = TextAnchor.MiddleCenter;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = entry.text;
            label.raycastTarget = false;
            var labelLe = labelGo.GetComponent<LayoutElement>();
            labelLe.minHeight = 34f;
            labelLe.preferredHeight = 36f;
            labelLe.flexibleWidth = 1f;
        }

        private static void ClearDynamicRows(RectTransform root)
        {
            if (root == null)
                return;
            for (var i = root.childCount - 1; i >= 0; i--)
            {
                var child = root.GetChild(i);
                if (child == null)
                    continue;
                child.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(child.gameObject);
                else DestroyImmediate(child.gameObject);
            }
        }

        private void CreateIconValueRow(RectTransform parent, Sprite icon, string value, Color textColor)
        {
            CreateBarrierRequirementRow(parent, icon, value, textColor);
        }

        private static TMP_FontAsset _barrierBulletFont;
        private static Material _barrierBulletDropShadowMaterial;

        private void CreateBarrierRequirementRow(RectTransform parent, Sprite icon, string value, Color textColor)
        {
            if (parent == null)
                return;

            const float iconSize = 48f;
            const float rowHeight = 52f;

            var row = new GameObject("RequirementRow", typeof(RectTransform), typeof(LayoutElement));
            var rowRt = row.GetComponent<RectTransform>();
            rowRt.SetParent(parent, false);
            var rowLayout = row.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(8, 8, 2, 2);
            rowLayout.spacing = 12f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlHeight = true;
            rowLayout.childControlWidth = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;
            var rowLe = row.GetComponent<LayoutElement>();
            rowLe.preferredHeight = rowHeight;
            rowLe.minHeight = rowHeight;
            rowLe.flexibleWidth = 1f;

            CreateBarrierRequirementBullet(rowRt);

            if (icon != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                var iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.SetParent(rowRt, false);
                var iconImage = iconGo.GetComponent<Image>();
                iconImage.sprite = icon;
                iconImage.preserveAspect = true;
                iconImage.raycastTarget = false;
                iconImage.color = Color.white;
                var iconLe = iconGo.GetComponent<LayoutElement>();
                iconLe.minWidth = iconSize;
                iconLe.minHeight = iconSize;
                iconLe.preferredWidth = iconSize;
                iconLe.preferredHeight = iconSize;
                iconLe.flexibleWidth = 0f;
                iconLe.flexibleHeight = 0f;
            }

            var labelGo = new GameObject("Value", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            var labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.SetParent(rowRt, false);
            var label = labelGo.GetComponent<Text>();
            label.font = _modalMonsterRewardsValueFont != null ? _modalMonsterRewardsValueFont : GetBuiltinFont();
            label.fontStyle = FontStyle.Bold;
            label.fontSize = 28;
            label.color = textColor;
            label.alignment = TextAnchor.MiddleLeft;
            // Без Wrap: длинные have/need остаются в одной строке на всю ширину модалки.
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = value ?? string.Empty;
            var labelLe = labelGo.GetComponent<LayoutElement>();
            labelLe.minHeight = 34f;
            labelLe.preferredHeight = 36f;
            labelLe.flexibleWidth = 1f;
            labelLe.minWidth = 120f;
        }

        private static void CreateBarrierRequirementBullet(RectTransform rowRt)
        {
            if (rowRt == null)
                return;

            var go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.transform.SetParent(rowRt, false);
            go.transform.SetAsFirstSibling();

            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (_barrierBulletFont == null)
                _barrierBulletFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            if (_barrierBulletFont != null)
                tmp.font = _barrierBulletFont;

            if (_barrierBulletDropShadowMaterial == null)
            {
                _barrierBulletDropShadowMaterial =
                    Resources.Load<Material>("Fonts & Materials/LiberationSans SDF - Drop Shadow");
            }

            if (_barrierBulletDropShadowMaterial != null)
                tmp.fontSharedMaterial = _barrierBulletDropShadowMaterial;

            tmp.text = " - ";
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            tmp.richText = false;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 18f;
            tmp.fontSizeMax = 72f;

            var le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 36f;
            le.minWidth = 28f;
            le.preferredHeight = 40f;
            le.minHeight = 34f;
            le.flexibleWidth = 0f;
            le.flexibleHeight = 0f;
        }

        private static string FormatAmountPair(long have, long need)
        {
            return FormatAmount(have) + " / " + FormatAmount(need);
        }

        private static string FormatAmount(long value)
        {
            return value.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"));
        }

        private static Color GetEnoughColor(bool isEnough)
        {
            return isEnough ? new Color(0.55f, 0.95f, 0.58f, 1f) : new Color(1f, 0.45f, 0.45f, 1f);
        }

        private int GetOwnedKeyAmount(string keyId)
        {
            var fromProg = 0;
            if (_progression != null && _progression.key_items != null)
            {
                if (string.Equals(keyId, "miner_key", StringComparison.OrdinalIgnoreCase))
                    fromProg = Mathf.Max(0, _progression.key_items.miner_key);
                else if (string.Equals(keyId, "dark_key", StringComparison.OrdinalIgnoreCase))
                    fromProg = Mathf.Max(0, _progression.key_items.dark_key);
            }

            var fromRes = 0;
            if (_lastResources != null)
            {
                if (string.Equals(keyId, "miner_key", StringComparison.OrdinalIgnoreCase))
                    fromRes = (int)Math.Max(0L, _lastResources.miner_key);
                else if (string.Equals(keyId, "dark_key", StringComparison.OrdinalIgnoreCase))
                    fromRes = (int)Math.Max(0L, _lastResources.dark_key);
            }

            return Mathf.Max(fromProg, fromRes);
        }

        private static Sprite LoadSpriteAsset(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;

#if UNITY_EDITOR
            var byAssetPath = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
            if (byAssetPath != null)
                return byAssetPath;
#endif

            var resourcesPath = assetPath.Replace("Assets/Resources/", string.Empty);
            if (resourcesPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                resourcesPath = resourcesPath.Substring(0, resourcesPath.Length - 4);
            return Resources.Load<Sprite>(resourcesPath);
        }

        private void ApplyAffixVisual(string affix)
        {
            var normalized = AffixCatalog.Normalize(affix);
            var hasData = TryGetAffixData(normalized, out var title, out var description, out var iconSprite);
            if (_modalAffixTitleText != null)
                _modalAffixTitleText.text = hasData && !string.IsNullOrWhiteSpace(title) ? $"Аффикс: {title}" : "Аффикс: —";
            if (_modalAffixDescriptionText != null)
                _modalAffixDescriptionText.text = hasData ? description : string.Empty;

            if (_modalAffixIcon != null)
            {
                var has = hasData && !string.IsNullOrWhiteSpace(title);
                _modalAffixIcon.sprite = iconSprite;
                _modalAffixIcon.type = iconSprite != null ? Image.Type.Simple : Image.Type.Sliced;
                _modalAffixIcon.preserveAspect = iconSprite != null;
                _modalAffixIcon.color = iconSprite != null
                    ? Color.white
                    : (has ? ColorFromString(normalized) : new Color(0.22f, 0.22f, 0.28f, 0.96f));
            }

            if (_modalAffixIconText != null)
            {
                _modalAffixIconText.gameObject.SetActive(iconSprite == null);
                _modalAffixIconText.text = hasData && !string.IsNullOrWhiteSpace(title) ? title.Substring(0, 1).ToUpperInvariant() : "?";
            }
        }

        private bool TryGetAffixData(string affix, out string title, out string description, out Sprite icon)
        {
            if (affixCatalog != null && affixCatalog.TryGet(affix, out title, out description, out icon))
                return true;
            if (AffixCatalog.TryGetBuiltin(affix, out title, out description))
            {
                icon = null;
                return true;
            }
            title = string.Empty;
            description = string.Empty;
            icon = null;
            return false;
        }

        private static Color ColorFromString(string value)
        {
            var s = AffixCatalog.Normalize(value);
            if (s.Length == 0) return new Color(0.22f, 0.22f, 0.28f, 0.96f);
            var hash = s.GetHashCode();
            var r = 0.35f + ((hash & 0xFF) / 255f) * 0.45f;
            var g = 0.35f + (((hash >> 8) & 0xFF) / 255f) * 0.45f;
            var b = 0.35f + (((hash >> 16) & 0xFF) / 255f) * 0.45f;
            return new Color(r, g, b, 0.96f);
        }

        private static Text FindTextByName(Transform root, string name)
        {
            if (root == null) return null;
            var all = root.GetComponentsInChildren<Text>(true);
            foreach (var t in all)
                if (t != null && t.gameObject.name == name)
                    return t;
            return null;
        }

        private static Image FindImageByName(Transform root, string name)
        {
            if (root == null) return null;
            var all = root.GetComponentsInChildren<Image>(true);
            foreach (var i in all)
                if (i != null && i.gameObject.name == name)
                    return i;
            return null;
        }

        private static Image EnsureIconImage(Transform buttonRoot)
        {
            var go = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(buttonRoot, false);
            ApplyMonsterIconLayout(rt);
            var img = go.GetComponent<Image>();
            img.preserveAspect = true;
            img.raycastTarget = false;
            img.color = new Color(1f, 1f, 1f, 0f);
            return img;
        }

        private static void ApplyMonsterIconLayout(RectTransform rt)
        {
            if (rt == null)
                return;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private void CacheModalFooterDefaultsIfNeeded()
        {
            if (_modalFooterLayoutCached || _modalDismissButton == null)
                return;

            _modalFooterHorizontalLayout = _modalDismissButton.transform.parent != null
                ? _modalDismissButton.transform.parent.GetComponent<HorizontalLayoutGroup>()
                : null;
            _modalDismissLayoutElement = _modalDismissButton.GetComponent<LayoutElement>();
            var prefixFromRow = _modalDismissButton.transform.Find(MineFooterRowName + "/Prefix");
            _modalDismissLabel = prefixFromRow != null
                ? prefixFromRow.GetComponent<Text>()
                : _modalDismissButton.GetComponentInChildren<Text>(true);

            if (_modalFooterHorizontalLayout != null)
            {
                _modalFooterDefaultChildAlignment = _modalFooterHorizontalLayout.childAlignment;
                _modalFooterDefaultChildForceExpandWidth = _modalFooterHorizontalLayout.childForceExpandWidth;
            }

            if (_modalDismissLayoutElement != null)
            {
                _modalDismissDefaultPreferredWidth = _modalDismissLayoutElement.preferredWidth;
                _modalDismissDefaultPreferredHeight = _modalDismissLayoutElement.preferredHeight;
                _modalDismissDefaultFlexibleWidth = _modalDismissLayoutElement.flexibleWidth;
                _modalDismissDefaultFlexibleHeight = _modalDismissLayoutElement.flexibleHeight;
            }

            if (_modalDismissLabel != null)
                _modalDismissDefaultLabelColor = _modalDismissLabel.color;

            _modalFooterLayoutCached = true;
        }

        private void ApplyModalFooterBarrierLayout(bool barrierMode)
        {
            CacheModalFooterDefaultsIfNeeded();
            if (!_modalFooterLayoutCached)
                return;

            if (barrierMode)
            {
                if (_modalFightButton != null)
                    _modalFightButton.gameObject.SetActive(false);

                if (_modalFooterHorizontalLayout != null)
                {
                    _modalFooterHorizontalLayout.childAlignment = TextAnchor.MiddleCenter;
                    _modalFooterHorizontalLayout.childForceExpandWidth = false;
                }

                if (_modalDismissLayoutElement != null)
                {
                    _modalDismissLayoutElement.minWidth = 0f;
                    _modalDismissLayoutElement.preferredWidth = BarrierDismissButtonMaxWidth;
                    _modalDismissLayoutElement.flexibleWidth = 0f;
                    _modalDismissLayoutElement.preferredHeight = BarrierDismissButtonMaxWidth / ModalFooterButtonAspect;
                }

                if (_modalDismissLabel != null)
                    _modalDismissLabel.color = BarrierDismissLabelColor;
            }
            else
            {
                if (_modalFightButton != null)
                    _modalFightButton.gameObject.SetActive(true);

                if (_modalFooterHorizontalLayout != null)
                {
                    _modalFooterHorizontalLayout.childAlignment = _modalFooterDefaultChildAlignment;
                    _modalFooterHorizontalLayout.childForceExpandWidth = _modalFooterDefaultChildForceExpandWidth;
                }

                if (_modalDismissLayoutElement != null)
                {
                    _modalDismissLayoutElement.minWidth = -1f;
                    _modalDismissLayoutElement.preferredWidth = _modalDismissDefaultPreferredWidth;
                    _modalDismissLayoutElement.preferredHeight = _modalDismissDefaultPreferredHeight;
                    _modalDismissLayoutElement.flexibleWidth = _modalDismissDefaultFlexibleWidth;
                    _modalDismissLayoutElement.flexibleHeight = _modalDismissDefaultFlexibleHeight;
                }

                if (_modalDismissLabel != null)
                    _modalDismissLabel.color = _modalDismissDefaultLabelColor;
            }
        }

        private static ResourceCostEntry[] DefaultCostAttack()
        {
            return new[]
            {
                new ResourceCostEntry { resource = "energy", amount = 15 }
            };
        }

        private static ResourceCostEntry[] DefaultCostBanish()
        {
            return new[]
            {
                new ResourceCostEntry { resource = "energy", amount = 5 }
            };
        }

        private static ResourceCostEntry[] CoalesceCost(ResourceCostEntry[] c, ResourceCostEntry[] fallback)
        {
            return c != null && c.Length > 0 ? c : fallback;
        }

        private void ApplyFightButtonCosts(PveBotInfo bot)
        {
            EnsureFooterRowWithCostStrip(_modalFightButton, "В бой");
            SetFooterPrefix(_modalFightButton, IsMine3DScene ? "В бой" : "АТАКОВАТЬ");
            PopulateCostStrip(_modalFightButton, CoalesceCost(bot != null ? bot.cost_attack : null, DefaultCostAttack()));
        }

        private void ApplyDismissButtonCosts(bool canSummon, PveBotInfo bot)
        {
            EnsureFooterRowWithCostStrip(_modalDismissButton, "Прогнать");
            if (canSummon)
            {
                _modalSummonTerms = CurrentSummonTerms();
                SetFooterPrefix(_modalDismissButton, "Призвать");
                PopulateCostStrip(_modalDismissButton, new[]
                {
                    new ResourceCostEntry { resource = "energy", amount = _modalSummonTerms.energy },
                    new ResourceCostEntry { resource = "gold", amount = _modalSummonTerms.gold }
                });
            }
            else
            {
                SetFooterPrefix(_modalDismissButton, "Прогнать");
                PopulateCostStrip(_modalDismissButton, CoalesceCost(bot != null ? bot.cost_banish : null, DefaultCostBanish()));
            }
        }

        private MineSummonTerms CurrentSummonTerms() => new()
        {
            schema = 1,
            energy = _summonTerms?.schema == 1 ? Math.Max(0, _summonTerms.energy) : SummonEnergyCost,
            gold = _summonTerms?.schema == 1 ? Math.Max(0, _summonTerms.gold) : SummonGoldCost,
        };

        private void EnsureFooterRowWithCostStrip(Button btn, string defaultPrefix)
        {
            if (btn == null) return;
            if (btn.transform.Find(MineFooterRowName) != null)
            {
                ApplyExpeditionFightFooterLayout(btn);
                return;
            }

            Text oldLabel = null;
            for (var i = 0; i < btn.transform.childCount; i++)
            {
                var ch = btn.transform.GetChild(i);
                if (ch.name == "Label")
                {
                    oldLabel = ch.GetComponent<Text>();
                    break;
                }
            }

            var prefixText = defaultPrefix;
            if (oldLabel != null)
            {
                if (!string.IsNullOrEmpty(oldLabel.text))
                    prefixText = oldLabel.text;
                Destroy(oldLabel.gameObject);
            }

            var row = new GameObject(MineFooterRowName, typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(btn.transform, false);
            var rowRt = row.GetComponent<RectTransform>();
            rowRt.anchorMin = Vector2.zero;
            rowRt.anchorMax = Vector2.one;
            rowRt.offsetMin = Vector2.zero;
            rowRt.offsetMax = Vector2.zero;
            row.transform.SetAsFirstSibling();
            var hl = row.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 8f;
            hl.padding = new RectOffset(6, 6, 4, 4);
            hl.childAlignment = TextAnchor.MiddleCenter;
            hl.childControlHeight = true;
            hl.childControlWidth = false;
            hl.childForceExpandHeight = true;
            hl.childForceExpandWidth = false;

            var prefixGo = new GameObject("Prefix", typeof(RectTransform), typeof(Text));
            prefixGo.transform.SetParent(row.transform, false);
            var prefix = prefixGo.GetComponent<Text>();
            prefix.font = GetBuiltinFont();
            prefix.fontSize = 20;
            prefix.color = !IsMine3DScene && btn == _modalFightButton
                ? new Color32(15, 35, 42, 255) : Color.white;
            prefix.alignment = TextAnchor.MiddleCenter;
            prefix.raycastTarget = false;
            prefix.text = prefixText;
            var prefixLe = prefixGo.AddComponent<LayoutElement>();
            prefixLe.preferredWidth = -1f;
            prefixLe.flexibleWidth = 0f;

            var strip = new GameObject("CostStrip", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            strip.transform.SetParent(row.transform, false);
            var stripHl = strip.GetComponent<HorizontalLayoutGroup>();
            stripHl.spacing = 6f;
            stripHl.padding = new RectOffset(0, 0, 0, 0);
            stripHl.childAlignment = TextAnchor.MiddleCenter;
            stripHl.childControlHeight = true;
            stripHl.childControlWidth = true;
            stripHl.childForceExpandHeight = false;
            stripHl.childForceExpandWidth = false;
            var stripLe = strip.AddComponent<LayoutElement>();
            stripLe.flexibleWidth = 0f;
            stripLe.minWidth = 0f;
            var stripFitter = strip.AddComponent<ContentSizeFitter>();
            stripFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            stripFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ApplyExpeditionFightFooterLayout(btn);
        }

        private void ApplyExpeditionFightFooterLayout(Button btn)
        {
            if (IsMine3DScene || btn == null || btn != _modalFightButton) return;
            var row = btn.transform.Find(MineFooterRowName);
            if (row == null) return;
            var oldLayout = row.GetComponent<HorizontalLayoutGroup>();
            if (oldLayout != null) oldLayout.enabled = false;
            var prefix = row.Find("Prefix")?.GetComponent<Text>();
            if (prefix != null)
            {
                var oldFitter = prefix.GetComponent<ContentSizeFitter>();
                if (oldFitter != null) oldFitter.enabled = false;
                ExpeditionUi.SetRect(prefix.rectTransform, .05f, .1f, .68f, .9f);
                prefix.font = ExpeditionTheme.LegacyFont;
                prefix.fontSize = 29;
                prefix.horizontalOverflow = HorizontalWrapMode.Overflow;
                prefix.verticalOverflow = VerticalWrapMode.Truncate;
                prefix.resizeTextForBestFit = true;
                prefix.resizeTextMinSize = 22;
                prefix.resizeTextMaxSize = 29;
            }
            var strip = row.Find("CostStrip") as RectTransform;
            if (strip != null)
            {
                var oldFitter = strip.GetComponent<ContentSizeFitter>();
                if (oldFitter != null) oldFitter.enabled = false;
                ExpeditionUi.SetRect(strip, .70f, .13f, .96f, .87f);
            }
            btn.GetComponent<ExpeditionButtonFeedback>()?.Configure(true);
        }

        private static void SetFooterPrefix(Button btn, string prefix)
        {
            if (btn == null || string.IsNullOrEmpty(prefix)) return;
            var t = btn.transform.Find(MineFooterRowName + "/Prefix")?.GetComponent<Text>();
            if (t != null) t.text = prefix;
        }

        private void PopulateCostStrip(Button btn, ResourceCostEntry[] costs)
        {
            if (btn == null) return;
            var strip = btn.transform.Find(MineFooterRowName + "/CostStrip");
            if (strip == null) return;
            EnsureCostStripHugsContent(strip);

            for (var i = strip.childCount - 1; i >= 0; i--)
                Destroy(strip.GetChild(i).gameObject);

            if (costs == null || costs.Length == 0)
                return;

            foreach (var e in costs)
            {
                if (e == null || e.amount <= 0) continue;

                var cell = new GameObject("CostCell", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
                cell.transform.SetParent(strip, false);
                var cellHl = cell.GetComponent<HorizontalLayoutGroup>();
                cellHl.spacing = 3f;
                cellHl.padding = new RectOffset(0, 0, 0, 0);
                cellHl.childAlignment = TextAnchor.MiddleCenter;
                cellHl.childControlHeight = true;
                cellHl.childControlWidth = true;
                cellHl.childForceExpandHeight = false;
                cellHl.childForceExpandWidth = false;
                var cellFitter = cell.GetComponent<ContentSizeFitter>();
                cellFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
                cellFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                var cellLe = cell.AddComponent<LayoutElement>();
                cellLe.flexibleWidth = 0f;
                cellLe.flexibleHeight = 0f;

                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                iconGo.transform.SetParent(cell.transform, false);
                var img = iconGo.GetComponent<Image>();
                img.sprite = ResolveResourceIcon(e.resource);
                img.preserveAspect = true;
                img.color = img.sprite != null ? Color.white : new Color(1f, 1f, 1f, 0.35f);
                var iconLe = iconGo.AddComponent<LayoutElement>();
                iconLe.preferredWidth = 26f;
                iconLe.preferredHeight = 26f;
                iconLe.minWidth = 26f;
                iconLe.minHeight = 26f;
                iconLe.flexibleWidth = 0f;
                iconLe.flexibleHeight = 0f;

                var amtGo = new GameObject("Amt", typeof(RectTransform), typeof(Text));
                amtGo.transform.SetParent(cell.transform, false);
                var amt = amtGo.GetComponent<Text>();
                amt.font = GetBuiltinFont();
                amt.fontSize = 19;
                amt.color = !IsMine3DScene && btn == _modalFightButton
                    ? new Color32(15, 35, 42, 255) : Color.white;
                amt.alignment = TextAnchor.MiddleLeft;
                amt.horizontalOverflow = HorizontalWrapMode.Overflow;
                amt.verticalOverflow = VerticalWrapMode.Truncate;
                amt.text = FormatCompact(e.amount);
                amt.raycastTarget = false;
                var amtFitter = amtGo.AddComponent<ContentSizeFitter>();
                amtFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
                amtFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                var amtLe = amtGo.AddComponent<LayoutElement>();
                amtLe.flexibleWidth = 0f;
                amtLe.flexibleHeight = 0f;
                amtLe.minWidth = 0f;
            }
            ApplyExpeditionFightFooterLayout(btn);
        }

        /// <summary>
        /// Старые модалки создавали CostStrip с flexibleWidth=1 — полоса растягивалась и разносила иконку и число.
        /// Как в Match3GameOverPanel RewardRow: контент по ширине, без растягивания дочерних ячеек.
        /// </summary>
        private static void EnsureCostStripHugsContent(Transform strip)
        {
            if (strip == null) return;
            var hl = strip.GetComponent<HorizontalLayoutGroup>();
            if (hl != null)
            {
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = false;
                hl.childForceExpandHeight = false;
            }
            var le = strip.GetComponent<LayoutElement>();
            if (le != null)
                le.flexibleWidth = 0f;
            var fit = strip.GetComponent<ContentSizeFitter>();
            if (fit == null)
                fit = strip.gameObject.AddComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }

        private Sprite ResolveResourceIcon(string resourceId)
        {
            var r = (resourceId ?? "").Trim().ToLowerInvariant();
            switch (r)
            {
                case "energy":
                    return _energySprite;
                case "gold":
                    return _goldSprite;
                case "ore":
                    return _oreSprite;
                case "matter":
                    return _matterSprite;
                case "ingots":
                    return _ingotsSprite;
                case "miner_key":
                case "dark_key":
                    return _lockSprite;
                default:
                    return null;
            }
        }

        private static string DescribeFirstMissingCost(ResourceCostEntry[] cost, PlayerResourcesRpcResponse r)
        {
            if (r == null || cost == null) return null;
            foreach (var e in cost)
            {
                if (e == null || e.amount <= 0) continue;
                var id = (e.resource ?? "").Trim().ToLowerInvariant();
                switch (id)
                {
                    case "energy":
                        if (r.energy < e.amount)
                            return $"Не хватает энергии: нужно {e.amount}, доступно {r.energy}.";
                        break;
                    case "gold":
                        if (r.gold < e.amount)
                            return $"Не хватает золота: нужно {e.amount}, доступно {r.gold}.";
                        break;
                    case "ore":
                        if (r.ore < e.amount)
                            return $"Не хватает руды: нужно {e.amount}, доступно {r.ore}.";
                        break;
                    case "matter":
                        if (r.matter < e.amount)
                            return $"Не хватает материи: нужно {e.amount}, доступно {r.matter}.";
                        break;
                    case "ingots":
                        if (r.ingots < e.amount)
                            return $"Не хватает слитков: нужно {e.amount}, доступно {r.ingots}.";
                        break;
                    case "miner_key":
                        if (r.miner_key < e.amount)
                            return $"Не хватает ключа miner_key: нужно {e.amount}, доступно {r.miner_key}.";
                        break;
                    case "dark_key":
                        if (r.dark_key < e.amount)
                            return $"Не хватает ключа dark_key: нужно {e.amount}, доступно {r.dark_key}.";
                        break;
                }
            }

            return null;
        }

        private static void SetButtonLabel(Button btn, string value)
        {
            if (btn == null) return;
            var rowPrefix = btn.transform.Find(MineFooterRowName + "/Prefix")?.GetComponent<Text>();
            if (rowPrefix != null)
            {
                rowPrefix.text = value;
                return;
            }

            var t = btn.GetComponentInChildren<Text>(true);
            if (t != null) t.text = value;
        }

        private static void SetButtonVisible(Button btn, bool isVisible)
        {
            if (btn == null)
                return;
            if (btn.gameObject.activeSelf == isVisible)
                return;
            btn.gameObject.SetActive(isVisible);
        }

        private static string FormatSeconds(int seconds)
        {
            var s = Mathf.Max(0, seconds);
            var h = s / 3600;
            var m = (s % 3600) / 60;
            var sec = s % 60;
            if (h > 0) return $"{h:D2}:{m:D2}:{sec:D2}";
            return $"{m:D2}:{sec:D2}";
        }

        private static Text CreateText(Transform parent, string name, string value, int size, TextAnchor anchor, Vector2 aMin, Vector2 aMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            var t = go.GetComponent<Text>();
            t.font = GetBuiltinFont();
            t.fontSize = size;
            t.color = Color.white;
            t.alignment = anchor;
            t.text = value;
            return t;
        }

        private static Font GetBuiltinFont()
        {
            try
            {
                var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (f != null) return f;
            }
            catch { }
            try
            {
                return Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            catch
            {
                return null;
            }
        }

        [Serializable]
        private sealed class MineCatalogResponse
        {
            public bool ok;
            public int reward_rules_schema;
            public float reward_mul, boss_ingot_multiplier;
            public MineSummonTerms summon_terms;
            public int barrier_cost_multiplier;
            public BarrierRequirement[] barrier_terms;
            public PveBotInfo[] bots;
            public MineFloorInfo[] mine_floors;
            public ProgressionInfo progression;
            public string mine_difficulty;
            public MineUnlockedInfo mine_unlocked;
            public string err;
        }

        [Serializable]
        private sealed class ProgressionInfo
        {
            public int level;
            public int gold;
            public int ore;
            public int ingots;
            public int matter;
            public int energy;
            public int energy_max;
            public int energy_regen_cap;
            public int energy_regen_seconds;
            public KeyItemsInfo key_items;
            public MineInfo mine;
        }

        [Serializable]
        private sealed class KeyItemsInfo
        {
            public int miner_key;
            public int dark_key;
        }

        [Serializable]
        private sealed class SummonRequest
        {
            public int floor;
            public string difficulty;
            public long session_epoch;
            public MineSummonTerms expected_summon_terms;
        }

        [Serializable]
        private sealed class MineSummonTerms
        {
            public int schema, energy, gold;
        }

        [Serializable]
        private sealed class AffixRerollRequest
        {
            public int floor;
            public string difficulty;
            public long session_epoch;
        }

        [Serializable]
        private sealed class AffixRerollResponse
        {
            public bool ok;
            public string err;
            public string affix;
            public int required;
            public int gold;
            public int energy;
            public int energy_max;
            public long ore;
            public long matter;
            public long ingots;
            public string key_id;
            public long have;
        }

        [Serializable]
        private sealed class SummonResponse
        {
            public bool ok;
            public string err;
            public int required;
            public int energy;
            public int gold;
            public MineSummonTerms summon_terms;
        }

        [Serializable]
        private sealed class BarrierUnlockRequest
        {
            public int floor;
            public string difficulty;
            public long session_epoch;
            public BarrierRequirement expected_barrier_terms;
        }

        [Serializable]
        private sealed class BarrierUnlockResponse
        {
            public bool ok;
            public string err;
            public int required;
            public int required_level;
            public int required_prev_floor;
            public int ore;
            public int gold;
            public int matter;
            public int have;
            public string key_id;
            public int barrier_cost_multiplier;
            public BarrierRequirement barrier_term;
        }

        [Serializable]
        private sealed class MineInfo
        {
            public string current_difficulty;
            public MineUnlockedInfo unlocked;
        }

        [Serializable]
        private sealed class MineUnlockedInfo
        {
            public int easy;
            public int medium;
            public int hard;
        }

        [Serializable]
        private sealed class SetDifficultyRequest
        {
            public string difficulty;
            public long session_epoch;
        }

        [Serializable]
        private sealed class SetDifficultyResponse
        {
            public bool ok;
            public string err;
            public string difficulty;
            public MineUnlockedInfo unlocked;
            public ProgressionInfo progression;
        }

        [Serializable]
        private sealed class MineFloorInfo
        {
            public int floor;
            public string bot_id;
            public bool unlocked;
            public int respawn_left_seconds;
            public string affix;
            public bool is_boss;
            public int wins;
        }

        [Serializable]
        private sealed class ResourceCostEntry
        {
            public string resource;
            public int amount;
        }

        [Serializable]
        private sealed class PveBotInfo
        {
            public string id;
            public string name;
            public int floor;
            public int hp_bonus;
            public int start_mana;
            public int reward_xp;
            public int reward_gold;
            public int reward_ore;
            public int reward_ingots;
            public string reward_key_id;
            public int reward_key_amount;
            public string reward_blueprint;
            public string[] relic_recipe_ids;
            public string relic_recipe_rarity;
            public float relic_recipe_chance;
            public float recipe_drop_chance, ingot_drop_chance;
            public int reward_matter_min;
            public int reward_matter_max;
            public float reward_tesseract_chance;
            public string craft_boost_id;
            public int craft_boost_amount;
            public int base_damage;
            public int base_armor;
            public float base_crit;
            public int base_heal;
            public string mine_ability_id;
            public string mine_ability_title;
            public string mine_ability_description;
            public int mine_ability_mana_cost;
            public ResourceCostEntry[] cost_attack;
            public ResourceCostEntry[] cost_banish;
        }

        private sealed class FloorRowRefs
        {
            public Transform root;
            public Text stateText;
            public Button monsterButton;
            public Button lockButton;
            public RectTransform cooldownClusterRt;
            public RectTransform cooldownTextHostRt;
            public Button summonWhistleButton;
            public Transform stateTextOriginalParent;
            public int stateTextOriginalSiblingIndex;
            public bool stateTextPlacementSaved;
        }

        [Serializable]
        private sealed class BarrierRequirement
        {
            public int schema, floor;
            public int level;
            public int ore;
            public int gold;
            public int matter;
            public string key_id;
            public int key_amount;
        }

        private sealed class ResourceValueBinding
        {
            public readonly string entryName;
            public Text uiText;

            public ResourceValueBinding(string entryName)
            {
                this.entryName = entryName;
            }

            public bool IsBound => uiText != null;
        }

        private sealed class RewardEntry
        {
            public Sprite icon;
            public string text;
            public Color color;
            public string hintTitle;
            public string hint;
        }
    }
}
