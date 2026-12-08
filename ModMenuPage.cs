using System.ComponentModel;
using Sts2Loc;

namespace Sts2AncientReroll;

/// <summary>
/// Time Machine in SSMM. Only buttons on this player's screen: what an event offers has to be the same for everyone.
/// SSMM (Slay the Spire Mod Menu) finds this class by its name, so nothing here needs it: public
/// properties are settings, and methods with a DisplayName are buttons in its Control Panel.
/// Without SSMM, the settings keep the values below.
/// </summary>
internal static class ModMenuPage
{
    [DisplayName("Show Restart in the pause menu")]
    [Description("Only the host and solo players have this button.")]
    public static bool ShowRestart { get; set; } = true;

    [DisplayName("Show Undo in shops")]
    public static bool ShowShopUndo { get; set; } = true;

    internal static string Translate(string english) => L.T(english);
}
