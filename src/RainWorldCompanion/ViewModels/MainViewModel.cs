using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Editing;
using RainWorldCompanion.Core.Library;
using RainWorldCompanion.Core.Mods;
using RainWorldCompanion.Core.Saves;
using RainWorldCompanion.Core.Saves.Models;
using RainWorldCompanion.Core.Settings;
using RainWorldCompanion.Core.System;
using RainWorldCompanion.Core.Telemetry;
using RainWorldCompanion.Core.Updates;
using RainWorldCompanion.LiveProtocol;
using RainWorldCompanion.Services;
using RainWorldCompanion.Theming;
using RainWorldCompanion.Views;

namespace RainWorldCompanion.ViewModels;

/// <summary>Every call that touches disk runs on a background thread.</summary>
public sealed partial class MainViewModel : ObservableObject, IBusyGuard
{
    private const string SteamGuidance =
        "Launch Rain World through Steam before you restart Steam.\n" +
        "If a Steam Cloud Conflict dialog appears, choose the option that keeps the local files (Upload to Steam Cloud).";

    private readonly SettingsStore _settingsStore;
    private readonly IGameProcessDetector _gameDetector;
    private readonly SlugcatIconProvider _icons;
    private readonly string _appVersion;
    private readonly DispatcherTimer _gameTimer;
    private readonly object _settingsSaveQueue = new();
    private Task _settingsSaveTail = Task.CompletedTask;

    /// <summary>
    /// Here rather than on UpdateViewModel, which owns no dispatcher so the tests can build one on
    /// any thread. First tick a few seconds after launch, then hourly while the window is open.
    /// </summary>
    private DispatcherTimer? _updateTimer;

    /// <summary>Cancelled by <see cref="Shutdown"/>, so nothing started before the window closed
    /// tries to write to the view model afterwards.</summary>
    private readonly CancellationTokenSource _shutdown = new();

    private AppSettings _settings;
    private BackupService? _backupService;
    private LiveSaveHistory? _liveHistory;

    /// <summary>Built beside the backup service, because it borrows that service's safety snapshot.</summary>
    private SlotCopyService? _copyService;
    private SlotAutoSync? _autoSync;

    /// <summary>Built beside the backup service too, for the same reason: a load takes a snapshot.</summary>
    private SaveLibrary? _library;

    private ModSyncService? _modSync;
    private ModConfigService? _modConfigs;
    private ModConfigSectionViewModel? _watchedConfigs;

    // One editor at a time: each holds a session over a whole slot file, so two would work from
    // bytes the other had already changed.
    private CampaignViewModel? _openEditor;

    // 1 while a poll is running. Interlocked because the poll's own continuation clears it on a
    // worker thread while the timer tick sets it on the dispatcher.
    private int _pollInFlight;

    // Set while one selection is being moved out of the way for the other. The detail panel is
    // rebuilt once, by the outer set, instead of once per property that changes on the way.
    private bool _movingSelection;

    // Kept here rather than read off the panel, which a reload leaves null: the list box writes
    // null into SelectedBackup as it empties, and reading the realm off a null panel is how a
    // refresh used to drop the user back to the local saves.
    private bool _showOnline;

    private IReadOnlyList<SlotMetadata> _liveSlotData = Array.Empty<SlotMetadata>();
    private long _liveSizeBytes;
    private int _liveFileCount;

    // Null means the folder holds no meadow.json, which is what a save folder without Rain Meadow
    // looks like, so the panel leaves the section out rather than reporting a missing file.
    private MeadowProfile? _liveMeadow;
    private IReadOnlyDictionary<string, MeadowProfile> _backupMeadow =
        new Dictionary<string, MeadowProfile>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mods on this machine. Null before the first refresh.</summary>
    private CurrentMods? _currentMods;
    private ModConfigSet? _liveConfigs;

    private RainMeadowPresence _meadow = RainMeadowPresence.Absent;

    // Cancels the background verify sweep when the list is rebuilt or the window closes.
    private CancellationTokenSource? _verifySweep;

    public MainViewModel(
        SettingsStore settingsStore,
        IGameProcessDetector gameDetector,
        SlugcatIconProvider icons,
        string appVersion)
    {
        _settingsStore = settingsStore;
        _gameDetector = gameDetector;
        _icons = icons;
        _appVersion = appVersion;
        AutoSyncSlots = Enumerable.Range(SaveSlotRef.MinSlot, SaveSlotRef.MaxSlot)
            .Select(slot => new SlotAutoSyncViewModel(slot, SetAutoSync))
            .ToList();
        Live = new LiveSessionViewModel(InstallCompanionModAsync,
            TeleportLivePlayerAsync,
            SetLiveHostControlAsync,
            TeleportAllLivePlayersAsync,
            RecoverLivePlayerAsync,
            () => Task.Run(() => _logStreamingCoordinator?.StopAll()));

        // Empty on purpose. This runs on the dispatcher inside App.OnStartup, and every way of
        // guessing a path from here touches disk. InitializeAsync loads the real settings.
        _settings = new AppSettings();

        _gameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _gameTimer.Tick += OnGameTimerTick;
    }

    /// <summary>
    /// Null until <see cref="AttachUpdates"/> is called. Leaving it out is a supported state: the
    /// tests build this view model without it and the banner never appears.
    /// </summary>
    [ObservableProperty]
    private UpdateViewModel? updates;

    private ITelemetryReporter? _telemetry;
    private ITelemetryReporter? EnabledReporter => _settings.TelemetryEnabled && TelemetryPing.Enabled ? _telemetry : null;

    public void AttachTelemetry(ITelemetryReporter telemetry) => _telemetry = telemetry;

    /// <summary>The first check waits a few seconds, so it never competes with the launch.</summary>
    public void AttachUpdates(UpdateViewModel updates)
    {
        Updates = updates;
        updates.Adopt(_settings);

        _updateTimer = new DispatcherTimer { Interval = UpdateCooldown.StartupDelay };
        _updateTimer.Tick += OnUpdateTimerTick;
        _updateTimer.Start();
    }

    private async void OnUpdateTimerTick(object? sender, EventArgs e)
    {
        // The first tick is the short startup delay. Every one after it is the hourly beat.
        if (_updateTimer is { } timer && timer.Interval != UpdateCooldown.Interval)
        {
            timer.Interval = UpdateCooldown.Interval;
        }

        if (Updates is not { } updates || !updates.IsAutomaticCheckDue())
        {
            return;
        }

        try
        {
            await updates.CheckAsync(userAsked: false, _shutdown.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Every path that writes a save file wraps itself in BeginBusy and EndBusy, so IsBusy covers
    /// all of them. An update ends the process, and a restore ended halfway through has already
    /// overwritten part of the live save folder.
    /// </summary>
    public string? WhyNotNow() => IsBusy
        ? "RainWorld Companion is in the middle of something that writes to your saves. "
          + "Let it finish, then update."
        : null;

    public string? WhyNotClose() => IsBusy
        ? "RainWorld Companion is still working (" + BusyTitle + "). "
          + "Closing it now could leave a save half written. Let it finish, then close it."
        : null;

    /// <summary>
    /// App.OnStartup applies the stored theme before the window is shown, off its own read of the
    /// file. This runs it again for the value that arrives through the full load, and for the one
    /// the settings dialog just wrote.
    /// </summary>
    private void AdoptTheme() => ThemeManager.Apply(AppThemes.Parse(_settings.Theme));

    /// <summary>
    /// The updater is given this rather than the store, so there is one writer to settings.json.
    /// Written on a worker from a copy taken on the dispatcher, so the write cannot see a
    /// half-applied change.
    /// </summary>
    private void PersistSetting(Action<AppSettings> change)
        => _ = PersistSettingIgnoringErrorsAsync(change);

    private async Task PersistSettingIgnoringErrorsAsync(Action<AppSettings> change)
    {
        try
        {
            await PersistSettingAsync(change);
        }
        catch (Exception) { }
    }

    private Task PersistSettingAsync(Action<AppSettings> change)
    {
        change(_settings);
        return QueueSettingsSave(_settings.Clone());
    }

    private Task QueueSettingsSave(AppSettings snapshot)
    {
        lock (_settingsSaveQueue)
        {
            _settingsSaveTail = _settingsSaveTail.ContinueWith(
                _ => _settingsStore.Save(snapshot),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            return _settingsSaveTail;
        }
    }

    /// <summary>
    /// Written synchronously after queued setting writes finish because this runs from the
    /// window's Closed handler, moments before the process exits.
    /// </summary>
    public void SaveWindowGeometry(double width, double height, double left, double top, bool maximized)
    {
        _settings.WindowWidth = width;
        _settings.WindowHeight = height;
        _settings.WindowLeft = left;
        _settings.WindowTop = top;
        _settings.WindowMaximized = maximized;

        try
        {
            QueueSettingsSave(_settings.Clone()).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
        }
    }

    public UpdateViewModel CreateUpdates(
        BuildStamp build,
        IReleaseSource source,
        IInstallerDownloader downloader,
        IInstallerLauncher launcher,
        Action requestShutdown) =>
        new(build, source, downloader, launcher, this, PersistSetting, requestShutdown);

    public ObservableCollection<SlotViewModel> LiveSlots { get; } = new();

    public ObservableCollection<BackupItemViewModel> Backups { get; } = new();

    /// <summary>The named saves, newest first.</summary>
    public ObservableCollection<LibraryEntryViewModel> LibraryEntries { get; } = new();

    public ObservableCollection<LiveHistoryItemViewModel> LiveHistoryEntries { get; } = new();

    // Without these, Restore stays enabled while the game is open and the user is walked all the
    // way through the destructive confirmation before Core refuses the job.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewBackupCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreRecentSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCampaignCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(BeginEditCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyDevourmentContentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSettingsCommand))]
    [NotifyPropertyChangedFor(nameof(IsCurrentPageReady))]
    [NotifyPropertyChangedFor(nameof(CanSwitchActiveSlot))]
    [NotifyPropertyChangedFor(nameof(CanLaunchGame))]
    private bool isGameRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunchGame))]
    private string gameStatusText = "Checking whether Rain World is running";

    private const string GameClosedStatus = "Rain World is closed";

    /// <summary>True only after a check found the game closed, not while checking or after a failed check.</summary>
    public bool CanLaunchGame => !IsGameRunning && GameStatusText == GameClosedStatus;

    [RelayCommand]
    private async Task LaunchGameAsync()
    {
        try
        {
            await CheckEnabledPatchesAsync().WaitAsync(TimeSpan.FromSeconds(5), _shutdown.Token);
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { return; }

        if (IsGameRunning || _shutdown.IsCancellationRequested) return;
        WorkshopLink.Open(ModSyncViewModel.SteamRunUrl,
            problem => Report("Rain World could not be started through Steam.", new InvalidOperationException(problem)));
    }

    [ObservableProperty]
    private string liveHistoryStatusText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewBackupCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenameEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(BeginEditCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenModSyncCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenMeadowCommand))]
    [NotifyCanExecuteChangedFor(nameof(TakeSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(RepairSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(StoreWholeSlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(StoreCampaignCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCampaignCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendCampaignCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyDevourmentContentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreRecentSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(KeepRecentSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCampaignCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSettingsCommand))]
    [NotifyPropertyChangedFor(nameof(CanSwitchActiveSlot))]
    private bool isBusy;

    [ObservableProperty]
    private string busyTitle = "";

    [ObservableProperty]
    private string busyMessage = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private BackupItemViewModel? selectedBackup;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenameEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(TakeSettingsCommand))]
    private LibraryEntryViewModel? selectedLibraryEntry;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreRecentSaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(KeepRecentSaveCommand))]
    private LiveHistoryItemViewModel? selectedLiveHistory;

    /// <summary>
    /// Only a view state: switching tabs moves no selection, so a backup stays selected while the
    /// library is on screen.
    /// </summary>
    private SaveListTab _selectedListTab = SaveListTab.Library;

    public bool IsLibraryTabSelected
    {
        get => _selectedListTab == SaveListTab.Library;
        set
        {
            if (value)
            {
                SelectListTab(SaveListTab.Library);
            }
        }
    }

    public bool IsRecentTabSelected
    {
        get => _selectedListTab == SaveListTab.Recent;
        set
        {
            if (value)
            {
                SelectListTab(SaveListTab.Recent);
            }
        }
    }

    public bool IsBackupsTabSelected
    {
        get => _selectedListTab == SaveListTab.Backups;
        set
        {
            if (value)
            {
                SelectListTab(SaveListTab.Backups);
            }
        }
    }

    private void SelectListTab(SaveListTab tab)
    {
        if (_selectedListTab == tab)
        {
            return;
        }

        _selectedListTab = tab;
        OnPropertyChanged(nameof(IsLibraryTabSelected));
        OnPropertyChanged(nameof(IsRecentTabSelected));
        OnPropertyChanged(nameof(IsBackupsTabSelected));
    }

    /// <summary>
    /// This and <see cref="SelectedBackup"/> are two halves of one selection: picking either one
    /// clears the other.
    /// </summary>
    [ObservableProperty]
    private bool isLiveSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    [NotifyPropertyChangedFor(nameof(HasNoDetail))]
    [NotifyCanExecuteChangedFor(nameof(ImportSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSettingsCommand))]
    private SnapshotDetailViewModel? detail;

    // The Meadow button is always there. This marks it when the mod is missing or off, so the
    // button says so before it is pressed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeadowButtonHint))]
    private bool meadowNeedsSetup;

    public string MeadowButtonHint => MeadowNeedsSetup
        ? "Rain Meadow is not on. Open this to install it or turn it on."
        : "See which Rain Meadow lobbies are up, match their mods, and join one.";

    [ObservableProperty]
    private string savePathText = "";

    [ObservableProperty]
    private string backupRootText = "";

    [ObservableProperty]
    private string libraryRootText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfigProblem))]
    private string configProblem = "";

    public bool HasConfigProblem => ConfigProblem.Length > 0;

    public bool HasLiveSlots => LiveSlots.Count > 0;

    public bool HasNoLiveSlots => LiveSlots.Count == 0;

    public bool HasBackups => Backups.Count > 0;

    public bool HasNoBackups => Backups.Count == 0;

    public bool HasLibraryEntries => LibraryEntries.Count > 0;

    public bool HasNoLibraryEntries => LibraryEntries.Count == 0;

    public bool HasLiveHistoryEntries => LiveHistoryEntries.Count > 0;

    public bool HasNoLiveHistoryEntries => LiveHistoryEntries.Count == 0;

    public string LibraryCountText => LibraryEntries.Count == 1 ? "1 save" : LibraryEntries.Count + " saves";

    public string LiveHistoryCountText => LiveHistoryEntries.Count == 1
        ? "1 recent"
        : LiveHistoryEntries.Count + " recent";

    public bool HasDetail => Detail is not null;

    public bool HasNoDetail => Detail is null;

    public string BackupCountText => Backups.Count == 1 ? "1 backup" : Backups.Count + " backups";

    /// <summary>
    /// Counted through the same helper the detail header uses. Counting the rows on this card alone
    /// printed a different total, because the card lists the local slots and the header does not.
    /// </summary>
    public string LiveSummaryText
    {
        get
        {
            if (LiveSlots.Count == 0)
            {
                return "";
            }

            var local = 0;
            foreach (var slot in LiveSlots)
            {
                local += slot.Campaigns.Count;
            }

            var online = 0;
            foreach (var slot in _liveSlotData)
            {
                if (slot.Realm == SaveRealm.Online)
                {
                    online += slot.Campaigns.Count;
                }
            }

            var slots = LiveSlots.Count == 1 ? "1 slot" : LiveSlots.Count + " slots";
            return slots + "   " + CampaignCount.Describe(local, online);
        }
    }

    /// <summary>
    /// The card lists the local slots only, so without this an online save would be invisible until
    /// the detail panel was opened.
    /// </summary>
    public string LiveOnlineText
    {
        get
        {
            var online = 0;
            foreach (var slot in _liveSlotData)
            {
                if (slot.Realm == SaveRealm.Online)
                {
                    online++;
                }
            }

            return online switch
            {
                0 => "",
                1 => "1 Rain Meadow online save",
                _ => online + " Rain Meadow online saves",
            };
        }
    }

    /// <summary>
    /// The card is a button wrapping a panel of text blocks, which on its own gives a screen reader
    /// no name at all.
    /// </summary>
    public string LiveAccessibleName
    {
        get
        {
            var summary = LiveSummaryText;
            var online = LiveOnlineText.Length == 0 ? "" : ", " + LiveOnlineText;

            return summary.Length == 0
                ? "Live save, no save files found" + online
                : "Live save, " + summary.Replace("   ", ", ") + online;
        }
    }

    /// <summary>Called once when the window is loaded.</summary>
    public async Task InitializeAsync()
    {
        try
        {
            _settings = await Task.Run(_settingsStore.Load);
            if (_settingsStore.LoadProblem is { } problem)
            {
                ShowMessage("The settings file could not be read, so defaults are in use.\n\n" + problem,
                    "Settings", MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            // Blank rather than CreateDefault, because this is the dispatcher.
            // FillInMissingPathsAsync fills both paths on a worker next.
            _settings = new AppSettings();
            ShowMessage("The settings file could not be read, so defaults are in use.\n\n" + ex.Message,
                "Settings", MessageBoxImage.Warning);
        }

        AdoptTheme();
        Live.MapView.SpoilerMode = _settings.LiveMapSpoilerMode;
        Live.MapView.PropertyChanged += OnLiveMapPreferenceChanged;
        AdoptStartWithGame();

        await FillInMissingPathsAsync();
        await ApplySettingsAsync();

        // Again, now that the real settings are here. AttachUpdates runs from App.OnStartup, where
        // _settings is still the blank object the constructor made.
        Updates?.Adopt(_settings);

        ReportInstall();

        // Immediately after the Adopt above, because the version it compares against is one of the
        // settings that only just arrived. On the update timer it would race this method and a tick
        // that won would read a blank version and swallow the notes for good. Started rather than
        // awaited, so a banner never holds up the window.
        _ = Updates?.CheckForWhatsNewAsync(_shutdown.Token);

        _gameTimer.Start();
        await PollGameAsync();
        StartLiveFeatures();

        if (_backupService is null)
        {
            var reason = HasConfigProblem
                ? ConfigProblem
                : "Choose the Rain World save folder and a folder to keep backups in.";
            await ShowSettingsAsync(reason);
            return;
        }

        await ReloadAsync();
    }

    private void ReportInstall()
    {
        if (EnabledReporter is not { } reporter)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.InstallId))
        {
            PersistSetting(s => s.InstallId = TelemetryPing.NewInstallId());
        }

        _ = reporter.SendAsync(
            TelemetryPing.PingUrl(TelemetryPing.Endpoint, _settings.InstallId, _appVersion),
            _shutdown.Token);
    }

    public void Shutdown()
    {
        StopLiveFeatures();
        _gameTimer.Stop();
        _gameTimer.Tick -= OnGameTimerTick;

        if (_updateTimer is { } updateTimer)
        {
            updateTimer.Stop();
            updateTimer.Tick -= OnUpdateTimerTick;
            _updateTimer = null;
        }

        // Stopping the timer cannot cancel a poll already inside the process enumeration. This
        // tells it to drop its result rather than write it to a window that has gone.
        _shutdown.Cancel();

        _verifySweep?.Cancel();
        _verifySweep?.Dispose();
        _verifySweep = null;
    }

    [RelayCommand]
    private void SelectLive() => IsLiveSelected = true;

    // The live card, a backup row and a library row are one selection wearing three hats. Picking
    // any clears the other two, and _movingSelection keeps that from rebuilding the detail panel
    // once per property on the way through.
    partial void OnIsLiveSelectedChanged(bool value)
    {
        if (_movingSelection)
        {
            return;
        }

        _movingSelection = true;
        try
        {
            if (value)
            {
                SelectedBackup = null;
                SelectedLibraryEntry = null;
                SelectedLiveHistory = null;
            }
        }
        finally
        {
            _movingSelection = false;
        }

        RebuildDetail();
    }

    partial void OnSelectedBackupChanged(BackupItemViewModel? value)
    {
        if (_movingSelection)
        {
            return;
        }

        _movingSelection = true;
        try
        {
            if (value is not null)
            {
                IsLiveSelected = false;
                SelectedLibraryEntry = null;
                SelectedLiveHistory = null;
            }
        }
        finally
        {
            _movingSelection = false;
        }

        RebuildDetail();
    }

    partial void OnSelectedLibraryEntryChanged(LibraryEntryViewModel? value)
    {
        if (_movingSelection)
        {
            return;
        }

        _movingSelection = true;
        try
        {
            if (value is not null)
            {
                IsLiveSelected = false;
                SelectedBackup = null;
                SelectedLiveHistory = null;
            }
        }
        finally
        {
            _movingSelection = false;
        }

        RebuildDetail();
    }

    partial void OnSelectedLiveHistoryChanged(LiveHistoryItemViewModel? value)
    {
        if (_movingSelection)
        {
            return;
        }

        _movingSelection = true;
        try
        {
            if (value is not null)
            {
                IsLiveSelected = false;
                SelectedBackup = null;
                SelectedLibraryEntry = null;
            }
        }
        finally
        {
            _movingSelection = false;
        }

        RebuildDetail();
    }

    /// <summary>
    /// Fills the detail panel from whatever is selected. Both sources are already in memory: the
    /// live slots were read during the last refresh and a backup carries its own manifest, so
    /// selecting a row costs no disk read.
    /// </summary>
    private void RebuildDetail()
    {
        // The panel is thrown away and built again, so an open editor is about to be detached from
        // anything on screen. Letting go of it here keeps a session from being held by a card the
        // user can no longer see or cancel.
        CloseOpenEditor();

        // Taken while there still is a panel: a rebuild driven by the list emptying arrives with
        // Detail already null.
        if (Detail is { } current)
        {
            _showOnline = current.ShowOnline;
        }

        // The realm cannot outlive the mod: the toggle that would put it back is drawn only while
        // the mod is on the machine.
        bool keepOnline = _showOnline && _meadow.Present;

        // Stamped before the assignment. MeadowInstalled raises no change notification, so a
        // binding that read ShowMeadowSection when Detail changed would see the default and never
        // look again.
        SnapshotDetailViewModel? built = BuildDetail();
        if (built is not null)
        {
            built.MeadowInstalled = _meadow.Present;
            built.MeadowVersionText = MeadowVersionText;
            built.ShowOnline = keepOnline;
        }

        Detail = built;
        WatchConfigSelection(built?.Configs);
    }

    // Export and Delete follow the ticks in the live panel's settings list.
    private void WatchConfigSelection(ModConfigSectionViewModel? section)
    {
        if (_watchedConfigs is { } previous)
        {
            previous.PropertyChanged -= OnConfigSelectionChanged;
        }

        _watchedConfigs = section;
        if (section is not null)
        {
            section.PropertyChanged += OnConfigSelectionChanged;
        }
    }

    private void OnConfigSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModConfigSectionViewModel.HasSelection))
        {
            ExportSettingsCommand.NotifyCanExecuteChanged();
            DeleteSettingsCommand.NotifyCanExecuteChanged();
        }
    }

    private SnapshotDetailViewModel? BuildDetail()
    {
        if (IsLiveSelected)
        {
            return SnapshotDetailViewModel.ForLive(
                _liveSlotData,
                SavePathText,
                _liveSizeBytes,
                _liveFileCount,
                _liveMeadow,
                _icons,
                _currentMods,
                _liveConfigs,
                AutoSyncSlots);
        }

        if (SelectedLibraryEntry is { } entry)
        {
            return SnapshotDetailViewModel.ForLibraryEntry(entry, _icons, _liveConfigs, _liveSlotData);
        }

        if (SelectedLiveHistory is { } recent)
        {
            return SnapshotDetailViewModel.ForLiveHistory(recent, _icons, _liveConfigs, _liveSlotData);
        }

        return SelectedBackup is { } item
            ? SnapshotDetailViewModel.ForBackup(item, FindMeadow(item.Id), _icons, _liveConfigs, _liveSlotData)
            : null;
    }

    private string MeadowVersionText =>
        string.IsNullOrWhiteSpace(_meadow.Version) ? "" : "v" + _meadow.Version;

    /// <summary>
    /// Forgets that any library save is in this slot, after something else wrote to it. Swallows
    /// its own failure: this keeps a hint on a row honest, and the write already happened.
    /// </summary>
    private async Task ReleaseSlotClaimAsync(SaveSlotRef slot)
    {
        var library = _library;
        if (library is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => library.ReleaseSlot(slot));
        }
        catch (Exception)
        {
        }
    }

    private async Task ReleaseAllSlotClaimsAsync()
    {
        var library = _library;
        if (library is null)
        {
            return;
        }

        try
        {
            await Task.Run(library.ReleaseAllSlots);
        }
        catch (Exception)
        {
        }
    }

    private MeadowProfile? FindMeadow(string id) =>
        _backupMeadow.TryGetValue(id, out var profile) ? profile : null;

    /// <summary>
    /// Both ends are picked in the dialog, so this is the only entry point and the slot rows in the
    /// panel carry no buttons.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopySlot))]
    private async Task CopySlotAsync()
    {
        var copies = _copyService;
        if (copies is null || IsBusy || IsGameRunning)
        {
            return;
        }

        (SaveSlotRef from, SaveSlotRef to) = DefaultCopyPair();

        SlotCopyPlan? plan = null;
        Exception? failure = null;

        BeginBusy("Copy save slot", "Working out what would change");
        try
        {
            plan = await Task.Run(() => copies.PlanCopy(from, to));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The copy could not be worked out.", failure);
            return;
        }

        // A plan that cannot run still opens the dialog: this pair is only where the pickers start,
        // and refusing to open would leave no way to reach a pair that does work.
        var dialog = new CopySlotDialog(plan!, copies.PlanCopy, _meadow.Present);
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        // The pair that runs is the one the dialog closed on, not the one it opened with.
        from = dialog.ChosenSource;
        to = dialog.ChosenTarget;

        var progress = new Progress<string>(message => BusyMessage = message);
        SlotCopyResult? result = null;

        BeginBusy("Copying save slot", "Taking a safety snapshot");
        try
        {
            result = await Task.Run(() =>
                copies.CopySlot(from, to, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        // Whatever library save was in that slot is not in it any more.
        if (result?.LiveFolderModified == true)
        {
            await ReleaseSlotClaimAsync(to);
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The copy failed.", failure);
            return;
        }

        ReportCopyResult(result!);
    }

    private bool CanCopySlot() => !IsBusy && !IsGameRunning && _copyService is not null;

    /// <summary>
    /// Nothing is written here. The session sits in memory until it is saved, and closing the
    /// editor drops it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanBeginEdit))]
    private async Task BeginEditAsync(CampaignViewModel? campaign)
    {
        if (campaign?.EditableSlot is not { } slot || IsBusy || IsGameRunning)
        {
            return;
        }

        if (campaign.IsEditing)
        {
            return;
        }

        string root = _settings.GameSavePath ?? "";
        if (root.Length == 0)
        {
            Report("The save folder is not set, so there is nothing to edit.", null);
            return;
        }

        string path = Path.Combine(root, slot.FileName);

        SaveEditSession? session = null;
        Exception? failure = null;

        BeginBusy("Opening " + slot.FileName, "Reading the save");
        try
        {
            session = await Task.Run(() => SaveEditSession.Open(path));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null || session is null)
        {
            Report(slot.FileName + " could not be opened for editing.", failure);
            return;
        }

        CampaignRecordRef? record = session.Campaigns
            .FirstOrDefault(c => string.Equals(c.SlugcatId, campaign.SlugcatId, StringComparison.Ordinal));

        if (record is null)
        {
            // The panel was drawn from an earlier reading, so the file changed underneath.
            Report(
                campaign.DisplayName + " is no longer in " + slot.FileName + ". Refresh and try again.",
                null);
            return;
        }

        CloseOpenEditor();

        campaign.Edit = new CampaignEditViewModel(
            session,
            record,
            campaign.Summary,
            ExpansionDetector.Detect(_settings.GameInstallPath),
            _currentMods?.Has(ModConfigReader.DevourmentModId) ?? false,
            new DenMapPicker(() => _settings.GameInstallPath, () => _backupService?.SaveRoot, () => OwnerWindow));
        _openEditor = campaign;
    }

    private bool CanBeginEdit() => !IsBusy && !IsGameRunning;

    public void RefreshEditorMapAvailability() => _openEditor?.Edit?.RefreshMapAvailability();

    [RelayCommand]
    private void CancelEdit(CampaignViewModel? campaign)
    {
        if (campaign is null)
        {
            return;
        }

        campaign.Edit = null;

        if (ReferenceEquals(_openEditor, campaign))
        {
            _openEditor = null;
        }
    }

    private void CloseOpenEditor()
    {
        if (_openEditor is not null)
        {
            _openEditor.Edit = null;
            _openEditor = null;
        }
    }

    /// <summary>
    /// The plan is built and checked before anything is shown, so a refusal is reported instead of
    /// a confirmation the user agrees to and then watches fail.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveEdits))]
    private async Task SaveEditsAsync(CampaignViewModel? campaign)
    {
        if (campaign?.Edit is not { } editor
            || campaign.EditableSlot is not { } slot
            || _backupService is not { } backups
            || IsBusy
            || IsGameRunning)
        {
            return;
        }

        if (!editor.IsDirty)
        {
            Report("Nothing was changed, so there is nothing to save.", null);
            return;
        }

        SaveWritePlan? plan = null;
        Exception? failure = null;

        BeginBusy("Saving " + slot.FileName, "Checking the changes");
        try
        {
            plan = await Task.Run(editor.BuildWritePlan);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null || plan is null)
        {
            Report("The changes could not be prepared.", failure);
            return;
        }

        if (!plan.CanWrite)
        {
            Report("These changes will not be saved.\n\n" + FormatList(plan.Problems), null);
            return;
        }

        var dialog = new SaveEditsDialog(plan, campaign.DisplayName, slot.FileName, editor.Warnings.ToArray());
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var progress = new Progress<string>(message => BusyMessage = message);
        SaveWriteResult? result = null;

        BeginBusy("Saving " + slot.FileName, "Taking a backup first");
        try
        {
            result = await Task.Run(() => backups.SlotWriter.Write(plan, slot, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            await ReloadAsync();
            Report("The changes could not be saved.", failure);
            return;
        }

        // Whatever library save claimed that slot no longer matches what is in it.
        if (result!.LiveFolderModified)
        {
            await ReleaseSlotClaimAsync(slot);
        }

        // Rebuilding from disk closes the editor, whose session describes bytes no longer there.
        await ReloadAsync();

        ReportSaveResult(result, slot.FileName);
    }

    private bool CanSaveEdits() => !IsBusy && !IsGameRunning;

    private void ReportSaveResult(SaveWriteResult result, string fileName)
    {
        var text = new StringBuilder();
        text.Append(result.Headline()).Append("\n\n");

        if (result.Success)
        {
            if (result.SafetySnapshot is { } safety)
            {
                text.Append("Backup of your previous saves: ").Append(safety.Id).Append("\n\n");
            }

            text.Append(SteamGuidance);

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Save changes", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        ShowMessage(text.ToString(), "Save changes", MessageBoxImage.Error);
    }

    /// <summary>
    /// Nothing in the save folder is written, so there is no safety snapshot and no confirmation
    /// beyond the dialog itself.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnCampaign))]
    private async Task StoreCampaignAsync(CampaignViewModel? campaign)
    {
        SaveLibrary? library = _library;

        if (library is null || campaign?.Source is not { CanBeTaken: true } source || IsBusy || IsGameRunning)
        {
            return;
        }

        var dialog = new RenameEntryDialog(
            SuggestCampaignName(campaign),
            "",
            "Save " + campaign.DisplayName + " to the library",
            "Only this campaign is stored. " + WhereItIs(source) + " is not touched, and the other campaigns in it stay where they are.",
            "Save it");

        if (ShowDialog(dialog) != true)
        {
            return;
        }

        string name = dialog.EntryName;
        string? note = dialog.EntryNote;
        string slugcat = campaign.SlugcatId;

        // A campaign taken out of a backup carries that snapshot's mod list rather than what is on
        // right now. The bytes are from then, so the record has to be too.
        ModListSnapshot? recorded = RecordedModsOfSelection();
        string? configsRoot = ConfigsRootOfSelection();

        LibraryEntry? stored = null;
        Exception? failure = null;

        BeginBusy("Storing " + campaign.DisplayName, name);
        try
        {
            // A live slot is read under the operation lock, because the game and Steam Cloud both
            // write to that folder. A backup and a library save are nobody else's to rewrite, so
            // they are read where they lie.
            stored = source.LiveSlot is { } slot
                ? await Task.Run(() => library.StoreCampaign(slot, slugcat, name, note))
                : await Task.Run(() =>
                {
                    CampaignSlice slice = ReadCampaignFrom(source, slugcat)
                        ?? throw new InvalidOperationException(NotThereAnyMore(campaign.DisplayName, source));

                    return library.StoreCampaignFrom(
                        slice, source.FileName, source.Realm, source.SlotNumber, name, note, recorded, configsRoot);
                });
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report(campaign.DisplayName + " could not be stored.", failure);
            return;
        }

        ShowLibrarySave(stored!.Id);
    }

    [RelayCommand(CanExecute = nameof(CanExportCampaign))]
    private async Task ExportCampaignAsync(CampaignViewModel? campaign)
    {
        SaveLibrary? library = _library;
        if (library is null || campaign?.Source is not { CanBeTaken: true } source || IsBusy || IsGameRunning)
        {
            return;
        }

        string name = SuggestCampaignName(campaign);
        var dialog = new SaveFileDialog
        {
            Title = "Export " + campaign.DisplayName + " campaign",
            Filter = "Rain World campaign (*.rwcampaign)|*.rwcampaign|All files (*.*)|*.*",
            DefaultExt = ".rwcampaign",
            AddExtension = true,
            FileName = SafeFileName(name) + ".rwcampaign",
        };

        if (dialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        string destination = dialog.FileName;
        string slugcat = campaign.SlugcatId;
        ModListSnapshot? recorded = RecordedModsOfSelection();
        string? configsRoot = ConfigsRootOfSelection();
        Exception? failure = null;

        BeginBusy("Exporting " + campaign.DisplayName, destination);
        try
        {
            if (source.LiveSlot is { } slot)
            {
                await Task.Run(() => library.ExportCampaign(
                    slot, slugcat, name, destination, ct: CancellationToken.None));
            }
            else
            {
                await Task.Run(() =>
                {
                    CampaignSlice slice = ReadCampaignFrom(source, slugcat)
                        ?? throw new InvalidOperationException(NotThereAnyMore(campaign.DisplayName, source));

                    library.ExportCampaignFrom(
                        slice,
                        source.FileName,
                        source.Realm,
                        source.SlotNumber,
                        name,
                        destination,
                        recorded,
                        configsRoot);
                });
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report(campaign.DisplayName + " could not be exported.", failure);
            return;
        }

        ShowMessage(
            "Exported " + campaign.DisplayName + " to:\n" + destination,
            "Export a campaign",
            MessageBoxImage.Information);
    }

    private bool CanExportCampaign(CampaignViewModel? campaign) =>
        !IsBusy && !IsGameRunning && _library is not null && campaign?.Source is { CanBeTaken: true };

    /// <summary>
    /// A move is two writes and the order matters: the campaign lands in the slot it is going to
    /// before it leaves the one it came from, so a refused second write leaves it in both.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnCampaign))]
    private async Task SendCampaignAsync(CampaignViewModel? campaign)
    {
        if (_backupService is not { } backups || campaign?.Source is not { CanBeTaken: true } source
            || IsBusy || IsGameRunning)
        {
            return;
        }

        SaveSlotWriter writer = backups.SlotWriter;
        string slugcat = campaign.SlugcatId;

        CampaignSlice? slice;
        Exception? failure = null;

        BeginBusy("Reading " + WhereItIs(source), campaign.DisplayName);
        try
        {
            slice = await Task.Run(() => ReadCampaignFrom(source, slugcat));
        }
        catch (Exception ex)
        {
            failure = ex;
            slice = null;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report(WhereItIs(source) + " could not be read.", failure);
            return;
        }

        if (slice is null)
        {
            Report(NotThereAnyMore(campaign.DisplayName, source), null);
            return;
        }

        // The dialog asks Core what each slot would do with the campaign, which means reading those
        // slots. A slot that will not read at all is a reason to say so rather than to open a window
        // that cannot describe anything.
        ModListSnapshot? modsBefore = ModsBeforeThis();

        SendCampaignDialog? sendDialog = null;
        SendCampaignDialog dialog;
        try
        {
            dialog = sendDialog = new SendCampaignDialog(
                campaign.DisplayName,
                source.LiveSlot,
                WhereItIs(source),
                target => writer.PlanPutCampaign(target, slice),
                _meadow.Present,
                // Live to live is one machine against itself, so there is nothing to compare.
                source.LiveSlot is null ? DiffAgainstNow(RecordedModsOfSelection()) : null,
                () => FixMods(RecordedModsOfSelection(), WhereItIs(source), sendDialog),
                // Live to live is one machine against itself, so its settings are already here.
                source.LiveSlot is null ? RecordedSettingsOfSelection() : null,
                RecordedSettingsOfSelection);
        }
        catch (Exception ex)
        {
            Report("The save folder could not be read.", ex);
            return;
        }

        if (ShowDialog(dialog) != true)
        {
            return;
        }

        SaveSlotRef target = dialog.ChosenTarget;
        bool takeItOut = dialog.ChosenToTakeItOut && source.LiveSlot is not null;
        var progress = new Progress<string>(message => BusyMessage = message);

        SaveWriteResult? arrival = null;
        SaveWriteResult? departure = null;

        BeginBusy("Sending " + campaign.DisplayName + " to " + target.FileName, "Taking a safety snapshot");
        try
        {
            var extras = SettingsToWrite(dialog.ChosenSettings);

            arrival = await Task.Run(() =>
                writer.Write(writer.PlanPutCampaign(target, slice), progress, CancellationToken.None, extras, modsBefore));

            if (arrival.Success && takeItOut && source.LiveSlot is { } from)
            {
                departure = await Task.Run(() => writer.Write(
                    writer.PlanTakeCampaign(from, slugcat, includeMaps: true),
                    progress,
                    CancellationToken.None));
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (arrival?.LiveFolderModified == true)
        {
            await ReleaseSlotClaimAsync(target);
        }

        if (departure?.LiveFolderModified == true && source.LiveSlot is { } emptied)
        {
            await ReleaseSlotClaimAsync(emptied);
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report(campaign.DisplayName + " could not be sent to " + target.FileName + ".", failure);
            return;
        }

        ReportCampaignMove(campaign.DisplayName, arrival!, departure, WhereItIs(source), target);
    }

    [RelayCommand(CanExecute = nameof(CanActOnCampaign))]
    private async Task ApplyDevourmentContentsAsync(CampaignViewModel? campaign)
    {
        if (_backupService is not { } backups || campaign?.Source is not { CanBeTaken: true } source
            || !campaign.CanApplyDevourmentContents || IsBusy || IsGameRunning)
        {
            return;
        }

        CampaignSlice? slice = null;
        DevourmentContents? contents = null;
        Exception? failure = null;

        BeginBusy("Reading " + WhereItIs(source), campaign.DisplayName);
        try
        {
            slice = await Task.Run(() => ReadCampaignFrom(source, campaign.SlugcatId));
            if (slice is not null)
            {
                contents = await Task.Run(() => DevourmentContents.Capture(slice));
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report(WhereItIs(source) + " could not be read.", failure);
            return;
        }

        if (slice is null || contents is null)
        {
            Report(NotThereAnyMore(campaign.DisplayName, source), null);
            return;
        }

        IReadOnlyList<DevourmentContentsTarget> targets = DevourmentContentsTarget.Build(_liveSlotData);
        if (targets.Count == 0)
        {
            Report("No live campaign is available to receive these Devourment contents.", null);
            return;
        }

        SaveSlotWriter writer = backups.SlotWriter;
        ApplyDevourmentContentsDialog dialog;
        try
        {
            dialog = new ApplyDevourmentContentsDialog(
                campaign.DisplayName,
                contents.Count,
                targets,
                target => writer.PlanApplyDevourmentContents(target.Slot, target.SlugcatId, contents));
        }
        catch (Exception ex)
        {
            Report("The live save folder could not be read.", ex);
            return;
        }

        if (ShowDialog(dialog) != true)
        {
            return;
        }

        DevourmentContentsPlan plan = dialog.ChosenPlan;
        ModListSnapshot? modsBefore = ModsBeforeThis();
        var progress = new Progress<string>(message => BusyMessage = message);
        SaveWriteResult? result = null;
        failure = null;

        BeginBusy("Applying Devourment contents to " + plan.TargetFileName, "Taking a safety snapshot");
        try
        {
            result = await Task.Run(() => writer.Write(plan, progress, CancellationToken.None, modsBefore));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The Devourment contents could not be applied to " + plan.TargetFileName + ".", failure);
            return;
        }

        ReportSaveResult(result!, plan.TargetFileName);
    }

    /// <summary>The map discovery stays, which is what the game's own wipe does.</summary>
    [RelayCommand(CanExecute = nameof(CanActOnCampaign))]
    private async Task DeleteCampaignAsync(CampaignViewModel? campaign)
    {
        if (_backupService is not { } backups || campaign?.EditableSlot is not { } slot
            || IsBusy || IsGameRunning)
        {
            return;
        }

        bool confirmed = AskYesNo(
            "Take " + campaign.DisplayName + " out of " + slot.FileName + "?\n\n"
            + "The other campaigns in that slot are left alone, and the map this one explored stays, the "
            + "way it does when the game itself wipes a save.\n\n"
            + "The whole save folder is copied first, and restoring that backup puts this campaign back.",
            "Delete a campaign");

        if (!confirmed)
        {
            return;
        }

        SaveSlotWriter writer = backups.SlotWriter;
        string slugcat = campaign.SlugcatId;
        var progress = new Progress<string>(message => BusyMessage = message);

        SaveWriteResult? result = null;
        Exception? failure = null;

        BeginBusy("Taking " + campaign.DisplayName + " out of " + slot.FileName, "Taking a safety snapshot");
        try
        {
            result = await Task.Run(() => writer.Write(
                writer.PlanTakeCampaign(slot, slugcat, includeMaps: false),
                progress,
                CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (result?.LiveFolderModified == true)
        {
            await ReleaseSlotClaimAsync(slot);
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report(campaign.DisplayName + " could not be taken out of " + slot.FileName + ".", failure);
            return;
        }

        ReportSaveResult(result!, slot.FileName);
    }

    private bool CanActOnCampaign() =>
        !IsBusy && !IsGameRunning && _library is not null && _backupService is not null;

    private bool CanRepairSave(SlotViewModel? slot) =>
        !IsBusy && !IsGameRunning && slot is { Recoverable: true, Source: not null }
        && (slot.EditableSlot is null ? _library is not null : _backupService is not null);

    [RelayCommand(CanExecute = nameof(CanRepairSave))]
    private async Task RepairSaveAsync(SlotViewModel? slot)
    {
        if (!CanRepairSave(slot) || slot?.Source is not { } source || slot.Metadata.RecoverySha256 is not { } hash)
        {
            return;
        }

        var writer = _backupService?.SlotWriter;
        var library = _library;
        var target = slot.EditableSlot;
        if (target is not null && !AskYesNo(
            $"Back up the current saves and repair {slot.FileName} with the data shown here?", "Repair save"))
        {
            return;
        }

        var mods = RecordedModsOfSelection();
        string? configs = SelectedLibraryEntry?.Entry.ConfigsPath ?? ConfigsRootOfSelection();
        string name = "Repaired " + (SelectedLibraryEntry?.Name ?? SuggestSlotName(slot));
        LibraryEntry? stored = null;
        SaveWriteResult? result = null;
        Exception? failure = null;
        BeginBusy("Repairing " + slot.FileName, target is null ? "Creating a library copy" : "Backing up the current saves");
        try
        {
            if (target is null)
            {
                stored = await Task.Run(() => library!.StoreRepairedSlot(
                    source.FilePath, slot.Metadata, slot.FileName, name, mods, configs));
            }
            else
            {
                result = await Task.Run(() => writer!.Write(SaveReference.PlanRepair(source.FilePath, hash), target));
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (target is not null && result?.LiveFolderModified == true)
        {
            await ReleaseSlotClaimAsync(target);
        }

        await ReloadAsync();
        if (failure is not null)
        {
            Report(slot.FileName + " could not be repaired.", failure);
        }
        else if (stored is not null)
        {
            ShowLibrarySave(stored.Id);
        }
        else
        {
            ReportSaveResult(result!, slot.FileName);
        }
    }

    /// <summary>
    /// The game deletes a slot by writing a reset MISCPROG over everything else. This takes only
    /// the campaigns, because rebuilding MISCPROG would drop every field this app does not model.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSlot))]
    private async Task DeleteSlotAsync(SlotViewModel? slot)
    {
        if (_backupService is not { } backups || slot?.EditableSlot is not { } target
            || IsBusy || IsGameRunning)
        {
            return;
        }

        SaveSlotWriter writer = backups.SlotWriter;
        Dictionary<SlotDeleteDepth, SlotDeletePlan> plans;

        BeginBusy("Reading " + target.FileName, "Working out what would go");
        try
        {
            // Every depth up front, so the window can grey out a row that would change nothing.
            plans = await Task.Run(() => Enum
                .GetValues<SlotDeleteDepth>()
                .ToDictionary(depth => depth, depth => writer.PlanDeleteSlot(target, depth)));
        }
        catch (Exception ex)
        {
            EndBusy();
            Report(target.FileName + " could not be read.", ex);
            return;
        }

        EndBusy();

        // Nothing any depth could do means the slot is already as empty as this app can make it.
        if (!plans.Values.Any(candidate => candidate.CanWrite))
        {
            SlotDeletePlan plan = plans[SlotDeleteDepth.Everything];

            Report(
                "Nothing in " + target.FileName + " was deleted.\n\n"
                + FormatList(plan.Problems.Count > 0 ? plan.Problems : plan.Write.Problems),
                null);
            return;
        }

        var dialog = new DeleteSlotDialog(plans);

        if (ShowDialog(dialog) != true)
        {
            return;
        }

        SlotDeleteDepth depth = dialog.ChosenDepth;
        var progress = new Progress<string>(message => BusyMessage = message);

        SaveWriteResult? result = null;
        Exception? failure = null;

        BeginBusy("Deleting " + target.FileName, "Taking a safety snapshot");
        try
        {
            result = await Task.Run(() => writer.Write(
                writer.PlanDeleteSlot(target, depth),
                progress,
                CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        // Whatever library save claimed that slot no longer matches what is in it.
        if (result?.LiveFolderModified == true)
        {
            await ReleaseSlotClaimAsync(target);
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report(target.FileName + " could not be deleted.", failure);
            return;
        }

        ReportSaveResult(result!, target.FileName);
    }

    private bool CanDeleteSlot() => !IsBusy && !IsGameRunning && _backupService is not null;

    /// <summary>
    /// Both halves of a send as one message. A move whose second half was refused says so rather
    /// than reading as a success.
    /// </summary>
    private void ReportCampaignMove(
        string campaignName,
        SaveWriteResult arrival,
        SaveWriteResult? departure,
        string sourceName,
        SaveSlotRef target)
    {
        var text = new StringBuilder();

        if (!arrival.Success)
        {
            text.Append(campaignName).Append(" was not written to ").Append(target.FileName).Append(".\n\n");
            text.Append(FormatList(arrival.Errors));
            ShowMessage(text.ToString(), "Send a campaign", MessageBoxImage.Error);
            return;
        }

        text.Append(campaignName).Append(" is now in ").Append(target.FileName).Append(".\n\n");

        if (departure is null)
        {
            text.Append("It is still in ").Append(sourceName).Append(" as well.\n\n");
        }
        else if (departure.Success)
        {
            text.Append("It has been taken out of ").Append(sourceName).Append(".\n\n");
        }
        else
        {
            text.Append("It could not be taken out of ").Append(sourceName)
                .Append(", so it is in both slots for now:\n")
                .Append(FormatList(departure.Errors))
                .Append("\n\n");
        }

        if (arrival.SafetySnapshot is { } safety)
        {
            text.Append("Backup of your previous saves: ").Append(safety.Id).Append("\n\n");
        }

        text.Append(SteamGuidance);

        ShowMessage(
            text.ToString(),
            "Send a campaign",
            departure is { Success: false } ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    /// <summary>Core tells a save container from a campaign file, so this does not have to.</summary>
    private static CampaignSlice? ReadCampaignFrom(CampaignSource source, string slugcatId)
        => CampaignFile.ReadFrom(source.FilePath, slugcatId);

    /// <summary>
    /// Null when the selection is the live save or carries no record. The selection built the panel
    /// the campaign card sits in, so it is the snapshot the campaign was read out of.
    /// </summary>
    private ModListSnapshot? RecordedModsOfSelection()
        => SelectedBackup?.Snapshot.Manifest?.Mods
           ?? SelectedLiveHistory?.Snapshot.Manifest?.Mods
           ?? SelectedLibraryEntry?.Entry.Manifest?.Mods;

    internal string? ConfigsRootOfSelection()
        => SelectedBackup?.Snapshot.DirectoryPath ?? SelectedLiveHistory?.Snapshot.DirectoryPath;

    /// <summary>
    /// The mod settings the thing the campaign came out of carries, whichever of the two it is. A
    /// backup keeps them at the path the save folder had; a library entry keeps its own copy.
    /// </summary>
    private ModConfigOffer? RecordedSettingsOfSelection()
    {
        if (SelectedBackup is { } backup)
        {
            return _backupService?.SettingsFor(backup.Snapshot);
        }

        if (SelectedLiveHistory is { } recent)
        {
            return _backupService?.SettingsFor(recent.Snapshot);
        }

        return SelectedLibraryEntry is { } entry ? _library?.SettingsFor(entry.Entry) : null;
    }

    private IReadOnlyList<ExtraFileWrite> SettingsToWrite(IReadOnlyCollection<string> chosen)
    {
        if (chosen.Count == 0)
        {
            return Array.Empty<ExtraFileWrite>();
        }

        if (SelectedBackup is { } backup)
        {
            return _backupService?.SettingsToWrite(backup.Snapshot, chosen) ?? Array.Empty<ExtraFileWrite>();
        }

        if (SelectedLiveHistory is { } recent)
        {
            return _backupService?.SettingsToWrite(recent.Snapshot, chosen) ?? Array.Empty<ExtraFileWrite>();
        }

        return SelectedLibraryEntry is { } entry
            ? SaveLibrary.SettingsToWrite(entry.Entry, chosen)
            : Array.Empty<ExtraFileWrite>();
    }

    /// <summary>
    /// The mods on right now, read before a dialog opens so the safety copy that write takes can
    /// record them. The Mods window can be opened from inside that dialog and change the machine
    /// before the write happens, and a copy that recorded the new list would describe the state it
    /// exists to undo rather than the one it came from.
    /// </summary>
    private ModListSnapshot? ModsBeforeThis() => _currentMods?.Enabled;

    /// <summary>Null before the first refresh, which is the "no way to look" the plans mean.</summary>
    private ModListDiff? DiffAgainstNow(ModListSnapshot? recorded)
        => _currentMods is null ? null : ModListDiff.Compare(recorded, _currentMods);

    private static string WhereItIs(CampaignSource source)
        => source.Label.Length > 0 ? source.Label : source.FileName;

    private static string NotThereAnyMore(string campaignName, CampaignSource source)
        => campaignName + " is no longer in " + WhereItIs(source) + ". Refresh and try again.";

    private static string SuggestCampaignName(CampaignViewModel campaign)
        => campaign.Summary.DisplayCycleNum is { } cycle
            ? campaign.DisplayName + " cycle " + cycle.ToString(CultureInfo.InvariantCulture)
            : campaign.DisplayName;

    /// <summary>Where the pickers start. Without the mod there is no online half to offer.</summary>
    private (SaveSlotRef From, SaveSlotRef To) DefaultCopyPair() =>
        _meadow.Present
            ? (new SaveSlotRef(SaveRealm.Local, 1), new SaveSlotRef(SaveRealm.Online, 1))
            : (new SaveSlotRef(SaveRealm.Local, 1), new SaveSlotRef(SaveRealm.Local, 2));

    /// <summary>
    /// One whole slot into the library, from wherever the panel is showing. A live slot goes
    /// through StoreSlot, which reads the save folder under the operation lock; a backup's copy
    /// goes through StoreSlotFrom, because a snapshot folder is nobody else's to rewrite.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnSlot))]
    private async Task StoreWholeSlotAsync(SlotViewModel? slot)
    {
        SaveLibrary? library = _library;

        if (library is null || slot is not { CanStoreToLibrary: true } || slot.Source is not { } source
            || IsBusy || IsGameRunning)
        {
            return;
        }

        var dialog = new RenameEntryDialog(
            SuggestSlotName(slot),
            "",
            "Save " + slot.HeaderText.ToLowerInvariant() + " to the library",
            "Every campaign in this slot is stored, as one save. " + WhereItIs(source) + " is not touched.",
            "Save it");

        if (ShowDialog(dialog) != true)
        {
            return;
        }

        string name = dialog.EntryName;
        string? note = dialog.EntryNote;

        // A slot taken out of a backup carries that snapshot's mod list and its settings rather
        // than what is on right now. The bytes are from then, so the record has to be too.
        ModListSnapshot? recorded = RecordedModsOfSelection();
        string? configsRoot = ConfigsRootOfSelection();

        var progress = new Progress<string>(message => BusyMessage = message);
        LibraryEntry? stored = null;
        Exception? failure = null;

        BeginBusy("Storing " + slot.FileName, name);
        try
        {
            stored = source.LiveSlot is { } live
                ? await Task.Run(() => library.StoreSlot(live, name, note, progress, CancellationToken.None))
                : await Task.Run(() => library.StoreSlotFrom(
                    source.FilePath,
                    source.FileName.Length > 0 ? source.FileName : slot.FileName,
                    slot.Realm,
                    slot.SlotNumber,
                    name,
                    note,
                    recorded,
                    configsRoot,
                    progress));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report(slot.FileName + " could not be stored.", failure);
            return;
        }

        ShowLibrarySave(stored!.Id);
    }

    private bool CanActOnSlot(SlotViewModel? slot) =>
        !IsBusy && !IsGameRunning && _library is not null && slot is { CanStoreToLibrary: true };

    /// <summary>
    /// Where the name box starts. A backup's own label beats its timestamp, since that is what the
    /// user called it.
    /// </summary>
    private string SuggestSlotName(SlotViewModel slot)
    {
        string where = SelectedBackup is { } backup
            ? (string.IsNullOrWhiteSpace(backup.Snapshot.Label) ? backup.Snapshot.Id : backup.Snapshot.Label!)
            : "";

        return where.Length > 0 ? where + " " + slot.FileName : slot.FileName;
    }

    [RelayCommand(CanExecute = nameof(CanExportSlot))]
    private async Task ExportSlotAsync()
    {
        var library = _library;
        var copies = _copyService;
        if (library is null || copies is null || IsBusy || IsGameRunning)
        {
            return;
        }

        IReadOnlyList<SlotSide> sides;
        Exception? failure = null;

        BeginBusy("Export a slot", "Reading the save folder");
        try
        {
            sides = await Task.Run(() => ReadStorableSides(copies, _meadow.Present));
        }
        catch (Exception ex)
        {
            failure = ex;
            sides = Array.Empty<SlotSide>();
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The save folder could not be read.", failure);
            return;
        }

        if (sides.Count == 0)
        {
            ShowMessage("There are no save slots to export.", "Export a slot", MessageBoxImage.Warning);
            return;
        }

        var dialog = new ExportSlotDialog(sides, FirstSlotWithASave(sides));
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var source = dialog.ChosenSource;
        var name = dialog.ChosenName;
        var fileDialog = new SaveFileDialog
        {
            Title = "Export " + source.FileName,
            Filter = "Rain World save bundle (*.rwsave)|*.rwsave|All files (*.*)|*.*",
            DefaultExt = ".rwsave",
            AddExtension = true,
            FileName = SafeFileName(name) + ".rwsave",
        };

        if (fileDialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        string destination = fileDialog.FileName;
        var progress = new Progress<string>(message => BusyMessage = message);

        BeginBusy("Exporting " + source.FileName, destination);
        try
        {
            await Task.Run(() => library.ExportSlot(
                source, name, destination, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The slot could not be exported.", failure);
            return;
        }

        ShowMessage(
            "Exported " + source.FileName + " to:\n" + destination,
            "Export a slot",
            MessageBoxImage.Information);
    }

    private bool CanExportSlot() => !IsBusy && !IsGameRunning && _library is not null && _copyService is not null;

    /// <summary>The slot it replaces is in a safety snapshot first, as with a slot copy.</summary>
    [RelayCommand(CanExecute = nameof(CanLoadSave))]
    private async Task LoadSaveAsync()
    {
        var library = _library;
        if (library is null || IsBusy || IsGameRunning)
        {
            return;
        }

        var entries = LibraryEntries.Where(item => item.IsComplete).Select(item => item.Entry).ToList();
        if (entries.Count == 0)
        {
            ShowMessage("There are no library saves to load.", "Load a library save", MessageBoxImage.Warning);
            return;
        }

        var entry = entries.FirstOrDefault(
            item => string.Equals(item.Id, SelectedLibraryEntry?.Id, StringComparison.OrdinalIgnoreCase))
            ?? entries[0];

        var target = entry.Manifest?.LastLoadedSlotRef ?? new SaveSlotRef(SaveRealm.Local, 1);

        LibraryLoadPlan? plan = null;
        Exception? failure = null;

        BeginBusy("Load a library save", "Working out what would change");
        try
        {
            plan = await Task.Run(() => library.PlanAnyLoad(entry, target));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The load could not be worked out.", failure);
            return;
        }

        // A plan that cannot run still opens the dialog, for the reason Copy Slot does: the pair
        // here is only where the pickers start.
        ModListSnapshot? modsBefore = ModsBeforeThis();

        LoadSaveDialog? dialog = null;
        dialog = new LoadSaveDialog(
            entries,
            plan!,
            library.PlanAnyLoad,
            _meadow.Present,
            () => FixMods(dialog?.SelectedEntry.Entry.Manifest?.Mods, dialog?.SourceName ?? "that save", dialog));
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var chosen = dialog.ChosenEntry;
        var chosenTarget = dialog.ChosenTarget;
        var progress = new Progress<string>(message => BusyMessage = message);

        LibraryLoadResult? result = null;

        BeginBusy("Loading " + chosen.Name, "Taking a safety snapshot");
        try
        {
            var settings = dialog.ChosenSettings;
            result = await Task.Run(
                () => library.LoadAny(chosen, chosenTarget, settings, progress, CancellationToken.None, modsBefore));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The load failed.", failure);
            return;
        }

        ReportLoadResult(result!);
    }

    private bool CanLoadSave() =>
        !IsBusy && !IsGameRunning && _library is not null && LibraryEntries.Any(item => item.IsComplete);

    /// <summary>
    /// The settings a library save carries, with no slot written at all. The save stays where it
    /// is: what lands is the ModConfigs files of the mods ticked, over the ones in the save folder.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTakeSettings))]
    private async Task TakeSettingsAsync()
    {
        var library = _library;
        var item = SelectedLibraryEntry;

        if (library is null || item is null || IsBusy || IsGameRunning)
        {
            return;
        }

        var offer = library.SettingsFor(item.Entry);
        if (offer is null || offer.Recorded.Files.Count == 0)
        {
            ShowMessage(
                $"\"{item.Name}\" carries no mod settings, so there is nothing to take.",
                "Take mod settings",
                MessageBoxImage.Warning);
            return;
        }

        // Read before the dialog, for the reason every other write reads it there: the Mods window
        // can be opened over this one, and the safety copy has to record the list from before.
        ModListSnapshot? modsBefore = ModsBeforeThis();

        var dialog = new TakeSettingsDialog(item.Name, offer);
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var chosen = dialog.Chosen;
        var progress = new Progress<string>(message => BusyMessage = message);

        SettingsWriteResult? result = null;
        Exception? failure = null;

        BeginBusy("Taking settings from " + item.Name, "Taking a safety snapshot");
        try
        {
            result = await Task.Run(
                () => library.AdoptSettings(item.Entry, chosen, progress, CancellationToken.None, modsBefore));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The settings could not be taken.", failure);
            return;
        }

        ReportSettingsResult(result!, item.Name);
    }

    private bool CanTakeSettings() =>
        !IsBusy && !IsGameRunning && _library is not null && SelectedLibraryEntry is { Entry.HasConfigs: true };

    [RelayCommand(CanExecute = nameof(CanImportSettings))]
    private async Task ImportSettingsAsync()
    {
        var service = _modConfigs;
        if (service is null || IsBusy || IsGameRunning)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Import mod settings",
            Filter = "Rain World mod settings (*.rwconfigs)|*.rwconfigs|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        await ImportSettingsFromAsync(dialog.FileName);
    }

    private async Task ImportSettingsFromAsync(string source)
    {
        var service = _modConfigs;
        if (service is null || IsBusy || IsGameRunning)
        {
            return;
        }

        string name = Path.GetFileName(source);
        ModConfigImport? import = null;
        Exception? failure = null;

        BeginBusy("Reading " + name, source);
        try
        {
            import = await Task.Run(() => service.BeginImport(source));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (import is null)
        {
            Report($"\"{name}\" could not be read.", failure);
            return;
        }

        using (import)
        {
            if (import.Offer.Recorded.Files.Count == 0)
            {
                var text = new StringBuilder($"\"{name}\" carries no mod settings this version keeps.");
                if (import.Warnings.Count > 0)
                {
                    text.Append("\n\nNotes:\n").Append(FormatList(import.Warnings));
                }

                ShowMessage(text.ToString(), "Import mod settings", MessageBoxImage.Warning);
                return;
            }

            // Read before the dialog, the same as Take: the safety copy records the list from before.
            ModListSnapshot? modsBefore = ModsBeforeThis();

            var picker = new TakeSettingsDialog(name, import.Offer);
            if (ShowDialog(picker) != true)
            {
                return;
            }

            var chosen = picker.Chosen;
            var progress = new Progress<string>(message => BusyMessage = message);
            SettingsWriteResult? result = null;
            failure = null;

            BeginBusy("Taking settings from " + name, "Taking a safety snapshot");
            try
            {
                result = await Task.Run(() => import.Apply(chosen, modsBefore, progress, CancellationToken.None));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                EndBusy();
            }

            await ReloadAsync();

            if (result is null)
            {
                Report("The settings could not be taken.", failure);
                return;
            }

            if (import.Warnings.Count > 0)
            {
                result = result with { Warnings = result.Warnings.Concat(import.Warnings).ToList() };
            }

            ReportSettingsResult(result, name);
        }
    }

    private bool CanImportSettings() =>
        !IsBusy && !IsGameRunning && _modConfigs is not null && Detail is { IsLive: true };

    [RelayCommand(CanExecute = nameof(CanExportSettings))]
    private async Task ExportSettingsAsync()
    {
        var service = _modConfigs;
        if (service is null || IsBusy || Detail is not { IsLive: true, Configs: { HasSelection: true } section })
        {
            return;
        }

        IReadOnlyList<string> chosen = section.SelectedModIds;
        string suggested = chosen.Count == 1 ? chosen[0] + " settings" : "mod settings";

        var dialog = new SaveFileDialog
        {
            Title = "Export mod settings",
            Filter = "Rain World mod settings (*.rwconfigs)|*.rwconfigs|All files (*.*)|*.*",
            DefaultExt = ModConfigArchive.Extension,
            AddExtension = true,
            FileName = SafeFileName(suggested) + ModConfigArchive.Extension,
        };

        if (dialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        string destination = dialog.FileName;
        int count = 0;
        Exception? failure = null;

        BeginBusy("Exporting mod settings", destination);
        try
        {
            count = await Task.Run(() => service.Export(destination, chosen));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The settings could not be exported.", failure);
            return;
        }

        ShowMessage(
            (count == 1 ? "1 settings file" : count + " settings files")
                + $" for {FormatMods(chosen)} exported to:\n{destination}",
            "Export mod settings",
            MessageBoxImage.Information);
    }

    private bool CanExportSettings() =>
        !IsBusy && _modConfigs is not null && Detail is { IsLive: true, Configs.HasSelection: true };

    [RelayCommand(CanExecute = nameof(CanDeleteSettings))]
    private async Task DeleteSettingsAsync()
    {
        var service = _modConfigs;
        if (service is null || IsBusy || IsGameRunning
            || Detail is not { IsLive: true, Configs: { HasSelection: true } section })
        {
            return;
        }

        IReadOnlyList<string> chosen = section.SelectedModIds;
        IReadOnlyList<ModConfigEntry> files;
        try
        {
            files = service.FilesOf(chosen);
        }
        catch (Exception ex)
        {
            Report("The settings could not be read.", ex);
            return;
        }

        if (files.Count == 0)
        {
            ShowMessage(
                "None of the ticked mods has settings in the save folder any more.",
                "Delete mod settings",
                MessageBoxImage.Warning);
            return;
        }

        string question = $"Delete the settings of {FormatMods(chosen)}?\n\n"
            + (files.Count == 1 ? "This file goes:\n" : $"These {files.Count} files go:\n")
            + FormatList(files.Select(file => file.RelativePath).ToList())
            + "\n\nA safety snapshot is taken first, and restoring it puts them back.";

        if (!AskYesNo(question, "Delete mod settings"))
        {
            return;
        }

        ModListSnapshot? modsBefore = ModsBeforeThis();
        var progress = new Progress<string>(message => BusyMessage = message);
        SettingsDeleteResult? result = null;
        Exception? failure = null;

        BeginBusy("Deleting mod settings", "Taking a safety snapshot");
        try
        {
            result = await Task.Run(() => service.Delete(chosen, modsBefore, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (result is null)
        {
            Report("The settings could not be deleted.", failure);
            return;
        }

        ReportSettingsDeleted(result, chosen);
    }

    private bool CanDeleteSettings() =>
        !IsBusy && !IsGameRunning && _modConfigs is not null && Detail is { IsLive: true, Configs.HasSelection: true };

    private void ReportSettingsDeleted(SettingsDeleteResult result, IReadOnlyList<string> mods)
    {
        var text = new StringBuilder();

        if (result.Success)
        {
            text.Append(result.SettingsDeleted == 1 ? "1 settings file" : result.SettingsDeleted + " settings files")
                .Append(" of ").Append(FormatMods(mods)).Append(" deleted.");

            if (result.SafetySnapshot is { } safety)
            {
                text.Append("\n\nSafety snapshot of your previous saves: ").Append(safety.Id);
                text.Append("\n\nRestoring it puts the settings back.");
            }

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Delete mod settings", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        ShowMessage(text.ToString(), "Delete mod settings", MessageBoxImage.Error);
    }

    private static string FormatMods(IReadOnlyList<string> ids) => ids.Count switch
    {
        0 => "no mod",
        1 => ids[0],
        2 => ids[0] + " and " + ids[1],
        _ => string.Join(", ", ids.Take(ids.Count - 1)) + " and " + ids[^1],
    };

    private void ReportSettingsResult(SettingsWriteResult result, string sourceName)
    {
        var text = new StringBuilder();

        if (result.Success)
        {
            text.Append(result.SettingsWritten == 1
                ? $"1 mod settings file was taken from \"{sourceName}\"."
                : $"{result.SettingsWritten} mod settings files were taken from \"{sourceName}\".");

            if (result.SafetySnapshot is { } safety)
            {
                text.Append("\n\nSafety snapshot of your previous saves: ").Append(safety.Id);
                text.Append("\n\nRestoring it puts the settings you had back.");
            }

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Take mod settings", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        ShowMessage(text.ToString(), "Take mod settings", MessageBoxImage.Error);
    }

    /// <summary>The bytes being replaced are kept, so this can be undone.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateEntry))]
    private async Task UpdateEntryAsync()
    {
        var library = _library;
        var copies = _copyService;
        var item = SelectedLibraryEntry;
        if (library is null || copies is null || item is null || IsBusy || IsGameRunning)
        {
            return;
        }

        var source = item.Entry.Manifest?.TakeFromSlotRef;
        if (source is null)
        {
            ShowMessage(
                "This save records no slot, so there is nothing to take it from.\n\n" +
                "Put it in a slot first, then take it back once you have played.",
                "Take from slot",
                MessageBoxImage.Warning);
            return;
        }

        var side = await Task.Run(() => copies.ReadSide(source));

        if (!side.Exists)
        {
            ShowMessage(
                source.FileName + " is not in the save folder, so there is nothing to take from it.",
                "Take from slot",
                MessageBoxImage.Warning);
            return;
        }

        var confirm = AskYesNo(
            "Replace \"" + item.Name + "\" with what is in " + source.FileName + " now?\n\n" +
            source.FileName + ": " + side.Describe() + "\n" +
            "Held now: " + item.CampaignCountText + ", " + item.SizeText + "\n\n" +
            "The save being replaced is kept, so this can be undone.",
            "Take from slot");
        if (!confirm)
        {
            return;
        }

        var progress = new Progress<string>(message => BusyMessage = message);
        Exception? failure = null;

        BeginBusy("Updating " + item.Name, "From " + source.FileName);
        try
        {
            await Task.Run(() => library.UpdateEntry(item.Entry, source, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        var id = item.Id;
        await ReloadAsync();

        if (failure is not null)
        {
            Report("The library save could not be updated.", failure);
            return;
        }

        ShowLibrarySave(id);
    }

    private bool CanUpdateEntry() =>
        !IsBusy && !IsGameRunning && _library is not null && SelectedLibraryEntry is { IsComplete: true };

    [RelayCommand(CanExecute = nameof(CanUndoUpdate))]
    private async Task UndoUpdateAsync()
    {
        var library = _library;
        var item = SelectedLibraryEntry;
        if (library is null || item is null || IsBusy)
        {
            return;
        }

        var confirm = AskYesNo(
            "Go back to the save \"" + item.Name + "\" held before it was last updated?\n\n" +
            "What is stored now is kept as the earlier save, so Undo take brings it back.",
            "Undo an update");
        if (!confirm)
        {
            return;
        }

        Exception? failure = null;

        BeginBusy("Undoing the update", item.Name);
        try
        {
            await Task.Run(() => library.UndoUpdate(item.Entry));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        var id = item.Id;
        await ReloadAsync();

        if (failure is not null)
        {
            Report("The update could not be undone.", failure);
            return;
        }

        ShowLibrarySave(id);
    }

    private bool CanUndoUpdate() =>
        !IsBusy && _library is not null && SelectedLibraryEntry is { CanUndoUpdate: true };

    /// <summary>The stored save itself is not touched.</summary>
    [RelayCommand(CanExecute = nameof(CanRenameEntry))]
    private async Task RenameEntryAsync()
    {
        var library = _library;
        var item = SelectedLibraryEntry;
        if (library is null || item is null || IsBusy)
        {
            return;
        }

        var dialog = new RenameEntryDialog(item.Name, item.NoteText);
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var name = dialog.EntryName;
        var note = dialog.EntryNote;
        Exception? failure = null;

        try
        {
            await Task.Run(() => library.RenameEntry(item.Entry, name, note));
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        var id = item.Id;
        await ReloadAsync();

        if (failure is not null)
        {
            Report("The library save could not be renamed.", failure);
            return;
        }

        ShowLibrarySave(id);
    }

    private bool CanRenameEntry() =>
        !IsBusy && _library is not null && SelectedLibraryEntry is { IsComplete: true };

    [RelayCommand(CanExecute = nameof(CanExportSave))]
    private async Task ExportSaveAsync()
    {
        var library = _library;
        var item = SelectedLibraryEntry;
        if (library is null || item is null || IsBusy)
        {
            return;
        }

        // A campaign and a whole slot are the same format under different names, and the extension
        // is what tells somebody receiving one which of the two they were sent.
        var extension = SaveLibrary.ExportExtensionFor(item.Entry);
        var title = item.Entry.IsCampaign ? "Export a campaign" : "Export a library save";

        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = item.Entry.IsCampaign
                ? "Rain World campaign (*.rwcampaign)|*.rwcampaign|All files (*.*)|*.*"
                : "Rain World save bundle (*.rwsave)|*.rwsave|All files (*.*)|*.*",
            DefaultExt = extension,
            AddExtension = true,
            FileName = SafeFileName(item.Name) + extension,
        };

        if (dialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        var destination = dialog.FileName;
        Exception? failure = null;

        BeginBusy("Exporting " + item.Name, destination);
        try
        {
            await Task.Run(() => library.ExportEntry(item.Entry, destination));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The save could not be exported.", failure);
            return;
        }

        ShowMessage(
            "Exported \"" + item.Name + "\" to:\n" + destination +
            (item.Entry.IsCampaign
                ? "\n\nThe file holds the campaign and the name, the note and its detail beside it."
                : "\n\nThe file holds the save and the name, the note and the campaigns beside it."),
            title,
            MessageBoxImage.Information);
    }

    private bool CanExportSave() =>
        !IsBusy && _library is not null && SelectedLibraryEntry is { IsComplete: true };

    /// <summary>
    /// An import never writes into the save folder, so a file from somewhere else reaches a live
    /// slot only by being loaded.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanImportSave))]
    private async Task ImportSaveAsync()
    {
        var library = _library;
        if (library is null || IsBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Import a save into the library",
            Filter = "Rain World saves (*.rwsave, *.rwcampaign, sav, online_sav)"
                + "|*.rwsave;*.rwcampaign;sav;sav2;sav3;online_sav;online_sav2;online_sav3"
                + "|Rain World save bundle (*.rwsave)|*.rwsave"
                + "|Rain World campaign (*.rwcampaign)|*.rwcampaign"
                + "|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(OwnerWindow) != true)
        {
            return;
        }

        await ImportSaveFromAsync(dialog.FileName);
    }

    private async Task ImportSaveFromAsync(string source)
    {
        var library = _library;
        if (library is null || IsBusy)
        {
            return;
        }

        LibraryImportResult? result = null;
        Exception? failure = null;

        BeginBusy("Importing", source);
        try
        {
            result = await Task.Run(() => library.ImportFile(source));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The file could not be imported.", failure);
            return;
        }

        if (!result!.Success)
        {
            ShowMessage(
                "This file was not imported.\n\n" + FormatList(result.Errors),
                "Import a save",
                MessageBoxImage.Warning);
            return;
        }

        ShowLibrarySave(result.Entry!.Id);

        if (result.Warnings.Count > 0)
        {
            ShowMessage(
                "Imported \"" + result.Entry.Name + "\".\n\nNotes:\n" + FormatList(result.Warnings),
                "Import a save",
                MessageBoxImage.Information);
        }
    }

    private bool CanImportSave() => !IsBusy && _library is not null;

    // Files dropped on the window. Each goes where its Import button would have sent it, one
    // after another, so a settings picker for one file is answered before the next starts.
    public async Task DropFilesAsync(IReadOnlyList<string> paths)
    {
        if (IsBusy || paths.Count == 0)
        {
            return;
        }

        var refused = new List<string>();

        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);

            switch (ImportableFile.Classify(path))
            {
                case ImportableKind.Save when _library is not null:
                    await ImportSaveFromAsync(path);
                    break;

                case ImportableKind.Save:
                    refused.Add(name + ": the library is not ready.");
                    break;

                case ImportableKind.ModSettings when _modConfigs is null:
                    refused.Add(name + ": no mod settings folder was found.");
                    break;

                case ImportableKind.ModSettings when IsGameRunning:
                    refused.Add(name + ": close Rain World first.");
                    break;

                case ImportableKind.ModSettings:
                    SelectLive();
                    await ImportSettingsFromAsync(path);
                    break;

                case ImportableKind.ModList when _modSync is null:
                    refused.Add(name + ": the mod list could not be read from this install.");
                    break;

                case ImportableKind.ModList:
                    ShowModSyncWindow()?.ImportList(path);
                    break;

                default:
                    refused.Add(name + ": not a file this app reads.");
                    break;
            }
        }

        if (refused.Count > 0)
        {
            ShowMessage(
                (refused.Count == paths.Count ? "Nothing was imported.\n\n" : "Some files were skipped.\n\n")
                + FormatList(refused),
                "Drop files",
                MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// The headline is built by Core, so a load that wrote to the save folder is never worded like
    /// one that refused to start.
    /// </summary>
    private void ReportLoadResult(LibraryLoadResult result)
    {
        var text = new StringBuilder();
        text.Append(result.Headline()).Append("\n\n");

        if (result.Success)
        {
            if (result.SettingsWritten > 0)
            {
                text.Append(result.SettingsWritten == 1
                    ? "1 mod settings file was written beside it.\n\n"
                    : $"{result.SettingsWritten} mod settings files were written beside it.\n\n");
            }

            if (result.SafetySnapshot is { } safety)
            {
                text.Append("Safety snapshot of your previous saves: ").Append(safety.Id).Append("\n\n");
            }

            text.Append(SteamGuidance);

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Load a library save", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        ShowMessage(text.ToString(), "Load a library save", MessageBoxImage.Error);
    }

    private void ShowLibrarySave(string id)
    {
        IsLibraryTabSelected = true;

        var match = LibraryEntries.FirstOrDefault(
            item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedLibraryEntry = match;
        }
    }

    /// <summary>Online slots only with Rain Meadow, because without it nothing writes those files.</summary>
    private static IReadOnlyList<SlotSide> ReadStorableSides(SlotCopyService copies, bool includeOnline)
    {
        var sides = new List<SlotSide>(SaveSlotRef.MaxSlot * 2);
        sides.AddRange(copies.ReadSlots(SaveRealm.Local));

        if (includeOnline)
        {
            sides.AddRange(copies.ReadSlots(SaveRealm.Online));
        }

        return sides;
    }

    private static SaveSlotRef FirstSlotWithASave(IReadOnlyList<SlotSide> sides)
    {
        foreach (var side in sides)
        {
            if (side.Exists)
            {
                return new SaveSlotRef(side.Realm, side.Slot);
            }
        }

        return new SaveSlotRef(sides[0].Realm, sides[0].Slot);
    }

    /// <summary>
    /// The one place a user's name touches a path, and the user still picks the final one in the
    /// dialog.
    /// </summary>
    private static string SafeFileName(string name)
    {
        var cleaned = new StringBuilder(name.Length);

        foreach (var character in name.Trim())
        {
            cleaned.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character);
        }

        var result = cleaned.ToString().Trim('.', ' ');
        return result.Length == 0 ? "library save" : result;
    }

    /// <summary>
    /// The headline is built by Core, so a copy that wrote to the save folder is never worded like
    /// one that refused to start.
    /// </summary>
    private void ReportCopyResult(SlotCopyResult result)
    {
        var text = new StringBuilder();
        text.Append(result.Headline()).Append("\n\n");

        if (result.Success)
        {
            if (result.SafetySnapshot is { } safety)
            {
                text.Append("Safety snapshot of your previous saves: ").Append(safety.Id).Append("\n\n");
            }

            text.Append(SteamGuidance);

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Copy save slot", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        ShowMessage(text.ToString(), "Copy save slot", MessageBoxImage.Error);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync() => await ReloadAsync();

    private bool CanRefresh() => !IsBusy && _backupService is not null;

    [RelayCommand(CanExecute = nameof(CanCreateBackup))]
    private async Task NewBackupAsync()
    {
        var service = _backupService;
        if (service is null)
        {
            return;
        }

        var dialog = new NewBackupDialog();
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var label = dialog.BackupLabel;
        var note = dialog.BackupNote;
        var progress = new Progress<string>(message => BusyMessage = message);

        BackupSnapshot? created = null;
        Exception? failure = null;

        BeginBusy("Creating backup", "Collecting files");
        try
        {
            created = await Task.Run(() => service.CreateBackup(label, note, BackupKind.Manual, progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The backup could not be created.", failure);
            return;
        }

        await ReloadAsync();
        SelectById(created!.Id);
    }

    private bool CanCreateBackup() => !IsBusy && !IsGameRunning && _backupService is not null;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (SelectedLiveHistory is not null)
        {
            await RestoreRecentSaveAsync();
            return;
        }

        var item = SelectedBackup;
        if (item is null)
        {
            return;
        }

        await RestoreSnapshotAsync(item, item.DisplayName);
    }

    [RelayCommand(CanExecute = nameof(CanRestoreRecentSave))]
    private async Task RestoreRecentSaveAsync()
    {
        var history = _liveHistory;
        var backups = _backupService;
        var item = SelectedLiveHistory;
        if (history is null || backups is null || item is null)
        {
            return;
        }

        CampaignMovePlan? plan = null;
        Exception? failure = null;
        BeginBusy("Restore campaign", "Checking the recent campaign");
        try
        {
            plan = await Task.Run(() => history.PlanRestore(item.Entry, backups));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The recent campaign could not be checked.", failure);
            return;
        }

        if (!plan!.CanWrite)
        {
            ShowMessage(FormatList(plan.Problems), "Restore campaign", MessageBoxImage.Warning);
            return;
        }

        LiveHistoryCampaign campaign = AssertSingleRecentCampaign(item.Entry);
        string campaignName = SlugcatCatalog.ForId(campaign.SlugcatId).DisplayName;
        bool confirmed = AskYesNo(
            $"Restore {campaignName} from {item.CapturedText} into {plan.TargetFileName}?\n\n"
            + $"Only {campaignName} in {plan.TargetFileName} will be replaced. Every other campaign and slot is left alone.\n\n"
            + "The whole save folder is copied to Backups first, so this can be undone.",
            "Restore campaign");
        if (!confirmed)
        {
            return;
        }

        var progress = new Progress<string>(message => BusyMessage = message);
        SaveWriteResult? result = null;
        BeginBusy("Restoring " + campaignName, "Taking a safety backup");
        try
        {
            ModListSnapshot? modsBefore = ModsBeforeThis();
            result = await Task.Run(() => history.Restore(
                item.Entry,
                backups,
                progress,
                CancellationToken.None,
                modsBefore));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            Report("The recent campaign could not be restored to " + plan.TargetFileName + ".", failure);
            return;
        }

        ReportSaveResult(result!, plan.TargetFileName);
    }

    private async Task RestoreSnapshotAsync(BackupItemViewModel item, string displayName)
    {
        var service = _backupService;
        if (service is null)
        {
            return;
        }

        if (!item.CanRestore)
        {
            ShowMessage("This snapshot is incomplete, so it cannot be restored.\n\n" + item.StateText,
                "Restore", MessageBoxImage.Warning);
            return;
        }

        RestorePlan? plan = null;
        Exception? failure = null;

        BeginBusy("Restore", "Working out what would change");
        try
        {
            plan = await Task.Run(() => service.PlanRestore(item.Snapshot));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The restore plan could not be built.", failure);
            return;
        }

        ModListSnapshot? modsBefore = ModsBeforeThis();

        RestoreConfirmDialog? dialog = null;
        dialog = new RestoreConfirmDialog(
            plan!,
            displayName,
            () => FixMods(item.Snapshot.Manifest?.Mods, displayName, dialog));
        if (ShowDialog(dialog) != true)
        {
            return;
        }

        var progress = new Progress<string>(message => BusyMessage = message);
        RestoreResult? result = null;

        BeginBusy("Restoring backup", "Taking a safety snapshot");
        try
        {
            result = await Task.Run(
                () => service.RestoreBackup(item.Snapshot, progress, CancellationToken.None, modsBefore));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        // A restore puts back every slot at once, so no library save is in the slot it was in.
        if (result?.LiveFolderModified == true)
        {
            await ReleaseAllSlotClaimsAsync();
        }

        await ReloadAsync();

        if (failure is not null)
        {
            ReportRestoreFailure(failure);
            return;
        }

        ReportRestoreResult(displayName, result!);
    }

    private bool CanRestore() =>
        !IsBusy && !IsGameRunning && _backupService is not null
        && (SelectedBackup is { CanRestore: true }
            || SelectedLiveHistory is { Backup.CanRestore: true, Entry.Campaigns.Count: 1 });

    private bool CanRestoreRecentSave() =>
        !IsBusy
        && !IsGameRunning
        && _liveHistory is not null
        && _backupService is not null
        && SelectedLiveHistory is { Backup.CanRestore: true, Entry.Campaigns.Count: 1 };

    [RelayCommand(CanExecute = nameof(CanKeepRecentSave))]
    private async Task KeepRecentSaveAsync()
    {
        var history = _liveHistory;
        var library = _library;
        var item = SelectedLiveHistory;
        if (history is null || library is null || item is null)
        {
            return;
        }

        LibraryEntry? created = null;
        Exception? failure = null;

        BeginBusy("Keeping recent campaign", "Copying it into your library");
        try
        {
            created = await Task.Run(() => history.KeepInLibrary(item.Entry, library));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        if (failure is not null)
        {
            Report("The recent campaign could not be kept in the library.", failure);
            return;
        }

        await ReloadAsync(preserveVerification: true);
        ShowLibrarySave(created!.Id);
    }

    private bool CanKeepRecentSave() =>
        !IsBusy && _liveHistory is not null && _library is not null
        && SelectedLiveHistory is { Entry.Campaigns.Count: 1 };

    private static LiveHistoryCampaign AssertSingleRecentCampaign(LiveHistoryEntry entry)
        => entry.Campaigns.Count == 1
            ? entry.Campaigns[0]
            : throw new InvalidDataException("A recent save must contain exactly one campaign.");

    /// <summary>
    /// Re-hashes each row against its own manifest, one at a time off the UI thread, so a long list
    /// fills in rather than blocking. A restore and a load both check for themselves anyway.
    /// </summary>
    private async Task VerifyAllAsync(CancellationToken token)
    {
        var service = _backupService;
        if (service is null)
        {
            return;
        }

        // Copied first: a refresh rebuilds the collections on the UI thread, and iterating a live
        // one across an await would throw when that happens.
        var pending = Backups.Where(item => item.CanRestore && item.VerifiedOk is null).ToList();

        foreach (BackupItemViewModel item in pending)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            bool ok;
            try
            {
                ok = await Task.Run(() => service.Verify(item.Snapshot).Ok, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                continue;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            item.VerifiedOk = ok;
        }

        var library = _library;
        if (library is null)
        {
            return;
        }

        var pendingEntries = LibraryEntries.Where(item => item.IsComplete && item.VerifiedOk is null).ToList();

        foreach (LibraryEntryViewModel item in pendingEntries)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            bool ok;
            try
            {
                ok = await Task.Run(() => library.VerifyEntry(item.Entry).Ok, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                continue;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            item.VerifiedOk = ok;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private void OpenFolder()
    {
        var folder = SelectedLibraryEntry?.Entry.DirectoryPath ?? SelectedBackup?.Snapshot.DirectoryPath;
        if (folder is null)
        {
            return;
        }

        try
        {
            var info = new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
            {
                UseShellExecute = true,
            };
            Process.Start(info);
        }
        catch (Exception ex)
        {
            Report("The folder could not be opened.", ex);
        }
    }

    /// <summary>Deletes whichever of the two lists has the selection.</summary>
    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task DeleteAsync()
    {
        if (SelectedLibraryEntry is not null)
        {
            await DeleteLibraryEntryAsync();
            return;
        }

        var service = _backupService;
        var item = SelectedBackup;
        if (service is null || item is null)
        {
            return;
        }

        var confirm = AskYesNo(
            "Delete this backup for good?\n\n" + item.DisplayName + "\n" + item.SizeText + "\nFolder: " + item.Snapshot.Id,
            "Delete backup");
        if (!confirm)
        {
            return;
        }

        Exception? failure = null;

        BeginBusy("Deleting backup", item.DisplayName);
        try
        {
            await Task.Run(() => service.DeleteBackup(item.Snapshot));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync(preserveVerification: true);

        if (failure is not null)
        {
            Report("The backup could not be deleted.", failure);
        }
    }

    private async Task DeleteLibraryEntryAsync()
    {
        var library = _library;
        var item = SelectedLibraryEntry;
        if (library is null || item is null)
        {
            return;
        }

        var confirm = AskYesNo(
            "Move this library save to the Recycle Bin?\n\n" + item.Name + "\n" + item.CampaignCountText + "   " + item.SizeText +
            "\nFolder: " + item.Id +
            "\n\nThe live save slots are not changed.",
            "Delete library save");
        if (!confirm)
        {
            return;
        }

        Exception? failure = null;

        BeginBusy("Deleting library save", item.Name);
        try
        {
            await Task.Run(() => library.DeleteEntry(item.Entry));
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            EndBusy();
        }

        await ReloadAsync(preserveVerification: true);

        if (failure is not null)
        {
            Report("The library save could not be deleted.", failure);
        }
    }

    private bool CanUseSelection() =>
        !IsBusy && _backupService is not null && (SelectedBackup is not null || SelectedLibraryEntry is not null);

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private async Task OpenSettingsAsync() => await ShowSettingsAsync(null);

    private bool CanOpenSettings() => !IsBusy;

    /// <summary>
    /// Reading the notes counts as having seen them, so closing the window puts the banner away
    /// the same way Got it does.
    /// </summary>
    [RelayCommand]
    private void ShowWhatsNew()
    {
        if (Updates is not { HasWhatsNew: true } updates)
        {
            return;
        }

        var window = new WhatsNewDialog(updates.WhatsNewTitle, updates.WhatsNewSections);

        if (OwnerWindow is { } owner && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        window.ShowDialog();
        updates.DismissWhatsNewCommand.Execute(null);
    }

    /// <summary>
    /// Shown rather than shown as a dialog, so a download carries on while the user goes back to
    /// the main window. It carries the same UpdateViewModel the banner does.
    /// </summary>
    [RelayCommand]
    private void OpenUpdates()
    {
        if (Updates is not { } updates)
        {
            return;
        }

        if (_updatesWindow is { } already)
        {
            already.Activate();
            return;
        }

        var window = new UpdatesDialog(new UpdatesViewModel(updates));
        _updatesWindow = window;
        window.Closed += (_, _) => _updatesWindow = null;

        if (OwnerWindow is { } owner && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        window.Show();
    }

    /// <summary>
    /// Held so a second press brings the window forward. Two would each hold their own cached list
    /// and their own armed downgrade.
    /// </summary>
    private UpdatesDialog? _updatesWindow;

    // Shown rather than shown as a dialog: installing a missing mod means leaving for Steam and
    // coming back to press Refresh.
    [RelayCommand(CanExecute = nameof(CanOpenModSync))]
    private void OpenModSync()
    {
        if (ShowModSyncWindow() is not null)
        {
            MatchSelectedMods();
        }
    }

    private bool CanOpenModSync() => !IsBusy && _modSync is not null;

    // Nothing here touches the save folder until the mods are applied, and that path does its own
    // checking, so this stays available while the game is running.
    [RelayCommand(CanExecute = nameof(CanOpenMeadow))]
    private void OpenMeadow()
    {
        if (_modSync is not { } service)
        {
            return;
        }

        var view = new MeadowViewModel(
            service,
            SyncModsFor,
            start => MeadowLauncher.Start(start, problem => ShowMessage(problem, "Rain Meadow", MessageBoxImage.Warning)),
            url => WorkshopLink.Open(url, problem => ShowMessage(problem, "Rain Meadow", MessageBoxImage.Warning)))
        {
            IsGameRunning = IsGameRunning,
        };

        // The game poll keeps ticking under the modal window, so the window learns when the game
        // it started has closed again.
        PropertyChangedEventHandler follow = (_, e) =>
        {
            if (e.PropertyName == nameof(IsGameRunning))
            {
                view.IsGameRunning = IsGameRunning;
            }
        };

        PropertyChanged += follow;
        try
        {
            ShowDialog(new MeadowDialog(view));
        }
        finally
        {
            PropertyChanged -= follow;
        }

        // The window may have turned the mod on, and the button's marker reads from this.
        _currentMods = service.ReadCurrent();
        MeadowNeedsSetup = MeadowReadiness.From(_currentMods).Step != MeadowStep.Ready;
        RebuildDetail();
    }

    private bool CanOpenMeadow() => !IsBusy && _modSync is not null;

    // Shown over the Meadow window rather than instead of it, the same way a save's mod diff is,
    // and the answer is whether anything was actually written.
    private bool SyncModsFor(ModSyncRequest request)
    {
        if (_modSync is not { } service)
        {
            return false;
        }

        var view = new ModSyncViewModel(service) { OfferLaunch = false };
        var window = new ModSyncDialog(view) { Owner = OwnerWindow };
        view.MatchWanted(request);

        // Apply is the last thing wanted from this window: the Meadow window carries on from it.
        view.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModSyncViewModel.AppliedSomething) && view.AppliedSomething)
            {
                window.Close();
            }
        };

        window.ShowDialog();
        return view.AppliedSomething;
    }

    private ModSyncViewModel? ShowModSyncWindow()
    {
        if (_modSync is not { } service)
        {
            return null;
        }

        if (_modSyncWindow is { } already)
        {
            already.Activate();
            return already.DataContext as ModSyncViewModel;
        }

        var view = new ModSyncViewModel(service) { LaunchCommand = LaunchGameCommand };
        view.ModsApplied += () => _ = CheckEnabledPatchesAsync();
        _patchesView = new ModPatchesViewModel(() => _patchCache, () => _verifiedReport, PatchSelectionChangedAsync, () => IsGameRunning)
        {
            UpdateProblem = _patchUpdateProblem,
        };
        view.Patches = _patchesView;
        var window = new ModSyncDialog(view);
        _modSyncWindow = window;
        window.Closed += (_, _) =>
        {
            _modSyncWindow = null;
            _patchesView = null;
            view.Patches = null;
        };

        if (OwnerWindow is { } owner && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        window.Show();
        return view;
    }

    // Closes the window that asked, because the mod list it is showing stops being true the moment
    // this is acted on.
    // Shown over the dialog that asked rather than instead of it, so pressing Restore is still the
    // next thing that happens. The fresh diff goes back to that dialog.
    private ModListDiff? FixMods(ModListSnapshot? recorded, string name, Window? asking)
    {
        if (_modSync is not { } service)
        {
            return null;
        }

        var view = new ModSyncViewModel(service) { OfferLaunch = false };
        var window = new ModSyncDialog(view) { Owner = asking ?? OwnerWindow };
        view.Match(recorded, name);
        window.ShowDialog();

        // The window may have written the mod list, so the reading everything else compares
        // against has to be taken again rather than reused.
        _currentMods = service.ReadCurrent();
        RebuildDetail();

        return DiffAgainstNow(recorded);
    }

    private void MatchSelectedMods()
    {
        if (_modSyncWindow?.DataContext is not ModSyncViewModel view)
        {
            return;
        }

        if (IsLibraryTabSelected && SelectedLibraryEntry is { } entry)
        {
            view.Match(entry.Entry.Manifest?.Mods, entry.Name);
            return;
        }

        if (!IsLibraryTabSelected && SelectedBackup is { } backup)
        {
            view.Match(backup.Snapshot.Manifest?.Mods, backup.LabelText);
            return;
        }

        view.Match(null, null);
    }

    private ModSyncDialog? _modSyncWindow;

    private async Task ShowSettingsAsync(string? reason)
    {
        var viewModel = new SettingsViewModel(_settingsStore, _settings, reason);
        var dialog = new SettingsDialog(viewModel);
        if (ShowDialog(dialog) != true || viewModel.Result is null)
        {
            return;
        }

        _settings = viewModel.Result;
        AdoptTheme();
        await ApplySettingsAsync();
        await PollLiveFeaturesAsync();
        await ReloadAsync();
    }

    private async Task FillInMissingPathsAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.GameSavePath))
        {
            _settings.GameSavePath = await Task.Run<string>(() =>
            {
                try
                {
                    return SavePathResolver.FindSavePath() ?? SavePathResolver.DefaultSavePath;
                }
                catch (Exception)
                {
                    return SavePathResolver.DefaultSavePath;
                }
            });
        }

        // DefaultBackupRootPath is a Path.Combine and touches no disk, so it is safe here.
        // CreateDefault is not: it probes the save folder.
        if (string.IsNullOrWhiteSpace(_settings.BackupRootPath))
        {
            _settings.BackupRootPath = AppSettings.DefaultBackupRootPath;
        }

        if (string.IsNullOrWhiteSpace(_settings.LibraryRootPath))
        {
            _settings.LibraryRootPath = AppSettings.DefaultLibraryRootPath;
        }
    }

    /// <summary>
    /// A null service means the buttons stay disabled. The folder probe runs on a worker:
    /// Directory.Exists on a share whose machine is off blocks for as long as SMB takes to give up.
    /// </summary>
    private async Task ApplySettingsAsync()
    {
        var savePath = _settings.GameSavePath ?? "";
        var backupRoot = _settings.BackupRootPath ?? "";
        var libraryRoot = _settings.LibraryRootPath ?? "";
        SavePathText = savePath.Length == 0 ? "not set" : savePath;
        BackupRootText = backupRoot.Length == 0 ? "not set" : backupRoot;
        LibraryRootText = libraryRoot.Length == 0 ? "not set" : libraryRoot;

        var ownsBusy = !IsBusy;
        if (ownsBusy)
        {
            BeginBusy("Checking the folders", savePath.Length == 0 ? "Reading the settings" : savePath);
        }

        try
        {
            await ApplySettingsCoreAsync(savePath, backupRoot, libraryRoot);
        }
        finally
        {
            if (ownsBusy)
            {
                EndBusy();
            }
        }
    }

    private async Task ApplySettingsCoreAsync(string savePath, string backupRoot, string libraryRoot)
    {
        // Checked by ModSyncService before it writes into it. Probing touches disk, so it goes on
        // the worker with the rest.
        var installPath = _settings.GameInstallPath;
        await Task.Run(() => _icons.UseInstall(installPath));

        var problem = await Task.Run(() => SettingsValidation.Validate(savePath, backupRoot, libraryRoot));
        if (problem is not null)
        {
            _backupService = null;
            ConfigProblem = problem;
        }
        else if (!await Task.Run(() => DirectoryExists(savePath)))
        {
            _backupService = null;
            ConfigProblem = "The save folder does not exist: " + savePath;
        }
        else
        {
            var built = await Task.Run<(BackupService? Service, string? Error)>(() =>
            {
                try
                {
                    // A closure rather than a value, because the mod list has to be current at the
                    // moment a snapshot is taken, not at the moment the service was built.
                    return (new BackupService(
                        savePath,
                        backupRoot,
                        _gameDetector,
                        _appVersion,
                        () => CurrentModsReader.Read(savePath, _settings.GameInstallPath)), null);
                }
                catch (Exception ex)
                {
                    return (null, ex.Message);
                }
            });

            _backupService = built.Service;
            ConfigProblem = built.Error is null ? "" : "The backup service could not be started: " + built.Error;
        }

        _copyService = _backupService?.SlotCopies;

        _liveHistory = null;
        LiveHistoryStatusText = "";
        if (_backupService is not null)
        {
            var built = await Task.Run<(LiveSaveHistory? History, string? Error)>(() =>
            {
                try
                {
                    return (new LiveSaveHistory(
                        savePath,
                        LiveSaveHistory.DefaultRootFor(savePath),
                        _appVersion), null);
                }
                catch (Exception ex)
                {
                    return (null, ex.Message);
                }
            });

            _liveHistory = built.History;
            if (built.Error is not null)
            {
                LiveHistoryStatusText = "Recent save history is unavailable: " + built.Error;
            }
        }

        _autoSync = null;
        if (_copyService is { } forSync)
        {
            try
            {
                _autoSync = new SlotAutoSync(forSync, SlotAutoSync.DefaultStatePathFor(savePath));
            }
            catch (Exception)
            {
                // Without it every switch reads as off and nothing is synced.
            }
        }

        ApplyAutoSyncStatus();

        _modSync = null;
        if (_backupService is { } forMods)
        {
            _modSync = await Task.Run<ModSyncService?>(() =>
            {
                try
                {
                    return new ModSyncService(savePath, installPath, _gameDetector, backups: forMods);
                }
                catch (Exception)
                {
                    return null;
                }
            });
        }

        _modConfigs = _backupService is { } forConfigs ? new ModConfigService(forConfigs, _appVersion) : null;

        // The library borrows the backup service's safety snapshot for its loads: no backup
        // service, no library.
        _library = null;
        if (_backupService is { } backups)
        {
            var built = await Task.Run<(SaveLibrary? Library, string? Error)>(() =>
            {
                try
                {
                    return (new SaveLibrary(backups, libraryRoot, _gameDetector, _appVersion), null);
                }
                catch (Exception ex)
                {
                    return (null, ex.Message);
                }
            });

            _library = built.Library;

            // Reported without taking the backup service down with it: a library path that will not
            // work costs the library tab alone.
            if (built.Error is not null && ConfigProblem.Length == 0)
            {
                ConfigProblem = "The library folder could not be used: " + built.Error;
            }
        }

        RaiseCommandStates();
    }

    private static bool DirectoryExists(string path)
    {
        try
        {
            return path.Length > 0 && Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task ReloadAsync(bool preserveVerification = false)
    {
        var service = _backupService;
        var library = _library;
        var keepId = SelectedBackup?.Id;
        var keepEntryId = SelectedLibraryEntry?.Id;
        var keepHistoryId = SelectedLiveHistory?.Id;
        var keepLive = IsLiveSelected;
        var backupVerification = preserveVerification
            ? Backups
                .Where(item => item.VerifiedOk.HasValue)
                .ToDictionary(item => item.Id, item => item.VerifiedOk!.Value, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var libraryVerification = preserveVerification
            ? LibraryEntries
                .Where(item => item.VerifiedOk.HasValue)
                .ToDictionary(item => item.Id, item => item.VerifiedOk!.Value, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        if (service is null)
        {
            _liveSlotData = Array.Empty<SlotMetadata>();
            _liveSizeBytes = 0;
            _liveFileCount = 0;
            _liveMeadow = null;
            _backupMeadow = new Dictionary<string, MeadowProfile>(StringComparer.OrdinalIgnoreCase);
            MeadowNeedsSetup = false;
            LiveSlots.Clear();
            Backups.Clear();
            LibraryEntries.Clear();
            LiveHistoryEntries.Clear();
            SelectedBackup = null;
            SelectedLibraryEntry = null;
            SelectedLiveHistory = null;
            IsLiveSelected = false;
            Detail = null;
            ShowActiveSlot(null);
            OnPropertyChanged(nameof(CanSwitchActiveSlot));
            RaiseListStates();
            return;
        }

        var ownsBusy = !IsBusy;
        if (ownsBusy)
        {
            BeginBusy("Refreshing", "Reading the save folder and the backup folder");
        }

        Exception? failure = null;

        try
        {
            // Everything that touches disk happens here. What comes back is enough to build every
            // view model on the dispatcher without reading again.
            var data = await Task.Run(() =>
            {
                var slots = service.ReadLiveSlots();
                var snapshots = service.ListBackups();
                var entries = library?.ListEntries() ?? Array.Empty<LibraryEntry>();
                var recent = _liveHistory?.Read()
                             ?? new LiveHistoryView(Array.Empty<LiveHistoryEntry>(), Array.Empty<string>());
                var measured = MeasureLiveFiles(service.SaveRoot, slots);
                var snapshotsForIcons = snapshots.Concat(recent.Entries.Select(entry => entry.Snapshot)).ToArray();
                _icons.Preload(CollectSlugcatIds(slots, snapshotsForIcons, entries));

                // One small json per folder, read here so that selecting a row costs nothing.
                var liveMeadow = ReadMeadow(service.SaveRoot);
                var backupMeadow = new Dictionary<string, MeadowProfile>(StringComparer.OrdinalIgnoreCase);
                foreach (var snapshot in snapshots)
                {
                    if (ReadMeadow(snapshot.DirectoryPath) is { } profile)
                    {
                        backupMeadow[snapshot.Id] = profile;
                    }
                }

                var meadow = RainMeadowDetector.Detect(service.SaveRoot, _settings.GameInstallPath);

                // The "now" side of every mod comparison the app makes.
                var mods = CurrentModsReader.Read(service.SaveRoot, _settings.GameInstallPath);
                int? activeSlot = OptionsFile.Read(service.SaveRoot).SaveSlot;

                ModConfigScan scan = ModConfigReader.Read(service.SaveRoot);
                var configs = new ModConfigSet
                {
                    ReadTheFolder = scan.ReadTheFolder,
                    Note = scan.Note,
                    Files = scan.Files
                        .Select(file => new ModConfigFile
                        {
                            RelativePath = file.RelativePath,
                            ModId = file.ModId,
                            SizeBytes = file.Length,
                        })
                        .ToList(),
                };

                return (Slots: slots, Snapshots: snapshots, Entries: entries, Recent: recent, measured.Size, measured.Count, LiveMeadow: liveMeadow, BackupMeadow: backupMeadow, Meadow: meadow, Mods: mods, Configs: configs, ActiveSlot: activeSlot);
            });

            _meadow = data.Meadow;
            MeadowNeedsSetup = MeadowReadiness.From(data.Mods).Step != MeadowStep.Ready;
            _currentMods = data.Mods;
            ShowActiveSlot(data.ActiveSlot);
            OnPropertyChanged(nameof(CanSwitchActiveSlot));
            _liveConfigs = data.Configs;
            _liveSlotData = data.Slots;
            _liveSizeBytes = data.Size;
            _liveFileCount = data.Count;
            _liveMeadow = data.LiveMeadow;
            _backupMeadow = data.BackupMeadow;

            // Local slots only. The online saves share these slot numbers, so listing both would
            // show slot 2 twice with no way to tell which is which.
            LiveSlots.Clear();
            foreach (var slot in data.Slots)
            {
                if (slot.Realm == SaveRealm.Online)
                {
                    continue;
                }

                LiveSlots.Add(new SlotViewModel(slot, _icons));
            }

            Backups.Clear();
            foreach (var snapshot in data.Snapshots)
            {
                var item = new BackupItemViewModel(snapshot, _icons);
                if (backupVerification.TryGetValue(item.Id, out bool verified))
                {
                    item.VerifiedOk = verified;
                }

                Backups.Add(item);
            }

            LibraryEntries.Clear();
            foreach (var entry in data.Entries)
            {
                var item = new LibraryEntryViewModel(entry, _icons, service.SaveRoot);
                if (libraryVerification.TryGetValue(item.Id, out bool verified))
                {
                    item.VerifiedOk = verified;
                }

                LibraryEntries.Add(item);
            }

            ReplaceLiveHistoryEntries(data.Recent);

            RestoreSelection(keepId, keepEntryId, keepHistoryId, keepLive);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            if (ownsBusy)
            {
                EndBusy();
            }

            RaiseListStates();
        }

        if (failure is not null)
        {
            Report("The save folder or the backup folder could not be read.", failure);
            return;
        }

        StartVerifySweep();
    }

    /// <summary>
    /// Any sweep still running from an earlier refresh is cancelled first, because its rows have
    /// already been replaced.
    /// </summary>
    private void StartVerifySweep()
    {
        _verifySweep?.Cancel();
        _verifySweep?.Dispose();

        var sweep = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _verifySweep = sweep;

        // Deliberately not awaited. The list is usable while this fills the state column in.
        _ = VerifyAllAsync(sweep.Token);
    }

    private BackupItemViewModel? FindById(string? id) =>
        id is null ? null : Backups.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    private void SelectById(string id)
    {
        var match = FindById(id);
        if (match is not null)
        {
            SelectedBackup = match;
        }
    }

    private void ReplaceLiveHistoryEntries(LiveHistoryView view)
    {
        LiveHistoryEntries.Clear();
        foreach (LiveHistoryEntry entry in view.Entries)
        {
            LiveHistoryEntries.Add(new LiveHistoryItemViewModel(entry, _icons));
        }

        if (view.Warnings.Count > 0)
        {
            LiveHistoryStatusText = view.Warnings.Count == 1
                ? view.Warnings[0]
                : view.Warnings.Count + " recent saves could not be read.";
        }
        else if (!IsGameRunning)
        {
            LiveHistoryStatusText = "";
        }
    }

    private void RestoreSelection(string? keepId, string? keepEntryId, string? keepHistoryId, bool keepLive)
    {
        LibraryEntryViewModel? entry = null;
        BackupItemViewModel? backup = null;
        LiveHistoryItemViewModel? recent = null;

        if (!keepLive)
        {
            entry = FindEntryById(keepEntryId);
            if (entry is null)
            {
                recent = FindHistoryById(keepHistoryId);
                if (recent is null)
                {
                    backup = FindById(keepId);
                }
            }
        }

        _movingSelection = true;
        try
        {
            IsLiveSelected = entry is null && recent is null && backup is null;
            SelectedBackup = backup;
            SelectedLibraryEntry = entry;
            SelectedLiveHistory = recent;
        }
        finally
        {
            _movingSelection = false;
        }

        RebuildDetail();
    }

    private LibraryEntryViewModel? FindEntryById(string? id) =>
        id is null
            ? null
            : LibraryEntries.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    private LiveHistoryItemViewModel? FindHistoryById(string? id) =>
        id is null
            ? null
            : LiveHistoryEntries.FirstOrDefault(
                item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A file that cannot be measured is left out rather than reported.</summary>
    private static (long Size, int Count) MeasureLiveFiles(string saveRoot, IReadOnlyList<SlotMetadata> slots)
    {
        long size = 0;
        var count = 0;

        foreach (var slot in slots)
        {
            if (string.IsNullOrWhiteSpace(slot.FileName))
            {
                continue;
            }

            try
            {
                var file = new FileInfo(Path.Combine(saveRoot, slot.FileName));
                if (file.Exists)
                {
                    size += file.Length;
                    count++;
                }
            }
            catch (Exception)
            {
            }
        }

        return (size, count);
    }

    /// <summary>Null when the folder holds no meadow.json, which is the ordinary case.</summary>
    private static MeadowProfile? ReadMeadow(string folder)
    {
        try
        {
            var path = Path.Combine(folder, MeadowProfile.FileName);
            return File.Exists(path) ? MeadowProfile.Read(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Every slugcat id on screen after this refresh, so the portraits are decoded on the worker
    /// rather than one file at a time while the list is built.
    /// </summary>
    private static IEnumerable<string> CollectSlugcatIds(
        IReadOnlyList<SlotMetadata> liveSlots,
        IReadOnlyList<BackupSnapshot> snapshots,
        IReadOnlyList<LibraryEntry> entries)
    {
        foreach (var slot in liveSlots)
        {
            foreach (var campaign in slot.Campaigns)
            {
                yield return campaign.SlugcatId;
            }
        }

        foreach (var snapshot in snapshots)
        {
            var slots = snapshot.Manifest?.Slots;
            if (slots is null)
            {
                continue;
            }

            foreach (var slot in slots)
            {
                foreach (var campaign in slot.Campaigns)
                {
                    yield return campaign.SlugcatId;
                }
            }
        }

        foreach (var entry in entries)
        {
            if (entry.Manifest?.Metadata is not { } metadata)
            {
                continue;
            }

            foreach (var campaign in metadata.Campaigns)
            {
                yield return campaign.SlugcatId;
            }
        }
    }

    // async void, so nothing can observe a failure here. PollGameAsync is written not to throw.
    private async void OnGameTimerTick(object? sender, EventArgs e) => await PollGameAsync();

    /// <summary>
    /// The await does not capture the dispatcher. A poll still inside the process enumeration when
    /// the window closes would otherwise resume by posting to a dispatcher that has shut down,
    /// which throws on the thread pool where App.DispatcherUnhandledException cannot reach it.
    /// </summary>
    private async Task PollGameAsync()
    {
        if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0)
        {
            return;
        }

        var token = _shutdown.Token;

        try
        {
            var detector = _gameDetector;
            var poll = await Task.Run(() =>
            {
                bool running = detector.IsGameRunning(out _);
                bool synced = false;

                // Before recent save history looks, so a synced file is captured as it now is.
                if (_autoSync is { } autoSync && Volatile.Read(ref _busyDepth) == 0)
                {
                    try
                    {
                        synced = autoSync.Check(token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // Each slot reports its own failure. This only guards the poll itself.
                    }
                }

                LiveHistoryView? recent = null;
                string recentStatus = "";

                if (running && _liveHistory is { } history)
                {
                    try
                    {
                        LiveHistoryObservation observation = history.Observe(token);
                        if (observation.Captured is { } captured)
                        {
                            recent = history.Read();
                            recentStatus = "Recent save captured "
                                           + captured.CapturedUtc.ToLocalTime().ToString("HH:mm:ss");
                        }
                        else if (observation.Warnings.Count > 0)
                        {
                            recentStatus = observation.Warnings[0];
                        }
                        else
                        {
                            recentStatus = "Recent save history is watching for the next stable game save.";
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        recentStatus = "Recent save history could not check the save folder: " + ex.Message;
                    }
                }
                else
                {
                    _liveHistory?.Reset();
                }

                return (Running: running, Recent: recent, RecentStatus: recentStatus, Synced: synced);
            }, token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
            {
                return;
            }

            ApplyGameState(
                poll.Running,
                poll.Running
                    ? "Rain World is running - close it before backing up or restoring"
                    : GameClosedStatus,
                poll.Recent,
                poll.RecentStatus,
                poll.Synced);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            ApplyGameState(false, "Could not check whether Rain World is running", null, "");
        }
        finally
        {
            Interlocked.Exchange(ref _pollInFlight, 0);
        }
    }

    /// <summary>Called from a worker. Drops the result when no dispatcher is left to write to.</summary>
    private void ApplyGameState(
        bool running,
        string status,
        LiveHistoryView? recent,
        string recentStatus,
        bool synced = false)
    {
        void Apply()
        {
            ApplyAutoSyncStatus();
            if (synced && !IsBusy && _backupService is not null)
            {
                _ = ReloadAsync(preserveVerification: true);
            }

            string? selectedHistoryId = SelectedLiveHistory?.Id;
            IsGameRunning = running;
            GameStatusText = status;
            LiveHistoryStatusText = recentStatus;

            if (recent is not null)
            {
                ReplaceLiveHistoryEntries(recent);
                SelectedLiveHistory = FindHistoryById(selectedHistoryId);
                RaiseListStates();
            }
        }

        if (_shutdown.IsCancellationRequested)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Apply();
            return;
        }

        try
        {
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                dispatcher.BeginInvoke(Apply);
            }
        }
        catch (InvalidOperationException)
        {
            // The dispatcher finished shutting down between the check and the post.
        }
    }

    /// <summary>One per slot, slot 1 first. The live view's slot rows bind to these.</summary>
    public IReadOnlyList<SlotAutoSyncViewModel> AutoSyncSlots { get; }

    private void SetAutoSync(int slot, bool enabled)
    {
        // Posted, so the switch can be set back after its own binding update has finished.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            _ = SetAutoSyncAsync(slot, enabled);
        }
        else
        {
            dispatcher.BeginInvoke(() => _ = SetAutoSyncAsync(slot, enabled));
        }
    }

    private async Task SetAutoSyncAsync(int slot, bool enabled)
    {
        string? problem = null;
        Exception? failure = null;

        try
        {
            if (_autoSync is not { } sync)
            {
                return;
            }

            if (!enabled)
            {
                sync.SetEnabled(slot, false);
                return;
            }

            if (sync.IsEnabled(slot))
            {
                return;
            }

            if (IsBusy)
            {
                problem = "Autosync was not turned on, because another action is still running.";
                return;
            }

            SlotAutoSyncStart plan;
            BeginBusy("Autosync", "Reading both saves");
            try
            {
                plan = await Task.Run(() => sync.PlanStart(slot));
            }
            finally
            {
                EndBusy();
            }

            SlotAutoSync.SyncDirection keep = plan.Suggested;
            if (plan.NeedsChoice)
            {
                var dialog = new AutoSyncStartDialog(plan, _icons);
                if (ShowDialog(dialog) != true)
                {
                    return;
                }

                keep = dialog.ChosenDirection;
            }

            bool wrote = false;
            SlotAutoSyncStatus status;
            BeginBusy("Turning on Autosync", "Taking a backup");
            try
            {
                status = await Task.Run(() => sync.Start(plan, keep, out wrote));
            }
            finally
            {
                EndBusy();
            }

            if (wrote)
            {
                await ReloadAsync(preserveVerification: true);
            }

            if (status.State == SlotAutoSyncState.Failed)
            {
                problem = status.Text;
            }
        }
        catch (Exception ex)
        {
            problem = enabled ? "Autosync could not be turned on." : "Autosync could not be turned off.";
            failure = ex;
        }
        finally
        {
            ApplyAutoSyncStatus();
        }

        if (problem is not null)
        {
            Report(problem, failure);
        }
    }

    // Runs on a worker while the Game Hook holds the game just before it loads this slot.
    private LiveSaveSyncResult SyncSlotForGame(int slot, CancellationToken ct)
    {
        if (_autoSync is not { } sync)
        {
            return new LiveSaveSyncResult { Message = "Autosync is not available." };
        }

        if (Volatile.Read(ref _busyDepth) != 0)
        {
            return new LiveSaveSyncResult { Message = "Companion was busy, so the save loaded as it was." };
        }

        SlotAutoSyncStatus status = sync.SyncNow(slot, out bool wrote, ct);
        ApplyGameSync(wrote);
        return new LiveSaveSyncResult { Wrote = wrote, Message = status.Text.Length > 0 ? status.Text : "Autosync is off." };
    }

    private void ApplyGameSync(bool wrote)
    {
        void Apply()
        {
            ApplyAutoSyncStatus();
            if (wrote && !IsBusy && _backupService is not null)
            {
                _ = ReloadAsync(preserveVerification: true);
            }
        }

        var dispatcher = Application.Current?.Dispatcher;
        try
        {
            if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                dispatcher.BeginInvoke(Apply);
            }
        }
        catch (InvalidOperationException)
        {
            // The dispatcher finished shutting down between the check and the post.
        }
    }

    private void ApplyAutoSyncStatus()
    {
        foreach (SlotAutoSyncViewModel item in AutoSyncSlots)
        {
            SlotAutoSync? sync = _autoSync;
            item.Apply(
                sync?.IsEnabled(item.Slot) ?? false,
                sync?.StatusFor(item.Slot) ?? new SlotAutoSyncStatus(item.Slot, SlotAutoSyncState.Off, ""));
        }
    }

    // Counted, because the Game Hook timer can start its own busy work while a user action is busy.
    private int _busyDepth;

    private void BeginBusy(string title, string message)
    {
        BusyTitle = title;
        BusyMessage = message;
        _busyDepth++;
        IsBusy = true;
    }

    private void EndBusy()
    {
        if (_busyDepth > 0)
        {
            _busyDepth--;
        }

        if (_busyDepth > 0)
        {
            return;
        }

        IsBusy = false;
        BusyTitle = "";
        BusyMessage = "";
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        NewBackupCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        RestoreRecentSaveCommand.NotifyCanExecuteChanged();
        KeepRecentSaveCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
        CopySlotCommand.NotifyCanExecuteChanged();
        ExportSlotCommand.NotifyCanExecuteChanged();
        LoadSaveCommand.NotifyCanExecuteChanged();
        UpdateEntryCommand.NotifyCanExecuteChanged();
        UndoUpdateCommand.NotifyCanExecuteChanged();
        TakeSettingsCommand.NotifyCanExecuteChanged();
        RenameEntryCommand.NotifyCanExecuteChanged();
        ImportSaveCommand.NotifyCanExecuteChanged();
        ExportSaveCommand.NotifyCanExecuteChanged();
        BeginEditCommand.NotifyCanExecuteChanged();
        SaveEditsCommand.NotifyCanExecuteChanged();
        StoreCampaignCommand.NotifyCanExecuteChanged();
        ExportCampaignCommand.NotifyCanExecuteChanged();
        SendCampaignCommand.NotifyCanExecuteChanged();
        ApplyDevourmentContentsCommand.NotifyCanExecuteChanged();
        DeleteCampaignCommand.NotifyCanExecuteChanged();
        DeleteSlotCommand.NotifyCanExecuteChanged();
        RepairSaveCommand.NotifyCanExecuteChanged();
        StoreWholeSlotCommand.NotifyCanExecuteChanged();
        OpenModSyncCommand.NotifyCanExecuteChanged();
    }

    private void RaiseListStates()
    {
        OnPropertyChanged(nameof(HasLiveSlots));
        OnPropertyChanged(nameof(HasNoLiveSlots));
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(HasNoBackups));
        OnPropertyChanged(nameof(BackupCountText));
        OnPropertyChanged(nameof(HasLibraryEntries));
        OnPropertyChanged(nameof(HasNoLibraryEntries));
        OnPropertyChanged(nameof(LibraryCountText));
        OnPropertyChanged(nameof(HasLiveHistoryEntries));
        OnPropertyChanged(nameof(HasNoLiveHistoryEntries));
        OnPropertyChanged(nameof(LiveHistoryCountText));
        OnPropertyChanged(nameof(LiveSummaryText));
        OnPropertyChanged(nameof(LiveOnlineText));
        OnPropertyChanged(nameof(LiveAccessibleName));

        // Whether there is anything to load is not a property any attribute can watch.
        LoadSaveCommand.NotifyCanExecuteChanged();
    }

    private void ReportRestoreResult(string displayName, RestoreResult result)
    {
        var safetyName = result.SafetySnapshot?.Id ?? "none was recorded";
        var text = new StringBuilder();

        text.Append(result.Headline()).Append("\n\n");

        if (result.Success)
        {
            text.Append("Restored from: ").Append(displayName).Append('\n');
            text.Append("Safety snapshot of your previous save: ").Append(safetyName).Append("\n\n");
            text.Append(SteamGuidance);

            if (result.Warnings.Count > 0)
            {
                text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
            }

            ShowMessage(text.ToString(), "Restore", MessageBoxImage.Information);
            return;
        }

        text.Append(FormatList(result.Errors));

        if (result.Warnings.Count > 0)
        {
            text.Append("\n\nNotes:\n").Append(FormatList(result.Warnings));
        }

        if (result.LiveFolderModified && result.SafetySnapshot is not null)
        {
            text.Append("\n\nTo put the save folder back as it was, select backup ")
                .Append(safetyName)
                .Append(" in the list and restore it.");
        }

        ShowMessage(text.ToString(), "Restore", MessageBoxImage.Error);
    }

    /// <summary>
    /// An exception out of RestoreBackup carries no result, and the restore may already have
    /// overwritten the save folder, so the safety snapshot is found in the refreshed list instead.
    /// </summary>
    private void ReportRestoreFailure(Exception failure)
    {
        if (failure is GameRunningException running)
        {
            ReportGameRunning(running);
            return;
        }

        var text = new StringBuilder("The restore failed.\n\n");
        text.Append(failure.Message);

        var safety = Backups.FirstOrDefault(backup => backup.Snapshot.Kind == BackupKind.PreRestoreSafety);
        if (safety is not null)
        {
            text.Append("\n\nThe save folder may be part restored. The safety snapshot taken before the restore is ")
                .Append(safety.Id)
                .Append(". Restoring it puts the save folder back as it was.");
        }

        ShowMessage(text.ToString(), "Restore", MessageBoxImage.Error);
    }

    private void ReportGameRunning(GameRunningException ex)
    {
        ShowMessage(
            ex.ProcessName + " is running. Close Rain World and try again.\n\n" +
            "Backups and restores are blocked while the game is open because it writes to the save files.",
            "Rain World is running",
            MessageBoxImage.Warning);
    }

    /// <summary>
    /// Every command failure lands here, so an IOException reads as a message instead of ending
    /// the app. A refusal this app worked out itself passes a null exception.
    /// </summary>
    private void Report(string headline, Exception? ex)
    {
        if (ex is GameRunningException running)
        {
            ReportGameRunning(running);
            return;
        }

        string text = ex is null ? headline : headline + "\n\n" + ex.Message;

        ShowMessage(text, AppInfo.DisplayName, MessageBoxImage.Error);
    }

    private static string FormatList(IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return "No details were reported.";
        }

        const int limit = 20;
        var text = new StringBuilder();
        for (var i = 0; i < items.Count && i < limit; i++)
        {
            text.Append("  ").Append(items[i]).Append('\n');
        }

        if (items.Count > limit)
        {
            text.Append("  and ").Append(items.Count - limit).Append(" more");
        }

        return text.ToString().TrimEnd('\n');
    }

    private static Window? OwnerWindow
    {
        get
        {
            var window = Application.Current?.MainWindow;
            return window is not null && window.IsLoaded ? window : null;
        }
    }

    // The Game Hook timer still ticks under a modal confirmation, before the action sets IsBusy.
    private static int s_openDialogs;

    private static bool IsDialogOpen => s_openDialogs > 0;

    private static bool? ShowDialog(Window dialog)
    {
        var owner = OwnerWindow;
        if (owner is not null && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
        }

        s_openDialogs++;
        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            s_openDialogs--;
        }
    }

    private static void ShowMessage(string message, string title, MessageBoxImage icon)
    {
        var owner = OwnerWindow;
        if (owner is not null)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, icon);
        }
    }

    private static bool AskYesNo(string message, string title)
    {
        var owner = OwnerWindow;
        s_openDialogs++;
        try
        {
            var result = owner is not null
                ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            return result == MessageBoxResult.Yes;
        }
        finally
        {
            s_openDialogs--;
        }
    }

    private enum SaveListTab
    {
        Library,
        Recent,
        Backups,
    }
}
