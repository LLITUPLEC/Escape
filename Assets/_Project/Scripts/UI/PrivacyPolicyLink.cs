using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    internal static class PrivacyPolicyLink
    {
        internal const string ButtonName = "PrivacyPolicyButton";
        private const string Url = "https://prokrust-play.ru/escape/privacy/";

        internal static Button AddButton(Transform parent, float left, float bottom, float right, float top)
        {
            return ExpeditionUi.Button(parent, ButtonName, "Политика конфиденциальности",
                left, bottom, right, top, () => Application.OpenURL(Url), size: 26);
        }
    }
}
