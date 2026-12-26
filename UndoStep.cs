using MegaCrit.Sts2.Core.Entities.Players;

namespace Sts2AncientReroll;

/// <summary>
/// One thing a player did in a shop or at a rest site, and how to take it back.
///
/// Undo only works while nothing else has changed since. Otherwise a player could buy a potion, drink
/// it and get the gold back, or trade a card away and still return it. HP is the exception: another
/// player can heal this one at any time (Mend), so HP gained or lost since is carried over.
/// </summary>
internal sealed class UndoStep
{
    private readonly PickSnapshot _before;
    private readonly int _hpBefore, _maxHpBefore;
    private int _hpAfter, _maxHpAfter;
    private string? _after;

    internal Player Player { get; }

    /// <summary>Call just before the player does it.</summary>
    internal UndoStep(Player player)
    {
        Player = player;
        _before = PickSnapshot.Take(player);
        (_hpBefore, _maxHpBefore) = (player.Creature.CurrentHp, player.Creature.MaxHp);
    }

    /// <summary>Call once it's done. False if it can't be taken back (it changed the map).</summary>
    internal bool Finish()
    {
        if (Player.Creature.IsDead || _before.WhyNotUndoable() is not null) return false;
        _before.MarkPickFinished();
        (_hpAfter, _maxHpAfter) = (Player.Creature.CurrentHp, Player.Creature.MaxHp);
        _after = Belongings();
        return true;
    }

    /// <summary>A trade counts even if it came before <see cref="Finish"/>, where it looks like part of what the player did.</summary>
    internal bool CanUndo => _after is not null && !_before.TradedSince && _after == Belongings();

    internal void Undo()
    {
        var creature = Player.Creature;
        bool finished = _after is not null;
        int hp = finished ? creature.CurrentHp - _hpAfter : 0, maxHp = finished ? creature.MaxHp - _maxHpAfter : 0;
        _before.Restore();
        AdjustHp(Player, _hpBefore + hp, _maxHpBefore + maxHp);
    }

    internal static void AdjustHp(Player player, int hp, int maxHp)
    {
        player.Creature.SetMaxHpInternal(Math.Max(1, maxHp));
        player.Creature.SetCurrentHpInternal(Math.Clamp(hp, 1, player.Creature.MaxHp));
    }

    private string Belongings()
    {
        var save = Player.ToSerializable();
        return string.Join("|", save.Gold, save.MaxPotionSlotCount, PickSnapshot.Fingerprint(save.Deck),
            PickSnapshot.Fingerprint(save.Relics), PickSnapshot.Fingerprint(save.Potions));
    }
}
