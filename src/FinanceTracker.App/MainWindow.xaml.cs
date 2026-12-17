using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace FinanceTracker.App;

public sealed partial class MainWindow : Window
{
    private object? _pendingParameter;

    // Where the user has been, for the mouse's back and forward buttons and Alt+Left/Right.
    private sealed class Visit(string page, object? parameter)
    {
        public string Page { get; } = page;
        public object? Parameter { get; } = parameter;

        /// <summary>How the page was left, and the month it showed: it is shown that way again.</summary>
        public object? State { get; set; }
        public Ledger.YearMonth? Month { get; set; }
    }

    private readonly Stack<Visit> _back = new(), _forward = new();
    private Visit? _current;
    private Visit? _returningTo;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Size();
        ApplyTheme();
        AppServices.Sync.StatusChanged += (_, _) => ShowSyncStatus();
        Closed += (_, _) => AppServices.Sync.Finish();

        if (AppServices.Workspace.GetLocal("setupDone") is null)
        {
            Nav.Visibility = Visibility.Collapsed;
            FirstRunFrame.Visibility = Visibility.Visible;
            FirstRunFrame.Navigate(typeof(FirstRunPage));
        }
        else
        {
            Go(AppServices.Workspace.Rows.Count > 0 ? "review" : "import");
        }
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnPointerPressed), handledEventsToo: true);
        AddKey(Windows.System.VirtualKey.Left, GoBack);
        AddKey(Windows.System.VirtualKey.Right, GoForward);
        Nav.BackRequested += (_, _) => GoBack();
#if DEBUG
        DebugCapture.Start(this, RootGrid);
#endif
    }

    public IntPtr Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public FrameworkElement Root => RootGrid;

    public Page? CurrentPage => (Nav.Visibility == Visibility.Visible ? PageFrame : FirstRunFrame).Content as Page;

    public void FinishFirstRun()
    {
        AppServices.Workspace.SetLocal("setupDone", "1");
        FirstRunFrame.Visibility = Visibility.Collapsed;
        FirstRunFrame.Content = null;
        Nav.Visibility = Visibility.Visible;
        Go("import");
    }

    /// <summary>Opens a page by its tag, with what it should show.</summary>
    public void Go(string page, object? parameter = null)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().First(i => (string)i.Tag == page);
        _pendingParameter = parameter;
        if (ReferenceEquals(Nav.SelectedItem, item))
            Navigate(page);
        else
            Nav.SelectedItem = item;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string page)
            Navigate(page);
    }

    private void AddKey(Windows.System.VirtualKey key, Action action)
    {
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
    }

    private void OnPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(RootGrid).Properties;
        if (point.IsXButton1Pressed)
            GoBack();
        else if (point.IsXButton2Pressed)
            GoForward();
    }

    public void GoBack() => GoThroughHistory(_back, _forward);

    public void GoForward() => GoThroughHistory(_forward, _back);

    private void GoThroughHistory(Stack<Visit> from, Stack<Visit> to)
    {
        // Not during the first start, and not while a dialog is open.
        if (Nav.Visibility != Visibility.Visible || Ui.IsDialogOpen || from.Count == 0)
            return;
        Remember();
        if (_current is { } current)
            to.Push(current);
        var visit = _returningTo = from.Pop();
        if (visit.Month is { } month)
            AppServices.Month = month;
        try
        {
            Go(visit.Page, visit.Parameter);
        }
        finally
        {
            _returningTo = null;
        }
    }

    // Writes down how the page being left looks, before another one takes its place.
    private void Remember()
    {
        if (_current is not { } current)
            return;
        var page = PageFrame.Content as IKeepsViewState;
        current.State = page?.SaveViewState();
        current.Month = page?.ShownMonth ?? current.Month;
    }

    private void Navigate(string page)
    {
        var type = page switch
        {
            "import" => typeof(ImportPage),
            "review" => typeof(ReviewPage),
            "summary" => typeof(SummaryPage),
            "history" => typeof(HistoryPage),
            "rules" => typeof(RulesPage),
            _ => typeof(SettingsPage),
        };
        var parameter = _pendingParameter;
        _pendingParameter = null;
        if (_returningTo is null)
        {
            Remember();
            if (_current is { } current)
                _back.Push(current);
            _forward.Clear();
        }
        _current = _returningTo ?? new Visit(page, parameter) { Month = AppServices.Month };
        Nav.IsBackEnabled = _back.Count > 0;
        PageFrame.Navigate(type, parameter, new SuppressNavigationTransitionInfo());
        if (_returningTo?.State is { } state && PageFrame.Content is IKeepsViewState restored)
            restored.RestoreViewState(state);
    }

    public void ApplyTheme()
    {
        RootGrid.RequestedTheme = AppServices.Workspace.GetLocal("theme") switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        // The window's own buttons follow the theme of the app, not of Windows.
        AppWindow.TitleBar.PreferredTheme = RootGrid.RequestedTheme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    private void ShowSyncStatus()
    {
        var waiting = AppServices.Sync.Waiting;
        SyncNotice.Visibility = waiting is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    // AppWindow sizes are physical pixels, so the design's 1280×800 is scaled by the monitor's DPI.
    private void Size()
    {
        var scale = GetDpiForWindow(Handle) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1280 * scale), (int)(800 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(1024 * scale);
            presenter.PreferredMinimumHeight = (int)(700 * scale);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
