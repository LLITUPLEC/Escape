using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    internal sealed class ExpeditionArenaCountdownFooter : MonoBehaviour
    {
        private const string PositiveColor = "#97EDA7";
        private const string NegativeColor = "#FF8E7E";

        private RectTransform _content, _craft, _currency;
        private TMP_Text _craftAmount, _craftPlus, _currencyPrefix, _goldAmount, _oreAmount, _currencySlash, _bonus;
        private TMP_Text _forecasts, _forecastRules, _mead;
        private Image _ingots, _recipe, _gold, _ore;

        public void SetVisible(bool visible)
        {
            if (visible && _content == null) Build();
            if (_content != null) _content.gameObject.SetActive(visible);
        }

        public void SetCraftPrize(bool visible, int ingots, Sprite ingot, Sprite recipe)
        {
            _craft.gameObject.SetActive(visible);
            if (!visible) return;

            SetIcon(_ingots, ingot);
            SetIcon(_recipe, recipe);
            _craftAmount.text = $"Возможный приз: {ingots}{(ingot == null ? " слитков" : "")}";
            _craftPlus.text = recipe != null ? "+" : "+ рецепт";
        }

        public void SetResourcePrize(bool withCraft, int? gold, int? ore, Sprite goldIcon, Sprite oreIcon, int bonus)
        {
            var hasResources = gold.HasValue || ore.HasValue;
            _currency.gameObject.SetActive(!withCraft || hasResources);
            _currencyPrefix.text = withCraft ? "+" : hasResources ? "Возможный приз:" : "Возможный приз: —";

            SetAmount(_goldAmount, _gold, gold, goldIcon, " золота");
            SetAmount(_oreAmount, _ore, ore, oreIcon, " руды");
            _currencySlash.gameObject.SetActive(gold.HasValue && ore.HasValue);

            _bonus.gameObject.SetActive(hasResources);
            _bonus.text = Highlight($"({SignedPercent(bonus)})", bonus, bonus > 0 ? PositiveColor : NegativeColor);
        }

        public void SetForecasts(bool visible, int wins, int losses, int winPercent, int lossPercent)
        {
            _forecasts.gameObject.SetActive(visible);
            _forecastRules.gameObject.SetActive(visible);
            if (!visible) return;

            _forecasts.text = $"Ставки: верно {Highlight(wins.ToString(), wins, PositiveColor)} · неверно {Highlight(losses.ToString(), losses, NegativeColor)}";
            _forecastRules.text = $"За верный прогноз {SignedPercent(winPercent)}, за неверный {SignedPercent(-lossPercent)}";
        }

        public void SetMead(bool visible) => _mead.gameObject.SetActive(visible);

        private void Build()
        {
            _content = ExpeditionUi.Rect(transform, "CountdownPrize", 0, 0, 1, 1);
            var layout = _content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.spacing = 2f;

            _craft = Row("SmithPrize");
            _craftAmount = Label(_craft, "IngotAmount");
            _ingots = Icon(_craft, "IngotIcon");
            _craftPlus = Label(_craft, "RecipeSeparator", "+");
            _recipe = Icon(_craft, "RecipeIcon");

            _currency = Row("ResourcePrize");
            _currencyPrefix = Label(_currency, "PrizePrefix");
            _goldAmount = Label(_currency, "GoldAmount");
            _gold = Icon(_currency, "GoldIcon");
            _currencySlash = Label(_currency, "ResourceSeparator", "/");
            _oreAmount = Label(_currency, "OreAmount");
            _ore = Icon(_currency, "OreIcon");
            _bonus = Label(_currency, "PrizeBonus");

            _forecasts = Label(_content, "ForecastResults");
            _forecastRules = Label(_content, "ForecastRules", size: 25f);
            _forecastRules.color = ExpeditionTheme.Muted;
            _mead = Label(_content, "MeadStatus", "Действует Медок", 26f);
            _mead.color = new Color32(0xE6, 0xBD, 0x70, 0xFF);
        }

        private RectTransform Row(string name)
        {
            var row = ExpeditionUi.Rect(_content, name, 0, 0, 1, 1);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 36f;
            var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;
            layout.spacing = 5f;
            return row;
        }

        private static TMP_Text Label(Transform parent, string name, string value = "", float size = 30f)
        {
            var label = ExpeditionUi.Text(parent, name, value, size, 0, 0, 1, 1);
            label.margin = Vector4.zero;
            label.richText = true;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.enableAutoSizing = true;
            label.fontSizeMin = 18f;
            label.fontSizeMax = size;
            return label;
        }

        private static Image Icon(Transform parent, string name)
        {
            var icon = ExpeditionUi.Fill(parent, name, 0, 0, 1, 1, Color.white);
            icon.preserveAspect = true;
            var layout = icon.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = 34f;
            return icon;
        }

        private static void SetIcon(Image image, Sprite sprite)
        {
            image.sprite = sprite;
            image.gameObject.SetActive(sprite != null);
        }

        private static void SetAmount(TMP_Text amount, Image image, int? value, Sprite sprite, string fallback)
        {
            amount.gameObject.SetActive(value.HasValue);
            amount.text = value.HasValue ? $"{value}{(sprite == null ? fallback : "")}" : "";
            SetIcon(image, value.HasValue ? sprite : null);
        }

        private static string SignedPercent(int value) => value > 0 ? $"+{value}%" : value < 0 ? $"−{-(long)value}%" : "0%";
        private static string Highlight(string text, int value, string color) => value == 0 ? text : $"<color={color}><b>{text}</b></color>";
    }
}
