using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// Appends a "reroll" option to every Ancient's boon offer.
///
/// HOW IT WORKS (all verified against decompiled v0.107.1 -- research/decompiled-answers.md §6):
///
/// AncientEventModel.GenerateInitialOptionsWrapper() is what produces the three boons; it runs
/// Hook.ShouldAllowAncient, calls GenerateInitialOptions(), applies DebugOption and
/// ReplaceNullOptions, and stores the result in GeneratedOptions. SetInitialEventState then
/// hands that list to EventModel.SetEventState(InitialDescription, options).
///
/// We postfix the wrapper and append one extra EventOption whose OnChosen re-invokes the
/// wrapper and re-applies SetEventState -- which is exactly how vanilla multi-page events move
/// between pages, so the screen refreshes with a fresh offer and no custom UI is needed.
/// Each reroll replaces the entire option list, so the button is a fresh EventOption every time
/// and never needs DisableOnChosen:false (see BuildRerollOption).
///
/// WHY THIS IS CO-OP SAFE WITH NO NETWORKING (corrected in 0.2.0):
///   * Clicking ANY event option sends only its INDEX (EventSynchronizer.ChooseLocalOption ->
///     OptionIndexChosenMessage), and every peer runs ChooseOptionForEvent(player, index) on its
///     own copy of that player's event. So the Reroll button must exist on EVERY peer's copy of
///     every player's offer, at the same index. 0.1.0 added it only for the local player, which
///     in co-op made a partner's game throw "only 3 options available" on a reroll, and map a
///     post-reroll pick onto the ORIGINAL offer. Now every copy gets it, and every peer rerolls.
///   * Ancients are not shared (EventModel.IsShared == false), and each event's Rng is
///     new Rng(runSeed + playerSlotIndex + hash(eventId)) -- per player, derived, and identical on
///     every peer, so all peers reroll to the same new offer.
///   * Neow.GenerateInitialOptions draws ONLY from base.Rng; it never touches RunState.Rng.*
///     or PlayerRng.*.
///   * The checksum (NetFullCombatState.FromRun) hashes runState.Rng.ToSerializable() plus
///     combat state. A reroll advances neither, so exiting the Ancient room -- which DOES
///     generate a checksum for deterministic events -- cannot diverge.
/// Each player therefore rerolls their own offer locally and independently.
///
/// We deliberately mutate __result rather than GeneratedOptions, so the reroll option stays out
/// of AncientEventModel.UpdateRunHistory()'s view of the player's actual choices.
/// </summary>
[HarmonyPatch]
internal static class AncientRerollPatch
{
    internal const string RerollTextKey = "STS2ANCIENTREROLL_REROLL";
    private const string CardRewardUiTable = "card_reward_ui";

    // Resolved once at init; null means "disable rather than guess" (see Main.Initialize).
    private static MethodInfo? _wrapper;
    private static MethodInfo? _setEventState;

    internal static bool Resolve(out string? error)
    {
        _wrapper = AccessTools.Method(typeof(AncientEventModel), "GenerateInitialOptionsWrapper");
        _setEventState = AccessTools.Method(typeof(EventModel), "SetEventState",
            new[] { typeof(LocString), typeof(IEnumerable<EventOption>) });

        if (_wrapper is null) { error = "AncientEventModel.GenerateInitialOptionsWrapper not found"; return false; }
        if (_setEventState is null) { error = "EventModel.SetEventState(LocString, IEnumerable<EventOption>) not found"; return false; }
        error = null;
        return true;
    }

    private static MethodBase TargetMethod() =>
        AccessTools.Method(typeof(AncientEventModel), "GenerateInitialOptionsWrapper");

    [HarmonyPostfix]
    private static void AppendRerollOption(AncientEventModel __instance, ref IReadOnlyList<EventOption> __result)
    {
        try
        {
            if (_wrapper is null || _setEventState is null) return;

            var player = __instance.Owner;
            if (player is null) return;

            // NOT local-only: every peer's copy of every player's offer needs the button at the
            // same index, or option indices stop lining up across peers (see class comment).

            // Vetoed ancients return a single PROCEED option, and a prefinished event returns
            // an empty list. Neither is a real offer, so neither gets a reroll button.
            if (__result is null || __result.Count == 0) return;
            if (__result.Count == 1 && __result[0].IsProceed) return;

            if (Rules.RerollsLeft(__instance) == 0) return;

            var rerollOption = BuildRerollOption(__instance, player);
            if (rerollOption is null) return;   // unsafe to render; leave vanilla alone

            var options = new List<EventOption>(__result);
            options.Add(rerollOption);
            __result = options;
        }
        catch (Exception ex)
        {
            // A throw here would propagate into the Ancient screen's setup and break the run.
            Main.Logger.Error($"AppendRerollOption failed, leaving the offer untouched: {ex}");
        }
    }

    /// <summary>
    /// Build the reroll option.
    ///
    /// MUST use the ctor that takes explicit Title/Description LocStrings. The shorter
    /// `EventOption(eventModel, onChosen, textKey, ...)` overloads resolve text via
    /// `eventModel.GetOptionTitle/GetOptionDescription(textKey)`, which return **null** for a key
    /// that isn't in the event's loc table -- and the ctor then calls AddLocVars ->
    /// CharacterModel.AddDetailsTo(Description), which dereferences it:
    ///     NullReferenceException at CharacterModel.AddDetailsTo(LocString str)
    /// That was the v0.1 bug: the button silently never appeared.
    ///
    /// Note we do NOT get `disableOnChosen: false` with this ctor (DisableOnChosen has no setter
    /// and defaults to true). That's fine: Reroll() replaces the whole option list via
    /// SetEventState, so every reroll renders a BRAND-NEW option instance with WasChosen false.
    /// The old object's flag is never consulted again.
    /// </summary>
    /// <returns>null when we cannot build a safe option, in which case no button is added.</returns>
    private static EventOption? BuildRerollOption(AncientEventModel ancient, Player player)
    {
        // Our own text (Text.cs merges it into the live loc table). Fall back to the game's
        // localized "Reroll" for both lines if the merge can't be verified.
        var title = Text.Get(Text.RerollTitle) ?? RerollLabel();
        int? left = Rules.RerollsLeft(ancient);
        var description = Text.Get(left is null ? Text.RerollDescription : Text.RerollsLeftDescription) ?? title;
        if (left is not null) description?.Add("Left", left.Value);
        if (title is null || description is null) return null;

        return new EventOption(
                ancient,
                () => Reroll(ancient, player),
                title,
                description,
                RerollTextKey,
                Array.Empty<IHoverTip>())
            .ThatWontSaveToChoiceHistory();
    }

    /// <summary>
    /// Reuse the game's OWN localized "Reroll" label, which lives in the card-reward UI table:
    /// `CardRewardAlternative.Title => new LocString("card_reward_ui", "OPTION_" + id + ".name")`,
    /// and Driftwood's alternative uses the id "REROLL". That gives correct text in all 15
    /// languages with no .pck and no localization_override file of our own.
    ///
    /// HARD RULE, learned the hard way: never hand the game a LocString whose key we have not
    /// verified with LocString.Exists. Resolution THROWS on a missing key --
    ///     LocException: Key= not found in table=card_reward_ui
    /// -- and it throws during UI rendering, i.e. outside our try/catch, which killed the whole
    /// run ("Exception starting singleplayer run"). An unverified key is worse than no button.
    ///
    /// Returns null when the key is absent, in which case we add no button at all.
    /// </summary>
    private static LocString? RerollLabel()
    {
        const string key = "OPTION_REROLL.name";
        if (LocString.Exists(CardRewardUiTable, key))
            return new LocString(CardRewardUiTable, key);

        Main.Logger.Warn($"'{CardRewardUiTable}/{key}' is missing in this build, so no reroll " +
                         "button will be shown (a missing key would throw during rendering).");
        return null;
    }

    private static Task Reroll(AncientEventModel ancient, Player player)
    {
        try
        {
            if (Rules.RerollsLeft(ancient) == 0) return Task.CompletedTask;
            Rules.RerollUsed(ancient);

            // Re-invoking the WRAPPER (not raw GenerateInitialOptions) preserves
            // Hook.ShouldAllowAncient, DebugOption and ReplaceNullOptions -- and lets other
            // mods that patch the wrapper (e.g. RitsuLib's appended ancient options) re-apply.
            // Our own postfix runs again too, so the new offer keeps its reroll button until
            // the cap is hit.
            var fresh = (IReadOnlyList<EventOption>?)_wrapper!.Invoke(ancient, null);
            if (fresh is null || fresh.Count == 0)
            {
                Main.Logger.Warn("Reroll produced no options; leaving the current offer in place.");
                return Task.CompletedTask;
            }

            // Re-entering the initial page is exactly what a vanilla multi-page event does.
            _setEventState!.Invoke(ancient, new object[] { ancient.InitialDescription, fresh });

            int? left = Rules.RerollsLeft(ancient);
            Main.Logger.Info($"Rerolled {ancient.Id.Entry}" + (left.HasValue ? $" ({left} left)" : " (unlimited)"));
        }
        catch (Exception ex)
        {
            Main.Logger.Error($"Reroll failed: {ex}");
        }

        return Task.CompletedTask;
    }
}
