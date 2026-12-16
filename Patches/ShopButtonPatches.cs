using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using Sts2Loc;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// The Undo button on the shop's rug, under the card removal service. It names the last purchase and
/// is only there when there is one.
/// </summary>
[HarmonyPatch]
internal static class ShopButtonPatches
{
    private const string ButtonName = "Sts2TimeMachineUndo";

    [HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
    [HarmonyPostfix]
    private static void AddButton(NMerchantInventory __instance)
    {
        try
        {
            var button = PreloadManager.Cache.GetScene("res://scenes/pause_menu/pause_menu_button.tscn")
                .Instantiate<NPauseMenuButton>();
            button.Name = ButtonName;
            // Free space on both the merchant's and the fake merchant's rug, wide enough for long names.
            button.Position = new Vector2(1050, 828);
            button.CustomMinimumSize = button.Size = new Vector2(560, 80);
            button.GetNode<Control>("ButtonImage").PivotOffset = button.Size / 2;
            button.Visible = false;
            __instance.GetNode("%SlotsContainer").AddChild(button);

            button.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Pressed(__instance)));
            // Drinking or selling something can make Undo unavailable. Looking again on hover is enough.
            button.Connect(NClickableControl.SignalName.Focused, Callable.From<NButton>(_ => Refresh(__instance)));

            Action refresh = () => { ShowStock(__instance); Refresh(__instance); };
            Shop.Changed += refresh;
            button.TreeExiting += () => Shop.Changed -= refresh;
        }
        catch (Exception ex) { Main.Logger.Error($"Could not add Undo to the shop: {ex}"); }
    }

    private static void Pressed(NMerchantInventory screen)
    {
        if (screen.Inventory is not { } shop) return;
        Shop.UndoLast(shop.Player);
        Refresh(screen);
    }

    private static void Refresh(NMerchantInventory screen)
    {
        if (!GodotObject.IsInstanceValid(screen) || screen.Inventory is not { } shop) return;
        if (screen.GetNodeOrNull<NPauseMenuButton>($"%SlotsContainer/{ButtonName}") is not { } button) return;

        var last = Shop.Last(shop.Player);
        button.Visible = last is not null && Rules.UndoLeft(shop.Player);
        if (last is null || !button.Visible) return;
        bool can = last.Step.CanUndo;
        button.GetNode<MegaLabel>("Label").SetTextAutoSize(can
            ? L.F(last.IsSale ? "Undo sale: {0} ({1} gold)" : "Undo: {0} ({1} gold)", last.Name, last.Cost)
            : L.F("Can't undo: {0}", last.Name));
        if (can != button.IsEnabled) { if (can) button.Enable(); else button.Disable(); }
    }

    /// <summary>
    /// Sold slots hide themselves and never expect to be filled again, except by The Courier, which
    /// refills them before they hide. Bring back the ones that Undo has refilled.
    /// </summary>
    private static void ShowStock(NMerchantInventory screen)
    {
        if (!GodotObject.IsInstanceValid(screen)) return;
        foreach (var slot in screen.GetAllSlots())
        {
            if (slot.Entry is not { IsStocked: true }) continue;
            switch (slot)
            {
                case NMerchantCardRemoval removal when _removalUsed!(removal):
                    _removalUsed(removal) = false;
                    _animator!(removal).Play("Available");
                    removal.Hitbox.MouseFilter = Control.MouseFilterEnum.Stop;
                    break;
                // What flies to the top bar when it's bought.
                case NMerchantRelic relic: _relic!(relic) = ((MerchantRelicEntry)slot.Entry).Model; break;
                case NMerchantPotion potion: _potion!(potion) = ((MerchantPotionEntry)slot.Entry).Model; break;
            }
            if (!slot.Visible)
            {
                slot.Visible = true;
                slot.MouseFilter = Control.MouseFilterEnum.Ignore;   // as in the scene: the hitbox takes the mouse
            }
            _updateVisual!.Invoke(slot, null);
        }
        _updateNavigation!.Invoke(screen, null);
    }

    /// <summary>Controller: the slots with nothing below them lead down to the button.</summary>
    [HarmonyPatch(typeof(NMerchantInventory), "UpdateNavigation")]
    [HarmonyPostfix]
    private static void LinkButton(NMerchantInventory __instance)
    {
        if (__instance.GetNodeOrNull<NPauseMenuButton>($"%SlotsContainer/{ButtonName}") is not { } button) return;
        NMerchantSlot? above = null;
        foreach (var slot in __instance.GetAllSlots().Where(s => s.Visible))
            if (slot.FocusNeighborBottom.IsEmpty || slot.GetNodeOrNull(slot.FocusNeighborBottom) == slot)
            {
                slot.FocusNeighborBottom = button.GetPath();
                above = slot;
            }
        button.FocusNeighborLeft = button.FocusNeighborRight = button.FocusNeighborBottom = button.GetPath();
        if (above is not null) button.FocusNeighborTop = above.GetPath();
    }

    private static MethodInfo? _updateVisual, _updateNavigation;
    private static AccessTools.FieldRef<NMerchantCardRemoval, bool>? _removalUsed;
    private static AccessTools.FieldRef<NMerchantCardRemoval, AnimationPlayer>? _animator;
    private static AccessTools.FieldRef<NMerchantRelic, MegaCrit.Sts2.Core.Models.RelicModel?>? _relic;
    private static AccessTools.FieldRef<NMerchantPotion, MegaCrit.Sts2.Core.Models.PotionModel?>? _potion;

    internal static bool Resolve(out string? error)
    {
        try
        {
            _updateVisual = AccessTools.Method(typeof(NMerchantSlot), "UpdateVisual");
            _updateNavigation = AccessTools.Method(typeof(NMerchantInventory), "UpdateNavigation");
            _removalUsed = AccessTools.FieldRefAccess<NMerchantCardRemoval, bool>("_isUnavailable");
            _animator = AccessTools.FieldRefAccess<NMerchantCardRemoval, AnimationPlayer>("_animator");
            _relic = AccessTools.FieldRefAccess<NMerchantRelic, MegaCrit.Sts2.Core.Models.RelicModel?>("_relic");
            _potion = AccessTools.FieldRefAccess<NMerchantPotion, MegaCrit.Sts2.Core.Models.PotionModel?>("_potion");
            error = _updateVisual is null || _updateNavigation is null ? "the shop screen's update methods were not found" : null;
        }
        catch (Exception ex) { error = ex.Message; }
        return error is null;
    }
}
