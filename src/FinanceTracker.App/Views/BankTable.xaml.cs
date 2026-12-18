using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A line of the list of supported banks.</summary>
public sealed class BankLine(SupportedBank bank, Action<string> edit)
{
    public string Name => bank.Name;
    public string Files => $"{bank.FilesToExport}, CSV";
    public string Covers => bank.Covers;
    public Visibility IsAdded => Ui.Show(bank.IsAdded);
    public Uri? Help => bank.HelpUrl is null ? null : new Uri(bank.HelpUrl);
    public string HelpName => $"How to export from {bank.Name}";
    public Visibility HasHelp => Ui.Show(bank.HelpUrl is not null);
    public Visibility CanEdit => Ui.Show(bank is { HelpUrl: null, FormatId: not null });
    public void Edit() => edit(bank.FormatId!);
}

/// <summary>The banks whose files can be imported, and a way to set up another.</summary>
public sealed partial class BankTable : UserControl
{
    public BankTable() => InitializeComponent();

    /// <summary>The user wants to describe another bank's files.</summary>
    public event EventHandler? SetUp;

    internal void Refresh() =>
        Lines.ItemsSource = SupportedBank.All(AppServices.Workspace.Formats).Select(b => new BankLine(b, id => _ = EditFormatAsync(id))).ToList();

    private void OnSetUp(object sender, RoutedEventArgs e) => SetUp?.Invoke(this, EventArgs.Empty);

    private async Task EditFormatAsync(string id)
    {
        if (!AppServices.Workspace.Formats.TryGetValue(id, out var format) || (await Pickers.OpenFilesAsync(".csv", ".txt")).FirstOrDefault() is not { } path)
            return;
        if (await FormatDialog.ShowAsync(path, new(id, format)) is not null)
            Refresh();
    }
}
