using UnityEngine;

namespace Project.UI
{
    public static class ExpeditionMotionPreferences
    {
        public static bool Reduced { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            Application.focusChanged -= RefreshOnFocus;
            Application.focusChanged += RefreshOnFocus;
            RefreshOnFocus(true);
        }

        private static void RefreshOnFocus(bool focused)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!focused) return;
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var resolver = activity.Call<AndroidJavaObject>("getContentResolver");
                using var settings = new AndroidJavaClass("android.provider.Settings$Global");
                Reduced = settings.CallStatic<float>("getFloat", resolver, "animator_duration_scale", 1f) <= 0f;
            }
            catch (AndroidJavaException)
            {
                // Some devices restrict access to global preferences. Keep the last successful reading.
            }
#endif
        }
    }
}
