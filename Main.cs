using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Sts2AncientReroll;

/// <summary>
/// Entry point. The loader calls <see cref="Initialize"/> (must be static) after loading
/// Sts2AncientReroll.dll next to Sts2AncientReroll.json in &lt;game&gt;/mods/.
///
/// Two features, patched independently so a game update that breaks one leaves the other working:
///   * Reroll (Patches/AncientRerollPatch) -- a Reroll option on every Ancient offer.
///   * Undo   (Patches/UndoPatches)        -- Keep / Undo after a boon resolves.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class Main
{
    public const string ModId = "Sts2AncientReroll";
    public const string Version = "0.2.4";

    /// <summary>The game build this was verified against. Keep in step with the csproj + manifest.</summary>
    public const string VerifiedAgainstGameVersion = "0.111.1";

    public static Logger Logger { get; } = new(ModId, LogType.Generic);

    public static void Initialize()
    {
        try
        {
            var harmony = new Harmony(ModId);

            // Fail closed, per feature: if a game patch moved a private member, log it and skip
            // that feature's patches rather than binding something half-working.
            if (Patches.AncientRerollPatch.Resolve(out string? rerollError))
            {
                harmony.CreateClassProcessor(typeof(Patches.AncientRerollPatch)).Patch();
                Logger.Info("Reroll enabled.");
            }
            else
            {
                Logger.Error($"Reroll disabled: {rerollError}.");
            }

            if (Patches.UndoPatches.Resolve(out string? undoError))
            {
                harmony.CreateClassProcessor(typeof(Patches.UndoPatches)).Patch();
                Logger.Info("Undo enabled.");
            }
            else
            {
                Logger.Error($"Undo disabled: {undoError}.");
            }

            // 0.2.1: the potion belt display never shrinks on its own, so an Undo that takes potion
            // slots away left extra empty slots on screen. Display-only; skipped if it can't bind.
            if (Patches.PotionBeltShrinkFix.Resolve(out string? beltError))
                harmony.CreateClassProcessor(typeof(Patches.PotionBeltShrinkFix)).Patch();
            else
                Logger.Warn($"Potion belt display fix disabled: {beltError}.");

            Logger.Info($"{ModId} {Version} initialised (verified against game {VerifiedAgainstGameVersion}).");
        }
        catch (Exception ex)
        {
            // Never let an initializer throw into the loader: a hard failure here takes the
            // whole modded session with it.
            Logger.Error($"{ModId} failed to initialise: {ex}");
        }
    }
}
