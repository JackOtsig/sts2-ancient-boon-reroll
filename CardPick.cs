using System.Collections;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2AncientReroll;

/// <summary>
/// One card taken from a card reward, and how to take it back.
///
/// Unlike <see cref="PickSnapshot"/> this reverses only what the card pick itself did, because the
/// player may have taken the gold, potion or relic from the same screen since. "What the pick did" is
/// the difference between just before and just after it: the new card (or cards: Bing Bong copies
/// it), gold (Lucky Fysh), HP (Darkstone Periapt) and relic counters (Book of Five Rings).
/// </summary>
internal sealed class CardPick
{
    private static FieldInfo? _cards, _manual;
    private static MethodInfo? _setSelected, _onRelicObtained;

    internal static bool Resolve(out string? error)
    {
        _cards = AccessTools.Field(typeof(CardReward), "_cards");
        _manual = AccessTools.Field(typeof(CardReward), "_cardsWereManuallySet");
        _onRelicObtained = AccessTools.Method(typeof(CardReward), "OnRelicObtained");
        _setSelected = AccessTools.PropertySetter(typeof(Reward), nameof(Reward.SuccessfullySelected));
        error = _cards?.FieldType != typeof(List<CardCreationResult>) ? "CardReward._cards not found"
              : _manual is null ? "CardReward._cardsWereManuallySet not found"
              : _onRelicObtained is null ? "CardReward.OnRelicObtained not found"
              : _setSelected is null ? "Reward.SuccessfullySelected setter not found"
              : null;
        return error is null;
    }

    private readonly Player _player;
    private readonly List<(CardCreationResult result, SerializableCard save)> _offer;
    private readonly HashSet<CardModel> _deck;
    private readonly List<RelicModel> _relics;
    private readonly List<SerializableRelic> _relicSaves;
    private readonly List<PotionModel?> _potions;
    private readonly Dictionary<PropertyInfo, int> _historyBefore;
    private readonly int _gold, _hp, _maxHp;

    private List<CardModel> _added = new();
    private List<string> _relicsAfter = new();
    private Dictionary<PropertyInfo, int> _historyAfter = new();

    internal CardReward Reward { get; }
    internal RewardsSet Set { get; }
    internal string CardName => _added.Count > 0 ? _added[0].Title : "";

    private List<CardCreationResult> Offered => (List<CardCreationResult>)_cards!.GetValue(Reward)!;

    /// <summary>Call just before the player opens the card reward.</summary>
    internal CardPick(CardReward reward, RewardsSet set)
    {
        Reward = reward;
        Set = set;
        _player = reward.Player;
        _offer = Offered.Select(r => (r, r.Card.ToSerializable())).ToList();
        _deck = _player.Deck.Cards.ToHashSet();
        _relics = _player.Relics.ToList();
        _relicSaves = _relics.Select(r => r.ToSerializable()).ToList();
        _potions = _player.PotionSlots.ToList();
        _historyBefore = History();
        (_gold, _hp, _maxHp) = (_player.Gold, _player.Creature.CurrentHp, _player.Creature.MaxHp);
    }

    /// <summary>
    /// Call once the reward is done. False if this can't be taken back cleanly: no card was taken
    /// (Pael's Wing eats the reward instead), or something other than the card changed while the
    /// screen was open, such as a potion being used.
    /// </summary>
    internal bool Finish()
    {
        _added = _player.Deck.Cards.Where(c => !_deck.Contains(c)).ToList();
        if (_added.Count == 0 || _player.Deck.Cards.Count != _deck.Count + _added.Count) return false;
        if (!_player.Relics.SequenceEqual(_relics) || !_player.PotionSlots.SequenceEqual(_potions)) return false;

        _relicsAfter = _relics.Select(r => PickSnapshot.Fingerprint(r.ToSerializable())).ToList();
        _historyAfter = History();
        _goldGained = _player.Gold - _gold;
        _hpGained = _player.Creature.CurrentHp - _hp;
        _maxHpGained = _player.Creature.MaxHp - _maxHp;
        return true;
    }

    private int _goldGained, _hpGained, _maxHpGained;

    /// <summary>Take the card back and make the reward available again, with the same cards.</summary>
    internal bool Undo()
    {
        if (_added.Any(c => !_player.Deck.Cards.Contains(c)))
        {
            Main.Logger.Info("Undo: the card has left the deck since (traded or removed), so it can't be put back.");
            return false;
        }

        foreach (var card in _added) card.RemoveFromState();

        var creature = _player.Creature;
        if (_maxHpGained != 0) creature.SetMaxHpInternal(Math.Max(1, creature.MaxHp - _maxHpGained));
        if (_hpGained != 0 || creature.CurrentHp > creature.MaxHp)
            creature.SetCurrentHpInternal(Math.Clamp(creature.CurrentHp - _hpGained, 1, creature.MaxHp));
        if (_goldGained != 0) _player.Gold = Math.Max(0, _player.Gold - _goldGained);

        for (int i = 0; i < _relics.Count; i++)
        {
            if (_relicsAfter[i] == PickSnapshot.Fingerprint(_relicSaves[i])) continue;   // the pick didn't touch it
            int index = _player.Relics.ToList().IndexOf(_relics[i]);
            if (index < 0 || PickSnapshot.Fingerprint(_relics[i].ToSerializable()) != _relicsAfter[i]) continue;
            _player.RemoveRelicInternal(_relics[i], silent: false);
            _player.AddRelicInternal(RelicModel.FromSerializable(_relicSaves[i]), index, silent: false);
        }

        TrimHistory();

        // Cards still on offer stay as they are. The one that was taken is used up, so deal a new copy.
        var left = Offered.ToHashSet();
        var offer = _offer.Select(o => left.Contains(o.result)
            ? o.result
            : new CardCreationResult(_player.RunState.LoadCard(o.save, _player))).ToList();
        Offered.Clear();
        Offered.AddRange(offer);

        _setSelected!.Invoke(Reward, new object[] { false });
        // The reward stopped listening for new relics (the eggs upgrade cards on offer) when it was taken.
        if (!(bool)_manual!.GetValue(Reward)!)
            _player.RelicObtained += _onRelicObtained!.CreateDelegate<Action<RelicModel>>(Reward);

        Main.Logger.Info($"Undo: card reward put back for player {_player.NetId}.");
        return true;
    }

    // ------------------------------------------------------------------ run history (cosmetic)

    private object? HistoryRow()
    {
        try { return _player.RunState?.CurrentMapPointHistoryEntry?.GetEntry(_player.NetId); }
        catch { return null; }   // no row for this player: there is nothing to tidy
    }

    /// <summary>The length of every list and the value of every number in the player's history row.</summary>
    private Dictionary<PropertyInfo, int> History()
    {
        var values = new Dictionary<PropertyInfo, int>();
        if (HistoryRow() is not { } row) return values;
        foreach (var prop in row.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanWrite) continue;
            if (prop.GetValue(row) is IList list) values[prop] = list.Count;
            else if (prop.PropertyType == typeof(int)) values[prop] = (int)prop.GetValue(row)!;
        }
        return values;
    }

    private void TrimHistory()
    {
        if (HistoryRow() is not { } row) return;
        foreach (var (prop, before) in _historyBefore)
        {
            int added = _historyAfter.GetValueOrDefault(prop, before) - before;
            if (added == 0) continue;
            if (prop.GetValue(row) is IList list)
                for (int i = 0; i < added && before < list.Count; i++) list.RemoveAt(before);
            else
                prop.SetValue(row, (int)prop.GetValue(row)! - added);
        }
    }
}

/// <summary>
/// The "Undo" row on the rewards list. It is a reward like any other, added to every machine's copy of
/// the player's list, so clicking it syncs by its place in the list with no network code of ours. It
/// also keeps the list open until Proceed, as any reward left untaken does.
/// </summary>
internal sealed class UndoCardReward : Reward
{
    private readonly CardPick _pick;
    private readonly LocString _text;

    internal UndoCardReward(CardPick pick, LocString text) : base(pick.Reward.Player)
    {
        _pick = pick;
        _text = text;
        _text.Add("Card", pick.CardName);
    }

    protected override RewardType RewardType => RewardType.None;
    public override int RewardsSetIndex => 99;
    public override LocString Description => _text;
    public override bool IsPopulated => true;
    protected override string IconPath => CardReward.AssetPaths.Last();

    public override void Populate() { }
    public override void MarkContentAsSeen() { }

    public override Control? CreateIcon()
    {
        var icon = base.CreateIcon();
        if (icon is not null) icon.Modulate = new Color(1f, 1f, 1f, 0.45f);
        return icon;
    }

    protected override Task<bool> OnSelect()
    {
        // The last undo may have been used on another card since this row was added.
        if (!Rules.UndoLeft(Player) || !_pick.Undo()) return Task.FromResult(false);
        Rules.UndoUsed(Player);
        Patches.CardRewardPatches.ShowRow(_pick.Set, _pick.Reward);
        return Task.FromResult(true);
    }
}
