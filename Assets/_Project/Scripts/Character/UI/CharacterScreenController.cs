using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Achievements;
using Project.Character;
using Project.Nakama;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Project.Character.UI
{
    public sealed class CharacterScreenController : MonoBehaviour
    {
        [Header("Wiring")]
        [SerializeField] private CharacterScreenView view;
        [SerializeField] private Button openButton;
        [SerializeField] private Button closeButton;
        [SerializeField] private TMP_Text levelText;
        [SerializeField] private ItemCatalog itemCatalog;
        [SerializeField] private CharacterSheetDragController dragController;

        [Header("Start")]
        [SerializeField] private bool startHidden = true;

        [Header("Item Modals (prefabs)")]
        [SerializeField] private CharacterItemActionModalView actionModalPrefab;
        [SerializeField] private CharacterItemInfoModalView infoModalPrefab;

        private CancellationTokenSource _cts;
        private bool _visible;
        private bool _shellAttached;
        public bool IsVisible => _visible;
        public event Action<bool> VisibilityChanged;
        private int _openRequestVersion;
        private CharacterDragSlotHandle _selectedHandle;

        private GameObject _modalOverlay;
        private RectTransform _modalOverlayRect;
        private CharacterItemActionModalView _actionModal;
        private CharacterItemInfoModalView _infoModal;
        private int _modalOpenedFrame = -1000;
        private int _screenOpenedFrame = -1000;
        private Coroutine _hideOverlayRoutine;
        private CharacterGetRpcResponse _lastProfile;
        private string _starterItemToOpen, _starterItemScope;
        private GameObject _sellConfirmRoot;
        private RectTransform _sellConfirmPanel;
        private TMP_Text _sellConfirmText;
        private bool _sellInFlight;
        private string _sellRequestId;
        private string _sellExpectedDefId;
        private CharacterNicknameEditor _nicknameEditor;
        private GameObject _inventorySlotConfirm;
        private RectTransform _inventorySlotPanel;
        private TMP_Text _inventorySlotMessage;
        private Button _inventorySlotBuy;
        private int _inventorySlotIndex = -1;
        private int _inventorySlotQuotedPrice;
        private string _inventoryPurchaseRequest;
        private bool _inventoryPurchaseInFlight;
        private ConsumableUseModalView _consumableUse;
        private string _useRequestId, _useExpectedDefId, _useExpectedTerms;
        private int _useInventoryIndex=-1;
        private long _useSequence;
        private bool _useInFlight;
        private string _useAccountScope;
        private CharacterTierPromotionModalView _tierPromotion;
        private TierPromotionRequest _tierPromotionRequest;
        private bool _tierPromotionInFlight;

        private sealed class TierPromotionRequest
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public readonly string Scope = LocalAccountCacheScope.Current;
            public readonly ItemDefinition Source, Result;
            public readonly bool Equipped;
            public readonly int Index, PageVersion;

            public TierPromotionRequest(ItemDefinition source, ItemDefinition result, CharacterDragSlotHandle handle, int pageVersion)
            {
                Source = source;
                Result = result;
                Equipped = handle.Kind == CharacterDragSlotKind.Equipment;
                Index = Equipped ? (int)handle.EquipmentSlot : handle.InventoryIndex;
                PageVersion = pageVersion;
            }
        }

        private void Awake()
        {
            NakamaBootstrap.EnsureExists();
            if (openButton != null) openButton.onClick.AddListener(Open);
            if (closeButton != null) closeButton.onClick.AddListener(Close);

            if (dragController == null) dragController = GetComponent<CharacterSheetDragController>();
            if (dragController == null) dragController = gameObject.AddComponent<CharacterSheetDragController>();
            dragController.SlotClicked += HandleSlotClicked;
            dragController.ProfileUpdated += HandleProfileUpdated;
            AchievementLifecycle.OnCombatStatsUpdated += HandleCombatStatsUpdated;

            _nicknameEditor = Project.UI.ExpeditionUi.Ensure<CharacterNicknameEditor>(gameObject);
            _nicknameEditor.EnsureWired();
            if (view != null)
            {
                view.ApplyExpeditionLayout(levelText, closeButton, _nicknameEditor.NameLabel, _nicknameEditor.EditButton);
                view.InventorySlotUnlockRequested += ShowInventorySlotPurchase;
            }

            _cts = new CancellationTokenSource();
            EnsureModalUi();
            if (startHidden) SetVisible(false);
        }

        private void Update()
        {
            if (!_visible) return;
            if (Time.frameCount <= _screenOpenedFrame) return;

            if (TryGetPressPositionThisFrame(out var pressPos))
            {
                if (_nicknameEditor != null && _nicknameEditor.IsEditing)
                    return;

                if (_modalOverlay != null && _modalOverlay.activeSelf)
                {
                    if (Time.frameCount <= _modalOpenedFrame) return;
                    var overAction = _actionModal != null && _actionModal.gameObject.activeSelf && _actionModal.ContainsScreenPoint(pressPos, null);
                    var overInfo = _infoModal != null && _infoModal.gameObject.activeSelf && _infoModal.ContainsScreenPoint(pressPos, null);
                    var overSellConfirm = IsSellConfirmVisible() && ContainsSellConfirmScreenPoint(pressPos);
                    var overInventoryPurchase = _inventorySlotConfirm != null && _inventorySlotConfirm.activeSelf &&
                        RectTransformUtility.RectangleContainsScreenPoint(_inventorySlotPanel, pressPos, null);
                    var overConsumable=_consumableUse!=null&&_consumableUse.gameObject.activeSelf&&
                        RectTransformUtility.RectangleContainsScreenPoint(_consumableUse.PanelRect,pressPos,null);
                    var overTierPromotion = _tierPromotion != null && _tierPromotion.gameObject.activeSelf &&
                        RectTransformUtility.RectangleContainsScreenPoint(_tierPromotion.PanelRect, pressPos, null);
                    if (!overAction && !overInfo && !overSellConfirm && !overInventoryPurchase && !overConsumable &&
                        !overTierPromotion && !_tierPromotionInFlight) HideModals();
                    return;
                }

                // The shared shell owns page navigation; tapping the HUD never dismisses this section.
            }
        }

        private void OnDestroy()
        {
            if (dragController != null)
            {
                dragController.SlotClicked -= HandleSlotClicked;
                dragController.ProfileUpdated -= HandleProfileUpdated;
            }
            AchievementLifecycle.OnCombatStatsUpdated -= HandleCombatStatsUpdated;
            if (view != null) view.InventorySlotUnlockRequested -= ShowInventorySlotPurchase;

            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }

        public void Toggle()
        {
            if (_visible) Close();
            else Open();
        }

        public void Open()
        {
            if (!_shellAttached)
            {
                var host = GameObject.Find("ExpeditionCharacterPageHost");
                if (host != null) AttachToShell(host.transform as RectTransform);
            }
            if (_visible) return;
            _ = OpenAsync();
        }

        internal void OpenStarterItem(string itemId)
        {
            _starterItemToOpen = itemId;
            _starterItemScope = Project.Nakama.LocalAccountCacheScope.Current;
            if (_visible) FocusStarterItem();
            else Open();
        }

        private void FocusStarterItem()
        {
            if (_starterItemToOpen == null) return;
            var item = _starterItemToOpen;
            _starterItemToOpen = null;
            if (!Project.Nakama.LocalAccountCacheScope.IsCurrent(_starterItemScope)) return;
            var slot = view?.SelectInventoryItem(item);
            if (slot == null && item == PlayerGuidanceService.StarterItem)
                slot = view?.SelectInventoryItem(PlayerGuidanceService.PromotedStarterItem) ??
                    view?.SelectInventoryItem(PlayerGuidanceService.FinalStarterItem);
            if (slot == null) return;
            HideModals(true);
            _selectedHandle = slot;
            EnsureModalUi();
            ShowSelectedItemInfo();
        }

        public void AttachToShell(RectTransform pageHost)
        {
            if (pageHost == null || view == null) return;
            _shellAttached = true;
            view.AttachToShell(pageHost);
        }

        public void Close()
        {
            _openRequestVersion++;
            _starterItemToOpen = _starterItemScope = null;
            if (_nicknameEditor != null) _nicknameEditor.CloseEditor();
            HideModals(true);
            SetVisible(false);
        }

        /// <summary>Например, когда открытие перенесено на BottomHeaderLogo в главном меню.</summary>
        public void HideOpenButton()
        {
            if (openButton != null) openButton.gameObject.SetActive(false);
        }

        private async Task OpenAsync()
        {
            var requestVersion = ++_openRequestVersion;
            SetVisible(true);
            if (view != null) view.EnsureBuilt();

            var ct = _cts != null ? _cts.Token : CancellationToken.None;
            var profile = await CharacterProfileService.GetAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            await RunOnMainThreadAsync(() =>
            {
                if (this == null || ct.IsCancellationRequested || !_visible || requestVersion != _openRequestVersion) return;
                if (profile == null || !profile.ok)
                {
                    var err = profile == null ? "null" : (string.IsNullOrEmpty(profile.err) ? "unknown" : profile.err);
                    if (view != null) view.SetProfileLoadError(err);
                    return;
                }

                _lastProfile = profile;

                if (levelText != null && profile.progression != null)
                    levelText.text = profile.progression.level.ToString();

                if (view != null)
                {
                    if (dragController != null)
                    {
                        dragController.Initialize(view, itemCatalog, _cts);
                        view.SetupDrag(dragController);
                    }

                    view.ApplyCharacterResponse(profile, itemCatalog);
                    FocusStarterItem();
                }
            });

            if (!ct.IsCancellationRequested && requestVersion == _openRequestVersion && _nicknameEditor != null)
                await _nicknameEditor.RefreshAsync(ct).ConfigureAwait(false);
        }

        private void SetVisible(bool visible)
        {
            var changed = _visible != visible;
            _visible = visible;
            if (!visible)
            {
                if (dragController != null) dragController.CancelActiveDrag();
                HideModals(true);
            }
            if (view != null) view.SetVisible(visible);
            else gameObject.SetActive(visible);
            if (visible) _screenOpenedFrame = Time.frameCount;
            if (changed) VisibilityChanged?.Invoke(visible);
        }

        private void CancelPointerGesture()
        {
            if (dragController != null) dragController.CancelActiveDrag();
            if (view != null) view.CancelInventoryGesture();
        }

        private void OnApplicationFocus(bool focused) { if (!focused) CancelPointerGesture(); }
        private void OnApplicationPause(bool paused) { if (paused) CancelPointerGesture(); }

        private void HandleSlotClicked(CharacterDragSlotHandle handle)
        {
            if (!_visible || view == null || handle == null) return;
            if (!TryResolveItem(handle, out _)) return;

            HideSellConfirm();
            _selectedHandle = handle;
            EnsureModalUi();
            ShowActionModalNear(handle.transform as RectTransform);
        }

        private void HandleProfileUpdated(CharacterGetRpcResponse response)
        {
            _lastProfile = response;
            if (view != null && response != null && response.ok)
            {
                view.ApplyCharacterResponse(response, itemCatalog);
                PlayerGuidanceService.RequestRefresh(true);
            }
            if (_infoModal != null && _infoModal.gameObject.activeSelf) UpdateInfoModal();
        }

        private void ShowInventorySlotPurchase(int index)
        {
            if (!_visible || _inventoryPurchaseInFlight || view == null || index != view.InventoryCapacity) return;
            CancelPointerGesture(); HideModals(true); EnsureModalUi(); EnsureInventorySlotConfirm();
            if (_inventorySlotIndex != index || string.IsNullOrEmpty(_inventoryPurchaseRequest))
                _inventoryPurchaseRequest = Guid.NewGuid().ToString("N");
            _inventorySlotIndex = index;
            _inventorySlotQuotedPrice = view.InventorySlotPrice;
            _inventorySlotMessage.text = "Открыть ячейку " + (index - CharacterScreenView.InventoryPageSize + 1) +
                " на второй странице?\nСтоимость: " + _inventorySlotQuotedPrice + " материи.";
            _inventorySlotBuy.interactable = true;
            _inventorySlotConfirm.SetActive(true); _modalOverlay.SetActive(true);
            _inventorySlotConfirm.transform.SetAsLastSibling(); _modalOpenedFrame = Time.frameCount;
        }

        private void EnsureInventorySlotConfirm()
        {
            if (_inventorySlotConfirm != null || _modalOverlayRect == null) return;
            var rootRect = Project.UI.ExpeditionUi.Rect(_modalOverlayRect, "InventorySlotPurchase", 0, 0, 1, 1);
            _inventorySlotConfirm = rootRect.gameObject;
            _inventorySlotPanel = Project.UI.ExpeditionUi.Rect(rootRect, "Panel", .07f, .5f, .93f, .5f);
            _inventorySlotPanel.sizeDelta = new Vector2(0, 320);
            _inventorySlotPanel.gameObject.AddComponent<Image>();
            var title = CreateLabel(_inventorySlotPanel, "Title", "Вторая страница", 38,
                new Vector2(.06f, .74f), new Vector2(.94f, .94f), TextAlignmentOptions.Center);
            _inventorySlotMessage = CreateLabel(_inventorySlotPanel, "Message", "", 30,
                new Vector2(.06f, .32f), new Vector2(.94f, .73f), TextAlignmentOptions.Center);
            _inventorySlotBuy = CreateRectButton(_inventorySlotPanel, "BuySlot", "Открыть", new Vector2(.07f, .08f), new Vector2(.48f, .29f));
            var cancel = CreateRectButton(_inventorySlotPanel, "Cancel", "Отмена", new Vector2(.52f, .08f), new Vector2(.93f, .29f));
            _inventorySlotBuy.onClick.AddListener(() => _ = PurchaseInventorySlotAsync());
            cancel.onClick.AddListener(() => HideModals(true));
            Project.UI.ExpeditionMetaPanels.StylePopup(rootRect);
            Project.UI.ExpeditionUi.StyleButton(_inventorySlotBuy, true, 30);
            _inventorySlotConfirm.SetActive(false);
        }

        private async Task PurchaseInventorySlotAsync()
        {
            if (_inventoryPurchaseInFlight || view == null || _inventorySlotIndex != view.InventoryCapacity) return;
            _inventoryPurchaseInFlight = true; _inventorySlotBuy.interactable = false;
            var ct = _cts != null ? _cts.Token : CancellationToken.None;
            CharacterGetRpcResponse response;
            try { response = await CharacterProfileService.BuyInventorySlotAsync(_inventorySlotIndex, _inventoryPurchaseRequest, _inventorySlotQuotedPrice, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { response = new CharacterGetRpcResponse { ok = false, err = error.Message }; }
            finally { _inventoryPurchaseInFlight = false; }
            if (ct.IsCancellationRequested) return;
            await RunOnMainThreadAsync(() =>
            {
                if (this == null || ct.IsCancellationRequested) return;
                if (response == null || !response.ok)
                {
                    Project.Audio.ExpeditionAudio.Play(Project.Audio.ExpeditionCue.UiBlocked);
                    if (response?.err == "inventory_quote_changed" && response.inventory_slot_price_matter > 0)
                    {
                        _inventorySlotQuotedPrice = response.inventory_slot_price_matter;
                        _inventorySlotMessage.text = "Цена изменилась. Открыть ячейку за " + _inventorySlotQuotedPrice + " материи?";
                        _inventorySlotBuy.interactable = true;
                        return;
                    }
                    if (_inventorySlotMessage != null) _inventorySlotMessage.text = response?.err == "not_enough_matter"
                        ? "Недостаточно материи. Для одной ячейки нужно " + view.InventorySlotPrice + "."
                        : "Не удалось подтвердить покупку. Повторите запрос: повторного списания за эту ячейку не будет.";
                    if (_inventorySlotBuy != null) _inventorySlotBuy.interactable = true;
                    return;
                }
                _inventoryPurchaseRequest = null;
                HandleProfileUpdated(response);
                if (response.progression != null) PlayerResourcesService.PatchCachedFromProgression(response.progression);
                Project.Audio.ExpeditionAudio.Play(Project.Audio.ExpeditionCue.RewardClaim);
                HideModals(true);
            });
        }

        private void HandleCombatStatsUpdated(StatsMap stats)
        {
            if (!_visible || view == null || stats == null) return;
            view.SetStats(stats.hp, stats.damage, stats.armor, stats.healing, stats.crit_chance);
            if (_lastProfile != null)
            {
                if (_lastProfile.stats == null) _lastProfile.stats = new StatsMap();
                _lastProfile.stats.hp = stats.hp;
                _lastProfile.stats.damage = stats.damage;
                _lastProfile.stats.armor = stats.armor;
                _lastProfile.stats.healing = stats.healing;
                _lastProfile.stats.crit_chance = stats.crit_chance;
            }
        }

        private bool TryResolveItem(CharacterDragSlotHandle handle, out ItemDefinition itemDef)
        {
            itemDef = null;
            if (view == null || handle == null) return false;
            if (handle.Kind == CharacterDragSlotKind.Inventory)
                return view.TryGetInventoryItem(handle.InventoryIndex, out _, out itemDef);
            return view.TryGetEquipmentItem(handle.EquipmentSlot, out _, out itemDef);
        }

        private void EnsureModalUi()
        {
            if (_modalOverlay != null) return;

            var parent = view != null ? view.transform as RectTransform : transform as RectTransform;
            if (parent == null) return;

            _modalOverlay = new GameObject("ItemModalOverlay", typeof(RectTransform), typeof(Image));
            _modalOverlayRect = _modalOverlay.GetComponent<RectTransform>();
            _modalOverlayRect.SetParent(parent, false);
            _modalOverlayRect.anchorMin = Vector2.zero;
            _modalOverlayRect.anchorMax = Vector2.one;
            _modalOverlayRect.offsetMin = Vector2.zero;
            _modalOverlayRect.offsetMax = Vector2.zero;
            var overlayImage = _modalOverlay.GetComponent<Image>();
            overlayImage.color = new Color(0f, 0f, 0f, 0.35f);
            overlayImage.raycastTarget = true;

            _actionModal = InstantiateOrBuildActionModal(_modalOverlayRect);
            _infoModal = InstantiateOrBuildInfoModal(_modalOverlayRect);

            _actionModal.Bind(
                onInfo: ShowSelectedItemInfo,
                onSell: OnSellPressed);

            _infoModal.Bind(
                onClose: () => HideModals(),
                onEquipToggle: OnEquipTogglePressed,
                onLearnRecipe: OnLearnRecipePressed,
                onPromoteTier: ShowTierPromotion);

            EnsureSellConfirmUi();
            _modalOverlay.SetActive(false);
        }

        private void ShowSelectedItemInfo()
        {
            if (_selectedHandle == null || _modalOverlay == null || _infoModal == null) return;
            _modalOverlay.SetActive(true);
            _actionModal?.HideImmediate();
            HideSellConfirm();
            _infoModal.ShowCentered();
            UpdateInfoModal();
        }

        private void EnsureSellConfirmUi()
        {
            if (_sellConfirmRoot != null || _modalOverlayRect == null) return;

            _sellConfirmRoot = new GameObject("SellConfirm", typeof(RectTransform));
            var rootRt = _sellConfirmRoot.GetComponent<RectTransform>();
            rootRt.SetParent(_modalOverlayRect, false);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            var panel = new GameObject("Panel", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            _sellConfirmPanel = panel.GetComponent<RectTransform>();
            _sellConfirmPanel.SetParent(rootRt, false);
            _sellConfirmPanel.anchorMin = new Vector2(0.5f, 0.5f);
            _sellConfirmPanel.anchorMax = new Vector2(0.5f, 0.5f);
            _sellConfirmPanel.pivot = new Vector2(0.5f, 0.5f);
            _sellConfirmPanel.sizeDelta = new Vector2(460f, 220f);
            panel.GetComponent<Image>().color = new Color(0.11f, 0.13f, 0.18f, 1f);
            panel.GetComponent<Image>().raycastTarget = true;

            var v = panel.GetComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(18, 18, 18, 18);
            v.spacing = 14f;
            v.childAlignment = TextAnchor.MiddleCenter;
            v.childControlHeight = true;
            v.childControlWidth = true;
            v.childForceExpandHeight = false;
            v.childForceExpandWidth = true;

            var textGo = new GameObject("Q", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            textGo.GetComponent<RectTransform>().SetParent(_sellConfirmPanel, false);
            textGo.GetComponent<LayoutElement>().minHeight = 90f;
            textGo.GetComponent<LayoutElement>().flexibleHeight = 1f;
            _sellConfirmText = textGo.GetComponent<TextMeshProUGUI>();
            _sellConfirmText.fontSize = 24;
            _sellConfirmText.alignment = TextAlignmentOptions.Center;
            _sellConfirmText.color = Color.white;
            _sellConfirmText.textWrappingMode = TextWrappingModes.Normal;
            _sellConfirmText.raycastTarget = false;

            var yn = new GameObject("YesNo", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            yn.GetComponent<RectTransform>().SetParent(_sellConfirmPanel, false);
            yn.GetComponent<LayoutElement>().preferredHeight = 54f;
            yn.GetComponent<LayoutElement>().minHeight = 54f;
            var h = yn.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 24f;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandWidth = true;

            var yes = CreateLayoutButton(yn.transform, "Yes", "Да");
            yes.onClick.AddListener(() => _ = ConfirmSellAsync());
            var no = CreateLayoutButton(yn.transform, "No", "Нет");
            no.onClick.AddListener(() =>
            {
                HideSellConfirm();
                if (_selectedHandle != null && _actionModal != null)
                    ShowActionModalNear(_selectedHandle.transform as RectTransform);
            });

            Project.UI.ExpeditionMetaPanels.StylePopup(_sellConfirmRoot.transform);
            var messageLayout = _sellConfirmText.GetComponent<LayoutElement>();
            if (messageLayout != null) messageLayout.minHeight = messageLayout.preferredHeight = 110f;
            Project.UI.ExpeditionUi.StyleButton(yes, true, 34);

            _sellConfirmRoot.SetActive(false);
        }

        private bool IsSellConfirmVisible() =>
            _sellConfirmRoot != null && _sellConfirmRoot.activeSelf;

        private bool ContainsSellConfirmScreenPoint(Vector2 screenPoint) =>
            _sellConfirmPanel != null &&
            RectTransformUtility.RectangleContainsScreenPoint(_sellConfirmPanel, screenPoint, null);

        private void HideSellConfirm()
        {
            _sellRequestId = _sellExpectedDefId = null;
            if (_sellConfirmRoot != null) _sellConfirmRoot.SetActive(false);
        }

        private void OnSellPressed()
        {
            if (_selectedHandle == null || view == null) return;
            if (!TryResolveItem(_selectedHandle, out var itemDef) || itemDef == null) return;
            if (itemDef.IsSaleProtected) return;

            var count = 1;
            if (_selectedHandle.Kind == CharacterDragSlotKind.Inventory)
                count = Mathf.Max(1, view.GetInventoryStackCount(_selectedHandle.InventoryIndex));

            var unit = Mathf.Max(0, itemDef.SalePrice);
            if (unit < 1)
            {
                Debug.LogWarning("[CharacterScreen] Предмет нельзя продать (sale_price=0).");
                return;
            }

            var total = (long)unit * count;
            var name = string.IsNullOrEmpty(itemDef.DisplayName) ? itemDef.ItemId : itemDef.DisplayName;

            EnsureSellConfirmUi();
            _sellRequestId = Guid.NewGuid().ToString("N");
            _sellExpectedDefId = itemDef.ItemId;
            if (_actionModal != null) _actionModal.HideImmediate();
            if (_infoModal != null) _infoModal.HideImmediate();
            if (_sellConfirmText != null)
                _sellConfirmText.text = $"Точно продать {name} за {total} золотых?";
            if (_sellConfirmRoot != null)
            {
                _sellConfirmRoot.SetActive(true);
                _sellConfirmRoot.transform.SetAsLastSibling();
            }

            if (_modalOverlay != null) _modalOverlay.SetActive(true);
            _modalOpenedFrame = Time.frameCount;
        }

        private async Task ConfirmSellAsync()
        {
            if (_sellInFlight || _selectedHandle == null || string.IsNullOrEmpty(_sellRequestId) || string.IsNullOrEmpty(_sellExpectedDefId)) return;
            _sellInFlight = true;
            var handle = _selectedHandle;
            var requestId = _sellRequestId;
            var expectedDefId = _sellExpectedDefId;
            var ct = _cts != null ? _cts.Token : CancellationToken.None;
            CharacterGetRpcResponse resp = null;
            try
            {
                if (handle.Kind == CharacterDragSlotKind.Inventory)
                    resp = await CharacterProfileService.SellInventoryItemAsync(handle.InventoryIndex, expectedDefId, requestId, ct).ConfigureAwait(false);
                else
                    resp = await CharacterProfileService.SellEquipmentItemAsync((int)handle.EquipmentSlot, expectedDefId, requestId, ct).ConfigureAwait(false);
            }
            finally
            {
                _sellInFlight = false;
            }

            if (ct.IsCancellationRequested) return;

            await RunOnMainThreadAsync(() =>
            {
                if (resp == null || !resp.ok)
                {
                    Debug.LogWarning("[CharacterScreen] Sell failed: " + (resp?.err ?? "null"));
                    if (_sellRequestId == requestId && _sellConfirmText != null)
                        _sellConfirmText.text = resp?.err switch
                        {
                            "item_changed" => "Предмет в ячейке изменился. Закройте окно и откройте инвентарь заново.",
                            "tier_sale_protected" => "Продажа экипировки ТИР-2 и ТИР-3 временно приостановлена.",
                            _ => "Не удалось подтвердить продажу. Повторите запрос кнопкой «Да» или отмените. Повтор не продаст другой предмет."
                        };
                    // Keep this confirmation and its request ID for a manual retry
                    // after a lost acknowledgement. Cancel/new selection resets it.
                    return;
                }

                _lastProfile = resp;
                if (view != null && itemCatalog != null)
                    view.ApplyCharacterResponse(resp, itemCatalog);
                if (resp.progression != null)
                    PlayerResourcesService.PatchCachedFromProgression(resp.progression);
                if (_sellRequestId == requestId) HideModals(true);
            });
        }

        private void ShowConsumableConfirmation()
        {
            if(_useInFlight||_selectedHandle==null||_selectedHandle.Kind!=CharacterDragSlotKind.Inventory||view==null)return;
            if(!TryResolveItem(_selectedHandle,out var item)||item==null||item.Kind!=ItemKind.Consumable||!ConsumablePresentation.IsKnown(item.ItemId))return;
            var scope=LocalAccountCacheScope.Current;
            if(string.IsNullOrEmpty(_useRequestId)||_useExpectedDefId!=item.ItemId||_useInventoryIndex!=_selectedHandle.InventoryIndex||_useAccountScope!=scope)
            {
                _useRequestId=Guid.NewGuid().ToString("N");_useExpectedDefId=item.ItemId;
                _useInventoryIndex=_selectedHandle.InventoryIndex;_useAccountScope=scope;
                _useSequence=_lastProfile?.consumables?.next_use_seq??0;
                _useExpectedTerms=ConsumablePresentation.Rule(item.ItemId,_lastProfile?.consumables)?.terms;
            }
            CancelPointerGesture();
            if(_consumableUse==null)_consumableUse=ConsumableUseModalView.Create(_modalOverlayRect);
            _actionModal?.HideImmediate();_infoModal?.HideImmediate();HideSellConfirm();
            _modalOverlay.SetActive(true);_modalOpenedFrame=Time.frameCount;
            _consumableUse.Show(item,_lastProfile?.consumables,()=>{_ = ConfirmConsumableUseAsync();},()=>HideModals(true));
        }

        private void ShowTierPromotion()
        {
            if (_tierPromotionInFlight || !TryResolveItem(_selectedHandle, out var source)) return;
            var result = FindPromotionResult(source);
            if (result == null) return;
            var request = new TierPromotionRequest(source, result, _selectedHandle, _openRequestVersion);
            var previous = FindPreviousQualityIngredient(source, result.Tier);
            var sameCount = CountInChest(source.ItemId) + (request.Equipped ? 1 : 0);
            var previousOwned = source.Quality == ItemQualityTier.Normal || previous != null && CountInChest(previous.ItemId) > 0;
            var bossGateOpen = source.Quality switch
            {
                ItemQualityTier.Normal => _lastProfile?.tier2_green_unlocked == true,
                ItemQualityTier.Rare => _lastProfile?.tier2_blue_unlocked == true,
                ItemQualityTier.Epic => _lastProfile?.tier2_purple_unlocked == true,
                ItemQualityTier.Legendary => true,
                _ => false,
            };
            _tierPromotionRequest = request;
            CancelPointerGesture();
            if (_tierPromotion == null) _tierPromotion = CharacterTierPromotionModalView.Create(_modalOverlayRect);
            _infoModal.HideImmediate();
            _modalOpenedFrame = Time.frameCount;
            _tierPromotion.Show(source, result, previous, itemCatalog, request.Equipped, sameCount, previousOwned, bossGateOpen,
                _lastProfile?.tier3_smith_iii_unlocked == true, _lastProfile?.tier3_beastbreaker_unlocked == true,
                () => _ = ConfirmTierPromotionAsync(), BackFromTierPromotion);
        }

        private ItemDefinition FindPromotionResult(ItemDefinition source)
        {
            if (source == null || itemCatalog == null || source.Kind != ItemKind.Equipment || !source.Equippable ||
                source.Tier < 1 || source.Tier >= 3 || source.Slot == EquipmentSlotId.Relic) return null;
            var prefix = "eq_t" + source.Tier + "_";
            if (!source.ItemId.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var tier = source.Tier + 1;
            var result = itemCatalog.Get("eq_t" + tier + "_" + source.ItemId.Substring(prefix.Length));
            return MatchesPromotionItem(result, source.Slot, source.Quality, tier) ? result : null;
        }

        private ItemDefinition FindPreviousQualityIngredient(ItemDefinition source, int tier)
        {
            var quality = source.Quality switch
            {
                ItemQualityTier.Rare => "normal",
                ItemQualityTier.Epic => "rare",
                ItemQualityTier.Legendary => "epic",
                _ => null,
            };
            if (quality == null) return null;
            var slotSeparator = source.ItemId.IndexOf('_', "eq_t1_".Length);
            if (slotSeparator < 0) return null;
            var item = itemCatalog.Get($"eq_t{tier}_{quality}{source.ItemId.Substring(slotSeparator)}");
            return MatchesPromotionItem(item, source.Slot, (ItemQualityTier)((int)source.Quality - 1), tier) ? item : null;
        }

        private static bool MatchesPromotionItem(ItemDefinition item, EquipmentSlotId slot, ItemQualityTier quality, int tier) =>
            item != null && item.Tier == tier && item.Kind == ItemKind.Equipment &&
            item.Equippable && item.Slot == slot && item.Quality == quality;

        private int CountInChest(string itemId)
        {
            var count = 0;
            for (var i = 0; i < view.InventoryCapacity; i++)
            {
                if (view.TryGetInventoryItem(i, out var id, out _) && id == itemId)
                    count += view.GetInventoryStackCount(i);
            }
            return count;
        }

        private void BackFromTierPromotion()
        {
            HideTierPromotion();
            ShowSelectedItemInfo();
        }

        private void HideTierPromotion()
        {
            if (_tierPromotion != null) _tierPromotion.gameObject.SetActive(false);
            _tierPromotionRequest = null;
        }

        private async Task ConfirmTierPromotionAsync()
        {
            var request = _tierPromotionRequest;
            if (request == null || _tierPromotionInFlight || !_tierPromotion.gameObject.activeSelf || !_tierPromotion.CanConfirm) return;
            _tierPromotionInFlight = true;
            _tierPromotion.SetPending();
            var ct = _cts?.Token ?? CancellationToken.None;
            CharacterGetRpcResponse response;
            try
            {
                response = await CharacterProfileService.PromoteTierAsync(request.Equipped, request.Index, request.Source.ItemId,
                    request.Id, ct).ConfigureAwait(false);
            }
            catch (Exception error) { response = new CharacterGetRpcResponse { ok = false, err = error.Message }; }

            await RunOnMainThreadAsync(() =>
            {
                if (this == null) return;
                _tierPromotionInFlight = false;
                if (ct.IsCancellationRequested || !_visible || request.PageVersion != _openRequestVersion ||
                    !LocalAccountCacheScope.IsCurrent(request.Scope)) return;

                var modalIsCurrent = _tierPromotionRequest == request && _tierPromotion.gameObject.activeSelf;
                if (response?.ok != true || response.promoted_item_id != request.Result.ItemId)
                {
                    if (modalIsCurrent)
                    {
                        Project.Audio.ExpeditionAudio.Play(Project.Audio.ExpeditionCue.UiBlocked);
                        _tierPromotion.ShowError(response?.err ?? "empty_payload", request.Source.Tier, request.Result.Tier);
                    }
                    return;
                }

                HandleProfileUpdated(response);
                if (response.progression != null) PlayerResourcesService.PatchCachedFromProgression(response.progression);
                if (modalIsCurrent)
                {
                    Project.Audio.ExpeditionAudio.Play(Project.Audio.ExpeditionCue.RewardClaim);
                    BackFromTierPromotion();
                }
            });
        }

        private async Task ConfirmConsumableUseAsync()
        {
            if(_useInFlight||string.IsNullOrEmpty(_useRequestId))return;
            _useInFlight=true;
            var request=_useRequestId;var id=_useExpectedDefId;var index=_useInventoryIndex;var scope=_useAccountScope;var sequence=_useSequence;
            var pageVersion=_openRequestVersion;var ct=_cts!=null?_cts.Token:CancellationToken.None;
            CharacterGetRpcResponse response;
            try{response=await CharacterProfileService.UseConsumableAsync(index,id,request,sequence,ct,_useExpectedTerms).ConfigureAwait(false);}
            catch(Exception error){response=new CharacterGetRpcResponse{ok=false,err=error.Message};}
            finally{_useInFlight=false;}
            if(ct.IsCancellationRequested)return;
            await RunOnMainThreadAsync(()=>
            {
                if(this==null||!LocalAccountCacheScope.IsCurrent(scope))return;
                if(response==null||!response.ok)
                {
                    if(response?.err=="consumable_quote_changed"&&_useRequestId==request)
                    {
                        if(_lastProfile!=null&&response.consumables!=null)_lastProfile.consumables=response.consumables;
                        _useRequestId=_useExpectedDefId=_useExpectedTerms=null;_useInventoryIndex=-1;_useSequence=0;
                    }
                    if(response!=null&&(response.err=="bad_use_sequence"||response.err=="sequence_changed"||response.err=="request_compacted"||response.err=="request_id_reused")&&_useRequestId==request)
                    { _useRequestId=_useExpectedDefId=null;_useInventoryIndex=-1;_useSequence=0; }
                    // Retain this exact operation ID for an ambiguous-response retry.
                    if(_consumableUse!=null&&_visible&&pageVersion==_openRequestVersion)
                        _consumableUse.ShowError(response?.err??"empty_payload");
                    return;
                }
                if(_visible&&pageVersion==_openRequestVersion)
                {
                    _lastProfile=response;view.ApplyCharacterResponse(response,itemCatalog);
                    if(response.progression!=null)PlayerResourcesService.PatchCachedFromProgression(response.progression);
                    if(_useRequestId==request)HideModals(true);
                }
                if(_useRequestId==request){_useRequestId=_useExpectedDefId=null;_useInventoryIndex=-1;}
            });
        }

        private CharacterItemActionModalView InstantiateOrBuildActionModal(Transform parent)
        {
            if (actionModalPrefab != null)
            {
                var inst = Instantiate(actionModalPrefab, parent, false);
                inst.name = "ItemActionModal";
                return inst;
            }

            var go = new GameObject("ItemActionModal", typeof(RectTransform), typeof(Image), typeof(CanvasGroup), typeof(VerticalLayoutGroup), typeof(CharacterItemActionModalView));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.sizeDelta = new Vector2(360f, 200f);
            go.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.18f, 0.98f);
            var layout = go.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(20, 20, 20, 20);
            layout.spacing = 12;
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = true;

            CreateLayoutButton(rt, "InfoButton", "Информация");
            CreateLayoutButton(rt, "SellButton", "Продать");
            return go.GetComponent<CharacterItemActionModalView>();
        }

        private CharacterItemInfoModalView InstantiateOrBuildInfoModal(Transform parent)
        {
            if (infoModalPrefab != null)
            {
                var inst = Instantiate(infoModalPrefab, parent, false);
                inst.name = "ItemInfoModal";
                return inst;
            }

            var go = new GameObject("ItemInfoModal", typeof(RectTransform), typeof(Image), typeof(CanvasGroup), typeof(CharacterItemInfoModalView));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.sizeDelta = new Vector2(640f, 520f);
            go.GetComponent<Image>().color = new Color(0.10f, 0.10f, 0.15f, 0.99f);

            CreateLabel(rt, "Title", "Предмет", 34, new Vector2(0.06f, 0.84f), new Vector2(0.84f, 0.96f), TextAlignmentOptions.Left);
            CreateLabel(rt, "Slot", "Слот", 24, new Vector2(0.06f, 0.76f), new Vector2(0.94f, 0.84f), TextAlignmentOptions.Left);
            var desc = CreateLabel(rt, "Desc", "", 22, new Vector2(0.06f, 0.58f), new Vector2(0.94f, 0.74f), TextAlignmentOptions.TopLeft);
            desc.color = new Color(0.78f, 0.80f, 0.88f, 1f);
            desc.richText = true;
            var stats = CreateLabel(rt, "Stats", "-", 26, new Vector2(0.06f, 0.22f), new Vector2(0.94f, 0.56f), TextAlignmentOptions.TopLeft);
            stats.richText = true;
            CreateRectButton(rt, "CloseButton", "X", new Vector2(0.88f, 0.88f), new Vector2(0.97f, 0.97f));
            CreateRectButton(rt, "EquipButton", "Надеть", new Vector2(0.06f, 0.05f), new Vector2(0.34f, 0.16f));
            CreateRectButton(rt, "LearnRecipeButton", "Изучить рецепт", new Vector2(0.36f, 0.05f), new Vector2(0.64f, 0.16f));
            CreateRectButton(rt, "SalvageButton", "Разобрать", new Vector2(0.66f, 0.05f), new Vector2(0.94f, 0.16f));
            return go.GetComponent<CharacterItemInfoModalView>();
        }

        private void ShowActionModalNear(RectTransform source)
        {
            if (_modalOverlay == null || _actionModal == null || _infoModal == null || _modalOverlayRect == null) return;
            _modalOverlay.SetActive(true);
            HideSellConfirm();
            if (_hideOverlayRoutine != null)
            {
                StopCoroutine(_hideOverlayRoutine);
                _hideOverlayRoutine = null;
            }
            _infoModal.HideImmediate();
            var actionRect = _actionModal.PanelRect;
            if (actionRect == null) return;
            if(TryResolveItem(_selectedHandle,out var actionItem))
                _actionModal.ConfigureItem(actionItem,true,ShowConsumableConfirmation);

            _modalOpenedFrame = Time.frameCount;
            if (source == null)
            {
                _actionModal.ShowAt(Vector2.zero);
                return;
            }

            var worldCenter = source.TransformPoint(source.rect.center);
            var screenPoint = RectTransformUtility.WorldToScreenPoint(null, worldCenter);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_modalOverlayRect, screenPoint, null, out var local))
                _actionModal.ShowAt(local);
            else
                _actionModal.ShowAt(Vector2.zero);
        }

        private void UpdateInfoModal()
        {
            if (_selectedHandle == null || view == null || _infoModal == null) return;
            if (!TryResolveItem(_selectedHandle, out var selectedItem) || selectedItem == null)
            {
                HideModals();
                return;
            }

            _infoModal.SetTitle(selectedItem.DisplayName, selectedItem.ColorDisplayName);
            _infoModal.SetTierPresentation(selectedItem, itemCatalog != null ? itemCatalog.GetDisplayIcon(selectedItem) : selectedItem.Icon);
            var isRecipe = selectedItem.Kind == ItemKind.Recipe;
            var isConsumable=selectedItem.Kind==ItemKind.Consumable;
            if (isRecipe)
                _infoModal.SetSlot("Рецепт → " + SlotName(selectedItem.RecipeTargetSlot));
            else if (!selectedItem.Equippable) _infoModal.SetSlot(ItemInformation.Category(selectedItem));
            else
                _infoModal.SetSlot("Слот: " + SlotName(selectedItem.Slot) +
                    (selectedItem.Kind == ItemKind.Equipment ? " · ТИР-" + selectedItem.Tier : ""));
            _infoModal.SetPromotionButton(FindPromotionResult(selectedItem) != null);
            _infoModal.SetDescription(selectedItem.Description);
            _infoModal.SetStatsCaption(selectedItem.Equippable ? "ХАРАКТЕРИСТИКИ" : isConsumable ? "ЭФФЕКТ" : "ПРИМЕНЕНИЕ");
            _infoModal.SetStats(BuildStatsDescription(selectedItem));
            var learned = _lastProfile?.learned_recipe_ids != null &&
                          Array.Exists(_lastProfile.learned_recipe_ids, x => x == selectedItem.ItemId);

            if(isConsumable&&_selectedHandle.Kind==CharacterDragSlotKind.Inventory)
            {
                _infoModal.SetLearnRecipeButton(false,false,string.Empty);
                _infoModal.SetEquipButton(true,true,"Использовать");
            }
            else if (isRecipe && _selectedHandle.Kind == CharacterDragSlotKind.Inventory)
            {
                _infoModal.SetEquipButton(false, false, string.Empty);
                _infoModal.SetLearnRecipeButton(true, !learned, learned ? "Уже изучено" : "Изучить");
            }
            else
            {
                _infoModal.SetLearnRecipeButton(false, false, string.Empty);
                var canEquipAction = selectedItem.Equippable;
                if (canEquipAction)
                {
                    if (_selectedHandle.Kind == CharacterDragSlotKind.Inventory)
                    {
                        _infoModal.SetEquipButton(true, true, "Надеть");
                    }
                    else
                    {
                        var hasSpace = view.FindFirstEmptyInventoryIndex() >= 0;
                        _infoModal.SetEquipButton(true, hasSpace, hasSpace ? "Снять" : "Снять (нет места)");
                    }
                }
                else _infoModal.SetEquipButton(false, false, string.Empty);
            }
        }

        private void OnLearnRecipePressed()
        {
            _ = LearnRecipeFromModalAsync();
        }

        private async Task LearnRecipeFromModalAsync()
        {
            if (_selectedHandle == null || _selectedHandle.Kind != CharacterDragSlotKind.Inventory || view == null) return;
            var scope = Project.Nakama.LocalAccountCacheScope.Current;
            var ct = _cts != null ? _cts.Token : CancellationToken.None;
            var resp = await CharacterProfileService.LearnRecipeAsync(_selectedHandle.InventoryIndex, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            await RunOnMainThreadAsync(() =>
            {
                if (resp == null || !resp.ok || view == null || itemCatalog == null) return;
                if (!string.Equals(scope, Project.Nakama.LocalAccountCacheScope.Current, StringComparison.Ordinal)) return;
                if (resp.learned_recipe_ids is { Length: > 0 })
                    WorkshopRecipeHighlights.RecordLearned(scope, resp.learned_recipe_ids[^1]);
                _lastProfile = resp;
                view.ApplyCharacterResponse(resp, itemCatalog);
                PlayerGuidanceService.RequestRefresh(true);
                HideModals(true);
            });
        }

        private void OnEquipTogglePressed()
        {
            if (_selectedHandle == null || dragController == null || view == null) return;
            if (!TryResolveItem(_selectedHandle, out var selectedItem) || selectedItem == null) return;
            if(selectedItem.Kind==ItemKind.Consumable){ShowConsumableConfirmation();return;}

            if (selectedItem.Kind == ItemKind.Recipe && _selectedHandle.Kind == CharacterDragSlotKind.Inventory)
            {
                OnLearnRecipePressed();
                return;
            }

            if (!selectedItem.Equippable) return;

            if (_selectedHandle.Kind == CharacterDragSlotKind.Inventory)
            {
                dragController.TryEquipFromInventory(_selectedHandle.InventoryIndex);
                HideModals(true);
                return;
            }

            var freeInventoryIndex = view.FindFirstEmptyInventoryIndex();
            if (freeInventoryIndex < 0) return;
            dragController.TryUnequipToInventory(_selectedHandle.EquipmentSlot, freeInventoryIndex);
            HideModals(true);
        }

        private string BuildStatsDescription(ItemDefinition selectedItem)
        {
            if (selectedItem == null) return "-";
            if(selectedItem.Kind==ItemKind.Consumable)return ConsumablePresentation.Effects(selectedItem.ItemId,_lastProfile?.consumables)+"\n\n"+ConsumablePresentation.Explanation(selectedItem.ItemId,_lastProfile?.consumables);
            if (!selectedItem.Equippable)
            {
                var learned = _lastProfile?.learned_recipe_ids != null &&
                    Array.Exists(_lastProfile.learned_recipe_ids, id => id == selectedItem.ItemId);
                return ItemInformation.Usage(selectedItem, itemCatalog, learned);
            }

            var equipped = GetEquippedInSameSlot(selectedItem, _selectedHandle);
            var showDelta = _selectedHandle == null || _selectedHandle.Kind != CharacterDragSlotKind.Equipment;
            var order = new[] { StatId.Hp, StatId.Damage, StatId.Armor, StatId.Healing, StatId.CritChance };
            var lines = new System.Collections.Generic.List<string>(order.Length);
            foreach (var statId in order)
            {
                var selectedValue = SumStat(selectedItem, statId);
                var equippedValue = SumStat(equipped, statId);
                if (Mathf.Abs(selectedValue) < 0.0001f && Mathf.Abs(equippedValue) < 0.0001f) continue;

                var delta = selectedValue - equippedValue;
                lines.Add(FormatStatLine(statId, selectedValue, delta, showDelta));
            }

            var stats = lines.Count == 0 ? "Нет характеристик" : string.Join("\n", lines);
            return stats + "\n\n" + EquipmentSetBonus.CardText(selectedItem, _lastProfile?.equipment_def_ids, itemCatalog);
        }

        private ItemDefinition GetEquippedInSameSlot(ItemDefinition selectedItem, CharacterDragSlotHandle selectedHandle)
        {
            if (view == null || selectedItem == null) return null;
            if (!selectedItem.Equippable) return null;

            if (!view.TryGetEquipmentItem(selectedItem.Slot, out _, out var equipped)) return null;
            if (selectedHandle != null && selectedHandle.Kind == CharacterDragSlotKind.Equipment && selectedHandle.EquipmentSlot == selectedItem.Slot)
                return selectedItem;
            return equipped;
        }

        private static float SumStat(ItemDefinition item, string statId)
        {
            if (item == null || string.IsNullOrEmpty(statId)) return 0f;
            return item.GetStatValue(statId);
        }

        private static string FormatStatLine(string statId, float value, float delta, bool showDelta)
        {
            var title = StatName(statId);
            if (statId == StatId.CritChance)
            {
                var v = value * 100f;
                var d = delta * 100f;
                if (!showDelta) return $"{title} {v:0.00}%";
                return $"{title} {v:0.00}%({ColoredSignedFloat(d)}%)";
            }

            var iv = Mathf.RoundToInt(value);
            var id = Mathf.RoundToInt(delta);
            if (!showDelta) return $"{title} {iv}";
            return $"{title} {iv}({ColoredSigned(id)})";
        }

        private static string Signed(int value)
        {
            return value >= 0 ? "+" + value : value.ToString();
        }

        private static string SignedFloat(float value)
        {
            return value >= 0f ? "+" + value.ToString("0.00") : value.ToString("0.00");
        }

        private static string ColoredSigned(int value)
        {
            var color = value > 0 ? "#7CFF7C" : value < 0 ? "#FF7B7B" : "#D8D8D8";
            return $"<color={color}>{Signed(value)}</color>";
        }

        private static string ColoredSignedFloat(float value)
        {
            var color = value > 0f ? "#7CFF7C" : value < 0f ? "#FF7B7B" : "#D8D8D8";
            return $"<color={color}>{SignedFloat(value)}</color>";
        }

        private static string SlotName(EquipmentSlotId slot)
        {
            return slot switch
            {
                EquipmentSlotId.Helmet => "Шлем",
                EquipmentSlotId.Shoulders => "Плечи",
                EquipmentSlotId.Chest => "Тело",
                EquipmentSlotId.Gloves => "Перчатки",
                EquipmentSlotId.Legs => "Ноги",
                EquipmentSlotId.Feet => "Ступни",
                EquipmentSlotId.WeaponLeft => "Оружие (Л)",
                EquipmentSlotId.WeaponRight => "Оружие (П)",
                EquipmentSlotId.Relic => "Реликвия",
                _ => slot.ToString(),
            };
        }

        private static string StatName(string statId)
        {
            return statId switch
            {
                StatId.Hp => "Здоровье",
                StatId.Damage => "Урон",
                StatId.Armor => "Броня",
                StatId.Healing => "Лечение",
                StatId.CritChance => "Шанс крита",
                _ => statId,
            };
        }

        private void HideModals(bool immediate = false)
        {
            if(_consumableUse!=null)_consumableUse.gameObject.SetActive(false);
            if (_inventorySlotConfirm != null) _inventorySlotConfirm.SetActive(false);
            HideTierPromotion();
            _selectedHandle = null;
            if (_hideOverlayRoutine != null)
            {
                StopCoroutine(_hideOverlayRoutine);
                _hideOverlayRoutine = null;
            }

            if (immediate)
            {
                if (_actionModal != null) _actionModal.HideImmediate();
                if (_infoModal != null) _infoModal.HideImmediate();
                HideSellConfirm();
                if (_modalOverlay != null) _modalOverlay.SetActive(false);
                return;
            }

            HideSellConfirm();
            var hasAny = false;
            var maxDelay = 0f;
            if (_actionModal != null && _actionModal.gameObject.activeSelf)
            {
                _actionModal.HideAnimated();
                hasAny = true;
                maxDelay = Mathf.Max(maxDelay, _actionModal.HideDuration);
            }
            if (_infoModal != null && _infoModal.gameObject.activeSelf)
            {
                _infoModal.HideAnimated();
                hasAny = true;
                maxDelay = Mathf.Max(maxDelay, _infoModal.HideDuration);
            }

            if (!hasAny)
            {
                if (_modalOverlay != null) _modalOverlay.SetActive(false);
                return;
            }

            _hideOverlayRoutine = StartCoroutine(HideOverlayAfterDelay(Mathf.Max(0.01f, maxDelay)));
        }

        private static Button CreateLayoutButton(Transform parent, string name, string text)
        {
            var btn = CreateRectButton(parent, name, text, new Vector2(0f, 1f), new Vector2(1f, 1f));
            var le = btn.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 54f;
            le.preferredHeight = 54f;
            return btn;
        }

        private static Button CreateRectButton(Transform parent, string name, string text, Vector2 anchorMin, Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var img = go.GetComponent<Image>();
            img.color = new Color(0.25f, 0.25f, 0.34f, 1f);
            var btn = go.GetComponent<Button>();

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            var textRt = textGo.GetComponent<RectTransform>();
            textRt.SetParent(rt, false);
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;

            var tmp = textGo.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.fontSize = 24;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            return btn;
        }

        private static TMP_Text CreateLabel(Transform parent, string name, string text, int size, Vector2 anchorMin, Vector2 anchorMax, TextAlignmentOptions alignment)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = size;
            tmp.alignment = alignment;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static bool TryGetPressPositionThisFrame(out Vector2 pointerPos)
        {
#if ENABLE_INPUT_SYSTEM
            var ts = Touchscreen.current;
            if (ts != null)
            {
                var t = ts.primaryTouch;
                if (t.press.wasPressedThisFrame)
                {
                    pointerPos = t.position.ReadValue();
                    return true;
                }
            }

            var mouse = Mouse.current;
            if (mouse != null && mouse.leftButton.wasPressedThisFrame)
            {
                pointerPos = mouse.position.ReadValue();
                return true;
            }
#else
            if (Input.GetMouseButtonDown(0))
            {
                pointerPos = Input.mousePosition;
                return true;
            }
            if (Input.touchCount > 0 && Input.GetTouch(0).phase == TouchPhase.Began)
            {
                pointerPos = Input.GetTouch(0).position;
                return true;
            }
#endif
            pointerPos = default;
            return false;
        }

        private static Task RunOnMainThreadAsync(System.Action a)
        {
            // В проекте уже есть MainThreadDispatcher; используем мягкую зависимость.
            try
            {
                var t = Project.Utils.MainThreadDispatcher.RunAsync(() =>
                {
                    a?.Invoke();
                    return true;
                });
                return t;
            }
            catch
            {
                a?.Invoke();
                return Task.CompletedTask;
            }
        }

        private System.Collections.IEnumerator HideOverlayAfterDelay(float delay)
        {
            var elapsed = 0f;
            while (elapsed < delay)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            if (_modalOverlay != null) _modalOverlay.SetActive(false);
            _hideOverlayRoutine = null;
        }

    }
}

