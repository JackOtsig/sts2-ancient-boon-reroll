using MegaCrit.Sts2.Core.Localization;
using Sts2Loc;

namespace Sts2AncientReroll;

/// <summary>
/// The mod's own button text, injected into the game's "ancients" loc table at runtime.
///
/// LocTable.MergeWith is public, and LocManager.GetTable hands back the live table, so we can add
/// keys without shipping a .pck or a localization_override file. Language switches rebuild the
/// tables from disk and drop our keys, so <see cref="Get"/> re-merges whenever a key has gone
/// missing -- cheap, and it means no locale-change subscription to keep alive.
///
/// HARD RULE (see AncientRerollPatch.RerollLabel): never hand the game a LocString for a key
/// that does not exist; resolution throws during rendering, outside any try/catch. So Get
/// returns null if the merge could not be verified, and callers must not add a button then.
///
/// The values go through L.T, so they are merged in the player's language (Strings.zhs.cs has the
/// Chinese; other languages show the English, which beats a crash). Since a language switch drops
/// our keys, the re-merge picks up the new language too.
/// { and } in values are SmartFormat variables (UndoCard uses {Card}, RerollsLeft {Left}); avoid them otherwise.
/// </summary>
internal static class Text
{
    internal const string Table = "ancients";
    private const string Prefix = "STS2ANCIENTREROLL_";

    internal const string RerollTitle = Prefix + "REROLL.title";
    internal const string RerollDescription = Prefix + "REROLL.description";
    internal const string RerollsLeftDescription = Prefix + "REROLLSLEFT.description";
    internal const string KeepTitle = Prefix + "KEEP.title";
    internal const string KeepDescription = Prefix + "KEEP.description";
    internal const string UndoTitle = Prefix + "UNDO.title";
    internal const string UndoDescription = Prefix + "UNDO.description";
    internal const string ConfirmPage = Prefix + "CONFIRM.description";
    internal const string NoUndoPage = Prefix + "NOUNDO.description";
    internal const string EventUndoDescription = Prefix + "EVENTUNDO.description";
    internal const string UndoBlocked = Prefix + "UNDOBLOCKED.description";
    internal const string UndoCard = Prefix + "UNDOCARD";

    /// <summary>Built per merge so the text matches the game's language at that moment.</summary>
    private static Dictionary<string, string> Values() => new()
    {
        [RerollTitle] = L.T("Reroll"),
        [RerollDescription] = L.T("Deal a fresh set of boons."),
        [RerollsLeftDescription] = L.T("Deal a fresh set of boons. Rerolls left: {Left}"),
        [KeepTitle] = L.T("Keep"),
        [KeepDescription] = L.T("Keep this boon and move on."),
        [UndoTitle] = L.T("Undo"),
        [UndoDescription] = L.T("Take it back and choose again. The same boon always gives the same result."),
        [ConfirmPage] = L.T("Keep this boon, or take it back and choose again?"),
        [NoUndoPage] = L.T("This boon changes the map, so it can't be undone."),
        [EventUndoDescription] = L.T("Go back to the start of this event and choose again."),
        [UndoBlocked] = L.T("Something else has changed since, so this can't be undone."),
        [UndoCard] = L.T("Undo") + ": {Card}",
    };

    /// <summary>A LocString for one of our keys, or null if it could not be made safe.</summary>
    internal static LocString? Get(string key)
    {
        try
        {
            var table = LocManager.Instance?.GetTable(Table);
            if (table is null) return null;

            if (!table.HasEntry(key))
                table.MergeWith(Values());

            return table.HasEntry(key) ? new LocString(Table, key) : null;
        }
        catch (Exception ex)
        {
            Main.Logger.Error($"Could not register text '{key}': {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ rest sites

    // A rest site option builds its name from its id, always in this table, so the text has to go there.
    internal const string RestSiteTable = "rest_site_ui";
    internal const string RestSiteUndoId = "STS2TIMEMACHINE_UNDO";
    internal const string RestSiteUndoDescription = "OPTION_" + RestSiteUndoId + ".description";
    internal const string RestSiteUndoBlocked = "OPTION_" + RestSiteUndoId + ".descriptionDisabled";
    internal const string RestSiteUndoUsedUp = "OPTION_" + RestSiteUndoId + ".usedUp";
    private const string RestSiteUndoName = "OPTION_" + RestSiteUndoId + ".name";

    /// <summary>False if the text couldn't be added, in which case the option must not be shown.</summary>
    internal static bool AddRestSiteText()
    {
        var table = LocManager.Instance?.GetTable(RestSiteTable);
        if (table is null) return false;
        if (!table.HasEntry(RestSiteUndoName))
            table.MergeWith(new Dictionary<string, string>
            {
                [RestSiteUndoName] = L.T("Undo"),
                [RestSiteUndoDescription] = L.T("Take back {Option} and choose again."),
                [RestSiteUndoBlocked] = L.T("Something else has changed since, so this can't be undone."),
                [RestSiteUndoUsedUp] = L.T("You have no undos left in this room."),
            });
        return table.HasEntry(RestSiteUndoName);
    }
}
