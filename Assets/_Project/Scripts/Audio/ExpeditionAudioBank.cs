using System;
using UnityEngine;

namespace Project.Audio
{
    public enum ExpeditionCue
    {
        LineClear, CascadeFall, AbilitySquare, AbilityCross, AbilityPetard,
        DamageHit, ExtraTurn, TimerEnd, Victory, Defeat,
        UiClick, UiBack, UiBlocked, QueueEnter, BattleStart,
        CraftStart, CraftReady, RewardClaim, BarrierUnlock, TournamentCountdown
    }

    /// <summary>Selected, imported clips only. Excludes fury, shield, critical hit, and elevator.</summary>
    public sealed class ExpeditionAudioBank : ScriptableObject
    {
        [Serializable]
        public struct Entry
        {
            public ExpeditionCue cue;
            public AudioClip clip;
        }
        [SerializeField] private Entry[] entries = Array.Empty<Entry>();

        public AudioClip Find(ExpeditionCue cue)
        {
            foreach (var entry in entries)
                if (entry.cue == cue) return entry.clip;
            return null;
        }
    }
}
