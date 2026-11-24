using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.Character;
using Project.Nakama;

internal static class BattleCapacityClientQa
{
    private static int checks;
    private static readonly CapacityStatus Ready = new CapacityStatus { ok = true, ready = true };
    private static readonly CapacityStatus Busy = new CapacityStatus { ok = true, queued = true, retry_after_seconds = 8 };
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
        checks++;
    }
    private static async Task Expect<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static async Task Main()
    {
        await VerifyHeartbeat();
        Func<Task> owner = () => Task.CompletedTask;
        var waits = new List<int>();
        Func<int, Task> wait = seconds => { waits.Add(seconds); return Task.CompletedTask; };
        var polls = 0;
        var starts = 0;
        var result = await BattleCapacityQueue.WaitThenStartAsync(owner, () =>
        {
            polls++;
            if (polls == 1) throw new TimeoutException();
            if (polls == 2) throw new ApiResponseException(429, "busy", 0);
            return Task.FromResult(polls == 3 ? Busy : Ready);
        }, _ => Task.FromResult(++starts == 1 ? "capacity_queued" : "accepted"),
            response => response == "capacity_queued", wait, CancellationToken.None);
        Check(polls == 5 && starts == 2 && result == "accepted" && string.Join(",", waits) == "6,12,8,8",
            "Slow polls back off and an explicit pre-spend refusal retries the original admission");

        foreach (var code in new[] { 408, 429, 502, 503, 504 })
            Check(BattleCapacityQueue.IsTransientWaitError(new ApiResponseException(code, "transient", 0)), "Queue poll can retry HTTP " + code);
        foreach (var code in new[] { 400, 401, 403, 404 })
        {
            starts = 0; waits.Clear();
            await Expect<ApiResponseException>(() => BattleCapacityQueue.WaitThenStartAsync(owner,
                () => throw new ApiResponseException(code, "denied", 0), _ => Task.FromResult(++starts), null, wait, CancellationToken.None));
            Check(starts == 0 && waits.Count == 0, "HTTP " + code + " stops immediately without a new game operation");
        }

        Task<CapacityStatus> MissingWaitRpc() => throw new ApiResponseException(404, "RPC function not found", 5);
        starts = 0; waits.Clear();
        var ownerChecks = 0;
        var legacy = await BattleCapacityQueue.WaitThenStartAsync(() => { ownerChecks++; return Task.CompletedTask; },
            MissingWaitRpc, _ => Task.FromResult(++starts), _ => true, wait, CancellationToken.None);
        Check(ownerChecks == 2 && starts == 1 && legacy == 1 && waits.Count == 0,
            "An unregistered capacity poll rechecks the owner and submits the legacy game operation exactly once");
        starts = 0;
        await Expect<ApiResponseException>(() => BattleCapacityQueue.WaitThenStartAsync(owner,
            () => throw new ApiResponseException(404, "RPC function not found", -1),
            _ => Task.FromResult(++starts), null, wait, CancellationToken.None));
        Check(starts == 0 && waits.Count == 0, "A missing proxy route without Nakama's NotFound code does not bypass admission");
        await Expect<TimeoutException>(() => BattleCapacityQueue.WaitThenStartAsync<string>(owner, MissingWaitRpc,
            _ => { starts++; throw new TimeoutException("unknown legacy payment result"); }, _ => false, wait, CancellationToken.None));
        Check(starts == 1 && waits.Count == 0, "A lost legacy operation response is never resent");

        using var cancel = new CancellationTokenSource();
        starts = 0;
        await Expect<OperationCanceledException>(() => BattleCapacityQueue.WaitThenStartAsync(owner, () => Task.FromResult(Busy),
            _ => Task.FromResult(++starts), null, _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        Check(starts == 0, "Leaving a queue sends no charge or start");

        starts = 0; waits.Clear();
        await Expect<TimeoutException>(() => BattleCapacityQueue.WaitThenStartAsync<string>(owner, () => Task.FromResult(Ready),
            _ => { starts++; throw new TimeoutException("unknown payment result"); }, _ => false, wait, CancellationToken.None));
        Check(starts == 1 && waits.Count == 0, "Lost game response does not resend an ambiguous payment");
        starts = 0; polls = 0; waits.Clear();
        Func<Task> changedOwner = () => ++polls == 2 ? throw new OperationCanceledException("logout") : Task.CompletedTask;
        await Expect<OperationCanceledException>(() => BattleCapacityQueue.WaitThenStartAsync(changedOwner, () => Task.FromResult(Ready),
            _ => Task.FromResult(++starts), null, wait, CancellationToken.None));
        Check(starts == 0 && waits.Count == 0, "Changing session between readiness and start aborts admission");
        starts = 0; waits.Clear();
        await Expect<InvalidOperationException>(() => BattleCapacityQueue.WaitThenStartAsync(owner,
            () => Task.FromResult(new CapacityStatus { ok = false, err = "capacity_cancelled" }),
            _ => Task.FromResult(++starts), null, wait, CancellationToken.None));
        Check(starts == 0 && waits.Count == 0, "A cancelled ticket cannot be reactivated by its waiting client");
        starts = 0;
        var native = await BattleCapacityQueue.WaitThenStartAsync(owner, () => Task.FromResult(Ready),
            _ => ++starts == 1 ? throw new WebSocketException("capacity_queued") : Task.FromResult("ticket"), null, wait, CancellationToken.None);
        Check(starts == 2 && native == "ticket", "Explicit native matchmaker capacity rejection re-enters admission");

        var wallet = new PlayerResourcesRpcResponse { gold = 100, ore = 5, matter = long.MaxValue - 1, energy = 2, energy_max = 10, keys = 7 };
        var display = wallet.CopyWallet();
        display.ApplyDisplayDelta(-60, 20, 100, 15, wallet.energy_max);
        Check(display.gold == 40 && display.ore == 25 && display.energy == 10 && display.matter == long.MaxValue &&
            wallet.gold == 100 && wallet.ore == 5 && wallet.energy == 2 && display.keys == 7, "Energy and currency forecasts never mutate the confirmed wallet");
        display.ApplyDisplayDelta(-80, -50, 0, -50, wallet.energy_max);
        Check(display.gold == 0 && display.ore == 0 && display.energy == 0, "Overlapping debits never display a negative amount");
        wallet.miner_key = 3; wallet.dark_key = 4;
        display = wallet.CopyWallet();
        display.ApplyDisplayDelta(0, 0, 0, -2, wallet.energy_max, -2, -1);
        Check(display.miner_key == 1 && display.dark_key == 3 && display.keys == 4 && display.energy == 0 && wallet.keys == 7 &&
            wallet.energy == 2, "Mixed mine prices project both key types and energy without debiting the underlying wallet");
        Console.WriteLine(checks + " checks passed");
    }

    private static async Task VerifyHeartbeat()
    {
        var lease = new ServerConnectionLease();
        var socket = new object(); var account = new object();
        Check(ServerConnectionLease.ProbeSlowMilliseconds == 3000 && ServerConnectionLease.ProbeTimeoutMilliseconds == 12000 &&
            ServerConnectionLease.ProbeDelay(0) == 7 && ServerConnectionLease.ProbeDelay(1) == 8,
            "Healthy heartbeat interval is 7–8 seconds with one twelve-second reply deadline");
        double elapsed = 0;
        var reply = new TaskCompletionSource<string>();
        var hardDeadline = new TaskCompletionSource<bool>();
        var firstLogin = ServerConnectionLease.ReadReplyAsync(reply.Task, hardDeadline.Task, () => elapsed, CancellationToken.None);
        elapsed = 3;
        Check(!ServerConnectionLease.IsSlow(2.999) && ServerConnectionLease.IsSlow(elapsed) && !firstLogin.IsCompleted &&
            !lease.Allows(socket, true, elapsed, account, 4, 3), "Three seconds only marks the original pending probe; first login has no authority");
        elapsed = 5; reply.SetResult("ack");
        var ack = await firstLogin;
        lease.Confirm(socket, ack.Elapsed, account, 4, 3);
        Check(ack.Reply == "ack" && ack.Elapsed == 5 && lease.Allows(socket, true, 5, account, 4, 3),
            "A five-second same-owner response is accepted on the original connection");
        Check(lease.Allows(socket, true, 19.999, account, 4, 3) && !lease.Allows(socket, true, 20, account, 4, 3),
            "A pending probe never extends the fifteen-second hard lease");
        reply = new TaskCompletionSource<string>(); hardDeadline = new TaskCompletionSource<bool>(); elapsed = 0;
        var missing = ServerConnectionLease.ReadReplyAsync(reply.Task, hardDeadline.Task, () => elapsed, CancellationToken.None);
        elapsed = 12; hardDeadline.SetResult(true); reply.SetResult("late");
        await Expect<TimeoutException>(() => missing);
        await Expect<TimeoutException>(() => ServerConnectionLease.ReadReplyAsync(Task.FromResult("boundary"),
            Task.CompletedTask, () => 12, CancellationToken.None));
        var nearDeadline = await ServerConnectionLease.ReadReplyAsync(Task.FromResult("near deadline"),
            new TaskCompletionSource<bool>().Task, () => 11.999, CancellationToken.None);
        Check(nearDeadline.Reply == "near deadline", "An ACK before twelve seconds can win; a boundary or late ACK cannot revive a timed-out socket");
        reply = new TaskCompletionSource<string>();
        using var ownerChanged = new CancellationTokenSource();
        var superseded = ServerConnectionLease.ReadReplyAsync(reply.Task, Task.Delay(-1, ownerChanged.Token), () => 5, ownerChanged.Token);
        ownerChanged.Cancel(); reply.SetResult("old owner");
        await Expect<OperationCanceledException>(() => superseded);
        Check(!lease.Allows(socket, true, 10, new object(), 4, 3), "Changing the owner while the original RPC is in flight discards its late reply");
        lease.Confirm(socket, 14, account, 4, 3);
        Check(!lease.Allows(socket, true, 22, new object(), 4, 3) &&
            !lease.Allows(socket, false, 22, account, 4, 3) && !lease.Allows(socket, true, 22, account, 5, 3) &&
            !lease.Allows(socket, true, 22, account, 4, 4) && !lease.Allows(new object(), true, 22, account, 4, 3),
            "Logout, transport closure, owner and epoch changes deny access immediately");
        lease.Revoke();
        Check(!lease.Allows(socket, true, 22, account, 4, 3), "Rejected authentication immediately revokes the lease");
        var backoff = new GameplayReconnectBackoff();
        double now = 0;
        foreach (var expected in new[] { 1, 2, 4, 8, 16, 30, 30 })
        {
            var delay = backoff.Fail(now, 4, .25);
            if (delay != expected + .25 || backoff.Fail(now, 4, .9) != delay || backoff.Remaining(now + .5, 4) != delay - .5)
                throw new InvalidOperationException("reconnect cooldown");
            now += delay;
        }
        Check(true, "Concurrent observers share one exponential reconnect deadline capped at 30 seconds plus jitter");
        Check(backoff.Remaining(now, 5) == 0 && backoff.Fail(now, 5, 0) == 1, "A new authenticated owner starts with an independent reconnect policy");
        backoff.Confirm(5);
        Check(backoff.Remaining(now, 5) == 0 && backoff.Fail(now, 5, 0) == 1, "A successful heartbeat clears the prior reconnect streak");
    }
}
