using System.ComponentModel;
using System.Windows;
using RainWorldCompanion.Core.Settings;
using RainWorldCompanion.ViewModels;

namespace RainWorldCompanion;

public partial class MainWindow : Window
{
    private const double DefaultSizeFraction = 0.78;
    private const double DefaultMaxWidth = 1600;
    private const double DefaultMaxHeight = 1000;

    private bool _initialised;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        Activated += (_, _) => (DataContext as MainViewModel)?.RefreshEditorMapAvailability();
    }

    /// <summary>
    /// Called before Show, so the window opens at the right size instead of resizing after a
    /// visible flash. A saved size restores exactly; otherwise the default scales with the
    /// screen so a big monitor is not left with the same size that suited a small one.
    /// </summary>
    /// <param name="saved">What <see cref="SettingsStore.ReadForStartup"/> found, or null.</param>
    public void ApplyStartupGeometry(AppSettings? saved)
    {
        if (saved is { WindowWidth: { } width, WindowHeight: { } height, WindowLeft: { } left, WindowTop: { } top }
            && IsOnScreen(left, top, width, height))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = width;
            Height = height;
            Left = left;
            Top = top;

            if (saved.WindowMaximized)
            {
                WindowState = WindowState.Maximized;
            }

            return;
        }

        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(workArea.Width * DefaultSizeFraction, MinWidth, DefaultMaxWidth);
        Height = Math.Clamp(workArea.Height * DefaultSizeFraction, MinHeight, DefaultMaxHeight);
    }

    private bool _maximizeOnRestore;

    /// <summary>For a start by the Game Hook: in the taskbar, without taking focus from the game.</summary>
    public void StartMinimized()
    {
        _maximizeOnRestore = WindowState == WindowState.Maximized;
        WindowState = WindowState.Minimized;
        ShowActivated = false;
        StateChanged += OnFirstRestore;
    }

    // A window that starts minimized restores to normal, so the saved maximized state is put back here.
    private void OnFirstRestore(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        StateChanged -= OnFirstRestore;
        bool maximize = _maximizeOnRestore;
        _maximizeOnRestore = false;
        if (maximize && WindowState == WindowState.Normal)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>
    /// Whether a saved rectangle still lands somewhere real, so a monitor unplugged since the
    /// last run does not leave the window stranded off every remaining screen.
    /// </summary>
    private static bool IsOnScreen(double left, double top, double width, double height)
    {
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        return virtualScreen.IntersectsWith(new Rect(left, top, Math.Max(width, 1), Math.Max(height, 1)));
    }

    /// <summary>
    /// RestoreBounds rather than the live Width/Height/Left/Top, which read wrong while the
    /// window is minimised or maximised.
    /// </summary>
    private Rect NormalBounds => WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialised)
        {
            return;
        }

        _initialised = true;

        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        try
        {
            await viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The app could not finish starting.\n\n" + ex.Message,
                AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Tunnelling, so a file lands here before the list rows that handle their own row drags.
    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Effects = DataContext is MainViewModel { IsBusy: false } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        e.Handled = true;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            return;
        }

        // Explorer waits on this handler, so the dialogs the import opens are queued behind it.
        Dispatcher.InvokeAsync(() => DropAsync(viewModel, paths));
    }

    private async Task DropAsync(MainViewModel viewModel, string[] paths)
    {
        try
        {
            await viewModel.DropFilesAsync(paths);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The dropped files could not be read.\n\n" + ex.Message,
                AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Application.Shutdown raises this too but ignores Cancel, so the message can show while it closes anyway.
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || viewModel.WhyNotClose() is not { } reason)
        {
            return;
        }

        e.Cancel = true;
        MessageBox.Show(this, reason, AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var bounds = NormalBounds;
        viewModel.SaveWindowGeometry(bounds.Width, bounds.Height, bounds.X, bounds.Y, WindowState == WindowState.Maximized || _maximizeOnRestore);
        viewModel.Shutdown();
    }
}
