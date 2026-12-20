using System.Linq;

namespace RainWorldCompanion.ViewModels;

public sealed partial class MainViewModel
{
    private ModPatchesViewModel? _patchesView;
    private int _patchActiveCount = -1;

    // Shown only while a connected game reports its patches: nothing else knows the count.
    public bool HasPatchCount => _patchActiveCount >= 0;

    public string PatchCountText => _patchActiveCount == 1 ? "1 patch active" : $"{_patchActiveCount} patches active";

    private void OnPatchSourceChanged(string? property)
    {
        if (property is not (nameof(PatchReport) or nameof(KnownPatches)))
        {
            return;
        }

        int count = PatchReport is { Patches.Length: > 0 } report
            ? report.Patches.Count(p => p.State == "active")
            : -1;

        if (count != _patchActiveCount)
        {
            _patchActiveCount = count;
            OnPropertyChanged(nameof(HasPatchCount));
            OnPropertyChanged(nameof(PatchCountText));
        }

        _patchesView?.Refresh();
    }
}
