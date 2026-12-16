using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;

namespace Sts2AncientReroll;

/// <summary>
/// HP AT A REST SITE, worked out the same way on every machine.
///
/// Each player's choices reach the other machines in their own time, so "A rests" and "B mends A"
/// can run in either order. Heals that stop at max HP add up to the same either way. Taking one back
/// by "subtract what it gained" doesn't: what a heal gained depends on what came before it. So every
/// choice records the heals and max HP changes it asked for, per player, and Undo sets each player
/// it touched to their HP on arrival plus everything still standing, capped at max HP.
///
/// HP that changed some other way (a potion drunk here) is carried over as it is.
/// </summary>
[HarmonyPatch]
internal static class RestLedger
{
    internal sealed class Entry
    {
        /// <summary>Heal asked for and max HP change, per player.</summary>
        internal readonly Dictionary<Player, (int Heal, int Max)> Effects = new();
    }

    private static readonly ConditionalWeakTable<Player, StrongBox<(int Hp, int Max)>> _arrival = new();
    private static readonly List<Entry> _standing = new();
    private static readonly AsyncLocal<Entry?> _recording = new();

    internal static void Begin(IEnumerable<Player> players)
    {
        _standing.Clear();
        foreach (var p in players) _arrival.AddOrUpdate(p, new((p.Creature.CurrentHp, p.Creature.MaxHp)));
    }

    /// <summary>Call as a choice begins. Heals until it ends count towards it.</summary>
    internal static Entry Start()
    {
        var entry = new Entry();
        _standing.Add(entry);
        _recording.Value = entry;
        return entry;
    }

    internal static void StopRecordingHere() => _recording.Value = null;

    /// <summary>The choice didn't happen.</summary>
    internal static void Drop(Entry entry) => _standing.Remove(entry);

    /// <summary>What the player's HP adds up to from the choices still standing. Null if unknown.</summary>
    private static (int Hp, int Max)? Total(Player p)
    {
        if (!_arrival.TryGetValue(p, out var arrival)) return null;
        int heal = 0, max = 0;
        foreach (var entry in _standing)
            if (entry.Effects.TryGetValue(p, out var e)) (heal, max) = (heal + e.Heal, max + e.Max);
        int maxHp = Math.Max(1, arrival.Value.Max + max);
        return (Math.Clamp(arrival.Value.Hp + heal, 1, maxHp), maxHp);
    }

    /// <summary>Take a choice back: <paramref name="undoOwner"/> restores the chooser's belongings, then HP is set.</summary>
    internal static void Undo(Entry entry, Player owner, Action undoOwner)
    {
        var hit = entry.Effects.Keys.ToList();
        var before = hit.Append(owner).Distinct().ToDictionary(p => p, p => (p.Creature.CurrentHp, p.Creature.MaxHp, Total(p), Row(p)?.HpHealed ?? 0));
        _standing.Remove(entry);
        undoOwner();

        foreach (var p in hit)
        {
            var (hp, maxHp, total, _) = before[p];
            var e = entry.Effects[p];
            int newMax = Math.Max(1, maxHp - e.Max);
            // Whatever the record doesn't explain (a potion drunk here) stays as it is.
            int newHp = Total(p) is { } now && total is { } then ? now.Hp + (hp - then.Hp) : hp - e.Heal;
            UndoStep.AdjustHp(p, newHp, newMax);
        }

        // Run history: "HP healed here" loses exactly what this Undo took off, which works out the same in
        // any order. Undo resets the chooser's whole row, which would also drop a partner's Mend, so theirs too.
        foreach (var (p, (hp, _, _, healed)) in before)
            if (Row(p) is { } row) row.HpHealed = Math.Max(0, healed - (hp - p.Creature.CurrentHp));
    }

    private static MegaCrit.Sts2.Core.Runs.PlayerMapPointHistoryEntry? Row(Player p)
    {
        try { return p.RunState.CurrentMapPointHistoryEntry?.GetEntry(p.NetId); }
        catch { return null; }   // no row for this player: history is cosmetic
    }

    // ------------------------------------------------------------------ recording

    private static bool Recording(Creature creature, out Entry entry, out Player player)
    {
        entry = _recording.Value!;
        player = creature.Player!;
        return entry is not null && player is not null && player.Creature == creature;   // not pets
    }

    [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Heal))]
    [HarmonyPrefix]
    private static void Healing(Creature creature, decimal amount)
    {
        if (amount <= 0 || !Recording(creature, out var entry, out var p)) return;
        var e = entry.Effects.GetValueOrDefault(p);
        entry.Effects[p] = (e.Heal + (int)Math.Floor(amount), e.Max);   // the game adds the whole part
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.SetMaxHpInternal))]
    [HarmonyPrefix]
    private static void MaxHpChanging(Creature __instance, decimal amount)
    {
        if (amount < 0 || !Recording(__instance, out var entry, out var p)) return;
        var e = entry.Effects.GetValueOrDefault(p);
        entry.Effects[p] = (e.Heal, e.Max + Math.Min((int)amount, 999999999) - __instance.MaxHp);
    }
}
