namespace Sts2Loc;

/// <summary>Simplified Chinese (zhs) text for Sts2AncientReroll. Keys are the exact English passed to L.T / L.F.</summary>
/// <remarks>Values are merged into the game's "ancients" loc table and go through SmartFormat: no { or } except the named ones.</remarks>
internal static partial class L
{
    private static readonly Dictionary<string, string> Zhs = new()
    {
        // Reroll option on an Ancient's offer ("Reroll" matches the game's own card-reward 重掷)
        ["Reroll"] = "重掷",
        ["Deal a fresh set of boons."] = "重新给出一组赐福。",

        // Keep / Undo page after a boon resolves
        ["Keep"] = "保留",
        ["Keep this boon and move on."] = "保留这份赐福并继续。",
        ["Undo"] = "撤销",
        ["Take it back and choose again. The same boon always gives the same result."] =
            "撤回这次选择并重新挑选。同一份赐福的结果总是相同的。",
        ["Keep this boon, or take it back and choose again?"] = "保留这份赐福，还是撤回并重新选择？",
        ["This boon changes the map, so it can't be undone."] = "这份赐福会改变地图，因此无法撤销。",

        // Undo at the end of a ? room
        ["Go back to the start of this event and choose again."] = "回到此事件的开头，重新选择。",

        // Undo in a shop: item name, then price
        ["Undo: {0} ({1} gold)"] = "撤销：{0}（{1}金币）",
        ["Can't undo: {0}"] = "无法撤销：{0}",

        // Undo at a rest site ({Option} is the game's name for what was chosen)
        ["Take back {Option} and choose again."] = "撤回{Option}，重新选择。",
        ["Something else has changed since, so this can't be undone."] = "之后又发生了其他变化，因此无法撤销。",

        // Host's button in the pause menu
        ["Restart Fight"] = "重新开始战斗",
        ["Restart Event"] = "重新开始事件",
        ["Are you sure?"] = "确定吗？",
        ["Time rewound"] = "时光已倒流",

        // SSMM: settings and Control Panel
        ["Show Restart in the pause menu"] =
            "在暂停菜单中显示重新开始按钮",
        ["Only the host and solo players have this button."] =
            "只有房主和单人玩家有这个按钮。",
        ["Show Undo in shops"] =
            "在商店中显示撤销按钮",
    };
}
