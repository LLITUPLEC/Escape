using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Nakama;

namespace Project.Nakama
{
    [Serializable] internal sealed class CapacityStatus
    {
        public bool ok, ready, queued;
        public string err;
        public int retry_after_seconds;
    }

    internal static class BattleCapacityQueue
    {
        internal static async Task<T> WaitThenStartAsync<T>(Func<Task> verifyOwner, Func<Task<CapacityStatus>> poll,
            Func<CancellationToken, Task<T>> start, Func<T, bool> rejected, Func<int, Task> wait, CancellationToken token)
        {
            var failures = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                await verifyOwner();
                CapacityStatus status;
                try { status = await poll(); failures = 0; }
                catch (ApiResponseException error) when (error is
                    { StatusCode: 404, GrpcStatusCode: 5, Message: "RPC function not found" })
                {
                    // Earlier servers accept the original game operation without a capacity reservation.
                    token.ThrowIfCancellationRequested();
                    await verifyOwner();
                    token.ThrowIfCancellationRequested();
                    return await start(token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && IsTransientWaitError(error))
                {
                    // The poll cannot start a battle. Its caller retains the same request ID.
                    failures = Math.Min(3, failures + 1);
                    await wait(6 * failures);
                    continue;
                }
                if (status?.ok != true) throw new InvalidOperationException(status?.err ?? "capacity_unavailable");
                if (status.ready)
                {
                    token.ThrowIfCancellationRequested();
                    await verifyOwner();
                    try
                    {
                        var outcome = await start(token);
                        if (rejected == null || !rejected(outcome)) return outcome;
                    }
                    catch (Exception error) when (rejected == null && IsQueueRejection(error)) { }
                }
                else if (!status.queued) throw new InvalidOperationException("capacity_unavailable");
                await wait(Math.Min(60, Math.Max(1, status.retry_after_seconds > 0 ? status.retry_after_seconds : 8)));
            }
        }

        internal static bool IsQueueRejection(Exception error) => error is WebSocketException &&
            error.Message.IndexOf("capacity_queued", StringComparison.Ordinal) >= 0;

        internal static bool IsTransientWaitError(Exception error) =>
            error is TimeoutException || error is OperationCanceledException ||
            error is ApiResponseException rpc && (rpc.StatusCode == 408 || rpc.StatusCode == 429 ||
                rpc.StatusCode == 502 || rpc.StatusCode == 503 || rpc.StatusCode == 504);
    }
}
