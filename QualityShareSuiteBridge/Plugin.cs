using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using ItemQualities;
using RoR2;
using UnityEngine;
using UnityEngine.Networking;

// Bridge between Quality (com.Gorakh.ItemQualities 0.8.8) and ShareSuite (com.funkfrog_sipondo.sharesuite 2.12.0).
//
// Bug 1 - quality items always shared:
//   ShareSuite decides what to share from the item's tier + a blacklist keyed by item index. Quality variants
//   copy the base item's tier but are separate ItemDefs, so the blacklist never matches them. We plug into
//   ShareSuite's public AdditionalPickupValidityChecks event and judge a quality item by its BASE item.
//
// Bug 2 - quality printers eat the item and give nothing / the wrong item:
//   (a) Quality's printer variants use custom cost types that are not in ShareSuite's private PrinterCosts list, so
//       ShareSuite's OnShopPurchase skips its direct-give path while OnPurchaseDrop still swallows the drop.
//       -> we register the custom cost types in PrinterCosts.
//   (b) ShareSuite's direct give hands out the terminal's BASE pickup before payment, and it swallows
//       ShopTerminalBehavior.DropPickup, which is where Quality upgrades the output to the paid item's quality.
//       -> after payment we swap the base item ShareSuite gave for the upgraded one.
namespace QualityShareSuiteBridge
{
    [BepInDependency(ShareSuiteGuid)]
    [BepInDependency(QualityGuid)]
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class BridgePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.camdenbratz.qualitysharesuitebridge";
        public const string PluginName = "Quality ShareSuite Bridge";
        public const string PluginVersion = "0.1.0";

        const string ShareSuiteGuid = "com.funkfrog_sipondo.sharesuite";
        const string QualityGuid = "com.Gorakh.ItemQualities";

        internal static ManualLogSource Log;

        static List<CostTypeIndex> _shareSuitePrinterCosts;
        static MethodInfo _tryUpgradeQualityFromCost;

        static ConfigEntry<bool> _announceBlockedItems;
        static ConfigEntry<bool> _fallbackMessage;
        // Pickup instance IDs we've already handled this stage, so repeated validity checks don't add duplicate notes.
        static readonly HashSet<int> _announcedPickups = new HashSet<int>();

        const string BlockedNote = "<color=#f07d6e>(Quality item not shared: its base item is blocked from sharing)</color>";

        // A "this quality item was blocked" note waiting to be appended to ShareSuite's pickup chat message.
        class PendingNote
        {
            public string Player;   // CharacterBody.GetUserName(), as ShareSuite prints it
            public string ItemName; // localized item name, as ShareSuite prints it
            public int Frame;
        }
        static readonly List<PendingNote> _pendingNotes = new List<PendingNote>();

        void Awake()
        {
            Log = Logger;

            _announceBlockedItems = Config.Bind(
                "Chat",
                "AnnounceBlockedItems",
                true,
                "Add a note to ShareSuite's pickup chat message when a quality item is not shared because its base item is blacklisted or not shareable.");

            _fallbackMessage = Config.Bind(
                "Chat",
                "FallbackStandaloneMessage",
                true,
                "If ShareSuite does not send a pickup message to append the note to (e.g. its rich chat messages are disabled), send the note as its own chat message instead.");

            ShareSuite.ItemSharingHooks.AdditionalPickupValidityChecks += QualityItemShareCheck;
            On.RoR2.PurchaseInteraction.OnInteractionBegin += PurchaseInteraction_OnInteractionBegin;
            RoR2Application.onLoad += OnGameLoaded;
            Stage.onStageStartGlobal += OnStageStart;
            On.RoR2.Chat.SendBroadcastChat_ChatMessageBase += Chat_SendBroadcastChat;

            Log.LogInfo("Loaded " + PluginName + " " + PluginVersion);
        }

        void OnDestroy()
        {
            ShareSuite.ItemSharingHooks.AdditionalPickupValidityChecks -= QualityItemShareCheck;
            On.RoR2.PurchaseInteraction.OnInteractionBegin -= PurchaseInteraction_OnInteractionBegin;
            RoR2Application.onLoad -= OnGameLoaded;
            Stage.onStageStartGlobal -= OnStageStart;
            On.RoR2.Chat.SendBroadcastChat_ChatMessageBase -= Chat_SendBroadcastChat;
        }

        static void OnStageStart(Stage stage)
        {
            _announcedPickups.Clear();
            _pendingNotes.Clear();
        }

        // If ShareSuite never sent a pickup message for a blocked item, optionally say it ourselves.
        void Update()
        {
            if (_pendingNotes.Count == 0) return;

            for (int i = _pendingNotes.Count - 1; i >= 0; i--)
            {
                PendingNote note = _pendingNotes[i];
                if (Time.frameCount - note.Frame < 5) continue;

                _pendingNotes.RemoveAt(i);
                if (_fallbackMessage.Value && NetworkServer.active)
                {
                    Chat.SendBroadcastChat(new Chat.SimpleChatMessage
                    {
                        baseToken = (note.Player ?? "A player") + " picked up " + note.ItemName + ". " + BlockedNote
                    });
                }
            }
        }

        // Append our note to ShareSuite's pickup message for the same player + item.
        static void Chat_SendBroadcastChat(On.RoR2.Chat.orig_SendBroadcastChat_ChatMessageBase orig, ChatMessageBase message)
        {
            try
            {
                if (_pendingNotes.Count > 0 && message is Chat.SimpleChatMessage simple && simple.baseToken != null
                    && simple.baseToken.Contains("picked up"))
                {
                    for (int i = 0; i < _pendingNotes.Count; i++)
                    {
                        PendingNote note = _pendingNotes[i];
                        if (!simple.baseToken.Contains(note.ItemName)) continue;
                        if (note.Player != null && !simple.baseToken.Contains(note.Player)) continue;

                        // ShareSuite already says it isn't shared in some cases; don't repeat ourselves.
                        bool alreadySaysNotShared =
                            simple.baseToken.IndexOf("not be shared", StringComparison.OrdinalIgnoreCase) >= 0
                            || simple.baseToken.IndexOf("not shared", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!alreadySaysNotShared)
                            simple.baseToken += " " + BlockedNote;

                        _pendingNotes.RemoveAt(i);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogError(e);
            }

            orig(message);
        }

        // Custom cost type indices only exist once the cost type catalog has been built, so wait for onLoad.
        static void OnGameLoaded()
        {
            try
            {
                var costsField = typeof(ShareSuite.ItemSharingHooks).GetField("PrinterCosts", BindingFlags.NonPublic | BindingFlags.Static);
                _shareSuitePrinterCosts = costsField != null ? costsField.GetValue(null) as List<CostTypeIndex> : null;
                if (_shareSuitePrinterCosts == null)
                {
                    Log.LogError("Could not find ShareSuite's PrinterCosts list; quality printers will not be fixed.");
                    return;
                }

                Type costIndexType = typeof(QualityCatalog).Assembly.GetType("ItemQualities.CustomCostTypeIndex");
                if (costIndexType == null)
                {
                    Log.LogError("Could not find ItemQualities.CustomCostTypeIndex.");
                    return;
                }

                foreach (string name in new[] { "WhiteItemQuality", "GreenItemQuality", "RedItemQuality", "BossItemQuality" })
                {
                    PropertyInfo prop = costIndexType.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (prop == null) { Log.LogWarning("Quality cost type '" + name + "' not found."); continue; }

                    var index = (CostTypeIndex)prop.GetValue(null);
                    if (index == CostTypeIndex.None) continue;

                    if (!_shareSuitePrinterCosts.Contains(index))
                    {
                        _shareSuitePrinterCosts.Add(index);
                        Log.LogInfo("Registered Quality cost type " + name + " (" + index + ") as a ShareSuite printer cost.");
                    }
                }

                Type patchType = typeof(QualityCatalog).Assembly.GetType("ItemQualities.ItemCostQualityPatch");
                _tryUpgradeQualityFromCost = patchType != null
                    ? patchType.GetMethod("tryUpgradeQualityFromCost", BindingFlags.NonPublic | BindingFlags.Static)
                    : null;
                if (_tryUpgradeQualityFromCost == null)
                    Log.LogWarning("Could not find Quality's tryUpgradeQualityFromCost; printed items will not be upgraded.");
            }
            catch (Exception e)
            {
                Log.LogError(e);
            }
        }

        // ---------------------------------------------------------------------------------------------
        // Bug 1: a quality item is shared only if its base item would be shared.
        // ShareSuite ANDs every subscriber of this event, so returning false blocks sharing.
        // ---------------------------------------------------------------------------------------------
        static bool QualityItemShareCheck(GenericPickupController pickup, CharacterBody body)
        {
            try
            {
                PickupDef def = PickupCatalog.GetPickupDef(pickup.pickupIndex);
                if (def == null || def.itemIndex == ItemIndex.None)
                    return true;

                if (QualityCatalog.GetQualityTier(def.itemIndex) == QualityTier.None)
                    return true; // ordinary item, ShareSuite handles it

                ItemQualityGroupIndex groupIndex = QualityCatalog.FindItemQualityGroupIndex(def.itemIndex);
                if (groupIndex == ItemQualityGroupIndex.Invalid)
                    return true;

                ItemIndex baseItem = QualityCatalog.GetItemQualityGroup(groupIndex).BaseItemIndex;
                if (baseItem == ItemIndex.None)
                    return true;

                if (ShareSuite.Blacklist.HasItem(baseItem))
                {
                    AnnounceBlocked(pickup, body, def.itemIndex);
                    return false;
                }

                PickupIndex basePickup = PickupCatalog.FindPickupIndex(baseItem);
                if (!ShareSuite.ItemSharingHooks.IsValidItemPickup(basePickup))
                {
                    AnnounceBlocked(pickup, body, def.itemIndex);
                    return false;
                }

                return true;
            }
            catch (Exception e)
            {
                Log.LogError(e);
                return true;
            }
        }

        // Queues a note to be appended to ShareSuite's pickup message. Server only, once per pickup object.
        static void AnnounceBlocked(GenericPickupController pickup, CharacterBody body, ItemIndex qualityItem)
        {
            try
            {
                if (_announceBlockedItems == null || !_announceBlockedItems.Value) return;
                if (!NetworkServer.active) return;
                if (pickup && !_announcedPickups.Add(pickup.GetInstanceID())) return;

                ItemDef itemDef = ItemCatalog.GetItemDef(qualityItem);
                if (!itemDef) return;

                _pendingNotes.Add(new PendingNote
                {
                    Player = body ? body.GetUserName() : null,
                    ItemName = Language.GetString(itemDef.nameToken),
                    Frame = Time.frameCount
                });
            }
            catch (Exception e)
            {
                Log.LogError(e);
            }
        }

        // ---------------------------------------------------------------------------------------------
        // Bug 2 (b): replace the base item ShareSuite hands out with the quality-upgraded one.
        // ---------------------------------------------------------------------------------------------
        static void PurchaseInteraction_OnInteractionBegin(On.RoR2.PurchaseInteraction.orig_OnInteractionBegin orig, PurchaseInteraction self, Interactor activator)
        {
            PickupIndex expected = PickupIndex.none;
            bool shareSuiteWillGiveDirectly = false;

            try
            {
                shareSuiteWillGiveDirectly =
                    NetworkServer.active
                    && _shareSuitePrinterCosts != null
                    && self.costType != CostTypeIndex.None
                    && _shareSuitePrinterCosts.Contains(self.costType)
                    && global::ShareSuite.ShareSuite.ModIsEnabled.Value
                    && global::ShareSuite.ShareSuite.PrinterCauldronFixEnabled.Value
                    && ShareSuite.GeneralHooks.IsMultiplayer()
                    && self.CanBeAffordedByInteractor(activator);

                if (shareSuiteWillGiveDirectly)
                {
                    ShopTerminalBehavior terminal = self.GetComponent<ShopTerminalBehavior>();
                    if (terminal) expected = terminal.CurrentPickupIndex();
                }
            }
            catch (Exception e)
            {
                Log.LogError(e);
            }

            orig(self, activator);

            if (!shareSuiteWillGiveDirectly || expected == PickupIndex.none || _tryUpgradeQualityFromCost == null)
                return;

            try
            {
                var upgraded = (PickupIndex)_tryUpgradeQualityFromCost.Invoke(null, new object[] { expected, self.gameObject });
                if (upgraded == expected)
                    return; // no quality item was paid

                PickupDef baseDef = PickupCatalog.GetPickupDef(expected);
                PickupDef upgradedDef = PickupCatalog.GetPickupDef(upgraded);
                CharacterBody body = activator ? activator.GetComponent<CharacterBody>() : null;
                Inventory inventory = body ? body.inventory : null;

                if (inventory == null || baseDef == null || upgradedDef == null
                    || baseDef.itemIndex == ItemIndex.None || upgradedDef.itemIndex == ItemIndex.None)
                    return;

                // ShareSuite already gave one base item; swap it for the quality version.
                if (inventory.GetItemCountPermanent(baseDef.itemIndex) <= 0)
                {
                    Log.LogWarning("Expected ShareSuite to have given " + baseDef.internalName + " but it is not in the inventory; giving quality item anyway.");
                }
                else
                {
                    inventory.RemoveItemPermanent(baseDef.itemIndex, 1);
                }

                inventory.GiveItemPermanent(upgradedDef.itemIndex, 1);
                Log.LogInfo("Printer output upgraded: " + baseDef.internalName + " -> " + upgradedDef.internalName);
            }
            catch (Exception e)
            {
                Log.LogError(e);
            }
        }
    }
}
