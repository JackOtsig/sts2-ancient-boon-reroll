using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// UNDO A CARD REWARD. After a card is taken, the rewards list gets an "Undo" row in its place, until
/// the player moves on. No reroll here on purpose: that is what the Driftwood relic is for.
///
/// Not in ? rooms and Ancients: the Undo at the end of those covers their card rewards.
/// </summary>
[HarmonyPatch]
internal static class CardRewardPatches
{
    private static readonly ConditionalWeakTable<CardReward, RewardsSet> _sets = new();
    private static readonly ConditionalWeakTable<RewardsSet, NRewardsScreen> _screens = new();

    private static FieldInfo? _rewardsSet, _buttons, _container, _proceed, _lastFocused;
    private static MethodInfo? _updateState;

    internal static bool Resolve(out string? error)
    {
        _rewardsSet = AccessTools.Field(typeof(NRewardsScreen), "_rewardsSet");
        _buttons = AccessTools.Field(typeof(NRewardsScreen), "_rewardButtons");
        _container = AccessTools.Field(typeof(NRewardsScreen), "_rewardsContainer");
        _proceed = AccessTools.Field(typeof(NRewardsScreen), "_proceedButton");
        _lastFocused = AccessTools.Field(typeof(NRewardsScreen), "_lastRewardFocused");
        _updateState = AccessTools.Method(typeof(NRewardsScreen), "UpdateScreenState");
        foreach (var (member, name) in new (MemberInfo?, string)[]
                 {
                     (_rewardsSet, "_rewardsSet"), (_buttons, "_rewardButtons"), (_container, "_rewardsContainer"),
                     (_proceed, "_proceedButton"), (_lastFocused, "_lastRewardFocused"), (_updateState, "UpdateScreenState"),
                 })
            if (member is null) { error = $"NRewardsScreen.{name} not found"; return false; }
        return CardPick.Resolve(out error);
    }

    // ------------------------------------------------------------------ every machine

    [HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.BeginRewardsSet))]
    [HarmonyPrefix]
    private static void RememberSet(RewardsSet set)
    {
        if (!Rules.Current.UndoCardRewards || set.DisallowSkipping || set.Player.RunState.CurrentRoom is EventRoom) return;
        foreach (var reward in set.Rewards.OfType<CardReward>()) _sets.AddOrUpdate(reward, set);
    }

    [HarmonyPatch(typeof(Reward), nameof(Reward.SelectUnsynchronized))]
    [HarmonyPrefix]
    private static void BeforePick(Reward __instance, out CardPick? __state)
    {
        __state = null;
        try
        {
            if (__instance is CardReward reward && _sets.TryGetValue(reward, out var set))
                __state = new CardPick(reward, set);
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this card reward: {ex}"); }
    }

    [HarmonyPatch(typeof(Reward), nameof(Reward.SelectUnsynchronized))]
    [HarmonyPostfix]
    private static void AfterPick(CardPick? __state, ref Task<bool> __result)
    {
        if (__state is not null) __result = AddUndo(__result, __state);
    }

    /// <summary>Runs before the game checks whether every reward is taken, so the list stays open.</summary>
    private static async Task<bool> AddUndo(Task<bool> picking, CardPick pick)
    {
        bool taken = await picking;
        try
        {
            if (taken && pick.Finish() && Rules.UndoLeft(pick.Reward.Player) && Text.Get(Text.UndoCard) is { } text)
            {
                var undo = new UndoCardReward(pick, text);
                pick.Set.Rewards.Add(undo);
                ShowRow(pick.Set, undo);
            }
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this card reward: {ex}"); }
        return taken;
    }

    // ------------------------------------------------------------------ the local player's screen

    [HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen._Ready))]
    [HarmonyPostfix]
    private static void RememberScreen(NRewardsScreen __instance) =>
        _screens.AddOrUpdate((RewardsSet)_rewardsSet!.GetValue(__instance)!, __instance);

    /// <summary>Add a row the way NRewardsScreen._Ready does. Does nothing for another player's list.</summary>
    internal static void ShowRow(RewardsSet set, Reward reward)
    {
        try
        {
            if (!_screens.TryGetValue(set, out var screen) || !GodotObject.IsInstanceValid(screen)) return;
            var row = NRewardButton.Create(reward, screen);
            row.Connect(NRewardButton.SignalName.RewardClaimed, Callable.From<NRewardButton>(screen.RewardCollectedFrom));
            row.Connect(NRewardButton.SignalName.RewardSkipped, Callable.From<NRewardButton>(screen.RewardSkippedFrom));
            row.Connect(Control.SignalName.FocusEntered, Callable.From(() => _lastFocused!.SetValue(screen, row)));
            ((List<Control>)_buttons!.GetValue(screen)!).Add(row);
            ((Control)_container!.GetValue(screen)!).AddChild(row);
            _updateState!.Invoke(screen, null);
        }
        catch (Exception ex) { Main.Logger.Error($"Could not show the row on the rewards screen: {ex}"); }
    }

    /// <summary>With only Undo rows left there is nothing to skip, so the button should say Proceed.</summary>
    [HarmonyPatch(typeof(NRewardsScreen), "UpdateScreenState")]
    [HarmonyPostfix]
    private static void LabelProceed(NRewardsScreen __instance)
    {
        var rows = (List<Control>)_buttons!.GetValue(__instance)!;
        var set = (RewardsSet)_rewardsSet!.GetValue(__instance)!;
        if (rows.Count == 0 || !set.Rewards.OfType<UndoCardReward>().Any()) return;   // leave the game's own label

        bool onlyUndo = rows.All(r => r is NRewardButton { Reward: UndoCardReward });
        var proceed = (NProceedButton)_proceed!.GetValue(__instance)!;
        proceed.UpdateText(onlyUndo ? NProceedButton.ProceedLoc : NProceedButton.SkipLoc);
        proceed.SetPulseState(onlyUndo);
    }
}
