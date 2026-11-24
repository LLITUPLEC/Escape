using System;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.UI;
using Project.Utils;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Nakama
{
    /// <summary>A wait reserves capacity only. Only the ordinary game operation may charge or start a match.</summary>
    public static class BattleCapacity
    {
        [Serializable] private sealed class Ticket { public string mode, request_id; public int session_epoch; }

        public static string NewAttempt() => Guid.NewGuid().ToString("N");

        public static Task<IApiRpc> RpcAsync(ISession session, string mode, string requestId, string rpc, string payload,
            CancellationToken ct, Action onCancelled = null, Action<bool> onSubmitted = null)
        {
            var body = payload.TrimEnd();
            if (!body.EndsWith("}", StringComparison.Ordinal)) throw new ArgumentException("Invalid game RPC payload.", nameof(payload));
            var member = JsonUtility.ToJson(new CapacityReference { capacity_request_id = requestId });
            body = body.Substring(0, body.Length-1) + (body.Trim() == "{}" ? "" : ",") + member.Substring(1);
            return RunAsync(session, mode, requestId, async token =>
            {
                if (onSubmitted != null) await MainThreadDispatcher.RunAsync(() => onSubmitted(true));
                var reply = await NakamaBootstrap.Instance.Client.RpcAsync(session, rpc, body, canceller: token);
                var status = string.IsNullOrEmpty(reply?.Payload) ? null : JsonUtility.FromJson<CapacityStatus>(reply.Payload);
                if (status?.ok == false)
                {
                    if (status.err == "capacity_queued")
                    {
                        if (onSubmitted != null) await MainThreadDispatcher.RunAsync(() => onSubmitted(false));
                    }
                    else await CancelAsync(session, mode, requestId, NakamaBootstrap.GetLocalSessionEpoch());
                }
                return reply;
            }, reply => IsQueued(reply?.Payload), ct, onCancelled);
        }

        [Serializable] private sealed class CapacityReference { public string capacity_request_id; }
        private static bool IsQueued(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return false;
            var status = JsonUtility.FromJson<CapacityStatus>(payload);
            return status?.ok == false && status.err == "capacity_queued";
        }

        public static async Task<T> RunAsync<T>(ISession session, string mode, string requestId,
            Func<CancellationToken, Task<T>> start, Func<T, bool> queued, CancellationToken ct, Action onCancelled = null)
        {
            var boot = NakamaBootstrap.Instance;
            var epoch = NakamaBootstrap.GetLocalSessionEpoch();
            var generation = boot.AuthenticationGeneration;
            var scene = await MainThreadDispatcher.RunAsync(() => SceneManager.GetActiveScene().handle);
            var ticket = JsonUtility.ToJson(new Ticket {mode = mode, request_id = requestId, session_epoch = epoch});
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = lifetime.Token;
            CapacityWaitDialog dialog = null;
            var complete = false;
            try
            {
                var result = await BattleCapacityQueue.WaitThenStartAsync(EnsureOwner, Poll, Start, queued, Wait, token);
                complete = true;
                return result;
            }
            finally
            {
                await CloseDialog();
                if (!complete && ReferenceEquals(session, boot.Session) && boot.AuthenticationGeneration == generation)
                    await CancelAsync(session, mode, requestId, epoch);
            }

            async Task<CapacityStatus> Poll()
            {
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
                probe.CancelAfter(TimeSpan.FromSeconds(12));
                var result = await boot.Client.RpcAsync(session, "duel_match_capacity_wait", ticket, canceller: probe.Token);
                return JsonUtility.FromJson<CapacityStatus>(result?.Payload ?? "{}");
            }
            async Task<T> Start(CancellationToken startToken)
            {
                await CloseDialog();
                // A player can outwait the most recent heartbeat while in the queue.
                await ServerConnectionGuard.RequireAsync(startToken);
                await EnsureOwner();
                startToken.ThrowIfCancellationRequested();
                return await start(startToken);
            }
            async Task Wait(int seconds)
            {
                await MainThreadDispatcher.RunAsync(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (dialog == null) dialog = CapacityWaitDialog.Open(lifetime, onCancelled);
                });
                await Task.Delay(TimeSpan.FromSeconds(seconds + (uint)requestId.GetHashCode() % 1000 / 1000.0), token);
            }
            Task EnsureOwner() => MainThreadDispatcher.RunAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (SceneManager.GetActiveScene().handle != scene || !ReferenceEquals(session, boot.Session) ||
                    boot.AuthenticationGeneration != generation || epoch != NakamaBootstrap.GetLocalSessionEpoch() ||
                    !boot.GameplaySessionAllowed) throw new OperationCanceledException("Admission owner changed.");
            });
            Task CloseDialog() => MainThreadDispatcher.RunAsync(() =>
            {
                if (dialog != null) dialog.Dismiss();
                dialog = null;
            });
        }

        public static async Task CancelAsync(ISession session, string mode, string requestId, int epoch)
        {
            var boot = NakamaBootstrap.Instance;
            if (session == null || string.IsNullOrEmpty(requestId) || !ReferenceEquals(boot?.Session, session)) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                var body = JsonUtility.ToJson(new Ticket {mode = mode, request_id = requestId, session_epoch = epoch});
                await boot.Client.RpcAsync(session, "duel_match_capacity_cancel", body, canceller: timeout.Token);
            }
            catch (Exception) { /* An unclaimed reservation expires. Cancellation cannot undo an active match. */ }
        }
    }

    internal sealed class CapacityWaitDialog : MonoBehaviour
    {
        private CancellationTokenSource _lifetime;

        internal static CapacityWaitDialog Open(CancellationTokenSource lifetime, Action onCancelled)
        {
            var root = new GameObject("BattleCapacityQueue", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var view = root.AddComponent<CapacityWaitDialog>();
            view._lifetime = lifetime;
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 31000;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = .5f;
            ExpeditionUi.Fill(root.transform, "Shade", 0, 0, 1, 1, new Color(.02f, .04f, .05f, .84f)).raycastTarget = true;
            var panel = ExpeditionUi.Panel(root.transform, "Queue", .08f, .37f, .92f, .63f).rectTransform;
            ExpeditionUi.Text(panel, "Title", "Все боевые залы заняты", 40, .06f, .66f, .94f, .94f, TextAlignmentOptions.Center);
            ExpeditionUi.Text(panel, "Status", "Вы в очереди. Энергия и взнос остаются у вас до входа.", 29,
                .08f, .35f, .92f, .66f, TextAlignmentOptions.Center);
            ExpeditionUi.Button(panel, "Cancel", "Выйти из очереди", .16f, .06f, .84f, .29f, () =>
            {
                if (lifetime.IsCancellationRequested) return;
                lifetime.Cancel();
                onCancelled?.Invoke();
            }, false, 30);
            return view;
        }
        internal void Dismiss() { _lifetime = null; gameObject.SetActive(false); Destroy(gameObject); }
        private void OnDestroy() => _lifetime?.Cancel();
    }
}
