using System;
using UnityEngine;

namespace Project.Audio
{
    /// <summary>Local listening preferences.</summary>
    public static class AudioPreferences
    {
        public const string SoundKey = "escape.audio.sound.enabled";
        public const string MusicKey = "escape.audio.music.enabled";
        public static bool MusicAvailable => false;
        private static bool _loaded, _sound, _music;
        public static event Action Changed;
        public static bool SoundEnabled { get { Load(); return _sound; } }
        public static bool MusicEnabled { get { Load(); return MusicAvailable && _music; } }

        public static void SetSoundEnabled(bool value) { Load(); if (_sound == value) return; _sound = value; Save(SoundKey, value); }
        public static void SetMusicEnabled(bool value) { Load(); if (!MusicAvailable || _music == value) return; _music = value; Save(MusicKey, value); }
        private static void Load()
        {
            if (_loaded) return;
            _sound = PlayerPrefs.GetInt(SoundKey, 1) != 0;
            _music = PlayerPrefs.GetInt(MusicKey, 1) != 0;
            _loaded = true;
        }
        private static void Save(string key, bool value) { PlayerPrefs.SetInt(key, value ? 1 : 0); PlayerPrefs.Save(); Changed?.Invoke(); }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _loaded = false;
            Changed = null;
        }
    }
}
