using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Storage;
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
    private static readonly Dictionary<string, string> Under = new() { ["event"] = "events", ["event.edit"] = "events", ["regular.one"] = "regular",
        [SettingsPage.DataPage] = SettingsPage.First, [SettingsPage.Accounts] = SettingsPage.First, [SettingsPage.Sorting] = SettingsPage.First,
        [SettingsPage.Sharing] = SettingsPage.First, [SettingsPage.Summary] = SettingsPage.First, [SettingsPage.AppPage] = SettingsPage.First };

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

    // How Review was left, for the next time it is opened from the menu. Not when it only showed what another page opened it with.
    private (string State, IReadOnlyList<double> Scrolled, Ledger.YearMonth Month)? _review;

    /// <summary>What the user had chosen on Review before something else opened it, or null.</summary>
    public string? ReviewAsLeft => _review?.State;

    public bool IsClosed { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Size();
        ApplyTheme();
        AppServices.Model.LookAtGraphics();
        AppServices.Sync.StatusChanged += (_, _) => ShowSyncStatus();
        AppServices.Workspace.Changed += (_, _) => ShowOwes();
        ShowOwes();
        AppServices.Workspace.LastChangeChanged += (_, _) => ShowUndo();
        UndoneBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => UndoneBar.Visibility = Ui.Show(UndoneBar.IsOpen));
        ProblemBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => ProblemBar.Visibility = Ui.Show(ProblemBar.IsOpen));
        ReplacedBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => ReplacedBar.Visibility = Ui.Show(ReplacedBar.IsOpen));
        AppServices.Workspace.Replaced += OnReplaced;
        AppServices.Workspace.Changed += (_, _) => Problems.Log.Note("Data changed");
        RootGrid.AddHandler(UIElement.TappedEvent, new Microsoft.UI.Xaml.Input.TappedEventHandler((_, e) => Problems.NoteClick(e.OriginalSource, CurrentPage, this)), handledEventsToo: true);
        Problems.WatchForShutdown(Handle);
        // Also when the user turns to another app: a shutdown or an update doesn't always let this one close by itself.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && !IsClosed)
                SaveSession();
        };
        AppWindow.Closing += (_, _) =>
        {
            // Closed without Save, as with Cancel.
            DetailsDialog.CancelOpen();
            SaveSession();
        };
        Closed += (_, _) =>
        {
            IsClosed = true;
            FileCopies.Remove();
            // Windows gives no time for that when the PC goes to sleep.
            if (!AppLock.IsSuspending)
                AppServices.Sync.Finish();
            Problems.Log.End();
            Problems.EndProcess();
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
        WholeText.Follow(RootGrid);
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnPointerPressed), handledEventsToo: true);
        AddKey(Windows.System.VirtualKey.Left, GoBack);
        AddKey(Windows.System.VirtualKey.Right, GoForward);
        AddUndoKey();
        AddKey(Windows.System.VirtualKey.F, OnSearchKey, Windows.System.VirtualKeyModifiers.Control);
        ShowUndo();
        if (Problems.Log.HasCrashed)
            ShowProblem("Offworld Budget closed unexpectedly last time.", "Your changes up to then are saved.");
#if DEBUG
        DebugCapture.Start(this, RootGrid);
#endif
    }

    public IntPtr Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public FrameworkElement Root => RootGrid;

    public Page? CurrentPage => (Nav.Visibility == Visibility.Visible ? PageFrame : FirstRunFrame).Content as Page;

    /// <summary>Something went wrong that nothing expected, and the app goes on.</summary>
    public void ShowError() => ShowProblem("Something went wrong.", "Your last action may not have been done. What you did before it is saved. If this page looks wrong, open another one and come back.");

    private void ShowProblem(string title, string message)
    {
        (ProblemBar.Title, ProblemBar.Message) = (title, message);
        ProblemBar.IsOpen = true;
    }

    private async void OnReport(object sender, RoutedEventArgs e)
    {
        if (await ProblemDialogs.ReportAsync())
            ProblemBar.IsOpen = false;
    }

    public void FinishFirstRun()
    {
        AppServices.Workspace.SetLocal("setupDone", "1");
        FirstRunFrame.Visibility = Visibility.Collapsed;
        FirstRunFrame.Content = null;
        Nav.Visibility = Visibility.Visible;
        // The answers of the setup are changed where they are shown, and not from a page that knows nothing of them.
        AppServices.Workspace.ForgetChanges();
        SizeAfterSetup();
        ShowUndo();
        Go("import");
    }

    // All the data is another now, so no page may go on showing what there was, nor Back lead to it.
    private void OnReplaced(DataReplaced how)
    {
        Problems.Log.Note($"Data replaced: {how}");
        var data = AppServices.Workspace;
        AppServices.ForgetShown();
        data.SetLocal("session", null);
        if (data.Rows.Count == 0)
        {
            data.SetLocal(ReviewPage.HiddenSetting, null);
            data.SetLocal("ownNameAsked", null);
        }
        _back.Clear();
        _forward.Clear();
        (_current, _review, _undoneRows) = (null, null, []);
        UndoneBar.IsOpen = false;
        // The setup stays open, and asks again what it asked about the data of before.
        if (Nav.Visibility != Visibility.Visible)
        {
            (FirstRunFrame.Content as FirstRunPage)?.StartAnew();
            return;
        }
        Go(data.Rows.Count > 0 ? "review" : "import");
        ReplacedBar.Title = how switch
        {
            DataReplaced.ResetElsewhere => "Your data was reset on another device.",
            DataReplaced.RestoredElsewhere => "Another device went back to a snapshot.",
            _ => data.Rows.Count > 0 ? "You are back at the snapshot." : "Your data was reset.",
        };
        ReplacedBar.Message = data.Snapshots.Any(s => s.IsAutomatic) ? $"What was on this PC before is kept as a snapshot for {Snapshot.KeptFor.Days} days." : "";
        ReplacedBar.IsOpen = true;
    }

    private void OnSnapshots(object sender, RoutedEventArgs e)
    {
        ReplacedBar.IsOpen = false;
        Go(SettingsPage.DataPage);
    }

    /// <summary>To the page that this one is under: back, where the user came from there.</summary>
    public void GoUp(string page, object? parameter = null)
    {
        if (_back.TryPeek(out var last) && last.Page == page)
            GoBack();
        else
            Go(page, parameter);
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

    // From any page. On the page itself, back to the box.
    private void OnSearchKey()
    {
        if (Nav.Visibility != Visibility.Visible || Ui.IsDialogOpen)
            return;
        if (PageFrame.Content is SearchPage page)
            page.FocusBox();
        else
            Go("search");
    }

    private void AddKey(Windows.System.VirtualKey key, Action action, Windows.System.VirtualKeyModifiers modifiers = Windows.System.VirtualKeyModifiers.Menu)
    {
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
    }

    // ------------------------------------------------------------------------ undo

    private IReadOnlyList<string> _undoneRows = [];

    private void AddUndoKey()
    {
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Z, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        accelerator.Invoked += (_, args) =>
        {
            // Where something is being typed, the keys take back the typing.
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or PasswordBox or RichEditBox)
                return;
            args.Handled = true;
            Undo();
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
    }

    private void ShowUndo()
    {
        var last = AppServices.Workspace.LastChange;
        UndoButton.Visibility = Nav.Visibility;
        UndoButton.IsEnabled = last is not null;
        var what = last is null ? "" : last.Text == "" ? "the last change" : last.Text;
        ToolTipService.SetToolTip(UndoButton, last is null ? null : new ToolTip { Content = new TextBlock { Text = $"Undo: {what}\nCtrl+Z", TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UndoButton, last is null ? "Undo" : $"Undo: {what}");
        // Something else was done since, so the message is about the past.
        if (!_isUndoing)
            UndoneBar.IsOpen = false;
    }

    private bool _isUndoing;

    private void OnUndo(object sender, RoutedEventArgs e) => Undo();

    /// <summary>Takes back the last change, on whichever page it was made.</summary>
    public void Undo()
    {
        if (Nav.Visibility == Visibility.Visible && AppServices.Workspace.LastChange is { } step)
            TakeBack(step);
    }

    /// <summary>Takes back one change and says what came of it. For every button that does, at the top or next to a message.</summary>
    internal void TakeBack(UndoStep step)
    {
        var data = AppServices.Workspace;
        var isSetup = FirstRunFrame.Visibility == Visibility.Visible;
        if ((Nav.Visibility != Visibility.Visible && !isSetup) || Ui.IsDialogOpen)
            return;
        var before = data.Rows.ToDictionary(r => r.Id);
        _isUndoing = true;
        UndoResult result;
        try
        {
            result = data.TakeBack(step);
        }
        finally
        {
            _isUndoing = false;
        }
        // The message is on the pages, which aren't there yet. What the setup shows says it.
        if (isSetup)
            return;
        // Also the rows that go another way because of a rule, a category or an event.
        _undoneRows = data.Rows.Where(r => before.TryGetValue(r.Id, out var was) && !was.LooksLike(r)).Select(r => r.Id).ToList();
        // In quotes, as the words are those of when it was done: "Eating out is now Private" would read as if it still were.
        var what = step.Text == "" ? "The last change" : $"“{step.Text}”";
        UndoneBar.Severity = result == UndoResult.All ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        UndoneBar.Title = result == UndoResult.Nothing ? "Not undone:" : "Undone:";
        UndoneBar.Message = what + result switch
        {
            UndoResult.All => "",
            UndoResult.Part => " Part of it was changed again since, so that part stays.",
            _ => " It was changed again since, or is in use by now, so it stays.",
        };
        UndoneRows.Content = $"Show {Ui.Rows(_undoneRows.Count)}";
        UndoneRows.Visibility = Ui.Show(_undoneRows.Count > 0);
        UndoneBar.IsOpen = true;
    }

    private void OnUndoneRows(object sender, RoutedEventArgs e) => Go("review", new ReviewRequest(_undoneRows, "Undone", IsAnyMonth: true, WithTransfers: true));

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

    internal void SaveSession()
    {
        var data = AppServices.Workspace;
        // The setup's window has a size of its own, which isn't the one to open the app with.
        if (Nav.Visibility == Visibility.Visible)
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
        if (page is ReviewPage { IsForRequest: false } review)
            _review = (current.State!, current.Scrolled, review.ShownMonth);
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
            "search" => typeof(SearchPage),
            _ => typeof(SettingsPage),
        };
        Problems.Log.Note($"Page {page}");
        // It stays when the page only went because of what was undone.
        if (!_isForgotten)
            UndoneBar.IsOpen = false;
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
        PageFrame.Navigate(type, type == typeof(SettingsPage) ? new SettingsRequest(page, parameter as string) : parameter, new SuppressNavigationTransitionInfo());
        var asLeft = _returningTo is null && page == "review" && parameter is null ? _review : null;
        if ((_returningTo?.State ?? asLeft?.State) is { } state && PageFrame.Content is IKeepsViewState restored)
            restored.RestoreViewState(state);
        // Another month has other rows at that place.
        if ((_returningTo?.Scrolled ?? (asLeft?.Month == AppServices.Month ? asLeft?.Scrolled : null)) is { } scrolled && scrolled.Any(o => o > 0) && PageFrame.Content is Page opened)
        {
            // Once the list has its rows: until then there is nothing to scroll.
            opened.Loaded += (_, _) => ScrollTo(opened, scrolled);
        }
    }

    /// <summary>Puts Review's list back where it was before something else opened the page, if it still shows that month.</summary>
    public void ScrollReviewAsLeft(Page page)
    {
        if (_review is { } left && left.Month == AppServices.Month)
            ScrollTo(page, left.Scrolled);
    }

    private void ScrollTo(Page opened, IReadOnlyList<double> scrolled) =>
        DispatcherQueue.Later(() =>
        {
            foreach (var (scroller, offset) in Scrollers(opened).Zip(scrolled))
                scroller.ChangeView(null, offset, null, disableAnimation: true);
        }, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

    // The parts of a page that scroll, in the page's own order.
    internal static IEnumerable<ScrollViewer> Scrollers(DependencyObject under) =>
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
        var locked = AppServices.Workspace.Sync.Locked;
        SyncNotice.Visibility = waiting is null ? Visibility.Collapsed : Visibility.Visible;
        (SyncNoticeTitle.Text, SyncNoticeText.Text) = locked is { NeedsNewerApp: true } ? ("Sync folder is encrypted", "A newer version of the app did that. Update the app on this PC")
            : locked is { Key: null } ? ("Sync has stopped", "The folder may not be encrypted any more. Settings asks you about it")
            : locked is null && AppServices.Workspace.Sync.IsHeld ? ("Sync is waiting for you", "Settings asks whether to encrypt the new folder")
            : locked is not null ? ("Sync folder is encrypted", "It needs the passphrase from your other PC") : ("Waiting for the sync folder", waiting ?? "");
        SyncNoticeLink.Visibility = Ui.Show(locked is { NeedsNewerApp: false } || (locked is null && AppServices.Workspace.Sync.IsHeld));
    }

    private void OnSyncNotice(object sender, RoutedEventArgs e) => Go(SettingsPage.DataPage);

    public bool IsMinimized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    // AppWindow sizes are physical pixels, so the design's 1280×800 is scaled by the monitor's DPI.
    private void Size()
    {
        if (AppServices.Workspace.GetLocal("setupDone") is null)
        {
            SetMinimum(SetupWidth, 560);
            Center(SetupWidth, SetupHeight);
            return;
        }
        var wasMaximized = WindowPlacement.Restore(Handle, AppServices.Workspace.GetLocal("window"));
        // The window can be on another monitor now.
        SetMinimum(1024, 700);
        if (wasMaximized is null)
            AppWindow.Resize(new SizeInt32((int)(1280 * Scale), (int)(800 * Scale)));
        if (wasMaximized == true && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();
    }

    // The card of the setup with a margin around it, and as high as its longest step.
    private const int SetupWidth = 784, SetupHeight = 790;

    // The pages need more room than the setup had.
    private void SizeAfterSetup()
    {
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        var wasMaximized = presenter?.State == OverlappedPresenterState.Maximized;
        // Also then, or the window would have the setup's size once it is no longer maximized.
        if (wasMaximized)
            presenter!.Restore();
        SetMinimum(1024, 700);
        Center(1280, 800);
        if (wasMaximized)
            presenter!.Maximize();
    }

    private double Scale => GetDpiForWindow(Handle) / 96.0;

    private RectInt32 WorkArea => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    // No more than the monitor has room for, or the buttons at the bottom would be off a small screen.
    private SizeInt32 Fitting(int width, int height, RectInt32 area) => new(Math.Min((int)(width * Scale), area.Width), Math.Min((int)(height * Scale), area.Height));

    private void SetMinimum(int width, int height)
    {
        var size = Fitting(width, height, WorkArea);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight) = (size.Width, size.Height);
    }

    // In the middle of the monitor the window is on.
    private void Center(int width, int height)
    {
        var area = WorkArea;
        var size = Fitting(width, height, area);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
