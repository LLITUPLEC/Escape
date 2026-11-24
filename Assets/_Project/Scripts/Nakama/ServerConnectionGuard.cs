using System;
using System.Globalization;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.UI;
using Project.Utils;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Nakama
{
    /// <summary>One acknowledged WebSocket heartbeat owns connection status, matchmaking access and combat input.</summary>
    public sealed class ServerConnectionGuard : MonoBehaviour
    {
        public const string UnavailableMessage = "Нет связи с сервером. Проверьте интернет — игра временно недоступна.";
        public const string MaintenanceMessage = "На сервере идут технические работы. Игра снова станет доступна после их завершения.";
        private const string HeartbeatRpc = "duel_connection_heartbeat";
        private const string LegacyHeartbeatRpc = "duel_online_ping_and_count";
        private const long MaxUnixMilliseconds = 253402300799999;
        private static ServerConnectionGuard _instance;
        private readonly ServerConnectionLease _lease = new();
        private readonly SemaphoreSlim _probeGate = new(1, 1);
        private CancellationTokenSource _lifetime;
        private NakamaBootstrap _bootstrap;
        private float _nextAttempt;
        private bool _wasOnline, _lastOnline, _slowProbeReported;
        private CancellationTokenSource _pendingProbe;
        private Func<bool> _probeOwnerIsCurrent;
        private double _probeStartedAt;
        private Task _connectionAttempt;
        private ISession _scheduledOwner;
        private ISocket _legacyHeartbeatSocket;
        private int _scheduledGeneration = -1;
        private readonly System.Random _timing = new(Guid.NewGuid().GetHashCode());
        private bool _observedFailure, _maintenanceActive;
        private double _maintenanceStartsAt = double.PositiveInfinity, _maintenanceEndsAt = double.PositiveInfinity;
        private double _nextMaintenanceCheck;
        private Task _maintenanceCheck;
        private long _shownMaintenanceSeconds = -1;
        private Canvas _canvas;
        private RectTransform _banner;
        private TMP_Text _message;
        public static event Action<bool> Changed;
        public static bool CanPlay => _instance != null && _instance.Available;
        private bool MaintenanceBlocksPlay => _maintenanceActive || Time.realtimeSinceStartupAsDouble >= _maintenanceStartsAt;
        private bool Available => !MaintenanceBlocksPlay && _bootstrap != null && _bootstrap.GameplaySessionAllowed &&
            Application.internetReachability != NetworkReachability.NotReachable &&
            _lease.Allows(_bootstrap.Socket, _bootstrap.IsReady, Time.realtimeSinceStartupAsDouble, _bootstrap.Session,
                _bootstrap.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch());
        [Serializable] private sealed class Ping { public bool ok; public string entry_id; public int session_epoch; }
        [Serializable] private sealed class ServiceStatus
        {
            public int schema;
            public bool maintenance;
            public string state;
            public long starts_at_unix_ms, ends_at_unix_ms;
        }

        public static void Install(NakamaBootstrap bootstrap)
        {
            if (_instance != null) return;
            var guard = bootstrap.gameObject.AddComponent<ServerConnectionGuard>();
            guard._bootstrap = bootstrap;
        }
        private void Awake() { _instance = this; _lifetime = new CancellationTokenSource(); }
        private void OnDestroy()
        {
            _lifetime?.Cancel(); _lifetime?.Dispose();
            if (_canvas != null) Destroy(_canvas.gameObject);
            if (_instance == this)
            {
                _instance = null;
                Changed?.Invoke(false);
            }
        }
        public static void ShowUnavailable()
        {
            if (_instance == null) return;
            _instance.UpdateBanner(true);
            Project.Audio.ExpeditionAudio.Play(Project.Audio.ExpeditionCue.UiBlocked);
        }
        public static Task RequireAsync(CancellationToken ct) =>
            MainThreadDispatcher.RunAsync<Task>(() => RequireCurrentOwnerAsync(ct)).Unwrap();

        private static async Task RequireCurrentOwnerAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var bootstrap = NakamaBootstrap.Instance;
            var guard = _instance;
            var owner = LocalAccountCacheScope.Current;
            var generation = bootstrap?.AuthenticationGeneration ?? 0;
            if (bootstrap == null || guard == null) throw new InvalidOperationException(UnavailableMessage);
            try
            {
                if (!bootstrap.GameplaySessionAllowed && !bootstrap.EmailReauthenticationRequired)
                    throw new InvalidOperationException(UnavailableMessage);
                if (!guard.Available)
                {
                    var attempt = guard.CheckWhenDue();
                    if (!attempt.IsCompleted)
                    {
                        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        using var registration = ct.Register(() => cancelled.TrySetResult(true));
                        await Task.WhenAny(attempt, cancelled.Task);
                    }
                    ct.ThrowIfCancellationRequested();
                    await attempt;
                }
                if (!CanPlay || !ReferenceEquals(bootstrap, NakamaBootstrap.Instance) || !ReferenceEquals(guard, _instance) ||
                    owner != null && (!LocalAccountCacheScope.IsCurrent(owner) || generation != bootstrap.AuthenticationGeneration)) throw new InvalidOperationException(UnavailableMessage);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                ShowUnavailable();
                throw new InvalidOperationException(guard.MaintenanceBlocksPlay ? MaintenanceMessage : UnavailableMessage);
            }
        }
        private void Update()
        {
            if (_bootstrap == null) return;
            if (!_maintenanceActive && MaintenanceBlocksPlay) SetMaintenanceActive(true);
            _ = CheckMaintenanceWhenDue();
            if (_pendingProbe != null)
            {
                if (!_probeOwnerIsCurrent()) _pendingProbe.Cancel();
                else if (!_slowProbeReported && ServerConnectionLease.IsSlow(Time.realtimeSinceStartupAsDouble - _probeStartedAt))
                {
                    _slowProbeReported = true;
                    if (_bootstrap.Config?.verboseLogging == true) Debug.Log("[Nakama] Heartbeat delayed; waiting for the original reply.");
                }
            }
            var online = Available;
            if (!online && _lastOnline) _nextAttempt = 0;
            if (!online && (_bootstrap.Socket == null || !_bootstrap.IsReady))
            {
                _lease.Revoke();
            }
            if (online != _lastOnline) { _lastOnline = online; Changed?.Invoke(online); }
            if (online) _wasOnline = true;
            UpdateBanner(false);
            if (_bootstrap.Config != null && (_maintenanceActive || _bootstrap.GameplaySessionAllowed || _bootstrap.EmailReauthenticationRequired))
                _ = CheckWhenDue();
        }
        private void OnApplicationFocus(bool focused)
        {
            if (focused) _nextMaintenanceCheck = 0;
        }
        private Task CheckWhenDue()
        {
            if (MaintenanceBlocksPlay) return CheckMaintenanceWhenDue();
            if (!ReferenceEquals(_scheduledOwner, _bootstrap.Session) || _scheduledGeneration != _bootstrap.AuthenticationGeneration)
            {
                _scheduledOwner = _bootstrap.Session;
                _scheduledGeneration = _bootstrap.AuthenticationGeneration;
                if (!Available) _nextAttempt = 0;
            }
            if (_connectionAttempt != null && !_connectionAttempt.IsCompleted) return _connectionAttempt;
            if (Time.realtimeSinceStartup < _nextAttempt) return Task.CompletedTask;
            return _connectionAttempt = ReconnectAndProbeAsync();
        }
        private async Task ReconnectAndProbeAsync()
        {
            var startingOwner = _bootstrap.Session;
            var startingGeneration = _bootstrap.AuthenticationGeneration;
            var ct = _lifetime.Token;
            double next;
            try
            {
                if (_bootstrap.EmailReauthenticationRequired)
                {
                    await _bootstrap.CompleteInitialSetupAsync(ct);
                }
                if (Application.internetReachability == NetworkReachability.NotReachable)
                {
                    _bootstrap.InvalidateGameplaySocket(_bootstrap.Socket);
                    throw new InvalidOperationException(UnavailableMessage);
                }
                if (!_bootstrap.IsReady) await _bootstrap.EnsureConnectedAsync(ct);
                if (MaintenanceBlocksPlay)
                {
                    _bootstrap.InvalidateGameplaySocket(_bootstrap.Socket);
                    return;
                }
                await ProbeAsync(ct);
                if (_bootstrap.InitialSetupFailed) _ = Observe(_bootstrap.CompleteInitialSetupAsync(ct));
                next = Available ? ServerConnectionLease.ProbeDelay(_timing.NextDouble()) : 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch
            {
                if (startingGeneration != _bootstrap.AuthenticationGeneration ||
                    startingOwner != null && !ReferenceEquals(startingOwner, _bootstrap.Session))
                {
                    _nextAttempt = 0;
                    return;
                }
                _observedFailure = true;
                _lease.Revoke();
                await CheckMaintenanceWhenDue(immediate: true);
                if (ct.IsCancellationRequested) return;
                next = MaintenanceBlocksPlay ? 0 : _bootstrap.DelayGameplayReconnect();
            }
            _nextAttempt = Time.realtimeSinceStartup + (float)next;
        }

        private Task CheckMaintenanceWhenDue(bool immediate = false)
        {
            if (_maintenanceCheck is { IsCompleted: false }) return _maintenanceCheck;
            if (_bootstrap.Config == null || !immediate && Time.realtimeSinceStartupAsDouble < _nextMaintenanceCheck)
                return Task.CompletedTask;
            return _maintenanceCheck = RefreshMaintenanceAsync(_bootstrap.Config, _lifetime.Token);
        }

        private async Task RefreshMaintenanceAsync(NakamaConnectionConfig config, CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested || Application.internetReachability == NetworkReachability.NotReachable) return;
                var statusUrl = new UriBuilder(config.GetScheme(), config.host, config.port, "/escape-status").Uri;
                using var request = UnityWebRequest.Get(statusUrl);
                request.timeout = 4;
                request.redirectLimit = 0;
                request.SetRequestHeader("Cache-Control", "no-cache");
                var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var operation = request.SendWebRequest();
                operation.completed += _ => received.TrySetResult(true);
                using var cancellation = ct.Register(() => received.TrySetCanceled());
                await received.Task;
                if (ct.IsCancellationRequested || !ReferenceEquals(config, _bootstrap.Config)) return;
                var status = ParseMaintenanceStatus(request.responseCode, request.downloadHandler?.text);
                if (status == null) return;
                var serverTime = ServerUnixMilliseconds(request.GetResponseHeader("X-Escape-Server-Time"), request.GetResponseHeader("Date"));
                ApplyMaintenanceStatus(status, Time.realtimeSinceStartupAsDouble, serverTime);
            }
            catch (Exception) { /* Retain the last confirmed state on transport or parsing failure. */ }
            finally
            {
                var now = Time.realtimeSinceStartupAsDouble;
                var nextBoundary = MaintenanceBlocksPlay ? _maintenanceEndsAt : _maintenanceStartsAt;
                _nextMaintenanceCheck = now + (nextBoundary - now <= 30
                    ? 3 + 2 * _timing.NextDouble() : 15 + 5 * _timing.NextDouble());
            }
        }

        private void ApplyMaintenanceStatus(ServiceStatus status, double now, long serverTime)
        {
            _maintenanceStartsAt = status.state == "scheduled"
                ? now + (status.starts_at_unix_ms - serverTime) / 1000.0
                : double.PositiveInfinity;
            _maintenanceEndsAt = status.ends_at_unix_ms > 0
                ? now + (status.ends_at_unix_ms - serverTime) / 1000.0
                : double.PositiveInfinity;
            SetMaintenanceActive(status.maintenance || now >= _maintenanceStartsAt);
        }

        private void SetMaintenanceActive(bool active)
        {
            if (_maintenanceActive == active) return;
            _maintenanceActive = active;
            _nextAttempt = 0;
            if (!active) return;
            _lease.Revoke();
            _bootstrap.InvalidateGameplaySocket(_bootstrap.Socket);
        }

        private static long ServerUnixMilliseconds(string precise, string date)
        {
            if (double.TryParse(precise, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0 && seconds <= MaxUnixMilliseconds / 1000.0)
                return (long)Math.Round(seconds * 1000);
            if (DateTimeOffset.TryParseExact(date, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var utc))
                return utc.ToUnixTimeMilliseconds();
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private static ServiceStatus ParseMaintenanceStatus(long code, string body)
        {
            if (code == 404) return new ServiceStatus(); // Older gateways have no status route.
            if (code != 200 || string.IsNullOrEmpty(body) || body.Length > 512) return null;
            try
            {
                var status = JsonUtility.FromJson<ServiceStatus>(body);
                if (status?.schema != 1) return null;
                // An omitted Boolean otherwise deserializes as false and can clear an active outage.
                var fieldCheck = new ServiceStatus { maintenance = !status.maintenance };
                JsonUtility.FromJsonOverwrite(body, fieldCheck);
                if (fieldCheck.maintenance != status.maintenance) return null;
                var noDates = status.starts_at_unix_ms == 0 && status.ends_at_unix_ms == 0;
                var hasWindow = status.starts_at_unix_ms > 0 && status.ends_at_unix_ms > status.starts_at_unix_ms &&
                    status.ends_at_unix_ms <= MaxUnixMilliseconds;
                return status.state switch
                {
                    null or "" when noDates => status,
                    "off" when !status.maintenance && noDates => status,
                    "scheduled" when !status.maintenance && hasWindow => status,
                    "active" when status.maintenance && (hasWindow || noDates) => status,
                    _ => null
                };
            }
            catch (ArgumentException) { return null; }
        }

        // Nakama .NET 3.21 exposes realtime RPC failures as InvalidState with the server message.
        internal static bool IsMissingHeartbeatRpc(WebSocketException error) =>
            error.WebSocketErrorCode == WebSocketError.InvalidState &&
            string.Equals(error.Message, "RPC function not found", StringComparison.Ordinal);
        private async Task ProbeAsync(CancellationToken ct)
        {
            await _probeGate.WaitAsync(ct);
            ISocket socket = null;
            ISession session = null;
            var generation = _bootstrap.AuthenticationGeneration;
            var epoch = NakamaBootstrap.GetLocalSessionEpoch();
            Task<IApiRpc> request = null;
            using var ownerLife = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                socket = _bootstrap.Socket;
                session = _bootstrap.Session;
                bool SameOwner() => socket != null && session != null && ReferenceEquals(socket, _bootstrap.Socket) &&
                    ReferenceEquals(session, _bootstrap.Session) && generation == _bootstrap.AuthenticationGeneration &&
                    epoch == NakamaBootstrap.GetLocalSessionEpoch() && !MaintenanceBlocksPlay && _bootstrap.GameplaySessionAllowed && _bootstrap.IsReady &&
                    Application.internetReachability != NetworkReachability.NotReachable;
                if (!SameOwner()) throw new InvalidOperationException(UnavailableMessage);
                if (_lease.Fresh(socket, true, Time.realtimeSinceStartupAsDouble, session, generation, epoch)) return;
                _probeStartedAt = Time.realtimeSinceStartupAsDouble;
                _slowProbeReported = false;
                _probeOwnerIsCurrent = SameOwner;
                _pendingProbe = ownerLife;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var deadline = Task.Delay(ServerConnectionLease.ProbeTimeoutMilliseconds, ownerLife.Token);
                var payload = _bootstrap.GameEntryHeartbeatPayload(session);
                var useLegacy = ReferenceEquals(socket, _legacyHeartbeatSocket);
                (IApiRpc Reply, double Elapsed) receipt;
                try
                {
                    request = socket.RpcAsync(useLegacy ? LegacyHeartbeatRpc : HeartbeatRpc, payload);
                    receipt = await ServerConnectionLease.ReadReplyAsync(request, deadline, () => elapsed.Elapsed.TotalSeconds, ownerLife.Token);
                }
                catch (WebSocketException error) when (!useLegacy && IsMissingHeartbeatRpc(error) &&
                    !ownerLife.IsCancellationRequested && SameOwner())
                {
                    useLegacy = true;
                    request = socket.RpcAsync(LegacyHeartbeatRpc, payload);
                    receipt = await ServerConnectionLease.ReadReplyAsync(request, deadline, () => elapsed.Elapsed.TotalSeconds, ownerLife.Token);
                }

                var ping = new Ping { session_epoch = -1 };
                JsonUtility.FromJsonOverwrite(receipt.Reply?.Payload ?? "{}", ping);
                if (!ping.ok || ping.session_epoch < epoch || !SameOwner())
                    throw new InvalidOperationException(UnavailableMessage);
                _bootstrap.AcceptGameplayPing(ping.session_epoch);
                if (!_bootstrap.GameplaySessionAllowed || useLegacy && ping.session_epoch != epoch)
                    throw new InvalidOperationException(UnavailableMessage);
                _legacyHeartbeatSocket = useLegacy ? socket : null;
                _bootstrap.AcknowledgeGameEntry(session, ping.entry_id);
                _lease.Confirm(socket, Math.Min(Time.realtimeSinceStartupAsDouble, _probeStartedAt + receipt.Elapsed),
                    session, generation, NakamaBootstrap.GetLocalSessionEpoch());
                _bootstrap.ConfirmGameplayTransport();
                _observedFailure = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { if (request != null) _ = Observe(request); throw; }
            catch
            {
                _observedFailure = true;
                _lease.Revoke();
                if (request != null) _ = Observe(request);
                if (ReferenceEquals(session, _bootstrap.Session))
                    _bootstrap.InvalidateGameplaySocket(socket);
                throw;
            }
            finally
            {
                _pendingProbe = null;
                _probeOwnerIsCurrent = null;
                ownerLife.Cancel();
                _probeGate.Release();
            }
        }
        private static async Task Observe(Task task) { try { await task; } catch { } }
        private void UpdateBanner(bool force)
        {
            var tutorial = SceneManager.GetActiveScene().name == "Tutorial";
            var blocked = MaintenanceBlocksPlay;
            var scheduled = !blocked && !double.IsPositiveInfinity(_maintenanceStartsAt);
            var visible = blocked || scheduled || !_bootstrap.EmailReauthenticationRequired &&
                ShouldShowNotice(Available, force, _observedFailure, _wasOnline, tutorial);
            if (!visible && _banner == null) return;
            if (_banner == null)
            {
                var root = new GameObject("ServerConnectionNotice", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                DontDestroyOnLoad(root);
                _canvas = root.GetComponent<Canvas>(); _canvas.renderMode = RenderMode.ScreenSpaceOverlay; _canvas.sortingOrder = short.MaxValue;
                var scaler = root.GetComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1080, 1920); scaler.matchWidthOrHeight = .5f;
                var safe = ExpeditionUi.Rect(root.transform, "SafeArea", 0, 0, 1, 1); safe.gameObject.AddComponent<ExpeditionSafeArea>();
                _banner = ExpeditionUi.Panel(safe, "ConnectionBanner", .055f, .855f, .945f, .927f).rectTransform;
                _banner.GetComponent<Image>().raycastTarget = false;
                _message = ExpeditionUi.Text(_banner, "ConnectionStatus", "", 26, .035f, .08f, .965f, .92f, TextAlignmentOptions.Center);
                _message.raycastTarget = false; _message.enableAutoSizing = true; _message.fontSizeMin = 22; _message.fontSizeMax = 26;
            }
            _banner.gameObject.SetActive(visible);
            if (visible)
            {
                if (scheduled)
                {
                    var seconds = (long)Math.Ceiling(_maintenanceStartsAt - Time.realtimeSinceStartupAsDouble);
                    if (_shownMaintenanceSeconds != seconds)
                        _message.text = FormatMaintenanceCountdown(seconds);
                    _shownMaintenanceSeconds = seconds;
                    _message.color = ExpeditionTheme.Amber;
                    return;
                }
                _shownMaintenanceSeconds = -1;
                _message.text = blocked ? MaintenanceMessage : _wasOnline
                    ? "Связь с сервером потеряна.\nДействия приостановлены. Переподключаемся…"
                    : "Нет связи с сервером.\nПодключаемся… PvP и PvE временно недоступны.";
                _message.color = _wasOnline && !blocked ? new Color32(255, 151, 128, 255) : ExpeditionTheme.Amber;
            }
        }
        private static string FormatMaintenanceCountdown(long seconds)
        {
            var timer = TimeSpan.FromSeconds(Math.Max(1, seconds));
            var hours = timer.TotalHours >= 1 ? ((long)timer.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" : "";
            return "Отключение сервера через " + hours + timer.ToString(@"mm\:ss", CultureInfo.InvariantCulture) +
                ".\nНачнутся технические работы.";
        }
        private static bool ShouldShowNotice(bool online, bool force, bool failed, bool wasOnline, bool tutorial) =>
            !tutorial && (force || !online && (failed || wasOnline));
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { _instance = null; Changed = null; }
    }
}
