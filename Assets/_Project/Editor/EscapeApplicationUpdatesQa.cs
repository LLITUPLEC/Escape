using System;
using System.IO;
using System.Reflection;
using Project.UI;
using RuStore.AppUpdate;
using UnityEngine;

namespace Project.Editor
{
    public static class EscapeApplicationUpdatesQa
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

        public static void RunBatch()
        {
            var updater = typeof(EscapeApplicationUpdates);
            var readRelease = updater.GetMethod("ReadWebsiteRelease", Static);
            var storeAction = updater.GetMethod("GetStoreUpdateAction", Static);
            var updateChannel = updater.GetMethod("GetUpdateChannel", Static);
            const string package = "com.prokrust.escape";
            var websiteSigner = new string('a', 64);
            var storeSigner = new string('b', 64);
            var count = 0;

            void Check(bool pass, string description)
            {
                if (!pass) throw new InvalidOperationException(description);
                count++;
                Debug.Log("PASS " + description);
            }

            object GetRelease(string json, string signer) => readRelease.Invoke(null, new object[] { json, package, signer });
            bool Newer(object release, long code, string version) => release != null &&
                (bool)release.GetType().GetMethod("IsNewerThan").Invoke(release, new object[] { code, version });
            string GetStoreAction(AppUpdateInfo info, long code) =>
                storeAction.Invoke(null, new object[] { info, code }).ToString();
            string Channel(string installer, int apiLevel, string signer) =>
                updateChannel.Invoke(null, new object[] { installer, apiLevel, signer }).ToString();

            Check(Channel("ru.vk.store", 26, storeSigner) == "RuStore", "RuStore installations use the native SDK on Android 8 and newer");
            Check(Channel("ru.vk.store", 25, storeSigner) == "None", "RuStore installations on older Android receive no website fallback");
            Check(Channel("com.android.packageinstaller", 36, websiteSigner) == "Website" &&
                  Channel(null, 36, websiteSigner) == "Website", "Non-RuStore installations use only website metadata");
            Check(Channel("com.android.packageinstaller", 36, null) == "None", "Non-RuStore installations with no verified signer receive no native fallback");

            var verified = "{\"signature_verified\":true,\"version\":\"0.3.39\",\"version_code\":41,\"package_id\":\"" +
                           package + "\",\"signer_sha256\":\"" + websiteSigner + "\"}";
            var website = GetRelease(verified, websiteSigner.ToUpperInvariant());
            Check(Newer(website, 40, "0.3.38"), "Matching website signer and newer version code produce an update");
            Check(!Newer(website, 41, "0.3.38") && !Newer(website, 42, "0.3.38"), "Same and older APK codes are skipped");
            Check(GetRelease(verified, storeSigner) == null, "A separate RuStore signer cannot receive the website APK offer");
            Check(GetRelease(verified.Replace(package, "com.prokrust.other"), websiteSigner) == null, "Different package IDs are skipped");
            Check(GetRelease(verified.Replace("true", "false"), websiteSigner) == null, "An unverified manifest is skipped");
            Check(GetRelease("{\"version\":\"0.3.39\"}", websiteSigner) == null, "An older manifest with no proof of signer stays silent");
            Check(GetRelease("<html>", websiteSigner) == null, "Malformed release responses stay silent");
            var signedWithoutCode = GetRelease(verified.Replace("\"version_code\":41,", ""), websiteSigner);
            Check(Newer(signedWithoutCode, 40, "0.3.9") && !Newer(signedWithoutCode, 40, "0.3.39"),
                "A verified identity with no Android code falls back to numeric version comparison");

            var ruStore = new AppUpdateInfo
            {
                updateAvailability = AppUpdateInfo.UpdateAvailability.UPDATE_AVAILABLE,
                availableVersionCode = 41
            };
            Check(GetStoreAction(ruStore, 40) == "Download", "A newer RuStore offer provides a download action");
            Check(GetStoreAction(ruStore, 41) == "None", "A current RuStore installation provides no offer");
            ruStore.installStatus = AppUpdateInfo.InstallStatus.DOWNLOADING;
            Check(GetStoreAction(ruStore, 40) == "None", "An active download provides no duplicate download action");
            ruStore.updateAvailability = AppUpdateInfo.UpdateAvailability.DEVELOPER_TRIGGERED_UPDATE_IN_PROGRESS;
            ruStore.installStatus = AppUpdateInfo.InstallStatus.DOWNLOADED;
            Check(GetStoreAction(ruStore, 40) == "Install", "A completed download provides an install action");

            const string directory = ".cache/qa/rustore-updates";
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "unity-policy-report.json"), $"{{\"passed\":true,\"checks\":{count}}}");
        }
    }
}
