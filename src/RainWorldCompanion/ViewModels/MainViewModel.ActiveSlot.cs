using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RainWorldCompanion.Core.Mods;

namespace RainWorldCompanion.ViewModels;

/// <summary>One button of the active slot picker. IsActive is bound two way because a screen reader
/// selecting a radio button raises no click, so the setter is what asks for the switch.</summary>
public sealed partial class ActiveSlotChoiceViewModel : ObservableObject
{
    private readonly Action<ActiveSlotChoiceViewModel> _choose;
    private bool _isActive;

    public ActiveSlotChoiceViewModel(int slot, Action<ActiveSlotChoiceViewModel> choose)
    {
        Slot = slot;
        _choose = choose;
    }

    /// <summary>Zero-based, as the game stores it.</summary>
    public int Slot { get; }

    public string Label => (Slot + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string AutomationName => "Make slot " + Label + " the active slot";

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (value && !_isActive)
            {
                _choose(this);
            }
        }
    }

    internal void Show(bool active)
    {
        _isActive = active;
        OnPropertyChanged(nameof(IsActive));
    }
}

public sealed partial class MainViewModel
{
    private int? _activeSlot;

    public ObservableCollection<ActiveSlotChoiceViewModel> ActiveSlotChoices { get; } = new();

    public bool CanSwitchActiveSlot => !IsBusy && !IsGameRunning && _backupService is not null;

    private void ShowActiveSlot(int? slot)
    {
        _activeSlot = slot;

        if (ActiveSlotChoices.Count == 0)
        {
            for (int i = 0; i < ActiveSlotSwitcher.SlotCount; i++)
            {
                ActiveSlotChoices.Add(new ActiveSlotChoiceViewModel(i, choice => _ = SwitchActiveSlotAsync(choice)));
            }
        }

        foreach (ActiveSlotChoiceViewModel choice in ActiveSlotChoices)
        {
            choice.Show(choice.Slot == slot);
        }
    }

    private async Task SwitchActiveSlotAsync(ActiveSlotChoiceViewModel choice)
    {
        if (_backupService is not { } service || !CanSwitchActiveSlot)
        {
            ShowActiveSlot(_activeSlot);
            return;
        }

        var switcher = new ActiveSlotSwitcher(service.SaveRoot, _gameDetector, service);
        ActiveSlotResult result;

        BeginBusy("Changing the active slot", "Writing slot " + choice.Label + " to the game's options file");
        try
        {
            result = await Task.Run(() => switcher.Switch(choice.Slot));
        }
        catch (Exception ex)
        {
            EndBusy();
            ShowActiveSlot(_activeSlot);
            Report("The active slot could not be changed.", ex);
            return;
        }

        EndBusy();

        if (result.Problem is { } problem)
        {
            ShowActiveSlot(_activeSlot);
            Report(problem, null);
            return;
        }

        // Unchanged with no problem means the file already named this slot.
        ShowActiveSlot(choice.Slot);
    }
}
