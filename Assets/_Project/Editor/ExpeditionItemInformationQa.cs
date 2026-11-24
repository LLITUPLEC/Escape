using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Project.Character;
using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>Validates shipped item descriptions against the actual crafting catalog without account or RPC actions.</summary>
    public static class ExpeditionItemInformationQa
    {
        private const string RelicIconRoot = "Assets/_Project/Resources/Expedition/ItemIcons/";
        private static readonly (string Id, string Name, string OriginalIconSha256)[] RelicFamilies =
        {
            ("capacitor", "Конденсатор", "34a12a5391d1145cd5945889e03dc1b1c04dea0e71346c9f4c21d8eb5ae3d76c"),
            ("bastion", "Печать бастиона", "5ff1e0c875e08d856f376cb9025c921aa128cddceb1d026fb8f864a1feb54378"),
            ("echo", "Эхо жизни", "cebdd5d33356c91acee38a1bf3b9a350e1907fb6b1a3bb1520a6bcbb235e3580"),
        };
        private static readonly (string Suffix, string Rank, ItemQualityTier Quality)[] RelicVariants =
        {
            ("green", "I", ItemQualityTier.Normal),
            ("blue", "II", ItemQualityTier.Rare),
            ("purple", "III", ItemQualityTier.Epic),
            ("gold", "IV", ItemQualityTier.Legendary),
        };

        public static void ValidateBatch() => Debug.Log(Run());

        public static string Run()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ItemCatalog>("Assets/_Project/Data/Character/Items/MainItemCatalog.asset");
            Require(catalog != null, "Main item catalog is missing.");
            var items = catalog.EnumerateDefinitions().ToArray();
            var recipes = 0;
            var equipment = 0;
            var tier2 = 0;
            var tier3 = 0;
            foreach (var item in items)
            {
                Require(!string.IsNullOrWhiteSpace(item.DisplayName) && item.DisplayName != item.ItemId && !item.DisplayName.Contains("_"), "Placeholder item name: " + item.ItemId);
                Require(!string.IsNullOrWhiteSpace(item.Description), "Item description is empty: " + item.ItemId);
                Require(item.Icon != null, "Item icon is missing: " + item.ItemId);
                if (item.Kind == ItemKind.Recipe)
                {
                    recipes++;
                    var target = ItemInformation.RecipeResult(item, catalog);
                    Require(target != null && target.Quality == item.Quality && target.Slot == item.RecipeTargetSlot, "Recipe target does not match the crafting catalog: " + item.ItemId);
                    Require(item.DisplayName.Contains(target.DisplayName), "Recipe name differs from its crafted item: " + item.ItemId);
                    var unknown = ItemInformation.Usage(item, catalog, false);
                    var learned = ItemInformation.Usage(item, catalog, true);
                    Require(unknown.Contains("Нажмите «Изучить»") && unknown.Contains(target.DisplayName), "Unlearned recipe lacks learning instructions: " + item.ItemId);
                    Require(learned.Contains("уже изучен") && !learned.Contains("Нажмите «Изучить»"), "Learned recipe still prompts learning: " + item.ItemId);
                    Require(unknown.Contains("руда ×" + target.CraftOre) && unknown.Contains("золото ×" + target.CraftGold), "Recipe costs are stale: " + item.ItemId);
                    if (!string.IsNullOrEmpty(target.CraftItemId)) Require(unknown.Contains(catalog.Get(target.CraftItemId).DisplayName), "Consumed equipment is not identified: " + item.ItemId);
                }
                if (item.Kind == ItemKind.Equipment && item.Slot != EquipmentSlotId.Relic && item.Tier == 1 &&
                    (item.Quality == ItemQualityTier.Epic || item.Quality == ItemQualityTier.Legendary))
                {
                    equipment++;
                    Require(item.Icon == Resources.Load<Sprite>("Expedition/Items/" + item.ItemId), "Dedicated equipment icon is not bound: " + item.ItemId);
                }
                if (item.Kind == ItemKind.Equipment && (item.Tier == 2 || item.Tier == 3))
                {
                    if (item.Tier == 2) tier2++;
                    else tier3++;
                    var prefix = $"eq_t{item.Tier}_";
                    Require(item.ItemId.StartsWith(prefix, StringComparison.Ordinal), "Promoted equipment has no canonical upgrade ID: " + item.ItemId);
                    var original = catalog.Get($"eq_t{item.Tier - 1}_" + item.ItemId.Substring(prefix.Length));
                    Require(original != null && original.Tier == item.Tier - 1 && original.Quality == item.Quality &&
                        original.Slot == item.Slot && item.Slot != EquipmentSlotId.Relic,
                        "Promotion must preserve rarity and equipment slot: " + item.ItemId);
                    Require(item.Icon == original.Icon && string.IsNullOrEmpty(item.CraftRecipeId),
                        "Promotion must reuse the original artwork and have no Workshop recipe: " + item.ItemId);
                }
                if (!item.Equippable && item.Kind != ItemKind.Consumable)
                {
                    var usage = ItemInformation.Usage(item, catalog, false);
                    Require(!string.IsNullOrWhiteSpace(usage) && !usage.Contains("Нет характеристик"), "Non-equipment lacks purpose: " + item.ItemId);
                }
            }
            Require(recipes == 44 && equipment == 16 && tier2 == 32 && tier3 == 32,
                "Expected 44 recipes, 16 dedicated T1 epic/legendary equipment icons and 32 recipe-free entries in each promoted tier.");
            Require(items.Count(item => item.Kind == ItemKind.Equipment && item.Slot == EquipmentSlotId.Relic) == 12,
                "Expected 12 relic equipment entries.");
            VerifyRelicIcons(catalog);
            foreach (var id in new[] { "ingot_green", "ingot_blue", "ingot_purple" })
                Require(ItemInformation.Usage(catalog.Get(id), catalog, false).Contains("Качество изделий:"), "Ingot has no crafting consumers: " + id);
            Require(ItemInformation.Usage(catalog.Get("global_boss_teleport"), catalog, false).Contains("глобального босса") &&
                !ItemInformation.Usage(catalog.Get("global_boss_teleport"), catalog, false).Contains("мастерской"), "Boss pass is incorrectly described as a crafting material.");
            return "PASS item information: " + items.Length + " named/described items with sprites; 44 recipe targets, costs and learned states; " +
                "16 dedicated non-relic T1 epic/legendary icons, 64 matching Tier 2/3 icons; 12 relics with ranks I–IV, matching recipes and distinct transparent sprites; " +
                "original green sprites and material, tesseract and boss-pass purposes verified.";
        }

        private static void VerifyRelicIcons(ItemCatalog catalog)
        {
            var spriteGuids = new HashSet<string>(StringComparer.Ordinal);
            var spriteHashes = new HashSet<string>(StringComparer.Ordinal);
            using var sha = SHA256.Create();
            foreach (var family in RelicFamilies)
            foreach (var variant in RelicVariants)
            {
                var stem = "relic_" + family.Id;
                var itemId = stem + "_" + variant.Suffix;
                var name = family.Name + " " + variant.Rank;
                var item = catalog.Get(itemId);
                var recipe = catalog.Get("recipe_" + itemId);
                Require(item != null && item.Equippable && item.Slot == EquipmentSlotId.Relic &&
                    item.Quality == variant.Quality && item.DisplayName == name, "Incorrect relic name, slot or quality: " + itemId);
                Require(recipe != null && recipe.DisplayName == $"Рецепт «{name}»" && ItemInformation.RecipeResult(recipe, catalog) == item,
                    "Relic recipe name or result differs: " + itemId);

                var green = variant.Suffix == "green";
                var path = RelicIconRoot + (green ? stem : itemId) + ".png";
                Require(AssetDatabase.GetAssetPath(item.Icon) == path, "Incorrect relic sprite path: " + itemId);
                var guid = AssetDatabase.AssetPathToGUID(path);
                Require(!string.IsNullOrEmpty(guid) && spriteGuids.Add(guid), "Repeated or missing relic sprite GUID: " + path);
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                Require(importer != null && importer.textureType == TextureImporterType.Sprite &&
                    importer.spriteImportMode == SpriteImportMode.Single && importer.alphaSource == TextureImporterAlphaSource.FromInput &&
                    importer.alphaIsTransparency, "Relic must import as one sprite with source transparency: " + path);

                var png = File.ReadAllBytes(path);
                var hash = BitConverter.ToString(sha.ComputeHash(png)).Replace("-", "").ToLowerInvariant();
                Require(spriteHashes.Add(hash), "Repeated relic PNG content: " + path);
                if (green) Require(hash == family.OriginalIconSha256, "Original green relic artwork changed: " + path);
                VerifyTransparentPng(path, png);
            }
        }

        private static void VerifyTransparentPng(string path, byte[] png)
        {
            var texture = new Texture2D(2, 2);
            try
            {
                Require(texture.LoadImage(png) && texture.width == 512 && texture.height == 512,
                    "Expected a 512 × 512 relic sprite: " + path);
                var pixels = texture.GetPixels32();
                Require(pixels[0].a == 0 && pixels[511].a == 0 && pixels[511 * 512].a == 0 && pixels[pixels.Length - 1].a == 0 &&
                    pixels.Any(pixel => pixel.a == byte.MaxValue), "Relic PNG lacks transparent corners or opaque artwork: " + path);
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
