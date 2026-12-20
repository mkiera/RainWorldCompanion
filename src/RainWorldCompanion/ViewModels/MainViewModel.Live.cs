using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using RainWorldCompanion.Core.CompanionMods;
using RainWorldCompanion.Core.Live;
using RainWorldCompanion.Core.Mods;
using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.Core.Telemetry;
using RainWorldCompanion.Core.Updates;
using RainWorldCompanion.LiveProtocol;
using RainWorldCompanion.Views;

namespace RainWorldCompanion.ViewModels;

public sealed partial class MainViewModel
{
    public LiveSessionViewModel Live { get; }
    private LiveConnectionServer? _liveServer;
    private LogBridgeServer? _logBridgeServer;
    private LogStreamingCoordinator? _logStreamingCoordinator;
    private LogStreamingController? _logStreamingController;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSavePageVisible))]
    [NotifyPropertyChangedFor(nameof(IsCurrentPageReady))]
    private bool isLivePageVisible;
    public bool IsSavePageVisible => !IsLivePageVisible;
    public bool IsCurrentPageReady => IsGameRunning == IsLivePageVisible;

    partial void OnIsGameRunningChanged(bool value) => IsLivePageVisible = value;
    private DeveloperWindow? _developerWindow;

    [RelayCommand]
    public void OpenDeveloperWindow()
    {
        if (_developerWindow is not null)
        {
            if (_developerWindow.WindowState == WindowState.Minimized) _developerWindow.WindowState = WindowState.Normal;
            _developerWindow.Activate();
            return;
        }
        var logView = _logStreamingController is null
            ? new LogStreamingViewModel()
            : new LogStreamingViewModel(_logStreamingController);
        var view = new DeveloperViewModel(Live.MapView, logView);
        _developerWindow = new DeveloperWindow(view, () => view.Refresh(_liveServer?.CaptureDiagnostics(), Live,
            new Dictionary<string, string>
            {
                ["App version"] = _appVersion, ["Game running"] = IsGameRunning.ToString(),
                ["Configured game installation"] = _settings.GameInstallPath ?? "Unset",
                ["Update channel"] = _settings.UpdateChannel,
                ["Mod patch update"] = _patchUpdateStatus,
                ["Update deferred"] = _modUpdateDeferred.ToString(),
                ["Install requested"] = (_settings.CompanionModInstallRequestedPath is not null).ToString(),
                ["Next update check (UTC)"] = _nextModUpdate.ToString("O")
            }, DateTimeOffset.UtcNow));
        _developerWindow.Closed += (_, _) => _developerWindow = null;
        _developerWindow.Show();
    }
    private DispatcherTimer? _liveTimer;
    private readonly HttpClient _modHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private bool _livePolling;
    private DateTimeOffset _nextModUpdate;
    private string _patchUpdateStatus = "Not checked";
    private readonly PatchCounts _patchCounts = new();
    private string[] _checkedPatchMods = [];
    private bool _checkingPatches;
    private DateTimeOffset _nextPatchCheck;
    [ObservableProperty] private ModPatchReport? patchReport;
    [ObservableProperty] private PatchDefinition[] knownPatches = KnownPatchList.Read();
    private DateTimeOffset _nextModSetupAttempt;
    private bool _modUpdateDeferred;
    private bool _modRemovalDeferred;
    private string? _observedModPath;
    private string? _observedModChannel;

    private void StartLiveFeatures()
    {
        LogBridgeEndpoint? logEndpoint = null;
        try
        {
            _logStreamingCoordinator = new(new()
            {
                AppVersion = _appVersion,
                GameInstallPath = () => _settings.GameInstallPath,
                DestinationRoot = LogStreamingDestinationRoot()
            });
            _logStreamingCoordinator.SetAutomaticDeepTraceEnabled(_settings.AutomaticDeepTraceEnabled);
            _logStreamingController = new(_logStreamingCoordinator,
                path => PersistSettingAsync(settings => settings.LogStreamingDestinationPath = path),
                enabled => PersistSettingAsync(settings => settings.AutomaticDeepTraceEnabled = enabled));
            _logBridgeServer = new(_logStreamingCoordinator.Exchange, () => _settings.GameInstallPath);
            logEndpoint = _logBridgeServer.Start();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException or ArgumentException)
        {
            _logBridgeServer?.Dispose();
            _logBridgeServer = null;
            _logStreamingCoordinator = null;
            _logStreamingController = null;
            Live.OperationText = "Log streaming could not start: " + error.Message;
        }
        try
        {
            _liveServer = new LiveConnectionServer(gameInstallPath: () => _settings.GameInstallPath)
            {
                AutoSyncSlots = () => _autoSync?.EnabledSlots() ?? Array.Empty<int>(),
                SaveSyncHandler = SyncSlotForGame,
            };
            _liveServer.Changed += OnLiveConnectionChanged;
            _liveServer.Start(logEndpoint);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            if (_liveServer is not null)
            {
                _liveServer.Changed -= OnLiveConnectionChanged;
                _liveServer.Dispose();
                _liveServer = null;
            }
            _logStreamingCoordinator?.Shutdown();
            _logBridgeServer?.Dispose();
            _logBridgeServer = null;
            _logStreamingCoordinator = null;
            _logStreamingController = null;
            Live.OperationText = "The live connection could not start: " + error.Message;
        }
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _liveTimer.Tick += OnLiveTimerTick;
        _liveTimer.Start();
        _ = PollLiveFeaturesAsync();
    }

    private void StopLiveFeatures()
    {
        Live.MapView.PropertyChanged -= OnLiveMapPreferenceChanged;
        if (_liveTimer is not null)
        {
            _liveTimer.Stop();
            _liveTimer.Tick -= OnLiveTimerTick;
        }
        if (_liveServer is not null)
        {
            _liveServer.Changed -= OnLiveConnectionChanged;
            _liveServer.Dispose();
        }
        _logStreamingCoordinator?.Shutdown();
        _logBridgeServer?.Dispose();
        _logBridgeServer = null;
        _logStreamingCoordinator = null;
        _logStreamingController = null;
        _developerWindow?.Close();
        _modHttp.Dispose();
    }

    private void OnLiveConnectionChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || _shutdown.IsCancellationRequested) return;
        dispatcher.BeginInvoke(() =>
        {
            if (!_shutdown.IsCancellationRequested) AdoptLiveConnection();
        });
    }

    private void AdoptLiveConnection()
    {
        LiveConnectionStatus status = _liveServer?.Status ?? LiveConnectionStatus.Waiting;
        LiveSnapshot? snapshot = _liveServer?.Snapshot;
        TryRecordLiveDiagnostic(() => _logStreamingCoordinator?.ObserveLiveSnapshot(
            status == LiveConnectionStatus.Connected ? snapshot : null));
        Live.AdoptConnection(status, snapshot, IsGameRunning);
        var current = status == LiveConnectionStatus.Connected ? snapshot?.ModPatches : null;
        if (!SamePatchReport(PatchReport, current))
        {
            if (current != null) KnownPatches = KnownPatchList.Update(KnownPatches, snapshot!);
            PatchReport = current;
        }
        if (current is { } report && EnabledReporter is { } reporter && report.Patches.Any(p => p.State == "active" && p.Definition.Number > 0))
        {
            if (!Guid.TryParseExact(_settings.PatchCountSeed, "N", out var seed) || seed == Guid.Empty)
            {
                seed = Guid.NewGuid();
                PersistSetting(s => s.PatchCountSeed = seed.ToString("N"));
            }
            foreach (var payload in _patchCounts.Observe(report, seed))
                _ = reporter.SendPatchAsync(payload, _shutdown.Token);
        }
        Live.AdoptLogStreaming(_logStreamingCoordinator?.Snapshot());
    }

    private static bool SamePatchReport(ModPatchReport? previous, ModPatchReport? current) =>
        ReferenceEquals(previous, current) || previous != null && current != null &&
        previous.PackRevision == current.PackRevision && previous.Problem == current.Problem &&
        previous.Patches.Length == current.Patches.Length && previous.Patches.Zip(current.Patches).All(pair =>
            pair.First.PackRevision == pair.Second.PackRevision && pair.First.Definition.Id == pair.Second.Definition.Id &&
            pair.First.Definition.Revision == pair.Second.Definition.Revision && pair.First.State == pair.Second.State &&
            pair.First.Reason == pair.Second.Reason);

    private string LogStreamingDestinationRoot() => string.IsNullOrWhiteSpace(_settings.LogStreamingDestinationPath)
        ? Path.Combine(RainWorldCompanion.Core.System.DownloadsFolder.GetPath(), "Rain World streamed logs")
        : _settings.LogStreamingDestinationPath;

    private Task<LiveCommandResult> TeleportLivePlayerAsync(
        string gameplayId,
        string playerId,
        string roomId,
        string region)
    {
        LivePlayer? player = _liveServer?.Snapshot?.Players.FirstOrDefault(candidate => candidate.Id == playerId);
        string action = player?.IsLocal == true || player is null && playerId.StartsWith("local:", StringComparison.Ordinal)
            ? "teleport-self"
            : "teleport-player";
        return RecordLiveActionAsync(
            () => _liveServer?.TeleportAsync(gameplayId, playerId, roomId, region) ?? ClosedLiveConnection(),
            RecordLiveAction,
            action,
            playerId,
            roomId,
            region);
    }

    private Task<LiveCommandResult> SetLiveHostControlAsync(bool enabled) => RecordLiveActionAsync(
        () => _liveServer?.SetHostControlAsync(enabled) ?? ClosedLiveConnection(),
        RecordLiveAction,
        enabled ? "enable-host-control" : "disable-host-control",
        null,
        null,
        null);

    private Task<LiveCommandResult> TeleportAllLivePlayersAsync(string gameplayId, string roomId, string region) =>
        RecordLiveActionAsync(
            () => _liveServer?.TeleportAllAsync(gameplayId, roomId, region) ?? ClosedLiveConnection(),
            RecordLiveAction,
            "teleport-all",
            null,
            roomId,
            region);

    private Task<LiveCommandResult> RecoverLivePlayerAsync(string gameplayId, string playerId)
    {
        LivePlayer? player = _liveServer?.Snapshot?.Players.FirstOrDefault(candidate => candidate.Id == playerId);
        return RecordLiveActionAsync(
            () => _liveServer?.RecoverAsync(gameplayId, playerId) ?? ClosedLiveConnection(),
            RecordLiveAction,
            "recover",
            playerId,
            player?.RoomId,
            player?.Region);
    }

    private void RecordLiveAction(
        string phase,
        string action,
        string? playerId,
        string? roomId,
        string? region,
        bool? success,
        string? message) => TryRecordLiveDiagnostic(() => _logStreamingCoordinator?.RecordCompanionAction(
            phase, action, playerId, roomId, region, success, message));

    internal static async Task<LiveCommandResult> RecordLiveActionAsync(
        Func<Task<LiveCommandResult>> operation,
        Action<string, string, string?, string?, string?, bool?, string?> record,
        string action,
        string? playerId,
        string? roomId,
        string? region)
    {
        TryRecordLiveDiagnostic(() => record("requested", action, playerId, roomId, region, null, null));
        try
        {
            LiveCommandResult result = await operation();
            TryRecordLiveDiagnostic(() => record(result.Success ? "completed" : "failed", action,
                playerId, roomId, region, result.Success, result.Message));
            return result;
        }
        catch (Exception error)
        {
            TryRecordLiveDiagnostic(() => record("failed", action, playerId, roomId, region, false, error.Message));
            throw;
        }
    }

    private static Task<LiveCommandResult> ClosedLiveConnection() => Task.FromResult(new LiveCommandResult
    {
        Message = "The live connection is closed."
    });

    private static void TryRecordLiveDiagnostic(Action record)
    {
        try { record(); }
        catch (Exception) { }
    }

    [ObservableProperty]
    private bool startWithGame = true;

    private bool _adoptingStartWithGame;

    private void AdoptStartWithGame()
    {
        _adoptingStartWithGame = true;
        StartWithGame = _settings.StartWithGame;
        _adoptingStartWithGame = false;
        WriteGameAutostart();
    }

    partial void OnStartWithGameChanged(bool value)
    {
        if (_adoptingStartWithGame) return;
        PersistSetting(settings => settings.StartWithGame = value);
        WriteGameAutostart();
    }

    // Written on every start as well, so the path follows a copy that moved.
    private void WriteGameAutostart()
    {
        try
        {
            GameAutostart.Write(ProtocolInfo.DiscoveryDirectory, StartWithGame, Environment.ProcessPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Live.OperationText = "The start with Rain World setting could not be saved: " + error.Message;
        }
    }

    private void OnLiveMapPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LiveMapViewModel.SpoilerMode))
            PersistSetting(settings => settings.LiveMapSpoilerMode = Live.MapView.SpoilerMode);
    }

    [RelayCommand]
    private void OpenLiveFeatures()
    {
        IsLivePageVisible = true;
    }

    [RelayCommand]
    private void OpenSaves()
    {
        IsLivePageVisible = false;
    }

    private async void OnLiveTimerTick(object? sender, EventArgs args) => await PollLiveFeaturesAsync();

    private async Task PollLiveFeaturesAsync()
    {
        if (_livePolling || Live.IsWorking || _shutdown.IsCancellationRequested) return;
        _livePolling = true;
        try
        {
            var path = _settings.GameInstallPath;
            var savePath = _settings.GameSavePath;
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                Live.AdoptSetup(false, false, null, "Choose the Rain World installation in Settings to install Companion Game Hook.");
                AdoptLiveConnection();
                return;
            }
            if (_observedModPath != path || _observedModChannel != _settings.UpdateChannel)
            {
                _observedModPath = path;
                _observedModChannel = _settings.UpdateChannel;
                _nextModUpdate = DateTimeOffset.MinValue;
                _nextPatchCheck = DateTimeOffset.MinValue;
                _nextModSetupAttempt = DateTimeOffset.MinValue;
                _modUpdateDeferred = false;
                _modRemovalDeferred = false;
            }
            var manager = new CompanionModManager(path, () => _gameDetector.IsGameRunning(out _));
            var (status, enabled) = await Task.Run(() =>
            {
                manager.Recover();
                var options = OptionsFile.Read(savePath);
                return (manager.Inspect(options.Read && options.EnabledModIds.Contains("rwcompanion", StringComparer.OrdinalIgnoreCase),
                    _appVersion, ProtocolInfo.Version), options.EnabledModIds);
            }, _shutdown.Token);
            if (_shutdown.IsCancellationRequested || path != _settings.GameInstallPath) return;
            Live.AdoptSetup(status.Installed, status.Ready, status.Version, status.Problem ?? "Companion Game Hook is installed and enabled.");
            AdoptLiveConnection();
            if (IsBusy || IsDialogOpen) return;
            if (status.Ready && _settings.CompanionGameHookAutomaticSetup && !_checkingPatches &&
                (DateTimeOffset.UtcNow >= _nextPatchCheck || !_checkedPatchMods.SequenceEqual(enabled, StringComparer.OrdinalIgnoreCase)))
            {
                _nextPatchCheck = DateTimeOffset.UtcNow.AddHours(6);
                _checkedPatchMods = enabled.ToArray();
                _ = CheckPatchPackAsync(_checkedPatchMods, _shutdown.Token);
            }
            var setupAction = CompanionModSetupPolicy.Decide(_settings.CompanionGameHookAutomaticSetup, status);
            if (setupAction == CompanionModSetupAction.Remove)
            {
                if (!_modRemovalDeferred || !IsGameRunning)
                    await RemoveCompanionModAsync(manager);
            }
            else if (!_settings.CompanionGameHookAutomaticSetup)
            {
                _modRemovalDeferred = false;
                Live.AdoptSetup(false, false, null, "Companion Game Hook is disabled in Settings.");
            }
            else if (_settings.CompanionModInstallRequestedPath == path)
            {
                if (!IsGameRunning)
                {
                    _nextModSetupAttempt = DateTimeOffset.UtcNow.AddHours(6);
                    await InstallCompanionModAsync();
                }
            }
            else if (setupAction == CompanionModSetupAction.InstallOrRepair)
            {
                if (DateTimeOffset.UtcNow >= _nextModSetupAttempt)
                {
                    _nextModSetupAttempt = DateTimeOffset.UtcNow.AddHours(6);
                    await InstallCompanionModAsync();
                }
            }
            else if (status.Installed && (_modUpdateDeferred ? !IsGameRunning : DateTimeOffset.UtcNow >= _nextModUpdate))
            {
                _nextModUpdate = DateTimeOffset.UtcNow.AddHours(6);
                await ManageCompanionModAsync(manager, status.Version, false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsCompanionModFailure(error))
        {
            Live.OperationText = "Companion Game Hook check failed: " + error.Message;
        }
        finally { _livePolling = false; }
    }

    private async Task CheckPatchPackAsync(string[] enabled, CancellationToken cancellationToken)
    {
        _checkingPatches = true;
        try
        {
            _patchUpdateStatus = await Task.Run(async () =>
            {
                if (PatchPackInstallation.Key() is not { } key) return "Bundled patches only";
                var updater = new PatchPackUpdater(_modHttp, key, PatchPackInstallation.Folder, PatchPackInstallation.Open);
                int staged = await updater.CheckAsync(enabled, cancellationToken);
                return staged switch
                {
                    0 => "No new patch downloads",
                    1 => "One mod update ready for next launch",
                    _ => $"Updates for {staged} mods ready for next launch"
                };
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            _patchUpdateStatus = "Patch update failed. " + error.GetBaseException().Message;
        }
        finally { _checkingPatches = false; }
    }

    private async Task InstallCompanionModAsync()
    {
        if (Live.IsWorking || IsBusy) return;
        var path = _settings.GameInstallPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) || _modSync is null)
        {
            Live.OperationText = "Choose the game installation, save folder, and backup folder in Settings first.";
            return;
        }
        _settings.CompanionGameHookAutomaticSetup = true;
        _settings.CompanionModInstallRequestedPath = path;
        var running = await Task.Run(() => _gameDetector.IsGameRunning(out _), _shutdown.Token);
        if (running)
        {
            PersistSetting(_ => { });
            Live.OperationText = "Installation is queued. Close Rain World and Companion will install and enable Companion Game Hook.";
            return;
        }
        await ManageCompanionModAsync(new CompanionModManager(path, () => _gameDetector.IsGameRunning(out _)), null, true);
    }

    private async Task RemoveCompanionModAsync(CompanionModManager manager)
    {
        if (Live.IsWorking || IsBusy) return;
        if (IsGameRunning)
        {
            _modRemovalDeferred = true;
            Live.OperationText = "Companion Game Hook will be disabled and removed after Rain World closes.";
            return;
        }
        var sync = _modSync;
        if (sync is null)
        {
            Live.OperationText = "Choose the game installation, save folder, and backup folder in Settings before removing Companion Game Hook.";
            return;
        }
        _modRemovalDeferred = false;
        Live.IsWorking = true;
        BeginBusy("Companion Game Hook", "Disabling and removing Companion Game Hook…");
        try
        {
            var disabled = await Task.Run(() =>
            {
                var plan = sync.BuildPlan(null);
                var row = plan.Rows.FirstOrDefault(row => row.Id.Equals("rwcompanion", StringComparison.OrdinalIgnoreCase));
                if (row is null || !row.IsOn) return null;
                row.Wanted = false;
                return sync.Apply(plan, "Before disabling Companion Game Hook");
            }, _shutdown.Token);
            if (disabled?.Problem is { } problem)
            {
                Live.OperationText = "Companion Game Hook could not be disabled: " + problem;
                return;
            }
            var result = await manager.UninstallAsync(_shutdown.Token);
            if (result.Outcome == CompanionModRemovalOutcome.Deferred)
            {
                _modRemovalDeferred = true;
                Live.OperationText = result.Problem ?? "Companion Game Hook will be removed after Rain World closes.";
                return;
            }
            if (result.Outcome == CompanionModRemovalOutcome.Failed)
            {
                Live.OperationText = "Companion Game Hook could not be removed: " + result.Problem;
                return;
            }
            Live.AdoptSetup(false, false, null, "Companion Game Hook is disabled in Settings.");
            Live.OperationText = "Companion Game Hook was disabled and removed.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Live.OperationText = "Companion Game Hook could not be removed: " + error.Message;
        }
        finally
        {
            Live.IsWorking = false;
            EndBusy();
        }
    }

    private async Task ManageCompanionModAsync(CompanionModManager manager, string? installedVersion, bool enable)
    {
        if (Live.IsWorking || IsBusy) return;
        Live.IsWorking = true;
        BeginBusy("Companion Game Hook", enable ? "Installing and enabling Companion Game Hook…" : "Checking for compatible mod updates…");
        var sync = _modSync;
        try
        {
            var existing = enable
                ? await Task.Run(() => manager.Inspect(true, _appVersion, ProtocolInfo.Version), _shutdown.Token)
                : null;
            if (existing?.Compatible == true) installedVersion = existing.Version;
            var channel = UpdateChannels.Parse(_settings.UpdateChannel);
            var source = await Task.Run(() => (ModUpdateSourceFactory ?? CreateModUpdateSource)(channel), _shutdown.Token);
            var result = await new CompanionModUpdater(source, manager).CheckAndInstallAsync(
                installedVersion, _appVersion, ProtocolInfo.Version, channel, _shutdown.Token);
            if (result?.Outcome == CompanionModInstallOutcome.Deferred)
            {
                _modUpdateDeferred = true;
                if (enable) PersistSetting(_ => { });
                Live.OperationText = result.Problem ?? "The mod update will install when Rain World closes.";
                return;
            }
            _modUpdateDeferred = false;
            if (enable) PersistSetting(settings => settings.CompanionModInstallRequestedPath = null);
            if (result is null && !(enable && existing?.Compatible == true))
            {
                Live.OperationText = enable ? "No compatible mod package is available in this build or update channel." : "Companion Game Hook is up to date.";
                return;
            }
            if (result?.Outcome == CompanionModInstallOutcome.Failed)
            {
                Live.OperationText = result.Problem ?? "The Companion Game Hook could not be installed.";
                return;
            }
            if (enable && sync is not null)
            {
                var applied = await Task.Run(() =>
                {
                    var plan = sync.BuildPlan(null);
                    var row = plan.Rows.Single(row => row.Id.Equals("rwcompanion", StringComparison.OrdinalIgnoreCase));
                    row.Wanted = true;
                    return sync.Apply(plan, "Before enabling Companion Game Hook");
                }, _shutdown.Token);
                Live.OperationText = applied.Problem ?? $"Companion Game Hook {result?.Version ?? existing?.Version} is installed and enabled. Start Rain World to connect.";
                if (applied.Problem is not null && _gameDetector.IsGameRunning(out _))
                    PersistSetting(settings => settings.CompanionModInstallRequestedPath = sync.GameInstallPath);
            }
            else Live.OperationText = $"Companion Game Hook updated to {result!.Version}.";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error)
        {
            // Cleared even for an unexpected error, or the 2-second poll retries it and stacks error boxes.
            if (enable) PersistSetting(settings => settings.CompanionModInstallRequestedPath = null);
            if (!IsCompanionModFailure(error)) throw;
            Live.OperationText = "Companion Game Hook installation failed: " + error.Message;
        }
        finally
        {
            Live.IsWorking = false;
            EndBusy();
        }
    }

    private static bool IsCompanionModFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        HttpRequestException or JsonException or InvalidOperationException or InvalidDataException or KeyNotFoundException or
        ArgumentException or TaskCanceledException;

    internal Func<UpdateChannel, ICompanionModUpdateSource>? ModUpdateSourceFactory { get; set; }

    private ICompanionModUpdateSource CreateModUpdateSource(UpdateChannel channel)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "CompanionMod");
        var release = JsonSerializer.Deserialize<CompanionModRelease>(File.ReadAllText(Path.Combine(folder, "release.json")), CompanionModManifest.JsonOptions)
            ?? throw new InvalidDataException("The bundled Companion Game Hook metadata is missing.");
        release = release with { PackageUrl = new Uri(Path.Combine(folder, "rwcompanion.zip")).AbsoluteUri, Channel = channel.ToStorageString() };
        var testSource = Environment.GetEnvironmentVariable("RWCOMPANION_MOD_UPDATE_MANIFEST");
#if DEBUG
        var testSourceFile = Path.Combine(folder, "update-source.txt");
        if (testSource is null && File.Exists(testSourceFile)) testSource = File.ReadAllText(testSourceFile).Trim();
#endif
        Uri? overrideUri = null;
        if (testSource is not null && (!Uri.TryCreate(testSource, UriKind.Absolute, out overrideUri) || !overrideUri.IsLoopback || overrideUri.Scheme != "http"))
            throw new InvalidDataException("The controlled mod update source must be an HTTP loopback address.");
        return new CompanionModUpdateSource(_modHttp,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RainWorldCompanion", "mod-updates"),
            selected => overrideUri ?? new Uri($"https://github.com/mkiera/RainWorldCompanion/releases/download/rwcompanion-{selected.ToStorageString()}/companion-releases.json"), [release]);
    }
}
