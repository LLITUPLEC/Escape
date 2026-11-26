using System;

namespace Project.Character
{
    [Serializable]
    public sealed class CharacterGetRpcResponse
    {
        public bool ok;
        public string err;

        public Progression progression;
        public StatsMap stats;
        /// <summary>Authoritative changed ingot price. A rejected craft never spends; review before another explicit click.</summary>
        public WorkshopCraftQuote craft_quote;
        public WorkshopRushTerms workshop_rush;
        [NonSerialized] public int local_gold_rush_applied, local_gold_rush_requested;
        public bool tier2_green_unlocked, tier2_blue_unlocked, tier2_purple_unlocked;
        public bool tier3_smith_iii_unlocked, tier3_beastbreaker_unlocked;
        public string promoted_item_id;
        public bool promotion_replayed;

        /// <summary>Слоты в порядке EquipmentSlotId, включая реликвию в конце.</summary>
        public string[] equipment_def_ids;

        /// <summary>25–50 открытых ячеек сундука; пустая строка — пусто.</summary>
        public string[] inventory_def_ids;

        /// <summary>25–50 значений: количество в ячейке (стек). 0 если ячейка пуста.</summary>
        public int[] inventory_counts;
        public int inventory_capacity;
        public int inventory_slot_price_matter;
        public PendingInventoryLoot[] pending_loot;
        public ConsumableStatus consumables;

        /// <summary>Выученные рецепты (def_id из каталога рецептов).</summary>
        public string[] learned_recipe_ids;

        /// <summary>Слоты мастерской (индекс = EquipmentSlotId): предмет в крафте или пусто.</summary>
        public string[] workshop_output_def_ids;

        /// <summary>Unix-время окончания крафта по слоту; 0 если слот свободен.</summary>
        public int[] workshop_ends_at;

        /// <summary>Длительность крафта при запуске, в секундах. 0 для пустых слотов и старых заказов.</summary>
        public int[] workshop_duration_seconds;
    }

    [Serializable]
    public sealed class WorkshopRushTerms
    {
        public int schema, gold, seconds, max_boost_count, max_gold_count;
        public WorkshopBoostTerm[] boosts;
    }

    [Serializable]
    public sealed class WorkshopBoostTerm
    {
        public string def_id;
        public int seconds;
    }

    [Serializable]
    public sealed class WorkshopCraftQuote
    {
        public int schema, ingot_n;
        public string output_def_id;
    }

    [Serializable]
    public sealed class PendingInventoryLoot
    {
        public string def_id;
        public long amount;
    }

    [Serializable]
    public sealed class ConsumableStatus
    {
        public int schema;
        public long server_now, armed_at, bounty_started_at, bounty_ends_at, frenzy_ends_at, next_use_seq;
        public bool mead_armed;
        public string armed_item_id;
        public bool bounty_active;
        public float bounty_multiplier;
        public ConsumableRule[] rules;
        [NonSerialized] public bool localTimeKnown;
        [NonSerialized] public float localReceivedAt;
    }

    [Serializable]
    public sealed class ConsumableRule
    {
        public string item_id, terms;
        public float damage, armor, healing, crit, bounty;
        public int healing_add, turn_seconds, seconds, bonus_percent;
    }

    [Serializable]
    public sealed class Progression
    {
        [NonSerialized] public string localAccountScope;
        public int level;
        public int xp;
        public long gold;
        public int max_level;
        public int energy;
        public int energy_max;
        public int energy_regen_cap;
        public int energy_regen_seconds;
        public long ore;
        public long ingots;
        public long matter;
        public long keys;
    }

    /// <summary>
    /// Unity JsonUtility не умеет Dictionary, поэтому используем явные поля для базовых статов
    /// и оставляем место под расширение через доп. сериализацию позже.
    /// </summary>
    [Serializable]
    public sealed class StatsMap
    {
        public int hp;
        public int damage;
        public int armor;
        public float crit_chance;
        public int healing;
    }
}

