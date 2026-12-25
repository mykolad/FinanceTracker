using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using FinanceTracker.Parsing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A line of the list of supported banks.</summary>
public sealed class BankLine(SupportedBank bank, Action edit)
{
    public string Name => bank.Name;
    public string Files => $"{bank.FilesToExport}, {bank.FileFormat}";
    public string Covers => bank.Covers;
    public Visibility IsAdded => Ui.Show(bank.IsAdded);
    public Uri? Help => bank.HelpUrl is null ? null : new Uri(bank.HelpUrl);
    public string HelpName => $"How to export from {bank.Name}";
    public Visibility HasHelp => Ui.Show(bank.HelpUrl is not null);
    public Visibility CanEdit => Ui.Show(bank.FormatIds.Count > 0);
    public void Edit() => edit();
}

/// <summary>The banks whose files can be imported, and a way to set up another.</summary>
public sealed partial class BankTable : UserControl
{
    // As many as the page has room for in a window of the usual size, also while the model is downloaded.
    private const int Few = 5;

    private bool _showsAll;

    public BankTable()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AppServices.Workspace.Undone -= OnUndone;
            AppServices.Workspace.Undone += OnUndone;
        };
        Unloaded += (_, _) => AppServices.Workspace.Undone -= OnUndone;
    }

    // It can have been a change to a format.
    private void OnUndone(Storage.UndoStep step) => Refresh();

    /// <summary>The user wants to describe another bank's files.</summary>
    public event EventHandler? SetUp;

    internal void Refresh()
    {
        var all = SupportedBank.All(AppServices.Workspace.Formats);
        AllButton.Visibility = Ui.Show(all.Count > Few);
        AllButton.Content = _showsAll ? "Show fewer" : $"Show all {all.Count} banks";
        Lines.ItemsSource = (_showsAll ? all : SupportedBank.Few(all, AppServices.Workspace.Rows.Select(r => r.Tx.Bank), Few)).Select(b => new BankLine(b, () => _ = EditFormatAsync(b))).ToList();
    }

    private void OnAll(object sender, RoutedEventArgs e)
    {
        _showsAll = !_showsAll;
        Refresh();
    }

    private void OnSetUp(object sender, RoutedEventArgs e) => SetUp?.Invoke(this, EventArgs.Empty);

    private async Task EditFormatAsync(SupportedBank bank)
    {
        if ((await Pickers.OpenFilesAsync(".csv", ".txt")).FirstOrDefault() is not { } path)
            return;
        try
        {
            await EditFormatAsync(bank, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("The file can't be opened", $"Is {Path.GetFileName(path)} open in another program? Close it there and try again.");
        }
    }

    private async Task EditFormatAsync(SupportedBank bank, string path)
    {
        var formats = AppServices.Workspace.Formats.Where(f => bank.FormatIds.Contains(f.Key)).ToList();
        // The one this file is in. A file in a new layout can be for any of them.
        var known = formats.Where(f => new CsvFormatParser(f.Value).CanParse(path)).Take(1).ToList();
        if (known.Count == 0)
            known = formats.Count == 1 ? formats : await ChooseAsync(bank, formats);
        if (known is [var format] && await FormatDialog.ShowAsync(path, format) is not null)
            Refresh();
    }

    private static async Task<List<KeyValuePair<string, CsvFormat>>> ChooseAsync(SupportedBank bank, List<KeyValuePair<string, CsvFormat>> formats)
    {
        var box = new ComboBox { ItemsSource = formats.Select(f => f.Value.Account).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = Ui.Dialog($"Which format of {bank.Name}?", new StackPanel
        {
            Spacing = 12,
            Width = 360,
            Children = { Ui.Text("This file is in a layout the app doesn't know yet. Choose the format it replaces."), Ui.Labelled("Set up with the account", box) },
        }, "Next");
        return formats.Count > 0 && await Ui.ShowAsync(dialog) == ContentDialogResult.Primary ? [formats[box.SelectedIndex]] : [];
    }
}
