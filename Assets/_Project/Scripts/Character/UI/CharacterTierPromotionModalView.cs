using System;
using Project.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Character.UI
{
    internal sealed class CharacterTierPromotionModalView : MonoBehaviour
    {
        private static readonly (string Id, string Icon)[] Stats =
        {
            (StatId.Hp, "stat-health"),
            (StatId.Damage, "stat-damage"),
            (StatId.Armor, "stat-armor"),
            (StatId.Healing, "stat-healing"),
            (StatId.CritChance, "stat-critical"),
        };

        private readonly struct IconLine
        {
            internal readonly RectTransform Root;
            internal readonly Image Icon;
            internal readonly TMP_Text Text;

            internal IconLine(Transform parent, string name, float size)
            {
                Root = ExpeditionUi.Rect(parent, name + "Row", 0, 0, 1, 1);
                Icon = ExpeditionUi.Fill(Root, "Icon", 0, .1f, .061f, .9f, Color.white);
                Icon.preserveAspect = true;
                Text = Label(Root, name, .069f, 0, 1, 1, size);
            }

            internal void Place(float bottom, float top) => ExpeditionUi.SetRect(Root, 0, bottom, 1, top);

            internal void SetIcon(Sprite sprite)
            {
                Icon.sprite = sprite;
                Icon.enabled = sprite != null;
            }
        }

        private Image _icon;
        private EquipmentTierFrame _previewFrame;
        private TMP_Text _name, _transition, _status;
        private IconLine _sameTier, _previousQuality, _boss, _smith, _beastbreaker;
        private readonly IconLine[] _stats = new IconLine[Stats.Length];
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
            var title = Label(PanelRect, "TierPromotionTitle", .065f, .903f, .83f, .983f, 43);
            title.text = "ПОВЫШЕНИЕ ТИРА";
            title.fontStyle = FontStyles.Bold;
            _close = ExpeditionUi.Button(PanelRect, "CloseTierPromotion", "×", .86f, .91f, .96f, .978f, Cancel, false, 42);
            var portrait = ExpeditionUi.Panel(PanelRect, "TierPromotionPortrait", .067f, .755f, .251f, .898f);
            _icon = ExpeditionUi.Fill(portrait.transform, "Item", .08f, .08f, .92f, .92f, Color.white);
            _icon.preserveAspect = true;
            _name = Label(PanelRect, "TierPromotionItemName", .275f, .813f, .927f, .893f, 35);
            _name.fontStyle = FontStyles.Bold;
            _transition = Label(PanelRect, "TierPromotionTransition", .275f, .751f, .927f, .813f, 31);
            _transition.color = ExpeditionTheme.Amber;

            var requirements = Label(PanelRect, "TierPromotionRequirements", .068f, .711f, .932f, .754f, 26);
            requirements.text = "УСЛОВИЯ ПОВЫШЕНИЯ";
            requirements.color = ExpeditionTheme.Muted;
            var requirementsHost = ExpeditionUi.Rect(PanelRect, "Requirements", .068f, 0, .932f, 1);
            _sameTier = new IconLine(requirementsHost, "SameTierRequirement", 28);
            _previousQuality = new IconLine(requirementsHost, "PreviousQualityRequirement", 28);
            _boss = new IconLine(requirementsHost, "BossRequirement", 27);
            _smith = new IconLine(requirementsHost, "SmithAchievementRequirement", 27);
            _smith.SetIcon(ExpeditionTheme.Icon("achievement"));
            _beastbreaker = new IconLine(requirementsHost, "BeastbreakerAppearanceRequirement", 27);

            var statsTitle = Label(PanelRect, "TierPromotionStatsHeading", .068f, .445f, .932f, .492f, 26);
            statsTitle.text = "ХАРАКТЕРИСТИКИ ПОСЛЕ ПОВЫШЕНИЯ";
            statsTitle.color = ExpeditionTheme.Muted;
            var statsHost = ExpeditionUi.Rect(PanelRect, "TierPromotionStats", .068f, .232f, .932f, .445f);
            for (var i = 0; i < Stats.Length; i++)
            {
                _stats[i] = new IconLine(statsHost, Stats[i].Icon, 31);
                _stats[i].SetIcon(ExpeditionTheme.Icon(Stats[i].Icon));
            }

            _status = Label(PanelRect, "TierPromotionStatus", .068f, .13f, .932f, .225f, 27);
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
            EquipmentTierFrame.Present(_icon.transform.parent, result, ref _previewFrame);
            _name.text = result.DisplayName;
            _name.color = result.ColorDisplayName;
            _transition.text = $"ТИР-{source.Tier}  →  ТИР-{result.Tier}";
            var itemFallback = ExpeditionTheme.Icon("inventory");
            _sameTier.SetIcon(catalog.GetDisplayIcon(source) ?? itemFallback);
            SetRequirement(_sameTier, .66f, $"{source.DisplayName} · ТИР-{source.Tier}  {Mathf.Min(sameCount, 2)}/2", sameCount >= 2);
            var needsPreviousQuality = source.Quality != ItemQualityTier.Normal;
            _previousQuality.Root.gameObject.SetActive(needsPreviousQuality);
            if (needsPreviousQuality)
            {
                var previousName = previousQuality != null ? previousQuality.DisplayName : "Предмет предыдущего качества";
                _previousQuality.SetIcon(catalog.GetDisplayIcon(previousQuality) ?? itemFallback);
                SetRequirement(_previousQuality, .607f, $"{previousName} · ТИР-{result.Tier}  {(previousOwned ? 1 : 0)}/1", previousOwned);
            }

            var tier3 = result.Tier == 3;
            _boss.Root.gameObject.SetActive(!tier3);
            _smith.Root.gameObject.SetActive(tier3);
            _beastbreaker.Root.gameObject.SetActive(tier3);
            var gateY = needsPreviousQuality ? .554f : .607f;
            if (tier3)
            {
                SetRequirement(_smith, gateY, $"«Кузнечный Король» III степени · {(smithMet ? "получено" : "не получено")}", smithMet);
                var appearanceId = AccountGender.IsFemale ? "beastbreaker-female" : "beastbreaker-male";
                _beastbreaker.SetIcon(CharacterAppearance.Load(appearanceId, true) ?? ExpeditionTheme.Icon("hero"));
                SetRequirement(_beastbreaker, gateY - .053f, $"Образ «Укротитель глубин» · {(beastbreakerOwned ? "открыт" : "не открыт")}", beastbreakerOwned);
            }
            else
            {
                var bossIcon = source.Quality == ItemQualityTier.Legendary
                    ? ExpeditionTheme.Icon("stat-armor")
                    : Resources.Load<Sprite>("Expedition/Monsters/Avatars/mine-12-avatar-v1") ?? ExpeditionTheme.Icon("mine");
                _boss.SetIcon(bossIcon);
                SetRequirement(_boss, gateY, BossRequirement(source.Quality, bossGateOpen), bossGateOpen);
            }

            ShowStats(source, result);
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

        private static TMP_Text Label(Transform parent, string name, float x0, float y0, float x1, float y1, float size)
        {
            var text = ExpeditionUi.Text(parent, name, "", size, x0, y0, x1, y1, TextAlignmentOptions.MidlineLeft);
            text.enableAutoSizing = true;
            text.fontSizeMin = size * .8f;
            text.fontSizeMax = size;
            text.raycastTarget = false;
            return text;
        }

        private static Color RequirementColor(bool met) =>
            met ? new Color32(142, 222, 174, 255) : ExpeditionTheme.Amber;

        private static void SetRequirement(IconLine row, float y, string text, bool met)
        {
            row.Place(y, y + .049f);
            row.Text.text = text;
            row.Text.color = RequirementColor(met);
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

        private void ShowStats(ItemDefinition from, ItemDefinition to)
        {
            var top = 1f;
            var height = 1f / Stats.Length;
            for (var i = 0; i < Stats.Length; i++)
            {
                var stat = Stats[i].Id;
                var row = _stats[i];
                var before = from.GetStatValue(stat);
                var after = to.GetStatValue(stat);
                var visible = before != 0 || after != 0;
                row.Root.gameObject.SetActive(visible);
                if (!visible) continue;

                row.Place(top - height, top);
                top -= height;
                var delta = after - before;
                row.Text.text = stat == StatId.CritChance
                    ? $"{before * 100:0.###}%  →  {after * 100:0.###}%  <color=#8EDEAE>(+{delta * 100:0.###} п.п.)</color>"
                    : $"{before:0}  →  {after:0}  <color=#8EDEAE>(+{delta:0})</color>";
            }
        }
    }

}
