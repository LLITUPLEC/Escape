using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using Project.Utils;
using RuStore.AppUpdate;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.UI
{
    public sealed class EscapeApplicationUpdates : MonoBehaviour, IInstallStateUpdateListener
    {
        private const string Website = "https://prokrust-play.ru/escape/";
        private const string RuStorePackage = "ru.vk.store";
        private const float CheckIntervalSeconds = 15 * 60;
        private const float StoreTimeoutSeconds = 8;

        private readonly HashSet<string> _handledOffers = new();
        private InstalledApplication _installed;
        private RuStoreAppUpdateManager _store;
        private UpdateOffer _offer;
        private GameObject _notice;
        private double _nextCheck;
        private bool _startingDownload;
        private bool _listening;
        private long _storeVersion;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Application.platform != RuntimePlatform.Android) return;
            var host = new GameObject(nameof(EscapeApplicationUpdates));
            DontDestroyOnLoad(host);
            host.AddComponent<EscapeApplicationUpdates>();
        }

        private IEnumerator Start()
        {
            _installed = ReadInstalledApplication();
            while (true)
            {
                if (CanShowNotice() && !_startingDownload && Time.realtimeSinceStartupAsDouble >= _nextCheck)
                {
                    _nextCheck = Time.realtimeSinceStartupAsDouble + CheckIntervalSeconds;
                    yield return CheckForUpdate();
                }
                if (_notice == null && _offer != null && CanShowNotice() && !_handledOffers.Contains(_offer.Key))
                    ShowNotice(_offer);
                yield return new WaitForSecondsRealtime(1);
            }
        }

        private static bool CanShowNotice() =>
            Application.isFocused && SceneManager.GetActiveScene().name == "MainMenu";

        private IEnumerator CheckForUpdate()
        {
            if (_installed == null) yield break;
            var channel = GetUpdateChannel(_installed.Installer, _installed.AndroidApiLevel, _installed.SignerSha256);
            if (channel == UpdateChannel.RuStore)
            {
                yield return QueryRuStore(OfferRuStoreUpdate);
            }
            else if (channel == UpdateChannel.Website)
            {
                using var request = UnityWebRequest.Get(Website + "release.json");
                request.timeout = 5;
                request.redirectLimit = 0;
                yield return request.SendWebRequest();
                var release = request.result == UnityWebRequest.Result.Success
                    ? ReadWebsiteRelease(request.downloadHandler.text, Application.identifier, _installed.SignerSha256) : null;
                _offer = release != null && release.IsNewerThan(_installed.VersionCode, Application.version)
                    ? new UpdateOffer("website:" + release.version, $"Версия {release.version} доступна на сайте игры.",
                        "Скачать", () => Application.OpenURL(Website))
                    : null;
            }
        }

        internal static UpdateChannel GetUpdateChannel(string installer, int apiLevel, string signerSha256)
        {
            if (installer == RuStorePackage) return apiLevel >= 26 ? UpdateChannel.RuStore : UpdateChannel.None;
            return signerSha256?.Length == 64 ? UpdateChannel.Website : UpdateChannel.None;
        }

        private IEnumerator QueryRuStore(Action<AppUpdateInfo> onResult)
        {
            AppUpdateInfo info = null;
            var completed = false;
            try
            {
                _store ??= RuStoreAppUpdateManager.Instance;
                if (!_store.IsInitialized && !_store.Init()) yield break;
                _store.GetAppUpdateInfo(_ => completed = true, result =>
                {
                    info = result;
                    completed = true;
                });
            }
            catch (AndroidJavaException e)
            {
                Debug.LogWarning("[AppUpdate] RuStore unavailable: " + e.GetType().Name);
                yield break;
            }

            var deadline = Time.realtimeSinceStartupAsDouble + StoreTimeoutSeconds;
            while (!completed && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            if (completed && info != null) onResult(info);
        }

        private void OfferRuStoreUpdate(AppUpdateInfo info)
        {
            _storeVersion = info.availableVersionCode;
            switch (GetStoreUpdateAction(info, _installed.VersionCode))
            {
                case StoreUpdateAction.Download:
                    _offer = new UpdateOffer($"rustore:download:{_storeVersion}", "Новая версия игры доступна в RuStore.",
                        "Скачать", () => StartCoroutine(StartRuStoreDownload()));
                    break;
                case StoreUpdateAction.Install:
                    OfferRuStoreInstallation();
                    break;
                default:
                    _offer = null;
                    break;
            }
        }

        private IEnumerator StartRuStoreDownload()
        {
            _startingDownload = true;
            // The SDK consumes the cached AppUpdateInfo on each attempt.
            yield return QueryRuStore(info =>
            {
                var action = GetStoreUpdateAction(info, _installed.VersionCode);
                if (action == StoreUpdateAction.Install)
                {
                    _storeVersion = info.availableVersionCode;
                    OfferRuStoreInstallation();
                }
                else if (action == StoreUpdateAction.Download && CanShowNotice())
                {
                    _storeVersion = info.availableVersionCode;
                    try
                    {
                        if (!_listening)
                        {
                            _store.RegisterListener(this);
                            _listening = true;
                        }
                        _store.StartUpdateFlow(UpdateType.FLEXIBLE, _ => { }, _ => { });
                    }
                    catch (AndroidJavaException e)
                    {
                        Debug.LogWarning("[AppUpdate] Could not open RuStore: " + e.GetType().Name);
                    }
                }
            });
            _startingDownload = false;
        }

        public void OnStateUpdated(InstallState state)
        {
            if (state?.installStatus != InstallState.InstallStatus.DOWNLOADED) return;
            MainThreadDispatcher.Enqueue(() =>
            {
                if (this != null) OfferRuStoreInstallation();
            });
        }

        private void OfferRuStoreInstallation()
        {
            _offer = new UpdateOffer($"rustore:install:{_storeVersion}", "Обновление скачано и готово к установке.",
                "Установить", () =>
                {
                    try { _store.CompleteUpdate(UpdateType.FLEXIBLE, _ => { }); }
                    catch (AndroidJavaException e) { Debug.LogWarning("[AppUpdate] Could not install from RuStore: " + e.GetType().Name); }
                });
        }

        private void OnDestroy()
        {
            if (_listening) _store.UnregisterListener(this);
            if (_notice != null) Destroy(_notice);
        }

        private void ShowNotice(UpdateOffer offer)
        {
            var notice = new GameObject("EscapeUpdateNotice", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            SceneManager.MoveGameObjectToScene(notice, SceneManager.GetActiveScene());
            _notice = notice;
            var canvas = notice.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 260;
            var scaler = notice.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0.5f;
            ExpeditionUi.Fill(notice.transform, "Dim", 0, 0, 1, 1, new Color(0, 0, 0, .65f)).raycastTarget = true;
            var safeArea = ExpeditionUi.Rect(notice.transform, "SafeArea", 0, 0, 1, 1);
            safeArea.gameObject.AddComponent<ExpeditionSafeArea>();
            var panel = ExpeditionUi.Panel(safeArea, "Update", .075f, .365f, .925f, .635f);
            ExpeditionUi.Text(panel.transform, "Title", "Обновление игры", 43, .07f, .76f, .93f, .94f);
            ExpeditionUi.Text(panel.transform, "Description", offer.Message, 33, .07f, .37f, .93f, .75f).richText = false;
            ExpeditionUi.Button(panel.transform, "Later", "Позже", .07f, .10f, .47f, .31f, () => HandleOffer(offer, false), size: 34);
            ExpeditionUi.Button(panel.transform, "Update", offer.Button, .53f, .10f, .93f, .31f, () => HandleOffer(offer, true), true, 34);
        }

        private void HandleOffer(UpdateOffer offer, bool accept)
        {
            if (!_handledOffers.Add(offer.Key)) return;
            Destroy(_notice);
            if (accept) offer.Apply();
        }

        internal static WebsiteRelease ReadWebsiteRelease(string json, string packageId, string signerSha256)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(packageId) || signerSha256?.Length != 64) return null;
            WebsiteRelease release;
            try { release = JsonUtility.FromJson<WebsiteRelease>(json); }
            catch (ArgumentException) { return null; }
            return release != null && release.signature_verified && release.version_code >= 0 &&
                   string.Equals(release.package_id, packageId, StringComparison.Ordinal) &&
                   string.Equals(release.signer_sha256, signerSha256, StringComparison.OrdinalIgnoreCase) &&
                   Version.TryParse(release.version, out _) ? release : null;
        }

        internal static StoreUpdateAction GetStoreUpdateAction(AppUpdateInfo info, long installedCode)
        {
            if (info == null || info.availableVersionCode <= installedCode) return StoreUpdateAction.None;
            if (info.installStatus == AppUpdateInfo.InstallStatus.DOWNLOADED) return StoreUpdateAction.Install;
            if (info.updateAvailability != AppUpdateInfo.UpdateAvailability.UPDATE_AVAILABLE) return StoreUpdateAction.None;
            return info.installStatus is AppUpdateInfo.InstallStatus.DOWNLOADING or AppUpdateInfo.InstallStatus.INSTALLING
                or AppUpdateInfo.InstallStatus.PENDING ? StoreUpdateAction.None : StoreUpdateAction.Download;
        }

        private static InstalledApplication ReadInstalledApplication()
        {
            try
            {
                using var version = new AndroidJavaClass("android.os.Build$VERSION");
                var apiLevel = version.GetStatic<int>("SDK_INT");
                using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
                using var manager = activity.Call<AndroidJavaObject>("getPackageManager");
                var packageId = activity.Call<string>("getPackageName");
                using var info = manager.Call<AndroidJavaObject>("getPackageInfo", packageId, apiLevel >= 28 ? 0x08000000 : 0x40);
                var code = apiLevel >= 28 ? info.Call<long>("getLongVersionCode") : info.Get<int>("versionCode");
                string installer;
                if (apiLevel >= 30)
                {
                    using var source = manager.Call<AndroidJavaObject>("getInstallSourceInfo", packageId);
                    installer = source.Call<string>("getInstallingPackageName");
                }
                else installer = manager.Call<string>("getInstallerPackageName", packageId);
                return new InstalledApplication(apiLevel, code, installer, ReadSigner(info, apiLevel));
            }
            catch (AndroidJavaException e)
            {
                Debug.LogWarning("[AppUpdate] Could not identify the installed APK: " + e.GetType().Name);
                return null;
            }
        }

        private static string ReadSigner(AndroidJavaObject info, int apiLevel)
        {
            using var signingInfo = apiLevel >= 28 ? info.Get<AndroidJavaObject>("signingInfo") : null;
            var signers = apiLevel >= 28 ? signingInfo?.Call<AndroidJavaObject[]>("getApkContentsSigners")
                : info.Get<AndroidJavaObject[]>("signatures");
            if (signers == null) return null;
            try
            {
                if (signers.Length != 1) return null;
                var bytes = signers[0].Call<sbyte[]>("toByteArray");
                var certificate = new byte[bytes.Length];
                Buffer.BlockCopy(bytes, 0, certificate, 0, bytes.Length);
                using var sha256 = SHA256.Create();
                return BitConverter.ToString(sha256.ComputeHash(certificate)).Replace("-", "").ToLowerInvariant();
            }
            finally
            {
                foreach (var signer in signers) signer?.Dispose();
            }
        }

        internal enum UpdateChannel { None, Website, RuStore }
        internal enum StoreUpdateAction { None, Download, Install }

        [Serializable]
        internal sealed class WebsiteRelease
        {
            public string version;
            public long version_code;
            public string package_id;
            public string signer_sha256;
            public bool signature_verified;

            public bool IsNewerThan(long installedCode, string installedVersion) =>
                version_code > 0 && installedCode > 0 ? version_code > installedCode
                    : Version.TryParse(version, out var candidate) && Version.TryParse(installedVersion, out var current) && candidate > current;
        }

        private sealed class InstalledApplication
        {
            public int AndroidApiLevel { get; }
            public long VersionCode { get; }
            public string Installer { get; }
            public string SignerSha256 { get; }

            public InstalledApplication(int androidApiLevel, long versionCode, string installer, string signerSha256) =>
                (AndroidApiLevel, VersionCode, Installer, SignerSha256) = (androidApiLevel, versionCode, installer, signerSha256);
        }

        private sealed class UpdateOffer
        {
            public string Key { get; }
            public string Message { get; }
            public string Button { get; }
            public Action Apply { get; }

            public UpdateOffer(string key, string message, string button, Action apply) =>
                (Key, Message, Button, Apply) = (key, message, button, apply);
        }
    }
}
