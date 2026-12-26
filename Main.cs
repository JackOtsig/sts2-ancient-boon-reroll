using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Sts2AncientReroll;

/// <summary>
/// Entry point. The loader calls <see cref="Initialize"/> (must be static) after loading
/// Sts2AncientReroll.dll next to Sts2AncientReroll.json in &lt;game&gt;/mods/.
///
/// The features are patched independently, so a game update that breaks one leaves the others working:
///   * Reroll       (Patches/AncientRerollPatch) -- a Reroll option on every Ancient offer.
///   * Boon undo    (Patches/UndoPatches)        -- Keep / Undo after a boon resolves.
///   * Event undo   (Patches/EventUndoPatches)   -- Undo at the end of a ? room.
///   * Card undo    (Patches/CardRewardPatches)  -- Undo on the rewards list after taking a card.
///   * Room restart (RoomRestart)                -- the host's Restart in the pause menu.
///   * Shop undo    (Shop, Patches/ShopButtonPatches) -- take back purchases one at a time.
///   * Rest undo    (Patches/RestSitePatches)    -- Undo after a choice at a rest site.
/// The mod began as Ancient Boon Reroll. The id stays, so it is still the same mod and Workshop item.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class Main
{
    public const string ModId = "Sts2AncientReroll";
    public const string Version = "0.6.5";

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
            // First: without the host's rules, players with different settings would desync.
            Enable(harmony, "Rules", Rules.Resolve, typeof(Rules.SoloRun), typeof(Rules.CoOp));
            Enable(harmony, "Trade check", static (out string? error) => { error = null; return true; }, typeof(Trades));
            Enable(harmony, "Reroll", Patches.AncientRerollPatch.Resolve, typeof(Patches.AncientRerollPatch));
            Enable(harmony, "Boon undo", Patches.UndoPatches.Resolve, typeof(Patches.UndoPatches));
            Enable(harmony, "Choice snapshots", static (out string? error) => { error = null; return true; }, typeof(Patches.UndoPatches.BeforeChoice));
            Enable(harmony, "Event undo", Patches.EventUndoPatches.Resolve, typeof(Patches.EventUndoPatches));
            Enable(harmony, "Card reward undo", Patches.CardRewardPatches.Resolve, typeof(Patches.CardRewardPatches));
            Enable(harmony, "Shop undo", Shop.Resolve, typeof(Shop), typeof(Shop.Listener), typeof(Patches.ShopButtonPatches));
            Enable(harmony, "Rest site undo", Patches.RestSitePatches.Resolve, typeof(Patches.RestSitePatches), typeof(RestLedger));
            Enable(harmony, "Room restart", RoomRestart.Resolve, typeof(RoomRestart), typeof(Patches.PauseMenuPatches));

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

    private delegate bool Resolver(out string? error);

    private static void Enable(Harmony harmony, string feature, Resolver resolve, params Type[] patches)
    {
        try
        {
            if (!resolve(out string? error)) { Logger.Error($"{feature} disabled: {error}."); return; }
            foreach (var type in patches) harmony.CreateClassProcessor(type).Patch();
            Logger.Info($"{feature} enabled.");
        }
        catch (Exception ex) { Logger.Error($"{feature} disabled: {ex}"); }
    }
}
