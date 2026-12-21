#if DEBUG
using System.Globalization;
using FinanceTracker.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Services;

/// <summary>
/// Uses the app at random for a while, to find what makes it crash (tests/ClickTest/run.ps1). The same seed picks the
/// same way as long as the app is as quick, so a crash comes back often but not always. What it did is in clicks.txt in the data
/// folder, with what each control said: only for invented data. Debug builds only.
/// </summary>
internal sealed class ClickTest(MainWindow window, int seed, string statements)
{
    private static readonly string[] Pages = ["import", "review", "search", "summary", "history", "events", "regular", "owes", "rules", "categories", "settings"];

    private static readonly string[] Words = ["", "QUIBBLE", "Charity", "Gifts", "12.50", "0", "-3", "a", "Trip to Mars", "2026", "passphrase for tests", "()[]*\\", "Ünïcödé 💶"];

    // More rows than this, and the month is worth looking at. Fewer, and the test has deleted them.
    private const int EnoughRows = 50;

    private static string? _statements;

    /// <summary>Set while the test runs: nothing outside the app is opened, bought or downloaded.</summary>
    public static bool IsRunning => _statements is not null;

    private readonly Random _random = new(seed);
    private readonly string _log = Path.Combine(AppServices.DataFolder, "clicks.txt");
    private int _clicks;

    public async Task RunAsync(TimeSpan time)
    {
        _statements = statements;
        var end = DateTimeOffset.Now + time;
        var firstRunEnds = DateTimeOffset.Now + time / 10;
        Log($"seed {seed}");
        while (DateTimeOffset.Now < end)
        {
            if (!Ui.IsDialogOpen)
            {
                if (window.CurrentPage is Views.FirstRunPage && DateTimeOffset.Now > firstRunEnds)
                    window.FinishFirstRun();
                if (window.CurrentPage is not Views.FirstRunPage)
                {
                    if (AppServices.Workspace.Rows.Count < EnoughRows)
                        await ImportAsync();
                    else if (_random.Next(25) == 0)
                        Open(Pick(Pages));
                }
            }
            if (Controls() is { Count: > 0 } controls)
            {
                try
                {
                    Use(Pick(controls));
                }
                catch (Exception ex) when (App.GoOnAfter(ex))
                {
                    // Clicked from code, a button passes its error on to that code.
                }
            }
            await Task.Delay(_random.Next(10, 120));
        }
        Log($"done after {_clicks} clicks");
    }

    /// <summary>What a file dialog would have returned.</summary>
    public static IReadOnlyList<string> Files(string[] extensions) =>
        Directory.GetFiles(_statements!).Where(f => extensions.Contains(Path.GetExtension(f))).OrderBy(_ => Random.Shared.Next()).Take(Random.Shared.Next(3)).ToList();

    public static string? Folder() => Random.Shared.Next(3) == 0 ? null : Directory.CreateDirectory(Path.Combine(AppServices.DataFolder, "picked", $"{Random.Shared.Next(3)}")).FullName;

    public static string? NewFile(string name, string extension) =>
        Random.Shared.Next(3) == 0 ? null : Path.Combine(Directory.CreateDirectory(Path.Combine(AppServices.DataFolder, "saved")).FullName, Path.ChangeExtension(name, extension));

    private void Open(string page)
    {
        Log($"open {page}");
        window.Go(page);
    }

    private async Task ImportAsync()
    {
        Open("import");
        if (window.CurrentPage is IDebugSteps import)
            await import.DebugStepAsync($"add {_statements}");
        await Task.Delay(500);
    }

    // In what is on top: a menu or a list that dropped down, else a dialog, else the page with the window around it.
    private List<Control> Controls()
    {
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(window.Root.XamlRoot).Select(p => p.Child).OfType<FrameworkElement>().Where(c => c is not ToolTip).ToList();
        // The smoke behind a dialog is one of them, with nothing to click.
        return popups.Append(window.Root).Select(l => Under(l).ToList()).FirstOrDefault(c => c.Count > 0) ?? [];
    }

    private static IEnumerable<Control> Under(DependencyObject at)
    {
        if (at is UIElement { Visibility: Visibility.Collapsed } or Control { IsEnabled: false })
            yield break;
        if (at is Control { ActualWidth: > 0 } control && control is ButtonBase or ToggleSwitch or ComboBox or TextBox or PasswordBox or SelectorItem or TreeViewItem or NavigationViewItem or MenuFlyoutItem or CalendarDatePicker)
            yield return control;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
        {
            foreach (var found in Under(VisualTreeHelper.GetChild(at, i)))
                yield return found;
        }
    }

    private void Use(Control control)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(control) ?? FrameworkElementAutomationPeer.CreatePeerForElement(control);
        // Before it is used, as this can be the last thing the app does.
        Log($"{window.CurrentPage?.GetType().Name}{(Ui.IsDialogOpen ? " dialog" : "")}: {control.GetType().Name} {control.Name} '{peer?.GetName()}'");
        Problems.NoteClick(control, window.CurrentPage, window);
        _clicks++;
        switch (control)
        {
            case TextBox { IsReadOnly: false } box:
                box.Text = Pick(Words);
                break;
            case PasswordBox box:
                box.Password = Pick(Words);
                break;
            case ComboBox { Items.Count: > 0 } box:
                box.SelectedIndex = _random.Next(box.Items.Count);
                break;
            case CalendarDatePicker picker:
                picker.Date = _random.Next(4) == 0 ? null : DateTimeOffset.Now.Date.AddDays(-_random.Next(700));
                break;
            case TreeViewItem item when Above<TreeView>(item) is { } tree && _random.Next(3) > 0:
                tree.SelectedItem = tree.ItemFromContainer(item);
                break;
            default:
                if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                    invoke.Invoke();
                else if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
                    toggle.Toggle();
                else if (peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider select)
                    select.Select();
                else if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
                {
                    if (expand.ExpandCollapseState == Microsoft.UI.Xaml.Automation.ExpandCollapseState.Expanded)
                        expand.Collapse();
                    else
                        expand.Expand();
                }
                break;
        }
    }

    private static T? Above<T>(DependencyObject? at) where T : class
    {
        while (at is not null and not T)
            at = VisualTreeHelper.GetParent(at);
        return at as T;
    }

    private T Pick<T>(IReadOnlyList<T> from) => from[_random.Next(from.Count)];

    private void Log(string text) => File.AppendAllText(_log, $"{DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}\n");
}
#endif
