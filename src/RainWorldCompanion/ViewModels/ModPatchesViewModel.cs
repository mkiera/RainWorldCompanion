using System.Collections.ObjectModel;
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
        Name = definition.Name;
        Description = definition.Description;
        RevisionText = $"Revision {definition.Revision}";
        StateText = stateText;
        StateKind = stateKind;
        ReasonText = reasonText;
        TurnedOff = turnedOff;
        CanToggle = canToggle;
        IsActive = isActive;
    }

    public string Id { get; }

    public string Name { get; }

    public string Description { get; }

    public string RevisionText { get; }

    public string StateText { get; }

    // ok, warn, skip, off or danger: picks the chip colors.
    public string StateKind { get; }

    public string ReasonText { get; }

    public bool TurnedOff { get; }

    public bool CanToggle { get; }

    public bool IsActive { get; }

    public string ToggleText => TurnedOff ? "Turn on" : "Turn off";

    public string ToggleAccessibleName => $"{ToggleText} {Name}";

    [RelayCommand]
    private void Toggle() => _owner.SetDisabled(Id, !TurnedOff);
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

    public int OtherCount => Patches.Count - ActiveCount;

    public string Title => Live
        ? $"{Name} ({ActiveCount} of {Patches.Count} active)"
        : $"{Name} ({ModPatchesViewModel.Count(Patches.Count)})";

    public override string ToString() => Title;

    public string PackText { get; internal set; } = "";

    public bool CanRollback { get; internal set; }

    public string RollbackText { get; internal set; } = "";

    public string RollbackHint { get; internal set; } = "";

    public bool CanResumeUpdates { get; internal set; }

    [RelayCommand]
    private void Rollback() => _owner.Rollback(ModId);

    [RelayCommand]
    private void ResumeUpdates() => _owner.ResumeUpdates(ModId);
}

public sealed partial class ModPatchesViewModel : ObservableObject
{
    private const string All = "*";
    private const string RestartText = "Changes here apply the next time Rain World starts.";

    private readonly Func<PatchDefinition[]?> _known;
    private readonly Func<ModPatchReport?> _report;

    public ModPatchesViewModel(Func<PatchDefinition[]?> known, Func<ModPatchReport?> report)
    {
        _known = known;
        _report = report;
        Refresh();
    }

    public ObservableCollection<ModPatchGroupViewModel> Groups { get; } = new();

    [ObservableProperty]
    private ModPatchGroupViewModel? selected;

    [ObservableProperty]
    private string summaryText = "";

    [ObservableProperty]
    private string noteText = "";

    [ObservableProperty]
    private string problemText = "";

    [ObservableProperty]
    private string actionError = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllToggleText))]
    private bool allOff;

    public string AllToggleText => AllOff ? "Turn all patches on" : "Turn all patches off";

    public bool HasAny => Groups.Count > 0;

    // Returns null for a mod that is not installed, which hides its patches unless one is active.
    public Func<string, string?>? ModName { get; set; }

    public event EventHandler? Rebuilt;

    internal static string Count(int count) => count == 1 ? "1 patch" : $"{count} patches";

    public ModPatchGroupViewModel? GroupFor(string modId) =>
        Groups.FirstOrDefault(g => string.Equals(g.ModId, modId, StringComparison.OrdinalIgnoreCase));

    public void Select(string modId)
    {
        if (GroupFor(modId) is { } group)
        {
            Selected = group;
        }
    }

    public void Refresh()
    {
        PatchDefinition[] known = _known() ?? Array.Empty<PatchDefinition>();
        ModPatchReport? report = _report();

        string[] disabled;
        try
        {
            disabled = PatchPreferences.Read() ?? Array.Empty<string>();
        }
        catch (Exception ex)
        {
            disabled = Array.Empty<string>();
            ActionError = "Could not read which patches are turned off. " + ex.GetBaseException().Message;
        }

        bool allOffNow = disabled.Contains(All, StringComparer.Ordinal);
        bool live = report is { Patches.Length: > 0 };

        var statuses = new Dictionary<string, ModPatchStatus>(StringComparer.Ordinal);
        var definitions = new Dictionary<string, PatchDefinition>(StringComparer.Ordinal);

        foreach (PatchDefinition definition in known)
        {
            if (definition is { Id.Length: > 0 })
            {
                definitions[definition.Id] = definition;
            }
        }

        if (live)
        {
            foreach (ModPatchStatus status in report!.Patches)
            {
                statuses[status.Definition.Id] = status;
                definitions.TryAdd(status.Definition.Id, status.Definition);
            }
        }

        string? keep = Selected?.ModId;
        var groups = new List<ModPatchGroupViewModel>();

        foreach (var byMod in definitions.Values.GroupBy(d => d.ModId, StringComparer.OrdinalIgnoreCase))
        {
            string? installedName = ModName?.Invoke(byMod.Key);
            bool anyActive = byMod.Any(d => statuses.TryGetValue(d.Id, out var s) && s.State == "active");

            if (ModName is not null && installedName is null && !anyActive)
            {
                continue;
            }

            var items = byMod
                .OrderBy(d => d.Number)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => BuildItem(d, statuses.GetValueOrDefault(d.Id), report, live, disabled, allOffNow))
                .ToList();

            var group = new ModPatchGroupViewModel(this, byMod.Key, installedName ?? byMod.Key, items, live);
            ReadPack(group);
            groups.Add(group);
        }

        groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        Groups.Clear();
        foreach (ModPatchGroupViewModel group in groups)
        {
            Groups.Add(group);
        }

        Selected = (keep is null ? null : GroupFor(keep)) ?? Groups.FirstOrDefault();
        AllOff = allOffNow;
        ProblemText = report?.Problem ?? "";

        int total = groups.Sum(g => g.Patches.Count);
        if (live)
        {
            SummaryText = $"{groups.Sum(g => g.ActiveCount)} of {Count(total)} active";
            NoteText = "The count comes from the running game. " + RestartText;
        }
        else
        {
            SummaryText = $"{Count(total)} for your mods";
            NoteText = "Only a running game reports which patches are active. Start Rain World with "
                + "Companion Game Hook to see them. " + RestartText;
        }

        OnPropertyChanged(nameof(HasAny));
        Rebuilt?.Invoke(this, EventArgs.Empty);
    }

    private ModPatchItemViewModel BuildItem(
        PatchDefinition definition,
        ModPatchStatus? status,
        ModPatchReport? report,
        bool live,
        string[] disabled,
        bool allOffNow)
    {
        bool turnedOff = disabled.Contains(definition.Id, StringComparer.Ordinal);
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
                reason = allOffNow ? "All patches are turned off." : "You turned this patch off.";
            }
        }
        else if (!live)
        {
            text = "Not checked";
            kind = "skip";
            reason = report?.Problem is { Length: > 0 } problem
                ? problem
                : "Its state shows once Rain World runs with Companion Game Hook connected.";
        }
        else if (status is null)
        {
            text = "Waiting for restart";
            kind = "warn";
            reason = "Not loaded in the running game. It loads the next time Rain World starts.";
        }
        else
        {
            (text, kind, reason) = status.State switch
            {
                "active" => ("Active", "ok", ""),
                "disabled" => ("Turns on at next start", "warn",
                    "Turned off in the running game. It applies the next time Rain World starts."),
                "failed" => ("Failed", "danger",
                    status.Reason.Length > 0 ? status.Reason : "The patch could not be applied."),
                _ => ("Skipped", "skip",
                    status.Reason.Length > 0 ? status.Reason : "The running game did not need this patch."),
            };
        }

        return new ModPatchItemViewModel(this, definition, text, kind, reason, turnedOff, !allOffNow, active);
    }

    private static void ReadPack(ModPatchGroupViewModel group)
    {
        try
        {
            if (PatchPackInstallation.Open(group.ModId) is not { } store)
            {
                group.PackText = "Patch files: the ones that came with Companion.";
                return;
            }

            int active = store.ActiveRevision;
            int pending = store.PendingRevision;
            int previous = store.PreviousRevision;
            bool pinned = store.Pinned;

            var text = new StringBuilder(active > 0
                ? $"Patch files: revision {active}."
                : "Patch files: the ones that came with Companion.");

            if (pending > 0)
            {
                text.Append($" Revision {pending} loads the next time Rain World starts.");
            }

            if (pinned)
            {
                text.Append(" Automatic patch updates are paused for this mod.");
            }

            group.PackText = text.ToString();
            if (pending > 0)
            {
                group.CanRollback = true;
                group.RollbackText = "Cancel update";
                group.RollbackHint = "Keep the patch files in use now and pause this mod's patch updates.";
            }
            else if (active > 0)
            {
                group.CanRollback = true;
                group.RollbackText = previous > 0 ? $"Roll back to revision {previous}" : "Remove downloaded patches";
                group.RollbackHint = (previous > 0
                    ? "Use this mod's earlier patch files"
                    : "Go back to the patches that came with Companion, if it has any for this mod,")
                    + " and pause its patch updates. Applies the next time Rain World starts.";
            }

            group.CanResumeUpdates = pinned;
        }
        catch (Exception ex)
        {
            group.PackText = "Could not read this mod's patch files. " + ex.GetBaseException().Message;
        }
    }

    internal void SetDisabled(string id, bool disabled)
    {
        ActionError = "";
        try
        {
            PatchPreferences.SetDisabled(id, disabled);
        }
        catch (Exception ex)
        {
            ActionError = "Could not save the change. " + ex.GetBaseException().Message;
        }

        Refresh();
    }

    [RelayCommand]
    private void ToggleAll() => SetDisabled(All, !AllOff);

    internal void Rollback(string modId)
    {
        ActionError = "";
        try
        {
            if (PatchPackInstallation.Open(modId)?.Rollback() != true)
            {
                ActionError = "There was nothing to roll back.";
            }
        }
        catch (Exception ex)
        {
            ActionError = "Could not roll back. " + ex.GetBaseException().Message;
        }

        Refresh();
    }

    internal void ResumeUpdates(string modId)
    {
        ActionError = "";
        try
        {
            PatchPackInstallation.Open(modId)?.Unpin();
        }
        catch (Exception ex)
        {
            ActionError = "Could not resume updates. " + ex.GetBaseException().Message;
        }

        Refresh();
    }
}
