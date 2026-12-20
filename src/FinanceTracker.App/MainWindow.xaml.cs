using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace FinanceTracker.App;

public sealed partial class MainWindow : Window
{
    private object? _pendingParameter;
    private string? _pendingPage;

    // Pages without an item of their own, and the one that stands for them.
    private static readonly Dictionary<string, string> Under = new() { ["event"] = "events", ["event.edit"] = "events", ["regular.one"] = "regular" };

    // Where the user has been, for the mouse's back and forward buttons and Alt+Left/Right.
    private sealed class Visit(string page, object? parameter)
    {
        public string Page { get; } = page;
        public object? Parameter { get; } = parameter;

        /// <summary>How the page was left, how far it was scrolled, and the month it showed: it is shown that way again.</summary>
        public string? State { get; set; }
        public IReadOnlyList<double> Scrolled { get; set; } = [];
        public Ledger.YearMonth? Month { get; set; }
    }

    // Everything needed to open the app again as it was closed. Kept on this PC, and not synced.
    private sealed record SavedVisit(string Page, string? State, IReadOnlyList<double>? Scrolled, Ledger.YearMonth? Month);

    private sealed record Session(SavedVisit Current, List<SavedVisit> Back, List<SavedVisit> Forward, bool IsPaneClosed);

    private const int VisitsKept = 20;

    private readonly Stack<Visit> _back = new(), _forward = new();
    private Visit? _current;
    private Visit? _returningTo;
    private bool _isClosed;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Size();
        ApplyTheme();
        AppServices.Sync.StatusChanged += (_, _) => ShowSyncStatus();
        AppServices.Workspace.Changed += (_, _) => ShowOwes();
        ShowOwes();
        // Also when the user turns to another app: a shutdown or an update doesn't always let this one close by itself.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && !_isClosed)
                SaveSession();
        };
        AppWindow.Closing += (_, _) => SaveSession();
        Closed += (_, _) =>
        {
            _isClosed = true;
            AppServices.Sync.Finish();
        };

        if (AppServices.Workspace.GetLocal("setupDone") is null)
        {
            Nav.Visibility = Visibility.Collapsed;
            FirstRunFrame.Visibility = Visibility.Visible;
            FirstRunFrame.Navigate(typeof(FirstRunPage));
        }
        else if (!RestoreSession())
        {
            Go(AppServices.Workspace.Rows.Count > 0 ? "review" : "import");
        }
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnPointerPressed), handledEventsToo: true);
        AddKey(Windows.System.VirtualKey.Left, GoBack);
        AddKey(Windows.System.VirtualKey.Right, GoForward);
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
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().First(i => (string)i.Tag == Under.GetValueOrDefault(page, page));
        (_pendingParameter, _pendingPage) = (parameter, page);
        if (ReferenceEquals(Nav.SelectedItem, item))
            Navigate(page);
        else
            Nav.SelectedItem = item;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string page)
            Navigate(_pendingPage ?? page);
    }

    // Clicking Events while one event is open goes back to all of them, and so for regular payments, although the same item stays selected.
    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string page && ReferenceEquals(Nav.SelectedItem, args.InvokedItemContainer) && _current?.Page is { } now && now != page)
            Go(page);
    }

    /// <summary>The page shown now is finished with, such as a form that was saved: Back skips it.</summary>
    public void ForgetCurrent() => _isForgotten = true;

    private bool _isForgotten;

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

    private void OnBack(object sender, RoutedEventArgs e) => GoBack();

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
        Show(from.Pop());
    }

    // Opens a page again the way it was left.
    private void Show(Visit visit)
    {
        _returningTo = visit;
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

    private void SaveSession()
    {
        var data = AppServices.Workspace;
        data.SetLocal("window", WindowPlacement.Save(Handle));
        if (Nav.Visibility != Visibility.Visible || _current is null)
            return;
        Remember();
        static SavedVisit Saved(Visit v) => new(v.Page, v.State, v.Scrolled, v.Month);
        data.SetLocal("session", ViewStates.Write(new Session(Saved(_current), _back.Take(VisitsKept).Select(Saved).ToList(), _forward.Take(VisitsKept).Select(Saved).ToList(),
            Nav is { DisplayMode: NavigationViewDisplayMode.Expanded, IsPaneOpen: false })));
    }

    private bool RestoreSession()
    {
        var pages = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().Select(i => (string)i.Tag).Concat(Under.Keys).ToHashSet();
        if (AppServices.Workspace.GetLocal("session") is not { } saved || ViewStates.Read<Session>(saved) is not { Current: { } last, Back: { } back, Forward: { } forward } session || !pages.Contains(last.Page))
            return false;
        static Visit Opened(SavedVisit v) => new(v.Page, null) { State = v.State, Scrolled = v.Scrolled ?? [], Month = v.Month };
        // The stacks were saved from the top.
        foreach (var visit in back.Where(v => pages.Contains(v.Page)).Reverse())
            _back.Push(Opened(visit));
        foreach (var visit in forward.Where(v => pages.Contains(v.Page)).Reverse())
            _forward.Push(Opened(visit));
        Show(Opened(last));
        if (session.IsPaneClosed)
            Nav.Loaded += (_, _) => Nav.IsPaneOpen = false;
        return true;
    }

    // Writes down how the page being left looks, before another one takes its place.
    private void Remember()
    {
        if (_current is not { } current)
            return;
        var page = PageFrame.Content as IKeepsViewState;
        current.State = page?.SaveViewState();
        current.Scrolled = PageFrame.Content is Page shown ? Scrollers(shown).Select(s => s.VerticalOffset).ToList() : [];
        current.Month = page?.ShownMonth ?? AppServices.Month;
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
            "categories" => typeof(CategoriesPage),
            "events" => typeof(EventsPage),
            "event" => typeof(EventPage),
            "event.edit" => typeof(EventEditPage),
            "regular" => typeof(RegularPage),
            "regular.one" => typeof(RegularOnePage),
            "owes" => typeof(OwesPage),
            _ => typeof(SettingsPage),
        };
        var parameter = _pendingParameter;
        (_pendingParameter, _pendingPage) = (null, null);
        if (_returningTo is null)
        {
            Remember();
            if (_current is { } current && !_isForgotten)
                _back.Push(current);
            _forward.Clear();
        }
        _isForgotten = false;
        _current = _returningTo ?? new Visit(page, parameter) { Month = AppServices.Month };
        BackButton.Visibility = Ui.Show(_back.Count > 0);
        PageFrame.Navigate(type, parameter, new SuppressNavigationTransitionInfo());
        if (_returningTo?.State is { } state && PageFrame.Content is IKeepsViewState restored)
            restored.RestoreViewState(state);
        if (_returningTo?.Scrolled is { } scrolled && scrolled.Any(o => o > 0) && PageFrame.Content is Page opened)
        {
            // Once the list has its rows: until then there is nothing to scroll.
            opened.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                foreach (var (scroller, offset) in Scrollers(opened).Zip(scrolled))
                    scroller.ChangeView(null, offset, null, disableAnimation: true);
            });
        }
    }

    // The parts of a page that scroll, in the page's own order.
    private static IEnumerable<ScrollViewer> Scrollers(DependencyObject under) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(under)).Select(i => VisualTreeHelper.GetChild(under, i))
            .SelectMany(c => c is ScrollViewer scroller ? [scroller] : Scrollers(c));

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

    // Only while who owes whom is counted. The page itself stays open when that ends, with what to do about it.
    private void ShowOwes()
    {
        var sharing = AppServices.Workspace.Sharing;
        OwesItem.Visibility = Ui.Show(sharing is { HasRatio: true, Start: not null });
        OwesItem.Content = OwesText.Page;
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
        var wasMaximized = WindowPlacement.Restore(Handle, AppServices.Workspace.GetLocal("window"));
        // The window can be on another monitor now.
        scale = GetDpiForWindow(Handle) / 96.0;
        if (wasMaximized is null)
            AppWindow.Resize(new SizeInt32((int)(1280 * scale), (int)(800 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(1024 * scale);
            presenter.PreferredMinimumHeight = (int)(700 * scale);
            if (wasMaximized == true)
                presenter.Maximize();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
