using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Project.Nakama;
using Project.Utils;
using UnityEngine;

namespace Project.Character
{
    public static class CharacterProfileService
    {
        internal static event Action<CharacterGetRpcResponse> MutationConfirmed;
        private const string RpcCharacterGet = "duel_character_get";
        private const string RpcCharacterItemMove = "duel_character_item_move";
        private const string RpcCharacterRecipeLearn = "duel_character_recipe_learn";
        private const string RpcCharacterItemSell = "duel_character_item_sell";
        private const string RpcCharacterPromoteTier = "duel_character_promote_tier";
        private const string RpcWorkshopCraftStart = "duel_workshop_craft_start";
        private const string RpcWorkshopCraftClaim = "duel_workshop_craft_claim";
        private const string RpcWorkshopCraftRush = "duel_workshop_craft_rush";
        private const string RpcWorkshopCraftRushV2 = "duel_workshop_craft_rush_v2";
        private const string RpcWorkshopCraftRushV3 = "duel_workshop_craft_rush_v3";
        public const int WorkshopRushMaxBatch = 5000;
        // The previous backend retains only the last 32 quoted rush receipts.
        internal const int WorkshopLegacyGoldMaxBatch = 32;

        public static async Task<CharacterGetRpcResponse> GetAsync(CancellationToken ct)
        {
            if (NakamaBootstrap.Instance == null)
                return new CharacterGetRpcResponse { ok = false, err = "nakama_not_initialized" };

            await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                return new CharacterGetRpcResponse { ok = false, err = "nakama_not_ready" };

            try
            {
                var session = NakamaBootstrap.Instance.Session;
                var scope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (!ReferenceEquals(session, NakamaBootstrap.Instance.Session))
                    return new CharacterGetRpcResponse { ok = false, err = "stale_session" };
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    session, RpcCharacterGet, "{}", canceller: ct);

                var payload = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(payload))
                    return new CharacterGetRpcResponse { ok = false, err = "empty_payload" };

                var model = JsonUtility.FromJson<CharacterGetRpcResponse>(payload);
                if (!await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.IsCurrent(scope)).ConfigureAwait(false))
                    return new CharacterGetRpcResponse { ok = false, err = "stale_session" };
                if (model?.progression != null) model.progression.localAccountScope = scope;
                return model ?? new CharacterGetRpcResponse { ok = false, err = "parse_failed" };
            }
            catch (Exception e)
            {
                return new CharacterGetRpcResponse { ok = false, err = e.Message };
            }
        }

        public static Task<CharacterGetRpcResponse> DeliverPendingLootAsync(CancellationToken ct) =>
            RpcCharacterPayloadAsync("duel_character_loot_deliver",
                "{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + "}", ct);

        public static Task<CharacterGetRpcResponse> BuyInventorySlotAsync(int slotIndex, string requestId, CancellationToken ct)
            => BuyInventorySlotAsync(slotIndex, requestId, 3, ct);

        public static Task<CharacterGetRpcResponse> BuyInventorySlotAsync(int slotIndex, string requestId, int expectedPrice, CancellationToken ct)
        {
            if (slotIndex < 25 || slotIndex >= 50 || string.IsNullOrEmpty(requestId))
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_slot_index" });
            var escaped = requestId.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return RpcCharacterPayloadAsync("duel_character_inventory_slot_buy",
                "{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"slot_index\":" + slotIndex +
                ",\"request_id\":\"" + escaped + "\",\"expected_price\":" + expectedPrice + "}", ct);
        }

        public static Task<CharacterGetRpcResponse> MoveInvToEquipAsync(int invIndex, int slotIndex, CancellationToken ct) =>
            RpcItemMoveAsync("{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"op\":\"inv_to_equip\",\"inv_index\":" + invIndex + ",\"slot_index\":" + slotIndex + "}", ct);

        public static Task<CharacterGetRpcResponse> MoveEquipToInvAsync(int slotIndex, int invIndex, CancellationToken ct) =>
            RpcItemMoveAsync("{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"op\":\"equip_to_inv\",\"slot_index\":" + slotIndex + ",\"inv_index\":" + invIndex + "}", ct);

        public static Task<CharacterGetRpcResponse> SwapInventoryAsync(int invA, int invB, CancellationToken ct) =>
            RpcItemMoveAsync("{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"op\":\"inv_swap\",\"inv_a\":" + invA + ",\"inv_b\":" + invB + "}", ct);

        public static Task<CharacterGetRpcResponse> SwapEquipmentAsync(int slotA, int slotB, CancellationToken ct) =>
            RpcItemMoveAsync("{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"op\":\"equip_swap\",\"slot_a\":" + slotA + ",\"slot_b\":" + slotB + "}", ct);

        public static Task<CharacterGetRpcResponse> LearnRecipeAsync(int inventoryIndex, CancellationToken ct) =>
            RpcCharacterPayloadAsync(RpcCharacterRecipeLearn,
                "{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"inv_index\":" + inventoryIndex + "}", ct);

        [Serializable] private sealed class ConsumableRequest
        {
            public int session_epoch, inv_index;
            public string expected_def_id, request_id, expected_terms;
            public long use_seq;
        }

        public static Task<CharacterGetRpcResponse> UseConsumableAsync(int index, string itemId, string requestId, long sequence, CancellationToken ct,
            string expectedTerms = null)
        {
            if (index < 0 || index >= 50 || !ConsumablePresentation.IsKnown(itemId) || string.IsNullOrEmpty(requestId) || sequence<1)
                return Task.FromResult(new CharacterGetRpcResponse { ok=false, err="bad_consumable_request" });
            return RpcCharacterPayloadAsync("duel_consumables_use", JsonUtility.ToJson(new ConsumableRequest {
                session_epoch=NakamaBootstrap.GetLocalSessionEpoch(), inv_index=index, expected_def_id=itemId, request_id=requestId,use_seq=sequence,
                expected_terms=expectedTerms
            }),ct);
        }

        [Serializable]
        private sealed class ItemMutationRequest
        {
            public int session_epoch;
            public string source;
            public int inv_index = -1;
            public int slot_index = -1;
            public string expected_def_id;
            public string request_id;
        }

        public static Task<CharacterGetRpcResponse> SellInventoryItemAsync(int inventoryIndex, string expectedDefId, string requestId, CancellationToken ct) =>
            SellItemAsync("inventory", inventoryIndex, expectedDefId, requestId, ct);

        public static Task<CharacterGetRpcResponse> SellEquipmentItemAsync(int slotIndex, string expectedDefId, string requestId, CancellationToken ct) =>
            SellItemAsync("equipment", slotIndex, expectedDefId, requestId, ct);

        internal static Task<CharacterGetRpcResponse> PromoteTierAsync(bool equipped, int index, string expectedDefId,
            string requestId, CancellationToken ct)
        {
            if (index < 0 || index >= (equipped ? EquipmentSlots.Count : 50) || string.IsNullOrEmpty(expectedDefId) ||
                !Guid.TryParseExact(requestId, "N", out _))
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_promotion_request" });
            var payload = JsonUtility.ToJson(new ItemMutationRequest
            {
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(), source = equipped ? "equipment" : "inventory",
                slot_index = equipped ? index : -1, inv_index = equipped ? -1 : index,
                expected_def_id = expectedDefId, request_id = requestId,
            });
#if UNITY_EDITOR
            if (EditorPromoteTierTransportOverride != null) return EditorPromoteTierTransportOverride(payload, ct);
#endif
            return RpcCharacterPayloadAsync(RpcCharacterPromoteTier, payload, ct);
        }

#if UNITY_EDITOR
        internal static Func<string, CancellationToken, Task<CharacterGetRpcResponse>> EditorPromoteTierTransportOverride;
#endif

        private static Task<CharacterGetRpcResponse> SellItemAsync(string source, int index, string expectedDefId, string requestId, CancellationToken ct)
        {
            if (index < 0 || index >= (source == "inventory" ? 50 : EquipmentSlots.Count) || string.IsNullOrEmpty(expectedDefId) || string.IsNullOrEmpty(requestId))
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_sale_request" });
            return RpcCharacterPayloadAsync(RpcCharacterItemSell, JsonUtility.ToJson(new ItemMutationRequest
            {
                session_epoch = NakamaBootstrap.GetLocalSessionEpoch(), source = source,
                inv_index = source == "inventory" ? index : -1, slot_index = source == "equipment" ? index : -1,
                expected_def_id = expectedDefId, request_id = requestId
            }), ct);
        }

#if UNITY_EDITOR
        internal static Func<string, CancellationToken, Task<CharacterGetRpcResponse>> EditorCraftStartTransportOverride;
        internal static Func<string, CancellationToken, Task<CharacterGetRpcResponse>> EditorCraftRushTransportOverride;
#endif
        public static Task<CharacterGetRpcResponse> WorkshopCraftStartAsync(int slotIndex, string outputDefId, int expectedIngotN, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(outputDefId))
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "empty_output_def_id" });
            if (slotIndex < 0 || slotIndex >= EquipmentSlots.Count)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_slot_index" });
            if (expectedIngotN < 0 || expectedIngotN > 1000000000)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "invalid_craft_quote" });
            var payload = BuildCraftStartPayload(slotIndex, outputDefId, expectedIngotN, NakamaBootstrap.GetLocalSessionEpoch());
#if UNITY_EDITOR
            if (EditorCraftStartTransportOverride != null) return EditorCraftStartTransportOverride(payload, ct);
#endif
            return RpcCharacterPayloadAsync(RpcWorkshopCraftStart, payload, ct);
        }

        internal static string BuildCraftStartPayload(int slotIndex, string outputDefId, int expectedIngotN, int epoch)
        {
            var escaped = outputDefId.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return "{\"session_epoch\":" + epoch + ",\"slot_index\":" + slotIndex + ",\"output_def_id\":\"" + escaped +
                "\",\"expected_ingot_n\":" + expectedIngotN + "}";
        }

        public static Task<CharacterGetRpcResponse> WorkshopCraftClaimAsync(int slotIndex, CancellationToken ct)
        {
            if (slotIndex < 0 || slotIndex >= EquipmentSlots.Count)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_slot_index" });
            return RpcCharacterPayloadAsync(RpcWorkshopCraftClaim,
                "{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"slot_index\":" + slotIndex + "}", ct);
        }

        public static Task<CharacterGetRpcResponse> WorkshopCraftRushAsync(int slotIndex, CancellationToken ct)
        {
            if (slotIndex < 0 || slotIndex >= EquipmentSlots.Count)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_slot_index" });
            var payload = "{\"session_epoch\":" + NakamaBootstrap.GetLocalSessionEpoch() + ",\"slot_index\":" + slotIndex + "}";
            return SendWorkshopRushAsync(RpcWorkshopCraftRush, payload, ct);
        }

        public static Task<CharacterGetRpcResponse> WorkshopCraftRushAsync(int slotIndex, string boostDefId,
            string expectedOutputDefId, int expectedEndsAt, string requestId, CancellationToken ct)
        {
            var seconds = boostDefId switch { "craft_boost_15" => 900, "craft_boost_30" => 1800, "craft_boost_60" => 3600, _ => 1200 };
            return WorkshopCraftRushAsync(slotIndex, boostDefId, expectedOutputDefId, expectedEndsAt, requestId,
                string.IsNullOrEmpty(boostDefId) ? 500 : 0, seconds, ct);
        }

        public static Task<CharacterGetRpcResponse> WorkshopCraftRushAsync(int slotIndex, string boostDefId,
            string expectedOutputDefId, int expectedEndsAt, string requestId, int expectedGold, int expectedSeconds, CancellationToken ct)
            => WorkshopCraftRushAsync(slotIndex, boostDefId, expectedOutputDefId, expectedEndsAt, requestId, expectedGold, expectedSeconds, 1, ct);

        public static Task<CharacterGetRpcResponse> WorkshopCraftRushAsync(int slotIndex, string boostDefId,
            string expectedOutputDefId, int expectedEndsAt, string requestId, int expectedGold, int expectedSeconds,
            int count, CancellationToken ct)
        {
            if (slotIndex < 0 || slotIndex >= EquipmentSlots.Count)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_slot_index" });
            if (string.IsNullOrEmpty(expectedOutputDefId) || expectedEndsAt <= 0 || !Guid.TryParseExact(requestId, "D", out _) ||
                count < 1 || count > WorkshopRushMaxBatch)
                return Task.FromResult(new CharacterGetRpcResponse { ok = false, err = "bad_rush_request" });
            return SendQuotedWorkshopRushAsync(slotIndex, boostDefId, expectedOutputDefId, expectedEndsAt, requestId,
                expectedGold, expectedSeconds, NakamaBootstrap.GetLocalSessionEpoch(), count, ct);
        }

        internal static async Task<CharacterGetRpcResponse> WorkshopLegacyGoldRushAsync(int slotIndex,
            string output, int endsAt, string requestId, int unitGold, int unitSeconds, int count, CancellationToken ct)
        {
            if (slotIndex < 0 || slotIndex >= EquipmentSlots.Count || string.IsNullOrEmpty(output) || endsAt <= 0 ||
                !Guid.TryParseExact(requestId, "D", out _) || unitGold <= 0 || unitSeconds <= 0 ||
                count < 2 || count > WorkshopLegacyGoldMaxBatch)
                return WorkshopLegacyGoldFailure("bad_rush_request", 0, count);

            var owner = LocalAccountCacheScope.Current;
#if UNITY_EDITOR
            if (owner == null && EditorCraftRushTransportOverride == null)
#else
            if (owner == null)
#endif
                return WorkshopLegacyGoldFailure("stale_session", 0, count);
            var epoch = NakamaBootstrap.GetLocalSessionEpoch();
            CharacterGetRpcResponse response = null;
            for (var applied = 0; applied < count; applied++)
            {
                ct.ThrowIfCancellationRequested();
                if (!string.Equals(owner, LocalAccountCacheScope.Current, StringComparison.Ordinal) ||
                    epoch != NakamaBootstrap.GetLocalSessionEpoch())
                    return WorkshopLegacyGoldFailure("stale_session", applied, count);

                // Each v2 request may only affect the same quoted job at the exact previous deadline.
                var stepId = requestId + "-" + (applied + 1).ToString(CultureInfo.InvariantCulture);
                var expected = endsAt;
                response = await SendQuotedWorkshopRushAsync(slotIndex, "", output, expected, stepId,
                    unitGold, unitSeconds, epoch, 1, ct, owner);
                ct.ThrowIfCancellationRequested();
                if (IsWorkshopRushDeliveryUncertain(response) &&
                    string.Equals(owner, LocalAccountCacheScope.Current, StringComparison.Ordinal) &&
                    epoch == NakamaBootstrap.GetLocalSessionEpoch())
                {
                    // Re-send the same receipt ID and quote, never a fresh payment on an unknown outcome.
                    response = await SendQuotedWorkshopRushAsync(slotIndex, "", output, expected, stepId,
                        unitGold, unitSeconds, epoch, 1, ct, owner);
                    ct.ThrowIfCancellationRequested();
                }
                if (IsWorkshopRushDeliveryUncertain(response))
                    return WorkshopLegacyGoldFailure("workshop_rush_payment_unconfirmed", applied, count);
                if (!response.ok)
                    return WorkshopLegacyGoldFailure(response.err, applied, count, response.workshop_rush);
                if (applied + 1 == count) return response;

                endsAt = expected - unitSeconds;
                if (response.workshop_output_def_ids == null || slotIndex >= response.workshop_output_def_ids.Length ||
                    !string.Equals(response.workshop_output_def_ids[slotIndex], output, StringComparison.Ordinal) ||
                    response.workshop_ends_at == null || slotIndex >= response.workshop_ends_at.Length ||
                    response.workshop_ends_at[slotIndex] != endsAt)
                    return WorkshopLegacyGoldFailure("workshop_slot_changed", applied + 1, count);
            }
            return response;
        }

        private static bool IsWorkshopRushDeliveryUncertain(CharacterGetRpcResponse response) =>
            response == null || response.err is "workshop_rush_payment_unconfirmed" or "empty_payload" or "parse_failed" or "server_error";

        private static CharacterGetRpcResponse WorkshopLegacyGoldFailure(string error, int applied, int requested,
            WorkshopRushTerms terms = null) => new()
        {
            ok = false, err = error, workshop_rush = terms,
            local_gold_rush_applied = applied, local_gold_rush_requested = requested
        };

        private static Task<CharacterGetRpcResponse> SendQuotedWorkshopRushAsync(int slotIndex, string boostDefId,
            string expectedOutputDefId, int expectedEndsAt, string requestId, int expectedGold, int expectedSeconds,
            int epoch, int count, CancellationToken ct, string quotedAccountScope = null)
        {
            WorkshopRushRequest request = count > 1
                ? new WorkshopRushBatchRequest { boost_count = count }
                : new WorkshopRushRequest();
            request.session_epoch = epoch;
            request.slot_index = slotIndex;
            request.boost_def_id = boostDefId ?? "";
            request.expected_output_def_id = expectedOutputDefId;
            request.expected_workshop_ends_at = expectedEndsAt;
            request.request_id = requestId;
            request.expected_rush_gold = expectedGold;
            request.expected_rush_seconds = expectedSeconds;
            return SendWorkshopRushAsync(count > 1 ? RpcWorkshopCraftRushV3 : RpcWorkshopCraftRushV2,
                JsonUtility.ToJson(request), ct, quotedAccountScope);
        }

        [Serializable]
        private class WorkshopRushRequest
        {
            public int session_epoch, slot_index, expected_workshop_ends_at, expected_rush_gold, expected_rush_seconds;
            public string boost_def_id, expected_output_def_id, request_id;
        }

        [Serializable]
        private sealed class WorkshopRushBatchRequest : WorkshopRushRequest
        {
            public int boost_count;
        }

        private static Task<CharacterGetRpcResponse> SendWorkshopRushAsync(string rpcId, string payload, CancellationToken ct,
            string quotedAccountScope = null)
        {
#if UNITY_EDITOR
            if (EditorCraftRushTransportOverride != null) return EditorCraftRushTransportOverride(payload, ct);
#endif
            return RpcCharacterPayloadAsync(rpcId, payload, ct, quotedAccountScope);
        }

        private static async Task<CharacterGetRpcResponse> RpcCharacterPayloadAsync(string rpcId, string payload, CancellationToken ct,
            string quotedAccountScope = null)
        {
            if (NakamaBootstrap.Instance == null)
                return new CharacterGetRpcResponse { ok = false, err = "nakama_not_initialized" };

            try
            {
                var requestedScope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (quotedAccountScope != null && !string.Equals(quotedAccountScope, requestedScope, StringComparison.Ordinal))
                    return new CharacterGetRpcResponse { ok = false, err = "stale_session" };
                await NakamaBootstrap.Instance.EnsureConnectedAsync(ct).ConfigureAwait(false);
                if (!NakamaBootstrap.Instance.IsReady || NakamaBootstrap.Instance.Client == null || NakamaBootstrap.Instance.Session == null)
                    return new CharacterGetRpcResponse { ok = false, err = "nakama_not_ready" };

                var session = NakamaBootstrap.Instance.Session;
                var generation = NakamaBootstrap.Instance.AuthenticationGeneration;
                var epoch = NakamaBootstrap.GetLocalSessionEpoch();
                var scope = await MainThreadDispatcher.RunAsync(() => LocalAccountCacheScope.Current).ConfigureAwait(false);
                if (!ReferenceEquals(session, NakamaBootstrap.Instance.Session)
                    || (requestedScope != null && !string.Equals(requestedScope, scope, StringComparison.Ordinal)))
                    return new CharacterGetRpcResponse { ok = false, err = "stale_session" };
                var rpc = await NakamaBootstrap.Instance.Client.RpcAsync(
                    session, rpcId, payload, canceller: ct);

                var body = rpc?.Payload;
                if (string.IsNullOrWhiteSpace(body))
                    return new CharacterGetRpcResponse { ok = false, err = "empty_payload" };

                var model = JsonUtility.FromJson<CharacterGetRpcResponse>(body);
                if (!await MainThreadDispatcher.RunAsync(() =>
                {
                    if (!LocalAccountCacheScope.IsCurrent(scope) || !ReferenceEquals(session, NakamaBootstrap.Instance?.Session) ||
                        generation != NakamaBootstrap.Instance.AuthenticationGeneration || epoch != NakamaBootstrap.GetLocalSessionEpoch()) return false;
                    if (model?.ok == true && model.progression != null)
                    {
                        model.progression.localAccountScope = scope;
                        MutationConfirmed?.Invoke(model);
                    }
                    return true;
                }).ConfigureAwait(false))
                    return new CharacterGetRpcResponse { ok = false, err = "stale_session" };
                return model ?? new CharacterGetRpcResponse { ok = false, err = "parse_failed" };
            }
            catch (global::Nakama.ApiResponseException e) when ((rpcId == RpcWorkshopCraftRushV2 || rpcId == RpcWorkshopCraftRushV3) && e.StatusCode == 404)
            {
                return new CharacterGetRpcResponse { ok = false, err = "workshop_rush_update_required" };
            }
            catch (global::Nakama.ApiResponseException e) when (rpcId == RpcCharacterPromoteTier && e.StatusCode == 404)
            {
                return new CharacterGetRpcResponse { ok = false, err = "tier_upgrade_catalog_unavailable" };
            }
            catch (Exception e)
            {
                return new CharacterGetRpcResponse
                {
                    ok = false, err = quotedAccountScope != null ? "workshop_rush_payment_unconfirmed" : e.Message
                };
            }
        }

        private static Task<CharacterGetRpcResponse> RpcItemMoveAsync(string payload, CancellationToken ct) =>
            RpcCharacterPayloadAsync(RpcCharacterItemMove, payload, ct);
    }
}

