using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Project.Match3;
using Project.Nakama;
using Project.UI;
using Project.Utils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>Production reconnect/checkpoint/input/cancel methods with offline transport boundaries, no real account or scene navigation.</summary>
    public static class ExpeditionBattleReconnectQa
    {
        private const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private const string Output = ".cache/qa/reconnect-0317/battle";
        [Serializable] private sealed class Report { public bool passed, networkActions, accountWrites, preferenceWrites; public string utc, error; public List<string> checks = new(); }
        private sealed class FixtureMatch : global::Nakama.IMatch
        {
            public string Id { get; }
            public FixtureMatch(string id) => Id = id;
            public bool Authoritative => true; public string Label => "offline-authoritative-fixture";
            public IEnumerable<global::Nakama.IUserPresence> Presences => Array.Empty<global::Nakama.IUserPresence>();
            public int Size => 2; public global::Nakama.IUserPresence Self => null;
            public void UpdatePresences(global::Nakama.IMatchPresenceEvent presenceEvent) { }
        }
        private sealed class Packet { public string match; public long op; public M3ActionRequest action; }
        private sealed class DispatcherSynchronizationContext : SynchronizationContext
        {
            private readonly ConcurrentQueue<Action> _queue;
            public DispatcherSynchronizationContext(ConcurrentQueue<Action> queue) => _queue = queue;
            public override void Post(SendOrPostCallback callback, object state) => _queue.Enqueue(() => callback(state));
        }
        [Serializable] private sealed class MatchmakerEnvelope
        {
            public string cid;
            public MatchmakerRemove matchmaker_remove;
        }
        [Serializable] private sealed class MatchmakerRemove { public string ticket; }
        private sealed class MatchmakerAdapter : global::Nakama.ISocketAdapter
        {
            public bool IsConnected { get; private set; } = true;
            public bool IsConnecting => false;
            public event Action Connected { add { } remove { } }
            public event Action<string> Closed;
            public event Action<Exception> ReceivedError { add { } remove { } }
            public event Action<ArraySegment<byte>> Received;
            public readonly List<string> RemovedTickets = new();
            public string AddCid;
            public bool DelayAdd, FailRemove, TicketMissing;
            public Action BeforeRemoveReply;
            public Task ConnectAsync(Uri uri, int timeout) => Task.CompletedTask;
            public Task CloseAsync() { IsConnected = false; Closed?.Invoke("offline test close"); return Task.CompletedTask; }
            public Task SendAsync(ArraySegment<byte> buffer, bool reliable, CancellationToken ct)
            {
                var json = Encoding.UTF8.GetString(buffer.Array, buffer.Offset, buffer.Count);
                var envelope = JsonUtility.FromJson<MatchmakerEnvelope>(json);
                if (json.Contains("\"matchmaker_add\""))
                {
                    AddCid = envelope.cid;
                    if (!DelayAdd) CompleteAdd();
                }
                else if (json.Contains("\"matchmaker_remove\""))
                {
                    RemovedTickets.Add(envelope.matchmaker_remove.ticket);
                    BeforeRemoveReply?.Invoke();
                    if (FailRemove || TicketMissing)
                        Deliver("{\"cid\":\"" + envelope.cid + "\",\"error\":{\"code\":3,\"message\":\"" +
                            (TicketMissing ? "Matchmaker ticket not found" : "Temporary matchmaker failure") + "\"}}");
                    else Deliver("{\"cid\":\"" + envelope.cid + "\"}");
                }
                else throw new InvalidOperationException("Unexpected offline socket operation: " + json);
                return Task.CompletedTask;
            }
            public void CompleteAdd() => Deliver("{\"cid\":\"" + AddCid + "\",\"matchmaker_ticket\":{\"ticket\":\"qa-queue-ticket\"}}");
            public void Match(string ticket = "qa-queue-ticket") => Deliver("{\"matchmaker_matched\":{\"ticket\":\"" + ticket + "\",\"match_id\":\"qa-matched-during-cancel\",\"users\":[]}}");
            private void Deliver(string json) => Received?.Invoke(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)));
        }
        private sealed class FixtureState : global::Nakama.IMatchState
        {
            public string MatchId { get; set; } public long OpCode { get; set; }
            public byte[] State { get; set; } public global::Nakama.IUserPresence UserPresence => null;
        }
        public static void RunBatch()
        { EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single); Debug.Log(Run()); }
        public static string Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Edit mode required.");
            Directory.CreateDirectory(Output); var report = new Report { utc = DateTime.UtcNow.ToString("O") };
            var originalScene = SceneManager.GetActiveScene(); var originalContext = SynchronizationContext.Current;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive); SceneManager.SetActiveScene(scene);
            var bootField = Field(typeof(NakamaBootstrap), "<Instance>k__BackingField", S); var previousBoot = bootField.GetValue(null);
            var guardField = Field(typeof(ServerConnectionGuard), "_instance", S); var previousGuard = guardField.GetValue(null);
            var hooks = new[] { Field(typeof(Match3RecoveryService), "EditorTransportOverride", S), Field(typeof(Match3RecoveryService), "EditorRequireOverride", S),
                Field(typeof(DuelMatch3Manager), "EditorJoinOverride", S), Field(typeof(DuelMatch3Manager), "EditorStateTransportOverride", S), Field(typeof(DuelMatch3Manager), "EditorNavigationOverride", S) };
            var previousHooks = hooks.Select(h => h.GetValue(null)).ToArray();
            var launch = typeof(Match3LaunchContext).GetFields(S).Where(f => !f.IsInitOnly && !f.IsLiteral).ToDictionary(f => f, f => f.GetValue(null));
            var terminals = (HashSet<string>)Field(typeof(Match3RecoveryService), "TerminalMatches", S).GetValue(null);
            var terminalOrder = (Queue<string>)Field(typeof(Match3RecoveryService), "TerminalOrder", S).GetValue(null);
            var oldTerminals = terminals.ToArray(); var oldOrder = terminalOrder.ToArray();
            var blockedArena = (HashSet<string>)Field(typeof(ArenaMatch8Bridge), "BlockedArenaJoinMatchIds", S).GetValue(null);
            var oldBlockedArena = blockedArena.ToArray();
            var queue = (ConcurrentQueue<Action>)Field(typeof(MainThreadDispatcher), "Queue", S).GetValue(null);
            var cts = new CancellationTokenSource(); NakamaConnectionConfig config = null;
            try
            {
                Check(queue.IsEmpty, "Reconnect fixture begins with an empty dispatcher", report);
                SynchronizationContext.SetSynchronizationContext(null);
                var root = new GameObject("InactiveReconnectFixture"); root.SetActive(false);
                var boot = root.AddComponent<NakamaBootstrap>(); config = ScriptableObject.CreateInstance<NakamaConnectionConfig>(); config.host = "offline.invalid"; boot.Config = config;
                var expiry = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
                var claims = Encoding.UTF8.GetBytes("{\"uid\":\"qa-reconnect-player\",\"usn\":\"offline\",\"exp\":" + expiry + "}");
                var encodedClaims = Convert.ToBase64String(claims).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                var session = global::Nakama.Session.Restore("offline." + encodedClaims + ".offline", null);
                Set(boot, "<Session>k__BackingField", session); bootField.SetValue(null, boot);
                var socketType = typeof(ServerConnectionGuardQa0312).GetNestedType("FakeSocket", BindingFlags.NonPublic);
                object Socket() => Activator.CreateInstance(socketType, true);
                var socket = Socket(); Set(boot, "<Socket>k__BackingField", socket);
                var guard = root.AddComponent<ServerConnectionGuard>(); Set(guard, "_bootstrap", boot); guardField.SetValue(null, guard);
                var lease = Get<ServerConnectionLease>(guard, "_lease"); lease.Confirm(socket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
                Check(ServerConnectionGuard.CanPlay, "Connected fixture socket has a real production heartbeat lease without a network client", report);
                var manager = root.AddComponent<DuelMatch3Manager>(); manager.enabled = false;
                Set(manager, "_cts", cts); Set(manager, "_offlinePresentationQa", true); Set(manager, "_board", new Match3BoardLogic());
                Set(manager, "_myStats", new PlayerStats()); Set(manager, "_opStats", new PlayerStats());
                Set(manager, "_myUserId", session.UserId); Set(manager, "_opUserId", "zz-bot-mine_5");
                Call(manager, "BindCurrentBattleOwner"); Set(manager, "_match", new FixtureMatch("qa-reconnect-match"));
                Set(manager, "_isSoloBotMode", true); Set(manager, "_hasInitialBoardSync", true);
                var board = AttachBoard(manager);
                board.CellAimChanged += (x, y, aiming) => Call(manager, "OnCellAimChanged", x, y, aiming);
                var abilityRoot = new GameObject("AbilityPanel", typeof(RectTransform)); abilityRoot.transform.SetParent(root.transform, false);
                var ability = abilityRoot.AddComponent<Match3AbilityPanel>(); ability.UseExpeditionStyle();
                Button Button(string name) { var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button)); go.transform.SetParent(abilityRoot.transform, false); return go.GetComponent<Button>(); }
                ability.crossButton = Button("Cross"); ability.squareButton = Button("Square"); ability.petardButton = Button("Petard"); ability.shieldButton = Button("Shield"); ability.furyButton = Button("Fury");
                Set(manager, "_abilityPanel", ability);
                CheckCombatRules(manager, report);
                ability.OnCrossClicked += () => Call(manager, "OnCrossClicked");
                ability.OnSquareClicked += () => Call(manager, "OnSquareClicked");
                var packets = new List<Packet>(); var calls = new List<string>(); var joins = new List<string>(); var navigation = new List<string>();
                hooks[3].SetValue(null, new Func<string, long, byte[], Task>((match, op, data) =>
                { packets.Add(new Packet { match = match, op = op, action = op == 13 ? JsonUtility.FromJson<M3ActionRequest>(System.Text.Encoding.UTF8.GetString(data)) : null }); return Task.CompletedTask; }));
                hooks[4].SetValue(null, new Action<string>(navigation.Add));
                hooks[2].SetValue(null, new Func<string, CancellationToken, Task<global::Nakama.IMatch>>((match, ct) =>
                { joins.Add(match); return Task.FromResult<global::Nakama.IMatch>(new FixtureMatch(match)); }));
                CheckPrivateCellSelection(root, queue, packets, report);
                packets.Clear();
                Match3RecoveryReply Descriptor(string id) => new() { ok = true, active = true, started = true, battle_started = true, match_id = id,
                    mode = "pve", bot_id = "mine_5", floor = 5, difficulty = "hard", bot_user_id = "zz-bot-mine_5", opponent_is_bot = true, bot_name = "Монстр" };
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                { calls.Add(rpc); return Task.FromResult(JsonUtility.ToJson(Descriptor(Get<global::Nakama.IMatch>(manager, "_match").Id))); }));
                foreach (var seconds in new[] { 5, 30 })
                {
                    var stale = 0; QueueCallback(manager, "qa-reconnect-match", () => stale++);
                    var connection = new TaskCompletionSource<bool>(); hooks[1].SetValue(null, new Func<CancellationToken, Task>(_ => connection.Task));
                    lease.Revoke(); var before = packets.Count(p => p.op == 13);
                    var recover = (Task)Call(manager, "RecoverCurrentMatchAsync");
                    Call(manager, "OnCellClicked", 0, 0); Call(manager, "OnCellClicked", 1, 0); Call(manager, "OnCrossClicked");
                    Check(Get<bool>(manager, "_networkSnapshotPending") && packets.Count(p => p.op == 13) == before && !ability.crossButton.interactable,
                        "During simulated" + seconds + "s disconnect both actual tile input and abilities remain paused", report);
                    while (queue.TryDequeue(out var pending)) pending(); Check(stale == 0, "Pre-rejoin queued callback cannot cross the new transport generation /" + seconds, report);
                    Call(manager, "OnMatchState", new FixtureState { MatchId = "qa-reconnect-match", OpCode = 10,
                        State = System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(Snapshot(session.UserId, seconds))) });
                    Check(queue.IsEmpty && Get<bool>(manager, "_networkSnapshotPending"), "A pre-join board packet is rejected before enqueue and cannot be promoted by a later Join completion /" + seconds, report);
                    socket = Socket(); Set(boot, "<Socket>k__BackingField", socket); lease.Confirm(socket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
                    connection.SetResult(true); Settle(recover, queue);
                    Check(joins.Last() == "qa-reconnect-match" && Get<bool>(manager, "_networkSnapshotPending") && packets.Any(p => p.op == 16),
                        "Join of the same paid match requests a snapshot and never unlocks input by itself /" + seconds, report);
                    Apply(manager, Snapshot(session.UserId, seconds), report);
                    Check(!Get<bool>(manager, "_networkSnapshotPending") && !Get<bool>(manager, "_inputBlocked") && Get<bool>(manager, "_isMyTurn") && ability.crossButton.interactable,
                        "Actual ApplyRemoteBoardSync checkpoint clears network/input locks and refreshes ability controls /" + seconds, report);
                    Call(manager, "OnCellClicked", 0, 0); Call(manager, "OnCellClicked", 1, 0);
                    Check(packets.Count(p => p.op == 13) == before + 1 && packets.Last(p => p.op == 13).action.actionType == 1,
                        "Actual OnCellClicked sends the next swap after the" + seconds + "s recovery", report);
                    Apply(manager, Snapshot("zz-bot-mine_5", seconds + 1), report);
                    Check(Get<bool>(manager, "_inputBlocked") && !ability.crossButton.interactable, "Opponent response still blocks local controls /" + seconds, report);
                    var ownTurn = Snapshot(session.UserId, seconds + 2);
                    ownTurn.cheatRows = Enumerable.Repeat((int)PieceType.GemRed, Match3BoardLogic.Size * 2).ToArray();
                    Apply(manager, ownTurn, report);
                    Call(manager, "ShowCheatRowsOverlay");
                    var ghostView = Get<Match3CheatRowsOverlayView>(manager, "_cheatRowsOverlayView");
                    Check(ghostView.IsVisible, "Authorized hidden rows are visible while targeting", report);
                    var cross = seconds == 5;
                    var selected = cross ? AbilityType.Cross : AbilityType.Square;
                    var button = cross ? ability.crossButton : ability.squareButton;
                    const int aimX = 2, aimY = 0;
                    var aimCell = board.cellContainer.Find($"Cell_{aimX}_{aimY}");
                    var pointer = new PointerEventData(null);
                    var beforeAbility = Get<Match3BoardLogic>(manager, "_board").ToArray();
                    var mana = Get<PlayerStats>(manager, "_myStats").mana;
                    var preview = Get<Image[,]>(board, "_sel");
                    var ghostPreview = Get<Image[,]>(ghostView, "_sel");
                    bool PreviewCleared() => preview.Cast<Image>().Concat(ghostPreview.Cast<Image>()).All(cell => !cell.gameObject.activeSelf);
                    button.onClick.Invoke();
                    Check(Get<AbilityType?>(manager, "_pendingAbility") == selected && packets.Count(p => p.op == 13) == before + 1,
                        $"{selected} button enters targeting without sending an action", report);
                    aimCell.GetComponent<IPointerEnterHandler>().OnPointerEnter(pointer);
                    CheckPreview(preview, selected, aimX, aimY, report);
                    CheckPreview(ghostPreview, selected, aimX, aimY, report, firstRow: -2);
                    aimCell.GetComponent<IPointerExitHandler>().OnPointerExit(pointer);
                    Check(PreviewCleared(), $"{selected} preview clears when the pointer leaves", report);
                    aimCell.GetComponent<IPointerDownHandler>().OnPointerDown(pointer);
                    button.onClick.Invoke();
                    Check(!Get<AbilityType?>(manager, "_pendingAbility").HasValue && packets.Count(p => p.op == 13) == before + 1
                          && PreviewCleared(), $"{selected} toggle cancels targeting and clears the preview", report);
                    button.onClick.Invoke();
                    aimCell.GetComponent<IPointerDownHandler>().OnPointerDown(pointer);
                    CheckPreview(preview, selected, aimX, aimY, report);
                    CheckPreview(ghostPreview, selected, aimX, aimY, report, firstRow: -2);
                    var click = aimCell.GetComponent<IPointerClickHandler>();
                    click.OnPointerClick(pointer);
                    var action = packets.Last(p => p.op == 13).action;
                    Check(packets.Count(p => p.op == 13) == before + 2 && action.actionType == (cross ? 2 : 3)
                          && action.cx == aimX && action.cy == aimY, $"{selected} target click sends its exact action and coordinates synchronously", report);
                    Check(Get<bool>(manager, "_inputBlocked") && !Get<AbilityType?>(manager, "_pendingAbility").HasValue
                          && PreviewCleared(), $"{selected} dispatch clears targeting and waits for the server", report);
                    click.OnPointerClick(pointer);
                    Check(packets.Count(p => p.op == 13) == before + 2 && beforeAbility.SequenceEqual(Get<Match3BoardLogic>(manager, "_board").ToArray())
                          && Get<PlayerStats>(manager, "_myStats").mana == mana, $"{selected} repeat tap sends nothing and the board and mana wait for the server", report);
                }
                hooks[1].SetValue(null, new Func<CancellationToken, Task>(_ => Task.CompletedTask));
                Set(manager, "_match", new FixtureMatch("qa-cancel-before-ready")); Set(manager, "_gameEnded", false); Set(manager, "_matchRevealPending", true);
                Set(manager, "_admissionRequestId", "qa-pending-admission"); Set(manager, "_admissionMatchId", "qa-cancel-before-ready");
                var admission = new TaskCompletionSource<bool>(); Set(manager, "_pendingLaunchTask", admission.Task);
                var cancelAck = new TaskCompletionSource<string>(); var cancelCalls = 0;
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                { calls.Add(rpc); Check(rpc == Match3RecoveryService.CancelRpc && payload.Contains("qa-pending-admission") && payload.Contains("qa-cancel-before-ready"), "Cancel serializes the exact known admission and match", report); cancelCalls++; return cancelAck.Task; }));
                var reveal = (IEnumerator)Call(manager, "PresentConfirmedMatch"); Check(reveal.MoveNext(), "Production reveal is waiting before its first readiness acknowledgement", report);
                var ready = packets.Count(p => p.op == 17); var cancel = (Task)Call(manager, "CancelPreparationAsync");
                Check(cancelCalls == 0 && navigation.Count == 0 && !Get<bool>(manager, "_gameEnded"), "Cancel waits for an in-flight create acknowledgement before any refund or navigation", report);
                var repeated = (Task)Call(manager, "CancelPreparationAsync"); Check(repeated.IsCompleted && cancelCalls == 0, "A repeated Cancel cannot start a second in-flight cancellation", report);
                admission.SetResult(true); Until(() => cancelCalls == 1, queue);
                Check(cancelCalls == 1 && !cancel.IsCompleted && navigation.Count == 0, "Known admission is cancelled once and scene stays until authoritative acknowledgement", report);
                Pump(reveal); Check(packets.Count(p => p.op == 17) == ready && Get<bool>(manager, "_matchRevealPending"), "Cancelled reveal cannot finish, drain queued boards, or send OP17", report);
                cancelAck.SetResult("{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true}"); Settle(cancel, queue);
                Check(Get<bool>(manager, "_gameEnded") && navigation.Count == 1 && cancelCalls == 1 && !calls.Any(c => c == "duel_match3_forfeit"), "Only a terminal cancel acknowledgement leaves the scene; forfeit is never substituted", report);
                Set(manager, "_match", new FixtureMatch("qa-cancel-first-action-race")); Set(manager, "_gameEnded", false);
                Set(manager, "_cancelPreparationIntent", false); Set(manager, "_matchRevealPending", true); Set(manager, "_pendingLaunchTask", Task.CompletedTask);
                Set(manager, "_admissionRequestId", "qa-start-race");
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                { calls.Add(rpc); return Task.FromResult("{\"ok\":false,\"err\":\"battle_already_started\"}"); }));
                var denied = (Task)Call(manager, "CancelPreparationAsync"); Settle(denied, queue);
                Check(!Get<bool>(manager, "_gameEnded") && !Get<bool>(manager, "_cancelPreparationIntent") && Get<bool>(manager, "_networkSnapshotPending") && navigation.Count == 1,
                    "Server first-action win denies cancellation and returns to snapshot recovery without leaving or pretending a refund", report);
                Check(!calls.Contains("duel_match3_forfeit"), "A denied cancellation never silently turns into surrender", report);
                void Variant(string matchId)
                {
                    Set(manager, "_match", new FixtureMatch(matchId)); Set(manager, "_gameEnded", false);
                    Set(manager, "_cancelPreparationIntent", false); Set(manager, "_matchRevealPending", true);
                    Set(manager, "_admissionRequestId", matchId + "-receipt"); Set(manager, "_pendingLaunchTask", Task.CompletedTask);
                }
                Variant("qa-unrecorded-refund"); var beforeNavigation = navigation.Count;
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                    Task.FromResult("{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true,\"refund_pending\":true,\"refund_recorded\":false}")));
                var unrecorded = (Task)Call(manager, "CancelPreparationAsync"); Settle(unrecorded, queue);
                Check(!Get<bool>(manager, "_gameEnded") && navigation.Count == beforeNavigation && Get<bool>(manager, "_cancelPreparationIntent"),
                    "A pending refund without durable credit acknowledgement never permits scene exit", report);
                Variant("qa-write-failed-refund");
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) => Task.FromResult("{\"ok\":false,\"err\":\"write_failed\"}")));
                var writeFailed = (Task)Call(manager, "CancelPreparationAsync"); Settle(writeFailed, queue);
                Check(!Get<bool>(manager, "_gameEnded") && navigation.Count == beforeNavigation, "A failed canonical cancellation write cannot be presented as a successful refund or leave", report);
                Variant("qa-recorded-cap-refund");
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                    Task.FromResult("{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true,\"refund_pending\":true,\"refund_recorded\":true}")));
                var recorded = (Task)Call(manager, "CancelPreparationAsync");
                Check(!recorded.IsCompleted && navigation.Count == beforeNavigation, "A durable cap-limited refund shows its saved-credit notice before leaving", report);
                Settle(recorded, queue);
                Check(Get<bool>(manager, "_gameEnded") && navigation.Count == beforeNavigation + 1,
                    "Terminal plus canonical durable refund credit allows exit even while the capped remainder awaits room", report);
                Set(manager, "_gameEnded", false); Set(manager, "_cancelPreparationIntent", false);
                Set(manager, "_match", null); Set(manager, "_preferredSoloFloor", 11);
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                { calls.Add(rpc); return Task.FromResult(JsonUtility.ToJson(Descriptor("qa-cold-existing-paid-match"))); }));
                var cold = (Task<bool>)Call(manager, "TryRestoreExistingMatchAsync", CancellationToken.None, false); Settle(cold, queue);
                Check(cold.Result && Get<global::Nakama.IMatch>(manager, "_match").Id == "qa-cold-existing-paid-match" && Get<int>(manager, "_activePveBotFloor") == 5,
                    "Cold/next-create recovery joins the existing paid match and its actual floor instead of paying for selected floor11", report);
                Check(calls.All(c => c == Match3RecoveryService.RecoverRpc || c == Match3RecoveryService.CancelRpc) && Get<bool>(manager, "_networkSnapshotPending"),
                    "Recovery/cancellation emit no create, wager, resource spend or forfeit RPC; cold join still waits for checkpoint", report);
                Match3LaunchContext.ClearRecoveredMatch(); Set(manager, "_match", null);
                Match3RecoveryReply PendingRace(string request = "qa-paid-race") => new()
                    { ok = true, pending_admission = true, mode = "pvp", pvp_race = true, request_id = request };
                Match3RecoveryReply pendingReply = PendingRace();
                hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                { calls.Add(rpc); return Task.FromResult(JsonUtility.ToJson(pendingReply)); }));
                Set(manager, "_isSoloBotMode", false); Set(manager, "_pvpRaceQueue", true); Set(manager, "_admissionRequestId", null);
                var beforeRaceJoins = joins.Count;
                var prepaidRace = (Task<bool>)Call(manager, "TryRestoreExistingMatchAsync", CancellationToken.None, true); Settle(prepaidRace, queue);
                Check(!prepaidRace.Result && Get<string>(manager, "_admissionRequestId") == "qa-paid-race" && joins.Count == beforeRaceJoins,
                    "Explicit Race launch adopts its confirmed paid receipt and continues matchmaking without recovery_unconfirmed, a new debit or a premature Join", report);
                pendingReply = PendingRace("qa-lost-create-request");
                var retryRace = (Task<bool>)Call(manager, "TryRestoreExistingMatchAsync", CancellationToken.None, true); Settle(retryRace, queue);
                Check(!retryRace.Result && Get<string>(manager, "_admissionRequestId") == "qa-lost-create-request",
                    "Retry of an unbound Race admission preserves its existing exact request identity for fallback creation and cancellation", report);
                void PendingBlocked(string reason, Match3RecoveryReply reply, bool explicitLaunch = true, bool raceQueue = true, bool solo = false)
                {
                    pendingReply = reply; Set(manager, "_pvpRaceQueue", raceQueue); Set(manager, "_isSoloBotMode", solo);
                    var blocked = (Task<bool>)Call(manager, "TryRestoreExistingMatchAsync", CancellationToken.None, explicitLaunch);
                    var rejected = false;
                    try { Settle(blocked, queue); }
                    catch (InvalidOperationException e) when (e.Message == "admission_pending") { rejected = true; }
                    Check(rejected && joins.Count == beforeRaceJoins, reason, report);
                }
                PendingBlocked("Background discovery cannot turn a pending Race payment into a fresh launch", PendingRace(), false);
                PendingBlocked("A non-Race launch cannot adopt a pending Race payment", PendingRace(), raceQueue: false);
                PendingBlocked("A solo mine launch cannot adopt a pending Race payment", PendingRace(), solo: true);
                PendingBlocked("An untyped pending mine reservation still blocks creation", new Match3RecoveryReply { ok = true, pending_admission = true, request_id = "mine-request" });
                var pendingMatch = PendingRace(); pendingMatch.match_id = "match-being-created";
                PendingBlocked("A Race match already being created is never treated as an unbound queue receipt", pendingMatch);
                PendingBlocked("A pending receipt without an exact cancellation reference cannot continue the queue", PendingRace(string.Empty));
                var activePending = PendingRace(); activePending.active = true;
                PendingBlocked("Conflicting active/pending descriptors cannot start another queue", activePending);
                var terminalPending = PendingRace(); terminalPending.terminal = true;
                PendingBlocked("A terminal pending descriptor cannot start another queue", terminalPending);
                CheckQueueCancellation(boot, guard, queue, hooks[0], hooks[1], hooks[4], report);
                CheckDeferredResults(manager, queue, navigation, report);
                CheckArenaReconnectPresentation(manager, boot, lease, queue, hooks, report);
                CheckMineTurns(manager, queue, report);
                Check(boot.Client == null && !root.activeInHierarchy, "All checks use disabled controllers and offline transport; no real authentication/account/preferences", report);
                report.passed = true;
            }
            catch (Exception e) { report.error = e.ToString(); }
            finally
            {
                for (var i = 0; i < hooks.Length; i++) hooks[i].SetValue(null, previousHooks[i]);
                foreach (var f in launch) f.Key.SetValue(null, f.Value);
                terminals.Clear(); foreach (var key in oldTerminals) terminals.Add(key); terminalOrder.Clear(); foreach (var key in oldOrder) terminalOrder.Enqueue(key);
                blockedArena.Clear(); blockedArena.UnionWith(oldBlockedArena);
                bootField.SetValue(null, previousBoot); guardField.SetValue(null, previousGuard);
                Drain(queue); SynchronizationContext.SetSynchronizationContext(originalContext); cts.Cancel(); cts.Dispose();
                EditorSceneManager.CloseScene(scene, true); if (originalScene.IsValid() && originalScene.isLoaded) SceneManager.SetActiveScene(originalScene);
                if (config != null) UnityEngine.Object.DestroyImmediate(config);
                File.WriteAllText(Output + "/battle-reconnect-report.json", JsonUtility.ToJson(report, true));
            }
            if (!report.passed) throw new InvalidOperationException(report.error);
            return "PASS battle reconnect: " + report.checks.Count + " offline selection, presentation, checkpoint, input, reveal and cancel checks.";
        }

        private static Match3BoardView AttachBoard(DuelMatch3Manager player)
        {
            var boardRoot = new GameObject("Board", typeof(RectTransform));
            boardRoot.transform.SetParent(player.transform, false);
            var view = boardRoot.AddComponent<Match3BoardView>();
            view.cellContainer = new GameObject("Cells", typeof(RectTransform), typeof(GridLayoutGroup)).transform;
            view.cellContainer.SetParent(boardRoot.transform, false);
            view.Build();
            view.CellClicked += (x, y) => Call(player, "OnCellClicked", x, y);
            Set(player, "_boardView", view);
            return view;
        }

        private static void CheckPrivateCellSelection(GameObject root, ConcurrentQueue<Action> queue, List<Packet> packets, Report report)
        {
            const string firstUser = "qa-selection-first", secondUser = "qa-selection-second";
            var initial = Snapshot(firstUser, 0).board;
            // Swapping (1, 4) with (1, 5) completes a red match in the bottom row.
            initial[5 * Match3BoardLogic.Size + 2] = (int)PieceType.GemRed;
            var fixture = new Match3BoardLogic();
            fixture.FromArray(initial);
            Check(!fixture.TrySwap(0, 0, 1, 0, out _), "The rejected-swap fixture has no match", report);
            Check(fixture.TrySwap(1, 4, 1, 5, out var cascade), "The accepted-swap fixture makes a match", report);
            var phases = new List<int[]> { initial, fixture.ToArray() };
            var steps = new List<M3AnimStep>();
            while (cascade.Count > 0)
            {
                fixture.ClearMatchedCells(cascade);
                var cleared = fixture.ToArray();
                steps.Add(new M3AnimStep { phase = 1, board = cleared });
                cascade = fixture.ApplyGravityAndRefill();
                var dropped = fixture.ToArray();
                steps.Add(new M3AnimStep { phase = 2, board = dropped });
                phases.Add(dropped);
            }

            foreach (var mode in new[] { "Classic", "Pro", "Descent", "Tournament" })
            {
                var match = new FixtureMatch("qa-pvp-selection-" + mode);
                DuelMatch3Manager CreatePlayer(string user, string opponent)
                {
                    var playerRoot = new GameObject(user);
                    playerRoot.transform.SetParent(root.transform, false);
                    var player = playerRoot.AddComponent<DuelMatch3Manager>();
                    player.enabled = false;
                    AttachBoard(player);
                    Set(player, "_board", new Match3BoardLogic());
                    Set(player, "_myStats", new PlayerStats()); Set(player, "_opStats", new PlayerStats());
                    Set(player, "_myUserId", user); Set(player, "_opUserId", opponent);
                    Set(player, "_match", match); Set(player, "_offlinePresentationQa", true);
                    Set(player, "_pvpProQueue", mode == "Pro"); Set(player, "_pvpRaceQueue", mode == "Descent");
                    return player;
                }
                M3BoardSyncMsg Board(string active, int order, int[] board)
                {
                    var packet = Snapshot(active, order);
                    packet.board = board;
                    packet.pvpRace = mode == "Descent";
                    packet.arenaRound = mode == "Tournament" ? "qf" : null;
                    return packet;
                }
                void Receive(DuelMatch3Manager player, long op, string json)
                {
                    Call(player, "OnMatchState", new FixtureState { MatchId = match.Id, OpCode = op, State = Encoding.UTF8.GetBytes(json) });
                    Drain(queue);
                }
                int[] State(DuelMatch3Manager player) => Get<Match3BoardLogic>(player, "_board").ToArray();
                bool Present(DuelMatch3Manager player, M3BoardSyncMsg msg, IReadOnlyList<int[]> expectedPhases)
                {
                    // Let the offline fixture step the same coroutine that plays on the live board.
                    Set(player, "_matchRevealPending", true);
                    Receive(player, 10, JsonUtility.ToJson(msg));
                    var pending = Get<Queue<(M3BoardSyncMsg, M3TestBoostMsg)>>(player, "_pendingBoardSyncs");
                    if (pending.Count != 1) return false;
                    var presentation = (IEnumerator)Call(player, "ApplyRemoteBoardSync", pending.Dequeue().Item1);
                    Set(player, "_matchRevealPending", false);
                    var phase = 0;
                    var matches = true;
                    while (presentation.MoveNext())
                    {
                        if (presentation.Current is not IEnumerator animation) continue;
                        matches &= phase < expectedPhases.Count && State(player).SequenceEqual(expectedPhases[phase]);
                        matches &= animation.MoveNext();
                        phase++;
                    }
                    return matches && phase == expectedPhases.Count && State(player).SequenceEqual(msg.board);
                }

                var first = CreatePlayer(firstUser, secondUser);
                var second = CreatePlayer(secondUser, firstUser);
                var firstView = Get<Match3BoardView>(first, "_boardView");
                var firstRings = Get<RawImage[,]>(firstView, "_ring");
                var secondRings = Get<RawImage[,]>(Get<Match3BoardView>(second, "_boardView"), "_ring");
                bool NoRings(RawImage[,] rings) => rings.Cast<RawImage>().All(ring => !ring.gameObject.activeSelf);
                void Click(int x, int y) => firstView.cellContainer.Find($"Cell_{x}_{y}").GetComponent<IPointerClickHandler>()
                    .OnPointerClick(new PointerEventData(null));
                var quiet = Array.Empty<int[]>();
                var start = Board(firstUser, 0, initial);
                Check(Present(first, start, quiet) && Present(second, start, quiet), $"{mode}: both Unity players receive the starting board", report);
                var before = packets.Count;
                Click(0, 0);
                Receive(first, 15, "{\"x\":0,\"y\":0,\"selected\":false}");
                Receive(second, 15, "{\"x\":0,\"y\":0,\"selected\":true}");
                Check(firstRings[0, 0].gameObject.activeSelf && NoRings(secondRings), $"{mode}: first tap highlights locally and legacy packets leave both boards alone", report);
                Click(2, 0);
                Check(!firstRings[0, 0].gameObject.activeSelf && firstRings[2, 0].gameObject.activeSelf && NoRings(secondRings), $"{mode}: changing the selected cell moves only the local ring", report);
                Click(2, 0);
                Check(NoRings(firstRings) && NoRings(secondRings) && packets.Count == before, $"{mode}: deselection removes the local ring and all three taps send zero packets", report);

                Click(0, 0); Click(1, 0);
                Check(packets.Count == before + 1 && packets.Last().op == 13, $"{mode}: an attempted adjacent swap sends only the action", report);
                Receive(first, 14, "{\"reason\":\"invalid_swap\"}");
                var restore = Board(firstUser, 100, initial);
                Check(packets.Last().op == 16 && Present(first, restore, quiet) && State(second).SequenceEqual(initial) &&
                    Get<Queue<(M3BoardSyncMsg, M3TestBoostMsg)>>(second, "_pendingBoardSyncs").Count == 0,
                    $"{mode}: rejection restores the sender and gives the opponent no board change or animation", report);

                before = packets.Count;
                Click(1, 4); Click(1, 5);
                var action = packets.Last().action;
                Check(packets.Count == before + 1 && packets.Last().op == 13 && action.actionType == 1 &&
                    action.fromX == 1 && action.fromY == 4 && action.toX == 1 && action.toY == 5,
                    $"{mode}: the accepted swap sends exactly its coordinates", report);
                var accepted = Board(secondUser, 200, fixture.ToArray());
                accepted.actionType = 1; accepted.actionActorUserId = firstUser;
                accepted.fromX = action.fromX; accepted.fromY = action.fromY;
                accepted.toX = action.toX; accepted.toY = action.toY; accepted.animSteps = steps;
                Check(Present(first, accepted, phases) && Present(second, accepted, phases) &&
                    !Get<bool>(first, "_isMyTurn") && Get<bool>(second, "_isMyTurn"),
                    $"{mode}: both boards enter their swap, clear and drop animations and settle on the same next turn", report);

                Call(first, "SuspendBattlePresentation");
                Get<Match3BoardLogic>(first, "_board").FromArray(initial);
                Set(first, "_snapshotTransportReady", true); Set(first, "_awaitingPresentationSnapshot", true);
                Check(Present(first, Board(secondUser, 300, accepted.board), quiet) && State(first).SequenceEqual(State(second)) &&
                    !Get<bool>(first, "_networkSnapshotPending") && !Get<bool>(first, "_isMyTurn") && Get<bool>(second, "_isMyTurn"),
                    $"{mode}: the reconnect snapshot restores the current board and turn without replay", report);
            }
        }

        [Serializable] private sealed class MineWire { public string match_id, request_id, data; public long op_code, revision; }
        [Serializable] private sealed class MineEventFixture { public int op_code; public string data; }
        [Serializable] private sealed class MineReplyFixture
        { public bool ok = true; public string match_id; public int revision; public MineEventFixture[] events; }
        private static void CheckMineTurns(DuelMatch3Manager manager, ConcurrentQueue<Action> queue, Report report)
        {
            var rpc = Field(typeof(DuelMatch3Manager), "EditorMineTurnOverride", S);
            var previous = rpc.GetValue(null);
            const string id = "mine-turn:12345678-1234-4123-9123-123456789abc";
            var requests = new List<string>();
            string Reply(int revision, int delay = 0) => "{\"ok\":true,\"match_id\":\"" + id +
                "\",\"revision\":" + revision + ",\"next_poll_ms\":" + delay + ",\"events\":[]}";
            Task Send(long op, string data = "{}") => (Task)Call(manager, "SendStateAsync", op, Encoding.UTF8.GetBytes(data));
            try
            {
                Set(manager, "_gameEnded", false); Set(manager, "_pendingGameOver", false);
                Set(manager, "_isSoloBotMode", true); Set(manager, "_isGlobalBoss", false);
                Set(manager, "_isLeavingToMenu", false); Set(manager, "_cancelPreparationIntent", false);
                Set(manager, "_opponentIsServerBot", true); Set(manager, "_opUserId", "zz-bot-mine_5");
                Settle((Task)Call(manager, "JoinBattleTransportAsync", id, CancellationToken.None), queue);
                Check(Get<global::Nakama.IMatch>(manager, "_match") == null && Get<string>(manager, "_mineTurnId") == id,
                    "A resumable ordinary mine ID needs no real-time room or socket join", report);
                rpc.SetValue(null, new Func<string, CancellationToken, Task<string>>((json, ct) =>
                { requests.Add(json); return Task.FromResult(Reply(3, 30000)); }));
                Settle(Send(16), queue);
                var snapshot = JsonUtility.FromJson<MineWire>(requests.Single());
                Check(snapshot.match_id == id && snapshot.op_code == 0 && Get<long>(manager, "_mineRevision") == 3 &&
                    Get<double>(manager, "_mineWakeAt") > Time.realtimeSinceStartupAsDouble + 20,
                    "Snapshot uses the mine RPC and wakes at the server deadline", report);

                var delayed = new TaskCompletionSource<string>();
                requests.Clear();
                rpc.SetValue(null, new Func<string, CancellationToken, Task<string>>((json, ct) =>
                { requests.Add(json); return requests.Count == 1 ? Task.FromException<string>(new IOException("discarded response")) : delayed.Task; }));
                const string move = "{\"actionType\":1,\"fromX\":2,\"fromY\":0,\"toX\":2,\"toY\":1}";
                var sending = Send(13, move);
                Settle(Send(13, move), queue);
                var action = JsonUtility.FromJson<MineWire>(requests[0]);
                Check(requests.Count == 2 && requests[0] == requests[1] && action.revision == 3 && action.op_code == 13 &&
                    action.data == move && !string.IsNullOrWhiteSpace(action.request_id) && Get<bool>(manager, "_mineTurnBusy"),
                    "Lost move responses retry identical coordinates, revision and request ID; a second tap cannot submit", report);
                delayed.SetResult(Reply(4)); Settle(sending, queue);
                Check(!Get<bool>(manager, "_mineTurnBusy") && Get<long>(manager, "_mineRevision") == 4 &&
                    Get<double>(manager, "_mineWakeAt") == 0, "An acknowledged move with no server deadline stops polling", report);

                var late = new TaskCompletionSource<string>();
                rpc.SetValue(null, new Func<string, CancellationToken, Task<string>>((json, ct) => late.Task));
                var pending = Send(17);
                Call(manager, "SuspendBattlePresentation");
                late.SetResult(Reply(99)); Settle(pending, queue);
                Check(Get<long>(manager, "_mineRevision") == 4 && !Get<bool>(manager, "_mineTurnBusy"),
                    "A delayed ready reply cannot replace a checkpoint after reconnection", report);

                var authoritative = Snapshot(Get<string>(manager, "_myUserId"), 1000);
                authoritative.actionType = 1; // The resume request settled a move due while the phone was away.
                authoritative.canUseTestBoost = true;
                authoritative.cheatRows = Enumerable.Repeat(1, Match3BoardLogic.Size * 2).ToArray();
                authoritative.turnEndsAtUnixMs = 0;
                var checkpoint = JsonUtility.ToJson(new MineReplyFixture { match_id = id, revision = 6, events = new[]
                { new MineEventFixture { op_code = 10, data = JsonUtility.ToJson(Snapshot("zz-bot-mine_5", 500)) },
                  new MineEventFixture { op_code = 10, data = JsonUtility.ToJson(authoritative) } } });
                requests.Clear();
                rpc.SetValue(null, new Func<string, CancellationToken, Task<string>>((json, ct) =>
                {
                    requests.Add(json);
                    var input = JsonUtility.FromJson<MineWire>(json);
                    return Task.FromResult(input.op_code == 0 ? checkpoint :
                        input.op_code == 17 ? Reply(7, 15000) : "{\"ok\":false,\"err\":\"revision_conflict\"}");
                }));
                Set(manager, "_matchRevealPending", true); Set(manager, "_hasInitialBoardSync", false);
                Settle(Send(13, move), queue);
                var boards = Get<Queue<(M3BoardSyncMsg, M3TestBoostMsg)>>(manager, "_pendingBoardSyncs");
                Check(requests.Select(json => JsonUtility.FromJson<MineWire>(json).op_code).SequenceEqual(new long[] { 13, 0 }) &&
                    boards.Count == 1 && boards.Peek().Item1.actionType == 0 && Get<bool>(manager, "_hasCheatRowsAccess") &&
                    Get<bool>(manager, "_canUseTestBoost"),
                    "An obsolete move restores only the latest board after overdue turns, including authorized preview and boost", report);
                Set(manager, "_matchRevealPending", false);
                Pump((IEnumerator)Call(manager, "ApplyRemoteBoardSync", boards.Dequeue().Item1));
                Call(manager, "CheckMineTurnWakeup"); Call(manager, "CheckMineTurnWakeup");
                var ready = JsonUtility.FromJson<MineWire>(requests.Last());
                Check(requests.Count == 3 && ready.op_code == 17 && ready.revision == 6 &&
                    !Get<bool>(manager, "_networkSnapshotPending"),
                    "After presentation the mine acknowledges readiness once against the recovered revision", report);
            }
            finally { rpc.SetValue(null, previous); }
        }

        private sealed class CapacityReply : global::Nakama.IApiRpc
        {
            public string Id { get; set; }
            public string HttpKey => "";
            public string Payload => "{\"ok\":true,\"ready\":true}";
        }
        public class ReadyCapacityClient : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == "RpcAsync" && args[1] is string rpc && rpc is "duel_match_capacity_wait" or "duel_match_capacity_cancel")
                    return Task.FromResult<global::Nakama.IApiRpc>(new CapacityReply { Id = rpc });
                throw new InvalidOperationException("Unexpected capacity fixture call: " + method.Name);
            }
        }
        private static void CheckQueueCancellation(NakamaBootstrap boot, ServerConnectionGuard guard, ConcurrentQueue<Action> queue,
            FieldInfo transport, FieldInfo require, FieldInfo navigation, Report report)
        {
            var previousSocket = boot.Socket;
            var previousClient = boot.Client;
            var previousTransport = transport.GetValue(null);
            var previousRequire = require.GetValue(null);
            var previousNavigation = navigation.GetValue(null);
            var previousContext = SynchronizationContext.Current;
            var raceInfoHook = Field(typeof(DuelMatch3Manager), "EditorRaceInfoOverride", S);
            var clockHook = Field(typeof(DuelMatch3Manager), "EditorMatchmakerClockOverride", S);
            var previousRaceInfo = raceInfoHook.GetValue(null);
            var previousClock = clockHook.GetValue(null);
            var managers = new List<GameObject>();
            var exits = new List<string>();
            var rpcCalls = new List<string>();
            var lifetime = new CancellationTokenSource();
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(queue));
                Set(boot, "<Client>k__BackingField", DispatchProxy.Create<global::Nakama.IClient, ReadyCapacityClient>());
                require.SetValue(null, new Func<CancellationToken, Task>(_ => Task.CompletedTask));
                navigation.SetValue(null, new Action<string>(exits.Add));
                DuelMatch3Manager Prepare(bool pro = false, bool race = false, MatchmakerAdapter adapter = null,
                    Func<CancellationToken, Task<string>> raceInfo = null)
                {
                    raceInfoHook.SetValue(null, raceInfo ?? new Func<CancellationToken, Task<string>>(_ => Task.FromResult("{\"ok\":true}")));
                    adapter ??= new MatchmakerAdapter();
                    var socket = new global::Nakama.Socket(adapter);
                    Set(boot, "<Socket>k__BackingField", socket);
                    Get<ServerConnectionLease>(guard, "_lease").Confirm(socket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
                    var root = new GameObject("InactiveQueueCancellationFixture"); root.SetActive(false); managers.Add(root);
                    var manager = root.AddComponent<DuelMatch3Manager>(); manager.enabled = false;
                    Set(manager, "_cts", lifetime); Set(manager, "_myUserId", boot.Session.UserId);
                    Set(manager, "_capacityLifetime", CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
                    Set(manager, "_capacitySearchId", BattleCapacity.NewAttempt());
                    Set(manager, "_pvpProQueue", pro); Set(manager, "_pvpRaceQueue", race);
                    Set(manager, "_myStats", new PlayerStats()); Set(manager, "_opStats", new PlayerStats());
                    Call(manager, "BindCurrentBattleOwner");
                    rpcCalls.Clear();
                    transport.SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                    {
                        rpcCalls.Add(rpc);
                        return Task.FromResult(rpc == Match3RecoveryService.CancelRpc
                            ? "{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true}"
                            : "{\"ok\":true,\"active\":false}");
                    }));
                    var search = (Task)Call(manager, "FindMatchAsync", lifetime.Token);
                    Set(manager, "_pendingLaunchTask", search);
                    Until(() => adapter.AddCid != null || search.IsCompleted, queue);
                    return manager;
                }

                foreach (var pro in new[] { false, true })
                foreach (var seconds in new[] { 1, 5, 15 })
                {
                    var adapter = new MatchmakerAdapter();
                    var manager = Prepare(pro, adapter: adapter);
                    var before = exits.Count;
                    var search = Get<Task>(manager, "_pendingLaunchTask");
                    var wait = System.Diagnostics.Stopwatch.StartNew();
                    while (wait.Elapsed.TotalSeconds < seconds)
                    {
                        Get<ServerConnectionLease>(guard, "_lease").Confirm(boot.Socket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
                        Drain(queue); Thread.Sleep(10);
                    }
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(search.Status == TaskStatus.RanToCompletion && exits.Count == before + 1 && adapter.RemovedTickets.SequenceEqual(new[] { "qa-queue-ticket" })
                          && rpcCalls.Count == 0 && !Get<bool>(manager, "_cancelPreparationPending"),
                        $"{(pro ? "Pro" : "Classic")} queue waiting {seconds}s removes its exact ticket and exits through the production cancellation without a refund RPC" +
                        $" [search={search.Status}, exitDelta={exits.Count - before}, removed={string.Join(",", adapter.RemovedTickets)}, rpcs={string.Join(",", rpcCalls)}, pending={Get<bool>(manager, "_cancelPreparationPending")}, searchError={search.Exception?.GetBaseException()}]", report);
                }
                {
                    var infoCalls = 0;
                    var now = 0f;
                    clockHook.SetValue(null, new Func<float>(() => now));
                    var adapter = new MatchmakerAdapter();
                    var manager = Prepare(race: true, adapter: adapter, raceInfo: _ =>
                    {
                        infoCalls++;
                        return Task.FromResult("{\"ok\":true,\"bot_available\":false,\"bot_wait_seconds\":20}");
                    });
                    var before = exits.Count;
                    now = 25;
                    Until(() => infoCalls >= 2, queue);
                    Check(Get<string>(manager, "_matchmakerTicket") == "qa-queue-ticket" && adapter.RemovedTickets.Count == 0
                        && !Get<Task>(manager, "_pendingLaunchTask").IsCompleted && rpcCalls.Count == 0,
                        "Disabled Race bot fallback keeps the same human-search ticket after twenty seconds", report);
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(exits.Count == before + 1 && adapter.RemovedTickets.Count == 1,
                        "A human-only Race search can still be cancelled through its exact matchmaker ticket", report);
                    clockHook.SetValue(null, previousClock);
                }
                {
                    var infoCalls = 0;
                    var now = 0f;
                    var availability = new TaskCompletionSource<string>();
                    clockHook.SetValue(null, new Func<float>(() => now));
                    var adapter = new MatchmakerAdapter();
                    var manager = Prepare(race: true, adapter: adapter, raceInfo: _ =>
                    {
                        infoCalls++;
                        return infoCalls == 1
                            ? Task.FromResult("{\"ok\":true,\"bot_available\":true,\"bot_wait_seconds\":20}")
                            : availability.Task;
                    });
                    var before = exits.Count;
                    now = 25;
                    Until(() => infoCalls == 2, queue);
                    var cancel = (Task)Call(manager, "CancelPreparationAsync");
                    Check(!cancel.IsCompleted && adapter.RemovedTickets.Count == 0,
                        "Cancellation waits for the pending read-only fallback decision before touching its ticket", report);
                    availability.SetResult("{\"ok\":true,\"bot_available\":true,\"bot_wait_seconds\":20}");
                    Settle(cancel, queue);
                    Check(exits.Count == before + 1 && adapter.RemovedTickets.Count == 1
                        && rpcCalls.All(rpc => rpc == Match3RecoveryService.RecoverRpc),
                        "A late fallback acknowledgement after cancellation cannot create or charge a bot match", report);
                    clockHook.SetValue(null, previousClock);
                }
                {
                    var adapter = new MatchmakerAdapter(); var manager = Prepare(race: true, adapter: adapter);
                    var legacyRules = typeof(DuelMatch3Manager).GetNestedType("RaceSearchInfo", BindingFlags.NonPublic);
                    var legacyInfo = JsonUtility.FromJson("{\"ok\":true}", legacyRules);
                    Check((bool)legacyRules.GetProperty("BotAvailable").GetValue(legacyInfo)
                        && (int)legacyRules.GetProperty("BotWaitSeconds").GetValue(legacyInfo) == 20,
                        "A 0.3.34 race_info reply keeps its existing enabled twenty-second fallback", report);
                    Set(manager, "_admissionRequestId", "qa-paid-queue-receipt");
                    var before = exits.Count;
                    transport.SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                    {
                        rpcCalls.Add(rpc);
                        Check(rpc == Match3RecoveryService.CancelRpc && payload.Contains("qa-paid-queue-receipt") && !payload.Contains("match_id"),
                            "Paid Race cancellation names only its confirmed receipt after ticket removal", report);
                        return Task.FromResult("{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true}");
                    }));
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(exits.Count == before + 1 && rpcCalls.Count == 1 && adapter.RemovedTickets.Count == 1,
                        "Race exits only after its authoritative refund acknowledgement", report);
                }
                {
                    var adapter = new MatchmakerAdapter { FailRemove = true }; var manager = Prepare(adapter: adapter);
                    var before = exits.Count;
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(exits.Count == before && Get<string>(manager, "_matchmakerTicket") == "qa-queue-ticket" && rpcCalls.Count == 0,
                        "An unconfirmed removal retains the exact ticket and cannot exit or refund a live search", report);
                    adapter.FailRemove = false;
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(exits.Count == before + 1 && adapter.RemovedTickets.Count == 2 && adapter.RemovedTickets.All(t => t == "qa-queue-ticket"),
                        "Retry cancellation resends the same ticket after a transient server failure", report);
                }
                {
                    var adapter = new MatchmakerAdapter { DelayAdd = true }; var manager = Prepare(adapter: adapter);
                    var before = exits.Count;
                    var cancel = (Task)Call(manager, "CancelPreparationAsync");
                    Check(!cancel.IsCompleted && exits.Count == before && adapter.RemovedTickets.Count == 0,
                        "Cancel during a delayed add acknowledgement waits for the queue identity", report);
                    adapter.CompleteAdd(); Settle(cancel, queue);
                    Check(exits.Count == before + 1 && adapter.RemovedTickets.SequenceEqual(new[] { "qa-queue-ticket" }),
                        "A late add acknowledgement is removed before exit and never restarts the search", report);
                }
                {
                    var adapter = new MatchmakerAdapter { TicketMissing = true };
                    var manager = Prepare(adapter: adapter); var before = exits.Count;
                    adapter.BeforeRemoveReply = () => { adapter.Match("unrelated-ticket"); adapter.Match(); };
                    transport.SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, ct) =>
                    {
                        rpcCalls.Add(rpc);
                        Check(rpc == Match3RecoveryService.CancelRpc && payload.Contains("qa-matched-during-cancel"),
                            "Assignment racing cancellation is acknowledged against its exact match", report);
                        return Task.FromResult("{\"ok\":true,\"accepted\":true,\"terminal\":true,\"match_cancelled\":true}");
                    }));
                    Settle((Task)Call(manager, "CancelPreparationAsync"), queue);
                    Check(exits.Count == before + 1 && rpcCalls.Count == 1 && Get<global::Nakama.IMatch>(manager, "_match") == null,
                        "A match assigned during removal is cancelled authoritatively without joining, starting or surrendering it", report);
                }
            }
            finally
            {
                lifetime.Cancel();
                foreach (var manager in managers) UnityEngine.Object.DestroyImmediate(manager);
                Drain(queue);
                lifetime.Dispose(); Set(boot, "<Socket>k__BackingField", previousSocket);
                Set(boot, "<Client>k__BackingField", previousClient);
                SynchronizationContext.SetSynchronizationContext(previousContext);
                Get<ServerConnectionLease>(guard, "_lease").Confirm(previousSocket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
                transport.SetValue(null, previousTransport); require.SetValue(null, previousRequire); navigation.SetValue(null, previousNavigation);
                raceInfoHook.SetValue(null, previousRaceInfo);
                clockHook.SetValue(null, previousClock);
            }
        }

        private static void CheckCombatRules(DuelMatch3Manager manager, Report report)
        {
            var previous = Get<M3CombatRules>(manager, "_combatRules");
            var affix = Get<string>(manager, "_activePveAffix");
            var mine = Get<PlayerStats>(manager, "_myStats");
            var oldMana = mine.mana;
            try
            {
                Set(manager, "_combatRules", null);
                Set(manager, "_activePveAffix", "");
                Check((int)Call(manager, "GetCrossAbilityCost") == 20 && (int)Call(manager, "GetShieldAbilityCost") == 40
                    && (int)Call(manager, "GetManaByGemType", PieceType.GemRed) == 5,
                    "A 0.3.34 board without combatRules retains its existing mana costs and gem yields", report);
                var wire = JsonUtility.FromJson<M3BoardSyncMsg>("{\"combatRules\":{\"TURN_SECONDS\":45,\"CROSS_ABILITY_COST\":7,\"SQUARE_ABILITY_COST\":0,"
                    + "\"PETARD_ABILITY_COST\":9,\"SHIELD_ABILITY_COST\":11,\"FURY_ABILITY_COST\":13,\"FROZEN_ABILITY_COST_BONUS\":3,"
                    + "\"CROSS_ABILITY_COOLDOWN\":4,\"SHIELD_DURATION_TURNS\":6,\"SHIELD_MAX_STACKS\":1,\"SHIELD_ARMOR_PER_STACK\":12,"
                    + "\"SHIELD_HEAL_PER_STACK\":8,\"GEM_MANA\":[9,6,2]}}");
                Set(manager, "_combatRules", wire.combatRules);
                Check((int)Call(manager, "GetCrossAbilityCost") == 7 && (int)Call(manager, "GetSquareAbilityCost") == 0
                    && (int)Call(manager, "GetManaByGemType", PieceType.GemYellow) == 6,
                    "Typed BoardSync rules retain custom and zero ability costs and the ordered mana array", report);
                var buttons = Get<Match3AbilityPanel>(manager, "_abilityPanel");
                typeof(DuelMatch3Manager).GetMethod("EnsureAbilityCostLabel", S).Invoke(null, new object[] { buttons.crossButton });
                mine.mana = 6;
                Call(manager, "RefreshAbilityUi", true, false);
                Check(!buttons.crossButton.interactable && buttons.squareButton.interactable,
                    "Ability buttons enforce the custom seven-mana threshold and allow a zero-cost ability", report);
                mine.mana = 7;
                Call(manager, "RefreshAbilityUi", true, false);
                Check(buttons.crossButton.interactable && buttons.crossButton.transform.Find("AbilityCost").GetComponent<TMPro.TMP_Text>().text == "7",
                    "The displayed ability cost and enabled button agree with the per-match server quote", report);
                var actor = new PlayerStats { mana = 7 };
                Call(manager, "SpendAbility", actor, 2);
                Check(actor.mana == 0 && actor.crossCooldown == 4,
                    "Predicted mana spending and cooldown use the same per-match server rules", report);
                Set(manager, "_activePveAffix", "frozen");
                Check((int)Call(manager, "GetShieldAbilityCost") == 14, "The frozen affix uses its snapshot cost penalty", report);
                Set(manager, "_activePveAffix", "scree");
                Check(Math.Abs((float)Call(manager, "GetTurnDurationSeconds") - 15) < .01f,
                    "Local deadline fallback applies the configured turn duration before the scree reduction", report);
                Call(manager, "ApplyShield", actor);
                Call(manager, "ApplyShield", actor);
                Check(actor.shieldT1 == 6 && actor.shieldT2 == 0 && actor.shieldT3 == 0
                    && (int)Call(manager, "GetShieldArmor", actor) == 12 && (int)Call(manager, "GetShieldHealBonus", actor) == 8,
                    "Shield previews use the server duration, stack cap, armor and healing", report);
            }
            finally
            {
                Set(manager, "_combatRules", previous);
                Set(manager, "_activePveAffix", affix);
                mine.mana = oldMana;
            }
        }
        private static void CheckDeferredResults(DuelMatch3Manager manager, ConcurrentQueue<Action> queue,
            List<string> navigation, Report report)
        {
            var myId = Get<string>(manager, "_myUserId");
            var matchNumber = 0;
            Set(manager, "_cancelPreparationIntent", false);
            Set(manager, "_isLeavingToMenu", false);
            Set(manager, "_isGlobalBoss", false);
            Set(manager, "_isSoloBotMode", false);
            Set(manager, "_pvpRaceQueue", false);
            Set(manager, "_pvpProQueue", false);

            void Prepare(bool arena = false, bool bot = false)
            {
                Set(manager, "_match", new FixtureMatch("qa-deferred-result-" + ++matchNumber));
                Set(manager, "_gameEnded", false);
                Set(manager, "_pendingGameOver", false);
                Set(manager, "_matchRevealPending", false);
                Set(manager, "_isArenaTournamentMatch", arena);
                Set(manager, "_opponentIsServerBot", bot);
                Set(manager, "_opUserId", bot ? "zz-bot-qa" : "qa-deferred-result-opponent");
            }

            void Receive(M3GameOverMsg result)
            {
                var state = new FixtureState
                {
                    MatchId = Get<global::Nakama.IMatch>(manager, "_match").Id,
                    OpCode = 11,
                    State = Encoding.UTF8.GetBytes(JsonUtility.ToJson(result))
                };
                Call(manager, "OnMatchState", state);
            }

            Prepare();
            Set(manager, "_matchRevealPending", true);
            var win = new M3GameOverMsg { winnerUserId = myId };
            Receive(win); Receive(win); Drain(queue);
            Check(!Get<bool>(manager, "_gameEnded") && Get<bool>(manager, "_pendingGameOver"),
                "The terminal result stays pending until the match reveal completes", report);
            Set(manager, "_matchRevealPending", false);
            Call(manager, "TryShowDeferredGameOver");
            Receive(win); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded") && Get<bool>(manager, "_pendingGameOverWon") &&
                  !Get<bool>(manager, "_pendingGameOver"), "Classic victory presents despite duplicate terminal packets", report);

            foreach (var round in new[] { "qf", "sf", "final" })
            {
                Prepare(arena: true, bot: round == "sf");
                var before = navigation.Count;
                var result = new M3GameOverMsg { winnerUserId = myId, arenaRound = round };
                Receive(result); Receive(result); Drain(queue);
                Check(Get<bool>(manager, "_gameEnded") && navigation.Count == before + (round == "final" ? 0 : 1),
                    "Tournament " + round + " win preserves its result navigation with duplicate packets", report);
            }

            Prepare();
            Receive(new M3GameOverMsg { winnerUserId = Get<string>(manager, "_opUserId") }); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded") && !Get<bool>(manager, "_pendingGameOverWon"),
                "The opponent's win produces a defeat", report);
            Prepare();
            Receive(new M3GameOverMsg { winnerUserId = myId, isDraw = true }); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded") && Get<bool>(manager, "_pendingGameOverDraw") &&
                  !Get<bool>(manager, "_pendingGameOverWon"), "A draw never produces a victory", report);
            Prepare();
            Receive(new M3GameOverMsg { winnerUserId = myId, matchCancelled = true }); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded") && Get<bool>(manager, "_matchCancelled") &&
                  !Get<bool>(manager, "_pendingGameOverWon"), "A cancelled match never produces a victory", report);
            Prepare(bot: true);
            Receive(win); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded") && Get<bool>(manager, "_pendingGameOverWon"),
                "Classic bot fallback still reports its victory", report);

            Prepare();
            Receive(win);
            Set(manager, "_matchTransportGeneration", Get<int>(manager, "_matchTransportGeneration") + 1);
            Drain(queue);
            Check(!Get<bool>(manager, "_gameEnded"), "A terminal packet queued before reconnect cannot end the match", report);
            Receive(win); Drain(queue);
            Check(Get<bool>(manager, "_gameEnded"), "The current terminal packet after reconnect ends the match", report);
        }

        private static void CheckArenaReconnectPresentation(DuelMatch3Manager manager, NakamaBootstrap boot,
            ServerConnectionLease lease, ConcurrentQueue<Action> queue, FieldInfo[] hooks, Report report)
        {
            const string matchId = "qa-arena-final-retry";
            const string opponent = "qa-arena-final-opponent";
            Set(manager, "_gameEnded", false); Set(manager, "_pendingGameOver", false);
            Set(manager, "_isLeavingToMenu", false); Set(manager, "_cancelPreparationIntent", false);
            Set(manager, "_isArenaTournamentMatch", true); Set(manager, "_match", null);
            Set(manager, "_admissionMatchId", matchId);
            Match3LaunchContext.ArmArenaJoin(matchId, opponent, false, opponent, "final");
            var requested = new List<string>();
            hooks[1].SetValue(null, new Func<CancellationToken, Task>(_ => Task.CompletedTask));
            hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, token) =>
            {
                Check(rpc == Match3RecoveryService.RecoverRpc && payload.Contains(matchId),
                    "Each arena retry checks the exact original bracket match", report);
                return Task.FromResult(JsonUtility.ToJson(new Match3RecoveryReply
                {
                    ok = true, active = true, started = true, battle_started = true, mode = "pvp", match_id = matchId,
                    opponent_user_id = opponent, arena_tournament_id = "qa-arena", arena_round = "final"
                }));
            }));
            hooks[2].SetValue(null, new Func<string, CancellationToken, Task<global::Nakama.IMatch>>((match, token) =>
            {
                requested.Add(match);
                return requested.Count == 1
                    ? Task.FromException<global::Nakama.IMatch>(new IOException("handoff interrupted first join"))
                    : Task.FromResult<global::Nakama.IMatch>(new FixtureMatch(match));
            }));
            Settle((Task)Call(manager, "JoinPendingArenaMatchAsync", CancellationToken.None), queue);
            Check(Get<global::Nakama.IMatch>(manager, "_match") == null && Match3LaunchContext.TryPeekArenaJoin(out var armed, out _, out _, out _)
                && armed == matchId, "A failed first join preserves the pending bracket invitation without claiming it completed", report);
            Settle((Task)Call(manager, "JoinPendingArenaMatchAsync", CancellationToken.None), queue);
            Check(requested.SequenceEqual(new[] { matchId, matchId }) && Get<global::Nakama.IMatch>(manager, "_match")?.Id == matchId &&
                  Get<bool>(manager, "_networkSnapshotPending") && !Match3LaunchContext.TryPeekArenaJoin(out _, out _, out _, out _),
                "A successful retry joins only the original final and waits for an authoritative board", report);

            var panelObject = new GameObject("ArenaReconnectOverlay", typeof(RectTransform));
            panelObject.transform.SetParent(manager.transform, false);
            var panel = panelObject.AddComponent<Match3SearchingPanel>();
            Set(manager, "_searchingPanel", panel);
            Set(manager, "_opponentIsServerBot", true); // Snapshot gate is independent of appearance loading.
            Set(manager, "_matchRevealPending", true); Set(manager, "_hasInitialBoardSync", false);
            lease.Confirm(boot.Socket, Time.realtimeSinceStartupAsDouble, boot.Session, boot.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
            var reveal = (IEnumerator)Call(manager, "PresentConfirmedMatch");
            Check(reveal.MoveNext() && !Get<bool>(panel, "_matchReady"),
                "An admitted finalist sees connecting until an authoritative board arrives", report);
            Set(manager, "_hasInitialBoardSync", true);
            Check(reveal.MoveNext() && Get<bool>(panel, "_matchReady"), "Only the confirmed board starts the tournament reveal", report);

            var terminal = new Match3RecoveryReply { ok = true, terminal = true, match_id = matchId,
                winner_user_id = opponent, end_reason = "reconnect_timeout" };
            Call(manager, "FinishUnavailableMatch", terminal);
            Check(Get<TMPro.TMP_Text>(panel, "_headingText").text == "БОЙ ЗАВЕРШЁН" &&
                  Get<TMPro.TMP_Text>(panel, "statusText").text.Contains("Истекло время переподключения"),
                "Recovered tournament loss displays the server's terminal reason instead of match ready", report);

            const string missing = "qa-vanished-semifinal";
            const string replacement = "qa-replayed-semifinal";
            var blocked = (HashSet<string>)Field(typeof(ArenaMatch8Bridge), "BlockedArenaJoinMatchIds", S).GetValue(null);
            var calls = 0;
            var response = new Match3RecoveryReply { err = "match_probe_unavailable" };
            hooks[0].SetValue(null, new Func<string, string, CancellationToken, Task<string>>((rpc, payload, token) =>
            {
                calls++;
                return Task.FromResult(JsonUtility.ToJson(response));
            }));
            Set(manager, "_gameEnded", false);
            Match3LaunchContext.ArmArenaJoin(missing, round: "sf");
            Settle((Task)Call(manager, "LaunchMultiplayerAsync", CancellationToken.None), queue);
            Check(calls == 1 && !Get<bool>(manager, "_gameEnded") && !blocked.Contains(missing) &&
                  Get<TMPro.TMP_Text>(panel, "_modeText").text == "Режим: Турнир",
                "A transient bracket lookup keeps its invitation and labels the reconnect screen as a tournament", report);
            response = new Match3RecoveryReply { err = "match_unavailable" };
            Settle((Task)Call(manager, "JoinPendingArenaMatchAsync", CancellationToken.None), queue);
            for (var i = 0; i < 3; i++)
            {
                Set(manager, "_nextMatchRecovery", -1f);
                Call(manager, "Update");
                Settle((Task)Call(manager, "JoinPendingArenaMatchAsync", CancellationToken.None), queue);
            }
            Check(calls == 2 && Get<bool>(manager, "_gameEnded") && Get<string>(manager, "_admissionMatchId") == null &&
                  blocked.Contains(missing) && Get<TMPro.TMP_Text>(panel, "_headingText").text == "БОЙ ЗАВЕРШЁН",
                "A confirmed missing semifinal ends admission and survives repeated updates without another RPC", report);
            string destination = null;
            hooks[4].SetValue(null, new Action<string>(scene => destination = scene));
            Call(manager, "OnSearchCancelClicked");
            Until(() => destination != null, queue);
            Check(destination == "ArenaMenu" && Match3LaunchContext.ArenaMenuAwaitBracketOverlay && calls == 2,
                "The finished overlay returns to the tournament bracket without asking the server to cancel the old match", report);

            Match3LaunchContext.ClearArenaMenuAwaitBracketOverlay();
            Match3LaunchContext.ArmArenaJoin(replacement, round: "sf");
            Set(manager, "_gameEnded", false);
            response = new Match3RecoveryReply { ok = true, active = true, started = true, battle_started = true,
                mode = "pvp", match_id = replacement, opponent_user_id = opponent, arena_tournament_id = "qa-arena", arena_round = "sf" };
            Settle((Task)Call(manager, "LaunchMultiplayerAsync", CancellationToken.None), queue);
            Check(!blocked.Contains(replacement) && Get<global::Nakama.IMatch>(manager, "_match")?.Id == replacement &&
                  Get<TMPro.TMP_Text>(panel, "_modeText").text == "Режим: Турнир",
                "A replacement semifinal in the same bracket is independently admitted and keeps the tournament mode", report);
            response = new Match3RecoveryReply { err = "match_unavailable" };
            Settle((Task)Call(manager, "RecoverCurrentMatchAsync"), queue);
            Check(Get<bool>(manager, "_gameEnded") && blocked.Contains(replacement),
                "A vanished match is also terminal after the tournament player had already joined it", report);
            Set(manager, "_gameEnded", false); Set(manager, "_isArenaTournamentMatch", false);
            Set(manager, "_match", new FixtureMatch("qa-normal-pvp"));
            Settle((Task)Call(manager, "RecoverCurrentMatchAsync"), queue);
            Check(!Get<bool>(manager, "_gameEnded") && Get<global::Nakama.IMatch>(manager, "_match")?.Id == "qa-normal-pvp",
                "Normal PvP continues its existing reconnect flow for an unconfirmed result", report);
        }

        private static M3BoardSyncMsg Snapshot(string active, int order) => new()
        {
            board = Enumerable.Range(0, 36).Select(i => i % 5 + 1).ToArray(), activeUserId = active, roundNumber = 8,
            serverNowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + order, turnEndsAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 30000,
            aHp = 150, bHp = 150, aMaxHp = 150, bMaxHp = 150, aMana = 100, bMana = 100, aLevel = 1, bLevel = 1, turnDurationSeconds = 30
        };
        private static void Apply(DuelMatch3Manager manager, M3BoardSyncMsg msg, Report report)
        {
            Set(manager, "_awaitingPresentationSnapshot", true); Set(manager, "_snapshotTransportReady", true); Set(manager, "_matchRevealPending", true);
            Call(manager, "OnBoardSyncReceived", msg);
            var pending = Get<Queue<(M3BoardSyncMsg, M3TestBoostMsg)>>(manager, "_pendingBoardSyncs"); Check(pending.Count == 1, "Authoritative checkpoint passes production duplicate/recovery queue gate", report);
            var accepted = pending.Dequeue(); Set(manager, "_matchRevealPending", false); Pump((IEnumerator)Call(manager, "ApplyRemoteBoardSync", accepted.Item1));
        }
        private static void QueueCallback(DuelMatch3Manager manager, string match, Action action) =>
            typeof(DuelMatch3Manager).GetMethod("QueueMatchCallback", I, null, new[] { typeof(string), typeof(Action) }, null).Invoke(manager, new object[] { match, action });
        private static void CheckPreview(Image[,] preview, AbilityType ability, int aimX, int aimY, Report report, int firstRow = 0)
        {
            var matches = true;
            for (var y = 0; y < preview.GetLength(1); y++)
            for (var x = 0; x < preview.GetLength(0); x++)
            {
                var dx = Math.Abs(x - aimX);
                var dy = Math.Abs(y + firstRow - aimY);
                var expected = ability == AbilityType.Cross ? dx == 0 && dy <= 2 || dy == 0 && dx <= 2 : dx <= 1 && dy <= 1;
                matches &= preview[x, y].gameObject.activeSelf == expected;
            }
            Check(matches, $"{ability} highlights only its in-bounds target cells in rows beginning at {firstRow} before confirming", report);
        }
        private static void Pump(IEnumerator routine)
        { var n = 0; while (routine.MoveNext()) { if (++n > 200) throw new InvalidOperationException("Unexpected presentation wait."); if (routine.Current is IEnumerator nested) Pump(nested); } }
        private static void Drain(ConcurrentQueue<Action> queue) { while (queue.TryDequeue(out var action)) action(); }
        private static void Settle(Task task, ConcurrentQueue<Action> queue)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && watch.Elapsed.TotalSeconds < 3) { Drain(queue); Thread.Sleep(1); }
            Drain(queue); if (!task.IsCompleted) throw new InvalidOperationException("Offline asynchronous operation did not settle."); task.GetAwaiter().GetResult();
        }
        private static void Until(Func<bool> condition, ConcurrentQueue<Action> queue)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && watch.Elapsed.TotalSeconds < 3) { Drain(queue); Thread.Sleep(1); }
            if (!condition()) throw new InvalidOperationException("Offline boundary did not become ready.");
        }
        private static FieldInfo Field(Type type, string name, BindingFlags flags) => type.GetField(name, flags) ?? throw new MissingFieldException(type.FullName, name);
        private static T Get<T>(object target, string name) => (T)Field(target.GetType(), name, I).GetValue(target);
        private static void Set(object target, string name, object value) => Field(target.GetType(), name, I).SetValue(target, value);
        private static object Call(object target, string method, params object[] values) => target.GetType().GetMethod(method, I).Invoke(target, values);
        private static void Check(bool condition, string message, Report report) { if (!condition) throw new InvalidOperationException(message); report.checks.Add(message); }
    }
}
