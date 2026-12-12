using System.Collections;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Multiplayer.Replay;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Sts2Loc;

namespace Sts2AncientReroll;

// Found by the game through reflection, and numbered by sorting every message type by name, so all
// players need the same mods. The manifest's affects_gameplay: true makes the game enforce that.

/// <summary>Host to everyone: go back to the start of this room. Carries the run as it was then.</summary>
public struct Sts2TimeMachineRestartMessage : INetMessage, IPacketSerializable
{
    public SerializableRun run;

    public bool ShouldBroadcast => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Info;
    public bool ShouldBuffer => false;
    public void Serialize(PacketWriter writer) => writer.Write(run);
    public void Deserialize(PacketReader reader) => run = reader.Read<SerializableRun>();
    public override string ToString() => nameof(Sts2TimeMachineRestartMessage);
}

/// <summary>Client to host: the old fight is gone here; anything I send from now on is new.</summary>
public struct Sts2TimeMachineReadyMessage : INetMessage, IPacketSerializable
{
    public bool ShouldBroadcast => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Info;
    public bool ShouldBuffer => false;
    public void Serialize(PacketWriter writer) { }
    public void Deserialize(PacketReader reader) { }
    public override string ToString() => nameof(Sts2TimeMachineReadyMessage);
}

/// <summary>
/// RESTART THE ROOM. Puts everyone back to the start of the current fight (or ? room), like Save and
/// Quit then Continue, without leaving the run or dropping the connection.
///
/// The game already captures the run as each room is entered (CombatReplayWriter.RecordInitialState),
/// with the same content as its autosave. Restart throws the current run away and loads that one
/// with the game's own load steps. The random streams are part of it, so the opening hand and the
/// enemies are the same.
///
/// KEEPING THE CONNECTION is the only unusual part. The game drops it whenever it throws a run away:
///   1. RunManager.CleanUp's disconnect is suppressed, and the old run's message handlers, which
///      normally die with the connection, are removed by hand.
///   2. Messages for the new run can arrive before it has loaded. The game has a switch that holds
///      them back until launch; we turn it on.
///   3. A client may still send moves from the old fight until it has reset. The host ignores each
///      client until its Ready arrives. Messages arrive in order, so nothing old follows it.
/// The first thing a room does is wait for every player to load (CombatStateSynchronizer).
/// </summary>
[HarmonyPatch]
internal static class RoomRestart
{
    private static SerializableRun? _roomStart;
    private static INetGameService? _listeningOn;
    private static bool _busy, _keepConnection;
    private static Task _enteringRoom = Task.CompletedTask;
    private static readonly HashSet<ulong> _notReady = new();

    private static MethodInfo? _initializeShared, _initializeRunLobby, _initializeSavedRun, _setState;
    private static FieldInfo? _hostBus, _clientBus, _handlers;

    internal static bool Resolve(out string? error)
    {
        _initializeShared = AccessTools.Method(typeof(RunManager), "InitializeShared",
            new[] { typeof(INetGameService), typeof(PeerInputSynchronizer), typeof(bool), typeof(DateTimeOffset?),
                    typeof(long), typeof(long), typeof(long), typeof(int) });
        _initializeRunLobby = AccessTools.Method(typeof(RunManager), "InitializeRunLobby",
            new[] { typeof(INetGameService), typeof(RunState), typeof(IEnumerable<RunLobbyPlayer>) });
        _initializeSavedRun = AccessTools.Method(typeof(RunManager), "InitializeSavedRun", new[] { typeof(SerializableRun) });
        _setState = AccessTools.PropertySetter(typeof(RunManager), "State");
        _hostBus = AccessTools.Field(typeof(NetHostGameService), "_messageBus");
        _clientBus = AccessTools.Field(typeof(NetClientGameService), "_messageBus");
        _handlers = AccessTools.Field(typeof(NetMessageBus), "_messageHandlers");

        foreach (var (member, name) in new (MemberInfo?, string)[]
                 {
                     (_initializeShared, "RunManager.InitializeShared"),
                     (_initializeRunLobby, "RunManager.InitializeRunLobby"),
                     (_initializeSavedRun, "RunManager.InitializeSavedRun"),
                     (_setState, "RunManager.State setter"),
                     (_hostBus, "NetHostGameService._messageBus"), (_clientBus, "NetClientGameService._messageBus"),
                     (_handlers, "NetMessageBus._messageHandlers"),
                 })
            if (member is null) { error = $"{name} not found or changed"; return false; }
        error = null;
        return true;
    }

    // ------------------------------------------------------------------ when it's allowed

    internal enum Target { None, Fight, Event }

    /// <summary>What the local player could restart right now.</summary>
    internal static Target Available()
    {
        var manager = RunManager.Instance;
        if (_busy || _roomStart is null || !manager.IsInProgress || manager.IsGameOver || !_enteringRoom.IsCompleted) return Target.None;
        if (manager.NetService.Type is not (NetGameType.Singleplayer or NetGameType.Host)) return Target.None;
        if (manager.DebugOnlyGetState() is not { } state) return Target.None;
        if (RestartsLeft() == 0) return Target.None;
        // Someone who has dropped out couldn't follow. Wait for them to come back.
        if (manager.NetService.Type == NetGameType.Host && manager.RunLobby?.Players.Count != state.Players.Count) return Target.None;

        return state.CurrentRoom switch
        {
            CombatRoom when CombatManager.Instance.IsInProgress && !CombatManager.Instance.IsStarting => Target.Fight,
            EventRoom { CanonicalEvent: not (AncientEventModel or TheArchitect) } => Target.Event,
            _ => Target.None,
        };
    }

    private static (long run, int act, int rooms) _countedRoom;
    private static int _restarts;

    /// <summary>The room we're in, told apart from every other room of every other run.</summary>
    private static (long, int, int) ThisRoom() =>
        (_roomStart!.StartTime, _roomStart.CurrentActIndex, _roomStart.VisitedMapCoords.Count);

    /// <summary>Null for no limit.</summary>
    internal static int? RestartsLeft() =>
        ModMenuPage.RestartLimit <= 0 || _roomStart is null ? null
        : Math.Max(0, ModMenuPage.RestartLimit - (_countedRoom == ThisRoom() ? _restarts : 0));

    [HarmonyPatch(typeof(CombatReplayWriter), nameof(CombatReplayWriter.RecordInitialState))]
    [HarmonyPostfix]
    private static void RememberRoomStart(SerializableRun serializableRun) => _roomStart = serializableRun;

    /// <summary>The beta has RunManager.IsChangingRooms for this; the regular branch doesn't.</summary>
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterMapPointInternal))]
    [HarmonyPostfix]
    private static void RememberRoomChange(Task __result) => _enteringRoom = __result;

    // ------------------------------------------------------------------ host, or playing alone

    internal static void Begin() => TaskHelper.RunSafely(BeginAsync());

    private static async Task BeginAsync()
    {
        if (Available() == Target.None) return;
        var net = RunManager.Instance.NetService;
        await NGame.Instance!.Transition.FadeOut();
        if (Available() == Target.None)   // the fight ended, or someone left, during the fade
        {
            await NGame.Instance.Transition.FadeIn();
            return;
        }

        var save = _roomStart!;
        KeepMapDrawings(save);
        if (_countedRoom != ThisRoom()) (_countedRoom, _restarts) = (ThisRoom(), 0);
        _restarts++;
        Main.Logger.Info($"Restarting the room ({net.Type}).");
        await Reload(net, save, () => { if (net.Type == NetGameType.Host) net.SendMessage(new Sts2TimeMachineRestartMessage { run = save }); });
    }

    /// <summary>
    /// The map drawings as they are now, not as they were when the room began. A loaded run (Continue,
    /// or a restart) enters its room before the game puts the drawings back, so the room-start copy
    /// can have none. Drawings aren't game state, so lines drawn during the fight are kept too.
    /// </summary>
    private static void KeepMapDrawings(SerializableRun save)
    {
        try
        {
            if (NRun.Instance?.GlobalUi.MapScreen.Drawings.GetSerializableMapDrawings() is { } now) save.MapDrawings = now;
        }
        catch (Exception ex) { Main.Logger.Warn($"Could not keep the map drawings: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ client

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.Launch))]
    [HarmonyPostfix]
    private static void Listen()
    {
        var net = RunManager.Instance.NetService;
        if (ReferenceEquals(net, _listeningOn)) return;
        _listeningOn = net;
        _notReady.Clear();
        net.RegisterMessageHandler<Sts2TimeMachineRestartMessage>(OnRestart);
        net.RegisterMessageHandler<Sts2TimeMachineReadyMessage>(OnReady);
    }

    private static void OnReady(Sts2TimeMachineReadyMessage message, ulong sender) { }   // see IgnoreOldFight

    private static void OnRestart(Sts2TimeMachineRestartMessage message, ulong sender)
    {
        var net = RunManager.Instance.NetService;
        if (net.Type != NetGameType.Client || _busy) return;
        // The host has already left the old fight, so whatever it sends next belongs to the new one.
        net.SetBufferMessages(true);
        Main.Logger.Info("The host is restarting the room.");
        TaskHelper.RunSafely(FollowAsync(net, message.run));
    }

    private static async Task FollowAsync(INetGameService net, SerializableRun save)
    {
        _busy = true;
        await NGame.Instance!.Transition.FadeOut();
        await Reload(net, save, () => net.SendMessage(new Sts2TimeMachineReadyMessage()));
    }

    // ------------------------------------------------------------------ everyone

    private static async Task Reload(INetGameService net, SerializableRun save, Action afterTearDown)
    {
        _busy = true;
        try
        {
            var manager = RunManager.Instance;
            bool alone = net.Type == NetGameType.Singleplayer;
            var players = manager.RunLobby?.Players.ToList() ?? new List<RunLobbyPlayer>();

            using (new NetLoadingHandle(net))   // the others shouldn't count us as timed out
            {
                TearDown(manager, net);
                // Let whatever was mid-animation in the old fight notice that it's over.
                await Task.Delay(300);
                afterTearDown();

                var state = RunState.FromSerializable(save);
                if (alone)
                {
                    await manager.SetUpSavedSingleplayer(state, save);
                }
                else
                {
                    // SetUpSavedMultiplayer's steps. It can't be called itself: it wants the lobby screen.
                    await SaveManager.Instance.IncrementNumReloads(save, net.Type);
                    var input = new PeerInputSynchronizer(net);
                    _setState!.Invoke(manager, new object[] { state });
                    _initializeShared!.Invoke(manager, new object?[]
                        { net, input, true, save.DailyTime, save.StartTime, save.RunTime, save.WinTime, save.NumReloads });
                    if (net is NetHostGameService host)
                        players.RemoveAll(p => p.id != net.NetId && host.ConnectedPeers.All(c => c.peerId != p.id));
                    _initializeRunLobby!.Invoke(manager, new object[] { net, state, players });
                    _initializeSavedRun!.Invoke(manager, new object[] { save });
                    NGame.Instance!.RemoteCursorContainer.Initialize(input, players.Select(p => p.id));
                }

                await NGame.Instance!.LoadRun(state, null);
            }

            await NGame.Instance.Transition.FadeIn();
            if (NFullscreenTextVfx.Create(L.T("Time rewound")) is { } text) NGame.Instance.AddChild(text);
            Main.Logger.Info("Room restarted.");
        }
        catch (Exception ex)
        {
            // The autosave is still the start of this room, so Continue from the menu recovers the run.
            Main.Logger.Error($"Restart failed, going back to the menu: {ex}");
            net.SetBufferMessages(false);
            net.Disconnect(NetError.InternalError);
            await NGame.Instance!.ReturnToMainMenuWithInternalError(ex);
        }
        finally { _busy = false; }
    }

    private static void TearDown(RunManager manager, INetGameService net)
    {
        var oldRun = typeof(RunManager).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.PropertyType.IsClass && p.GetIndexParameters().Length == 0)
            .Select(p => p.GetValue(manager)).OfType<object>()
            .ToHashSet(ReferenceEqualityComparer.Instance);

        if (net is NetHostGameService host)
            foreach (var peer in host.ConnectedPeers) _notReady.Add(peer.peerId);

        NRunMusicController.Instance?.StopMusic();   // as Save and Quit does
        _keepConnection = true;
        try { manager.CleanUp(); }
        finally { _keepConnection = false; }

        // The old screens unhook themselves from the old run as they leave, so swap them out first.
        NGame.Instance!.RootSceneContainer.SetCurrentScene(new Control());
        RemoveHandlers(net, oldRun);
        net.SetBufferMessages(true);
    }

    private static void RemoveHandlers(INetGameService net, HashSet<object> owners)
    {
        var bus = net switch
        {
            NetHostGameService => _hostBus!.GetValue(net),
            NetClientGameService => _clientBus!.GetValue(net),
            _ => null,
        };
        if (bus is null) return;

        int removed = 0;
        foreach (IList list in ((IDictionary)_handlers!.GetValue(bus)!).Values)
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var original = AccessTools.Field(list[i]!.GetType(), "originalHandler")?.GetValue(list[i]) as Delegate;
                if (original?.Target is not { } owner || !owners.Contains(owner)) continue;
                list.RemoveAt(i);
                removed++;
            }
        Main.Logger.Info($"Removed {removed} message handlers left over from the old run.");
    }

    [HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.Disconnect))]
    [HarmonyPrefix]
    private static bool KeepHosting() => !_keepConnection;

    [HarmonyPatch(typeof(NetClientGameService), nameof(NetClientGameService.Disconnect))]
    [HarmonyPrefix]
    private static bool StayConnected() => !_keepConnection;

    /// <summary>Step 3 above. Heartbeats and other mods' messages still get through.</summary>
    [HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.OnPacketReceived))]
    [HarmonyPrefix]
    private static bool IgnoreOldFight(ulong senderId, byte[] packetBytes)
    {
        if (_notReady.Count == 0 || !_notReady.Contains(senderId) || packetBytes.Length == 0) return true;
        if (!MessageTypes.TryGetMessageType(packetBytes[0], out var type) || type is null) return true;
        if (type == typeof(Sts2TimeMachineReadyMessage)) { _notReady.Remove(senderId); return true; }
        return type.Assembly != typeof(RunManager).Assembly || type.Name.StartsWith("Heartbeat");
    }
}
