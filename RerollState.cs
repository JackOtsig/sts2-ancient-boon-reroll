using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace Sts2AncientReroll;

/// <summary>
/// Tracks how many times each player has rerolled each Ancient, and enforces the cap.
///
/// Scope is per (player NetId, Ancient model id) rather than per act, because a run can meet
/// the same Ancient in different acts (DARV can appear in Act 2 or 3) and because Ancients are
/// per-player -- in co-op every player gets a different offer at the same Ancient and rerolls
/// their own independently.
///
/// v0.1 LIMITATION: in-memory only. Counts reset when the run is reloaded, so a save/reload at
/// an Ancient screen restores the original offer and refunds the rerolls. That is a known gap,
/// not a design choice -- the event's Rng is re-derived from scratch in EventModel.BeginEvent,
/// so restoring a rerolled offer after load requires persisting the count and re-applying it.
/// v0.2 will persist via BaseLib SavedSpireField&lt;Player, int[]&gt;.
/// </summary>
internal static class RerollState
{
    /// <summary>0 or less means unlimited.</summary>
    internal static int MaxRerollsPerAncient { get; set; } = 0;

    private static readonly Dictionary<(ulong netId, ModelId ancient), int> _used = new();

    internal static int UsedBy(Player player, AncientEventModel ancient) =>
        _used.TryGetValue((player.NetId, ancient.Id), out int n) ? n : 0;

    internal static bool CanReroll(Player player, AncientEventModel ancient) =>
        MaxRerollsPerAncient <= 0 || UsedBy(player, ancient) < MaxRerollsPerAncient;

    /// <summary>Remaining rerolls, or null when unlimited.</summary>
    internal static int? Remaining(Player player, AncientEventModel ancient) =>
        MaxRerollsPerAncient <= 0 ? null : Math.Max(0, MaxRerollsPerAncient - UsedBy(player, ancient));

    internal static void RecordReroll(Player player, AncientEventModel ancient)
    {
        var key = (player.NetId, ancient.Id);
        _used[key] = (_used.TryGetValue(key, out int n) ? n : 0) + 1;
    }

    /// <summary>Called when a run ends or is abandoned, so counts don't leak between runs.</summary>
    internal static void Clear() => _used.Clear();
}
