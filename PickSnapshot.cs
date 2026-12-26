using System.Collections;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2AncientReroll;

/// <summary>
/// One player's state captured just before they pick an Ancient boon or their first option in a
/// ? room, and the code that puts it back when they choose Undo.
///
/// WHY NOT Player.SyncWithSerializedPlayer: it is the game's own full restore, but it is SILENT --
/// it rebuilds every relic, card and potion as a new object without firing RelicRemoved /
/// RelicObtained / PotionProcured / CardAdded. The game only ever calls it on OTHER players'
/// copies, whose inventory is not on screen. On the local player it would leave the top bar
/// pointing at dead objects. So this restores by DIFF, through the same internal add/remove
/// calls with silent:false, so the top bar, potion belt and the co-op partner panel
/// (NMultiplayerPlayerState) all update the normal way -- and only for what actually changed,
/// so untouched relics don't replay their obtain animation.
///
/// Every peer takes this snapshot of every player (EventSynchronizer runs every player's choice
/// on every machine), so Undo replays identically everywhere -- see UndoPatches.
/// </summary>
internal sealed class PickSnapshot
{
    private readonly Player _player;
    private readonly SerializablePlayer _save;

    // Object identity of what the player owned, so the restore can tell kept / added / lost apart.
    private readonly List<RelicModel> _relics;
    private readonly List<string> _relicState;
    private readonly List<CardModel> _deck;
    private readonly List<string> _deckState;
    private readonly List<PotionModel?> _potionSlots;

    private readonly HistorySnapshot? _history;
    private readonly RunLevelSnapshot _runLevel;
    private readonly object? _map;
    private readonly int _tradesBefore;

    private PickSnapshot(Player player, SetupState? setup)
    {
        _player = player;
        _tradesBefore = Trades.Count(player);
        _save = player.ToSerializable();
        if (setup is not null)
        {
            _save.Rng = setup.Rng;
            _save.Odds = setup.Odds;
            _save.RelicGrabBag = setup.RelicBag;
        }
        _relics = player.Relics.ToList();
        _relicState = _relics.Select(r => Fingerprint(r.ToSerializable())).ToList();
        _deck = player.Deck.Cards.ToList();
        _deckState = _deck.Select(c => Fingerprint(c.ToSerializable())).ToList();
        _potionSlots = player.PotionSlots.ToList();
        _history = HistorySnapshot.Take(player);
        _runLevel = RunLevelSnapshot.Take(player, setup?.SharedBag);
        _map = player.RunState?.Map;
    }

    /// <param name="setup">
    /// For ? rooms: the hidden state from before the event set itself up. Some events draw while
    /// setting up (Relic Trader pulls three relics, Welcome to Wongo's one). Undo runs that setup
    /// again, so those draws have to be rewound too or the event would offer different relics.
    /// </param>
    internal static PickSnapshot Take(Player player, SetupState? setup = null) => new(player, setup);

    /// <summary>The random streams and relic pools as they were before an event set itself up.</summary>
    internal sealed record SetupState(SerializablePlayerRngSet Rng, SerializablePlayerOddsSet Odds,
                                      SerializableRelicGrabBag RelicBag, SerializableRelicGrabBag SharedBag)
    {
        internal static SetupState Take(Player p) => new(p.PlayerRng.ToSerializable(), p.PlayerOdds.ToSerializable(),
            p.RelicGrabBag.ToSerializable(), p.RunState.SharedRelicGrabBag.ToSerializable());
    }

    internal Player Player => _player;

    /// <summary>
    /// The player has traded since this was taken, so <see cref="Restore"/> would destroy what they got and
    /// copy what they gave.
    /// </summary>
    internal bool TradedSince => _tradesBefore != Trades.Count(_player);

    /// <summary>The pick has resolved; remember what the shared state looks like now.</summary>
    internal void MarkPickFinished() => _runLevel.MarkPickFinished();

    /// <summary>
    /// Null if Undo can put everything back; otherwise why not. Two boons write to the MAP, which
    /// this does not snapshot: Golden Compass regenerates it (RunManager.GenerateMap replaces
    /// RunState.Map and prunes visited coords) and Fur Coat writes quests onto map points.
    /// Checked after the pick, so cascades (a capsule that hands out one of these) are caught too.
    /// </summary>
    internal string? WhyNotUndoable()
    {
        if (!ReferenceEquals(_player.RunState?.Map, _map)) return "the map was regenerated";
        foreach (var relic in _player.Relics)
        {
            if (_relics.Contains(relic)) continue;
            if (relic is MegaCrit.Sts2.Core.Models.Relics.GoldenCompass) return "Golden Compass changes the map";
            if (relic is MegaCrit.Sts2.Core.Models.Relics.FurCoat) return "Fur Coat marks the map";
        }
        return null;
    }

    // ------------------------------------------------------------------ reflection, resolved once

    private static MethodInfo? _setMaxPotionCount;
    private static MethodInfo? _setExtraFields;

    internal static bool Resolve(out string? error)
    {
        _setMaxPotionCount = AccessTools.Method(typeof(Player), "SetMaxPotionCountInternal", new[] { typeof(int) });
        _setExtraFields = AccessTools.PropertySetter(typeof(Player), nameof(Player.ExtraFields));

        error = _setMaxPotionCount is null ? "Player.SetMaxPotionCountInternal(int) not found"
              : _setExtraFields is null ? "Player.ExtraFields setter not found"
              : null;
        return error is null;
    }

    // ------------------------------------------------------------------ restore

    internal void Restore()
    {
        var p = _player;

        // Plain values. These setters fire GoldChanged / MaxHpChanged / CurrentHpChanged.
        p.Creature.SetMaxHpInternal(_save.MaxHp);
        p.Creature.SetCurrentHpInternal(_save.CurrentHp);
        p.MaxEnergy = _save.MaxEnergy;
        p.Gold = _save.Gold;

        var gained = p.Relics.Where(r => !_relics.Contains(r)).Select(r => r.Id).ToList();
        RestoreRelics(p);
        RestoreDeck(p);
        RestorePotions(p);

        // Hidden state: the RNG streams the boon drew from (so re-picking the same boon gives the
        // same result rather than a fresh roll), odds, this player's relic bag, discoveries.
        // Game 0.111.1 rewinds each Rng in place (Rng.LoadFromSerializable), so the odds that hold a
        // reference to the Rewards rng rewind with it. (0.2.2-0.2.3 needed RngRewind for this.)
        p.PlayerRng.LoadFromSerializable(_save.Rng);
        p.PlayerOdds.LoadFromSerializable(_save.Odds);
        _runLevel.Restore(p, _save.RelicGrabBag, gained);   // before this player's own bag: it compares the two
        p.RelicGrabBag.LoadFromSerializable(_save.RelicGrabBag);
        p.DiscoveredCards = _save.DiscoveredCards.ToList();
        p.DiscoveredEnemies = _save.DiscoveredEnemies.ToList();
        p.DiscoveredEpochs = _save.DiscoveredEpochs.ToList();
        p.DiscoveredPotions = _save.DiscoveredPotions.ToList();
        p.DiscoveredRelics = _save.DiscoveredRelics.ToList();
        _setExtraFields!.Invoke(p, new object[] { ExtraPlayerFields.FromSerializable(_save.ExtraFields) });

        // Last, because the add/remove calls above may themselves log to history.
        _history?.Restore();
    }

    private void RestoreRelics(Player p)
    {
        // Drop what the boon added, and anything it changed in place (rebuilt below).
        foreach (var relic in p.Relics.ToList())
        {
            int i = _relics.IndexOf(relic);
            bool added = i < 0;
            bool changed = !added && Fingerprint(relic.ToSerializable()) != _relicState[i];
            if (added || changed) p.RemoveRelicInternal(relic, silent: false);
        }

        // Put back, in their original order, any relic that is no longer there.
        for (int i = 0; i < _relics.Count; i++)
        {
            if (p.Relics.Contains(_relics[i])) continue;
            var rebuilt = RelicModel.FromSerializable(_save.Relics[i]);
            p.AddRelicInternal(rebuilt, Math.Min(i, p.Relics.Count), silent: false);
        }
    }

    private void RestoreDeck(Player p)
    {
        // RemoveFromState is how the game itself takes a card out of the deck (CardPileCmd's
        // RemoveFromDeck): a non-silent pile removal plus the run-registry "removed" flag.
        foreach (var card in p.Deck.Cards.ToList())
        {
            int i = _deck.IndexOf(card);
            bool added = i < 0;
            bool changed = !added && Fingerprint(card.ToSerializable()) != _deckState[i];
            if (added || changed) card.RemoveFromState();
        }

        // LoadCard builds the card from its saved form AND registers it with the run, exactly as a
        // save load does -- which covers cards the boon removed, transformed, upgraded or enchanted.
        for (int i = 0; i < _deck.Count; i++)
        {
            if (p.Deck.Cards.Contains(_deck[i])) continue;
            var rebuilt = p.RunState.LoadCard(_save.Deck[i], p);
            p.Deck.AddInternal(rebuilt, Math.Min(i, p.Deck.Cards.Count), silent: false);
        }

        RelinkSpoilsMaps(p);
    }

    /// <summary>
    /// A Spoils Map card marks its treasure room on the map, and the mark points at the card object.
    /// If Undo removed or rebuilt that card, move the mark to the card that is in the deck now.
    /// </summary>
    private static void RelinkSpoilsMaps(Player p)
    {
        if (p.RunState?.Map is not { } map) return;
        foreach (var point in map.GetAllMapPoints())
            foreach (var stale in point.Quests.OfType<SpoilsMap>()
                         .Where(c => c.HasBeenRemovedFromState && c.Owner == p).ToList())
                point.RemoveQuest(stale);

        // The card's own hook, which adds the mark only if it belongs on this map and isn't there.
        foreach (var card in p.Deck.Cards.OfType<SpoilsMap>().ToList())
            card.AfterCardChangedPiles(card, PileType.None, null);
    }

    private void RestorePotions(Player p)
    {
        // Empty every slot whose occupant differs from the snapshot (including slots that are
        // about to disappear), THEN resize, THEN refill -- so a shrink never drops a potion
        // and a grow happens before we try to fill the new slot.
        for (int i = 0; i < p.PotionSlots.Count; i++)
        {
            var now = p.PotionSlots[i];
            var then = i < _potionSlots.Count ? _potionSlots[i] : null;
            if (now is not null && !ReferenceEquals(now, then))
                p.DiscardPotionInternal(now, silent: false);
        }

        if (p.MaxPotionCount != _save.MaxPotionSlotCount)
            _setMaxPotionCount!.Invoke(p, new object[] { _save.MaxPotionSlotCount });

        foreach (var saved in _save.Potions)
        {
            if (saved.SlotIndex < p.PotionSlots.Count && p.PotionSlots[saved.SlotIndex] is null)
                p.AddPotionInternal(PotionModel.FromSerializable(saved), saved.SlotIndex, silent: false);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static readonly JsonSerializerOptions _fingerprintJson = new() { IncludeFields = true };

    /// <summary>
    /// A comparable rendering of a Serializable* value, to spot cards or relics the boon changed
    /// in place (an upgrade, an enchantment, a counter). If a type can't be serialised we treat it
    /// as unchanged: re-adding the whole deck would spam the UI, and in-place edits to cards the
    /// boon didn't add are rare.
    /// </summary>
    internal static string Fingerprint(object value)
    {
        try { return JsonSerializer.Serialize(value, value.GetType(), _fingerprintJson); }
        catch { return string.Empty; }
    }

    /// <summary>
    /// The player's entry in the current map point's run history: every list's length and every
    /// number, captured by reflection so a game update that adds a field is still covered.
    /// Undo truncates the lists and resets the numbers, which removes exactly what the pick logged.
    /// </summary>
    private sealed class HistorySnapshot
    {
        private readonly object _entry;
        private readonly Dictionary<PropertyInfo, int> _listCounts = new();
        private readonly Dictionary<PropertyInfo, int> _numbers = new();

        private HistorySnapshot(object entry)
        {
            _entry = entry;
            foreach (var prop in entry.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
                if (typeof(IList).IsAssignableFrom(prop.PropertyType) && prop.GetValue(entry) is IList list)
                    _listCounts[prop] = list.Count;
                else if (prop.PropertyType == typeof(int) && prop.CanWrite)
                    _numbers[prop] = (int)prop.GetValue(entry)!;
            }
        }

        internal static HistorySnapshot? Take(Player player)
        {
            // GetEntry throws when the player has no row; history is cosmetic (run history screen),
            // so a missing row must not cost the player their Undo.
            try
            {
                var entry = player.RunState?.CurrentMapPointHistoryEntry?.GetEntry(player.NetId);
                return entry is null ? null : new HistorySnapshot(entry);
            }
            catch (Exception ex)
            {
                Main.Logger.Warn($"No run-history row to snapshot ({ex.Message}); Undo will leave history as is.");
                return null;
            }
        }

        internal void Restore()
        {
            foreach (var (prop, count) in _listCounts)
            {
                if (prop.GetValue(_entry) is not IList list) continue;
                while (list.Count > count) list.RemoveAt(list.Count - 1);
            }
            foreach (var (prop, value) in _numbers)
                prop.SetValue(_entry, value);
        }
    }
}
