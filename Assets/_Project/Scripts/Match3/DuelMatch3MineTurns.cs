using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using UnityEngine;

namespace Project.Match3
{
    public sealed partial class DuelMatch3Manager
    {
        private string _mineTurnId;
        private long _mineRevision;
        private bool _mineTurnBusy, _mineReadyPending, _mineDispatchPending;
        private double _mineWakeAt;
        private string ActiveMatchId => _mineTurnId ?? _match?.Id;
        private static bool IsTransientMineError(string error) => error is "turn_busy" or "turn_unavailable";

        [Serializable] private sealed class MineTurnRequest
        {
            public string match_id, request_id, data;
            public long op_code, revision;
            public int session_epoch;
        }
        [Serializable] private sealed class MineTurnEvent { public long op_code; public string data; }
        [Serializable] private sealed class MineTurnReply
        {
            public bool ok, ended;
            public string err, match_id;
            public long revision;
            public int next_poll_ms;
            public MineTurnEvent[] events;
        }

        private async Task JoinBattleTransportAsync(string matchId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(matchId)) throw new InvalidOperationException("Missing battle ID.");
            if (matchId.StartsWith("mine-turn:", StringComparison.Ordinal))
            {
                if (!_isSoloBotMode || _isGlobalBoss) throw new InvalidOperationException("Unexpected mine battle ID.");
                _match = null;
                if (_mineTurnId != matchId) _mineRevision = 0;
                _mineTurnId = matchId;
                return;
            }
            var socket = NakamaBootstrap.Instance.Socket;
            var generation = _matchTransportGeneration;
            var joined = await JoinRecoveredTransportAsync(socket, matchId, ct);
            ct.ThrowIfCancellationRequested();
            if (this == null || !BattleOwnerIsCurrent || !ReferenceEquals(socket, NakamaBootstrap.Instance.Socket) ||
                generation != _matchTransportGeneration) throw new OperationCanceledException("Battle transport changed.", ct);
            if (joined == null || joined.Id != matchId) throw new InvalidOperationException("recovery_join_unconfirmed");
            _mineTurnId = null;
            _match = joined;
        }

        private void CheckMineTurnWakeup()
        {
            if (_mineTurnId == null || _networkSnapshotPending || _remoteSyncRoutine != null || _pendingBoardSyncs.Count > 0 || _matchRevealPending ||
                _reconnectInFlight || !CanSendGameplayInput) return;
            if (_mineReadyPending)
            {
                _mineReadyPending = false;
                if (_turnEndsAtUnixMs <= 0)
                {
                    _ = SendStateAsync(M3Op.TurnInputReady, Array.Empty<byte>());
                    return;
                }
            }
            if (_mineWakeAt <= 0 || Time.realtimeSinceStartupAsDouble < _mineWakeAt) return;
            _mineWakeAt = 0;
            _ = SendStateAsync(M3Op.SnapshotRequest, Array.Empty<byte>());
        }

        private async Task SendMineTurnAsync(long opCode, byte[] data)
        {
            if (_mineTurnBusy || _gameEnded || _pendingGameOver) return;
            var matchId = _mineTurnId;
            var generation = _matchTransportGeneration;
            var session = _battleBootstrap.Session;
            var ct = _cts.Token;
            var body = JsonUtility.ToJson(new MineTurnRequest
            {
                match_id = matchId, revision = _mineRevision, op_code = opCode,
                data = data.Length == 0 ? "{}" : Encoding.UTF8.GetString(data),
                request_id = Guid.NewGuid().ToString("N"), session_epoch = NakamaBootstrap.GetLocalSessionEpoch()
            });
            bool Current() => IsCurrentMatchCallback(matchId, generation) && !_cancelPreparationIntent &&
                ReferenceEquals(session, _battleBootstrap.Session) && !ct.IsCancellationRequested;
            _mineTurnBusy = true;
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    if (!Current()) return;
                    string json;
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
#if UNITY_EDITOR
                        if (EditorMineTurnOverride != null) json = await EditorMineTurnOverride(body, timeout.Token);
                        else
#endif
                        {
                            var rpc = await _battleBootstrap.Client.RpcAsync(session, "duel_mine_turn", body, canceller: timeout.Token);
                            json = rpc?.Payload;
                        }
                    }
                    catch (Exception) when (attempt == 0 && Current())
                    {
                        // A lost response can follow a committed move. Retry the exact same intent.
                        continue;
                    }
                    catch (Exception) when (!Current()) { return; }
                    if (!Current())
                    {
                        if (!ct.IsCancellationRequested && IsCurrentMatchCallback(matchId, generation) && !_cancelPreparationIntent)
                            TryRecoverMatchNetworkFireAndForget();
                        return;
                    }
                    var reply = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<MineTurnReply>(json);
                    if (opCode != 0 && reply?.err == "revision_conflict")
                    {
                        SuspendBattlePresentation();
                        _snapshotTransportReady = true;
                        _nextMatchRecovery = Time.unscaledTime + 8;
                        RequestSnapshot();
                        return;
                    }
                    if (reply != null && !reply.ok && attempt < 3 && IsTransientMineError(reply.err))
                    {
                        await Task.Delay(200 << attempt, ct);
                        continue;
                    }
                    if (reply == null || !reply.ok || reply.match_id != matchId || reply.revision < 0)
                        throw new InvalidOperationException(reply?.err ?? "mine_turn_unconfirmed");
                    _mineRevision = reply.revision;
                    _mineWakeAt = reply.next_poll_ms > 0 && !reply.ended
                        ? Time.realtimeSinceStartupAsDouble + Math.Max(100, reply.next_poll_ms) / 1000.0 : 0;
                    if (reply.events?.Length > 0)
                    {
                        _mineDispatchPending = true;
                        var checkpoint = opCode == 0 && _awaitingPresentationSnapshot
                            ? Array.FindLastIndex(reply.events, evt => evt?.op_code == M3Op.BoardSync) : -1;
                        for (var i = 0; i < reply.events.Length; i++)
                        {
                            var evt = reply.events[i];
                            if (evt == null || string.IsNullOrEmpty(evt.data) || i < checkpoint && evt.op_code == M3Op.BoardSync) continue;
                            ReceiveBattleEvent(matchId, evt.op_code, evt.data, checkpoint: i == checkpoint);
                        }
                        QueueMatchCallback(matchId, () => _mineDispatchPending = false);
                    }
                    return;
                }
            }
            finally
            {
                if (generation == _matchTransportGeneration) _mineTurnBusy = false;
            }
        }

#if UNITY_EDITOR
        internal static Func<string, CancellationToken, Task<string>> EditorMineTurnOverride;
#endif
    }
}
