using System.IO;
using System.Linq;

using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.Core.Mods;
using RainWorldCompanion.Core.Telemetry;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.ViewModels;

public sealed partial class MainViewModel
{
    private ModPatchesViewModel? _patchesView;
    private int _patchActiveCount = -1;
    private readonly PatchCounts _patchCounts = new();
    private ModPatchReport? _gameReport;
    private ModPatchReport? _verifiedReport;
    private PatchCache _patchCache = new();
    private int _patchRead;
    private string _patchUpdateStatus = "Not checked";
    private string _patchUpdateProblem = "";
    private DateTimeOffset _nextPatchCheck;
    private HashSet<string> _checkedPatchMods = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _requestedPatchMods;
    private Task _patchCheck = Task.CompletedTask;

    public bool HasPatchCount => _patchActiveCount >= 0;

    public string PatchCountText => _patchActiveCount == 1 ? "1 patch active" : $"{_patchActiveCount} patches active";

    private async Task RefreshPatchCacheAsync()
    {
        int read = ++_patchRead;
        try
        {
            var cache = await Task.Run(PatchCache.Read, _shutdown.Token);
            if (read != _patchRead || _shutdown.IsCancellationRequested) return;
            _patchCache = cache;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            if (read != _patchRead || _shutdown.IsCancellationRequested) return;
            _patchUpdateProblem = "Could not read downloaded mod patches. " + error.GetBaseException().Message;
        }

        RefreshPatchDisplay();
    }

    private void RefreshPatchDisplay()
    {
        _verifiedReport = _patchCache.Match(_gameReport);
        int count = _gameReport is { Patches.Length: > 0 } report
            ? report.Patches.Count(p => p.State == "active")
            : -1;

        if (count != _patchActiveCount)
        {
            _patchActiveCount = count;
            OnPropertyChanged(nameof(HasPatchCount));
            OnPropertyChanged(nameof(PatchCountText));
        }

        if (_patchesView is { } view)
        {
            view.UpdateProblem = _patchUpdateProblem;
            view.Refresh();
        }
    }

    private async Task CheckEnabledPatchesAsync()
    {
        if (!_settings.CompanionGameHookAutomaticSetup || _shutdown.IsCancellationRequested) return;
        string savePath = _settings.GameSavePath;
        string? installPath = _settings.GameInstallPath;
        if (string.IsNullOrWhiteSpace(savePath) || string.IsNullOrWhiteSpace(installPath)) return;
        try
        {
            var options = await Task.Run(() => OptionsFile.Read(savePath), _shutdown.Token);
            if (options.Read && savePath == _settings.GameSavePath && installPath == _settings.GameInstallPath)
            {
                if (_patchUpdateProblem.Length > 0 && _patchCheck.IsCompleted)
                    _nextPatchCheck = DateTimeOffset.MinValue;
                await CheckPatchPacksAsync(options.EnabledModIds);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    private Task CheckPatchPacksAsync(IReadOnlyList<string> enabled)
    {
        if (!_settings.CompanionGameHookAutomaticSetup || _shutdown.IsCancellationRequested) return Task.CompletedTask;
        if (DateTimeOffset.UtcNow >= _nextPatchCheck || !_checkedPatchMods.SetEquals(enabled))
        {
            _checkedPatchMods = new HashSet<string>(enabled, StringComparer.OrdinalIgnoreCase);
            _nextPatchCheck = DateTimeOffset.UtcNow.AddHours(6);
            _requestedPatchMods = _checkedPatchMods;
            if (_patchCheck.IsCompleted) _patchCheck = DownloadPatchPacksAsync();
        }
        return _patchCheck;
    }

    private async Task DownloadPatchPacksAsync()
    {
        var token = _shutdown.Token;
        while (_requestedPatchMods is { } enabled && _settings.CompanionGameHookAutomaticSetup && !token.IsCancellationRequested)
        {
            _requestedPatchMods = null;
            _patchUpdateProblem = "";
            try
            {
                _patchUpdateStatus = await Task.Run(async () =>
                {
                    if (enabled.Count == 0) return "No enabled mods";
                    if (PatchPackInstallation.Key() is not { } key)
                        throw new InvalidDataException("The patch verification key is missing.");
                    PatchPackUpdater.RecordCompanion(PatchPackInstallation.Folder, AppContext.BaseDirectory);
                    var updater = new PatchPackUpdater(_modHttp, key, PatchPackInstallation.Folder, PatchPackInstallation.Open);
                    int staged = await updater.CheckAsync(enabled, token);
                    if (!updater.CatalogAvailable)
                        throw new InvalidDataException("The patch catalog is unavailable.");
                    return staged switch
                    {
                        0 => "No new patch downloads",
                        1 => "One mod update ready for next launch",
                        _ => $"Updates for {staged} mods ready for next launch"
                    };
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                _patchUpdateStatus = _patchUpdateProblem =
                    "Could not update mod patches. " + error.GetBaseException().Message;
            }

            // A failure for one mod can leave other verified packs ready for launch.
            await RefreshPatchCacheAsync();
        }
    }

    private async Task PatchSelectionChangedAsync(bool resume)
    {
        await RefreshPatchCacheAsync();
        if (resume)
        {
            _nextPatchCheck = DateTimeOffset.MinValue;
            await CheckEnabledPatchesAsync();
        }
    }
}
