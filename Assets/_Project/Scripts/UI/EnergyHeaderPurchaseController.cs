using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Project.Character;
using Project.Nakama;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>Energy information and the server-backed two-currency purchase dialog.</summary>
    public sealed class EnergyHeaderPurchaseController
    {
        private const int MaxPacks = 50;
        private static readonly Color32 Surface = new(13, 28, 36, 255);
        private static readonly Color32 Cell = new(21, 42, 50, 255);
        private static readonly Color32 Rule = new(66, 91, 96, 255);
        private static readonly Color32 Accent = new(243, 184, 85, 255);
        private static readonly Color32 Ink = new(42, 29, 13, 255);
        private static readonly Color32 Alert = new(251, 155, 140, 255);
        private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

        private readonly Transform _modalParent;
        private readonly Sprite _energySprite, _matterSprite, _goldSprite;
        private readonly Func<CancellationToken, Task> _refreshHeaderAsync;
        private readonly CancellationToken _sceneCt;
        private GameObject _root, _choices, _confirmation;
        private TMP_Text _balance, _recovery, _status, _summary;
        private Button _pay;
        private UnityAction _open;
        private PlayerResourcesRpcResponse _resources;
        private Offer _gold, _matter, _selected;
        private bool _working;
        private int _generation;
        private string _accountScope;

        private sealed class Offer
        {
            public string Mode, Currency;
            public int UnitPrice, UnitEnergy = 100, Count = 1;
            public Button Less, More, Choose;
            public TMP_Text Quantity, Description, Action;
        }

        public EnergyHeaderPurchaseController(Transform modalParent, Sprite energySp, Sprite matterSp, Sprite goldSp,
            Func<CancellationToken, Task> refreshHeaderAsync, CancellationToken sceneCt)
        {
            _modalParent = modalParent;
            _energySprite = energySp;
            _matterSprite = matterSp;
            _goldSprite = goldSp;
            _refreshHeaderAsync = refreshHeaderAsync;
            _sceneCt = sceneCt;
        }

        public void EnsurePlusOnEnergyRow(Transform searchRoot)
        {
            var energy = ExpeditionUi.Find(searchRoot, "Energy");
            if (energy == null) return;
            _open ??= ShowPurchaseDialog;
            var old = energy.Find("EnergyBuyPlus");
            Wire(old != null ? old.GetComponent<Button>() ?? old.GetComponentInChildren<Button>(true) : null);
            var icon = energy.Find("Icon") ?? ExpeditionUi.Find(energy, "Icon");
            if (icon == null) return;
            var image = ExpeditionUi.Ensure<Image>(icon.gameObject);
            var button = ExpeditionUi.Ensure<Button>(icon.gameObject);
            if (button.targetGraphic == null) button.targetGraphic = image;
            Wire(button);
        }

        private void Wire(Button button)
        {
            if (button == null) return;
            if (button.targetGraphic == null) button.targetGraphic = button.GetComponentInChildren<Graphic>(true);
            if (button.targetGraphic != null) button.targetGraphic.raycastTarget = true;
            foreach (var label in button.GetComponentsInChildren<Text>(true)) label.raycastTarget = false;
            foreach (var label in button.GetComponentsInChildren<TMP_Text>(true)) label.raycastTarget = false;
            button.onClick.RemoveListener(_open);
            button.onClick.AddListener(_open);
        }

        public void ShowPurchaseDialog()
        {
            Build();
            if (_root == null || _working) return;
            _accountScope = LocalAccountCacheScope.Current;
            PlayerResourcesService.TryReadCached(out _resources);
            _gold.Count = _matter.Count = 1;
            ShowOffers();
            SetStatus(null);
            Draw();
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            _ = RefreshAsync(++_generation);
        }

        private async Task RefreshAsync(int generation)
        {
            PlayerResourcesRpcResponse current = null;
            try { current = await PlayerResourcesService.GetAsync(_sceneCt); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_root != null && generation == _generation && SameAccount() && _resources == null)
                    SetStatus("Не удалось загрузить запасы. Откройте окно ещё раз.", true);
            }
            catch (OperationCanceledException) { return; }
            if (_root == null || generation != _generation || _working) return;
            if (!SameAccount()) { Close(); return; }
            if (current is { ok: true }) _resources = current;
            else if (_resources == null) SetStatus("Не удалось загрузить запасы. Откройте окно ещё раз.", true);
            Draw();
        }

        private void Build()
        {
            if (_root != null || _modalParent == null) return;
            var root = ExpeditionUi.Rect(_modalParent, "EnergyBuyDialog", 0, 0, 1, 1);
            _root = root.gameObject;
            var dim = ExpeditionUi.Fill(root, "Dim", 0, 0, 1, 1, new Color(0, .03f, .05f, .77f));
            dim.raycastTarget = true;
            dim.gameObject.AddComponent<Button>().onClick.AddListener(Close);
            var safe = ExpeditionUi.Rect(root, "EnergySafeArea", 0, 0, 1, 1);
            safe.gameObject.AddComponent<ExpeditionSafeArea>();
            var panel = ExpeditionUi.Fill(safe, "EnergyPanel", .07f, .234f, .93f, .782f, Surface);
            panel.raycastTarget = true;
            var sheet = panel.rectTransform;
            ExpeditionUi.Fill(sheet, "Accent", 0, .994f, 1, 1, Accent);
            Picture(sheet, "EnergyIcon", _energySprite ?? ExpeditionTheme.Icon("energy"), .063f, .875f, .132f, .967f);
            Title(sheet, "Title", "Запас энергии", 52, .16f, .875f, .83f, .968f);
            FlatButton(sheet, "Close", "×", .855f, .875f, .947f, .963f, Close, false, 45);

            _balance = Label(sheet, "Balance", "", 33, .064f, .798f, .936f, .865f);
            _balance.color = Accent;
            _recovery = Label(sheet, "EnergyRecoveryHint", "", 29, .064f, .693f, .936f, .796f);
            _recovery.color = ExpeditionTheme.Muted;
            ExpeditionUi.Fill(sheet, "Divider", .063f, .685f, .937f, .688f, Rule);

            var choices = ExpeditionUi.Rect(sheet, "EnergyOffers", .06f, .125f, .94f, .674f);
            _choices = choices.gameObject;
            _matter = BuildOffer(choices, "matter", "ед. материи", "За материю", 1, _matterSprite, .52f, 1);
            _gold = BuildOffer(choices, "gold", "золота", "За золото", 1000, _goldSprite, 0, .48f);
            var confirm = ExpeditionUi.Rect(sheet, "ConfirmPurchase", .06f, .125f, .94f, .666f);
            _confirmation = confirm.gameObject;
            Title(confirm, "ConfirmTitle", "Подтвердить покупку", 39, .015f, .72f, .985f, .959f);
            _summary = Label(confirm, "Summary", "", 36, .015f, .34f, .985f, .71f);
            _pay = FlatButton(confirm, "Pay", "Купить", .485f, .03f, .98f, .28f, Buy, true, 33);
            FlatButton(confirm, "Back", "Назад", .015f, .03f, .45f, .28f, () => { if (!_working) ShowOffers(); }, false, 31);
            _status = Label(sheet, "PurchaseStatus", "", 25, .065f, .021f, .935f, .118f);
            _root.SetActive(false);
        }

        private Offer BuildOffer(Transform host, string mode, string currency, string title, int unitPrice,
            Sprite art, float y0, float y1)
        {
            var card = ExpeditionUi.Fill(host, "Offer-" + mode, 0, y0, 1, y1, Cell).rectTransform;
            Picture(card, "Currency", art, .037f, .57f, .126f, .91f);
            Title(card, "OfferTitle", title, 38, .153f, .55f, .62f, .91f);
            var offer = new Offer { Mode = mode, Currency = currency, UnitPrice = unitPrice };
            offer.Description = Label(card, "OfferCost", "", 27, .044f, .09f, .56f, .46f);
            offer.Description.color = ExpeditionTheme.Muted;
            var stepper = ExpeditionUi.Fill(card, "Stepper", .654f, .58f, .963f, .905f, Surface).rectTransform;
            offer.Less = FlatButton(stepper, "Minus", "−", 0, 0, .31f, 1, () => Change(offer, -1), false, 42, true);
            offer.Quantity = Label(stepper, "Count", "1", 30, .31f, 0, .69f, 1, TextAlignmentOptions.Center);
            offer.More = FlatButton(stepper, "Plus", "+", .69f, 0, 1, 1, () => Change(offer, 1), false, 39, true);
            offer.Choose = FlatButton(card, "Select", "Выбрать", .565f, .087f, .963f, .453f, () => Pick(offer), true, 28);
            offer.Action = offer.Choose.GetComponentInChildren<TMP_Text>();
            return offer;
        }

        private static TMP_Text Label(Transform parent, string name, string content, float size,
            float x0, float y0, float x1, float y1, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var text = ExpeditionUi.Text(parent, name, content, size, x0, y0, x1, y1, alignment);
            text.enableAutoSizing = true;
            text.fontSizeMin = size * .75f;
            text.fontSizeMax = size;
            text.raycastTarget = false;
            return text;
        }

        private static TMP_Text Title(Transform parent, string name, string value, float size, float x0, float y0, float x1, float y1)
        {
            var label = Label(parent, name, value, size, x0, y0, x1, y1);
            label.fontStyle = FontStyles.Bold;
            return label;
        }

        private static void Picture(Transform parent, string name, Sprite sprite, float x0, float y0, float x1, float y1)
        {
            if (sprite == null) return;
            var image = ExpeditionUi.Fill(parent, name, x0, y0, x1, y1, Color.white);
            image.sprite = sprite;
            image.preserveAspect = true;
        }

        private static Button FlatButton(Transform parent, string name, string value, float x0, float y0, float x1, float y1,
            UnityAction click, bool highlighted, float size, bool step = false)
        {
            var image = ExpeditionUi.Fill(parent, name, x0, y0, x1, y1, Color.white);
            image.raycastTarget = true;
            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = highlighted ? Accent : step ? Surface : Rule;
            colors.highlightedColor = highlighted ? new Color32(255, 214, 144, 255) : new Color32(55, 79, 86, 255);
            colors.pressedColor = highlighted ? new Color32(218, 153, 58, 255) : new Color32(20, 44, 54, 255);
            colors.selectedColor = colors.normalColor;
            colors.disabledColor = step ? Surface : new Color32(48, 64, 68, 255);
            button.colors = colors;
            button.onClick.AddListener(click);
            var label = Label(image.transform, "Caption", value, size, .04f, .015f, .96f, .985f, TextAlignmentOptions.Center);
            label.color = highlighted ? Ink : ExpeditionTheme.Ivory;
            label.fontStyle = FontStyles.Bold;
            return button;
        }

        private int MaxQuantity(Offer offer)
        {
            if (_resources is not { ok: true }) return 0;
            var wallet = offer.Mode == "matter" ? _resources.matter : _resources.gold;
            var room = Math.Max(0, _resources.energy_max - _resources.energy);
            return (int)Math.Min(MaxPacks, Math.Min(room / offer.UnitEnergy, Math.Max(0L, wallet) / offer.UnitPrice));
        }

        private void Draw()
        {
            if (_root == null) return;
            var terms = _resources?.energy_purchase;
            UpdateOfferTerms(_matter, Math.Max(1, terms?.matter_cost ?? 1), Math.Max(1, terms?.matter_grant ?? 100));
            UpdateOfferTerms(_gold, Math.Max(1, terms?.gold_cost ?? 1000), Math.Max(1, terms?.gold_grant ?? 100));
            var visible = PlayerResourcesService.ForDisplay(_resources);
            _balance.text = visible is { ok: true } r ? $"Сейчас: {Number(r.energy)} из {Number(r.energy_max)}" : "Сейчас: —";
            var cap = _resources?.energy_regen_cap ?? 0;
            var tick = _resources?.energy_regen_seconds ?? 0;
            _recovery.text = cap > 0
                ? $"Восстановление до {Number(cap)} ед.\n+1 ед. {RecoveryInterval(tick > 0 ? tick : 60)}"
                : "Загружаем предел и скорость восстановления…";
            DrawOffer(_matter);
            DrawOffer(_gold);
            _pay.interactable = !_working && _selected != null && _selected.Count <= MaxQuantity(_selected);
        }

        private void DrawOffer(Offer offer)
        {
            var max = MaxQuantity(offer);
            if (_selected != offer) offer.Count = Mathf.Clamp(offer.Count, 1, Math.Max(1, max));
            offer.Quantity.text = offer.Count.ToString(Ru);
            offer.Description.text = $"{Number((long)offer.UnitPrice * offer.Count)} {offer.Currency}  →  +{Number((long)offer.UnitEnergy * offer.Count)}";
            offer.Less.interactable = !_working && offer.Count > 1;
            offer.More.interactable = !_working && offer.Count < max;
            offer.Less.GetComponentInChildren<TMP_Text>().color = offer.Less.interactable ? ExpeditionTheme.Ivory : ExpeditionTheme.Muted;
            offer.More.GetComponentInChildren<TMP_Text>().color = offer.More.interactable ? ExpeditionTheme.Ivory : ExpeditionTheme.Muted;
            offer.Choose.interactable = !_working && max > 0;
            offer.Action.text = max > 0 ? "Выбрать" : _resources == null ? "Загрузка…" :
                _resources.energy_max - _resources.energy < offer.UnitEnergy ? "Мало места" : "Не хватает";
            offer.Action.color = offer.Choose.interactable ? Ink : ExpeditionTheme.Muted;
        }

        private void UpdateOfferTerms(Offer offer, int cost, int grant)
        {
            if (offer.UnitPrice == cost && offer.UnitEnergy == grant) return;
            if (_selected == offer && !_working)
            {
                ShowOffers();
                SetStatus("Условия покупки обновились. Выберите предложение ещё раз.");
            }
            offer.UnitPrice = cost;
            offer.UnitEnergy = grant;
        }

        private void Change(Offer offer, int delta)
        {
            if (_working) return;
            offer.Count = Mathf.Clamp(offer.Count + delta, 1, Math.Max(1, MaxQuantity(offer)));
            Draw();
        }

        private void Pick(Offer offer)
        {
            if (!SameAccount()) { Close(); return; }
            if (_working || offer.Count > MaxQuantity(offer)) return;
            _selected = offer;
            _choices.SetActive(false);
            _confirmation.SetActive(true);
            _summary.text = $"Получите: +{Number((long)offer.UnitEnergy * offer.Count)} энергии\nСтоимость: {Number((long)offer.UnitPrice * offer.Count)} {offer.Currency}";
            SetStatus(null);
            Draw();
        }

        private void ShowOffers()
        {
            _selected = null;
            _choices.SetActive(true);
            _confirmation.SetActive(false);
            SetStatus(null);
        }

        private async void Buy()
        {
            var offer = _selected;
            if (_accountScope == null || !SameAccount()) { Close(); return; }
            if (_working || offer == null || offer.Count > MaxQuantity(offer)) return;
            var amount = offer.Count;
            var unitCost = offer.UnitPrice;
            var unitGrant = offer.UnitEnergy;
            ++_generation;
            _working = true;
            PlayerResourcesService.DisplayChanged += Draw;
            Draw();
            SetStatus("Подтверждаем покупку…");
            var mustRefresh = false;
            try
            {
                var response = await PlayerResourcesService.BuyEnergyAsync(offer.Mode, amount, unitCost, unitGrant, _sceneCt);
                if (_root == null || !SameAccount()) return;
                if (response is { ok: true })
                {
                    _resources = response;
                    ShowOffers();
                    SetStatus($"Зачислено +{Number((long)unitGrant * amount)} энергии.");
                    if (_refreshHeaderAsync != null) _ = RefreshHeaderSafelyAsync();
                }
                else
                {
                    ShowOffers();
                    SetStatus(PurchaseError(response?.err), true);
                    _resources = null;
                    mustRefresh = true;
                }
            }
            catch (OperationCanceledException)
            {
                _resources = null;
            }
            catch (Exception)
            {
                if (_root != null && SameAccount())
                {
                    ShowOffers();
                    SetStatus("Не удалось подтвердить покупку. Проверьте запасы перед повтором.", true);
                    _resources = null;
                    mustRefresh = true;
                }
            }
            finally
            {
                PlayerResourcesService.DisplayChanged -= Draw;
                _working = false;
                if (!SameAccount()) Close();
                else
                {
                    Draw();
                    if (mustRefresh && _root != null) _ = RefreshAsync(++_generation);
                }
            }
        }

        private async Task RefreshHeaderSafelyAsync()
        {
            try { await _refreshHeaderAsync(_sceneCt); }
            catch (Exception) { }
        }

        private static string PurchaseError(string error) => error switch
        {
            "energy_full" => "В запасе не хватает места для выбранного количества.",
            "not_enough_gold" => "Не хватает золота.",
            "not_enough_matter" => "Не хватает материи.",
            "energy_quote_changed" => "Условия покупки обновились. Проверьте новые цены и выберите предложение ещё раз.",
            _ => "Не удалось подтвердить покупку. Проверьте запасы перед повтором."
        };

        private void SetStatus(string status, bool warning = false)
        {
            if (_status == null) return;
            _status.text = status ?? "";
            _status.color = warning ? Alert : ExpeditionTheme.Muted;
        }

        private void Close()
        {
            if (_working || _root == null) return;
            ++_generation;
            _root.SetActive(false);
        }

        private bool SameAccount() => string.Equals(_accountScope, LocalAccountCacheScope.Current, StringComparison.Ordinal);

        private static string Number(long n) => n.ToString("N0", Ru);
        private static string RecoveryInterval(int seconds) => seconds % 60 == 0
            ? $"за {seconds / 60} мин." : $"за {seconds} сек.";
    }
}
