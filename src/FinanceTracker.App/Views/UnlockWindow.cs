using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FinanceTracker.App.Views;

/// <summary>Asks for the passphrase before anything of the app is there, as all of it is in the encrypted database.</summary>
internal sealed partial class UnlockWindow : Window
{
    private readonly Action _open;
    private readonly PasswordBox _box = new() { PasswordRevealMode = PasswordRevealMode.Peek, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _button = new() { Content = "Open", IsEnabled = false };
    private readonly TextBlock _problem = Ui.Text("", "BadTextStyle");
    private readonly HyperlinkButton _forgotten = new() { Content = "Don't know it any more?", Padding = new(0) };
    private readonly Grid _root;
    // Opened, or closed by the user.
    private bool _isDone;

    /// <param name="open">Opens the app. This window closes after it.</param>
    public UnlockWindow(Action open)
    {
        _open = open;
        Title = AppServices.Name;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AutomationProperties.SetName(_box, "Passphrase");
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        _button.Style = Ui.Style("AccentButtonStyle");
        _forgotten.Click += async (_, _) => await StartOverAsync();
        _button.Click += async (_, _) => await TryAsync();
        _box.PasswordChanged += (_, _) => (_button.IsEnabled, _problem.Text) = (_box.Password != "", "");
        _box.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && _button.IsEnabled)
                await TryAsync();
        };
        var content = new StackPanel
        {
            Spacing = 12, MaxWidth = 428, Padding = new(24), VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Text("Your data is encrypted", "SubtitleTextBlockStyle"), Ui.Text("Enter your passphrase to open it."), _box, _problem, _button, _forgotten },
        };
        _root = new Grid { Children = { new ScrollViewer { Content = new Grid { Children = { content } } } } };
        Content = _root;
        _root.Loaded += (_, _) =>
        {
            var scale = _root.XamlRoot.RasterizationScale;
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var (width, height) = (Math.Min((int)(520 * scale), area.Width), Math.Min((int)(520 * scale), area.Height));
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
            _box.Focus(FocusState.Programmatic);
        };
        Problems.WatchForShutdown(WinRT.Interop.WindowNative.GetWindowHandle(this));
        Closed += (_, _) =>
        {
            // Otherwise the main window has taken its place.
            if (!_isDone)
            {
                Problems.Log.End();
                Problems.EndProcess();
            }
            _isDone = true;
        };
#if DEBUG
        DebugCapture.StartUnlock(this, _root, async passphrase =>
        {
            _box.Password = passphrase;
            await TryAsync();
        }, StartOverAsync);
#endif
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } minimized)
            minimized.Restore();
        AppWindow.MoveInZOrderAtTop();
        Activate();
    }

    private async Task TryAsync()
    {
        if (AppServices.DataFile.Note is not { } note)
            return;
        var passphrase = _box.Password;
        // Nor starting over meanwhile: only one of the two may open the app.
        _box.IsEnabled = _button.IsEnabled = _forgotten.IsEnabled = false;
        _problem.Text = "";
        var key = await Task.Run(() => DataFile.Try(note, passphrase));
        if (_isDone)
            return;
        if (key is null)
        {
            _box.IsEnabled = _button.IsEnabled = _forgotten.IsEnabled = true;
            SharingDialogs.Say(_problem, "That isn't the passphrase.");
            _box.Focus(FocusState.Programmatic);
            _box.SelectAll();
            return;
        }
        AppServices.DataFile.Unlock(key);
        Finish();
    }

    private void Finish()
    {
        _isDone = true;
        _open();
        Close();
    }

    private async Task StartOverAsync()
    {
        var dialog = Ui.Dialog("Start without this data?", new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Text("Without the passphrase nobody can open the data on this PC, and nobody can reset it."),
                Ui.Text("If you use a sync folder that isn't encrypted, start empty and choose that folder again: everything in it comes back. If it is encrypted, first choose another, empty folder on a PC where the app still opens, and then the same folder here."),
                Ui.Text("Otherwise, import your bank statements again. Your categories, rules and splits aren't in those."),
                Ui.Text($"The locked data is kept in a folder of its own in {AppServices.DataFolder}, in case you remember the passphrase.", "MutedCaptionStyle"),
            },
        }, "Start empty");
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.XamlRoot = _root.XamlRoot;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _isDone)
            return;
        try
        {
            AppServices.DataFile.StartOver(DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SharingDialogs.Say(_problem, "The app can't write to its folder right now. Nothing has changed.");
            return;
        }
        Finish();
    }
}
