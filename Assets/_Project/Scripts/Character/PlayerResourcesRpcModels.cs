using System;

namespace Project.Character
{
    [Serializable]
    public sealed class PlayerResourcesRpcResponse
    {
        public bool ok;
        public string err;

        public int energy;
        public int energy_max;
        public int energy_regen_cap;
        public int energy_regen_seconds;
        public EnergyPurchaseTerms energy_purchase;
        public long ore;
        public long gold;
        public long ingots;
        public long matter;
        public long keys;
        /// <summary>См. duel_match3 build_resource_payload: отдельные ключи (агрегат keys может совпадать с их суммой).</summary>
        public long miner_key;
        public long dark_key;

        public string resource;
        public string reason;
        public int spent;
        public int required;

        internal PlayerResourcesRpcResponse CopyWallet() => (PlayerResourcesRpcResponse)MemberwiseClone();

        internal void ApplyDisplayDelta(long goldDelta, long oreDelta, long matterDelta, long energyDelta, int energyLimit,
            long minerKeyDelta = 0, long darkKeyDelta = 0)
        {
            gold = Adjust(gold, goldDelta);
            ore = Adjust(ore, oreDelta);
            matter = Adjust(matter, matterDelta);
            energy = (int)Math.Min(energyLimit, Adjust(energy, energyDelta));
            if (minerKeyDelta != 0 || darkKeyDelta != 0)
            {
                miner_key = Adjust(miner_key, minerKeyDelta);
                dark_key = Adjust(dark_key, darkKeyDelta);
                keys = Adjust(miner_key, dark_key);
            }
        }

        private static long Adjust(long amount, long delta) => delta > 0 && amount > long.MaxValue - delta
            ? long.MaxValue : Math.Max(0, amount + delta);
    }

    [Serializable] public sealed class MineAdmissionWallet
    {
        public int schema, energy;
        public long ore, gold, matter, miner_key, dark_key;
    }

    [Serializable] internal sealed class MineAdmissionCost
    {
        public string resource;
        public int amount;
    }

    [Serializable]
    public sealed class EnergyPurchaseTerms
    {
        public int schema, matter_cost, matter_grant, gold_cost, gold_grant;
    }

    [Serializable]
    public sealed class PlayerResourceSpendRpcRequest
    {
        public string resource;
        public int amount;
        public string reason;
        public int session_epoch;
    }

    [Serializable]
    public sealed class EnergyBuyRpcRequest
    {
        public int session_epoch;
        /// <summary>Server: "matter" (1 → 100 эн) или "gold" (1000 → 100 эн).</summary>
        public string mode;
        /// <summary>Сколько пакетов купить (1..50). Сервер умножает cost/grant.</summary>
        public int count;
        public int expected_unit_cost, expected_unit_grant;
    }
}
