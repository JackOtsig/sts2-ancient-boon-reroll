using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2AncientReroll;

/// <summary>Tells the other machines what a player is doing with Undo in a shop.</summary>
public struct Sts2TimeMachineShopMessage : INetMessage, IPacketSerializable, IRunLocationTargetedMessage
{
    public const byte Buying = 0, Bought = 1, NotBought = 2, Undo = 3;
    public byte kind;

    public RunLocation Location { get; set; }
    public bool ShouldBroadcast => true;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;
    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
        writer.Write(Location);
        writer.WriteByte(kind);
    }

    public void Deserialize(PacketReader reader)
    {
        Location = reader.Read<RunLocation>();
        kind = reader.ReadByte();
    }

    public override string ToString() => $"{nameof(Sts2TimeMachineShopMessage)} {kind}";
}

/// <summary>
/// UNDO IN A SHOP, one purchase at a time, newest first. Each purchase remembers the player and the
/// whole shop as they were just before it: stock, prices, the sale tag, and cards that a relic bought
/// here has changed (Molten Egg upgrades the attacks on sale).
///
/// CO-OP works differently on the two branches.
///   * Beta: every machine has a copy of every player's shop and runs every purchase on it. So every
///     machine remembers every purchase by itself, and only the Undo has to be sent.
///   * Regular: the other machines only hear "lost 75 gold" and "gained this card". So the buyer also
///     tells them when a purchase starts and ends, and they remember the player as of those moments.
/// </summary>
[HarmonyPatch]
internal static class Shop
{
    private sealed class Visit
    {
        internal required AbstractRoom Room;
        internal readonly Stack<Purchase> Purchases = new();
        internal Task Buying = Task.CompletedTask;
    }

    private static readonly ConditionalWeakTable<Player, Visit> _visits = new();

    private static MethodInfo? _purchase;
    private static FieldInfo? _player;

    /// <summary>True on the beta, where every machine runs every purchase.</summary>
    private static readonly bool _shopsAreShared =
        AccessTools.Property(typeof(RunManager), "MerchantSynchronizer") is not null;

    /// <summary>The local player's purchases changed.</summary>
    internal static event Action? Changed;

    internal static bool Resolve(out string? error)
    {
        _purchase = AccessTools.Method(typeof(MerchantEntry), "OnTryPurchaseUnsynchronized")   // beta
                 ?? AccessTools.Method(typeof(MerchantEntry), "OnTryPurchaseWrapper");         // regular
        _player = AccessTools.Field(typeof(MerchantEntry), "_player");
        error = _purchase is null ? "MerchantEntry's purchase method not found"
              : _player is null ? "MerchantEntry._player not found"
              : null;
        return error is null && Purchase.Resolve(out error) && PickSnapshot.Resolve(out error)
            && Patches.ShopButtonPatches.Resolve(out error);
    }

    /// <summary>The purchase Undo would take back, if there is one.</summary>
    internal static Purchase? Last(Player player) =>
        _visits.TryGetValue(player, out var visit) && visit.Room == player.RunState.CurrentRoom
        && visit.Buying.IsCompleted && visit.Purchases.TryPeek(out var last) ? last : null;

    internal static void UndoLast(Player me)
    {
        if (Last(me) is not { } last || !last.Step.CanUndo || !Rules.UndoLeft(me)) return;
        Send(Sts2TimeMachineShopMessage.Undo);
        TakeBack(me);
    }

    private static void TakeBack(Player player)
    {
        if (!_visits.TryGetValue(player, out var visit) || !visit.Purchases.TryPop(out var last)) return;
        Rules.UndoUsed(player);
        last.Undo();
        Main.Logger.Info($"Undo: shop purchase taken back for player {player.NetId}, {visit.Purchases.Count} left.");
        if (LocalContext.IsMe(player)) Changed?.Invoke();
    }

    private static Visit VisitOf(Player player)
    {
        var room = player.RunState.CurrentRoom!;
        if (!_visits.TryGetValue(player, out var visit) || visit.Room != room)
            _visits.AddOrUpdate(player, visit = new Visit { Room = room });
        return visit;
    }

    // ------------------------------------------------------------------ purchases

    private static MethodBase TargetMethod() => _purchase!;

    [HarmonyPrefix]
    private static void BeforePurchase(MerchantEntry __instance, MerchantInventory? __0, bool __1, out Purchase? __state)
    {
        __state = null;
        try
        {
            var player = (Player)_player!.GetValue(__instance)!;
            // __1: Lord's Parasol is taking everything for free, as part of another purchase or on arrival.
            if (!Rules.Current.UndoPurchases || __0 is null || __1 || !__instance.IsStocked || !__instance.EnoughGold) return;
            if (player.RunState.CurrentRoom is not (MerchantRoom or EventRoom { CanonicalEvent: FakeMerchant })) return;
            if (player.RunState.GameMode.ToString() == "Blitz") return;   // beta only: picks, not purchases

            __state = new Purchase(player, __0, __instance);
            if (!_shopsAreShared) Send(Sts2TimeMachineShopMessage.Buying);
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this purchase: {ex}"); }
    }

    [HarmonyPostfix]
    private static void AfterPurchase(Purchase? __state, ref Task<bool> __result)
    {
        if (__state is null) return;
        var buying = Remember(__result, __state);
        VisitOf(__state.Step.Player).Buying = buying;
        __result = buying;
    }

    private static async Task<bool> Remember(Task<bool> buying, Purchase purchase)
    {
        bool bought = false;
        var player = purchase.Step.Player;
        try { bought = await buying; }
        finally
        {
            bool undoable = bought && purchase.Step.Finish();
            if (undoable) VisitOf(player).Purchases.Push(purchase);
            else if (bought) VisitOf(player).Purchases.Clear();   // can't be undone, so nothing before it can
            if (!_shopsAreShared)
                Send(undoable ? Sts2TimeMachineShopMessage.Bought : Sts2TimeMachineShopMessage.NotBought);
            // Refresh the button once this task counts as finished.
            if (LocalContext.IsMe(player)) _ = RefreshLater();
        }
        return bought;
    }

    private static async Task RefreshLater()
    {
        await Task.Yield();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ the other machines

    [HarmonyPatch]
    internal static class Listener
    {
        /// <summary>The buffer is new for every run, and holds messages until we're in the same room.</summary>
        [HarmonyPatch(typeof(RunManager), nameof(RunManager.Launch))]
        [HarmonyPostfix]
        private static void Listen() =>
            RunManager.Instance.RunLocationTargetedBuffer.RegisterMessageHandler<Sts2TimeMachineShopMessage>(OnMessage);
    }

    private static void Send(byte kind)
    {
        var manager = RunManager.Instance;
        if (manager.NetService.Type == NetGameType.Singleplayer) return;
        manager.NetService.SendMessage(new Sts2TimeMachineShopMessage
            { kind = kind, Location = manager.RunLocationTargetedBuffer.CurrentLocation });
    }

    internal static void OnMessage(Sts2TimeMachineShopMessage message, ulong sender)
    {
        if (RunManager.Instance.DebugOnlyGetState()?.GetPlayer(sender) is not { } player || LocalContext.IsMe(player)) return;
        switch (message.kind)
        {
            case Sts2TimeMachineShopMessage.Buying:
                VisitOf(player).Purchases.Push(new Purchase(player, null, null));
                break;
            case Sts2TimeMachineShopMessage.Bought:
                if (VisitOf(player).Purchases.TryPeek(out var bought)) bought.Step.Finish();
                break;
            case Sts2TimeMachineShopMessage.NotBought:
                VisitOf(player).Purchases.TryPop(out _);
                break;
            case Sts2TimeMachineShopMessage.Undo:
                TaskHelper.RunSafely(UndoWhenBought(player));
                break;
        }
    }

    private static async Task UndoWhenBought(Player player)
    {
        await VisitOf(player).Buying;   // our copy of the purchase may still be running
        TakeBack(player);
    }
}

/// <summary>One purchase, with the player and the shop as they were before it.</summary>
internal sealed class Purchase
{
    private static FieldInfo? _modifiedCard, _modifyingRelics;

    internal static bool Resolve(out string? error)
    {
        _modifiedCard = AccessTools.Field(typeof(CardCreationResult), "_modifiedCard");
        _modifyingRelics = AccessTools.Field(typeof(CardCreationResult), "_modifyingRelics");
        error = _modifiedCard is null || _modifyingRelics?.FieldType != typeof(List<RelicModel>)
            ? "CardCreationResult's fields not found" : null;
        return error is null;
    }

    /// <summary>One slot in the shop: every field except its events, and the card on offer in detail.</summary>
    private sealed record Slot(MerchantEntry Entry, List<(FieldInfo field, object? value)> Fields,
                               SerializableCard? Card, SerializableCard? Original,
                               CardModel? ModifiedCard, List<RelicModel>? ModifyingRelics);

    private readonly List<Slot> _slots = new();

    internal UndoStep Step { get; }
    internal string Name { get; } = "";
    internal int Cost { get; }

    /// <param name="shop">Null on another player's machine on the regular branch, which has no copy of the shop.</param>
    internal Purchase(Player player, MerchantInventory? shop, MerchantEntry? bought)
    {
        Step = new UndoStep(player);
        if (shop is null || bought is null) return;

        Cost = bought.Cost;
        Name = bought switch
        {
            MerchantCardEntry { CreationResult: { } result } => result.Card.Title,
            MerchantRelicEntry { Model: { } relic } => relic.Title.GetFormattedText(),
            MerchantPotionEntry { Model: { } potion } => potion.Title.GetFormattedText(),
            _ => new LocString("merchant_room", "MERCHANT.cardRemovalService.title").GetFormattedText(),
        };

        foreach (var entry in shop.AllEntries)
        {
            var fields = new List<(FieldInfo, object?)>();
            for (var type = entry.GetType(); type is not null && type != typeof(object); type = type.BaseType)
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                                                     BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!field.IsInitOnly && !typeof(Delegate).IsAssignableFrom(field.FieldType))
                        fields.Add((field, field.GetValue(entry)));

            var result = (entry as MerchantCardEntry)?.CreationResult;
            _slots.Add(new Slot(entry, fields, result?.Card.ToSerializable(), result?.originalCard.ToSerializable(),
                result is null ? null : (CardModel?)_modifiedCard!.GetValue(result),
                result is null ? null : ((List<RelicModel>)_modifyingRelics!.GetValue(result)!).ToList()));
        }
    }

    internal void Undo()
    {
        Step.Undo();

        foreach (var slot in _slots)
        {
            object? now = OnOffer(slot.Entry);
            foreach (var (field, value) in slot.Fields) field.SetValue(slot.Entry, value);
            object? then = OnOffer(slot.Entry);

            if (then is CardCreationResult result) SetModified(result, slot, slot.ModifiedCard);

            // Whatever was sold from this slot went to the player and is used up. Put a new copy on offer.
            if (then is null || ReferenceEquals(now, then)) continue;
            object fresh = then switch
            {
                CardCreationResult => FreshCard(slot),
                RelicModel relic => relic.CanonicalInstance.ToMutable(),
                PotionModel potion => potion.CanonicalInstance.ToMutable(),
                _ => then,
            };
            slot.Fields.First(f => ReferenceEquals(f.value, then)).field.SetValue(slot.Entry, fresh);
        }

        foreach (var slot in _slots) slot.Entry.OnMerchantInventoryUpdated();
    }

    private CardCreationResult FreshCard(Slot slot)
    {
        var (run, player) = (Step.Player.RunState, Step.Player);
        var result = new CardCreationResult(run.LoadCard(slot.Original!, player));
        if (slot.ModifiedCard is not null) SetModified(result, slot, run.LoadCard(slot.Card!, player));
        return result;
    }

    /// <summary>The card as changed by relics (Molten Egg upgrades it), and which relics those were.</summary>
    private static void SetModified(CardCreationResult result, Slot slot, CardModel? modified)
    {
        _modifiedCard!.SetValue(result, modified);
        var relics = (List<RelicModel>)_modifyingRelics!.GetValue(result)!;
        relics.Clear();
        relics.AddRange(slot.ModifyingRelics!);
    }

    private static object? OnOffer(MerchantEntry entry) => entry switch
    {
        MerchantCardEntry card => card.CreationResult,
        MerchantRelicEntry relic => relic.Model,
        MerchantPotionEntry potion => potion.Model,
        _ => null,
    };
}
