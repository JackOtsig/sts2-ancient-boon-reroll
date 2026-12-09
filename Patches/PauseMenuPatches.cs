using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Runs;
using Sts2Loc;

namespace Sts2AncientReroll.Patches;

/// <summary>
/// The Restart button in the pause menu, under Resume. Only the host (or a solo player) has it, the
/// same as the game's own Save and Quit. It asks once more before doing anything.
/// </summary>
[HarmonyPatch]
internal static class PauseMenuPatches
{
    private const string ButtonName = "Sts2TimeMachineRestart";

    [HarmonyPatch(typeof(NPauseMenu), nameof(NPauseMenu._Ready))]
    [HarmonyPostfix]
    private static void AddButton(NPauseMenu __instance)
    {
        try
        {
            if (RunManager.Instance.NetService.Type == NetGameType.Client) return;
            var container = __instance.GetNode<Control>("%ButtonContainer");
            var button = (NPauseMenuButton)container.GetNode("Settings").Duplicate();
            button.Name = ButtonName;
            // Hovering changes the picture's material, so it can't be shared with Settings.
            if (button.GetNodeOrNull<TextureRect>("ButtonImage") is { Material: { } material } image)
                image.Material = (Material)material.Duplicate();
            container.AddChild(button);
            container.MoveChild(button, container.GetNode("Resume").GetIndex() + 1);
            button.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Pressed(button)));
            Refresh(__instance);
        }
        catch (Exception ex) { Main.Logger.Error($"Could not add Restart to the pause menu: {ex}"); }
    }

    [HarmonyPatch(typeof(NPauseMenu), nameof(NPauseMenu.OnSubmenuOpened))]
    [HarmonyPostfix]
    private static void Refresh(NPauseMenu __instance)
    {
        try
        {
            var container = __instance.GetNode<Control>("%ButtonContainer");
            if (container.GetNodeOrNull<NPauseMenuButton>(ButtonName) is not { } button) return;

            var target = RoomRestart.Available();
            button.Visible = ModMenuPage.ShowRestart && target != RoomRestart.Target.None;
            button.SetMeta("asked", false);
            button.Enable();
            string label = target == RoomRestart.Target.Event ? L.T("Restart Event") : L.T("Restart Fight");
            SetLabel(button, RoomRestart.RestartsLeft() is { } left ? $"{label} ({left})" : label);

            // Controller up/down, as NPauseMenu._Ready sets it, with our button included.
            var buttons = container.GetChildren().OfType<NPauseMenuButton>().Where(b => b.Visible).ToList();
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].FocusNeighborLeft = buttons[i].FocusNeighborRight = buttons[i].GetPath();
                buttons[i].FocusNeighborTop = buttons[(i + buttons.Count - 1) % buttons.Count].GetPath();
                buttons[i].FocusNeighborBottom = buttons[(i + 1) % buttons.Count].GetPath();
            }
        }
        catch (Exception ex) { Main.Logger.Error($"Could not update Restart in the pause menu: {ex}"); }
    }

    private static void Pressed(NPauseMenuButton button)
    {
        if (ModMenuPage.AskBeforeRestart && !button.GetMeta("asked", false).AsBool())
        {
            button.SetMeta("asked", true);
            SetLabel(button, L.T("Are you sure?"));
            return;
        }
        button.Disable();
        // Close the menu the way Resume does, so it lets go of the keyboard and the fight isn't left paused.
        NCapstoneContainer.Instance?.Close();
        NRun.Instance?.GlobalUi.TopBar.Pause.ToggleAnimState();
        RoomRestart.Begin();
    }

    private static void SetLabel(Node button, string text) => button.GetNode<MegaLabel>("Label").SetTextAutoSize(text);
}
