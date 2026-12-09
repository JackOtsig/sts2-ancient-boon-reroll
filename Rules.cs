using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2AncientReroll;

/// <summary>Host to a client: the rules of the run they're about to play.</summary>
public struct Sts2TimeMachineRulesMessage : INetMessage, IPacketSerializable
{
    internal Rules rules;

    public bool ShouldBroadcast => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Info;
    public bool ShouldBuffer => false;

    public void Serialize(PacketWriter writer)
    {
        foreach (bool on in new[] { rules.RerollBoons, rules.UndoBoons, rules.UndoEvents,
                                    rules.UndoCardRewards, rules.UndoPurchases, rules.UndoRestSites })
            writer.WriteBool(on);
        writer.WriteInt(rules.RerollLimit);
        writer.WriteInt(rules.UndoLimit);
    }

    public void Deserialize(PacketReader reader) => rules = new Rules(
        RerollBoons: reader.ReadBool(), UndoBoons: reader.ReadBool(), UndoEvents: reader.ReadBool(),
        UndoCardRewards: reader.ReadBool(), UndoPurchases: reader.ReadBool(), UndoRestSites: reader.ReadBool(),
        RerollLimit: reader.ReadInt(), UndoLimit: reader.ReadInt());

    public override string ToString() => $"{nameof(Sts2TimeMachineRulesMessage)} {rules}";
}

/// <summary>
/// What can be rerolled and undone, fixed when a run is started or continued.
///
/// CO-OP: every machine plays out every player's choices by their place in a list. If Undo were in the
/// list on one machine and not on another, the game would stop with a desync. So everyone uses the
/// host's rules. The host sends them
///   * to each player as they connect, which covers continuing a run and rejoining one, and
///   * to everyone again right before it starts a new run, because its settings may have changed while
///     they were in the lobby.
/// Both are sent ahead of the game's own message, and messages arrive in order, so the rules are always
/// there before the run is.
/// </summary>
internal sealed record Rules(
    bool RerollBoons = true, bool UndoBoons = true, bool UndoEvents = true,
    bool UndoCardRewards = true, bool UndoPurchases = true, bool UndoRestSites = true,
    int RerollLimit = 0, int UndoLimit = 0)
{
    internal static Rules Current { get; private set; } = new();

    internal static bool Resolve(out string? error)
    {
        error = AccessTools.Method(typeof(StartRunLobby), "BeginRunForAllPlayers") is null
                  ? "StartRunLobby.BeginRunForAllPlayers not found"
              : AccessTools.Method(typeof(NetHostGameService), nameof(NetHostGameService.HandshakeSucceeded)) is null
                  ? "NetHostGameService.HandshakeSucceeded not found"
              : null;
        return error is null;
    }

    private static void UseOwn()
    {
        Current = new Rules(
            ModMenuPage.RerollBoons, ModMenuPage.UndoBoons, ModMenuPage.UndoEvents,
            ModMenuPage.UndoCardRewards, ModMenuPage.UndoPurchases, ModMenuPage.UndoRestSites,
            ModMenuPage.RerollLimit, ModMenuPage.UndoLimit);
        Main.Logger.Info($"Using this player's settings: {Current}");
    }

    // ------------------------------------------------------------------ solo, and hosting

    [HarmonyPatch]
    internal static class SoloRun
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer)),
            AccessTools.Method(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer)),
        ];

        [HarmonyPrefix]
        private static void Prefix() => UseOwn();
    }

    [HarmonyPatch]
    internal static class CoOp
    {
        /// <summary>Only the host gets here.</summary>
        [HarmonyPatch(typeof(StartRunLobby), "BeginRunForAllPlayers")]
        [HarmonyPrefix]
        private static void NewRun(StartRunLobby __instance)
        {
            UseOwn();
            // Never stop the run from starting. Players who missed this keep what they were sent on joining.
            // A game update that changes ConnectedPeers fails when SendToAll is compiled, so it is its own method.
            try { if (__instance.NetService is NetHostGameService host) SendToAll(host); }
            catch (Exception ex) { Main.Logger.Error($"Could not send the rules to the other players: {ex}"); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SendToAll(NetHostGameService host)
        {
            foreach (var peer in host.ConnectedPeers) SendTo(host, peer.peerId);
        }

        /// <summary>The host builds this lobby before anyone can connect to it.</summary>
        [HarmonyPatch(typeof(LoadRunLobby), MethodType.Constructor,
            typeof(INetGameService), typeof(ILoadRunLobbyListener), typeof(SerializableRun))]
        [HarmonyPrefix]
        private static void ContinuedRun(INetGameService netService)
        {
            if (netService.Type == NetGameType.Host) UseOwn();
        }

        [HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.HandshakeSucceeded))]
        [HarmonyPrefix]
        private static void PlayerConnected(NetHostGameService __instance, ulong senderId) => SendTo(__instance, senderId);

        private static void SendTo(NetHostGameService host, ulong peer)
        {
            try { host.SendMessage(new Sts2TimeMachineRulesMessage { rules = Current }, peer); }
            catch (Exception ex) { Main.Logger.Error($"Could not send the rules to player {peer}: {ex}"); }
        }

        /// <summary>A client listens from the start. Its own settings don't count, so it begins with the defaults.</summary>
        [HarmonyPatch(typeof(NetClientGameService), MethodType.Constructor, typeof(PeerVersionInfo))]
        [HarmonyPostfix]
        private static void Listen(NetClientGameService __instance)
        {
            Current = new Rules();
            __instance.RegisterMessageHandler<Sts2TimeMachineRulesMessage>((message, _) =>
            {
                Current = message.rules;
                Main.Logger.Info($"Using the host's settings: {Current}");
            });
        }
    }

    // ------------------------------------------------------------------ the limits

    private sealed class Used
    {
        internal AbstractRoom? Room;
        internal int Count;
    }

    private static readonly ConditionalWeakTable<Player, Used> _undos = new();
    private static readonly ConditionalWeakTable<AncientEventModel, StrongBox<int>> _rerolls = new();

    /// <summary>Whether this player has an undo left in this room. Every machine keeps the same count.</summary>
    internal static bool UndoLeft(Player player) =>
        Current.UndoLimit <= 0 || !_undos.TryGetValue(player, out var used)
        || used.Room != player.RunState.CurrentRoom || used.Count < Current.UndoLimit;

    internal static void UndoUsed(Player player)
    {
        var used = _undos.GetOrCreateValue(player);
        if (used.Room != player.RunState.CurrentRoom) (used.Room, used.Count) = (player.RunState.CurrentRoom, 0);
        used.Count++;
    }

    /// <summary>
    /// Rerolls left at this Ancient, or null for no limit. The event is a new object for every visit and
    /// every player, so each gets its own count. Save and Quit starts it again, along with the offer.
    /// </summary>
    internal static int? RerollsLeft(AncientEventModel ancient) =>
        !Current.RerollBoons ? 0
        : Current.RerollLimit <= 0 ? null
        : Math.Max(0, Current.RerollLimit - (_rerolls.TryGetValue(ancient, out var used) ? used.Value : 0));

    internal static void RerollUsed(AncientEventModel ancient) => _rerolls.GetOrCreateValue(ancient).Value++;
}
