using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2AncientReroll;

/// <summary>
/// The two pieces of SHARED run state a pick can touch: the run-level RNG streams and the shared
/// relic grab bag (RelicCmd.Obtain removes the relic from it; reward relics are drawn from it).
///
/// Shared means another player can change them too, between our pick and our Undo, and putting
/// "before" back wholesale would also roll back THEIR pick.
///   * RNG: restored only if nothing has moved since our pick finished.
///   * Relic bag: we put back only the relics this player took out, so the result doesn't depend on
///     the order the players acted in, which can differ between their machines.
/// The host re-broadcasts both on the next map node (CombatStateSynchronizer) in any case.
/// </summary>
internal sealed class RunLevelSnapshot
{
    private readonly IRunState? _run;
    private readonly string _rngBefore = "";
    private readonly SerializableRunRngSet? _rng;
    private readonly SerializableRelicGrabBag? _bag;
    private string? _rngAfter;

    private RunLevelSnapshot(IRunState? run, SerializableRelicGrabBag? bag)
    {
        _run = run;
        if (run is null) return;
        _rng = run.Rng.ToSerializable();
        _bag = bag ?? run.SharedRelicGrabBag.ToSerializable();
        _rngBefore = Fingerprint(_rng);
    }

    internal static RunLevelSnapshot Take(Player player, SerializableRelicGrabBag? bag) => new(player.RunState, bag);

    /// <summary>Called when the pick has finished (the Keep/Undo page is about to show).</summary>
    internal void MarkPickFinished()
    {
        if (_run is null) return;
        _rngAfter = Fingerprint(_run.Rng.ToSerializable());
    }

    /// <param name="player">Whose pick is being undone. Their own relic bag must not be restored yet.</param>
    /// <param name="ownBagBefore">That player's relic bag from before the pick.</param>
    /// <param name="gained">
    /// Relics the pick gave them. Event and Ancient relics are in the shared bag but never in a
    /// player's own, so comparing the player's bag doesn't show those.
    /// </param>
    internal void Restore(Player player, SerializableRelicGrabBag ownBagBefore, IEnumerable<ModelId> gained)
    {
        if (_run is null || _rng is null || _bag is null) return;

        string rngNow = Fingerprint(_run.Rng.ToSerializable());
        if (rngNow == _rngBefore) { /* untouched */ }
        else if (_rngAfter is null || rngNow == _rngAfter) _run.Rng.LoadFromSerializable(_rng);
        else Main.Logger.Info("Undo: run RNG moved since the pick (another player?), leaving it.");

        var ownNow = player.RelicGrabBag.ToSerializable().RelicIdLists.Values.SelectMany(l => l).ToHashSet();
        var taken = ownBagBefore.RelicIdLists.Values.SelectMany(l => l).Where(id => !ownNow.Contains(id)).ToHashSet();
        taken.UnionWith(gained);
        taken.ExceptWith(_run.Players.Where(p => p != player).SelectMany(p => p.Relics).Select(r => r.Id));

        var now = _run.SharedRelicGrabBag.ToSerializable();
        var merged = new SerializableRelicGrabBag();
        foreach (var (rarity, before) in _bag.RelicIdLists)
            merged.RelicIdLists[rarity] = PutBack(before, now.RelicIdLists.GetValueOrDefault(rarity) ?? new(), taken);
        _run.SharedRelicGrabBag.LoadFromSerializable(merged);
    }

    /// <summary>The list as it is now, plus the taken entries back in their old places.</summary>
    internal static List<T> PutBack<T>(List<T> before, List<T> now, HashSet<T> taken)
    {
        var result = before.Where(x => now.Contains(x) || taken.Contains(x)).ToList();
        result.AddRange(now.Where(x => !before.Contains(x)));
        return result;
    }

    private static readonly JsonSerializerOptions _json = new() { IncludeFields = true };

    private static string Fingerprint(object value)
    {
        try { return JsonSerializer.Serialize(value, value.GetType(), _json); }
        catch { return Guid.NewGuid().ToString(); }   // unknowable -> never "equal" -> never blindly restore
    }
}
