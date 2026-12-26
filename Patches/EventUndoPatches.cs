using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// UNDO A ? ROOM. When an event ends, its last page gets an Undo next to Proceed. Undo puts the
/// player back as they were before their first choice and starts the event again.
///
/// Every event ends through EventModel.SetEventFinished, so one prefix covers them all. Both buttons
/// are ordinary event options, so the game's own sync replays them on every machine (see
/// UndoPatches). In group events they are voted on like any other option.
///
/// STARTING AGAIN: the event object goes back to its freshly created state and the game's own
/// BeginEvent runs on it again. Its random stream comes from the run seed and the snapshot rewinds
/// everything else it draws from, so it makes the same offer, and the same choice gives the same result.
///
/// NOT PAST A TRADE: if the player has traded since their first choice, Undo says it can't and leaves only
/// Proceed. The button is still there, because a trade can land before the last page on one machine and after
/// it on another. That is also why nothing else is checked: a potion used in that gap would do the same.
///
/// WHICH EVENTS: all 62 were read for this (0.111.1 and beta 0.114.0). Left out, see
/// <see cref="Supports"/>: five that don't work like the rest, and events added by other mods,
/// which nobody has checked. Choosing a fight also ends Undo. The host's Restart covers those.
/// </summary>
[HarmonyPatch]
internal static class EventUndoPatches
{
    private const string ProceedKey = "PROCEED";   // the game's own text, in every language
    private const string UndoKey = "STS2ANCIENTREROLL_EVENTUNDO";

    private sealed class Visit
    {
        internal required PickSnapshot.SetupState Setup;
        internal PickSnapshot? Pick;
        internal bool? GroupCanUndo;
    }

    /// <summary>One per event object: one per player, on every machine.</summary>
    private static readonly ConditionalWeakTable<EventModel, Visit> _visits = new();

    /// <summary>Set while Proceed calls the real SetEventFinished, so our prefix lets it through.</summary>
    [ThreadStatic] private static bool _finishingForReal;

    private static MethodInfo? _setEventFinished, _setEventState, _setOwner, _initializeVisuals;
    private static FieldInfo? _dynamicVars, _combatSynchronizer;

    internal static bool Resolve(out string? error)
    {
        _setEventFinished = AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
        _setEventState = AccessTools.Method(typeof(EventModel), "SetEventState",
            new[] { typeof(LocString), typeof(IEnumerable<EventOption>) });
        _setOwner = AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Owner));
        _dynamicVars = AccessTools.Field(typeof(EventModel), "_dynamicVars");
        _combatSynchronizer = AccessTools.Field(typeof(EventModel), "_combatSynchronizer");
        _initializeVisuals = AccessTools.Method(typeof(NEventLayout), "InitializeVisuals");   // cosmetic, may be null

        error = _setEventFinished is null ? "EventModel.SetEventFinished(LocString) not found"
              : _setEventState is null ? "EventModel.SetEventState not found"
              : _setOwner is null ? "EventModel.Owner setter not found"
              : _dynamicVars is null ? "EventModel._dynamicVars not found"
              : _combatSynchronizer is null ? "EventModel._combatSynchronizer not found"
              : null;
        return error is null && PickSnapshot.Resolve(out error);
    }

    internal static bool Supports(EventModel ev) =>
        ev is not AncientEventModel                     // UndoPatches handles those
        && ev.GetType().Assembly == typeof(EventModel).Assembly
        && ev is not (TheArchitect                      // the end of the run
                   or FakeMerchant                      // a shop: it has no options to undo
                   or BattlewornDummy                   // every choice is a fight
                   or CrystalSphere                     // a minigame that only its own player's machine runs
                   or WarHistorianRepy);                // hands out its second reward after it has ended

    // ------------------------------------------------------------------ 1. remember

    [HarmonyPatch(typeof(EventModel), nameof(EventModel.BeginEvent))]
    [HarmonyPrefix]
    private static void RememberSetup(EventModel __instance, Player player)
    {
        try
        {
            if (Rules.Current.UndoEvents && Supports(__instance))
                _visits.AddOrUpdate(__instance, new Visit { Setup = PickSnapshot.SetupState.Take(player) });
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this event: {ex}"); }
    }

    /// <summary>Called by <see cref="UndoPatches.BeforeChoice"/>.</summary>
    internal static void SnapshotBeforeFirstChoice(EventSynchronizer synchronizer, Player player)
    {
        try
        {
            var ev = synchronizer.GetEventForPlayer(player);
            if (ev.IsFinished || !_visits.TryGetValue(ev, out var visit)) return;
            visit.Pick ??= PickSnapshot.Take(player, visit.Setup);
        }
        catch (Exception ex) { Main.Logger.Error($"No Undo for this event: {ex}"); }
    }

    /// <summary>A fight can't be taken back with a snapshot of the player. The host's Restart can.</summary>
    [HarmonyPatch(typeof(EventModel), "EnterCombatWithoutExitingEvent",
        typeof(EncounterModel), typeof(IReadOnlyList<MegaCrit.Sts2.Core.Rewards.Reward>), typeof(bool))]
    [HarmonyPrefix]
    private static void ForgetOnFight(EventModel __instance) => _visits.Remove(__instance);

    // ------------------------------------------------------------------ 2. the last page

    [HarmonyPatch(typeof(EventModel), "SetEventFinished")]
    [HarmonyPrefix]
    private static bool OfferUndo(EventModel __instance, LocString description)
    {
        if (_finishingForReal) return true;
        try
        {
            if (!_visits.TryGetValue(__instance, out var visit) || visit.Pick is not { } pick) return true;
            if (pick.Player.Creature.IsDead || !Rules.UndoLeft(pick.Player)) return true;
            if (pick.WhyNotUndoable() is { } why)
            {
                Main.Logger.Info($"Undo not offered for {__instance.Id.Entry}: {why}.");
                return true;
            }

            var title = Text.Get(Text.UndoTitle);
            var text = Text.Get(Text.EventUndoDescription);
            if (title is null || text is null) return true;

            var options = new[]
            {
                ProceedOption(__instance, description),
                new EventOption(__instance, () => Undo(__instance, visit, description), title, text, UndoKey, Array.Empty<IHoverTip>())
                    .ThatWontSaveToChoiceHistory(),
            };
            pick.MarkPickFinished();
            _setEventState!.Invoke(__instance, new object[] { description, options });
            return false;
        }
        catch (Exception ex)
        {
            Main.Logger.Error($"Undo page failed, finishing {__instance.Id.Entry} normally: {ex}");
            return true;
        }
    }

    private static EventOption ProceedOption(EventModel ev, LocString description) =>
        new EventOption(ev, () => Proceed(ev, description), ProceedKey).ThatWontSaveToChoiceHistory();

    private static Task Proceed(EventModel ev, LocString description)
    {
        _visits.Remove(ev);
        _finishingForReal = true;
        try { _setEventFinished!.Invoke(ev, new object[] { description }); }
        finally { _finishingForReal = false; }

        // Go straight on, so Proceed is still one click. Deferred: the game sends our choice to the
        // other players after this returns, stamped with the room we're in.
        if (LocalContext.IsMe(ev.Owner) && NEventRoom.Instance is not null)
            Callable.From(() => { NEventRoom.Proceed(); }).CallDeferred();
        return Task.CompletedTask;
    }

    private static async Task Undo(EventModel ev, Visit visit, LocString description)
    {
        // An exception from here reaches the game's ChooseOrFinish, which ends the event safely.
        var pick = visit.Pick!;
        var player = pick.Player;
        if (!CanUndo(ev, visit))
        {
            Main.Logger.Info($"Undo: {ev.Id.Entry} left as it is for player {player.NetId}, there has been a trade since.");
            _setEventState!.Invoke(ev, new object[] { Text.Get(Text.UndoBlocked) ?? description, new[] { ProceedOption(ev, description) } });
            return;
        }
        Rules.UndoUsed(player);
        pick.Restore();
        ResetToNew(ev);
        await ev.BeginEvent(player, (EventCombatSynchronizer?)_combatSynchronizer!.GetValue(ev), false);
        if (LocalContext.IsMe(player)) ResetPicture(ev);
        Main.Logger.Info($"Undo: {ev.Id.Entry} started again for player {player.NetId}.");
    }

    /// <summary>
    /// In a group event everyone has to stay on the same page, so one player's trade stops Undo for all.
    /// The first copy to run the choice decides for every copy, since undoing one changes what the next would see.
    /// </summary>
    private static bool CanUndo(EventModel ev, Visit visit)
    {
        var pick = visit.Pick!;
        if (!ev.IsShared) return !pick.TradedSince;
        if (visit.GroupCanUndo is null)
        {
            var group = new List<Visit>();
            foreach (var player in pick.Player.RunState.Players)
                if (_visits.TryGetValue(RunManager.Instance.EventSynchronizer.GetEventForPlayer(player), out var other)) group.Add(other);
            bool can = group.All(v => v.Pick is not { TradedSince: true });
            foreach (var other in group) other.GroupCanUndo = can;
        }
        return visit.GroupCanUndo ?? !pick.TradedSince;
    }

    /// <summary>Put the event's own fields (counters, rolled cards and relics) back to a new copy's.</summary>
    private static void ResetToNew(EventModel ev)
    {
        var fresh = ev.CanonicalInstance.ToMutable();
        for (var type = ev.GetType(); type is not null && type != typeof(EventModel); type = type.BaseType)
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                // Punch Off's background animation is still running and needs its stop switch.
                if (field.FieldType != typeof(CancellationTokenSource))
                    field.SetValue(ev, field.GetValue(fresh));

        _dynamicVars!.SetValue(ev, ev.CanonicalInstance.DynamicVars.Clone(ev));
        _setOwner!.Invoke(ev, new object?[] { null });   // BeginEvent refuses an event that has one
    }

    /// <summary>Trial, Museum of Torture and the waterfall change their picture partway through.</summary>
    private static void ResetPicture(EventModel ev)
    {
        try
        {
            if (ev.LayoutType != EventLayoutType.Default || NEventRoom.Instance?.Layout is not { } layout) return;
            layout.RemoveNodesOnPortrait();
            _initializeVisuals?.Invoke(layout, null);
        }
        catch (Exception ex) { Main.Logger.Warn($"Could not reset the event's picture: {ex.Message}"); }
    }
}
