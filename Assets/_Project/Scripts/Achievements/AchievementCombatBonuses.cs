using UnityEngine;
using Project.Character;

namespace Project.Achievements
{
    /// <summary>
    /// Пассивные бонусы из claimed шагов достижений.
    /// Авторитетный расчёт — на сервере (duel_match3_combat_bonuses.lua).
    /// Клиентский метод оставлен для офлайн-превью; в бою и на экране персонажа статы приходят с сервера.
    /// Проценты умножают сумму «уровень + экипировка»; плоские — прибавляются после. Крит — только плоско.
    /// </summary>
    public static class AchievementCombatBonuses
    {
        public static void ApplyToCharacterStats(StatsMap stats)
        {
            if (stats == null) return;
            AchievementProgressStorage.EnsureLoaded();
            float flatHp = 0, flatDamage = 0, flatArmor = 0, flatHeal = 0, flatCrit = 0;
            float hpPct = 0, damagePct = 0, armorPct = 0, healPct = 0;
            foreach (var chain in AchievementCatalog.Chains)
            {
                if (chain.Rewards == null) continue;
                for (var step = 0; step < chain.Rewards.Length; step++)
                {
                    var rewards = chain.Rewards[step];
                    if (rewards == null || !AchievementProgressStorage.IsStepClaimed(chain.ChainId, step)) continue;
                    foreach (var reward in rewards)
                    {
                        if (reward == null) continue;
                        switch (reward.type)
                        {
                            case "hp_flat": flatHp += reward.value; break;
                            case "damage_flat": flatDamage += reward.value; break;
                            case "armor_flat": flatArmor += reward.value; break;
                            case "heal_flat": flatHeal += reward.value; break;
                            case "crit_flat": flatCrit += reward.value; break;
                            case "hp_pct": hpPct += reward.value; break;
                            case "damage_pct": damagePct += reward.value; break;
                            case "armor_pct": armorPct += reward.value; break;
                            case "heal_pct": healPct += reward.value; break;
                        }
                    }
                }
            }
            stats.hp = Mathf.Max(1, ScaleAndAdd(stats.hp, hpPct, flatHp));
            stats.damage = Mathf.Max(0, ScaleAndAdd(stats.damage, damagePct, flatDamage));
            stats.armor = Mathf.Max(0, ScaleAndAdd(stats.armor, armorPct, flatArmor));
            stats.healing = Mathf.Max(0, ScaleAndAdd(stats.healing, healPct, flatHeal));
            stats.crit_chance = Mathf.Clamp01(stats.crit_chance + flatCrit);
        }

        private static int ScaleAndAdd(int value, float fraction, float flat)
        {
            return Mathf.FloorToInt(value * (1f + fraction) + .5f) + Mathf.FloorToInt(flat + .5f);
        }
    }
}
