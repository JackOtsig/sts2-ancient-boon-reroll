using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// UNDO AT A REST SITE. After a choice, Undo is offered next to Proceed as one more rest site option.
/// With Miniature Tent, which allows several choices, each Undo takes back one.
///
/// The game already handles options that are still there after a choice (Miniature Tent again): the
/// player can Proceed, and whatever is left is skipped. Every machine runs every player's choices by
/// their place in the list, so an option that every machine adds needs no network code.
///
/// The list is changed inside Hook.ShouldDisableRemainingRestSiteOptions. The game calls it once per
/// successful choice, right before it updates the list, and with nothing else able to run in between.
/// </summary>
[HarmonyPatch]
internal static class RestSitePatches
{
    internal sealed class Choice
    {
        internal required RestSiteOption Option;
        internal required UndoStep Step;
        internal required List<RestSiteOption> Offer;
        internal required RestLedger.Entry Entry;
    }

    private sealed class Visit
    {
        internal Choice? Current;
        internal RestLedger.Entry? Entry;
        internal Task Choosing = Task.CompletedTask;
        internal int Index;
        internal bool Undone, Spares;
    }

    private static readonly ConditionalWeakTable<Player, Visit> _visits = new();
    private static AccessTools.FieldRef<NRestSiteRoom, NProceedButton>? _proceed;
    private static AccessTools.FieldRef<NRestSiteCharacter, Control?>? _confirmation;

    internal static bool Resolve(out string? error)
    {
        try
        {
            _proceed = AccessTools.FieldRefAccess<NRestSiteRoom, NProceedButton>("_proceedButton");
            _confirmation = AccessTools.FieldRefAccess<NRestSiteCharacter, Control?>("_selectedOptionConfirmation");
        }
        catch (Exception ex) { error = ex.Message; return false; }
        return PickSnapshot.Resolve(out error);
    }

    // ------------------------------------------------------------------ every machine

    [HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.BeginRestSite))]
    [HarmonyPostfix]
    private static void Arrive(RestSiteSynchronizer __instance)
    {
        try { RestLedger.Begin(RunManager.Instance.DebugOnlyGetState()?.Players ?? []); }
        catch (Exception ex) { Main.Logger.Error($"Rest site HP record failed: {ex}"); }
    }

    [HarmonyPatch(typeof(RestSiteSynchronizer), "ChooseOption")]
    [HarmonyPrefix]
    private static void BeforeChoice(RestSiteSynchronizer __instance, Player player, int optionIndex)
    {
        RestLedger.StopRecordingHere();
        try
        {
            var visit = _visits.GetOrCreateValue(player);
            visit.Current = null;
            visit.Entry = null;
            visit.Index = optionIndex;
            visit.Undone = false;
            var options = __instance.GetOptionsForPlayer(player);
            if (optionIndex >= options.Count || options[optionIndex] is UndoRestSiteOption) return;

            // Every choice's heals are recorded, undoable or not: Undo works out HP from all of them.
            visit.Entry = RestLedger.Start();
            if (!Rules.Current.UndoRestSites || !Rules.UndoLeft(player)) return;
            var option = options[optionIndex];
            // Options added by other mods haven't been checked, so they can't be undone.
            if (option.GetType().Assembly != typeof(RestSiteOption).Assembly) return;
            visit.Current = new Choice { Option = option, Offer = options.ToList(), Step = new UndoStep(player), Entry = visit.Entry };
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this rest site choice: {ex}"); }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.ShouldDisableRemainingRestSiteOptions))]
    [HarmonyPostfix]
    private static void UpdateOffer(Player player, ref bool __result)
    {
        try
        {
            if (!_visits.TryGetValue(player, out var visit)) return;
            if (RunManager.Instance.RestSiteSynchronizer.GetOptionsForPlayer(player) is not List<RestSiteOption> options) return;
            if (visit.Index >= options.Count) return;

            if (options[visit.Index] is UndoRestSiteOption undo)
            {
                // The game now removes the option at Index. Put one there for it to remove.
                options.Clear();
                options.AddRange(undo.Choice.Offer);
                options.Insert(visit.Index, undo);
                __result = false;
                visit.Undone = !undo.Choice.Offer.Any(o => o is UndoRestSiteOption);
                player.RunState.CurrentMapPointHistoryEntry?.GetEntry(player.NetId).RestSiteChoices.Remove(undo.OptionId);
                return;
            }

            if (visit.Current is not { } choice || !choice.Step.Finish()) return;
            if (!Text.AddRestSiteText()) return;

            if (__result)
            {
                // The game would clear the list, which ends the rest site. Keep Undo, and leave the
                // chosen option at Index for the game to remove. Tidy drops any spare copies of it.
                options.Clear();
                options.AddRange(Enumerable.Repeat(choice.Option, Math.Max(1, visit.Index)));
                options.Insert(visit.Index == 0 ? 1 : 0, new UndoRestSiteOption(player, choice));
                visit.Spares = visit.Index > 1;
                __result = false;
            }
            else
            {
                // An older Undo is in this choice's Offer, so it comes back when this one is undone.
                options.RemoveAll(o => o is UndoRestSiteOption);
                options.Add(new UndoRestSiteOption(player, choice));
            }
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this rest site choice: {ex}"); }
    }

    [HarmonyPatch(typeof(RestSiteSynchronizer), "ChooseOption")]
    [HarmonyPostfix]
    private static void AfterChoice(RestSiteSynchronizer __instance, Player player, ref Task<bool> __result)
    {
        // The choice itself already has the entry (an async method keeps what was set when it began).
        // Clear it here so whatever the caller does next isn't recorded as part of this choice.
        RestLedger.StopRecordingHere();
        __result = Tidy(__instance, player, __result, _visits.TryGetValue(player, out var visit) ? visit.Entry : null);
        _visits.GetOrCreateValue(player).Choosing = __result;
    }

    /// <summary>
    /// Another player's next choice can arrive before this machine has finished their last one (Mend
    /// waits for its target to come over the network). Its index is for the list as it will be, so
    /// hold it until then. Their own machine never sends one early: its buttons wait too.
    /// </summary>
    [HarmonyPatch(typeof(RestSiteSynchronizer), "HandleRestSiteOptionChosenMessage")]
    [HarmonyPrefix]
    private static bool WaitForTheLastChoice(RestSiteSynchronizer __instance, OptionIndexChosenMessage message, ulong senderId)
    {
        if (RunManager.Instance.DebugOnlyGetState()?.GetPlayer(senderId) is not { } player
            || !_visits.TryGetValue(player, out var visit) || visit.Choosing.IsCompleted) return true;
        TaskHelper.RunSafely(Later(visit.Choosing, __instance, message, senderId));
        return false;
    }

    private static async Task Later(Task choosing, RestSiteSynchronizer synchronizer, OptionIndexChosenMessage message, ulong senderId)
    {
        try { await choosing; } catch { /* the game reports its own failures */ }
        // Back through the game's handler, and this check: another may have started in the meantime.
        AccessTools.Method(typeof(RestSiteSynchronizer), "HandleRestSiteOptionChosenMessage")
            .Invoke(synchronizer, new object[] { message, senderId });
    }

    private static async Task<bool> Tidy(RestSiteSynchronizer synchronizer, Player player, Task<bool> choosing, RestLedger.Entry? entry)
    {
        bool chosen = false;
        try { chosen = await choosing; }
        finally { if (!chosen && entry is not null) RestLedger.Drop(entry); }
        if (_visits.TryGetValue(player, out var visit) && visit.Spares)
        {
            visit.Spares = false;
            (synchronizer.GetOptionsForPlayer(player) as List<RestSiteOption>)?.RemoveAll(o => o is not UndoRestSiteOption);
        }
        return chosen;
    }

    // ------------------------------------------------------------------ the local player's screen

    /// <summary>Undo has no picture of its own, so it shows the choice it takes back.</summary>
    [HarmonyPatch(typeof(RestSiteOption), nameof(RestSiteOption.Icon), MethodType.Getter)]
    [HarmonyPrefix]
    private static bool UndoIcon(RestSiteOption __instance, ref Texture2D __result)
    {
        if (__instance is not UndoRestSiteOption undo) return true;
        __result = undo.Choice.Option.Icon;
        return false;
    }

    /// <summary>Back at the start with nothing chosen, the player can't leave yet, as usual.</summary>
    [HarmonyPatch(typeof(NRestSiteRoom), "ShowProceedButton")]
    [HarmonyPrefix]
    private static bool HideProceed(NRestSiteRoom __instance)
    {
        if (LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState()) is not { } me) return true;
        if (!_visits.TryGetValue(me, out var visit) || !visit.Undone || __instance.Options.Count == 0) return true;
        _proceed!(__instance).Disable();
        NMapScreen.Instance?.SetTravelEnabled(false);
        return false;
    }

    /// <summary>In co-op everyone sees a picture of what each player chose. Take it away again.</summary>
    [HarmonyPatch(typeof(NRestSiteCharacter), nameof(NRestSiteCharacter.ShowSelectedRestSiteOption))]
    [HarmonyPrefix]
    private static bool HideChoice(NRestSiteCharacter __instance, RestSiteOption option)
    {
        if (option is not UndoRestSiteOption) return true;
        if (_confirmation!(__instance) is { } shown && GodotObject.IsInstanceValid(shown)) shown.QueueFree();
        _confirmation(__instance) = null;
        return false;
    }
}

internal sealed class UndoRestSiteOption : RestSiteOption
{
    internal RestSitePatches.Choice Choice { get; }

    internal UndoRestSiteOption(Player owner, RestSitePatches.Choice choice) : base(owner) => Choice = choice;

    public override string OptionId => Text.RestSiteUndoId;
    public override bool IsEnabled => Choice.Step.CanUndo && Rules.UndoLeft(Owner);
    public override IEnumerable<string> AssetPaths => Choice.Option.AssetPaths;

    public override LocString Description
    {
        get
        {
            var text = new LocString(Text.RestSiteTable, IsEnabled ? Text.RestSiteUndoDescription
                : Rules.UndoLeft(Owner) ? Text.RestSiteUndoBlocked : Text.RestSiteUndoUsedUp);
            text.Add("Option", Choice.Option.Title.GetFormattedText());
            return text;
        }
    }

    public override Task<bool> OnSelect()
    {
        if (!IsEnabled) return Task.FromResult(false);
        Rules.UndoUsed(Owner);
        RestLedger.Undo(Choice.Entry, Owner, Choice.Step.Undo);
        Main.Logger.Info($"Undo: rest site {Choice.Option.OptionId} taken back for player {Owner.NetId}.");
        return Task.FromResult(true);
    }
}
