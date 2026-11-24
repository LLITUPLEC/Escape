using System;
using System.Collections;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.Character;
using Project.Nakama;
using Project.UI;
using Project.Utils;
using UnityEngine;

namespace Project.Match3
{
    public sealed partial class DuelMatch3Manager
    {
        private NakamaBootstrap _battleBootstrap;
        private string _battleOwnerScope, _admissionRequestId, _admissionMatchId;
        private bool _waitingFreeAdmission;
        private int _battleAuthenticationGeneration, _matchTransportGeneration;
        private bool _battleOwnerBound;
        private volatile bool _networkSnapshotPending, _snapshotTransportReady;
        private bool _cancelPreparationPending, _cancelPreparationIntent;
        private float _nextMatchRecovery;
        private Task _pendingLaunchTask;
        private Coroutine _matchRevealRoutine;
        private Action<IMatchState> _socketStateHandler;
        private Action<IMatchPresenceEvent> _socketPresenceHandler;
        private Action<IMatchmakerMatched> _socketMatchmakerHandler;
        private Action<IApiNotification> _socketAssignmentFailureHandler;
#if UNITY_EDITOR
        internal static Func<string, CancellationToken, Task<IMatch>> EditorJoinOverride;
        internal static Func<string, long, byte[], Task> EditorStateTransportOverride;
        internal static Action<string> EditorNavigationOverride;
        internal static Func<string, CancellationToken, Task<PublicPlayerAppearance.State>> EditorRecoveredAppearanceOverride;
#endif

        private async Task<IMatch> JoinRecoveredTransportAsync(ISocket socket, string matchId, CancellationToken ct)
        {
#if UNITY_EDITOR
            if (EditorJoinOverride != null) return await EditorJoinOverride(matchId, ct);
#endif
            var request = socket.JoinMatchAsync(matchId);
            if (await Task.WhenAny(request, Task.Delay(5000, ct)) == request) return await request;
            _ = ObserveExpiredJoinAsync(request);
            _battleBootstrap?.InvalidateGameplaySocket(socket);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("Match join confirmation timed out.");
        }

        private static async Task ObserveExpiredJoinAsync(Task request)
        {
            try { await request; } catch { }
        }

        private bool HasPendingArenaJoin => _isArenaTournamentMatch && !_gameEnded && !_pendingGameOver &&
            _match == null && !string.IsNullOrEmpty(_admissionMatchId);

        private async Task JoinPendingArenaMatchAsync(CancellationToken ct)
        {
            if (!HasPendingArenaJoin || _reconnectInFlight || !BattleOwnerIsCurrent) return;
            var matchId = _admissionMatchId;
            _reconnectInFlight = true;
            try
            {
                _searchingPanel?.ShowConnecting("Подключаемся к бою турнира…");
                var recovery = await Match3RecoveryService.RecoverAsync(matchId, null, ct);
                if (this == null || ct.IsCancellationRequested || _isLeavingToMenu || _cancelPreparationIntent || !BattleOwnerIsCurrent) return;
                if (FinishMissingArenaMatch(recovery)) return;
                if (recovery == null || !recovery.ok || recovery.pending_admission)
                    throw new InvalidOperationException(recovery?.err ?? "arena_admission_pending");
                if (recovery.match_id != matchId)
                    throw new InvalidOperationException("arena_match_changed");
                if (TryRestoreArenaMeadOutcome(recovery)) return;
                if (!Match3RecoveryService.CanRestore(recovery, _battleOwnerScope, _battleAuthenticationGeneration))
                {
                    FinishUnavailableMatch(recovery);
                    return;
                }
                await JoinConfirmedMatchAsync(recovery, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (this == null || !BattleOwnerIsCurrent || _cancelPreparationIntent || _isLeavingToMenu) return;
                _searchingPanel?.ShowConnecting("Не удалось подключиться к бою турнира.\nПодключаемся снова…");
                Debug.LogWarning("[Match3] Arena admission: " + e.Message);
            }
            finally
            {
                if (_match == null) _nextMatchRecovery = Time.unscaledTime + 1f;
                _reconnectInFlight = false;
            }
        }
        private void LoadMatchReturnScene()
        {
            var scene = _isArenaTournamentMatch || !_isSoloBotMode ? "ArenaMenu" : Match3LaunchContext.ConsumeSoloReturnScene();
#if UNITY_EDITOR
            if (EditorNavigationOverride != null) { EditorNavigationOverride(scene); return; }
#endif
            ExpeditionSceneTransition.Load(scene);
        }

        private void QueueMatchCallback(string matchId, Action callback)
        {
            var generation = Volatile.Read(ref _matchTransportGeneration);
            MainThreadDispatcher.Enqueue(() => { if (IsCurrentMatchCallback(matchId, generation)) callback(); });
        }

        private bool BattleOwnerIsCurrent => !_battleOwnerBound ||
            ReferenceEquals(_battleBootstrap, NakamaBootstrap.Instance) && _battleBootstrap != null &&
            _battleAuthenticationGeneration == _battleBootstrap.AuthenticationGeneration && _battleBootstrap.GameplaySessionAllowed &&
            LocalAccountCacheScope.IsCurrent(_battleOwnerScope) && _battleBootstrap.Session?.UserId == _myUserId;

        private void BindCurrentBattleOwner()
        {
            var current = Match3AccountOperation.Capture();
            if (!current.IsCurrent || _battleOwnerBound && !BattleOwnerIsCurrent)
                throw new OperationCanceledException("Battle belongs to another authenticated lifetime.");
            _battleBootstrap = current.Bootstrap; _battleOwnerScope = current.OwnerScope;
            _battleAuthenticationGeneration = current.Generation; _battleOwnerBound = true;
        }
        private bool IsCurrentMatchCallback(string matchId, int generation) => this != null && !_isLeavingToMenu &&
            BattleOwnerIsCurrent && generation == Volatile.Read(ref _matchTransportGeneration) && matchId != null && ActiveMatchId == matchId;

        private void SuspendBattlePresentation()
        {
            Interlocked.Increment(ref _matchTransportGeneration);
            _mineTurnBusy = false;
            _mineDispatchPending = false;
            _mineReadyPending = false;
            _mineWakeAt = 0;
            _networkSnapshotPending = true; _snapshotTransportReady = false; _inputBlocked = true;
            if (_snapshotRetryRoutine != null) { StopCoroutine(_snapshotRetryRoutine); _snapshotRetryRoutine = null; }
            if (_remoteSyncRoutine != null) { StopCoroutine(_remoteSyncRoutine); _remoteSyncRoutine = null; }
            _pendingBoardSyncs.Clear(); _silentBoardSyncs.Clear();
            _abilityFx?.CancelTransient(); _pendingAbility = null; _selX = _selY = -1;
            _boardView?.ClearSelections(); _boardView?.ClearAbilityImpact(); _boardView?.SetDimmed(true);
            _abilityPanel?.SetSelectedAbility(null); _abilityPanel?.ShowHint(false);
            RefreshAbilityUi(false, _gameEnded);
        }
        private void StopMatchReveal()
        {
            if (_matchRevealRoutine != null) { StopCoroutine(_matchRevealRoutine); _matchRevealRoutine = null; }
        }
        private void CompleteNetworkCheckpoint()
        {
            if (!_networkSnapshotPending || !_snapshotTransportReady || _cancelPreparationIntent || !BattleOwnerIsCurrent) return;
            _networkSnapshotPending = false;
            if (!_matchRevealPending) _searchingPanel?.Hide();
        }

        private async Task RecoverCurrentMatchAsync()
        {
            if (_reconnectInFlight || _gameEnded || _pendingGameOver || _useLocalBotSimulation || ActiveMatchId == null ||
                _cancelPreparationPending || _isLeavingToMenu || !BattleOwnerIsCurrent) return;
            _reconnectInFlight = true;
            var matchId = ActiveMatchId;
            SuspendBattlePresentation(); StopMatchReveal();
            var generation = _matchTransportGeneration;
            try
            {
                _searchingPanel?.ShowConnecting("Восстановление связи…\nПроверяем состояние боя.");
                _searchingPanel?.SetCancelState(_matchRevealPending ? "Отмена" : "Сдаться", true);
                Match3RecoveryReply recovery = null;
                if (_isGlobalBossPractice) await Match3RecoveryService.RequireConnectionAsync(_cts.Token);
                else
                {
                    recovery = await Match3RecoveryService.RecoverAsync(matchId, null, _cts.Token);
                    if (!IsCurrentMatchCallback(matchId, generation)) return;
                    if (FinishMissingArenaMatch(recovery)) return;
                    if (recovery == null || !recovery.ok) throw new InvalidOperationException(recovery?.err ?? "recovery_unconfirmed");
                    if (recovery.pending_admission) throw new InvalidOperationException("admission_pending");
                    if (recovery.match_id != matchId) throw new InvalidOperationException("recovery_match_changed");
                    if (TryRestoreArenaMeadOutcome(recovery)) return;
                    if (!recovery.active || recovery.terminal)
                    {
                        if (_mineTurnId != null && recovery.terminal && !recovery.match_cancelled)
                        {
                            _snapshotTransportReady = true;
                            _matchRevealPending = false;
                            RequestSnapshot();
                        }
                        else FinishUnavailableMatch(recovery);
                        return;
                    }
                    ApplyRecoveredMetadata(recovery);
                    if (recovery.started && recovery.battle_started)
                        _audioBattleStartedMatchId = matchId;
                }
                if (!IsCurrentMatchCallback(matchId, generation)) return;
                var socket = NakamaBootstrap.Instance.Socket;
                ReplaceMatchSocketHooks(socket);
                await JoinBattleTransportAsync(matchId, _cts.Token);
                if (!IsCurrentMatchCallback(matchId, generation)) return;
                _snapshotTransportReady = true;
                if (recovery != null && !recovery.battle_started &&
                    (recovery.can_cancel || _isArenaTournamentMatch && _matchRevealPending))
                {
                    _revealedMatchId = null;
                    BeginConfirmedMatchPresentation();
                }
                else
                {
                    _matchRevealPending = false;
                    RequestSnapshot();
                    if (_snapshotRetryRoutine != null) StopCoroutine(_snapshotRetryRoutine);
#if UNITY_EDITOR
                    if (!_offlinePresentationQa)
#endif
                        _snapshotRetryRoutine = StartCoroutine(RequestSnapshotUntilSynced());
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (IsCurrentMatchCallback(matchId, generation))
                {
                    _searchingPanel?.ShowConnecting("Связь ещё не восстановлена.\nПовторяем подключение к текущему бою…");
                    Debug.LogWarning("[Match3] Recovery: " + e.Message);
                }
            }
            finally { _nextMatchRecovery = Time.unscaledTime + 3; _reconnectInFlight = false; }
        }

        // An exact-ID lookup returns match_unavailable after the server confirms the
        // match is gone. Probe, storage and signal errors are transient and retry.
        private bool FinishMissingArenaMatch(Match3RecoveryReply recovery)
        {
            if (!_isArenaTournamentMatch || recovery == null || recovery.ok || recovery.err != "match_unavailable") return false;
            FinishUnavailableMatch(recovery);
            return true;
        }

        private void FinishUnavailableMatch(Match3RecoveryReply recovery)
        {
            var matchId = ActiveMatchId ?? _admissionMatchId;
            Match3RecoveryService.RememberTerminal(matchId);
            if (_isArenaTournamentMatch)
            {
                ArenaMatch8Bridge.BlockArenaJoinMatchId(matchId);
                _admissionMatchId = null;
            }
            StopMatchReveal(); _matchRevealPending = false; _gameEnded = true; _match = null; _mineTurnId = null;
            _networkSnapshotPending = true; _inputBlocked = true;
            Match3LaunchContext.ClearRecoveredMatch(); Match3LaunchContext.ClearArenaJoinArm();
            _searchingPanel?.ShowFinished(_isArenaTournamentMatch && recovery?.terminal == true
                ? DescribeArenaTerminal(recovery)
                : _isArenaTournamentMatch ? "Этот бой больше недоступен.\nВернитесь в турнирную сетку."
                : "Бой уже завершён или отменён сервером.\nМожно вернуться в меню.");
            _searchingPanel?.SetCancelState("В меню", true);
        }

        private string DescribeArenaTerminal(Match3RecoveryReply recovery)
        {
            if (recovery.match_cancelled) return "Турнирный бой отменён сервером.";
            if (string.IsNullOrEmpty(recovery.winner_user_id)) return "Турнирный бой завершён. Результат доступен в сетке турнира.";
            var won = recovery.winner_user_id == _myUserId;
            var outcome = won ? "Победа в турнирном бою." : "Поражение в турнирном бою.";
            return recovery.end_reason switch
            {
                "reconnect_timeout" => outcome + (won ? "\nСоперник не успел восстановить связь." : "\nИстекло время переподключения."),
                "join_timeout" => outcome + (won ? "\nСоперник не успел подключиться." : "\nИстекло время подключения к бою."),
                "consecutive_turn_timeouts" => outcome + (won ? "\nСоперник пропустил два хода подряд." : "\nВы пропустили два хода подряд."),
                _ => outcome,
            };
        }

        private void ApplyRecoveredMetadata(Match3RecoveryReply info)
        {
            _admissionRequestId = string.IsNullOrEmpty(info.request_id) ? null : info.request_id;
            _isSoloBotMode = info.IsSoloBattle;
            _launchMode = _isSoloBotMode ? Match3LaunchMode.SoloBot : Match3LaunchMode.Multiplayer;
            _pvpRaceQueue = info.pvp_race; _pvpProQueue = info.pvp_pro && !_pvpRaceQueue;
            _isFriendlyMatch = info.friendly_match;
            _isArenaTournamentMatch = !string.IsNullOrEmpty(info.arena_tournament_id);
            RefreshSearchModeLabel();
            if (_isArenaTournamentMatch)
            {
                var round = !string.IsNullOrEmpty(info.arena_round) ? info.arena_round :
                    Match3LaunchContext.PeekArenaRound(info.match_id);
                if (!string.IsNullOrEmpty(round)) _hud?.SetTournamentStage(round);
            }
            else _hud?.SetTournamentStage(null);
            _isGlobalBoss = info.is_global_boss; _isGlobalBossPractice = false;
            _activePveBotFloor = info.is_global_boss ? 0 : Mathf.Clamp(info.floor, 1, 12);
            _activePveAffix = info.affix ?? string.Empty;
            _activePvpAuraAffix = false;
            _raceAffixRules = info.pvp_race;
            _raceBombTurnBonus = false;
            _preferredSoloDifficulty = string.IsNullOrEmpty(info.difficulty) ? "easy" : info.difficulty;
            if (_isSoloBotMode)
            {
                Match3LaunchContext.SetSoloReturnContext(info.floor, info.is_global_boss ? "MainMenu" : "MineScene");
                _pveProgress ??= new PveProgressInfo(); _pveProgress.mine ??= new MineProgressInfo();
                _pveProgress.mine.current_difficulty = _preferredSoloDifficulty;
            }
            var previousOpponent = _opUserId;
            if (!string.IsNullOrEmpty(info.opponent_user_id)) _opUserId = info.opponent_user_id;
            else if (!string.IsNullOrEmpty(info.bot_user_id)) _opUserId = info.bot_user_id;
            _opponentIsServerBot = info.opponent_is_bot || !string.IsNullOrEmpty(_opUserId) && _opUserId.StartsWith("zz-bot-", StringComparison.Ordinal);
            _opDisplayName = !string.IsNullOrEmpty(info.opponent_name) ? info.opponent_name :
                !string.IsNullOrEmpty(info.bot_name) ? info.bot_name : !string.IsNullOrEmpty(info.name) ? info.name : "Соперник";
            // A discovered match may predate the recovery descriptor's bracket identities.
            // Keep the matching menu snapshot rather than replacing it with a mine bot or placeholder.
            if (_isArenaTournamentMatch && Match3LaunchContext.TryPeekArenaJoin(out var arenaMatch, out var arenaName, out var arenaBot, out var arenaUser)
                && string.Equals(arenaMatch, info.match_id, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(arenaName)) _opDisplayName = arenaName;
                if (string.IsNullOrEmpty(_opUserId) && !string.IsNullOrWhiteSpace(arenaUser)) _opUserId = arenaUser;
                _opponentIsServerBot |= arenaBot;
            }
            if (_isSoloBotMode || _opponentIsServerBot || !string.Equals(previousOpponent, _opUserId, StringComparison.Ordinal))
                _remoteAppearance = null;
            if (_isSoloBotMode && !_isGlobalBoss)
                _opDisplayName = MonsterNames.Resolve(_opDisplayName, presentationMonsterCatalog != null ? presentationMonsterCatalog.GetByFloor(_activePveBotFloor) : null, _activePveBotFloor);
            _myPanel?.SetPlayerName(ResolveMyDisplayName()); _opPanel?.SetPlayerName(_opDisplayName);
            ShowPveSelector(false); EnsureRaceHudApplied(); ApplyExpeditionPortraits();
            if (_isGlobalBoss) InstallGlobalBossHud();
            if (!_isSoloBotMode && !_opponentIsServerBot && !string.IsNullOrEmpty(_opUserId) && _cts != null)
                _ = RefreshRecoveredOpponentAppearanceAsync(_opUserId, _cts.Token);
        }

        private async Task RefreshRecoveredOpponentAppearanceAsync(string userId, CancellationToken ct)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(1500);
                Task<PublicPlayerAppearance.State> request;
#if UNITY_EDITOR
                if (EditorRecoveredAppearanceOverride != null) request = EditorRecoveredAppearanceOverride(userId, timeout.Token);
                else
#endif
                    request = PublicPlayerAppearance.GetAsync(userId, timeout.Token);
                var appearance = await request;
                if (this == null || ct.IsCancellationRequested || !BattleOwnerIsCurrent || _gameEnded || _isLeavingToMenu ||
                    _isSoloBotMode || _opponentIsServerBot || _opUserId != userId) return;
                _remoteAppearance = appearance;
                ApplyExpeditionPortraits();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogWarning("[Match3] Recovered opponent appearance: " + e.Message); }
        }

        private async Task<bool> TryRestoreExistingMatchAsync(CancellationToken ct, bool explicitLaunch = false)
        {
            if (_isGlobalBossPractice) return false;
            Match3RecoveryReply reply;
            if (explicitLaunch && Match3LaunchContext.TryPeekRecoveredMatch(out var armed)) reply = armed;
            else
            {
                string requestedFriendMatchId = null;
                if (explicitLaunch)
                    Match3LaunchContext.TryPeekFriendRaceJoin(out requestedFriendMatchId, out _, out _, out _);
                reply = await Match3RecoveryService.RecoverAsync(requestedFriendMatchId, null, ct);
                if (reply == null || !reply.ok)
                    throw new InvalidOperationException(reply?.err ?? "recovery_unconfirmed");
            }
            if (!BattleOwnerIsCurrent) throw new OperationCanceledException("Authentication changed.", ct);
            if (reply.pending_admission)
            {
                // Race is paid in the arena menu before matchmaking. That unbound
                // receipt is permission to continue this explicit queue launch,
                // rather than an in-flight match creation that must be recovered.
                if (explicitLaunch && _pvpRaceQueue && !_isSoloBotMode && reply.pvp_race && reply.mode == "pvp" &&
                    !reply.active && !reply.terminal && string.IsNullOrEmpty(reply.match_id) && !string.IsNullOrEmpty(reply.request_id))
                {
                    _admissionRequestId = reply.request_id;
                    return false;
                }
                throw new InvalidOperationException("admission_pending");
            }
            if (TryRestoreArenaMeadOutcome(reply)) return true;
            if (!Match3RecoveryService.CanRestore(reply, _battleOwnerScope, _battleAuthenticationGeneration)) return false;
            await JoinConfirmedMatchAsync(reply, ct);
            return true;
        }

        private async Task JoinConfirmedMatchAsync(Match3RecoveryReply reply, CancellationToken ct)
        {
            if (_cancelPreparationIntent)
            {
                _admissionMatchId = reply.match_id;
                _admissionRequestId = string.IsNullOrEmpty(reply.request_id) ? null : reply.request_id;
                return;
            }
            ApplyRecoveredMetadata(reply);
            var socket = NakamaBootstrap.Instance.Socket;
            ReplaceMatchSocketHooks(socket);
            await JoinBattleTransportAsync(reply.match_id, ct);
            _admissionMatchId = reply.match_id; _snapshotTransportReady = true;
            Match3LaunchContext.ClearRecoveredMatch();
            var enteringFromBracket = Match3LaunchContext.TryPeekArenaJoin(out var arenaMatchId, out _, out _, out _) && arenaMatchId == reply.match_id;
            if (enteringFromBracket)
                Match3LaunchContext.ConsumeArenaJoinArm();
            if (Match3LaunchContext.TryPeekFriendRaceJoin(out var friendMatchId, out _, out _, out _) && friendMatchId == reply.match_id)
                Match3LaunchContext.ConsumeFriendRaceJoinArm();
            if (reply.started && reply.battle_started)
                _audioBattleStartedMatchId = reply.match_id;
            if (reply.started && (reply.battle_started || !enteringFromBracket && !reply.can_cancel))
            {
                _matchRevealPending = false; StartGameWaitingServer();
                _searchingPanel?.ShowConnecting("Восстанавливаем текущий бой…");
                _searchingPanel?.SetCancelState("Сдаться", true);
            }
            else { _revealedMatchId = null; BeginConfirmedMatchPresentation(); }
        }

        private void OnSearchCancelClicked()
        {
            if (_gameEnded || _pendingGameOver) { QuitToMenu(); return; }
            if (_matchRevealPending || ActiveMatchId == null || _cancelPreparationIntent) _ = CancelPreparationAsync();
            else { _searchingPanel?.Hide(); ShowQuitConfirmDialog(); }
        }

        private async Task CancelPreparationAsync()
        {
            if (_cancelPreparationPending || _isLeavingToMenu || !BattleOwnerIsCurrent) return;
            _cancelPreparationPending = _cancelPreparationIntent = _isLeavingToMenu = true;
            _capacityLifetime?.Cancel();
            StopMatchReveal(); SuspendBattlePresentation();
            var cancelGeneration = _matchTransportGeneration;
            var confirmed = false;
            try
            {
                _searchingPanel?.Show("Отменяем подготовку боя…\nЖдём подтверждения сервера.");
                _searchingPanel?.SetCancelState("Отмена…", false);
                var pending = _pendingLaunchTask;
                if (pending != null && !pending.IsCompleted)
                {
                    var finished = await Task.WhenAny(pending, Task.Delay(12000, _cts.Token));
                    if (finished != pending) throw new TimeoutException("Admission confirmation pending.");
                    try { await pending; } catch (OperationCanceledException) { } catch (Exception) { }
                }
                if (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent || cancelGeneration != _matchTransportGeneration) return;
                var ticketRemoved = await RemoveMatchmakerTicketAsync();
                if (!_isSoloBotMode && ticketRemoved && !string.IsNullOrEmpty(_capacitySearchId))
                    await BattleCapacity.CancelAsync(NakamaBootstrap.Instance.Session, _pvpRaceQueue ? "race" : _pvpProQueue ? "pro" : "classic",
                        _capacitySearchId, NakamaBootstrap.GetLocalSessionEpoch());
                if (_matchmakerTicketMissing && _mmTcs != null && !_mmTcs.Task.IsCompleted)
                    await Task.WhenAny(_mmTcs.Task, Task.Delay(1500, _cts.Token));
                if (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent || cancelGeneration != _matchTransportGeneration) return;
                if (string.IsNullOrEmpty(_admissionMatchId) && _mmTcs?.Task.Status == TaskStatus.RanToCompletion)
                    _admissionMatchId = _mmTcs.Task.Result.MatchId;
                var matchId = ActiveMatchId ?? _admissionMatchId;
                if (_isGlobalBossPractice)
                {
                    if (!string.IsNullOrEmpty(matchId) && NakamaBootstrap.Instance?.Socket?.IsConnected == true)
                        await NakamaBootstrap.Instance.Socket.SendMatchStateAsync(matchId, M3Op.PlayerLeft, Array.Empty<byte>());
                    confirmed = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(matchId) && string.IsNullOrEmpty(_admissionRequestId))
                    {
                        // Classic and Pro have no paid admission. Removing their ticket ends the search.
                        confirmed = (_waitingFreeAdmission || ticketRemoved) && !_pvpRaceQueue;
                        if (!confirmed)
                        {
                            var current = await Match3RecoveryService.RecoverAsync(null, null, _cts.Token);
                            if (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent || cancelGeneration != _matchTransportGeneration) return;
                            if (current == null || !current.ok) throw new InvalidOperationException(current?.err ?? "cancel_lookup_unconfirmed");
                            confirmed = !current.pending_admission && !current.active && !current.terminal;
                            if (!confirmed)
                            {
                                matchId = _admissionMatchId = current.match_id;
                                _admissionRequestId = string.IsNullOrEmpty(current.request_id) ? null : current.request_id;
                                if (string.IsNullOrEmpty(matchId) && string.IsNullOrEmpty(_admissionRequestId))
                                    throw new InvalidOperationException("admission_reference_pending");
                            }
                        }
                    }
                    for (var attempt = 0; !confirmed && attempt < 3; attempt++)
                    {
                        var ack = await Match3RecoveryService.CancelAsync(matchId, _admissionRequestId, _cts.Token);
                        if (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent || cancelGeneration != _matchTransportGeneration) return;
                        if (ack != null && ack.ok && ack.accepted && ack.terminal && (!ack.refund_pending || ack.refund_recorded))
                        {
                            if (ack.progression != null) PlayerResourcesService.PatchCachedFromProgression(ack.progression);
                            else if (ack.progression_pending) _ = PlayerResourcesService.GetAsync(CancellationToken.None);
                            if (!string.IsNullOrEmpty(ack.match_id)) matchId = ack.match_id;
                            if (!string.IsNullOrEmpty(matchId)) Match3RecoveryService.RememberTerminal(matchId);
                            if (ack.refund_pending && ack.refund_recorded)
                            {
                                _searchingPanel?.Show("Возврат сохранён.\nОстаток будет зачислен после расхода ресурса.");
                                await Task.Delay(2000, _cts.Token);
                                if (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent || cancelGeneration != _matchTransportGeneration) return;
                            }
                            confirmed = true; break;
                        }
                        if (ack?.err == "battle_already_started" || ack?.err == "cancel_not_allowed")
                        {
                            _cancelPreparationIntent = false; _matchRevealPending = false;
                            if (ActiveMatchId == null)
                            {
                                try
                                {
                                    if (!await TryRestoreExistingMatchAsync(_cts.Token) || ActiveMatchId == null)
                                        throw new InvalidOperationException("battle_recovery_pending");
                                }
                                catch
                                {
                                    _cancelPreparationIntent = true;
                                    throw;
                                }
                            }
                            _searchingPanel?.Show("Бой уже начался.\nДля выхода из боя подтвердите сдачу.");
                            await Task.Delay(1000, _cts.Token);
                            return;
                        }
                        if (ack?.err != "result_pending" && ack?.err != "match_unavailable" && !IsTransientMineError(ack?.err) &&
                            !(ack?.ok == true && ack.refund_pending))
                            throw new InvalidOperationException(ack?.err ?? "cancel_unconfirmed");
                        await Task.Delay(250, _cts.Token);
                    }
                }
                if (!confirmed) throw new InvalidOperationException("Refund confirmation pending.");
                _gameEnded = true;
                Match3LaunchContext.ClearRecoveredMatch(); Match3LaunchContext.ClearArenaJoinArm(); Match3LaunchContext.ClearFriendRaceJoinArm();
                if (_match != null && NakamaBootstrap.Instance?.Socket?.IsConnected == true)
                    try { await NakamaBootstrap.Instance.Socket.LeaveMatchAsync(_match.Id); } catch { }
            }
            catch (OperationCanceledException) when (this == null || _cts.IsCancellationRequested || !BattleOwnerIsCurrent) { }
            catch (Exception e)
            {
                if (BattleOwnerIsCurrent) _searchingPanel?.Show("Сервер пока не подтвердил отмену.\nПовторите попытку.");
                Debug.LogWarning("[Match3] Preparation cancel: " + e.Message);
            }
            finally
            {
                _cancelPreparationPending = _isLeavingToMenu = false;
                if (confirmed && BattleOwnerIsCurrent)
                    LoadMatchReturnScene();
                else if (_cancelPreparationIntent) _searchingPanel?.SetCancelState("Повторить отмену", true);
                else { _searchingPanel?.SetCancelState("Сдаться", true); _nextMatchRecovery = 0; }
            }
        }
    }
}
