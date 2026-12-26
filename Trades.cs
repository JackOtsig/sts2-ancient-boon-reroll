using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2AncientReroll;

/// <summary>
/// Trades made with Co-op Reward Trading (optional). Undo puts one player back as they were, so undoing
/// past a trade would destroy what they got and copy what they gave. This counts each player's trades,
/// and anything with a trade in it can't be undone.
///
/// A trade is a game action every machine runs, so every machine keeps the same count and nothing is
/// sent. Without the other mod none of this is hooked up.
/// </summary>
[HarmonyPatch]
internal static class Trades
{
    private static readonly ConditionalWeakTable<Player, StrongBox<int>> _swaps = new();
    private static bool _tried;

    internal static int Count(Player player) => _swaps.TryGetValue(player, out var swaps) ? swaps.Value : 0;

    /// <summary>When a run starts. The other mod may load after this one, so it isn't always there at startup.</summary>
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.Launch))]
    [HarmonyPostfix]
    private static void HookUp()
    {
        if (_tried) return;
        try
        {
            if (AccessTools.TypeByName("Sts2Trade.TradeItem") is not { } item) return;   // not installed
            _tried = true;
            var harmony = new Harmony(Main.ModId + ".Trade");
            // By name, one per kind of item. They run once the trade has been checked and is going ahead.
            foreach (var name in new[] { "SwapRelics", "SwapPotions", "SwapCards" })
                harmony.Patch(AccessTools.Method(item, name) ?? throw new MissingMethodException(item.Name, name),
                    prefix: new HarmonyMethod(typeof(Trades), nameof(CountSwap)),
                    postfix: new HarmonyMethod(typeof(Trades), nameof(AfterSwap)));
            Main.Logger.Info("Undo won't go past a trade.");
        }
        catch (Exception ex) { Main.Logger.Error($"This version of Co-op Reward Trading isn't recognised, so Undo can miss a trade made during an event: {ex}"); }
    }

    /// <summary>
    /// Counted again at the end. A relic one player gets can open a card choice, and the other player gets
    /// theirs only after that. Whatever they chose or bought in between has the trade in it too.
    /// </summary>
    private static void AfterSwap(Player a, Player b, ref Task __result)
    {
        __result = Finish(__result);

        async Task Finish(Task swapping)
        {
            try { await swapping; }
            finally { CountSwap(a, b); }
        }
    }

    private static void CountSwap(Player a, Player b)
    {
        _swaps.GetOrCreateValue(a).Value++;
        _swaps.GetOrCreateValue(b).Value++;
    }
}
