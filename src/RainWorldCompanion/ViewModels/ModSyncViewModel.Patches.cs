using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

namespace RainWorldCompanion.ViewModels;

public sealed partial class ModSyncRowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PatchAccessibleName))]
    [NotifyPropertyChangedFor(nameof(HasPatches))]
    private string patchCountText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PatchAccessibleName))]
    private bool showingPatches;

    [ObservableProperty]
    private bool canSelectPatches;

    public bool HasPatches => PatchCountText.Length > 0;

    public string PatchAccessibleName => !HasPatches
        ? $"Hide patches and return to {Name}"
        : $"{(ShowingPatches ? "Hide" : "Show")} patches for {Name}";
}

public sealed partial class ModSyncViewModel
{
    private ModPatchesViewModel? _patches;

    // Set only for the window the Mods button opens, so the fix-a-list dialogs stay as they were.
    public ModPatchesViewModel? Patches
    {
        get => _patches;
        set
        {
            if (ReferenceEquals(_patches, value))
            {
                return;
            }

            if (_patches is { } old)
            {
                old.Rebuilt -= OnPatchesRebuilt;
                old.InstalledMod = null;
            }

            _patches = value;

            if (value is not null)
            {
                value.InstalledMod = InstalledMod;
                value.Rebuilt += OnPatchesRebuilt;
                value.Refresh();
            }

            OnPropertyChanged();
            if (value is null)
            {
                UpdatePatchRows();
            }
        }
    }

    public bool ShowingPatches => _patches?.Selected is not null;

    public bool CanResumeAll => _patches?.AllOff == true && !Mods.Any(row => row.HasPatches);

    public void TogglePatches(ModSyncRowViewModel row)
    {
        if (_patches is null)
        {
            return;
        }

        _patches.Selected = row.ShowingPatches || !row.Installed ? null : _patches.GroupFor(row.Id);
        UpdatePatchRows();
    }

    private void CloseHiddenPatches()
    {
        if (_patches?.Selected is { } selected &&
            (!IsCurrentListSelected || !Mods.Any(row => row.MatchesSearch &&
                string.Equals(row.Id, selected.ModId, StringComparison.OrdinalIgnoreCase))))
        {
            _patches.Selected = null;
            UpdatePatchRows();
        }
    }

    partial void OnSelectedTabIndexChanged(int value) => CloseHiddenPatches();

    private ModSyncRowViewModel? InstalledMod(string modId) =>
        Mods.FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));

    private void OnPatchesRebuilt(object? sender, EventArgs e) => UpdatePatchRows();

    private void UpdatePatchRows()
    {
        foreach (ModSyncRowViewModel row in Mods.Concat(Missing))
        {
            ModPatchGroupViewModel? group = row.Installed ? _patches?.GroupFor(row.Id) : null;
            row.PatchCountText = group?.CountText ?? "";
            row.ShowingPatches = group is not null && group == _patches?.Selected;
            row.CanSelectPatches = group is not null || ShowingPatches;
        }

        OnPropertyChanged(nameof(ShowingPatches));
        OnPropertyChanged(nameof(CanResumeAll));
    }
}
