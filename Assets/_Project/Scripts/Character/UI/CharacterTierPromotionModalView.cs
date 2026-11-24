using System;
using System.Text;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    internal sealed class CharacterTierPromotionModalView : MonoBehaviour
    {
        private Image _icon;
        private TMP_Text _name, _transition, _sameTier, _previousQuality, _boss, _smith, _beastbreaker, _stats, _status;
        private Button _confirm, _back, _close;
        private Action _submit, _cancel;
        internal RectTransform PanelRect { get; private set; }
        internal bool CanConfirm => _confirm.interactable;

        internal static CharacterTierPromotionModalView Create(Transform parent)
        {
            var root = ExpeditionUi.Rect(parent, "TierPromotion", 0, 0, 1, 1);
            var view = root.gameObject.AddComponent<CharacterTierPromotionModalView>();
            view.Build();
            root.gameObject.SetActive(false);
            return view;
        }

        private void Build()
        {
            ExpeditionUi.Fill(transform, "TierPromotionShade", 0, 0, 1, 1, new Color(.015f, .035f, .045f, .81f));
            var panel = ExpeditionUi.Panel(transform, "Panel", .06f, .105f, .94f, .895f, ExpeditionTheme.Panel);
            panel.raycastTarget = true;
            PanelRect = panel.rectTransform;
            var title = Label("TierPromotionTitle", .065f, .903f, .83f, .983f, 43);
            title.text = "ПОВЫШЕНИЕ ТИРА";
            title.fontStyle = FontStyles.Bold;
            _close = ExpeditionUi.Button(PanelRect, "CloseTierPromotion", "×", .86f, .91f, .96f, .978f, Cancel, false, 42);
            var portrait = ExpeditionUi.Panel(PanelRect, "TierPromotionPortrait", .067f, .755f, .251f, .898f);
            _icon = ExpeditionUi.Fill(portrait.transform, "Item", .08f, .08f, .92f, .92f, Color.white);
            _icon.preserveAspect = true;
            _name = Label("TierPromotionItemName", .275f, .813f, .927f, .893f, 35);
            _name.fontStyle = FontStyles.Bold;
            _transition = Label("TierPromotionTransition", .275f, .751f, .927f, .813f, 31);
            _transition.color = ExpeditionTheme.Amber;

            var requirements = Label("TierPromotionRequirements", .068f, .711f, .932f, .754f, 26);
            requirements.text = "УСЛОВИЯ ПОВЫШЕНИЯ";
            requirements.color = ExpeditionTheme.Muted;
            _sameTier = Label("SameTierRequirement", .068f, .66f, .932f, .709f, 28);
            _previousQuality = Label("PreviousQualityRequirement", .068f, .607f, .932f, .656f, 28);
            _boss = Label("BossRequirement", .068f, .554f, .932f, .603f, 27);
            _smith = Label("SmithAchievementRequirement", .068f, .554f, .932f, .603f, 27);
            _beastbreaker = Label("BeastbreakerAppearanceRequirement", .068f, .501f, .932f, .55f, 27);

            var statsTitle = Label("TierPromotionStatsHeading", .068f, .445f, .932f, .492f, 26);
            statsTitle.text = "ХАРАКТЕРИСТИКИ ПОСЛЕ ПОВЫШЕНИЯ";
            statsTitle.color = ExpeditionTheme.Muted;
            _stats = Label("TierPromotionStats", .068f, .232f, .932f, .445f, 31, TextAlignmentOptions.TopLeft);
            _status = Label("TierPromotionStatus", .068f, .13f, .932f, .225f, 27);
            _confirm = ExpeditionUi.Button(PanelRect, "ConfirmTierPromotion", "ПОВЫСИТЬ", .068f, .045f, .627f, .12f, Confirm, true, 32);
            _back = ExpeditionUi.Button(PanelRect, "CancelTierPromotion", "НАЗАД", .654f, .045f, .932f, .12f, Cancel, false, 28);
        }

        internal void Show(ItemDefinition source, ItemDefinition result, ItemDefinition previousQuality, ItemCatalog catalog,
            bool equipped, int sameCount, bool previousOwned, bool bossGateOpen, bool smithMet, bool beastbreakerOwned,
            Action onSubmit, Action onCancel)
        {
            _submit = onSubmit;
            _cancel = onCancel;
            _icon.sprite = catalog.GetDisplayIcon(result);
            _name.text = result.DisplayName;
            _name.color = result.ColorDisplayName;
            _transition.text = $"ТИР-{source.Tier}  →  ТИР-{result.Tier}";
            _sameTier.text = $"{source.DisplayName} · ТИР-{source.Tier}  {Mathf.Min(sameCount, 2)}/2";
            _sameTier.color = RequirementColor(sameCount >= 2);
            var needsPreviousQuality = source.Quality != ItemQualityTier.Normal;
            _previousQuality.gameObject.SetActive(needsPreviousQuality);
            if (needsPreviousQuality)
            {
                var previousName = previousQuality != null ? previousQuality.DisplayName : "Предмет предыдущего качества";
                _previousQuality.text = $"{previousName} · ТИР-{result.Tier}  {(previousOwned ? 1 : 0)}/1";
                _previousQuality.color = RequirementColor(previousOwned);
            }

            var tier3 = result.Tier == 3;
            _boss.gameObject.SetActive(!tier3);
            _smith.gameObject.SetActive(tier3);
            _beastbreaker.gameObject.SetActive(tier3);
            var gateY = needsPreviousQuality ? .554f : .607f;
            if (tier3)
            {
                SetRequirement(_smith, gateY, $"«Кузнечный Король» III степени · {(smithMet ? "получено" : "не получено")}", smithMet);
                SetRequirement(_beastbreaker, gateY - .053f, $"Образ «Укротитель глубин» · {(beastbreakerOwned ? "открыт" : "не открыт")}", beastbreakerOwned);
            }
            else
            {
                SetRequirement(_boss, gateY, BossRequirement(source.Quality, bossGateOpen), bossGateOpen);
            }

            _stats.text = StatsPreview(source, result);
            _status.text = equipped
                ? "Выбранная вещь входит в пару и останется на герое. Остальные предметы будут израсходованы."
                : "Выбранная вещь входит в пару и останется в своей ячейке. Остальные предметы будут израсходованы.";
            _status.color = ExpeditionTheme.Muted;
            _confirm.interactable = (tier3 ? smithMet && beastbreakerOwned : bossGateOpen) && sameCount >= 2 && previousOwned;
            _back.interactable = _close.interactable = true;
            ExpeditionUi.Label(_confirm, "ПОВЫСИТЬ");
            gameObject.SetActive(true);
            transform.SetAsLastSibling();
        }

        internal void SetPending()
        {
            _confirm.interactable = _back.interactable = _close.interactable = false;
            _status.text = "Подтверждаем повышение…";
        }

        internal void ShowError(string code, int sourceTier, int targetTier)
        {
            _status.color = ExpeditionTheme.Amber;
            var (message, retry) = code switch
            {
                "tier_boss_required" => ("На сервере допуск ещё закрыт. Проверьте победу над нужным боссом.", false),
                "tier3_smith_iii_required" => ("Для повышения нужно достижение «Кузнечный Король» III степени.", false),
                "tier3_beastbreaker_required" => ("Для повышения нужно открыть образ «Укротитель глубин».", false),
                "tier_same_item_required" => ($"В сундуке больше нет второй вещи ТИР-{sourceTier}.", false),
                "tier_previous_quality_required" => ($"В сундуке больше нет вещи ТИР-{targetTier} предыдущего качества.", false),
                "inventory_full" => ("Освободите ячейку сундука для оставшихся копий.", false),
                "item_changed" => ("Выбранная вещь изменилась. Откройте её карточку заново.", false),
                "tier_upgrade_catalog_unavailable" => ("Повышение пока недоступно на сервере.", false),
                "tier_upgrade_unavailable" or "bad_source" or "bad_inv_index" or "bad_slot_index" or
                    "bad_promotion_request" or "request_id_reused" => ("Запрос больше недействителен. Откройте карточку заново.", false),
                _ => ("Ответ не подтверждён. Повторите запрос той же кнопкой.", true)
            };
            _status.text = message;
            _confirm.interactable = retry;
            _back.interactable = _close.interactable = true;
            if (_confirm.interactable) ExpeditionUi.Label(_confirm, "ПОВТОРИТЬ");
        }

        private void Confirm() { if (_confirm.interactable) _submit?.Invoke(); }
        private void Cancel() { if (_back.interactable) _cancel?.Invoke(); }

        private TMP_Text Label(string name, float x0, float y0, float x1, float y1, float size,
            TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var text = ExpeditionUi.Text(PanelRect, name, "", size, x0, y0, x1, y1, alignment);
            text.enableAutoSizing = true;
            text.fontSizeMin = size * .8f;
            text.fontSizeMax = size;
            text.raycastTarget = false;
            return text;
        }

        private static Color RequirementColor(bool met) =>
            met ? new Color32(142, 222, 174, 255) : ExpeditionTheme.Amber;

        private static void SetRequirement(TMP_Text label, float y, string text, bool met)
        {
            ExpeditionUi.SetRect(label.rectTransform, .068f, y, .932f, y + .049f);
            label.text = text;
            label.color = RequirementColor(met);
        }

        private static string BossRequirement(ItemQualityTier quality, bool gateOpen)
        {
            if (quality == ItemQualityTier.Legendary) return "Допуск к повышению открыт";
            var mine = quality switch
            {
                ItemQualityTier.Rare => "средняя шахта",
                ItemQualityTier.Epic => "сложная шахта",
                _ => "лёгкая шахта",
            };
            return $"Босс 12-го этажа · {mine}  ·  {(gateOpen ? "побеждён" : "нужна победа")}";
        }

        private static string StatsPreview(ItemDefinition from, ItemDefinition to)
        {
            var text = new StringBuilder();
            Append(StatId.Hp, "Здоровье");
            Append(StatId.Damage, "Урон");
            Append(StatId.Armor, "Броня");
            Append(StatId.Healing, "Лечение");
            Append(StatId.CritChance, "Шанс крита", true);
            return text.ToString();

            void Append(string stat, string label, bool percent = false)
            {
                var before = from.GetStatValue(stat);
                var after = to.GetStatValue(stat);
                if (before == 0 && after == 0) return;
                if (text.Length > 0) text.Append('\n');
                var delta = after - before;
                text.Append(label).Append("  ").Append(Format(before)).Append("  →  ").Append(Format(after));
                if (percent)
                    text.Append($"  <color=#8EDEAE>(+{delta * 100:0.###} п.п.)</color>");
                else text.Append($"  <color=#8EDEAE>(+{delta:0})</color>");

                string Format(float value) => percent ? $"{value * 100:0.###}%" : $"{value:0}";
            }
        }
    }

}
