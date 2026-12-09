using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ModMenu;
using Sts2Loc;

namespace Sts2AncientReroll;

/// <summary>
/// Time Machine in SSMM. Restart belongs to whoever has the button, the host or a solo player, so those
/// settings are read from here. Everything else has to be the same for every player, so the rest of the
/// mod reads it from <see cref="Rules"/> and never from here.
/// SSMM (Slay the Spire Mod Menu) finds this class by its name, so nothing here needs it: public
/// properties are settings, and methods with a DisplayName are buttons in its Control Panel.
/// Without SSMM, the settings keep the values below.
/// </summary>
internal static class ModMenuPage
{
    [Category("Ancients")]
    [DisplayName("Reroll boons")]
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool RerollBoons { get; set; } = true;

    [Category("Ancients")]
    [DisplayName("Rerolls at each Ancient")]
    [Description("For each player. 0 means no limit.")]
    [Range(0, 10), Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static int RerollLimit { get; set; } = 0;

    [Category("Ancients")]
    [DisplayName("Undo boons")]
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool UndoBoons { get; set; } = true;

    [Category("Undo")]
    [DisplayName("Question mark rooms")]
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool UndoEvents { get; set; } = true;

    [Category("Undo")]
    [DisplayName("Card rewards")]
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool UndoCardRewards { get; set; } = true;

    [Category("Undo")]
    [DisplayName("Shop purchases")]
    [JsonPropertyName("ShowShopUndo")]   // its name up to 0.5.0
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool UndoPurchases { get; set; } = true;

    [Category("Undo")]
    [DisplayName("Rest sites")]
    [Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static bool UndoRestSites { get; set; } = true;

    [Category("Undo")]
    [DisplayName("Undos in each room")]
    [Description("For each player, boons included. 0 means no limit.")]
    [Range(0, 10), Setting(HostDecides = true, Applies = Applies.NextRun)]
    public static int UndoLimit { get; set; } = 0;

    [Category("Restart")]
    [DisplayName("Show Restart in the pause menu")]
    [Description("Only the host and solo players have this button.")]
    public static bool ShowRestart { get; set; } = true;

    [Category("Restart")]
    [DisplayName("Restarts in each room")]
    [Description("0 means no limit.")]
    [Range(0, 10)]
    public static int RestartLimit { get; set; } = 0;

    [Category("Restart")]
    [DisplayName("Ask before restarting")]
    public static bool AskBeforeRestart { get; set; } = true;

    internal static string Translate(string english) => L.T(english);
}
