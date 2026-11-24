using System;
using System.IO;
using System.Linq;
using Project.Character;
using Project.Character.UI;
using TMPro;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>Offline model and real confirmation checks. No account, transport or inventory actions.</summary>
    public static class ConsumableSettingsContractQa
    {
        public static void Run()
        {
            var status = JsonUtility.FromJson<ConsumableStatus>(
                "{\"schema\":1,\"server_now\":1000,\"next_use_seq\":4,\"rules\":[" +
                "{\"item_id\":\"elixir_assault\",\"terms\":\"quote-A\",\"damage\":1.75,\"armor\":0.5,\"healing\":1,\"crit\":0.1}," +
                "{\"item_id\":\"scroll_pve_bounty\",\"terms\":\"quote-B\",\"bounty\":2.2,\"seconds\":90}," +
                "{\"item_id\":\"scroll_pve_frenzy\",\"terms\":\"quote-C\",\"crit\":0.4,\"turn_seconds\":9,\"seconds\":75}]}");
            Require(status?.rules?.Length == 3 && status.next_use_seq == 4, "Server rules JSON was not parsed.");
            Require(ConsumablePresentation.Rule("elixir_assault", status)?.terms == "quote-A", "Confirmation lost its opaque rule terms.");
            var assault = ConsumablePresentation.Effects("elixir_assault", status);
            Require(assault.Contains("+75%") && assault.Contains("−50%") && assault.Contains("+10 п.п."), "Configured combat values are missing from the description.");
            Require(ConsumablePresentation.Effects("scroll_pve_bounty", status).Contains("×2,2"), "Bounty multiplier is still hardcoded.");
            Require(ConsumablePresentation.Explanation("scroll_pve_bounty", status).StartsWith("90 с"), "Bounty duration is still hardcoded.");
            Require(ConsumablePresentation.Effects("scroll_pve_frenzy", status).Contains("40 п.п.") &&
                    ConsumablePresentation.Explanation("scroll_pve_frenzy", status).StartsWith("75 с"), "Frenzy rules are missing from the description.");
            Require(ConsumablePresentation.Effects("elixir_assault").Contains("+20%"), "Earlier servers lost their original descriptions.");
            var otherAccount = new ConsumableStatus { schema = 1, rules = new[] {
                new ConsumableRule { item_id = "elixir_assault", terms = "other-account", damage = 1.1f, armor = 1, healing = 1 }
            }};
            Require(ConsumablePresentation.Effects("elixir_assault", otherAccount).Contains("+10%") &&
                    ConsumablePresentation.Effects("elixir_assault", status).Contains("+75%"), "Rules leaked between account snapshots.");

            GameObject host = null;
            try
            {
                host = new GameObject("OfflineConsumableRulesQa", typeof(RectTransform));
                var activeStatus=new ConsumableStatus{schema=1,server_now=1000,bounty_active=true,bounty_ends_at=1090,bounty_multiplier=2.2f};
                var strip=ConsumableStatusStrip.Ensure(host.transform);strip.Bind(activeStatus);
                Require(strip.GetComponentsInChildren<TMP_Text>(true).First(text=>text.name=="BountyStatus").text.Contains("×2,2"),
                    "An active scroll label displays today's multiplier instead of its frozen activation bonus.");
                // Use the actual shipped item so private serialization names in
                // ItemDefinition cannot silently weaken the confirmation check.
                var catalog = UnityEditor.AssetDatabase.LoadAssetAtPath<ItemCatalog>("Assets/_Project/Data/Character/Items/MainItemCatalog.asset");
                var shipped = catalog?.Get("elixir_assault");
                Require(shipped != null, "Shipped consumable missing.");
                var modal = ConsumableUseModalView.Create(host.transform);
                var submits = 0;
                modal.Show(shipped, status, () => submits++, () => { });
                var description = modal.GetComponentsInChildren<TMP_Text>(true).First(text => text.name == "ConsumableEffects").text;
                Require(description.Contains("+75%") && modal.ConfirmButton.interactable, "The confirmation displays other values than the server quote.");
                modal.ShowError("consumable_quote_changed");
                Require(!modal.ConfirmButton.interactable && submits == 0, "A changed quote can still spend an item.");
                modal.Show(shipped, otherAccount, () => submits++, () => { });
                Require(modal.ConfirmButton.interactable, "Explicitly reopening a reviewed quote did not enable confirmation.");
                modal.ConfirmButton.onClick.Invoke();
                modal.ConfirmButton.onClick.Invoke();
                Require(submits == 1, "Double confirmation submitted twice.");
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
            const string output = ".cache/qa/consumable-settings-native";
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "results.txt"),
                "PASS configured JSON, opaque terms, live numeric descriptions/durations, legacy fallback, independent account snapshots, real confirmation preview, changed-quote rejection and double-click suppression. Offline only.\n");
            Debug.Log("PASS consumable settings JSON/presentation/confirmation contracts");
        }

        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
