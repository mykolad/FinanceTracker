using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <param name="Page">The first page of Settings, or one of the six under it.</param>
/// <param name="From">On the first page: the one the user came back from.</param>
internal sealed record SettingsRequest(string Page, string? From = null);

/// <summary>Settings: a first page that says how things are, and six pages under it.</summary>
public sealed partial class SettingsPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    // As MainWindow.Go knows them.
    internal const string First = "settings", DataPage = "settings.data", Accounts = "settings.accounts", Sorting = "settings.sorting", Sharing = "settings.sharing", Summary = "settings.summary", AppPage = "settings.app";

    /// <summary>The six, in the order they are listed.</summary>
    internal static readonly IReadOnlyList<(string Page, string Name, string Glyph)> All =
    [
        (DataPage, "Data and lock", "\uE72E"), (Accounts, "Accounts and banks", "\uE825"), (Sorting, "Sorting", "\uE8B7"),
        (Sharing, "Sharing costs", "\uE716"), (Summary, "Summary and investing", "\uE9D2"), (AppPage, "App and help", "\uE713"),
    ];

    private readonly Dictionary<string, (Button Button, TextBlock Status)> _lines = [];
    private SettingsGroup? _group;
    private SettingRow? _trial;
    private Button? _buy;
    private string? _opened;
    private bool _isListening = true;

    public SettingsPage()
    {
        InitializeComponent();
        StoreLicense.Changed += OnChanged;
        AppServices.Sync.StatusChanged += OnChanged;
        AppServices.Model.ModelsChanged += OnModelsChanged;
        AppServices.Model.DownloadChanged += OnChanged;
        Data.Changed += OnChanged;
        Unloaded += (_, _) => StopListening();
        _ = StoreLicense.RefreshAsync();
    }

    private static Workspace Data => AppServices.Workspace;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var request = e.Parameter as SettingsRequest ?? new SettingsRequest(First);
        _opened = request.From;
        if (All.FirstOrDefault(p => p.Page == request.Page) is not { Page: not null } page)
        {
            Place.Child = FirstPage();
            Loaded += (_, _) => DispatcherQueue.Later(() =>
            {
                // Back on the line that was opened.
                if (_opened is { } opened && _lines.TryGetValue(opened, out var line))
                    line.Button.Focus(FocusState.Programmatic);
            });
            Refresh();
            return;
        }
        _group = page.Page switch
        {
            DataPage => new DataSettings(), Accounts => new AccountSettings(), Sorting => new SortingSettings(), Sharing => new CostSettings(), Summary => new SummarySettings(), _ => new AppSettings(),
        };
        Place.Child = _group;
        Title.Visibility = Visibility.Collapsed;
        Trail.Visibility = Visibility.Visible;
        Trail.ItemsSource = new[] { "Settings", page.Name };
        Refresh();
        Loaded += (_, _) => DispatcherQueue.Later(() =>
        {
            if (!Ui.IsDialogOpen && FocusManager.FindFirstFocusableElement(_group) is Control control)
                control.Focus(FocusState.Programmatic);
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => StopListening();

    // Unloaded comes a moment later, and until then a page that was left would be filled again out of sight.
    private void StopListening()
    {
        _isListening = false;
        StoreLicense.Changed -= OnChanged;
        AppServices.Sync.StatusChanged -= OnChanged;
        AppServices.Model.ModelsChanged -= OnModelsChanged;
        AppServices.Model.DownloadChanged -= OnChanged;
        Data.Changed -= OnChanged;
    }

    public string SaveViewState() => _opened ?? "";

    public YearMonth ShownMonth => AppServices.Month;

    // What is typed in a box is saved only when the box is left.
    public bool HasUnsaved => AppLock.HasTyped(this);

    public void RestoreViewState(string state) => _opened = state == "" ? null : state;

    // The way back is quieter than the page itself. The bar's own colour for it has no effect here, and a colour on the text would hide the one under the mouse.
    private void OnTrailText(object sender, RoutedEventArgs e)
    {
        var text = (TextBlock)sender;
        text.Opacity = text.Text == "Settings" ? 0.7 : 1;
    }

    private void OnTrail(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && _group is not null)
            App.MainWindow.GoUp(First, All.First(p => p.Name == ((string[])Trail.ItemsSource)[1]).Page);
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void OnModelsChanged(object? sender, EventArgs e)
    {
        (_group as SortingSettings)?.ModelsChanged();
        Refresh();
    }

    private void Refresh()
    {
        if (!_isListening)
            return;
        _group?.Show();
        foreach (var (page, line) in _lines)
        {
            line.Status.Text = SettingsGroup.Status(page);
            AutomationProperties.SetName(line.Button, $"{All.First(p => p.Page == page).Name}, {line.Status.Text}");
        }
        if (_trial is null)
            return;
        _trial.IsShown = StoreLicense.IsLimitedBuild && !StoreLicense.IsPurchased;
        _trial.Text = "Excel export is limited to one free month, and History to the last 12 months." + (StoreLicense.FreeMonth is { } free ? $" Your free month is {free.Label}." : "");
        _buy!.Content = $"Buy Offworld Budget, {StoreLicense.Price} once";
    }

    private StackPanel FirstPage()
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var (page, name, glyph) in All)
        {
            var status = Ui.Text("", "MutedCaptionStyle");
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(name), status } };
            var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12 };
            Grid.SetColumn(words, 1);
            Grid.SetColumn(chevron, 2);
            var line = new Button
            {
                Style = Ui.Style("CardButtonStyle"), CornerRadius = new CornerRadius(4), Padding = new Thickness(16, 14, 16, 14), MinHeight = 68,
                Content = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { new FontIcon { Glyph = glyph, FontSize = 20 }, words, chevron } },
            };
            line.Click += (_, _) =>
            {
                _opened = page;
                App.MainWindow.Go(page);
            };
            _lines[page] = (line, status);
            list.Children.Add(line);
        }
        _buy = new Button { Style = Ui.Style("AccentButtonStyle") };
        _buy.Click += async (_, _) => await ExportDialog.BuyAsync();
        ToolTipService.SetToolTip(_buy, "Opens the Microsoft Store");
        _trial = new SettingRow("Trial", "", _buy);
        _trial.View.Margin = new Thickness(0, 16, 0, 0);
        list.Children.Add(_trial.View);
        return list;
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (_group is null || !await _group.DebugStepAsync(step))
            throw new InvalidOperationException($"No step '{step}' on this page of Settings.");
        await Task.Delay(100);
    }
#endif
}
