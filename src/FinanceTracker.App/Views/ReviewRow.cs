using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Column widths shared by every row: on a narrow window the account moves under the description.</summary>
public sealed partial class ReviewLayout : ObservableObject
{
    [ObservableProperty]
    public partial bool IsNarrow { get; set; }

    [ObservableProperty]
    public partial GridLength AccountWidth { get; set; } = new(92);

    [ObservableProperty]
    public partial double DescriptionWidth { get; set; } = 300;

    public void Fit(double pageWidth)
    {
        IsNarrow = pageWidth < 1040;
        AccountWidth = new GridLength(IsNarrow ? 0 : 92);
        // What the fixed columns, the gaps and the margins leave.
        DescriptionWidth = Math.Max(120, pageWidth - 734 - AccountWidth.Value);
    }
}

/// <summary>A row of the Review list. Kept while the data under it changes, so the list doesn't jump.</summary>
public sealed partial class ReviewRow : ObservableObject
{
    private static CategoryTree Tree => AppServices.Workspace.Tree;

    internal ReviewRow(LedgerRow row, ReviewLayout layout)
    {
        Row = row;
        Layout = layout;
    }

    internal LedgerRow Row { get; private set; }
    public ReviewLayout Layout { get; }
    public string Id => Row.Id;

    internal void Update(LedgerRow row)
    {
        Row = row;
        OnPropertyChanged(string.Empty);
    }

    // ---------------------------------------------------------- the bank's data

    public string Date => Ui.ShortDate(Row.Tx.Date);
    public string Description => Row.Tx.Description;
    public string Account => Row.Tx.Account;
    public string Amount => Money.Format(Row.Tx.Amount, Row.Tx.Currency);
    public Style AmountStyle => Ui.Style(Row.Tx.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle");
    /// <summary>Room for the description, less the pair's label next to it.</summary>
    public double NameWidth(double width) => Row.PairId is null ? width : width - 72;

    public string MoreName => $"More actions for {Description}";

    public string SecondLine(bool isNarrow)
    {
        var counterparty = Row.Tx.Counterparty == Row.Tx.Description ? Row.Tx.BankCategory : Row.Tx.Counterparty;
        return isNarrow ? string.Join(" · ", new[] { counterparty, Account }.Where(t => t != "")) : counterparty;
    }

    // ------------------------------------------------------------ classification

    public Style RowStyle => Ui.Style(Row.LikelyTransfer is not null && Row.NeedsReview ? "NoticeRowStyle"
        : Row.CategoryId is null && !Row.IsSplit ? "CautionRowStyle" : "RowStyle");

    public Visibility IsDone => Ui.Show((Row.IsReviewed || Row.IsUserCategory || Row.IsSplit) && !Row.NeedsReview);

    public string CategoryPath => Row.IsSplit
        ? string.Join(Environment.NewLine, Row.Split.Select(l => $"{Money.Format(l.Amount, Row.Tx.Currency)}  {(Tree.Leaf(l.CategoryId) is { } leaf ? Tree.Path(leaf.Id) : Categorizer.UncategorizedCategory)}"))
        : Row.CategoryId is { } id ? Tree.Path(id) : Row.LikelyTransfer is null ? Categorizer.UncategorizedCategory : "Own transfer?";

    public string CategoryStart => Row.IsSplit || Row.CategoryId is null ? "" : CategoryPath[..(CategoryPath.LastIndexOf('›') + 2)];
    public string CategoryEnd => Row.IsSplit ? $"Split into {Row.Split.Count}" : Row.CategoryId is null ? CategoryPath : CategoryPath[(CategoryPath.LastIndexOf('›') + 2)..];
    public string CategoryName => $"Category: {CategoryPath}. Change";
    public Visibility IsUncategorized => Ui.Show(Row is { CategoryId: null, IsSplit: false, LikelyTransfer: null });

    public Visibility HasTag => Ui.Show(!Row.IsTransfer && !Row.IsSplit);
    public Visibility HasNoTag => Ui.Show(Row.IsTransfer || Row.IsSplit);
    public string NoTagText => Row.IsSplit ? "Per line" : "Not tagged";
    public bool IsShared => Row.Tag == Tags.Shared;
    public bool IsPrivate => Row.Tag == Tags.Private;

    public Visibility HasSource => Ui.Show(Row.Source != RowSource.None || Row.Reason != "");
    public string SourceLabel => Row.Source switch
    {
        RowSource.Rule => "Rule",
        RowSource.Learned => "Learned",
        RowSource.Suggested => "Suggested",
        RowSource.You => "You",
        _ => "Rule",
    };
    public string SourceGlyph => Row.Source switch
    {
        RowSource.Learned => "",
        RowSource.Suggested => "",
        RowSource.You => "",
        _ => "",
    };
    public string SourceName => $"Source: {SourceLabel}. {Reason}";
    public int ConfidenceLevel => (int)Row.Confidence;
    public Visibility HasConfidence => Ui.Show(Row.Source is RowSource.Rule or RowSource.Learned or RowSource.Suggested);
    public string Reason
    {
        get
        {
            var tag = Row.IsTransfer || Row.IsSplit || Row.Tag is null ? ""
                : Row.IsUserTag ? $" You tagged it {Row.Tag}."
                : Row.TagRuleName != "" ? $" Tagged {Row.Tag} by rule '{Row.TagRuleName}'." : "";
            return Row.Reason.TrimEnd('.') + (Row.Reason == "" ? "" : ".") + tag;
        }
    }

    // ----------------------------------------------------------------- transfers

    public string PairId => Row.PairId ?? "";
    public Visibility HasPair => Ui.Show(Row.PairId is not null);
    public Visibility IsOneSided => Ui.Show(Row.IsOneSided);
    public Visibility IsLikelyTransfer => Ui.Show(Row.LikelyTransfer is not null && Row.NeedsReview);
    public string LikelyReason => Row.LikelyTransfer ?? "";

    // ---------------------------------------------------- what follows a change

    /// <summary>The change just made, which Undo takes back.</summary>
    internal UndoStep? LastChange { get; private set; }
    internal IReadOnlyList<string> Similar { get; private set; } = [];
    internal string? NewRuleId { get; private set; }
    private bool _isAsking;

    public string InfoText { get; private set; } = "";
    public Visibility HasInfo => Ui.Show(InfoText != "");
    public Visibility IsAsking => Ui.Show(_isAsking);
    public Visibility IsDoneInfo => Ui.Show(!_isAsking && LastChange is not null);
    public Visibility CanLearn { get; private set; }
    public Visibility HasSimilar => Ui.Show(Similar.Count > 0);
    public string SimilarLabel => $"Apply to {Similar.Count} similar {(Similar.Count == 1 ? "row" : "rows")} this month";
    public Visibility HasNewRule => Ui.Show(NewRuleId is not null);
    public InfoBarSeverity InfoSeverity => _isAsking ? InfoBarSeverity.Informational : InfoBarSeverity.Success;

    internal void Ask(string text, bool canLearn, IReadOnlyList<string> similar, UndoStep change)
    {
        (_isAsking, InfoText, CanLearn, Similar, LastChange, NewRuleId) = (true, text, Ui.Show(canLearn), similar, change, null);
        OnPropertyChanged(string.Empty);
    }

    internal void Say(string text, UndoStep change, string? newRuleId = null)
    {
        (_isAsking, InfoText, Similar, LastChange, NewRuleId) = (false, text, [], change, newRuleId);
        OnPropertyChanged(string.Empty);
    }

    internal void ClearInfo()
    {
        (_isAsking, InfoText, Similar, LastChange, NewRuleId) = (false, "", [], null, null);
        OnPropertyChanged(string.Empty);
    }
}
