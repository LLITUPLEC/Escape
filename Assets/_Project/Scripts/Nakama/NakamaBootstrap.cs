using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nakama;
using Project.Achievements;
using Project.UI;
using Project.Utils;
using Project.Nakama.Security;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Project.Nakama
{
    public sealed class NakamaBootstrap : MonoBehaviour
    {
        public static NakamaBootstrap Instance { get; private set; }
        internal static event Action FriendshipChanged;

        /// <summary>
        /// Создаёт bootstrap при открытии сцены без главного меню; конфиг подгружается из Resources в <see cref="Start"/>.
        /// </summary>
        public static void EnsureExists()
        {
            if (Instance != null) return;
            var go = new GameObject("NakamaBootstrap");
            go.AddComponent<NakamaBootstrap>();
        }

        private static int _localSessionEpoch;
        /// <summary>RPC payloads are also built on worker threads: never touch PlayerPrefs here.</summary>
        public static int GetLocalSessionEpoch() => Volatile.Read(ref _localSessionEpoch);

        [SerializeField] private NakamaConnectionConfig config;
        public NakamaConnectionConfig Config
        {
            get => config;
            set => config = value;
        }

        public IClient Client { get; private set; }
        public ISession Session { get; private set; }
        public ISocket Socket { get; private set; }
        private readonly SessionOwnershipClaimGate _ownershipClaim = new();
        public int AuthenticationGeneration => _ownershipClaim.Generation;

        public bool IsReady => Socket != null && Socket.IsConnected && Session is { IsExpired: false };
        internal bool EmailReauthenticationRequired => _emailReauthenticationRequired;
        internal bool GameplaySessionAllowed => !_sessionReplacedFlowActive && !_skipOnlineHeartbeat && !EmailReauthenticationRequired;
        private readonly GameplayReconnectBackoff _socketBackoff = new();
        private static double ReconnectClock => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        internal double DelayGameplayReconnect() => _socketBackoff.Fail(ReconnectClock, AuthenticationGeneration,
            (uint)Guid.NewGuid().GetHashCode() / ((double)uint.MaxValue + 1));
        internal void ConfirmGameplayTransport() => _socketBackoff.Confirm(AuthenticationGeneration);
        private Task _closingGameplaySocket = Task.CompletedTask;
        internal void InvalidateGameplaySocket(ISocket expected)
        {
            if (expected == null || !ReferenceEquals(Socket, expected)) return;
            Socket = null; _socketBoundAuthToken = null;
            Volatile.Write(ref _closingGameplaySocket, CloseStaleGameplaySocketAsync(expected));
        }
        private static async Task CloseStaleGameplaySocketAsync(ISocket socket) { try { await socket.CloseAsync(); } catch { } }

        /// <summary>Только с главного потока. Для фона используйте <see cref="UsesEmailSessionPersistenceAsync"/>.</summary>
        public bool UsesEmailSessionPersistence => NakamaCredentialStore.UsesEmail;

        public Task<bool> UsesEmailSessionPersistenceAsync() =>
            MainThreadDispatcher.RunAsync(() => NakamaCredentialStore.UsesEmail);

        private const string RpcSessionEpochGet = "duel_session_epoch_get";
        /// <summary>Захват single-device сессии без AuthenticateEmail (silent restore / reconnect).</summary>
        private const string RpcSessionClaim = "duel_session_claim";
        /// <summary>Ключ старых сборок: пароль больше не сохраняется; удаляем при миграции.</summary>
        private const string PrefSavedEmailPassword = "nakama.session.email_password";
        public const string PrefKnownLinkedEmail = "nakama.ui.known_linked_email";
        /// <summary>После удаления аккаунта / гость без email: при запуске обязателен ввод e-mail/пароля.</summary>
        public const string PrefForceEmailSetup = "nakama.force_email_setup";
        private const string RpcAccountWipe = "duel_account_wipe";
        private const string PlayerUsernamePrefix = "Player_";
        private const int PlayerUsernameSuffixLength = 10;
        private const int PlayerUsernameMaxLength = 17;
        public const string SessionEpochLocalPrefKey = "nakama.session_epoch.local";
        private const long NotificationCodeSessionReplaced = 10001;
        private const long NotificationCodeFriendsRaceInvite = 10020;
        private const long NotificationCodeFriendsRaceUpdate = 10021;

        /// <summary>
        /// Nakama C# client авто-рефрешит сессию, если она истекает примерно в ближайшие 5 минут.
        /// Bootstrap должен обновлять сессию с тем же запасом, иначе RPC падают с «Refresh token invalid».
        /// </summary>
        private static readonly TimeSpan SessionRefreshSkew = TimeSpan.FromMinutes(10);

        /// <summary>Старт меню вызывает EnsureConnectedAsync из нескольких async-цепочек сразу; без блокировки каждая создаёт сокет и даёт несколько «Socket connected».</summary>
        private readonly SemaphoreSlim _ensureConnectedGate = new(1, 1);

        private CancellationTokenSource _cts;
        private volatile bool _skipOnlineHeartbeat;
        private volatile bool _emailReauthenticationRequired;
        private bool _sessionReplacedFlowActive;
        private string _socketBoundAuthToken;
        private volatile GameEntry _gameEntry;
        private bool _initialSetupRunning, _initialSetupCompleted, _initialSetupFailed;
        public bool InitialSetupCompleted => _initialSetupCompleted;
        public bool InitialSetupFailed => _initialSetupFailed;

        private sealed class GameEntry
        {
            public readonly string UserId;
            public readonly string Id;
            public readonly string HeartbeatPayload;
            public volatile bool Reported;

            public GameEntry(string userId, string id = null)
            {
                UserId = userId;
                Id = id ?? Guid.NewGuid().ToString("D");
                HeartbeatPayload = "{\"entry_id\":\"" + Id + "\"}";
            }
        }

        internal string GameEntryHeartbeatPayload(ISession session)
        {
            var entry = _gameEntry;
            return entry != null && entry.UserId == session.UserId && !entry.Reported
                ? entry.HeartbeatPayload
                : "{}";
        }

        internal void AcknowledgeGameEntry(ISession session, string entryId)
        {
            var entry = _gameEntry;
            if (entry != null && entry.UserId == session.UserId && entry.Id == entryId)
                entry.Reported = true;
        }

        [Serializable]
        private sealed class SessionEpochRpcResponse
        {
            public bool ok;
            public int session_epoch;
            public string err;
        }

        [Serializable]
        private sealed class SessionEpochNotifContent
        {
            public int session_epoch;
        }

        private void Awake()
        {
            if (Instance != null)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            ServerConnectionGuard.Install(this);
            gameObject.AddComponent<Project.Match3.Match3RecoveryCoordinator>();
            Volatile.Write(ref _localSessionEpoch, PlayerPrefs.GetInt(SessionEpochLocalPrefKey, 0));
            DeleteLegacyEmailPasswordSync();
            DontDestroyOnLoad(gameObject);
            Project.Friends.FriendsRaceInviteHost.Ensure();

            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate <= 0) Application.targetFrameRate = 60;
        }

        private async void Start()
        {
            _cts = new CancellationTokenSource();

            if (config == null)
                config = Resources.Load<NakamaConnectionConfig>("NakamaConnectionConfig");

            if (config == null)
            {
                Debug.LogError("NakamaConnectionConfig не найден. Создайте asset и положите в Resources.");
                _initialSetupFailed = true;
                return;
            }

            try
            {
                await ApplyAuthEndpointScopeAsync().ConfigureAwait(true);
                // Сразу затемняем UI, если похоже на гостя / post-wipe — иначе 3–5 с MainMenu с «—».
                var needEarlyOverlay = PlayerPrefs.GetInt(PrefForceEmailSetup, 0) != 0
                    || (!NakamaCredentialStore.UsesEmail && !NakamaCredentialStore.HasKnownEmail);
                if (needEarlyOverlay)
                    AuthSetupGate.EnsureBlockingOverlayVisible();

                // После wipe старой сборки claimed/stats могли остаться в PlayerPrefs — чистим до sync.
                if (PlayerPrefs.GetInt(PrefForceEmailSetup, 0) != 0)
                    AchievementProgressStorage.ClearAllLocalProgress();

                await CompleteInitialSetupAsync(_cts.Token);
                // ServerConnectionGuard sends the same presence/session heartbeat over
                // the actual game WebSocket, with a bounded response timeout.
            }
            catch (Exception e)
            {
                _initialSetupFailed = true;
                AuthSetupGate.HideBlockingOverlayIfAny();
                Debug.LogException(e);
            }
        }

        /// <summary>Retry the initial auth gate after a genuine connection failure, without opening duplicate forms.</summary>
        internal async Task CompleteInitialSetupAsync(CancellationToken ct)
        {
            if (_initialSetupRunning || _initialSetupCompleted && !EmailReauthenticationRequired) return;
            _initialSetupRunning = true;
            _initialSetupFailed = false;
            try
            {
                if (!EmailReauthenticationRequired)
                {
                    try
                    {
                        await EnsureConnectedAsync(ct);
                        await MaybeShowEmailSetupGateAsync(ct);
                    }
                    catch (EmailReauthenticationRequiredException) { }
                }

                if (EmailReauthenticationRequired)
                {
                    await AuthSetupGate.ShowAndWaitAsync(this, ct);
                    if (SceneManager.GetActiveScene().name == "DuelMatch3")
                        ExpeditionSceneTransition.Load("MainMenu"); // The cold recovery coordinator checks the new authentication lifetime.
                }
                _initialSetupCompleted = true;
                _ = AchievementCatalogService.RefreshOnLoginAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                _initialSetupFailed = true;
                await MainThreadDispatcher.RunAsync(AuthSetupGate.HideBlockingOverlayIfAny);
                throw;
            }
            finally { _initialSetupRunning = false; }
        }

        private void OnDestroy()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            try
            {
                if (Socket != null && Socket.IsConnected)
                    _ = Socket.CloseAsync();
            }
            catch
            {
                // ignored
            }

            if (Instance == this) Instance = null;
        }

        private void OnApplicationQuit()
        {
            try
            {
                if (Socket != null && Socket.IsConnected)
                    _ = Socket.CloseAsync();
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>Подключение к Nakama: единый Client, сессия (e-mail с диска или устройство), сокет.</summary>
        public Task EnsureConnectedAsync(CancellationToken ct) => EnsureConnectedAsync(ct, null);

        private async Task EnsureConnectedAsync(CancellationToken ct, ISession rejectedSession)
        {
            while (true)
            {
                await _ensureConnectedGate.WaitAsync(ct).ConfigureAwait(false);
                var cooldown = _socketBackoff.Remaining(ReconnectClock, AuthenticationGeneration);
                if (IsReady || cooldown <= 0 || EmailReauthenticationRequired || rejectedSession != null) break;
                // Waiting for the next permitted socket must not delay an explicit account change or logout.
                _ensureConnectedGate.Release();
                await Task.Delay(TimeSpan.FromSeconds(cooldown), ct).ConfigureAwait(false);
            }
            try
            {
                if (config == null)
                {
                    config = Resources.Load<NakamaConnectionConfig>("NakamaConnectionConfig");
                    if (config == null)
                        throw new InvalidOperationException("NakamaConnectionConfig не найден в Resources.");
                }

                await ApplyAuthEndpointScopeAsync().ConfigureAwait(false);
                if (EmailReauthenticationRequired) throw new EmailReauthenticationRequiredException();

                if (Client == null)
                {
                    Client = new Client(config.GetScheme(), config.host, config.port, config.serverKey);
                    Client.Timeout = 10;
                }

                if (rejectedSession != null && ReferenceEquals(rejectedSession, Session))
                    await RenewSessionAsync(ct).ConfigureAwait(false);
                else
                    await MaintainValidSessionAsync(ct).ConfigureAwait(false);

                try
                {
                    await ConnectCurrentSessionAsync(ct).ConfigureAwait(false);
                }
                catch (ApiResponseException e) when (e.StatusCode == 401)
                {
                    // A JWT from an older server key can be rejected before its local expiry time.
                    await RenewSessionAsync(ct).ConfigureAwait(false);
                    await ConnectCurrentSessionAsync(ct).ConfigureAwait(false);
                }
                await Project.Character.AccountGender.RefreshAsync(ct).ConfigureAwait(false);
            }
            catch (EmailReauthenticationRequiredException)
            {
                _emailReauthenticationRequired = true;
                Session = null;
                InvalidateGameplaySocket(Socket);
                throw;
            }
            finally
            {
                _ensureConnectedGate.Release();
            }
        }

        private async Task ConnectCurrentSessionAsync(CancellationToken ct)
        {
            var session = Session ?? throw new InvalidOperationException("Не удалось получить сессию Nakama.");
            if (IsReady && string.Equals(_socketBoundAuthToken, session.AuthToken, StringComparison.Ordinal)) return;

            ct.ThrowIfCancellationRequested();
            InvalidateGameplaySocket(Socket);
            var closing = Volatile.Read(ref _closingGameplaySocket);
            if (!closing.IsCompleted) await Task.WhenAny(closing, Task.Delay(2000, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await ClaimEmailSessionOwnershipAsync(ct).ConfigureAwait(false);
            await SyncSessionEpochFromServerAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var socket = CreateAndWireSocket();
            try
            {
                await socket.ConnectAsync(session, appearOnline: true, connectTimeout: 10).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!socket.IsConnected) throw new InvalidOperationException("Не удалось подключить игровой сокет.");
                if (_gameEntry?.UserId != session.UserId)
                    _gameEntry = new GameEntry(session.UserId);
                Socket = socket;
                _socketBoundAuthToken = session.AuthToken;
            }
            catch (Exception error)
            {
                if (!ct.IsCancellationRequested && error is not ApiResponseException { StatusCode: 401 or 403 })
                    DelayGameplayReconnect();
                _ = CloseStaleGameplaySocketAsync(socket);
                throw;
            }
        }

        /// <summary>Привязать e-mail к текущему user_id и войти по паролю.</summary>
        public async Task LinkEmailAsync(string email, string password, CancellationToken ct, bool? female = null)
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (Session == null || Client == null)
                throw new InvalidOperationException("Нет активной сессии Nakama.");
            if (female.HasValue)
                await Project.Character.AccountGender.RegisterAsync(female.Value, ct).ConfigureAwait(false);
            await Client.LinkEmailAsync(Session, email, password, canceller: ct).ConfigureAwait(false);
            // A registered account uses email credentials for subsequent sign-ins.
            await LoginWithEmailAsync(email, password, create: false, ct, female: null, preserveGameEntry: true).ConfigureAwait(false);
        }

        /// <summary>Войти по e-mail и сохранить выданные токены.</summary>
        public Task LoginWithEmailAsync(string email, string password, bool create, CancellationToken ct, bool? female = null)
            => LoginWithEmailAsync(email, password, create, ct, female, preserveGameEntry: false);

        private async Task LoginWithEmailAsync(string email, string password, bool create, CancellationToken ct,
            bool? female, bool preserveGameEntry)
        {
            await _ensureConnectedGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (config == null)
                {
                    config = Resources.Load<NakamaConnectionConfig>("NakamaConnectionConfig");
                    if (config == null)
                        throw new InvalidOperationException("NakamaConnectionConfig не найден.");
                }

                await ApplyAuthEndpointScopeAsync().ConfigureAwait(false);
                Client ??= new Client(config.GetScheme(), config.host, config.port, config.serverKey) { Timeout = 10 };
                InvalidateGameplaySocket(Socket);

                var vars = create && female.HasValue
                    ? new Dictionary<string, string> { ["gender"] = female.Value ? "female" : "male" }
                    : null;
                var authenticated = await Client
                    .AuthenticateEmailAsync(email, password, username: null, create: create, vars: vars, canceller: ct)
                    .ConfigureAwait(false);
                await MainThreadDispatcher.RunAsync(() =>
                {
                    var authenticationGeneration = _ownershipClaim.BeginAuthentication();
                    PersistEmailSessionSync(authenticated);
                    PersistKnownLinkedEmailSync(email);
                    PlayerPrefs.DeleteKey(PrefForceEmailSetup);
                    PlayerPrefs.Save();
                    Session = authenticated;
                    var previousEntry = _gameEntry;
                    var previousEntryId = preserveGameEntry && previousEntry?.UserId == authenticated.UserId
                        ? previousEntry.Id
                        : null;
                    _gameEntry = new GameEntry(authenticated.UserId, previousEntryId);
                    // AuthenticateEmail already advances the authoritative ownership epoch.
                    _ownershipClaim.Acknowledge(authenticated.UserId, authenticationGeneration);
                }).ConfigureAwait(false);

                await ConnectCurrentSessionAsync(ct).ConfigureAwait(false);
                _emailReauthenticationRequired = false;
                await Project.Character.AccountGender.RefreshAsync(ct, force: true).ConfigureAwait(false);
            }
            finally
            {
                _ensureConnectedGate.Release();
            }
            _ = AchievementCatalogService.RefreshOnLoginAsync(ct);
        }

        /// <summary>Завершить серверную сессию и удалить локальные токены.</summary>
        public async Task LogoutAsync(CancellationToken ct)
        {
            await _ensureConnectedGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (config == null)
                    config = Resources.Load<NakamaConnectionConfig>("NakamaConnectionConfig");
                if (config == null)
                    throw new InvalidOperationException("NakamaConnectionConfig не найден.");

                await ApplyAuthEndpointScopeAsync().ConfigureAwait(false);
                var saved = await MainThreadDispatcher.RunAsync(NakamaCredentialStore.Snapshot).ConfigureAwait(false);
                var session = Session;
                if (session == null && !string.IsNullOrEmpty(saved.authToken))
                    session = TryRestoreSavedSession(saved.authToken, saved.refreshToken);
                if (session != null)
                {
                    Client ??= new Client(config.GetScheme(), config.host, config.port, config.serverKey) { Timeout = 10 };
                    try { await Client.SessionLogoutAsync(session, canceller: ct).ConfigureAwait(false); }
                    catch (ApiResponseException e) when (e.StatusCode == 401)
                    {
                        // Confirm an expired access token cannot still refresh before discarding it.
                        var refreshed = await TryRefreshSessionAsync(session, persist: false, ct).ConfigureAwait(false);
                        if (refreshed != null)
                            await Client.SessionLogoutAsync(refreshed, canceller: ct).ConfigureAwait(false);
                    }
                }
                _ownershipClaim.BeginAuthentication();
                await MainThreadDispatcher.RunAsync(ClearEmailTokenPrefsSync).ConfigureAwait(false);
                _emailReauthenticationRequired = saved.useEmail || !string.IsNullOrWhiteSpace(saved.knownEmail);
                Session = null;
                InvalidateGameplaySocket(Socket);
                _gameEntry = null;
            }
            finally
            {
                _ensureConnectedGate.Release();
            }
        }

        /// <summary>
        /// Удаляет прогресс игрока на сервере, чистит локальные prefs сессии
        /// и завершает приложение. DeviceID оставляем стабильным: после account_delete
        /// тот же device создаст новый пустой аккаунт (без плодения gen- id).
        /// Следующий запуск — обязателен e-mail.
        /// </summary>
        public async Task WipeAccountAndQuitAsync(CancellationToken ct)
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (Session == null || Client == null)
                throw new InvalidOperationException("Нет активной сессии Nakama.");

            var rpc = await Client.RpcAsync(Session, RpcAccountWipe, "{}", canceller: ct).ConfigureAwait(false);
            var payload = rpc?.Payload ?? "";
            if (payload.IndexOf("\"ok\":true", StringComparison.Ordinal) < 0 &&
                payload.IndexOf("\"ok\": true", StringComparison.Ordinal) < 0)
            {
                throw new InvalidOperationException("Сервер не подтвердил удаление аккаунта: " + payload);
            }

            await MainThreadDispatcher.RunAsync(() =>
            {
                ClearAllLocalAuthPrefsSync();
                // Не генерируем случайный gen-: иначе после очистки кэша снова native hex → второй аккаунт.
                // account_delete_id уже снял device с сервера; тот же DeviceID создаст новый user.
                PlayerPrefs.SetInt(PrefForceEmailSetup, 1);
                PlayerPrefs.Save();
            }).ConfigureAwait(false);

            try
            {
                if (Socket != null && Socket.IsConnected)
                    await Socket.CloseAsync();
            }
            catch
            {
                // ignored
            }

            Session = null;
            Socket = null;

            await MainThreadDispatcher.RunAsync(() =>
            {
#if UNITY_EDITOR
                EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Гейт регистрации: после wipe (флаг) или если на устройстве ещё не было успешного email-setup
        /// и у текущего аккаунта нет email.
        /// </summary>
        private async Task MaybeShowEmailSetupGateAsync(CancellationToken ct)
        {
            var force = await MainThreadDispatcher.RunAsync(() =>
                PlayerPrefs.GetInt(PrefForceEmailSetup, 0) != 0).ConfigureAwait(false);

            var hasEmail = false;
            try
            {
                hasEmail = await AccountHasLinkedEmailAsync(ct).ConfigureAwait(false);
            }
            catch (ApiResponseException e) when (IsRejectedSession(e))
            {
                try
                {
                    await RecoverSessionAfterRefreshFailureAsync(ct).ConfigureAwait(false);
                    hasEmail = await AccountHasLinkedEmailAsync(ct).ConfigureAwait(false);
                }
                catch (Exception e2)
                {
                    if (config != null && config.verboseLogging)
                        Debug.LogWarning("[Nakama] GetAccount (email gate) after recover: " + e2.Message);
                    throw;
                }
            }
            catch (Exception e)
            {
                if (config != null && config.verboseLogging)
                    Debug.LogWarning("[Nakama] GetAccount (email gate): " + e.Message);
                throw;
            }

            if (!force && hasEmail)
            {
                await MainThreadDispatcher.RunAsync(AuthSetupGate.HideBlockingOverlayIfAny).ConfigureAwait(false);
                return;
            }

            // У текущего аккаунта ещё нет e-mail, либо после wipe требуется новая регистрация.
            await AuthSetupGate.ShowAndWaitAsync(this, ct).ConfigureAwait(true);
        }

        private async Task<bool> AccountHasLinkedEmailAsync(CancellationToken ct)
        {
            if (Client == null || Session == null)
                return false;
            var acc = await Client.GetAccountAsync(Session, canceller: ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(acc?.Email))
                return true;
            // На всякий случай — Email иногда только в custom fields User.
            var user = acc?.User;
            if (user == null) return false;
            foreach (var p in user.GetType().GetProperties())
            {
                if (!string.Equals(p.Name, "Email", StringComparison.OrdinalIgnoreCase))
                    continue;
                var v = p.GetValue(user) as string;
                return !string.IsNullOrWhiteSpace(v);
            }
            return false;
        }

        private static void ClearAllLocalAuthPrefsSync()
        {
            Instance?._ownershipClaim.BeginAuthentication();
            Project.Match3.Match3LaunchContext.ClearRecoveredMatch();
            ClearAllEmailPersistenceSync();
            PlayerPrefs.DeleteKey(SessionEpochLocalPrefKey);
            Volatile.Write(ref _localSessionEpoch, 0);
            // Локальные claimed/stats достижений иначе переживают wipe и «горят» после нового аккаунта.
            AchievementProgressStorage.ClearAllLocalProgress();
            PlayerPrefs.Save();
        }

        private ISocket CreateAndWireSocket()
        {
            // WebSocketAdapter вместо WebSocketStdlibAdapter — меньше NRE в ReceiveAsync на Mono/Android.
            // useMainThread: false — без UnitySocket: его Create() делает new GameObject только с главного потока,
            // а EnsureConnectedAsync после await часто продолжается с thread pool.
            // События матча в проекте уже прокидываются в main thread через MainThreadDispatcher где нужно.
            // NewSocket hard-codes a ten-second response deadline in the SDK. Preserve the same adapters and logger
            // while allowing an outstanding heartbeat its full twelve seconds. HTTP retains its own timeout.
#if UNITY_WEBGL && !UNITY_EDITOR
            ISocketAdapter adapter = new JsWebSocketAdapter();
#else
            ISocketAdapter adapter = new WebSocketAdapter();
#endif
            var scheme = string.Equals(Client.Scheme, "http", StringComparison.OrdinalIgnoreCase) ? "ws" : "wss";
            var socket = new global::Nakama.Socket(scheme, Client.Host, Client.Port, adapter, ServerConnectionLease.ProbeTimeoutMilliseconds / 1000)
            {
                Logger = Client.Logger,
            };
            socket.Connected += () =>
            {
                if (config.verboseLogging) Debug.Log("[Nakama] Socket connected");
            };
            socket.Closed += reason =>
            {
                if (ReferenceEquals(Socket, socket)) DelayGameplayReconnect();
                if (config.verboseLogging) Debug.Log($"[Nakama] Socket closed: {reason}");
            };
            socket.ReceivedError += e =>
            {
                Debug.LogError($"[Nakama] Socket error: {e?.Message}");
            };
            socket.ReceivedNotification += notification => OnSocketReceivedNotification(socket, notification);
            return socket;
        }

        private void OnSocketReceivedNotification(ISocket socket, IApiNotification notification)
        {
            if (notification == null || !ReferenceEquals(Socket, socket)) return;

            if (notification.Code == -2 || notification.Code == -3) // Nakama friend request / acceptance.
            {
                MainThreadDispatcher.Enqueue(() =>
                {
                    if (ReferenceEquals(Socket, socket)) FriendshipChanged?.Invoke();
                });
                return;
            }

            if (notification.Code == NotificationCodeFriendsRaceInvite
                || notification.Code == NotificationCodeFriendsRaceUpdate)
            {
                Project.Friends.FriendsRaceInviteHost.Ensure()
                    .HandleNotification(notification.Code, notification.Content);
                return;
            }

            if (notification.Code != NotificationCodeSessionReplaced)
                return;
            var epoch = TryParseEpochFromNotificationContent(notification.Content);
            if (epoch < 0) return;
            MainThreadDispatcher.Enqueue(() =>
            {
                if (ReferenceEquals(Socket, socket)) ConsiderSessionReplacedIfEpochNewer(epoch);
            });
        }

        private static int TryParseEpochFromNotificationContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return -1;
            try
            {
                var parsed = JsonUtility.FromJson<SessionEpochNotifContent>(content);
                if (parsed == null) return -1;
                return parsed.session_epoch;
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>Сверяет эпоху с сервером до Connect сокета, чтобы не сработала ложная отсылка «вышли».</summary>
        private async Task SyncSessionEpochFromServerAsync(CancellationToken ct)
        {
            if (Session == null || Client == null) return;
            try
            {
                var rpc = await Client.RpcAsync(Session, RpcSessionEpochGet, "{}", canceller: ct).ConfigureAwait(false);
                var payload = rpc?.Payload;
                if (string.IsNullOrEmpty(payload)) return;
                var model = JsonUtility.FromJson<SessionEpochRpcResponse>(payload);
                if (model != null && model.ok)
                    await MainThreadDispatcher
                        .RunAsync(() => PersistLocalSessionEpochSync(model.session_epoch))
                        .ConfigureAwait(false);
            }
            catch (ApiResponseException e) when (e.StatusCode == 401) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // Сервер без duel_session.lua — тихо пропускаем.
            }
        }

        /// <summary>
        /// Захват single-device сессии при silent-входе (сохранённые email-токены / linked device).
        /// AuthenticateEmail уже бампит эпоху на сервере — здесь покрываем Restore/Refresh без повторного логина.
        /// </summary>
        private async Task ClaimEmailSessionOwnershipAsync(CancellationToken ct)
        {
            if (Session == null || Client == null) return;
            var session = Session;
            var generation = AuthenticationGeneration;
            if (!_ownershipClaim.NeedsClaim(session.UserId)) return;

            var shouldClaim = await MainThreadDispatcher.RunAsync(() =>
                    NakamaCredentialStore.HasKnownEmail)
                .ConfigureAwait(false);
            if (!shouldClaim)
                return;

            try
            {
                var rpc = await Client.RpcAsync(session, RpcSessionClaim, "{}", canceller: ct).ConfigureAwait(false);
                var payload = rpc?.Payload;
                if (string.IsNullOrEmpty(payload)) return;
                var model = JsonUtility.FromJson<SessionEpochRpcResponse>(payload);
                if (model != null && model.ok)
                {
                    if (!ReferenceEquals(session, Session) || generation != AuthenticationGeneration) return;
                    await MainThreadDispatcher
                        .RunAsync(() =>
                        {
                            if (ReferenceEquals(session, Session) && _ownershipClaim.Acknowledge(session.UserId, generation))
                                PersistLocalSessionEpochSync(model.session_epoch);
                        })
                        .ConfigureAwait(false);
                }
            }
            catch (ApiResponseException e) when (e.StatusCode == 401) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                // Старый сервер без RPC — не блокируем вход; kick тогда только через AuthenticateEmail.
                if (config != null && config.verboseLogging)
                    Debug.LogWarning("[Nakama] duel_session_claim: " + e.Message);
            }
        }

        private static void PersistLocalSessionEpochSync(int epoch)
        {
            var value = Mathf.Max(0, epoch);
            Volatile.Write(ref _localSessionEpoch, value);
            PlayerPrefs.SetInt(SessionEpochLocalPrefKey, value);
            PlayerPrefs.Save();
        }

        internal void AcceptGameplayPing(int serverEpoch)
        {
            if (_sessionReplacedFlowActive) return;
            if (!PlayerPrefs.HasKey(SessionEpochLocalPrefKey))
            {
                PersistLocalSessionEpochSync(serverEpoch);
                return;
            }
            var local = GetLocalSessionEpoch();
            if (serverEpoch > local) BeginSessionReplacedFlow();
            else if (serverEpoch < local) PersistLocalSessionEpochSync(serverEpoch);
        }

        private void ConsiderSessionReplacedIfEpochNewer(int serverEpoch)
        {
            if (_sessionReplacedFlowActive) return;
            if (!PlayerPrefs.HasKey(SessionEpochLocalPrefKey))
            {
                PersistLocalSessionEpochSync(serverEpoch);
                return;
            }

            var local = GetLocalSessionEpoch();
            if (serverEpoch > local) BeginSessionReplacedFlow();
        }

        private void BeginSessionReplacedFlow()
        {
            if (_sessionReplacedFlowActive) return;
            _ownershipClaim.BeginAuthentication();
            _sessionReplacedFlowActive = true;
            _skipOnlineHeartbeat = true;
            InvalidateGameplaySocket(Socket);

            SessionReplacedModal.Show(
                "Под вашим аккаунтом выполнили вход на другом устройстве.\n\n" +
                "Эта сессия больше не считается активной. Чтобы снова играть под этим аккаунтом, войдите по e-mail.\n\n" +
                "Нажмите «ОК», чтобы закрыть игру.",
                () => { _ = QuitAfterSessionReplacedAsync(); });
        }

        private async Task QuitAfterSessionReplacedAsync()
        {
            try
            {
                // Best-effort: close socket before quitting.
                if (Socket != null && Socket.IsConnected)
                {
                    try
                    {
                        await Socket.CloseAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                _sessionReplacedFlowActive = false;
                _skipOnlineHeartbeat = false;
            }

            await MainThreadDispatcher.RunAsync(QuitApplicationSync).ConfigureAwait(false);
        }

        private static void QuitApplicationSync()
        {
#if UNITY_EDITOR
            EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private async Task MaintainValidSessionAsync(CancellationToken ct)
        {
            if (Session == null)
                Session = await ResolveSessionAsync(ct).ConfigureAwait(false);
            else if (Session.HasExpired(DateTime.UtcNow.Add(SessionRefreshSkew)))
                await RenewSessionAsync(ct).ConfigureAwait(false);
        }

        private async Task RenewSessionAsync(CancellationToken ct)
        {
            var persist = await MainThreadDispatcher.RunAsync(() => NakamaCredentialStore.UsesEmail).ConfigureAwait(false);
            var refreshed = await TryRefreshSessionAsync(Session, persist, ct).ConfigureAwait(false);
            if (refreshed != null)
            {
                Session = refreshed;
                return;
            }

            // Ignore only a definitively expired/rejected credential; offline/timeouts keep the saved tokens.
            await MainThreadDispatcher.RunAsync(ClearEmailTokenPrefsSync).ConfigureAwait(false);
            InvalidateGameplaySocket(Socket);
            Session = null;
            Session = await ResolveSessionAsync(ct).ConfigureAwait(false);
        }

        private async Task<ISession> TryRefreshSessionAsync(ISession session, bool persist, CancellationToken ct)
        {
            if (session == null || string.IsNullOrEmpty(session.RefreshToken) || session.IsRefreshExpired)
                return null;
            var userId = session.UserId;
            try
            {
                var refreshed = await Client.SessionRefreshAsync(session, canceller: ct).ConfigureAwait(false);
                if (!string.Equals(userId, refreshed?.UserId, StringComparison.Ordinal))
                    throw new EmailReauthenticationRequiredException();
                if (persist)
                    await MainThreadDispatcher.RunAsync(() => PersistEmailSessionSync(refreshed)).ConfigureAwait(false);
                return refreshed;
            }
            catch (ApiResponseException e) when (IsRejectedSession(e))
            {
                return null;
            }
        }

        private async Task<ISession> ResolveSessionAsync(CancellationToken ct)
        {
            var saved = await MainThreadDispatcher.RunAsync(NakamaCredentialStore.Snapshot).ConfigureAwait(false);
            var useEmail = saved.useEmail || !string.IsNullOrWhiteSpace(saved.knownEmail);
            var expectedUserId = saved.userId;

            if (useEmail)
            {
                var restored = string.IsNullOrEmpty(saved.authToken)
                    ? null : TryRestoreSavedSession(saved.authToken, saved.refreshToken);
                if (restored != null)
                {
                    if (string.IsNullOrEmpty(expectedUserId))
                    {
                        // Remember the linked account before discarding an expired JWT from an older client.
                        expectedUserId = restored.UserId;
                        await MainThreadDispatcher.RunAsync(() => NakamaCredentialStore.SetUserId(restored.UserId))
                            .ConfigureAwait(false);
                    }
                    if (!string.Equals(restored.UserId, expectedUserId, StringComparison.Ordinal))
                        throw new EmailReauthenticationRequiredException();
                    if (!restored.HasExpired(DateTime.UtcNow.Add(SessionRefreshSkew)))
                        return restored;
                    var refreshed = await TryRefreshSessionAsync(restored, persist: true, ct).ConfigureAwait(false);
                    if (refreshed != null) return refreshed;
                }
                await MainThreadDispatcher.RunAsync(ClearEmailTokenPrefsSync).ConfigureAwait(false);
                throw new EmailReauthenticationRequiredException();
            }

            var (deviceId, canCreate) = await MainThreadDispatcher.RunAsync(() =>
                (GetDeviceId(), saved.deviceRegistrationPending || string.IsNullOrWhiteSpace(saved.deviceId) ||
                    PlayerPrefs.GetInt(PrefForceEmailSetup, 0) != 0)).ConfigureAwait(false);
            try
            {
                var device = await AuthenticateDeviceWithGeneratedUsernameAsync(deviceId, create: canCreate, ct).ConfigureAwait(false);
                if (device == null || !string.IsNullOrEmpty(expectedUserId) && expectedUserId != device.UserId)
                    throw new EmailReauthenticationRequiredException();
                await MainThreadDispatcher.RunAsync(() => NakamaCredentialStore.ConfirmDeviceSession(deviceId, device.UserId))
                    .ConfigureAwait(false);
                return device;
            }
            catch (ApiResponseException e) when (!canCreate && e.StatusCode == 404 ||
                e.StatusCode == 401 && e.Message.IndexOf("session_reauthentication_required", StringComparison.Ordinal) >= 0)
            {
                // Older installations may still have a device linked before
                // this protection, even without a local record of its email.
                throw new EmailReauthenticationRequiredException();
            }
        }

        /// <summary>Восстановить соединение или запросить новый вход после отказа refresh.</summary>
        public Task RecoverSessionAfterRefreshFailureAsync(CancellationToken ct)
            => EnsureConnectedAsync(ct, Session);

        private static bool IsRejectedSession(ApiResponseException error)
            => error.StatusCode == 401 || error.StatusCode == 404;

        private static ISession TryRestoreSavedSession(string auth, string refresh)
        {
            try
            {
                var session = global::Nakama.Session.Restore(auth, refresh);
                if (session == null || string.IsNullOrEmpty(session.UserId)) return null;
                _ = session.IsExpired;
                _ = session.IsRefreshExpired;
                return session;
            }
            catch (Exception error) when (error is ArgumentException or FormatException or IndexOutOfRangeException or
                                          OverflowException or InvalidCastException or KeyNotFoundException or NullReferenceException)
            {
                // An unreadable refresh token must not discard the account ID from an otherwise readable JWT.
                return string.IsNullOrEmpty(refresh) ? null : TryRestoreSavedSession(auth, null);
            }
        }

        private sealed class EmailReauthenticationRequiredException : InvalidOperationException
        {
            public EmailReauthenticationRequiredException() : base("Войдите в свой аккаунт по e-mail.") { }
        }

        private async Task<ISession> AuthenticateDeviceWithGeneratedUsernameAsync(string deviceId, bool create, CancellationToken ct)
        {
            const int maxAttempts = 6;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                var username = CreatePlayerUsername();
                try
                {
                    return await Client.AuthenticateDeviceAsync(
                        deviceId,
                        username: username,
                        create: create,
                        canceller: ct).ConfigureAwait(false);
                }
                catch (ApiResponseException ex) when (ex.StatusCode == 409 && attempt < maxAttempts - 1)
                {
                    // Rare username collision, regenerate and retry.
                }
            }

            // Final attempt: surface any server error to caller.
            return await Client.AuthenticateDeviceAsync(
                deviceId,
                username: CreatePlayerUsername(),
                create: create,
                canceller: ct).ConfigureAwait(false);
        }

        private static string CreatePlayerUsername()
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var chars = new char[PlayerUsernameSuffixLength];
            for (var i = 0; i < chars.Length; i++)
                chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];

            var suffix = new string(chars);
            var username = PlayerUsernamePrefix + suffix;
            return username.Length <= PlayerUsernameMaxLength
                ? username
                : username.Substring(0, PlayerUsernameMaxLength);
        }

        /// <summary>
        /// Device auth is a credential: preserve legacy IDs in the vault before deleting plaintext.
        /// </summary>
        private static string GetDeviceId()
        {
#if UNITY_EDITOR
            var profileKey = GetDevelopmentProfileKey();
#else
            var profileKey = "";
#endif
            return NakamaCredentialStore.GetDeviceId(profileKey);
        }

        private static string GetDevelopmentProfileKey()
        {
            var src = Application.dataPath ?? "unknown_path";
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(src));
            var sb = new StringBuilder(12);
            for (var i = 0; i < 6; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        private static void PersistEmailSessionSync(ISession s)
        {
            if (s == null || string.IsNullOrEmpty(s.AuthToken)) return;
            NakamaCredentialStore.PersistSession(s.AuthToken, s.RefreshToken, s.UserId);
        }

        private static void PersistKnownLinkedEmailSync(string email)
        {
            NakamaCredentialStore.SetKnownEmail(email);
        }

        private static void DeleteLegacyEmailPasswordSync()
        {
            if (!PlayerPrefs.HasKey(PrefSavedEmailPassword)) return;
            PlayerPrefs.DeleteKey(PrefSavedEmailPassword);
            PlayerPrefs.Save();
        }

        private async Task ApplyAuthEndpointScopeAsync()
        {
            var changed = await MainThreadDispatcher.RunAsync(() =>
                PrepareAuthEndpointScopeSync(config.GetScheme(), config.host, config.port)).ConfigureAwait(false);
            if (!changed) return;

            _ownershipClaim.BeginAuthentication();
            _emailReauthenticationRequired = false;
            Session = null;
            Client = null;
            _socketBoundAuthToken = null;
            _gameEntry = null;
            if (Socket != null)
            {
                try
                {
                    if (Socket.IsConnected)
                        await Socket.CloseAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Старое соединение не должно мешать входу на новый endpoint.
                }
                finally
                {
                    Socket = null;
                }
            }
        }

        private static bool PrepareAuthEndpointScopeSync(string scheme, string host, int port)
        {
            var normalizedHost = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            var endpoint = (scheme ?? "").Trim().ToLowerInvariant() + "://" + normalizedHost + ":"
                + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
#if UNITY_EDITOR
            var profile = GetDevelopmentProfileKey();
#else
            var profile = "";
#endif
            var changed = NakamaCredentialStore.Prepare(endpoint, profile);
            if (changed)
            {
                PlayerPrefs.DeleteKey(SessionEpochLocalPrefKey);
                Volatile.Write(ref _localSessionEpoch, 0);
                PlayerPrefs.Save();
            }
            return changed;
        }

        /// <summary>Только JWT/refresh. Режим email-аккаунта сохраняем для linked device fallback.</summary>
        private static void ClearEmailTokenPrefsSync()
        {
            NakamaCredentialStore.ClearTokens();
        }

        /// <summary>Полный сброс локального email-входа (Logout / Wipe).</summary>
        private static void ClearAllEmailPersistenceSync()
        {
            NakamaCredentialStore.ClearEmail();
        }

    }
}
