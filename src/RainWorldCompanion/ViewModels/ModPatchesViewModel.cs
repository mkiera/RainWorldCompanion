using System.Linq;
using System.Text;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.ViewModels;

public sealed partial class ModPatchItemViewModel : ObservableObject
{
    private readonly ModPatchesViewModel _owner;

    internal ModPatchItemViewModel(
        ModPatchesViewModel owner,
        PatchDefinition definition,
        string stateText,
        string stateKind,
        string reasonText,
        bool turnedOff,
        bool canToggle,
        bool isActive)
    {
        _owner = owner;
        Id = definition.Id;
        Beta = definition.Beta;
        Name = Beta ? $"Beta: {definition.Name}" : definition.Name;
        Description = definition.Description;
        RevisionText = $"Revision {definition.Revision}";
        StateText = stateText;
        StateKind = stateKind;
        ReasonText = reasonText;
        TurnedOff = turnedOff;
        CanToggle = canToggle;
        IsActive = isActive;
    }

    private bool Beta { get; }

    public string Id { get; }

    public string Name { get; }

    public string Description { get; }

    public string RevisionText { get; }

    public string StateText { get; }

    public string StateKind { get; }

    public string ReasonText { get; }

    public bool TurnedOff { get; }

    public bool CanToggle { get; }

    public bool IsActive { get; }

    public string ToggleText => TurnedOff ? "Turn on" : "Turn off";

    public string ToggleAccessibleName => $"{ToggleText} {Name}";

    [RelayCommand]
    private void Toggle() => _owner.SetDisabled(Id, !TurnedOff, Beta);
}

public sealed partial class ModPatchGroupViewModel : ObservableObject
{
    private readonly ModPatchesViewModel _owner;

    internal ModPatchGroupViewModel(
        ModPatchesViewModel owner,
        string modId,
        string name,
        IReadOnlyList<ModPatchItemViewModel> patches,
        bool live)
    {
        _owner = owner;
        ModId = modId;
        Name = name;
        Patches = patches;
        Live = live;
        ActiveCount = patches.Count(p => p.IsActive);
    }

    public string ModId { get; }

    public string Name { get; }

    public IReadOnlyList<ModPatchItemViewModel> Patches { get; }

    public bool Live { get; }

    public int ActiveCount { get; }

    public string CountText => Patches.Count == 0
        ? CanResumeUpdates ? "Updates paused" : "Patches"
        : Live
            ? $"{ActiveCount} of {ModPatchesViewModel.Count(Patches.Count)} active"
            : ModPatchesViewModel.Count(Patches.Count);

    public string PackText { get; internal set; } = "";

    public bool CanRollback { get; internal set; }

    public string RollbackText { get; internal set; } = "";

    public string RollbackHint { get; internal set; } = "";

    public bool CanResumeUpdates { get; internal set; }

    [RelayCommand]
    private Task RollbackAsync() => _owner.ChangePackAsync(ModId, resume: false);

    [RelayCommand]
    private Task ResumeUpdatesAsync() => _owner.ChangePackAsync(ModId, resume: true);
}

public sealed partial class ModPatchesViewModel : ObservableObject
{
    private const string All = "*";
    private const string RestartText = "Changes apply the next time Rain World starts.";

    private readonly Func<PatchCache> _known;
    private readonly Func<bool, Task> _changed;
    private readonly Func<bool> _gameRunning;
    private readonly Func<ModPatchReport?> _report;

    internal ModPatchesViewModel(Func<PatchCache> known, Func<ModPatchReport?> report,
        Func<bool, Task> changed, Func<bool> gameRunning)
    {
        _known = known;
        _changed = changed;
        _gameRunning = gameRunning;
        _report = report;
        Refresh();
    }

    private readonly List<ModPatchGroupViewModel> _groups = new();

    [ObservableProperty]
    private ModPatchGroupViewModel? selected;

    [ObservableProperty]
    private string summaryText = "";

    [ObservableProperty]
    private string noteText = "";

    [ObservableProperty]
    private string problemText = "";

    [ObservableProperty]
    private string updateProblem = "";

    [ObservableProperty]
    private string actionError = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllToggleText))]
    private bool allOff;

    public string AllToggleText => AllOff ? "Turn all patches on" : "Turn all patches off";

    public Func<string, ModSyncRowViewModel?>? InstalledMod { get; set; }

    public event EventHandler? Rebuilt;

    internal static string Count(int count) => count == 1 ? "1 patch" : $"{count} patches";

    public ModPatchGroupViewModel? GroupFor(string modId) =>
        _groups.FirstOrDefault(g => string.Equals(g.ModId, modId, StringComparison.OrdinalIgnoreCase));

    public void Refresh()
    {
        var known = _known();
        ModPatchReport? report = _report();

        string[] disabled;
        string[] optIns = [];
        try
        {
            disabled = PatchPreferences.Read();
            optIns = PatchPackInstallation.BetaOptIns();
        }
        catch (Exception ex)
        {
            disabled = [All];
            ActionError = "Could not read patch settings. " + ex.GetBaseException().Message;
        }

        bool allOffNow = disabled.Contains(All, StringComparer.Ordinal);
        bool live = report is { Patches.Length: > 0 };

        var statuses = report?.Patches.ToDictionary(p => p.Definition.Id, StringComparer.Ordinal);
        string? keep = Selected?.ModId;
        _groups.Clear();

        foreach (var (modId, files) in known.Files)
        {
            var row = InstalledMod?.Invoke(modId);
            if (row is null || (files.Withdrawn && files.Pending == 0 && !files.Pinned)) continue;
            var items = files.Definitions
                .OrderBy(d => d.Number)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => BuildItem(d, statuses?.GetValueOrDefault(d.Id), row.IsOn,
                    files.Pending > 0 && files.Problem.Length == 0, disabled, optIns, allOffNow))
                .ToList();

            var group = new ModPatchGroupViewModel(this, modId, row.Name, items, live);
            DescribePack(group, files, row.IsOn);
            _groups.Add(group);
        }

        Selected = keep is null ? null : GroupFor(keep);
        AllOff = allOffNow;
        ProblemText = report?.Problem ?? "";

        int total = _groups.Sum(g => g.Patches.Count);
        if (live)
        {
            SummaryText = $"{_groups.Sum(g => g.ActiveCount)} of {Count(total)} active";
            NoteText = RestartText;
        }
        else
        {
            SummaryText = $"{Count(total)} for your mods";
            NoteText = _gameRunning() ? RestartText :
                "Start Rain World with Companion Game Hook to see which patches are active.";
        }

        Rebuilt?.Invoke(this, EventArgs.Empty);
    }

    private ModPatchItemViewModel BuildItem(
        PatchDefinition definition,
        ModPatchStatus? status,
        bool enabled,
        bool pending,
        string[] disabled,
        string[] optIns,
        bool allOffNow)
    {
        bool turnedOff = PatchPackInstallation.TurnedOff(definition, disabled, optIns);
        bool active = status?.State == "active";
        string text;
        string kind;
        string reason;

        if (turnedOff || allOffNow)
        {
            if (active)
            {
                text = "Turns off at next start";
                kind = "warn";
                reason = "Still active in the running game. It stops the next time Rain World starts.";
            }
            else
            {
                text = "Turned off";
                kind = "off";
                reason = allOffNow ? "All patches are turned off." :
                    definition.Beta ? "Beta patches are off by default. Turn this one on to test it." : "You turned this patch off.";
            }
        }
        else if (status is null)
        {
            (text, kind) = !enabled ? ("Mod off", "skip")
                : _gameRunning() ? ("Waiting for restart", "warn")
                : pending ? ("Ready for next launch", "unknown")
                : ("Not checked", "unknown");
            reason = "";
        }
        else
        {
            (text, kind, reason) = status.State switch
            {
                "active" => ("Active", "ok", ""),
                "disabled" => ("Turns on at next start", "warn",
                    "Turned off in the running game. It applies the next time Rain World starts."),
                "skipped" when status.Reason == ModPatchStatus.WaitingForPeers =>
                    ("Waiting for players", "warn", status.Reason),
                "failed" => ("Failed", "danger",
                    status.Reason.Length > 0 ? status.Reason : "The patch could not be applied."),
                _ => ("Skipped", "skip",
                    status.Reason.Length > 0 ? status.Reason : "The running game did not need this patch."),
            };
        }

        return new ModPatchItemViewModel(this, definition, text, kind, reason, turnedOff, !allOffNow, active);
    }

    private static void DescribePack(ModPatchGroupViewModel group, PatchFiles files, bool enabled)
    {
        var text = new StringBuilder();
        if (files.Problem.Length > 0)
            text.Append(files.Problem);
        else if (files.Withdrawn)
            text.Append("These patches have been withdrawn.");
        else if (files.Pending > 0)
            text.Append($"Revision {files.Pending} is ready for the next start with this mod enabled.");
        else if (files.Active > 0)
            text.Append($"Downloaded revision {files.Active}.");
        else if (!files.Pinned)
            text.Append(enabled ? "Waiting for a patch download." : "Enable this mod to download its patches.");

        if (files.Pinned)
            text.Append(" Automatic updates are paused for this mod.");

        group.PackText = text.ToString().Trim();
        group.CanResumeUpdates = files.Pinned;
        if (files.Withdrawn) return;
        if (files.Pending > 0)
        {
            group.CanRollback = true;
            group.RollbackText = "Cancel update";
            group.RollbackHint = "Cancel this download for the next launch and pause updates for this mod.";
        }
        else if (files.Active > 0)
        {
            group.CanRollback = true;
            group.RollbackText = files.Previous > 0 ? $"Roll back to revision {files.Previous}" : "Remove downloaded patches";
            group.RollbackHint = (files.Previous > 0 ? "Use the earlier revision" : "Remove this mod’s patches")
                + " and pause updates for this mod. Applies when Rain World next starts.";
        }
    }

    internal void SetDisabled(string id, bool disabled, bool beta = false)
    {
        ActionError = "";
        try
        {
            PatchPreferences.SetDisabled(id, disabled, beta);
        }
        catch (Exception ex)
        {
            ActionError = "Could not save the change. " + ex.GetBaseException().Message;
        }

        Refresh();
    }

    [RelayCommand]
    private void ToggleAll() => SetDisabled(All, !AllOff);

    internal async Task ChangePackAsync(string modId, bool resume)
    {
        ActionError = "";
        try
        {
            bool changed = await Task.Run(() =>
            {
                if (PatchPackInstallation.Open(modId) is not { } store) return false;
                if (!resume) return store.Rollback();
                store.Unpin();
                return true;
            });
            if (!changed)
                ActionError = resume ? "Could not resume updates." : "There was nothing to roll back.";
            await _changed(resume && changed);
        }
        catch (Exception ex)
        {
            ActionError = (resume ? "Could not resume updates. " : "Could not roll back. ")
                + ex.GetBaseException().Message;
        }
    }
}
