using System;
using System.Threading;
using System.Threading.Tasks;

namespace Project.Nakama
{
    /// <summary>A socket flag alone cannot detect a blackholed connection. Only a recent reply grants play access.</summary>
    public sealed class ServerConnectionLease
    {
        public const double LifetimeSeconds = 15;
        public const int ProbeSlowMilliseconds = 3000;
        public const int ProbeTimeoutMilliseconds = 12000;
        private object _transport, _owner;
        private int _generation, _epoch;
        private double _confirmedAt = double.NegativeInfinity;
        public void Revoke() { _transport = _owner = null; _confirmedAt = double.NegativeInfinity; }
        public void Confirm(object transport, double now, object owner = null, int generation = 0, int epoch = 0)
        {
            _transport = transport; _owner = owner; _generation = generation; _epoch = epoch;
            _confirmedAt = now;
        }
        public bool Allows(object transport, bool connected, double now, object owner = null, int generation = 0, int epoch = 0) =>
            transport != null && connected && ReferenceEquals(_transport, transport) && ReferenceEquals(_owner, owner) &&
            generation == _generation && epoch == _epoch && now >= _confirmedAt && now - _confirmedAt < LifetimeSeconds;
        public bool Fresh(object transport, bool connected, double now, object owner, int generation, int epoch) =>
            Allows(transport, connected, now, owner, generation, epoch) && now - _confirmedAt < .5;
        public static double ProbeDelay(double jitter) => 7 + jitter;
        internal static bool IsSlow(double seconds) => seconds * 1000 >= ProbeSlowMilliseconds;

        // The three-second observation does not create a second RPC. Only this deadline competes with the reply.
        internal static async Task<(T Reply, double Elapsed)> ReadReplyAsync<T>(Task<T> request, Task deadline,
            Func<double> elapsed, CancellationToken ct)
        {
            // Timestamp SDK completion, so a delayed Unity frame cannot make an old ACK fresh.
            var arrival = request.ContinueWith(_ => elapsed(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var winner = await Task.WhenAny(arrival, deadline).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (winner != arrival)
                throw new TimeoutException("Server WebSocket heartbeat timed out.");
            var seconds = await arrival.ConfigureAwait(false);
            if (seconds * 1000 >= ProbeTimeoutMilliseconds)
                throw new TimeoutException("Server WebSocket heartbeat timed out.");
            return (await request.ConfigureAwait(false), seconds);
        }
    }

    // Shared by background probes and callers which need to reopen the gameplay socket.
    internal sealed class GameplayReconnectBackoff
    {
        private readonly object _sync = new();
        private double _next;
        private int _failures, _generation;
        private void Clear(int generation) { _generation = generation; _next = 0; _failures = 0; }
        internal void Confirm(int generation) { lock (_sync) Clear(generation); }
        internal double Remaining(double now, int generation)
        {
            lock (_sync)
            {
                if (generation != _generation) Clear(generation);
                return Math.Max(0, _next - now);
            }
        }
        internal double Fail(double now, int generation, double jitter)
        {
            lock (_sync)
            {
                if (generation != _generation) Clear(generation);
                if (_next > now) return _next - now;
                var delay = Math.Min(30, 1 << _failures) + jitter;
                _failures = Math.Min(_failures + 1, 5);
                _next = now + delay;
                return delay;
            }
        }
    }
}
