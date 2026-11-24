using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Audio
{
    /// <summary>Sound and music controls on the shelter's device console.</summary>
    [DisallowMultipleComponent]
    public sealed class AudioSettingsBlock : MonoBehaviour
    {
        private RectTransform _root;
        private readonly Toggle[] _toggles = new Toggle[2];
        private readonly TMP_Text[] _states = new TMP_Text[2];
        public void Build(RectTransform parent)
        {
            if (_root != null) { Refresh(); return; }
            _root = ExpeditionShelterSurface.Inset(parent, "ExpeditionAudioSettings", new Color32(15, 31, 32, 255), .045f, .344f, .955f, .744f);
            if (Application.isPlaying) _root.gameObject.AddComponent<ExpeditionPanelArrival>();
            var caption = ExpeditionUi.Text(_root, "AudioCaption", "ЗВУК И МУЗЫКА", 29, .055f, .824f, .945f, .954f);
            caption.color = ExpeditionTheme.Amber; caption.margin = Vector4.zero;
            caption.enableAutoSizing = true; caption.fontSizeMin = 21; caption.fontSizeMax = 29;
            caption.textWrappingMode = TextWrappingModes.NoWrap;
            var labels = new[] { "Звуки", "Фоновая музыка" };
            var names = new[] { "SoundToggle", "MusicToggle" };
            for (var i = 0; i < _toggles.Length; i++)
            {
                var index = i;
                var y = .478f - i * .319f;
                var row = ExpeditionShelterSurface.Inset(_root, names[i], new Color32(24, 26, 23, 255), .052f, y, .948f, y + .255f);
                var surface = row.GetComponent<Image>();
                surface.raycastTarget = true;
                var toggle = row.gameObject.AddComponent<Toggle>(); toggle.targetGraphic = surface;
                var label = ExpeditionUi.Text(row, "Label", labels[i], 33, .045f, .06f, .67f, .94f);
                label.enableAutoSizing = true; label.fontSizeMin = 23; label.fontSizeMax = 33; label.textWrappingMode = TextWrappingModes.NoWrap; label.margin = Vector4.zero;
                var socket = ExpeditionUi.Rect(row, "SignalSocket", .875f, .14f, .972f, .86f).gameObject.AddComponent<ExpeditionCircleGraphic>();
                socket.color = ExpeditionShelterSurface.Brass;
                socket.raycastTarget = false;
                var glass = ExpeditionUi.Rect(socket.transform, "Glass", .12f, .12f, .88f, .88f).gameObject.AddComponent<ExpeditionCircleGraphic>();
                glass.color = new Color32(70, 40, 26, 255);
                glass.raycastTarget = false;
                var lamp = ExpeditionUi.Rect(socket.transform, "Filament", .18f, .18f, .82f, .82f).gameObject.AddComponent<ExpeditionCircleGraphic>();
                lamp.color = ExpeditionTheme.Amber;
                lamp.raycastTarget = false;
                toggle.graphic = lamp;
                _states[i] = ExpeditionUi.Text(row, "State", "", 24, .67f, .05f, .865f, .95f, TextAlignmentOptions.Center);
                _states[i].color = ExpeditionTheme.Muted; _states[i].margin = Vector4.zero;
                _states[i].enableAutoSizing = true; _states[i].fontSizeMin = 16; _states[i].fontSizeMax = 24;
                _states[i].textWrappingMode = TextWrappingModes.NoWrap;
                toggle.onValueChanged.AddListener(value => Set(index, value));
                _toggles[i] = toggle;
            }
            Refresh();
        }

        private static void Set(int index, bool value)
        {
            if (index == 0) AudioPreferences.SetSoundEnabled(value);
            else AudioPreferences.SetMusicEnabled(value);
            ExpeditionAudio.Play(ExpeditionCue.UiClick);
        }
        private void OnEnable() { AudioPreferences.Changed += Refresh; Refresh(); }
        private void OnDisable() { AudioPreferences.Changed -= Refresh; }
        private void Refresh()
        {
            if (_root == null) return;
            var values = new[] { AudioPreferences.SoundEnabled, AudioPreferences.MusicEnabled };
            var available = new[] { true, AudioPreferences.MusicAvailable };
            for (var i = 0; i < _toggles.Length; i++)
            {
                _toggles[i].interactable = available[i];
                _toggles[i].SetIsOnWithoutNotify(values[i]);
                _states[i].text = available[i] ? (values[i] ? "Вкл" : "Выкл") : "Недоступно";
                _states[i].color = values[i] ? ExpeditionTheme.Amber : ExpeditionTheme.Muted;
            }
        }
    }
}
