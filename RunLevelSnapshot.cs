using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2AncientReroll;

/// <summary>
/// The two pieces of SHARED run state a boon can touch: the run-level RNG streams and the shared
/// relic grab bag (RelicCmd.Obtain removes the relic from it; reward relics are drawn from it).
///
/// Shared means another player can change them too. In co-op the partner may pick their own boon
/// between our pick and our Undo, and blindly restoring "before" would also roll back THEIR draw.
/// So we record the state at both ends of our pick and only restore if nothing has moved since:
///   before  -- just before the pick
///   after   -- when the pick finished and the Keep/Undo page appeared
///   now     -- when Undo is clicked; restore only if now == after.
/// If it has moved we leave it: the cost is at most one relic missing from the pool, and the host
/// re-broadcasts both on the next map node (CombatStateSynchronizer), so peers re-converge anyway.
/// </summary>
internal sealed class RunLevelSnapshot
{
    private readonly IRunState? _run;
    private readonly string _rngBefore = "", _bagBefore = "";
    private readonly MegaCrit.Sts2.Core.Saves.Runs.SerializableRunRngSet? _rng;
    private readonly MegaCrit.Sts2.Core.Saves.Runs.SerializableRelicGrabBag? _bag;
    private string? _rngAfter, _bagAfter;

    private RunLevelSnapshot(IRunState? run)
    {
        _run = run;
        if (run is null) return;
        _rng = run.Rng.ToSerializable();
        _bag = run.SharedRelicGrabBag.ToSerializable();
        _rngBefore = Fingerprint(_rng);
        _bagBefore = Fingerprint(_bag);
    }

    internal static RunLevelSnapshot Take(Player player) => new(player.RunState);

    /// <summary>Called when the pick has finished (the Keep/Undo page is about to show).</summary>
    internal void MarkPickFinished()
    {
        if (_run is null) return;
        _rngAfter = Fingerprint(_run.Rng.ToSerializable());
        _bagAfter = Fingerprint(_run.SharedRelicGrabBag.ToSerializable());
    }

    internal void Restore()
    {
        if (_run is null || _rng is null || _bag is null) return;

        string rngNow = Fingerprint(_run.Rng.ToSerializable());
        if (rngNow == _rngBefore) { /* untouched */ }
        else if (_rngAfter is null || rngNow == _rngAfter) _run.Rng.LoadFromSerializable(_rng);
        else Main.Logger.Info("Undo: run RNG moved since the pick (another player?), leaving it.");

        string bagNow = Fingerprint(_run.SharedRelicGrabBag.ToSerializable());
        if (bagNow == _bagBefore) { /* untouched */ }
        else if (_bagAfter is null || bagNow == _bagAfter) _run.SharedRelicGrabBag.LoadFromSerializable(_bag);
        else Main.Logger.Info("Undo: shared relic bag moved since the pick (another player?), leaving it.");
    }

    private static readonly JsonSerializerOptions _json = new() { IncludeFields = true };

    private static string Fingerprint(object value)
    {
        try { return JsonSerializer.Serialize(value, value.GetType(), _json); }
        catch { return Guid.NewGuid().ToString(); }   // unknowable -> never "equal" -> never blindly restore
    }
}
