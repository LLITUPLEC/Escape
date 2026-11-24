namespace Project.Character
{
    /// <summary>
    /// Идентификаторы слотов экипировки (расширяемо).
    /// </summary>
    public enum EquipmentSlotId
    {
        Helmet = 0,
        Shoulders = 1,
        Chest = 2,
        Gloves = 3,
        Legs = 4,
        Feet = 5,
        WeaponLeft = 6,
        WeaponRight = 7,
        Relic = 8,
    }

    public static class EquipmentSlots
    {
        public const int Count = (int)EquipmentSlotId.Relic + 1;
    }
}

