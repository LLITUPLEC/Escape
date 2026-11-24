using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Achievements
{
    public enum AchievementTab
    {
        Obsession = 0,
        Slaughter = 1,
        Dnn = 2,
        Resources = 3,
    }

    public readonly struct AchievementSection
    {
        public AchievementTab Tab { get; }
        public string Id { get; }
        public string TitleRu { get; }

        internal AchievementSection(AchievementTab tab, string id, string titleRu)
        {
            Tab = tab;
            Id = id;
            TitleRu = titleRu;
        }
    }

    public static class AchievementSections
    {
        public static IReadOnlyList<AchievementSection> All { get; } = Array.AsReadOnly(new[]
        {
            new AchievementSection(AchievementTab.Obsession, "obsession", "Одержимость"),
            new AchievementSection(AchievementTab.Slaughter, "slaughter", "Бойня"),
            new AchievementSection(AchievementTab.Dnn, "dnn", "ДНН"),
            new AchievementSection(AchievementTab.Resources, "resources", "Ресурсы"),
        });
    }

    public enum AchievementNoticeKind
    {
        RewardGrantedToast = 0,
        /// <summary>Порог достигнут, награду можно забрать вручную (ещё не нажата «Получить»).</summary>
        CriterionMetAwaitClaim = 1,
    }

    /// <summary>Сводная информация для toast после автоматического получения шага.</summary>
    public sealed class AchievementUnlockInfo
    {
        public string ChainId;
        public int StepIndex;
        /// <remarks>По умолчанию локально не сериализуется с сервером — только код.</remarks>
        public AchievementNoticeKind NoticeKind = AchievementNoticeKind.RewardGrantedToast;
        public string Title;
        public string RewardLine;
    }

    /// <summary>
    /// Цепочка: один счётчик <see cref="StatKey"/> и несколько порогов.
    /// Порог хранится как итоговое значение или прирост, в зависимости от режима цепочки.
    /// </summary>
    public sealed class AchievementChainDefinition
    {
        public string ChainId;
        /// <summary>Локализованное имя цепочки (Storage: title_ru).</summary>
        public string TitleRu;
        public AchievementTab Tab;
        public string StatKey;
        public int[] Thresholds;
        public bool UsesTotalThresholds;
        public string[] Descriptions;
        public string[] RewardTexts;
        public string[][] RewardTypes;
        public AchievementCatalogReward[][] Rewards;
        public Color[] TierAccentColors;
    }

    [Serializable]
    public sealed class AchievementCatalogReward
    {
        public string type;
        public float value;
    }

    public static class AchievementStatKeys
    {
        public const string UsesCross = "uses.cross";
        public const string UsesSquare = "uses.square";
        public const string UsesPetard = "uses.petard";
        public const string UsesFury = "uses.fury";
        public const string UsesShield = "uses.shield";

        public const string TournamentSmithWinFinal = "slaughter.tournament_smith_final";
        public const string TournamentOreWinFinal = "slaughter.tournament_ore_final";
        public const string TournamentGoldWinFinal = "slaughter.tournament_gold_final";
        public const string DuelTriWin = "slaughter.duel_tri_win";
        public const string DuelCrossFinisher = "slaughter.duel_cross_finish";
        public const string DuelSquareFinisher = "slaughter.duel_square_finish";
        public const string DuelPetardFinisher = "slaughter.finish_petard_pvp";

        public const string Line5 = "matches.line5";
        public const string Line6 = "matches.line6";
        public const string ArenaBetsPlaced = "slaughter.arena_bets_placed";
        public const string ArenaBetsWon = "slaughter.arena_bets_won";
        public const string ArenaBetsLost = "slaughter.arena_bets_lost";

        public const string DnnDoubleFivePlusOneTurn = "dnn.double_line5_same_turn";
        public const string DnnWinAtOneHp = "dnn.win_at_one_hp";
        public const string DnnThreeFivePlusStreak = "dnn.three_five_plus_streak";
        public const string DnnArenaPerfectBetsWin = "dnn.arena_perfect_bets_win";
    }

    public static class AchievementCatalog
    {
        private static readonly Lazy<AchievementChainDefinition[]> FallbackChains = new Lazy<AchievementChainDefinition[]>(AchievementCatalogService.LoadBundledCatalog);
        private static AchievementChainDefinition[] _chains;
        private static bool _fromServer;

        /// <summary>Каталог подтянут с сервера (или из локального кэша RPC).</summary>
        public static bool IsFromServer => _fromServer;

        public static AchievementChainDefinition[] Chains => _chains ?? FallbackChains.Value;

        /// <summary>Подменить список цепочек данными с duel_match3_achievement_catalog_get.</summary>
        public static void ApplyFromServer(AchievementChainDefinition[] chains)
        {
            if (chains == null || chains.Length == 0)
                return;
            _chains = chains;
            _fromServer = true;
        }

        public static AchievementChainDefinition FindChain(string chainId)
        {
            foreach (var c in Chains)
            {
                if (string.Equals(c.ChainId, chainId, StringComparison.Ordinal))
                    return c;
            }
            return null;
        }

        private static Color G => new Color(0.35f, 0.92f, 0.42f);
        private static Color Lb => new Color(0.45f, 0.82f, 1f);
        private static Color Db => new Color(0.25f, 0.55f, 0.95f);
        private static Color P => new Color(0.72f, 0.38f, 1f);

        private static AchievementChainDefinition Chain(
            AchievementTab tab,
            string id,
            string titleRu,
            string statKey,
            int[] thresholds,
            string[] descriptions,
            string[] rewards,
            Color[] colors)
        {
            return new AchievementChainDefinition
            {
                ChainId = id,
                TitleRu = titleRu ?? string.Empty,
                Tab = tab,
                StatKey = statKey,
                Thresholds = thresholds,
                Descriptions = descriptions,
                RewardTexts = rewards,
                TierAccentColors = colors,
            };
        }

        internal static AchievementTab TabFromCategoryId(string category)
        {
            foreach (var section in AchievementSections.All)
                if (string.Equals(category, section.Id, StringComparison.OrdinalIgnoreCase))
                    return section.Tab;
            return AchievementTab.Obsession;
        }

        internal static Color[] TierAccentColorsForStepCount(int stepCount)
        {
            var n = Mathf.Max(1, stepCount);
            var palette = new[] { G, Lb, Db, P };
            var colors = new Color[n];
            for (var i = 0; i < n; i++)
                colors[i] = palette[Mathf.Min(i, palette.Length - 1)];
            return colors;
        }

        internal static AchievementChainDefinition ChainFromServer(
            string id,
            string category,
            string titleRu,
            string counterKey,
            int[] thresholdDeltas,
            string[] descriptions,
            string[] rewardTexts,
            bool usesTotalThresholds = false)
        {
            var definition = Chain(
                TabFromCategoryId(category),
                id,
                titleRu,
                counterKey,
                thresholdDeltas,
                descriptions,
                rewardTexts,
                TierAccentColorsForStepCount(thresholdDeltas?.Length ?? 0));
            definition.UsesTotalThresholds = usesTotalThresholds;
            return definition;
        }
    }
}
