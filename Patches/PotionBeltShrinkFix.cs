using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Potions;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// Removes potion slots from the belt display when the slot count goes DOWN (0.2.1).
///
/// THE BUG: after an Undo the belt could show more potion slots than you have. Undo puts the slot count back with Player.SetMaxPotionCountInternal (PickSnapshot
/// .RestorePotions), which is correct, and which raises Player.MaxPotionCountChanged. But the
/// potion belt's only handler for that event is NPotionContainer.GrowPotionHolders, which ADDS
/// holders up to the new count and never removes any. In a normal run the belt never shrinks, so
/// the game never needed it. Undo after a boon that adds slots (Potion Belt, for example) is the
/// one case that shrinks it, and the belt kept showing the extra empty slots until a reload
/// rebuilt the screen. The player's real slot count was right all along.
///
/// THE FIX: after GrowPotionHolders runs, drop any trailing holders beyond the new count and
/// refresh the belt's controller navigation. Only empty holders are removed: RestorePotions
/// empties every slot that's about to disappear before it shrinks the count.
/// </summary>
[HarmonyPatch(typeof(NPotionContainer), "GrowPotionHolders")]
internal static class PotionBeltShrinkFix
{
    private static AccessTools.FieldRef<NPotionContainer, List<NPotionHolder>>? _holders;
    private static MethodInfo? _updateNavigation;

    internal static bool Resolve(out string? error)
    {
        try { _holders = AccessTools.FieldRefAccess<NPotionContainer, List<NPotionHolder>>("_holders"); }
        catch (Exception ex) { error = $"NPotionContainer._holders not found ({ex.Message})"; return false; }
        if (AccessTools.Method(typeof(NPotionContainer), "GrowPotionHolders") is null)
        {
            error = "NPotionContainer.GrowPotionHolders not found";
            return false;
        }
        _updateNavigation = AccessTools.Method(typeof(NPotionContainer), "UpdateNavigation");
        error = null;
        return true;
    }

    // Positional (__0) so a renamed parameter can't break the patch.
    [HarmonyPostfix]
    private static void Postfix(NPotionContainer __instance, int __0)
    {
        try
        {
            var holders = _holders!(__instance);
            if (holders.Count <= __0) return;

            int removed = 0;
            for (int i = holders.Count - 1; i >= __0; i--)
            {
                var holder = holders[i];
                if (holder.HasPotion) break;          // never drop a slot that still shows a potion
                holders.RemoveAt(i);
                holder.GetParent()?.RemoveChild(holder);
                holder.QueueFree();
                removed++;
            }

            if (removed > 0)
            {
                _updateNavigation?.Invoke(__instance, null);
                Main.Logger.Info($"Potion belt now shows {holders.Count} slot(s) (removed {removed} extra).");
            }
        }
        catch (Exception ex)
        {
            Main.Logger.Warn($"Could not shrink the potion belt display: {ex.Message}");
        }
    }
}
