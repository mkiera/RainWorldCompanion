using BepInEx;
using HarmonyLib;
using RainWorldCompanion.LiveProtocol;
using UnityEngine;

namespace RWCompanion.Mod;

[BepInPlugin("rwcompanion", "Companion Game Hook", ProtocolInfo.ModVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    private readonly LiveTransport _transport = new();
    private readonly LogBridgeTransport _logBridge = new();
    private readonly MeadowLogTransport _meadowLogs = new();
    private readonly string _session = Guid.NewGuid().ToString("N");
    private UnityEngine.Object? _world;
    private Type? _rainWorldType;
    private Type? _gameType;
    private float _nextSample;
    private bool _reportedFailure;
    private bool _reportedLogStreamingFailure;
    private object? _game;
    private string _gameplayId = "";
    private TeleportOperation? _teleport;
    private LiveCommandResult? _commandResult;
    private string? _lastCommandId;
    private BepInEx.Configuration.ConfigEntry<bool>? _allowHostControl;
    private volatile string[] _enabledMods = Array.Empty<string>();
    private MeadowHostControl? _hostControl;
    private ActiveModInventory? _activeModInventory;
    private ModPatchRuntime? _modPatches;
    private Harmony? _modInitHook;
    private static Action? _beforeModInit;
    private readonly FramePerformanceSampler _performance = new();
    private Func<bool>? _readGamePaused;
    private readonly TitleScreenLabel _titleLabel = new();
    private bool _reportedTitleLabelFailure;

    public void OnEnable()
    {
        TeleportOperation.Log = message => Logger.LogInfo(message);
        _allowHostControl = Config.Bind("Map", "AllowHostControl", true, "Allow the current Rain Meadow host to request actions on your local player.");
        _hostControl = new MeadowHostControl();
        _activeModInventory?.Dispose();
        _activeModInventory = new ActiveModInventory();
        _transport.Start(message => Logger.LogWarning(message));
        _logBridge.Start();
        LocalSaveHook.Install(() => _enabledMods.Contains("rwcompanion", StringComparer.OrdinalIgnoreCase), message => Logger.LogWarning(message));
        SaveSyncHook.Install(_transport, () => _enabledMods.Contains("rwcompanion", StringComparer.OrdinalIgnoreCase), message => Logger.LogInfo(message));
        try
        {
            // Some mods read their data before the first Update with the final mod list.
            var init = GameAccess.FindType("ModManager")?.GetMethod("WrapModInitHooks", Type.EmptyTypes);
            if (init?.IsStatic != true) throw new MissingMethodException("ModManager.WrapModInitHooks");
            _beforeModInit = () =>
            {
                try { ObservePatches(); }
                catch (Exception error) { Logger.LogWarning("Could not start mod patches: " + error.GetBaseException().Message); }
            };
            _modInitHook = new Harmony("rwcompanion.patchinit");
            _modInitHook.Patch(init, prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeModInit)));
        }
        catch (Exception error)
        {
            Logger.LogWarning("Early mod patches unavailable: " + error.GetBaseException().Message);
        }
    }

    private static void BeforeModInit() => _beforeModInit?.Invoke();

    private object[] ObservePatches()
    {
        var activeMods = GameAccess.Items(GameAccess.Get(GameAccess.FindType("ModManager"), "ActiveMods")).ToArray();
        _enabledMods = activeMods.Select(mod => GameAccess.Text(mod, "id")).ToArray();
        if (_enabledMods.Contains("rwcompanion", StringComparer.OrdinalIgnoreCase))
            _modPatches ??= new ModPatchRuntime(message => Logger.LogWarning(message), message => Logger.LogInfo(message));
        _modPatches?.Observe(_enabledMods);
        return activeMods;
    }

    private int LoadedPatches() => _modPatches?.Report?.Patches.Count(patch => patch.State == "active"
        || patch.State == "skipped" && patch.Reason == ModPatchStatus.WaitingForPeers) ?? 0;

    public void OnDisable()
    {
        _beforeModInit = null;
        _modInitHook?.UnpatchSelf();
        _modInitHook = null;
        _modPatches?.Dispose();
        _modPatches = null;
        SaveSyncHook.Uninstall();
        LocalSaveHook.Uninstall();
        _performance.Reset();
        _teleport?.Cancel();
        _teleport = null;
        _hostControl?.Dispose();
        _activeModInventory?.Dispose();
        _activeModInventory = null;
        _meadowLogs.Dispose();
        _logBridge.Stop();
        _transport.Stop();
        TeleportOperation.Log = null;
    }

    public void Update()
    {
        try
        {
            if (Time.unscaledTime >= _nextSample)
            {
                var activeMods = ObservePatches();
                _activeModInventory?.Observe(activeMods);
            }
            if (!_enabledMods.Contains("rwcompanion", StringComparer.OrdinalIgnoreCase))
            {
                _hostControl?.Suspend();
                _teleport?.Cancel();
                _teleport = null;
                _game = null;
                _readGamePaused = null;
                _gameplayId = "";
                _performance.Reset();
                _logBridge.PublishLobby(new());
                return;
            }
            CompanionAutostart.TryStart(message => Logger.LogInfo(message));
            try
            {
                UpdateLogStreaming();
                _reportedLogStreamingFailure = false;
            }
            catch (Exception exception)
            {
                if (!_reportedLogStreamingFailure) Logger.LogWarning("Log streaming update failed: " + exception.Message);
                _reportedLogStreamingFailure = true;
                _logBridge.PublishLobby(new());
            }
            _rainWorldType ??= GameAccess.FindType("RainWorld");
            _gameType ??= GameAccess.FindType("RainWorldGame");
            if (_rainWorldType == null || _gameType == null) return;
            if (_world == null) _world = UnityEngine.Object.FindObjectOfType(_rainWorldType);
            var loop = GameAccess.Get(GameAccess.Get(_world, "processManager"), "currentMainLoop");
            try { _titleLabel.Update(loop, ProtocolInfo.ModVersion, LoadedPatches()); }
            catch (Exception exception)
            {
                if (!_reportedTitleLabelFailure) Logger.LogWarning("Title screen label failed: " + exception.GetBaseException().Message);
                _reportedTitleLabelFailure = true;
            }
            var game = loop != null && _gameType.IsInstanceOfType(loop) ? loop : null;
            if (!ReferenceEquals(game, _game))
            {
                _game = game;
                _gameplayId = game == null ? "" : Guid.NewGuid().ToString("N");
                _readGamePaused = CreatePauseReader(game);
            }
            bool paused = _readGamePaused?.Invoke() ?? GameAccess.Get(game, "GamePaused") is true;
            _performance.Observe(_gameplayId, game != null && !paused && Time.timeScale > 0, Time.unscaledDeltaTime);
            TeleportOperation.Observe(game);
            if (_teleport?.Update(game) is { } result) { _commandResult = result; _teleport = null; }
            if (_transport.TakeCommand() is { } command && command.Id != _lastCommandId)
            {
                _lastCommandId = command.Id;
                Logger.LogInfo("Live command " + command.Id + " action=" + (command.Recover ? "recover" : command.TeleportAll ? "teleport-all" : command.AllowHostControl.HasValue ? "host-control" : "teleport")
                    + " player=" + command.PlayerId + " destination=" + command.Region + "/" + command.RoomId);
                try
                {
                    if (command.SessionId != _session || command.ExpiresUtcTicks < DateTime.UtcNow.Ticks)
                        throw new InvalidOperationException("The teleport request expired or gameplay changed.");
                    if (command.AllowHostControl is { } allowed)
                    {
                        _allowHostControl!.Value = allowed;
                        Config.Save();
                        _commandResult = new() { Id = command.Id, Success = true, Message = allowed ? "Host control allowed." : "Host control disabled." };
                    }
                    else
                    {
                        if (_teleport != null || _hostControl?.Busy == true) throw new InvalidOperationException("A teleport is already in progress.");
                        if (game == null || command.GameplayId != _gameplayId) throw new InvalidOperationException("Gameplay changed before teleport started.");
                        if (!command.Recover && (!ValidIdentifier(command.RoomId, 100) || !ValidIdentifier(command.Region, 20)))
                            throw new InvalidOperationException("Invalid teleport destination.");
                        if (command.Recover && (command.TeleportAll || MeadowPlayers.IsOnline && MeadowPlayers.FindLocal(command.PlayerId) == null))
                            throw new InvalidOperationException("Recovery is available for your local player only.");
                        if (command.TeleportAll) _hostControl!.RequestAll(command);
                        else if (MeadowPlayers.IsOnline && MeadowPlayers.FindLocal(command.PlayerId) == null) _hostControl!.Request(command);
                        else _teleport = new TeleportOperation(command, game);
                    }
                }
                catch (Exception exception)
                {
                    _commandResult = new() { Id = command.Id, Message = exception.GetBaseException().Message };
                    Logger.LogWarning("Live command " + command.Id + " rejected: " + _commandResult.Message);
                }
            }
            if (_hostControl?.Update(game, _gameplayId, _allowHostControl?.Value == true, _teleport != null) is { } hostResult)
                _commandResult = hostResult;
            if (Time.unscaledTime < _nextSample) return;
            _nextSample = Time.unscaledTime + 0.2f;
            var session = GameAccess.Get(game, "session");
            var modInventory = _activeModInventory?.Capture() ?? new(Array.Empty<LiveModInfo>(), false);
            var players = MeadowPlayers.Read() ?? (game == null ? Array.Empty<LivePlayer>() : ReadPlayers(game));
            var snapshot = new LiveSnapshot
            {
                SessionId = _session,
                GameplayId = _gameplayId,
                CommandVersion = 1,
                CommandResult = _commandResult,
                IsOnline = MeadowPlayers.IsOnline,
                IsHost = MeadowPlayers.IsHost,
                SupportsTeleportAll = true,
                SupportsRecovery = true,
                TeleportAllUnavailableReason = _hostControl?.AllUnavailableReason() ?? "Host control is unavailable.",
                HostActionText = _hostControl?.LastAction ?? "",
                AllowHostControl = _allowHostControl?.Value == true,
                GameVersion = GameAccess.Text(_rainWorldType, "GAME_VERSION_STRING"),
                GameInstallPath = Path.GetDirectoryName(Application.dataPath) ?? "",
                State = game == null ? "menu" : paused ? "paused" : "gameplay",
                Campaign = GameAccess.EnumValue(GameAccess.Get(session, "saveStateNumber")),
                Timeline = GameAccess.EnumValue(GameAccess.Get(game, "TimelinePoint")),
                EnabledExpansions = _enabledMods.Where(id => id is "moreslugcats" or "watcher").ToArray(),
                ActiveMods = modInventory.Mods,
                ActiveModsTruncated = modInventory.Truncated,
                ModPatches = _modPatches?.Report,
                Players = players,
                Meadow = _meadowLogs.CaptureTelemetry(players),
                Trace = ReadTrace(loop, game, session)
            };
            VisitedRooms.Read(session, snapshot);
            _hostControl?.Describe(snapshot.Players);
            _transport.Publish(snapshot);
            _reportedFailure = false;
        }
        catch (Exception exception)
        {
            _performance.Reset();
            if (!_reportedFailure) Logger.LogWarning("Live data sampling failed: " + exception.Message);
            _reportedFailure = true;
            var modInventory = _activeModInventory?.Capture() ?? new(Array.Empty<LiveModInfo>(), false);
            _transport.Publish(new LiveSnapshot
            {
                SessionId = _session,
                CommandVersion = 1,
                GameVersion = GameAccess.Text(_rainWorldType, "GAME_VERSION_STRING"),
                GameInstallPath = Path.GetDirectoryName(Application.dataPath) ?? "",
                ActiveMods = modInventory.Mods,
                ActiveModsTruncated = modInventory.Truncated,
                ModPatches = _modPatches?.Report,
                State = "unavailable"
            });
        }
    }

    private void UpdateLogStreaming()
    {
        var advertisement = _logBridge.Advertisement;
        _meadowLogs.SetLocalAdvertisement(advertisement.Available, advertisement.CaptureActive,
            advertisement.CapturePaused, advertisement.DeepTraceEnabled, advertisement.CaptureId, advertisement.CaptureToken,
            ProtocolInfo.LogStreamingVersion, advertisement.DeepTracePeerIds);
        _meadowLogs.Update();
        while (_meadowLogs.TryReceive(out var packet) && packet != null)
            _logBridge.PublishReceived(new() { PeerSteamId = packet.SenderSteamId, Payload = packet.Payload });

        var local = _meadowLogs.Peers.FirstOrDefault(peer => peer.IsLocal);
        _logBridge.PublishLobby(new()
        {
            IsConnected = _meadowLogs.IsSteamLobby && _meadowLogs.CurrentLobbyId.Length > 0,
            IsSteam = _meadowLogs.IsSteamLobby,
            LobbyId = _meadowLogs.CurrentLobbyId,
            LocalSteamId = local?.SteamId ?? "",
            LocalDisplayName = local?.DisplayName ?? "",
            LocalIsHost = local?.IsHost == true,
            Peers = _meadowLogs.Peers.Where(peer => !peer.IsLocal).Select(peer => new LogLobbyPeer
            {
                SteamId = peer.SteamId,
                DisplayName = peer.DisplayName,
                IsHost = peer.IsHost,
                SupportsLogStreaming = peer.SupportsLogStreaming
                    && peer.ProtocolVersion == ProtocolInfo.LogStreamingVersion,
                ProtocolVersion = peer.ProtocolVersion,
                ReceiverAvailable = peer.Available,
                CaptureActive = peer.CaptureActive,
                CapturePaused = peer.CapturePaused,
                DeepTraceEnabled = peer.DeepTraceEnabled,
                CaptureId = peer.CaptureId,
                CaptureToken = peer.CaptureToken,
                LastSeenUtcTicks = peer.LastSeenUtc == DateTime.MinValue ? 0 : peer.LastSeenUtc.Ticks
            }).ToArray()
        });

        var retry = new List<LogRelayPacket>();
        foreach (var packet in _logBridge.TakeOutgoing())
            if (!_meadowLogs.TrySend(packet.PeerSteamId, packet.Payload)) retry.Add(packet);
        _logBridge.RetryOutgoing(retry);
    }

    private static bool ValidIdentifier(string? value, int maximum) => !string.IsNullOrWhiteSpace(value)
        && value!.Length <= maximum && value.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static Func<bool>? CreatePauseReader(object? game)
    {
        var getter = game?.GetType().GetProperty("GamePaused", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetGetMethod(true);
        return getter is null ? null : Delegate.CreateDelegate(typeof(Func<bool>), game, getter, false) as Func<bool>;
    }

    private static LivePlayer[] ReadPlayers(object game)
    {
        var meadow = MeadowPlayers.Read();
        if (meadow != null) return meadow;
        var options = GameAccess.Get(GameAccess.Get(game, "rainWorld"), "options");
        var playerOptions = GameAccess.Items(GameAccess.Get(options, "jollyPlayerOptionsArray")).ToArray();
        return GameAccess.Items(GameAccess.Get(game, "Players")).Select((creature, index) =>
        {
            int number = GameAccess.Get(GameAccess.Get(creature, "state"), "playerNumber") is int playerNumber ? playerNumber : index;
            string name = number >= 0 && number < playerOptions.Length ? GameAccess.Text(playerOptions[number], "customPlayerName") : "";
            return FromCreature(creature, "local:" + number, string.IsNullOrWhiteSpace(name) ? "Player " + (number + 1) : name, true);
        }).ToArray();
    }

    internal static LivePlayer FromCreature(object? creature, string id, string name, bool local)
    {
        string? room = GameAccess.Get(GameAccess.Get(creature, "Room"), "name") as string;
        string? region = GameAccess.Get(GameAccess.Get(GameAccess.Get(creature, "world"), "region"), "name") as string;
        return new LivePlayer
        {
            Id = id,
            Name = name,
            IsLocal = local,
            RoomId = room,
            Region = region ?? (room?.Contains("_") == true ? room.Substring(0, room.IndexOf('_')) : null),
            Dead = GameAccess.Get(GameAccess.Get(creature, "state"), "dead") as bool?,
            Trace = ReadPlayerTrace(creature, local)
        };
    }

    private LiveTrace ReadTrace(object? loop, object? game, object? session)
    {
        object? saveState = GameAccess.Get(session, "saveState");
        object? persistent = GameAccess.Get(saveState, "deathPersistentSaveData");
        object? rain = GameAccess.Get(GameAccess.Get(game, "world"), "rainCycle");
        return new()
        {
            Process = loop?.GetType().Name ?? "None",
            Frame = Time.frameCount,
            UnscaledDeltaSeconds = Time.unscaledDeltaTime,
            TimeScale = Time.timeScale,
            IsFocused = Application.isFocused,
            ManagedMemoryBytes = GC.GetTotalMemory(false),
            Performance = _performance.Latest,
            Cycle = Integer(saveState, "cycleNumber"),
            Karma = Integer(persistent, "karma"),
            KarmaCap = Integer(persistent, "karmaCap"),
            RainTimer = Integer(rain, "timer"),
            RainCycleLength = Integer(rain, "cycleLength")
        };
    }

    private static LivePlayerTrace ReadPlayerTrace(object? creature, bool includeExactState)
    {
        object? realized = GameAccess.Get(creature, "realizedCreature");
        if (realized is null && GameAccess.Get(creature, "firstChunk") is not null) realized = creature;
        object? abstractCreature = GameAccess.Get(realized, "abstractCreature") ?? creature;
        object? coordinate = GameAccess.Get(abstractCreature, "pos");
        var trace = new LivePlayerTrace
        {
            Realized = realized is not null,
            SlatedForDeletion = GameAccess.Get(creature, "slatedForDeletion") is true
                || GameAccess.Get(realized, "slatedForDeletion") is true,
            InShortcut = GameAccess.Get(realized, "inShortcut") is true
                || GameAccess.Get(realized, "enteringShortCut") is not null,
            AbstractNode = Integer(coordinate, "abstractNode")
        };
        if (!includeExactState) return trace;

        object? chunk = GameAccess.Get(realized, "firstChunk");
        object? position = GameAccess.Get(chunk, "pos");
        object? velocity = GameAccess.Get(chunk, "vel");
        object? input = GameAccess.Items(GameAccess.Get(realized, "input")).FirstOrDefault();
        trace.PositionX = Number(position, "x");
        trace.PositionY = Number(position, "y");
        trace.VelocityX = Number(velocity, "x");
        trace.VelocityY = Number(velocity, "y");
        trace.AbstractX = Integer(coordinate, "x");
        trace.AbstractY = Integer(coordinate, "y");
        trace.Stun = Integer(realized, "stun");
        trace.AirInLungs = Number(realized, "airInLungs");
        trace.FoodInStomach = Integer(realized, "FoodInStomach");
        trace.Input = input is null ? null : new()
        {
            X = Integer(input, "x") ?? 0,
            Y = Integer(input, "y") ?? 0,
            Jump = GameAccess.Get(input, "jmp") is true,
            Throw = GameAccess.Get(input, "thrw") is true,
            Pickup = GameAccess.Get(input, "pckp") is true,
            Map = GameAccess.Get(input, "mp") is true
        };
        return trace;
    }

    private static int? Integer(object? target, string name) => GameAccess.Get(target, name) switch
    {
        byte value => value,
        sbyte value => value,
        short value => value,
        ushort value => value,
        int value => value,
        uint value when value <= int.MaxValue => (int)value,
        long value when value is >= int.MinValue and <= int.MaxValue => (int)value,
        _ => null
    };

    private static float? Number(object? target, string name) => GameAccess.Get(target, name) switch
    {
        float value when !float.IsNaN(value) && !float.IsInfinity(value) => value,
        double value when !double.IsNaN(value) && !double.IsInfinity(value)
            && value is >= float.MinValue and <= float.MaxValue => (float)value,
        int value => value,
        _ => null
    };
}
