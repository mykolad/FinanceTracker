using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Which columns the spending table has between a category and its total.</summary>
/// <param name="SharesCosts">Shared and Private have a column each. Not when only one of them is shown.</param>
/// <param name="ShowsMine">The total is somebody's share. The whole cost is in a column of its own.</param>
/// <param name="ShowsAdded">With the whole of shared costs alone: how much of them the partner paid.</param>
/// <param name="Shared">What the first column is called.</param>
/// <param name="Total">What the last one is called.</param>
public sealed record SpendingColumns(bool SharesCosts, bool ShowsMine = false, bool ShowsAdded = false, string Shared = "", string Total = "Spent")
{
    public double SharedWide => ShowsMine && SharesCosts ? 170 : ShowsMine || SharesCosts || ShowsAdded ? 100 : 0;
    public double PrivateWide => SharesCosts ? 100 : 0;
}

/// <summary>Spending by category, which opens down to the payments. Summary has it for a month, the partner's page for what is shared, and an event for its payments.</summary>
public sealed partial class SpendingTable : UserControl
{
    // A subcategory's transactions are listed up to this many; the rest are one click away in Transactions.
    private const int TransactionsListed = 10;

    private SpendingLine? _spending;
    private SpendingColumns _columns = new(false);

    public SpendingTable() => InitializeComponent();

    /// <summary>The categories that are open.</summary>
    public HashSet<string> Opened { get; } = [];

    /// <summary>The user wants to see a line's payments in Transactions. For a single payment it is a line with that one and no id.</summary>
    public event EventHandler<SpendingLine>? Asked;

    internal void Show(SpendingLine spending, SpendingColumns columns)
    {
        (_spending, _columns) = (spending, columns);
        SharedHeadText.Visibility = Ui.Show(columns.SharedWide > 0);
        PrivateHeadText.Visibility = Ui.Show(columns.SharesCosts);
        (SharedHead.Width, PrivateHead.Width) = (new GridLength(columns.SharedWide), new GridLength(columns.PrivateWide));
        (SharedHeadText.Text, TotalHeadText.Text) = (columns.Shared, columns.Total);
        ShowLines();
    }

    private void ShowLines()
    {
        var lines = new List<SummaryLine>();
        var categories = _spending!.Children;
        var widest = categories.Select(c => c.Total).DefaultIfEmpty(0).Max();
        // One that got more back than it cost is no part of it, or the others would come to more than 100%.
        var all = categories.Sum(c => Math.Max(0, c.Total));
        foreach (var category in categories)
        {
            lines.Add(Expandable(category, 0));
            if (!Opened.Contains(category.Id))
                continue;
            // What has no category yet has nothing between it and its payments.
            if (category.Children.Count == 0)
                List(category);
            foreach (var subcategory in category.Children)
            {
                lines.Add(Expandable(subcategory, 1));
                if (Opened.Contains(subcategory.Id))
                    List(subcategory);
            }
        }
        Lines.ItemsSource = lines;

        SummaryLine Expandable(SpendingLine line, int level) => new(line, _columns, level, Opened.Contains(line.Id), widest, all, () =>
        {
            if (!Opened.Remove(line.Id))
                Opened.Add(line.Id);
            ShowLines();
        }, () => Asked?.Invoke(this, line));

        void List(SpendingLine line)
        {
            lines.AddRange(line.Parts.Take(TransactionsListed).Select(p => new SummaryLine(p, _columns, () => Asked?.Invoke(this, line with { Id = "", Name = p.Row.Tx.Description, Parts = [p] }))));
            if (line.Parts.Count > TransactionsListed)
                lines.Add(new SummaryLine($"Show all {line.Parts.Count:N0} rows in Transactions", _columns, () => Asked?.Invoke(this, line)));
        }
    }
}

/// <summary>A category, a subcategory or a transaction in the spending table.</summary>
public sealed class SummaryLine
{
    private readonly Action _click;
    private readonly Action? _show;
    private readonly SpendingColumns _columns;

    internal SummaryLine(SpendingLine line, SpendingColumns columns, int level, bool isOpen, decimal widest, decimal all, Action click, Action show)
    {
        (_click, _columns) = (click, columns);
        Name = line.Name;
        Indent = new Thickness(level * 20, 0, 0, 0);
        Icon = CategoryIcons.Of(AppServices.Workspace.Tree, line.Id);
        Arrow = isOpen ? "" : "";
        NameStyle = Ui.Style(level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        TotalStyle = Ui.Style(line.Total < 0 ? level == 0 ? "IncomingAmountStyle" : "RefundFigureStyle" : level == 0 ? "AmountStyle" : "FigureStyle");
        BarHeight = level == 0 ? 14 : 8;
        Shared = _columns.ShowsAdded ? Or(-line.Parts.Where(p => p.Row.Added is not null).Sum(p => p.Whole)) : line is { Shared: 0, WholeShared: 0 } ? "–" : SharedAs(line.WholeShared, line.Shared);
        Private = line.Private == 0 ? "–" : Money.Spent(line.Private);
        SharedStyle = Ui.Style(line.Shared < 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        PrivateStyle = Ui.Style(line.Private < 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        Total = Money.Spent(line.Total);
        if (level == 0 && line.Total > 0)
            Percent = line.Total / all < 0.005m ? "<1%" : $"{Math.Round(line.Total / all * 100, MidpointRounding.AwayFromZero)}%";
        if (line.Total < 0)
            (Note, NoteStyle) = (IsIncome(line.Parts[0]) ? "Money in" : "More refunded than spent", Ui.Style("RefundFigureStyle"));
        else if (level > 0 && line.Refunded > 0 && !IsIncome(line.Parts[0]))
            NameNote = $"includes {Money.Base(line.Refunded)} refunded";
        // A category that came out ahead on refunds has no bar to draw.
        static double Positive(decimal amount) => (double)Math.Max(0, amount);
        // One bar of its own when spending isn't split into Shared and Private.
        var (shared, own, untagged) = _columns.SharesCosts ? (Positive(line.Shared), Positive(line.Private), Positive(line.Untagged)) : (Positive(line.Total), 0, 0);
        if (line.Total < 0)
            (shared, own, untagged) = (0, 0, 0);
        FirstBarStyle = Ui.Style(_columns.SharesCosts ? "SharedBarStyle" : "SpendBarStyle");
        SharedWidth = Star(shared);
        PrivateWidth = Star(own);
        UntaggedWidth = Star(untagged);
        RestWidth = Star(Math.Max(0, (double)widest - shared - own - untagged));
        Spoken = $"{line.Name}, {Total}{(Percent == "" ? "" : $", {Percent} of the spending shown")}{(NameNote == "" ? "" : ", " + NameNote)}, {(isOpen ? "expanded" : "collapsed")}";
        HasBar = HasArrow = Visibility.Visible;
        _show = show;
        ShowTip = $"Show {Ui.Transactions(line.Parts.Select(p => p.Row).Distinct().Count())} of {line.Name} in Transactions";
    }

    internal SummaryLine(LedgerPart part, SpendingColumns columns, Action click)
    {
        (_click, _columns) = (click, columns);
        Name = part.Row.Tx.Description;
        // A description such as an invoice's number says little without it.
        if (!Name.Contains(part.Row.Tx.Counterparty, StringComparison.OrdinalIgnoreCase))
            Who = part.Row.Tx.Counterparty;
        Date = Ui.ShortDate(part.Row.Tx.Date);
        if (part.Row.Added is not null)
            NameNote = $"{SharingText.Partner} paid · added by you";
        else if (part.Converted is not null)
            NameNote = $"{EventText.Amount(part.Original, part.Row.Tx.Currency)}, converted";
        HasDate = Visibility.Visible;
        var amount = Money.Spent(-part.Amount);
        if (part.Amount > 0)
            SharedStyle = PrivateStyle = Ui.Style("RefundFigureStyle");
        Shared = _columns.ShowsAdded ? part.Row.Added is null ? "" : amount : part.Tag == Tags.Shared ? SharedAs(-part.Whole, -part.Amount) : "";
        Private = part.Tag == Tags.Private ? amount : "";
        Total = amount;
        NameSpan = 2;
        TotalStyle = Ui.Style(part.Amount > 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        Spoken = $"{Name}, {(Who == "" ? "" : Who + ", ")}{Date}, {(part.Amount <= 0 ? "" : IsIncome(part) ? "money in, " : "refund of ")}{Total}{(NameNote == "" ? "" : ", " + NameNote)}";
    }

    internal SummaryLine(string text, SpendingColumns columns, Action click)
    {
        (_click, _columns) = (click, columns);
        Name = text;
        NameSpan = 2;
        Spoken = text;
        NameStyle = Ui.Style("MutedTextStyle");
    }

    // Only in an event, where a friend's share takes away from what it cost.
    // Without a category nobody knows yet whether it is a refund.
    private static bool IsIncome(LedgerPart part) => part.SectionId is CategoryTree.Income or null;

    private static string Or(decimal amount) => amount == 0 ? "–" : Money.Spent(amount);

    private string SharedAs(decimal whole, decimal mine) => !_columns.ShowsMine ? Money.Spent(mine) : _columns.SharesCosts ? $"{Money.Spent(whole)} → {Money.Spent(mine)}" : Money.Spent(whole);

    public GridLength SharedColumn => new(_columns.SharedWide);
    public GridLength PrivateColumn => new(_columns.PrivateWide);
    public Visibility HasShared => Ui.Show(_columns.SharedWide > 0);
    public Visibility HasPrivate => Ui.Show(_columns.PrivateWide > 0);
    public Visibility HasGround => Ui.Show(_columns.ShowsMine);
    public Style FirstBarStyle { get; } = Ui.Style("SharedBarStyle");
    public Style SharedStyle { get; } = Ui.Style("MutedFigureStyle");
    public Style PrivateStyle { get; } = Ui.Style("MutedFigureStyle");

    /// <summary>Of all categories together, for a top one.</summary>
    public string Percent { get; } = "";

    /// <summary>About refunds: after the name, as there is a bar, or where the bar would be.</summary>
    public string NameNote { get; } = "";
    public string Note { get; } = "";
    public Style NoteStyle { get; } = Ui.Style("MutedFigureStyle");
    public Visibility HasNote => Ui.Show(Note != "");
    public string Name { get; }

    /// <summary>Who was paid, or who it is from, where the name doesn't say so already.</summary>
    public string Who { get; } = "";
    public Visibility HasWho => Ui.Show(Who != "");
    public string Date { get; } = "";
    public string Spoken { get; }
    public string Arrow { get; } = "";
    public string Icon { get; } = "";
    public Visibility HasIcon => Ui.Show(Icon != "");
    public string Shared { get; } = "";
    public string Private { get; } = "";
    public string Total { get; } = "";
    public Thickness Indent { get; } = new(40, 0, 0, 0);
    public int NameSpan { get; } = 1;
    public double BarHeight { get; } = 8;
    public Style NameStyle { get; } = Ui.Style("BodyTextBlockStyle");
    public Style TotalStyle { get; } = Ui.Style("FigureStyle");
    public GridLength SharedWidth { get; }
    public GridLength PrivateWidth { get; }
    public GridLength UntaggedWidth { get; }
    public GridLength RestWidth { get; } = new(1, GridUnitType.Star);
    public Visibility HasBar { get; } = Visibility.Collapsed;
    public Visibility HasArrow { get; } = Visibility.Collapsed;
    public Visibility HasDate { get; } = Visibility.Collapsed;
    public void Click() => _click();
    public void Show() => _show!();
    public Visibility CanShow => Ui.Show(_show is not null);
    public string ShowTip { get; } = "";

    internal static GridLength Star(double value) => new(value, GridUnitType.Star);
}
