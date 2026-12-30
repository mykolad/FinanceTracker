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

/// <summary>Asks for Windows Hello or the passphrase before anything of the app is there, as all of it is in the encrypted database. Also after
/// the app was locked, with the data still open behind it or not.</summary>
internal sealed partial class UnlockWindow : Window
{
    private readonly Action _open;
    private readonly PasswordBox _box = new() { PasswordRevealMode = PasswordRevealMode.Peek, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Passphrase" };
    private readonly Button _button = new() { Content = "Unlock", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch, Style = Ui.Style("AccentButtonStyle") };
    private readonly Button _hello = new() { Content = "Unlock with Windows Hello", HorizontalAlignment = HorizontalAlignment.Stretch, Style = Ui.Style("AccentButtonStyle") };
    // One for each of the two ways, and only the other one's is there.
    private readonly HyperlinkButton _other = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly HyperlinkButton _forgotten = new() { Content = "Forgot the passphrase?", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _problem = Ui.Text("", "BadTextStyle");
    private readonly Grid _root;
    // How the window that was locked was shown, or null at an ordinary start.
    private readonly string? _locked;
    private bool _isByHello = AppServices.DataFile.Way == Unlocking.Hello;
    private readonly bool _hasHello = AppServices.DataFile.Way == Unlocking.Hello;
    private bool _isBusy;
    // Opened, or closed by the user.
    private bool _isDone;

    /// <param name="open">Opens the app. This window closes after it.</param>
    /// <param name="locked">How the window was that was locked, or null when the app starts.</param>
    public UnlockWindow(Action open, string? locked = null)
    {
        (_open, _locked) = (open, locked);
        Title = AppServices.Name;
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AutomationProperties.SetName(_box, "Passphrase");
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        _problem.TextAlignment = TextAlignment.Center;
        _hello.Click += async (_, _) => await TryHelloAsync();
        _other.Click += (_, _) => Show(!_isByHello);
        _forgotten.Click += async (_, _) => await StartOverAsync();
        _button.Click += async (_, _) => await TryAsync();
        _box.PasswordChanged += (_, _) =>
        {
            _button.IsEnabled = _box.Password != "" && !_isBusy;
            Say("");
        };
        _box.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && _button.IsEnabled)
                await TryAsync();
        };
        var (title, about) = (Ui.Text($"{AppServices.Name} is locked", "SubtitleTextBlockStyle"),
            // While what was going on is still open behind this window.
            Ui.Text(AppLock.IsLocked ? "What you were doing is still there." : "Your data is encrypted.", "MutedTextStyle"));
        title.TextAlignment = about.TextAlignment = TextAlignment.Center;
        // Steps of 8: small ones within a part, and 24 between the parts.
        var content = new StackPanel
        {
            Width = 320, Margin = new(24, 48, 24, 48), Spacing = 24, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/AppIcon.256.png")), Width = 64, Height = 64 },
                new StackPanel { Spacing = 8, Children = { title, about } },
                new StackPanel { Spacing = 8, Children = { _hello, _box, _problem, _button } },
                new StackPanel { Children = { _other, _forgotten } },
            },
        };
        _root = new Grid { Children = { new ScrollViewer { Content = new Grid { Children = { content } } } } };
        // The user's choice of light or dark is among the data, so only the open app knows it.
        if (AppLock.IsLocked)
            _root.RequestedTheme = App.MainWindow.Root.ActualTheme;
        Content = _root;
        Show(_isByHello);
        _root.Loaded += (_, _) =>
        {
            var scale = _root.XamlRoot.RasterizationScale;
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var (width, height) = (Math.Min((int)(460 * scale), area.Width), Math.Min((int)(500 * scale), area.Height));
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
            // Windows Hello waits for the button, on which Enter is enough: a question that comes up by itself doesn't say who is asking.
            Focus();
        };
        Problems.WatchForShutdown(WinRT.Interop.WindowNative.GetWindowHandle(this));
        Closed += (_, _) =>
        {
            // Otherwise the main window has taken its place.
            if (!_isDone && AppLock.IsLocked)
            {
                _isDone = true;
                // Closed from here, the main window isn't asked first.
                DetailsDialog.CancelOpen();
                App.MainWindow.Close();
            }
            else if (!_isDone)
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
        }, StartOverAsync, TryHelloAsync);
#endif
    }

    private void Show(bool isByHello)
    {
        _isByHello = isByHello;
        _hello.Visibility = Ui.Show(isByHello);
        _box.Visibility = _button.Visibility = Ui.Show(!isByHello);
        _other.Visibility = Ui.Show(_hasHello);
        _other.Content = isByHello ? "Use the passphrase instead" : "Use Windows Hello instead";
        // With the data still open behind it, nothing is lost that would have to be started over.
        _forgotten.Visibility = Ui.Show(!isByHello && !AppLock.IsLocked);
        Say("");
        Focus();
    }

    private void Focus() => (_isByHello ? (Control)_hello : _box).Focus(FocusState.Programmatic);

    // Takes no room while there is nothing to say.
    private void Say(string problem)
    {
        _problem.Visibility = Ui.Show(problem != "");
        SharingDialogs.Say(_problem, problem);
    }

    /// <summary>Whether nobody is trying to get in just now.</summary>
    public bool IsUntouched => !_isBusy && !_isDone && _box.Password == "";

    /// <summary>What was entered is being tried, or was right.</summary>
    public bool IsAtWork => _isBusy || _isDone;

    /// <summary>Shows it the way the window it stands for was, without taking the keyboard from another app.</summary>
    public void Open()
    {
        if (_locked is null or AppLock.InFront)
        {
            Activate();
            return;
        }
        AppWindow.Show(activateWindow: false);
        if (_locked == AppLock.Minimized && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Minimize(activateWindow: false);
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
        if (_isBusy || AppServices.DataFile.Note is not { } note)
            return;
        var passphrase = _box.Password;
        // Nor starting over or Windows Hello meanwhile: only one of them may open the app.
        SetBusy(true);
        var key = await Task.Run(() => DataFile.Try(note, passphrase));
        if (_isDone)
            return;
        if (key is null)
        {
            SetBusy(false);
            Say("That isn't the passphrase.");
            _box.Focus(FocusState.Programmatic);
            _box.SelectAll();
            return;
        }
        AppServices.DataFile.Unlock(key);
        Finish();
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        _box.IsEnabled = _forgotten.IsEnabled = _hello.IsEnabled = _other.IsEnabled = !isBusy;
        _button.IsEnabled = !isBusy && _box.Password != "";
        if (isBusy)
            Say("");
    }

    private async Task TryHelloAsync()
    {
        if (_isBusy || _isDone || AppServices.DataFile.Note is not { Hello: { } hello } note)
            return;
        SetBusy(true);
        var answer = await WindowsHello.AskAsync(hello);
        if (_isDone)
            return;
        var key = answer.Signature is { } signature ? DataFile.TryHello(note, signature) : null;
        if (key is null)
        {
            SetBusy(false);
            // Trying again doesn't help when Windows Hello has another key by now.
            if (answer.Signature is not null || answer.Problem is not null)
                Show(false);
            Say(answer.Signature is null ? answer.Problem ?? "" : WindowsHello.HasAnotherKey);
            Focus();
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
                Ui.Text("The new, empty data isn't encrypted until you turn that on in Settings."),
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
            Say("The app can't write to its folder right now. Nothing has changed.");
            return;
        }
        Finish();
    }
}
