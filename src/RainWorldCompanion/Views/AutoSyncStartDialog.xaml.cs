// Usings sit above the namespace: RainWorldCompanion.Core.System would otherwise shadow System.
using System.ComponentModel;
using System.Globalization;
using System.Windows;

using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Saves;
using RainWorldCompanion.Core.Saves.Models;
using RainWorldCompanion.Services;
using RainWorldCompanion.ViewModels;

namespace RainWorldCompanion.Views;

public partial class AutoSyncStartDialog : Window, INotifyPropertyChanged
{
    private readonly SlotAutoSyncStart _plan;
    private SlotAutoSync.SyncDirection _keep;

    public AutoSyncStartDialog(SlotAutoSyncStart plan, ISlugcatIconProvider icons)
    {
        _plan = plan;
        _keep = plan.Suggested;
        LocalSide = new AutoSyncSide("LOCAL", plan.Local, icons);
        OnlineSide = new AutoSyncSide("ONLINE", plan.Online, icons);
        ApplyKeep();

        InitializeComponent();
        DataContext = this;

        // Cancel keeps the focus, so Enter never replaces a save by accident.
        Loaded += (_, _) => CancelButton.Focus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SlotAutoSync.SyncDirection ChosenDirection => _keep;

    public AutoSyncSide LocalSide { get; }

    public AutoSyncSide OnlineSide { get; }

    private SlotSide Kept => _keep == SlotAutoSync.SyncDirection.LocalToOnline ? _plan.Local : _plan.Online;

    private SlotSide Replaced => _keep == SlotAutoSync.SyncDirection.LocalToOnline ? _plan.Online : _plan.Local;

    // Two way, because a screen reader selecting a radio button sets its checked state and raises no click.
    public bool KeepOnline
    {
        get => _keep == SlotAutoSync.SyncDirection.OnlineToLocal;
        set => Choose(value, SlotAutoSync.SyncDirection.OnlineToLocal);
    }

    public bool KeepLocal
    {
        get => _keep == SlotAutoSync.SyncDirection.LocalToOnline;
        set => Choose(value, SlotAutoSync.SyncDirection.LocalToOnline);
    }

    public bool CanKeepOnline => _plan.CanKeepOnline;

    public bool CanKeepLocal => _plan.CanKeepLocal;

    public bool CanSwap => _plan.CanKeepLocal && _plan.CanKeepOnline;

    public string HeadlineText =>
        "Which save does slot " + _plan.Slot.ToString(CultureInfo.InvariantCulture) + " keep?";

    public string KeepOnlineText => "Online play  (" + _plan.Online.FileName + ")";

    public string KeepLocalText => "Local play  (" + _plan.Local.FileName + ")";

    public string EffectText => Replaced.Exists
        ? Kept.FileName + " replaces " + Replaced.FileName + "."
        : Kept.FileName + " is copied to " + Replaced.FileName + ", which does not exist yet.";

    public bool LosesCampaigns => AutoSyncSide.CampaignsOf(Replaced).Count > 0;

    public string LostText
    {
        get
        {
            if (!Replaced.Exists)
            {
                return "Nothing is replaced.";
            }

            IReadOnlyList<CampaignSummary> lost = AutoSyncSide.CampaignsOf(Replaced);
            return lost.Count switch
            {
                0 => Replaced.FileName + " holds no campaign, so no campaign is replaced.",
                1 => "The " + lost[0].DisplayName + " campaign in " + Replaced.FileName + " is replaced.",
                _ => "The " + lost.Count.ToString(CultureInfo.InvariantCulture) + " campaigns in " + Replaced.FileName
                     + " are replaced.",
            };
        }
    }

    public string SafetyText =>
        "The save folder is copied before " + Replaced.FileName + " is written, and the copy is listed under Backups.";

    private void Choose(bool selected, SlotAutoSync.SyncDirection keep)
    {
        if (!selected || _keep == keep)
        {
            return;
        }

        _keep = keep;
        ApplyKeep();
        foreach (string name in new[]
                 {
                     nameof(KeepOnline), nameof(KeepLocal), nameof(EffectText), nameof(LostText),
                     nameof(LosesCampaigns), nameof(SafetyText),
                 })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private void ApplyKeep()
    {
        LocalSide.SetKept(_keep == SlotAutoSync.SyncDirection.LocalToOnline);
        OnlineSide.SetKept(_keep == SlotAutoSync.SyncDirection.OnlineToLocal);
    }

    private void OnSwap(object sender, RoutedEventArgs e)
    {
        if (CanSwap)
        {
            Choose(true, KeepLocal ? SlotAutoSync.SyncDirection.OnlineToLocal : SlotAutoSync.SyncDirection.LocalToOnline);
        }
    }

    private void OnTurnOn(object sender, RoutedEventArgs e) => DialogResult = true;
}

/// <summary>One file as the dialog draws it: what it holds, and whether it is kept or replaced.</summary>
public sealed class AutoSyncSide : INotifyPropertyChanged
{
    private const int MaxPortraits = 6;
    private const int MaxNames = 3;

    private readonly SlotSide _side;
    private bool _isKept;

    public AutoSyncSide(string kindText, SlotSide side, ISlugcatIconProvider icons)
    {
        _side = side;
        KindText = kindText;

        IReadOnlyList<CampaignSummary> campaigns = CampaignsOf(side);
        Portraits = campaigns
            .Take(MaxPortraits)
            .Select(campaign => new PortraitViewModel(SlugcatCatalog.ForId(campaign.SlugcatId), icons.GetIcon(campaign.SlugcatId)))
            .ToList();
        MoreText = campaigns.Count > MaxPortraits
            ? "+" + (campaigns.Count - MaxPortraits).ToString(CultureInfo.InvariantCulture)
            : "";

        string names = string.Join(", ", campaigns.Take(MaxNames).Select(campaign => campaign.CycleNum is { } cycle
            ? campaign.DisplayName + " cycle " + cycle.ToString(CultureInfo.InvariantCulture)
            : campaign.DisplayName));
        NamesText = campaigns.Count > MaxNames
            ? names + " and " + (campaigns.Count - MaxNames).ToString(CultureInfo.InvariantCulture) + " more"
            : names;

        EmptyText = !side.Exists ? "no file yet"
            : side.Metadata is { ParseError: { } error } ? "could not be read: " + error
            : campaigns.Count == 0 ? "no campaigns"
            : "";
        SavedText = side is { Exists: true, LastWriteUtc: { } written }
            ? "Last saved " + written.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string KindText { get; }

    public string FileName => _side.FileName;

    public IReadOnlyList<PortraitViewModel> Portraits { get; }

    public string MoreText { get; }

    public string EmptyText { get; }

    public string NamesText { get; }

    public bool HasCampaigns => NamesText.Length > 0;

    public string SavedText { get; }

    public bool IsKept => _isKept;

    public bool LosesCampaigns => !_isKept && HasCampaigns;

    public string TagText => _isKept ? "KEEP" : _side.Exists ? "REPLACED" : "CREATED";

    public static IReadOnlyList<CampaignSummary> CampaignsOf(SlotSide side) =>
        side.Exists && side.Metadata is { ParseError: null } metadata
            ? metadata.Campaigns
            : Array.Empty<CampaignSummary>();

    public void SetKept(bool kept)
    {
        _isKept = kept;
        foreach (string name in new[] { nameof(IsKept), nameof(LosesCampaigns), nameof(TagText) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
