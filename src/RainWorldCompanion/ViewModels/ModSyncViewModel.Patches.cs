using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

namespace RainWorldCompanion.ViewModels;

public sealed partial class ModSyncRowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPatches))]
    private string patchActiveText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPatches))]
    private string patchOtherText = "";

    [ObservableProperty]
    private string patchHint = "";

    public bool HasPatches => PatchActiveText.Length > 0 || PatchOtherText.Length > 0;

    public string PatchAccessibleName => $"Show patches for {Name}";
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
                old.ModName = null;
            }

            _patches = value;

            if (value is not null)
            {
                value.ModName = InstalledModName;
                value.Rebuilt += OnPatchesRebuilt;
                value.Refresh();
            }

            OnPropertyChanged();
            ApplyPatchChips();
        }
    }

    public bool HasPatches => _patches is { HasAny: true };

    private string? InstalledModName(string modId) =>
        Mods.FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase))?.Name;

    private void OnPatchesRebuilt(object? sender, EventArgs e) => ApplyPatchChips();

    private void ApplyPatchChips()
    {
        foreach (ModSyncRowViewModel row in Mods.Concat(Missing))
        {
            ModPatchGroupViewModel? group = row.Installed ? _patches?.GroupFor(row.Id) : null;

            if (group is null)
            {
                row.PatchActiveText = "";
                row.PatchOtherText = "";
                row.PatchHint = "";
            }
            else if (group.Live)
            {
                row.PatchActiveText = group.ActiveCount > 0 ? ModPatchesViewModel.Count(group.ActiveCount) : "";
                row.PatchOtherText = group.OtherCount > 0 ? $"{group.OtherCount} not active" : "";
                row.PatchHint = "Active in the running game. Press to see each patch.";
            }
            else
            {
                row.PatchActiveText = "";
                row.PatchOtherText = ModPatchesViewModel.Count(group.Patches.Count);
                row.PatchHint = "Start Rain World to see which are active. Press to see each patch.";
            }
        }

        OnPropertyChanged(nameof(HasPatches));
    }
}
