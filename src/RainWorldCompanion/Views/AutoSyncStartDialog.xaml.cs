// Usings sit above the namespace: RainWorldCompanion.Core.System would otherwise shadow System.
using System.ComponentModel;
using System.Globalization;
using System.Windows;

using RainWorldCompanion.Core.Backups;

namespace RainWorldCompanion.Views;

public partial class AutoSyncStartDialog : Window, INotifyPropertyChanged
{
    private readonly SlotAutoSyncStart _plan;
    private SlotAutoSync.SyncDirection _keep;

    public AutoSyncStartDialog(SlotAutoSyncStart plan)
    {
        _plan = plan;
        _keep = plan.Suggested;

        InitializeComponent();
        DataContext = this;

        // Cancel keeps the focus, so Enter never replaces a save by accident.
        Loaded += (_, _) => CancelButton.Focus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SlotAutoSync.SyncDirection ChosenDirection => _keep;

    private SlotSide Local => _plan.Local;

    private SlotSide Online => _plan.Online;

    private SlotSide Kept => _keep == SlotAutoSync.SyncDirection.LocalToOnline ? Local : Online;

    private SlotSide Replaced => _keep == SlotAutoSync.SyncDirection.LocalToOnline ? Online : Local;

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

    public string HeadlineText =>
        "Which save does slot " + _plan.Slot.ToString(CultureInfo.InvariantCulture) + " keep?";

    public string IntroText =>
        Local.FileName + " and " + Online.FileName + " are different. The one you keep is copied over the other. "
        + "After that, each new save in either file is copied to the other.";

    public string KeepOnlineText => "Online play  (" + Online.FileName + ")";

    public string KeepLocalText => "Local play  (" + Local.FileName + ")";

    public string OnlineHoldsText => Holds(Online);

    public string LocalHoldsText => Holds(Local);

    public string OnlineSavedText => Saved(Online);

    public string LocalSavedText => Saved(Local);

    public string EffectText => Replaced.Exists
        ? Kept.FileName + " replaces " + Replaced.FileName + "."
        : Kept.FileName + " is copied to " + Replaced.FileName + ", which does not exist yet.";

    public bool LosesCampaigns => CampaignNames(Replaced).Count > 0;

    public string LostText
    {
        get
        {
            if (!Replaced.Exists)
            {
                return "Nothing is replaced.";
            }

            IReadOnlyList<string> lost = CampaignNames(Replaced);
            return lost.Count switch
            {
                0 => Replaced.FileName + " holds no campaign, so no campaign is replaced.",
                1 => "The " + lost[0] + " campaign in " + Replaced.FileName + " is replaced.",
                _ => "The " + lost.Count.ToString(CultureInfo.InvariantCulture) + " campaigns in " + Replaced.FileName
                     + " are replaced: " + string.Join(", ", lost) + ".",
            };
        }
    }

    public string SafetyText =>
        "The save folder is copied before " + Replaced.FileName + " is written, and the copy is listed under Backups. "
        + "Restoring it puts both files back as they are now.";

    private static IReadOnlyList<string> CampaignNames(SlotSide side) =>
        side.Exists && side.Metadata is { ParseError: null } metadata
            ? metadata.Campaigns.Select(campaign => campaign.DisplayName).ToList()
            : Array.Empty<string>();

    private static string Holds(SlotSide side)
    {
        if (!side.Exists)
        {
            return "No file yet";
        }

        if (side.Metadata is not { } metadata)
        {
            return "";
        }

        if (metadata.ParseError is { } error)
        {
            return "Could not be read: " + error;
        }

        return metadata.Campaigns.Count == 0
            ? "No campaigns"
            : string.Join(", ", metadata.Campaigns.Select(campaign => campaign.CycleNum is { } cycle
                ? campaign.DisplayName + " cycle " + cycle.ToString(CultureInfo.InvariantCulture)
                : campaign.DisplayName));
    }

    private static string Saved(SlotSide side) => side is { Exists: true, LastWriteUtc: { } written }
        ? "Last saved " + written.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "";

    private void Choose(bool selected, SlotAutoSync.SyncDirection keep)
    {
        if (!selected || _keep == keep)
        {
            return;
        }

        _keep = keep;
        foreach (string name in new[]
                 {
                     nameof(KeepOnline), nameof(KeepLocal), nameof(EffectText), nameof(LostText),
                     nameof(LosesCampaigns), nameof(SafetyText),
                 })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private void OnTurnOn(object sender, RoutedEventArgs e) => DialogResult = true;
}
