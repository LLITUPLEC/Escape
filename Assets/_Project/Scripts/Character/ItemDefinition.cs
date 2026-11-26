using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Character
{
    [CreateAssetMenu(menuName = "Project/Character/Item Definition", fileName = "ItemDefinition")]
    public sealed class ItemDefinition : ScriptableObject
    {
        [Header("Identity")]
        [SerializeField] private string itemId = "item_001";
        [SerializeField] private string displayName = "Предмет";
        [SerializeField] private Color colorDisplayName = Color.white;
        [SerializeField, TextArea(2, 6)] private string description = "";

        [Header("Catalog (сервер: duel_match3_item_defs)")]
        [SerializeField] private ItemKind kind = ItemKind.Equipment;
        [SerializeField] private int maxStack = 1;
        [SerializeField] private int tier = 1;
        [SerializeField] private ItemQualityTier quality = ItemQualityTier.Normal;
        /// <summary>Для рецепта: слот крафта (Helmet…WeaponRight).</summary>
        [SerializeField] private EquipmentSlotId recipeTargetSlot = EquipmentSlotId.Helmet;
        /// <summary>Id рецепта в learned_recipes для крафта экипа (сервер: craft_recipe_id).</summary>
        [SerializeField] private string craftRecipeId = "";

        [Header("Craft (сервер: craft_* в каталоге, UI мастерской)")]
        [SerializeField] private int craftOre;
        [SerializeField] private int craftGold;
        [SerializeField] private string craftIngotDef = "";
        [SerializeField] private int craftIngotN;
        [SerializeField] private int craftTesseractN;
        /// <summary>Id экипа для поглощения при крафте (сервер: craft_item_id). Пусто = не требуется.</summary>
        [SerializeField] private string craftItemId = "";
        /// <summary>Длительность крафта в минутах (сервер: craft_minutes).</summary>
        [SerializeField] private int craftMinutes;
        /// <summary>Цена продажи одной штуки в золоте (сервер: sale_price). Итог = salePrice × count.</summary>
        [SerializeField] private int salePrice = 100;

        [Header("Visual")]
        [SerializeField] private Sprite icon;

        [Header("Equip")]
        [SerializeField] private bool equippable = true;
        [SerializeField] private EquipmentSlotId slot = EquipmentSlotId.Helmet;

        [Header("Stats (additive)")]
        [SerializeField] private List<StatModifier> modifiers = new();

        [Header("Stats (simple fields, used when modifiers empty)")]
        [SerializeField] private int hp;
        [SerializeField] private int damage;
        [SerializeField] private int armor;
        [SerializeField] private int healing;
        [SerializeField] private float critChance;

        public string ItemId => itemId;
        public string DisplayName => displayName;
        public Color ColorDisplayName => colorDisplayName;
        public string Description => description;
        public Sprite Icon => icon;
        public ItemKind Kind => kind;
        public int MaxStack => maxStack;
        public int Tier => tier;
        public ItemQualityTier Quality => quality;
        public EquipmentSlotId RecipeTargetSlot => recipeTargetSlot;
        public string CraftRecipeId => craftRecipeId;
        public int CraftOre => craftOre;
        public int CraftGold => craftGold;
        public string CraftIngotDef => craftIngotDef;
        public int CraftIngotN => craftIngotN;
        public int CraftTesseractN => craftTesseractN;
        public string CraftItemId => craftItemId;
        public int CraftMinutes => craftMinutes;
        public int SalePrice => salePrice;
        public bool IsSaleProtected => kind == ItemKind.Equipment && tier >= 2;
        public bool Equippable => equippable;
        public EquipmentSlotId Slot => slot;
        public IReadOnlyList<StatModifier> Modifiers => modifiers;

        public float GetStatValue(string statId)
        {
            if (!string.IsNullOrEmpty(statId) && modifiers != null && modifiers.Count > 0)
            {
                var sum = 0f;
                for (var i = 0; i < modifiers.Count; i++)
                {
                    var m = modifiers[i];
                    if (m == null || string.IsNullOrEmpty(m.statId)) continue;
                    if (m.statId == statId) sum += m.add;
                }
                return sum;
            }

            return statId switch
            {
                StatId.Hp => hp,
                StatId.Damage => damage,
                StatId.Armor => armor,
                StatId.Healing => healing,
                StatId.CritChance => critChance,
                _ => 0f,
            };
        }

        [Serializable]
        public sealed class StatModifier
        {
            public string statId = StatId.Hp;
            public float add = 0;
        }
    }
}

