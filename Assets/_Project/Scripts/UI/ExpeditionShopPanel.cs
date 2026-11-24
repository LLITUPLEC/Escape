using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Project.Character;
using Project.Character.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>The shelter quartermaster's shelves. Prices and rewards come from the server quote.</summary>
    public sealed class ExpeditionShopPanel : MonoBehaviour
    {
        private const string FrameResources = "Expedition/Shop/Frames/";
        private readonly Dictionary<string, Button> _tabs = new();
        private readonly Dictionary<string, TMP_Text> _balances = new();
        private readonly List<(Button Button, ShopService.Offer Offer, GameObject Price, TMP_Text RecipeStatus)> _buttons = new();
        private string _tab = "bundles", _shownCatalog, _fixtureMessage;
        private ShopService.State _fixture;
        private Action<ShopService.Offer> _fixturePurchase;
        private CancellationTokenSource _cts;
        private RectTransform _content, _payment, _confirmation;
        private ShopPurchaseConfirmation _quote;
        private readonly object _fixtureOwner = new();
        private TMP_Text _status;
        private ItemCatalog _catalog;
        private ScrollRect _scroll;
        private Sprite _tabFrame, _productFrame;
        public static void Open()
        {
            if (FindFirstObjectByType<ExpeditionShopPanel>() != null) return;
            var host = GameObject.Find("ExpeditionModalHost")?.GetComponent<Canvas>()?.rootCanvas;
            if (host == null) host = GameObject.Find("ExpeditionScenePageHost")?.GetComponentInParent<Canvas>()?.rootCanvas;
            if (host == null) host = FindObjectsByType<Canvas>(FindObjectsSortMode.None).FirstOrDefault(c => c.isRootCanvas && c.gameObject.activeInHierarchy && c.name != "ServerConnectionNotice");
            if (host != null) Open(host.transform);
        }
        public static ExpeditionShopPanel Open(Transform host, ShopService.State fixture = null, ItemCatalog catalog = null, Action<ShopService.Offer> fixturePurchase = null)
        {
            var root = ExpeditionUi.Rect(host, "ExpeditionShopModal", 0, 0, 1, 1).gameObject;
            var view = root.AddComponent<ExpeditionShopPanel>(); view._fixture = fixture; view._fixturePurchase = fixturePurchase;
            view._catalog = catalog ?? Resources.FindObjectsOfTypeAll<ItemCatalog>().FirstOrDefault(c => c.Get("ingot_green") != null);
            view.Build(); view.Refresh();
            if (fixture == null) _ = ShopService.RefreshAsync(view._cts.Token);
            return view;
        }
        public static Sprite TokenIcon => Resources.Load<Sprite>("Expedition/Shop/0313/global_boss_teleport") ?? ExpeditionTheme.Icon("energy");
        private void Build()
        {
            _cts = new CancellationTokenSource();
            if (_fixture == null)
            {
                ShopService.Changed += Refresh;
                PlayerResourcesService.DisplayChanged += RenderBalances;
            }
            _tabFrame = Resources.Load<Sprite>(FrameResources + "shelf-tab");
            _productFrame = Resources.Load<Sprite>(FrameResources + "product-frame");
            ExpeditionUi.Fill(transform, "ShopShade", 0, 0, 1, 1, new Color(0, 0, 0, .88f)).raycastTarget = true;
            var safe = ExpeditionUi.Rect(transform, "ShopSafeArea", 0, 0, 1, 1); safe.gameObject.AddComponent<ExpeditionSafeArea>();
            var panel = ExpeditionShelterSurface.Inset(safe, "ShopPanel", ExpeditionShelterSurface.Timber, .025f, .035f, .975f, .965f);
            ExpeditionShelterSurface.Illustration(panel, "QuartermasterCounter", "shelter-merchant", .01f, .785f, .99f, .993f);
            var sign = ExpeditionShelterSurface.Inset(panel, "ShopSign", ExpeditionShelterSurface.Timber, .048f, .792f, .69f, .856f);
            Label(sign, "ShopTitle", "ЛАВКА УБЕЖИЩА", 43, .05f, .06f, .95f, .94f).fontStyle = FontStyles.Bold;
            ExpeditionUi.Button(panel, "ShopClose", "×", .891f, .924f, .971f, .978f, () => Destroy(gameObject), false, 42);
            var currency = new[] { "gold", "ore", "matter" };
            for (var i = 0; i < currency.Length; i++)
            {
                var x = .045f + i * .308f;
                var pill = ExpeditionShelterSurface.Inset(panel, "ShopBalance-" + currency[i], new Color32(24, 20, 17, 255), x, .721f, x + .292f, .775f);
                Picture(pill, "Currency", ExpeditionResourceIcons.Get(currency[i]), .035f, .11f, .25f, .89f);
                _balances[currency[i]] = Label(pill, "Balance", "—", 29, .28f, .10f, .95f, .90f); _balances[currency[i]].fontStyle = FontStyles.Bold;
            }
            var ids = new[] { "bundles", "resources", "supplies", "rub" }; var names = new[] { "Наборы", "Ресурсы", "Припасы", "За рубли" };
            var icons = new[] { ExpeditionTheme.Icon("bag"), ExpeditionResourceIcons.Get("ore"), TokenIcon, ExpeditionResourceIcons.Get("matter") };
            for (var i = 0; i < ids.Length; i++)
            {
                var id = ids[i]; var x = .045f + i * .231f;
                var tab = ExpeditionUi.Button(panel, "ShopTab-" + id, names[i], x, .644f, x + .217f, .709f, () => SelectTab(id), false, 24);
                if (_tabFrame != null)
                {
                    ApplyFrame((Image)tab.targetGraphic, _tabFrame, 25);
                    var colors = tab.colors;
                    colors.normalColor = Color.white;
                    colors.highlightedColor = new Color(1f, .96f, .86f);
                    colors.pressedColor = new Color(.79f, .74f, .67f);
                    colors.selectedColor = Color.white;
                    tab.colors = colors;
                }
                Fit(tab, 24);
                var label = tab.GetComponentInChildren<TMP_Text>();
                label.textWrappingMode = TextWrappingModes.NoWrap;
                ExpeditionUi.SetRect(label.rectTransform, .08f, .10f, .92f, .41f);
                Picture(tab.transform, "ShelfSignIcon", icons[i], .29f, .43f, .71f, .89f);
                _tabs[id] = tab;
            }
            var frame = ExpeditionShelterSurface.Inset(panel, "ShopCabinet", new Color32(23, 18, 16, 255), .035f, .112f, .965f, .632f);
            var viewport = ExpeditionUi.Rect(frame, "ShopViewport", .006f, .007f, .994f, .993f);
            viewport.gameObject.AddComponent<RectMask2D>();
            var hit = viewport.gameObject.AddComponent<Image>(); hit.color = Color.clear; hit.raycastTarget = true;
            _content = ExpeditionUi.Rect(viewport, "ShopProducts", 0, 0, 1, 1);
            _content.anchorMin = new Vector2(0, 1); _content.anchorMax = Vector2.one; _content.pivot = new Vector2(.5f, 1); _content.anchoredPosition = Vector2.zero;
            _scroll = viewport.gameObject.AddComponent<ScrollRect>(); _scroll.viewport = viewport; _scroll.content = _content;
            _scroll.horizontal = false; _scroll.vertical = true; _scroll.movementType = ScrollRect.MovementType.Clamped; _scroll.scrollSensitivity = 36;
            _status = Label(panel, "ShopStatus", "Загружаем витрину…", 21, .055f, .025f, .73f, .10f);
            var refresh = ExpeditionUi.Button(panel, "ShopRefresh", "Обновить", .755f, .04f, .951f, .105f, () =>
            { _shownCatalog = null; if (_fixture != null) Refresh(); else _ = ShopService.RefreshAsync(_cts.Token); }, false, 22); Fit(refresh, 22);
            if (Application.isPlaying) panel.gameObject.AddComponent<ExpeditionPanelArrival>();
        }
        public void SelectTab(string tab)
        {
            if (!_tabs.ContainsKey(tab)) return;
            if (tab == _tab)
            {
                _scroll.StopMovement();
                _scroll.verticalNormalizedPosition = 1;
                return;
            }
            _tab = tab;
            _shownCatalog = null;
            Refresh();
            if (Application.isPlaying) ExpeditionUi.Ensure<ExpeditionPanelArrival>(_content.gameObject).Play();
        }
        private void Refresh()
        {
            if (_content == null) return;
            var state = _fixture ?? ShopService.Current; var busy = _fixture == null && ShopService.Busy;
            foreach (var pair in _tabs)
            {
                var selected = pair.Key == _tab;
                var tab = pair.Value;
                var text = tab.GetComponentInChildren<TMP_Text>();
                text.color = selected ? ExpeditionTheme.Amber : ExpeditionTheme.Ivory;
                text.fontStyle = selected ? FontStyles.Bold : FontStyles.Normal;
                if (_tabFrame != null)
                {
                    tab.targetGraphic.color = selected ? Color.white : new Color(.65f, .72f, .74f);
                }
                else
                {
                    var marker = tab.transform.Find("SelectedTab");
                    if (marker == null) marker = ExpeditionUi.Fill(tab.transform, "SelectedTab", .06f, .015f, .94f, .055f, ExpeditionTheme.Amber).transform;
                    marker.gameObject.SetActive(selected);
                }
            }
            if (!ShopService.Valid(state))
            {
                DismissConfirmation(true);
                foreach (var balance in _balances.Values) balance.text = "—";
                foreach (Transform child in _content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
                _buttons.Clear(); _shownCatalog = null;
                _status.text = _fixtureMessage ?? ShopService.Error ?? "Загружаем витрину…"; return;
            }
            RenderBalances();
            var rulesKey=state.consumable_rules==null?"":string.Join("|",state.consumable_rules.Select(rule=>rule?.terms??""));
            var shownKey=state.catalog_version+"/"+_tab+"/"+rulesKey;
            if (_shownCatalog != shownKey)
            {
                _shownCatalog = shownKey; BuildProducts(state.offers.Where(o => o.tab == _tab).ToArray());
            }
            var pending = _fixture == null ? ShopService.PendingOfferId : null;
            foreach (var entry in _buttons)
            {
                var owned = state.offers.Any(o => o.id == entry.Offer.id && o.recipe_owned);
                var retry = pending == entry.Offer.id;
                entry.Price.SetActive(!owned);
                entry.RecipeStatus.gameObject.SetActive(owned);
                if (owned) entry.RecipeStatus.text = retry ? "Проверить покупку" : "Чертёж получен";
                entry.Button.interactable = entry.Offer.currency == "rub" || !busy && (retry || !owned && pending == null);
            }
            var receipt = state.receipt;
            _status.text = _fixtureMessage ?? (_fixture == null ? ShopService.Error : null) ?? (busy ? "Подтверждаем покупку…" : receipt?.pending_items?.Length > 0 ? "Покупка получена. Предметы ждут места в инвентаре." : receipt != null ? "Покупка получена. Припасы уже у вас." : "");
            _status.color = _status.text == ShopService.PaymentMessage ? ExpeditionTheme.Amber : ExpeditionTheme.Muted;
        }
        private void BuildProducts(ShopService.Offer[] offers)
        {
            foreach (Transform child in _content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            _buttons.Clear(); _scroll.StopMovement(); _scroll.verticalNormalizedPosition = 1;
            var compact = _tab == "bundles";
            var height = compact ? 306f : 372f;
            var featuredHeight = compact ? 330f : 370f;
            const float gap = 16f;
            var featured = offers.FirstOrDefault(o => o.featured);
            var top = 8f;
            if (featured != null)
            {
                BuildCard(featured, .012f, .988f, top, featuredHeight, true, compact);
                top += featuredHeight + gap;
            }
            var rest = offers.Where(o => !ReferenceEquals(o, featured)).ToArray();
            for (var i = 0; i < rest.Length; i++)
            {
                var column = i % 2; var row = i / 2;
                BuildCard(rest[i], column == 0 ? .012f : .512f, column == 0 ? .488f : .988f,
                    top + row * (height + gap), height, false, compact);
            }
            _content.sizeDelta = new Vector2(0, top + Mathf.CeilToInt(rest.Length / 2f) * (height + gap) + 8);
            _content.anchoredPosition = Vector2.zero;
        }
        private void BuildCard(ShopService.Offer offer, float x0, float x1, float top, float height, bool featured, bool compact)
        {
            var name = "ShopOffer-" + offer.id;
            RectTransform card;
            if (_productFrame != null)
            {
                var frame = ExpeditionUi.Fill(_content, name, x0, 0, x1, 1, Color.white);
                ApplyFrame(frame, _productFrame, 24);
                card = frame.rectTransform;
            }
            else
            {
                card = ExpeditionShelterSurface.Inset(_content, name, ExpeditionShelterSurface.Timber, x0, 0, x1, 1);
                ExpeditionUi.Fill(card, "ShelfFront", .006f, .007f, .994f, .033f, new Color32(106, 64, 35, 255));
                ExpeditionUi.Fill(card, "ShelfEdge", .008f, .029f, .992f, .037f, ExpeditionShelterSurface.Brass);
            }
            card.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Top, top, height);
            var accent = offer.currency == "rub" ? new Color32(176, 147, 222, 255) : offer.currency == "gold" ? ExpeditionTheme.Amber : new Color32(101, 204, 208, 255);

            if (compact) BuildBundleContents(card, offer, featured, accent);
            else BuildProductArtwork(card, offer, featured, accent);

            var button = ExpeditionUi.Button(card, "ShopBuy-" + offer.id, "", featured ? (compact ? .70f : .32f) : .10f,
                .035f, featured ? (compact ? .955f : .68f) : .90f, compact && featured ? .175f : .205f, () => Purchase(offer), true, 25);
            var old = button.GetComponentInChildren<TMP_Text>(); if (old != null) old.gameObject.SetActive(false);
            var price = ExpeditionUi.Rect(button.transform, "BuyPrice", 0, 0, 1, 1);
            if (offer.ore_price > 0)
                DrawMixedPrice(price, offer, "Price", new Color32(34, 28, 18, 255), 23);
            else
            {
                if (offer.currency != "rub") Picture(price, "PriceCurrency", ExpeditionResourceIcons.Get(offer.currency), .05f, .12f, .29f, .88f);
                Label(price, "PriceValue", Number(offer.price) + (offer.currency == "rub" ? " ₽" : ""), 26, offer.currency == "rub" ? .05f : .30f, .07f, .95f, .93f, TextAlignmentOptions.Center).color = new Color32(34, 28, 18, 255);
            }
            var recipeStatus = Label(button.transform, "RecipeStatus", "", 23, .05f, .07f, .95f, .93f, TextAlignmentOptions.Center);
            recipeStatus.color = new Color32(26, 21, 16, 255);
            recipeStatus.gameObject.SetActive(false);
            _buttons.Add((button, offer, price.gameObject, recipeStatus));
        }
        private void BuildBundleContents(Transform card, ShopService.Offer offer, bool featured, Color accent)
        {
            var title = Label(card, "OfferTitle", offer.title, featured ? 32 : 27, featured ? .255f : .055f, featured ? .735f : .71f, .955f, featured ? .94f : .91f); title.fontStyle = FontStyles.Bold;
            var description = Label(card, "OfferDescription", offer.description, featured ? 22 : 20, featured ? .255f : .055f, featured ? .51f : .52f, .955f, featured ? .735f : .71f); description.color = ExpeditionTheme.Muted;
            if (!string.IsNullOrEmpty(offer.badge))
            {
                var badge = Label(card, "OfferBadge", offer.badge, featured ? 18 : 16, .055f, .905f, featured ? .24f : .95f, .969f);
                badge.color = accent; badge.alignment = featured ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineRight;
            }
            if (featured) Picture(card, "FeaturedArt", MainIcon(offer), .035f, .20f, .235f, .89f);
            BuildRewards(card, offer, featured ? .25f : .05f, featured ? .185f : .225f, .955f, featured ? .505f : .52f);
            if (featured) Label(card, "PriceHint", offer.currency == "rub" ? "НАБОР ДЛЯ УБЕЖИЩА" : offer.currency == "gold" ? "ОДНА ПОПЫТКА БОЯ" : "ПРИПАСЫ ЗА МАТЕРИЮ", 18, .255f, .035f, .68f, .17f).color = accent;
        }
        private void BuildProductArtwork(Transform card, ShopService.Offer offer, bool featured, Color accent)
        {
            var hasBadge = !string.IsNullOrEmpty(offer.badge);
            var title = Label(card, "OfferTitle", offer.title, featured ? 35 : 30, .045f, .785f, .955f,
                hasBadge ? .899f : .955f, TextAlignmentOptions.Center);
            title.fontStyle = FontStyles.Bold;
            title.overflowMode = TextOverflowModes.Ellipsis;
            if (hasBadge)
            {
                var badge = Label(card, "OfferBadge", offer.badge, 18, .07f, .906f, .93f, .967f, TextAlignmentOptions.Center);
                badge.color = accent;
            }
            var rewards = Rewards(offer);
            if (rewards.Count == 0) return;
            var inset = featured ? .10f : .036f;
            var width = (1f - 2f * inset) / rewards.Count;
            for (var i = 0; i < rewards.Count; i++)
            {
                var reward = rewards[i];
                var left = inset + width * i;
                var product = ExpeditionUi.Rect(card, "ShopReward-" + reward.Id, left, .215f, left + width, .793f);
                Picture(product, "RewardIcon", Icon(reward.Id), .035f, .238f, .965f, .985f);
                var amount = Label(product, "RewardAmount", "×" + Number(reward.Amount), 38, .03f, .012f, .97f, .25f, TextAlignmentOptions.Center);
                amount.color = ExpeditionTheme.Ivory;
                amount.fontStyle = FontStyles.Bold;
                amount.textWrappingMode = TextWrappingModes.NoWrap;
            }
        }
        private void DrawMixedPrice(Transform parent, ShopService.Offer offer, string prefix, Color color, int fontSize)
        {
            Picture(parent, prefix + "Currency", ExpeditionResourceIcons.Get("gold"), .03f, .13f, .19f, .87f);
            Label(parent, prefix + "Value", Number(offer.price), fontSize, .19f, .07f, .48f, .93f, TextAlignmentOptions.Center).color = color;
            Picture(parent, prefix + "OreIcon", ExpeditionResourceIcons.Get("ore"), .51f, .13f, .67f, .87f);
            Label(parent, prefix + "OreValue", Number(offer.ore_price), fontSize, .67f, .07f, .97f, .93f, TextAlignmentOptions.Center).color = color;
        }
        private static void ApplyFrame(Image image, Sprite sprite, float cornerSize)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            var border = sprite.border;
            var largestBorder = Mathf.Max(Mathf.Max(border.x, border.y), Mathf.Max(border.z, border.w));
            image.pixelsPerUnitMultiplier = Mathf.Max(1f, largestBorder / cornerSize);
            image.color = Color.white;
        }
        private void BuildRewards(Transform parent, ShopService.Offer offer, float x0, float y0, float x1, float y1)
        {
            var rewards = Rewards(offer);
            var width = (x1 - x0) / Math.Max(1, rewards.Count);
            for (var i = 0; i < rewards.Count; i++)
            {
                var entry = rewards[i]; var root = ExpeditionUi.Rect(parent, "ShopReward-" + entry.Id, x0 + width * i, y0, x0 + width * (i + 1), y1);
                ExpeditionUi.Fill(root, "Felt", .04f, .03f, .96f, .97f, new Color32(19, 34, 32, 255));
                Picture(root, "RewardIcon", Icon(entry.Id), .10f, .40f, .90f, .98f);
                var count = Label(root, "RewardAmount", "×" + Number(entry.Amount), rewards.Count > 4 ? 21 : 25, .015f, .015f, .985f, .395f, TextAlignmentOptions.Center); count.fontStyle = FontStyles.Bold;
            }
        }
        private Sprite MainIcon(ShopService.Offer offer) => offer.items?.Any(i => i.def_id == "global_boss_teleport") == true ? TokenIcon : offer.matter > 0 ? ExpeditionResourceIcons.Get("matter") : offer.items?.Length == 1 ? Icon(offer.items[0].def_id) : ExpeditionTheme.Icon("inventory") ?? ExpeditionResourceIcons.Get("gold");
        private Sprite Icon(string id)
        {
            if (id == "global_boss_teleport") return TokenIcon;
            if (id == "gold" || id == "ore" || id == "matter" || id == "energy") return ExpeditionResourceIcons.Get(id);
            if (ConsumablePresentation.IsKnown(id)) return ConsumablePresentation.Icon(id);
            var definition = _catalog?.Get(id); return definition != null ? _catalog.GetDisplayIcon(definition) : ExpeditionTheme.Icon("inventory");
        }
        private void Purchase(ShopService.Offer offer)
        {
            if (_confirmation != null || _payment != null) return;
            _quote = _fixture == null ? ShopService.PreparePurchase(offer.id) :
                new ShopPurchaseConfirmation(offer, _fixture.catalog_version, _fixture.next_sequence, "offline-shop-fixture", 1, _fixtureOwner);
            if (_quote == null) { Refresh(); return; }
            ShowConfirmation(_quote);
        }
        private void ShowConfirmation(ShopPurchaseConfirmation quote)
        {
            var offer = quote.Offer;
            _confirmation = ExpeditionUi.Rect(transform, "ShopPurchaseConfirmation", 0, 0, 1, 1);
            ExpeditionUi.Fill(_confirmation, "ConfirmationShade", 0, 0, 1, 1, new Color(0, 0, 0, .90f)).raycastTarget = true;
            var panel = ExpeditionShelterSurface.Inset(_confirmation, "ConfirmationCard", ExpeditionShelterSurface.Timber, .065f, .12f, .935f, .88f);
            Label(panel, "ConfirmationKicker", quote.IsRetry ? "ПРОВЕРКА ПОКУПКИ" : "ПОДТВЕРЖДЕНИЕ ПОКУПКИ", 21, .055f, .933f, .86f, .975f).color = ExpeditionTheme.Amber;
            Label(panel, "ConfirmationOfferTitle", offer.title, 35, .055f, .835f, .945f, .925f).fontStyle = FontStyles.Bold;
            Label(panel, "ConfirmationHint", quote.IsRetry ? "Проверим прежний запрос. Повторного списания не будет." : offer.description,
                24, .055f, .745f, .945f, .835f).color = ExpeditionTheme.Muted;
            BuildConfirmationRewards(panel, offer);
            var cost = ExpeditionShelterSurface.Inset(panel, "ConfirmationTotal", new Color32(23, 18, 16, 255), .055f, .235f, .945f, .325f);
            Label(cost, "ConfirmationTotalLabel", "ИТОГО К ОПЛАТЕ", 24, .035f, .12f, offer.ore_price > 0 ? .39f : .60f, .88f).fontStyle = FontStyles.Bold;
            if (offer.ore_price > 0)
                DrawMixedPrice(ExpeditionUi.Rect(cost, "ConfirmationPrice", .39f, 0, .985f, 1), offer, "Confirmation", Color.white, 28);
            else
            {
                if (offer.currency != "rub") Picture(cost, "ConfirmationCurrency", ExpeditionResourceIcons.Get(offer.currency), .61f, .13f, .73f, .87f);
                Label(cost, "ConfirmationPrice", Number(offer.price) + (offer.currency == "rub" ? " ₽" : ""), 33, offer.currency == "rub" ? .63f : .74f, .10f, .965f, .90f, TextAlignmentOptions.Center).fontStyle = FontStyles.Bold;
            }
            var state = _fixture ?? ShopService.Current;
            var available = offer.currency == "matter" ? state.wallet.matter : state.wallet.gold;
            var balance = quote.IsRetry ? "Состав и цена прежнего запроса сохранены." : offer.currency == "rub" ? "Оплата в рублях. Никаких списаний до подтверждения." :
                available < offer.price ? "Недостаточно " + (offer.currency == "matter" ? "материи" : "золота") + ": у вас " + Number(available) :
                offer.ore_price > state.wallet.ore ? "Недостаточно руды: у вас " + Number(state.wallet.ore) :
                (offer.currency == "matter" ? "Материя" : "Золото") + ": " + Number(available) + " → " + Number(available - offer.price)
                    + (offer.ore_price > 0 ? "   Руда: " + Number(state.wallet.ore) + " → " + Number(state.wallet.ore - offer.ore_price) : "");
            Label(panel, "ConfirmationBalance", balance, 23, .055f, .17f, .945f, .233f, TextAlignmentOptions.Center).color = ExpeditionTheme.Muted;
            ExpeditionUi.Button(panel, "ShopCancelPurchase", "Отмена", .055f, .045f, .475f, .16f, () => DismissConfirmation(true), false, 28);
            ExpeditionUi.Button(panel, "ShopConfirmPurchase", quote.IsRetry ? "Проверить" : "Подтвердить", .525f, .045f, .945f, .16f, ConfirmPurchase, true, 28);
        }

        private void BuildConfirmationRewards(RectTransform panel, ShopService.Offer offer)
        {
            var viewport = ExpeditionUi.Fill(panel, "ConfirmationRewardViewport", .055f, .345f, .927f, .735f, Color.clear);
            viewport.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var content = ExpeditionUi.Rect(viewport.transform, "ConfirmationRewards", 0, 1, 1, 1);
            content.pivot = new Vector2(.5f, 1);
            var list = content.gameObject.AddComponent<VerticalLayoutGroup>();
            list.spacing = 8f;
            list.childControlWidth = list.childControlHeight = true;
            list.childForceExpandWidth = true;
            list.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport.rectTransform;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 34f;
            var rail = ExpeditionUi.Fill(panel, "ConfirmationScrollRail", .933f, .345f, .945f, .735f, new Color32(20, 28, 26, 255));
            rail.raycastTarget = true;
            var handleArea = ExpeditionUi.Rect(rail.transform, "HandleArea", .15f, 0, .85f, 1);
            var handle = ExpeditionUi.Fill(handleArea, "Handle", 0, 0, 1, 1, ExpeditionTheme.Amber);
            var scrollbar = rail.gameObject.AddComponent<Scrollbar>();
            scrollbar.targetGraphic = handle;
            scrollbar.handleRect = handle.rectTransform;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

            foreach (var reward in Rewards(offer))
            {
                var row = ExpeditionUi.Fill(content, "ConfirmationReward-" + reward.Id, 0, 0, 1, 1, new Color32(20, 28, 26, 255));
                var horizontal = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                horizontal.padding = new RectOffset(12, 14, 10, 10);
                horizontal.spacing = 12f;
                horizontal.childAlignment = TextAnchor.UpperLeft;
                horizontal.childControlWidth = horizontal.childControlHeight = true;
                horizontal.childForceExpandWidth = horizontal.childForceExpandHeight = false;
                var icon = Picture(row.transform, "ConfirmationRewardIcon", Icon(reward.Id), 0, 0, 1, 1);
                var iconSize = icon.gameObject.AddComponent<LayoutElement>();
                iconSize.minWidth = iconSize.preferredWidth = iconSize.minHeight = iconSize.preferredHeight = 74f;
                var text = ExpeditionUi.Rect(row.transform, "ConfirmationRewardCopy", 0, 0, 1, 1);
                text.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
                var textList = text.gameObject.AddComponent<VerticalLayoutGroup>();
                textList.spacing = 4f;
                textList.childControlWidth = textList.childControlHeight = true;
                textList.childForceExpandWidth = true;
                textList.childForceExpandHeight = false;

                var def = _catalog?.Get(reward.Id);
                var title = ProductName(reward.Id, def, offer.title) + " ×" + Number(reward.Amount);
                DetailsText(text, "ConfirmationRewardAmount", title, 27, ExpeditionTheme.Ivory).fontStyle = FontStyles.Bold;
                var description = ProductDescription(reward.Id, def);
                if (!string.IsNullOrWhiteSpace(description))
                    DetailsText(text, "ConfirmationRewardDescription", description, 22, ExpeditionTheme.Muted);

                if (def?.Kind == ItemKind.Recipe)
                {
                    foreach (var output in _catalog.EnumerateDefinitions().Where(item => item.CraftRecipeId == def.ItemId))
                    {
                        var duration = WorkshopCraftRules.CraftDurationSeconds(output) / 60;
                        var time = duration % 60 == 0 ? $"{duration / 60} ч" : $"{duration} мин";
                        DetailsText(text, "ConfirmationRecipeOutput", $"Результат: {output.DisplayName} · крафт {time}",
                            24, ExpeditionTheme.Amber).fontStyle = FontStyles.Bold;
                        DetailsText(text, "ConfirmationRecipeStats", DescribeEquipment(output), 23, ExpeditionTheme.Ivory);
                    }
                }
                else if (def?.Equippable == true)
                {
                    var stats = EquipmentStats(def);
                    if (stats.Length > 0) DetailsText(text, "ConfirmationEquipmentStats", stats, 23, ExpeditionTheme.Ivory);
                }
            }
        }

        private static TMP_Text DetailsText(Transform parent, string name, string text, float size, Color color)
        {
            var label = ExpeditionUi.Text(parent, name, text, size, 0, 0, 1, 1, TextAlignmentOptions.TopLeft);
            label.color = color;
            label.richText = false;
            label.margin = Vector4.zero;
            label.overflowMode = TextOverflowModes.Overflow;
            return label;
        }

        private static string ProductName(string id, ItemDefinition item, string title) => id switch
        {
            "gold" => "Золото",
            "ore" => "Руда",
            "matter" => "Материя",
            "energy" => "Энергия",
            _ => ConsumablePresentation.IsKnown(id) ? ConsumablePresentation.Name(id) : item?.DisplayName ?? title
        };

        private string ProductDescription(string id, ItemDefinition item)
        {
            if (ConsumablePresentation.IsKnown(id))
            {
                var rules=new ConsumableStatus{rules=(_fixture??ShopService.Current)?.consumable_rules};
                return ConsumablePresentation.Effects(id,rules) + "\n" + ConsumablePresentation.Explanation(id,rules);
            }
            return id switch
            {
                "gold" => "Валюта для покупок и изготовления снаряжения.",
                "ore" => "Материал для изготовления снаряжения.",
                "matter" => "Валюта для покупок в лавке.",
                "energy" => "Пополняет запас энергии для вылазок.",
                _ => item?.Description
            };
        }

        private static string DescribeEquipment(ItemDefinition item)
        {
            var stats = EquipmentStats(item);
            if (string.IsNullOrWhiteSpace(item.Description)) return stats;
            return stats.Length == 0 ? item.Description : stats + "\n" + item.Description;
        }

        private static string EquipmentStats(ItemDefinition item)
        {
            var stats = new List<string>();
            void Add(string id, string label, bool percent = false)
            {
                var value = item.GetStatValue(id) * (percent ? 100f : 1f);
                if (Mathf.Abs(value) < .0001f) return;
                var amount = value.ToString("+0.##;-0.##", CultureInfo.GetCultureInfo("ru-RU"));
                stats.Add(label + " " + amount + (percent ? " п.п." : ""));
            }
            Add(StatId.Hp, "Здоровье");
            Add(StatId.Damage, "Урон");
            Add(StatId.Armor, "Броня");
            Add(StatId.Healing, "Лечение");
            Add(StatId.CritChance, "Шанс крита", true);
            return string.Join(" · ", stats);
        }
        private void DismissConfirmation(bool cancel)
        {
            if (cancel) _quote?.Cancel(); _quote = null;
            if (_confirmation == null) return;
            _confirmation.gameObject.SetActive(false); Destroy(_confirmation.gameObject); _confirmation = null;
        }
        private void ConfirmPurchase()
        {
            var quote = _quote; if (quote == null) return;
            DismissConfirmation(false); // Hide and detach immediately; a double tap cannot admit a second intent.
            if (_fixture != null)
            {
                if (!quote.TryConfirm(_fixture, "offline-shop-fixture", 1, _fixtureOwner, true, null, out var error)) _fixtureMessage = ShopService.Message(error);
                else if (quote.Offer.currency == "rub") { _fixtureMessage = ShopService.PaymentMessage; ShowPaymentMessage(); }
                else { _fixturePurchase?.Invoke(quote.Offer); _fixtureMessage = "Выбрано: " + quote.Offer.title; }
                Refresh(); return;
            }
            _ = ConfirmLiveAsync(quote);
        }
        private async System.Threading.Tasks.Task ConfirmLiveAsync(ShopPurchaseConfirmation quote)
        {
            await ShopService.BuyAsync(quote, _cts.Token);
            if (this != null && ShopService.Error == ShopService.PaymentMessage) ShowPaymentMessage();
        }
        private static List<(string Id, int Amount)> Rewards(ShopService.Offer offer)
        {
            var rewards = new List<(string Id, int Amount)>();
            if (offer.gold > 0) rewards.Add(("gold", offer.gold)); if (offer.ore > 0) rewards.Add(("ore", offer.ore));
            if (offer.matter > 0) rewards.Add(("matter", offer.matter)); if (offer.energy > 0) rewards.Add(("energy", offer.energy));
            if (offer.items != null) rewards.AddRange(offer.items.Select(i => (i.def_id, i.amount))); return rewards;
        }
        private void ShowPaymentMessage()
        {
            if (_payment != null) return;
            _payment = ExpeditionUi.Rect(transform, "ShopPaymentUnavailable", 0, 0, 1, 1);
            ExpeditionUi.Fill(_payment, "PaymentShade", 0, 0, 1, 1, new Color(0, 0, 0, .86f)).raycastTarget = true;
            var panel = ExpeditionShelterSurface.Inset(_payment, "PaymentCard", ExpeditionShelterSurface.Timber, .07f, .36f, .93f, .64f);
            Label(panel, "PaymentMessage", ShopService.PaymentMessage, 34, .055f, .55f, .945f, .91f, TextAlignmentOptions.Center).fontStyle = FontStyles.Bold;
            Label(panel, "PaymentHint", "Выберите припасы за игровые ресурсы.", 24, .07f, .37f, .93f, .58f, TextAlignmentOptions.Center).color = ExpeditionTheme.Muted;
            ExpeditionUi.Button(panel, "PaymentUnderstood", "Понятно", .16f, .09f, .84f, .32f, () => { _payment.gameObject.SetActive(false); Destroy(_payment.gameObject); _payment = null; }, true, 28);
        }
        private static string Number(long value) => value.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"));
        private static Image Picture(Transform parent, string name, Sprite sprite, float x0, float y0, float x1, float y1)
        { var image = ExpeditionUi.Fill(parent, name, x0, y0, x1, y1, Color.white); image.sprite = sprite; image.preserveAspect = true; image.enabled = sprite != null; return image; }
        private static TMP_Text Label(Transform parent, string name, string text, int size, float x0, float y0, float x1, float y1, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var value = ExpeditionUi.Text(parent, name, text, size, x0, y0, x1, y1, alignment); value.richText = false; value.margin = Vector4.zero;
            value.enableAutoSizing = true; value.fontSizeMin = Math.Max(14, size - 5); value.fontSizeMax = size; value.overflowMode = TextOverflowModes.Overflow; return value;
        }
        private static void Fit(Button button, int size)
        { var label = button.GetComponentInChildren<TMP_Text>(); label.margin = Vector4.zero; label.enableAutoSizing = true; label.fontSizeMin = size - 5; label.fontSizeMax = size; }
        private void RenderBalances()
        {
            var wallet = (_fixture ?? ShopService.Current)?.wallet;
            if (wallet == null || _balances.Count != 3) return;
            PlayerResourcesRpcResponse display = null;
            if (_fixture == null && PlayerResourcesService.TryReadCached(out var confirmed) &&
                confirmed.gold == wallet.gold && confirmed.ore == wallet.ore && confirmed.matter == wallet.matter)
                display = PlayerResourcesService.ForDisplay(confirmed);
            _balances["gold"].text = CompactResourceAmount.Format(display?.gold ?? wallet.gold);
            _balances["ore"].text = CompactResourceAmount.Format(display?.ore ?? wallet.ore);
            _balances["matter"].text = CompactResourceAmount.Format(display?.matter ?? wallet.matter);
        }

        private void OnDestroy()
        {
            ShopService.Changed -= Refresh;
            PlayerResourcesService.DisplayChanged -= RenderBalances;
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
