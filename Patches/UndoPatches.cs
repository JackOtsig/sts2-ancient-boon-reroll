using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// UNDO A BOON. After a boon resolves, instead of finishing the Ancient the player gets a page with
/// two options -- Keep (finish as normal) and Undo (put everything back and show the offer again).
///
/// WHY OPTIONS, NOT A CUSTOM BUTTON OR NETWORK MESSAGE (decompile v0.107.1):
///   Clicking an event option calls EventSynchronizer.ChooseLocalOption(index), which runs it
///   locally AND sends OptionIndexChosenMessage(index); every other peer then runs
///   ChooseOptionForEvent(player, index) on ITS copy of that player's event. Every machine
///   simulates every player's Ancient. So if Keep and Undo are ordinary options, they replay on
///   every peer through the game's own sync -- no new message types, no wire-ID concerns.
///   The same fact is why every patch here runs for EVERY player, not just the local one.
///
/// WHEN UNDO IS AVAILABLE: from the moment the boon resolves until Keep is chosen. The event is
/// not finished in between, so EventRoom does not write its "Ancient done" save, and the run is
/// still in the Ancient room -- well before the next combat (row 1 after an Ancient is always a
/// Monster). Save &amp; Quit on the Keep/Undo page reloads the node-entry save, i.e. the original
/// offer, exactly like vanilla does for boons that open a reward screen.
///
/// RE-PICKING GIVES THE SAME RESULT: the boon's randomness comes from PlayerRng (Rewards,
/// Transformations), which Undo rewinds. Undo is for switching boons, not re-rolling an outcome.
///
/// THE OFFER COMES BACK EXACTLY: we remember the event Rng's counter before each offer was
/// generated (initial or rerolled), and Undo regenerates from that point, giving the same boons
/// as fresh, never-chosen option objects.
/// </summary>
[HarmonyPatch]
internal static class UndoPatches
{
    internal const string KeepKey = "STS2ANCIENTREROLL_KEEP";
    internal const string UndoKey = "STS2ANCIENTREROLL_UNDO";

    /// <summary>Pick in progress for this event instance (one instance per player per peer).</summary>
    private static readonly ConditionalWeakTable<EventModel, PickSnapshot> _picks = new();

    /// <summary>Event Rng counter just before the CURRENT offer was generated.</summary>
    private static readonly ConditionalWeakTable<AncientEventModel, MegaCrit.Sts2.Core.Saves.SerializableRng> _offerCounter = new();

    /// <summary>Set while Keep calls the real Done(), so our prefix lets it through.</summary>
    [ThreadStatic] private static bool _finishingForReal;

    private static MethodInfo? _done;
    private static MethodInfo? _wrapper;
    private static MethodInfo? _setEventState;

    internal static bool Enabled { get; private set; }

    internal static bool Resolve(out string? error)
    {
        _done = AccessTools.Method(typeof(AncientEventModel), "Done");
        _wrapper = AccessTools.Method(typeof(AncientEventModel), "GenerateInitialOptionsWrapper");
        _setEventState = AccessTools.Method(typeof(EventModel), "SetEventState",
            new[] { typeof(LocString), typeof(IEnumerable<EventOption>) });

        error = _done is null ? "AncientEventModel.Done not found"
              : _wrapper is null ? "AncientEventModel.GenerateInitialOptionsWrapper not found"
              : _setEventState is null ? "EventModel.SetEventState not found"
              : null;

        if (error is null && !PickSnapshot.Resolve(out error)) { }
        Enabled = error is null;
        return Enabled;
    }

    // ------------------------------------------------------------------ 1. remember each offer

    [HarmonyPatch(typeof(AncientEventModel), "GenerateInitialOptionsWrapper")]
    [HarmonyPrefix]
    private static void RecordOfferCounter(AncientEventModel __instance)
    {
        try
        {
            if (!Enabled || __instance.Rng is null) return;
            // 0.2.4 (game 0.111.1): the Rng now saves its full state, so remember that instead of a counter.
            _offerCounter.AddOrUpdate(__instance, __instance.Rng.ToSerializable());
        }
        catch (Exception ex) { Main.Logger.Error($"RecordOfferCounter: {ex}"); }
    }

    // ------------------------------------------------------------------ 2. snapshot before a pick

    /// <summary>
    /// Both undos start here. Game 0.115.0 makes a choice wait until the player's previous one has
    /// finished, so ChooseOptionForEvent can run long before the choice does. GetChosenOption (new in
    /// 0.115.0) always runs right before it.
    /// </summary>
    [HarmonyPatch]
    internal static class BeforeChoice
    {
        private static MethodBase TargetMethod() =>
            typeof(EventSynchronizer).GetMethod("GetChosenOption", AccessTools.all)
            ?? AccessTools.Method(typeof(EventSynchronizer), "ChooseOptionForEvent");

        [HarmonyPrefix]
        private static void Snapshot(EventSynchronizer __instance, Player player, int optionIndex)
        {
            SnapshotBeforePick(__instance, player, optionIndex);
            EventUndoPatches.SnapshotBeforeFirstChoice(__instance, player);
        }
    }

    private static void SnapshotBeforePick(EventSynchronizer synchronizer, Player player, int optionIndex)
    {
        try
        {
            if (!Enabled) return;
            var ev = synchronizer.GetEventForPlayer(player);
            if (ev is not AncientEventModel || ev.IsFinished) return;
            if (optionIndex < 0 || optionIndex >= ev.CurrentOptions.Count) return;

            var option = ev.CurrentOptions[optionIndex];
            if (option.IsProceed || IsOurs(option.TextKey)) return;
            if (!Rules.Current.UndoBoons || !Rules.UndoLeft(player)) return;

            // Custom-mode Neow options (Draft, Insanity, Sealed Deck) strip Pandora's Box from EVERY
            // player's relic bag; we only snapshot the picker, so those stay un-undoable.
            if (ev is MegaCrit.Sts2.Core.Models.Events.Neow && player.RunState.Modifiers.Count > 0) return;

            // Multi-page boons: keep the snapshot from the FIRST click of this pick.
            if (_picks.TryGetValue(ev, out _)) return;

            _picks.Add(ev, PickSnapshot.Take(player));
        }
        catch (Exception ex)
        {
            // No snapshot just means no Undo for this pick; the pick itself must go ahead.
            Main.Logger.Error($"SnapshotBeforePick failed, Undo unavailable for this pick: {ex}");
        }
    }

    // ------------------------------------------------------------------ 3. Keep / Undo page

    [HarmonyPatch(typeof(AncientEventModel), "Done")]
    [HarmonyPrefix]
    private static bool OfferKeepOrUndo(AncientEventModel __instance)
    {
        if (_finishingForReal || !Enabled) return true;
        try
        {
            if (!_picks.TryGetValue(__instance, out var pick)) return true;

            var keep = BuildOption(__instance, KeepKey, Text.KeepTitle, Text.KeepDescription, () => Keep(__instance));
            if (keep is null) return true;   // can't render safely: finish normally

            // Some boons can't be rolled back (they rewrite the map). Still stop on the page, with
            // Keep only, so the player sees why there is no Undo instead of wondering.
            string? why = pick.WhyNotUndoable();
            if (why is not null)
            {
                Main.Logger.Info($"Undo not offered for this pick: {why}.");
                var notice = Text.Get(Text.NoUndoPage);
                if (notice is null) return true;
                _setEventState!.Invoke(__instance, new object[] { notice, new[] { keep } });
                return false;
            }

            var page = Text.Get(Text.ConfirmPage);
            var undo = BuildOption(__instance, UndoKey, Text.UndoTitle, Text.UndoDescription, () => Undo(__instance));
            if (page is null || undo is null) return true;

            pick.MarkPickFinished();
            _setEventState!.Invoke(__instance, new object[] { page, new[] { keep, undo } });
            return false;
        }
        catch (Exception ex)
        {
            Main.Logger.Error($"Keep/Undo page failed, finishing the Ancient normally: {ex}");
            return true;
        }
    }

    private static Task Keep(AncientEventModel ancient)
    {
        _picks.Remove(ancient);
        _finishingForReal = true;
        try { _done!.Invoke(ancient, null); }
        catch (Exception ex) { Main.Logger.Error($"Keep: finishing the Ancient failed: {ex}"); }
        finally { _finishingForReal = false; }
        return Task.CompletedTask;
    }

    private static Task Undo(AncientEventModel ancient)
    {
        try
        {
            if (!_picks.TryGetValue(ancient, out var pick))
            {
                Main.Logger.Warn("Undo chosen but no snapshot exists; keeping the boon instead.");
                return Keep(ancient);
            }
            if (pick.TradedSince)
            {
                Main.Logger.Info($"Undo: {ancient.Id.Entry} left as it is for player {pick.Player.NetId}, there has been a trade since.");
                var blocked = Text.Get(Text.UndoBlocked);
                var keep = BuildOption(ancient, KeepKey, Text.KeepTitle, Text.KeepDescription, () => Keep(ancient));
                if (blocked is null || keep is null) return Keep(ancient);
                _setEventState!.Invoke(ancient, new object[] { blocked, new[] { keep } });
                return Task.CompletedTask;
            }
            _picks.Remove(ancient);

            Rules.UndoUsed(pick.Player);
            pick.Restore();

            // Same offer, fresh objects: rewind the event Rng to just before this offer was
            // generated and generate it again. The wrapper prefix re-records the same counter and
            // the reroll postfix re-appends the Reroll button.
            if (_offerCounter.TryGetValue(ancient, out var before) && ancient.Rng is not null)
                ancient.Rng.LoadFromSerializable(before);

            var offer = (IReadOnlyList<EventOption>?)_wrapper!.Invoke(ancient, null);
            if (offer is null || offer.Count == 0)
            {
                Main.Logger.Error("Undo: regenerating the offer produced nothing; finishing the Ancient.");
                return Keep(ancient);
            }
            _setEventState!.Invoke(ancient, new object[] { ancient.InitialDescription, offer });

            Main.Logger.Info($"Undo: {ancient.Id.Entry} restored for player {pick.Player.NetId}.");
        }
        catch (Exception ex)
        {
            // The click already cleared the option buttons (NEventRoom calls Layout.ClearOptions
            // before syncing), so returning without a new state would strand the player on an
            // empty screen. Finish the Ancient instead: worst case they keep a partly restored pick.
            Main.Logger.Error($"Undo failed, finishing the Ancient so the run can continue: {ex}");
            return Keep(ancient);
        }
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ helpers

    internal static bool IsOurs(string? textKey) =>
        textKey is KeepKey or UndoKey or AncientRerollPatch.RerollTextKey;

    private static EventOption? BuildOption(AncientEventModel ancient, string textKey,
                                            string titleKey, string descriptionKey, Func<Task> onChosen)
    {
        var title = Text.Get(titleKey);
        var description = Text.Get(descriptionKey);
        if (title is null || description is null) return null;

        return new EventOption(ancient, onChosen, title, description, textKey, Array.Empty<IHoverTip>())
            .ThatWontSaveToChoiceHistory();
    }
}
