// Usings sit above the namespace: RainWorldCompanion.Core.System would otherwise shadow System.
using System.Globalization;
using RainWorldCompanion.Core.Saves;

namespace RainWorldCompanion.ViewModels;

/// <summary>
/// Rain Meadow hooks Options.GetSaveFileName_SavOrExp and swaps sav for online_sav while a lobby
/// is joined, so one slot number picks both files. Slot 2 is sav2 and online_sav2.
/// </summary>
public sealed class SlotPairViewModel
{
    /// <param name="autoSync">Only for the live save folder, the one place autosync writes.</param>
    public SlotPairViewModel(int slotNumber, SlotViewModel? local, SlotViewModel? online, SlotAutoSyncViewModel? autoSync = null)
    {
        SlotNumber = slotNumber;
        AutoSync = autoSync;

        NumberText = slotNumber.ToString(CultureInfo.InvariantCulture);
        HeaderText = "SLOT " + NumberText;

        // A file that is not there has no SlotMetadata to take a name from, and SaveSlotRef is the
        // one place the naming rule lives.
        string localName = local?.FileName is { Length: > 0 } name
            ? name
            : new SaveSlotRef(SaveRealm.Local, slotNumber).FileName;
        string onlineName = online?.FileName is { Length: > 0 } onlineFile
            ? onlineFile
            : new SaveSlotRef(SaveRealm.Online, slotNumber).FileName;

        Local = new SlotSideViewModel("LOCAL", localName, local);
        Online = new SlotSideViewModel("ONLINE", onlineName, online);
    }

    /// <summary>1, 2 or 3, the number the game's own menu shows.</summary>
    public int SlotNumber { get; }

    public string NumberText { get; }

    public string HeaderText { get; }

    public SlotSideViewModel Local { get; }

    public SlotSideViewModel Online { get; }

    public SlotAutoSyncViewModel? AutoSync { get; }

    public bool HasAutoSync => AutoSync is not null;

    public string AccessibleName =>
        "Slot " + NumberText + ". Local, " + Local.SummaryText + ". Online, " + Online.SummaryText + ".";
}

/// <summary>A side with no file behind it still renders, which is where a copy starts from.</summary>
public sealed class SlotSideViewModel
{
    public SlotSideViewModel(string kindLabel, string fileName, SlotViewModel? slot)
    {
        KindLabel = kindLabel;
        FileName = fileName;

        Exists = slot is not null;
        SummaryText = slot is { Recoverable: true } ? "Recoverable save. " + slot.SummaryText : slot?.SummaryText ?? "no file";
        Portraits = slot?.Portraits ?? Array.Empty<PortraitViewModel>();
        ChecksumBad = slot?.ChecksumBad ?? false;
    }

    public string KindLabel { get; }

    /// <summary>sav2 or online_sav2, whether or not the file is there.</summary>
    public string FileName { get; }

    public bool Exists { get; }

    public string SummaryText { get; }

    public IReadOnlyList<PortraitViewModel> Portraits { get; }

    public bool HasPortraits => Portraits.Count > 0;

    /// <summary>True only when the file carried a digest and it did not recompute.</summary>
    public bool ChecksumBad { get; }
}
