using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Multiplayer.Game;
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
        /// <summary>Mend heals someone else: who, and their HP before, then how much they gained.</summary>
        internal Player? Mended;
        internal int Hp, MaxHp;
    }

    private sealed class Visit
    {
        internal Choice? Current;
        internal int Index;
        internal bool Undone, Spares;
    }

    private static readonly ConditionalWeakTable<Player, Visit> _visits = new();
    private static readonly AsyncLocal<Choice?> _mending = new();
    private static System.Reflection.MethodInfo? _owner;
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
        _owner = AccessTools.PropertyGetter(typeof(RestSiteOption), "Owner");
        if (_owner is null) { error = "RestSiteOption.Owner not found"; return false; }
        return PickSnapshot.Resolve(out error);
    }

    // ------------------------------------------------------------------ every machine

    [HarmonyPatch(typeof(RestSiteSynchronizer), "ChooseOption")]
    [HarmonyPrefix]
    private static void BeforeChoice(RestSiteSynchronizer __instance, Player player, int optionIndex)
    {
        try
        {
            var visit = _visits.GetOrCreateValue(player);
            visit.Current = null;
            visit.Index = optionIndex;
            visit.Undone = false;
            var options = __instance.GetOptionsForPlayer(player);
            if (optionIndex >= options.Count || !Rules.Current.UndoRestSites || !Rules.UndoLeft(player)) return;
            var option = options[optionIndex];
            // Options added by other mods haven't been checked, so they can't be undone.
            if (option is UndoRestSiteOption || option.GetType().Assembly != typeof(RestSiteOption).Assembly) return;
            visit.Current = new Choice { Option = option, Offer = options.ToList(), Step = new UndoStep(player) };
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
            if (choice.Mended is { } mended)
            {
                choice.Hp = mended.Creature.CurrentHp - choice.Hp;
                choice.MaxHp = mended.Creature.MaxHp - choice.MaxHp;
            }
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
    private static void AfterChoice(RestSiteSynchronizer __instance, Player player, ref Task<bool> __result) =>
        __result = Tidy(__instance, player, __result);

    private static async Task<bool> Tidy(RestSiteSynchronizer synchronizer, Player player, Task<bool> choosing)
    {
        bool chosen = await choosing;
        if (_visits.TryGetValue(player, out var visit) && visit.Spares)
        {
            visit.Spares = false;
            (synchronizer.GetOptionsForPlayer(player) as List<RestSiteOption>)?.RemoveAll(o => o is not UndoRestSiteOption);
        }
        return chosen;
    }

    /// <summary>Mend heals another player. Remember who, and their HP right before it happens.</summary>
    [HarmonyPatch(typeof(MendRestSiteOption), nameof(MendRestSiteOption.OnSelect))]
    [HarmonyPrefix]
    private static void BeforeMend(MendRestSiteOption __instance)
    {
        var owner = (Player?)_owner!.Invoke(__instance, null);
        _mending.Value = owner is not null && _visits.TryGetValue(owner, out var visit) ? visit.Current : null;
    }

    [HarmonyPatch(typeof(MendRestSiteOption), nameof(MendRestSiteOption.GetHealAmount))]
    [HarmonyPrefix]
    private static void MendTarget(Player player)
    {
        if (_mending.Value is not { } choice) return;   // only asked so it can be shown
        (choice.Mended, choice.Hp, choice.MaxHp) = (player, player.Creature.CurrentHp, player.Creature.MaxHp);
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
        Choice.Step.Undo();
        if (Choice.Mended is { Creature: { } creature } mended)
            UndoStep.AdjustHp(mended, creature.CurrentHp - Choice.Hp, creature.MaxHp - Choice.MaxHp);
        Main.Logger.Info($"Undo: rest site {Choice.Option.OptionId} taken back for player {Owner.NetId}.");
        return Task.FromResult(true);
    }
}
