using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A past choice on a button.</summary>
public sealed class ChoiceChip
{
    internal ChoiceChip(ReviewRow row, PastChoice choice, bool isFiled)
    {
        IsFiled = Ui.Show(isFiled);
        (Row, Choice) = (row, choice);
        var tree = AppServices.Workspace.Tree;
        var currency = row.Row.Tx.Currency;
        string Name(string? id) => tree.Leaf(id)?.Name ?? Categorizer.UncategorizedCategory;
        string Tagged(string? tag) => tag is null || !AppServices.Workspace.SharesCosts ? "" : $", {tag}";
        Label = (choice.IsSplit ? $"Split {string.Join(" + ", choice.Split.Select(l => Money.Format(Math.Abs(l.Amount), currency)))}" : Name(choice.CategoryId) + Tagged(choice.Tag))
            + (choice.Times > 1 ? $" · {choice.Times}×" : "");
        Details = choice.IsSplit
            ? string.Join(Environment.NewLine, choice.Split.Select(l => $"{Money.Format(l.Amount, currency)}  {(tree.Leaf(l.CategoryId) is null ? Name(null) : tree.Path(l.CategoryId!))}{Tagged(l.Tag)}"))
            : (tree.Leaf(choice.CategoryId) is null ? Name(null) : tree.Path(choice.CategoryId!)) + Tagged(choice.Tag);
    }

    internal ReviewRow Row { get; }
    internal PastChoice Choice { get; }
    public string Label { get; }
    public string Details { get; }

    /// <summary>The way the row is filed now, so choosing it accepts the guess.</summary>
    public Visibility IsFiled { get; }
    public string Spoken => $"File as {Details}";
}

/// <summary>What stands above a merchant's rows: who it is, and what its buttons would do right now.</summary>
public sealed class GroupHeader
{
    internal static readonly GroupHeader None = new();

    public string Title { get; init; } = "";
    public string Sum { get; init; } = "";
    public string More { get; init; } = "";

    /// <summary>Null when only some of the rows are ticked.</summary>
    public bool? IsTicked { get; init; } = false;
    public bool HasTicks { get; init; }

    /// <summary>"All 4 rows:" or "2 of 4 ticked:".</summary>
    public string Scope { get; init; } = "";

    /// <summary>All of it looks like transfers to the user's own account, which is then what is asked.</summary>
    public bool IsTransfer { get; init; }
    public string Confirm { get; init; } = "";

    public string TickName => $"Tick all rows of {Title}";
    public string CategoryTip { get; init; } = "";
    public string SharedTip { get; init; } = "";
    public string PrivateTip { get; init; } = "";
    public string ConfirmTip { get; init; } = "";
    public string EventLabel { get; init; } = "";
    public string EventTip { get; init; } = "";

    public string LeaveOutTip { get; init; } = "";

    public Visibility HasMore => Ui.Show(More != "");
    public Visibility CanClear => Ui.Show(HasTicks);
    public Visibility HasActions => Ui.Show(!IsTransfer);
    public Visibility AsksTransfer => Ui.Show(IsTransfer);
    public Visibility HasTagActions => Ui.Show(!IsTransfer && AppServices.Workspace.SharesCosts);
    public Visibility HasKinds => Ui.Show(AppServices.Workspace.Sharing.HasKinds);
}

/// <summary>Column widths shared by every row: on a narrow window the account moves under the description.</summary>
public sealed partial class ReviewLayout : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth), nameof(IsPrivateShort))]
    public partial bool IsNarrow { get; set; }

    /// <summary>Rows are grouped by merchant and can be ticked to set them together.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateWidth))]
    public partial Visibility IsGrouped { get; set; } = Visibility.Collapsed;

    /// <summary>Room for the tick in front of the date, in rows and in the header alike.</summary>
    public GridLength DateWidth => new(IsGrouped == Visibility.Visible ? 72 : 46);

    [ObservableProperty]
    public partial GridLength AccountWidth { get; set; } = new(92);

    /// <summary>Whether spending is split into Shared and Private at all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth), nameof(HasTags))]
    public partial bool SharesCosts { get; set; } = true;

    /// <summary>There is more than one kind of shared to choose from. Private then has no room for its word.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth), nameof(IsPrivateShort))]
    public partial bool HasKinds { get; set; }

    public bool IsPrivateShort => HasKinds || IsNarrow;

    public GridLength TagWidth => new(!SharesCosts ? 0 : HasKinds ? IsNarrow ? 104 : 178 : IsNarrow ? 76 : 158);
    public Visibility HasTags => Ui.Show(SharesCosts);

    [ObservableProperty]
    public partial double DescriptionWidth { get; set; } = 300;

    public void Fit(double pageWidth)
    {
        if (pageWidth == 0)
            return;
        IsNarrow = pageWidth < 1040;
        AccountWidth = new GridLength(IsNarrow ? 0 : 92);
        // What the fixed columns, the gaps and the margins leave.
        DescriptionWidth = Math.Max(120, pageWidth - 618 - AccountWidth.Value - TagWidth.Value);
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

    /// <summary>With the year when that isn't the one being looked at.</summary>
    public string Date => Ui.ShortDate(Row.Tx.Date) + (Row.Tx.Date.Year == AppServices.Month.Year ? "" : $"\n{Row.Tx.Date.Year}");
    public string Description => Row.Tx.Description;
    public string Account => Row.Tx.Account;
    public string Amount => Money.Signed(Row.Tx.Amount, Row.Tx.Currency);

    /// <summary>"Anna 33.05 €": what of it the partner owes. Nothing for a joint account.</summary>
    public string TheirShare
    {
        get
        {
            var sharing = AppServices.Workspace.Sharing;
            if (sharing.Start is not { } start || Row.Tx.Date < start.From || Row.Tx.Currency != start.Currency || sharing.IsJoint(Row.Tx) || !Row.Parts.Any(p => p.KindId is not null))
                return "";
            return $"{SharingText.Partner} {Money.Format(-Row.Parts.Where(p => p.KindId is not null).Sum(p => p.Amount - sharing.Mine(p.Amount, p.KindId, Row.Tx.Date)), start.Currency)}";
        }
    }
    public Visibility HasTheirShare => Ui.Show(TheirShare != "");
    public Style AmountStyle => Ui.Style(Row.Tx.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle");
    /// <summary>Room for the description, less the pair's label next to it.</summary>
    public double NameWidth(double width) => Row.PairId is null ? width : width - 72;

    public string TickName => $"Select {Description}, {Date.Replace('\n', ' ')}";
    public string MoreName => $"More actions for {Description}";

    public string SecondLine(bool isNarrow)
    {
        var counterparty = Row.Tx.Counterparty == Row.Tx.Description ? Row.Tx.BankCategory : Row.Tx.Counterparty;
        var joint = AppServices.Workspace.Sharing.IsJoint(Row.Tx) ? "joint account" : "";
        return string.Join(" · ", new[] { counterparty, isNarrow ? Account : "", joint, Row.Tx.IsByHand ? "added by you" : "" }.Where(t => t != ""));
    }

    // -------------------------------------------------------------------- events

    /// <summary>The events it is in: one, unless the lines of a split are in different ones.</summary>
    public string EventName => EventDialogs.Names(Row);
    public Visibility HasEvent => Ui.Show(Row.EventIds.Count > 0);
    public string EventTip => Row.EventIds.Count == 0 ? "" : Row.EventIds.Count == 1 ? $"Part of the event {EventName}. Open the event." : $"Parts of it are in {EventName}. Open the first.";

    // ------------------------------------------------------------ note and files

    private string Note => AppServices.Workspace.NoteOf(Id) ?? "";
    private string Files => AppServices.Workspace.FilesOf(Id) is not { Count: > 0 } files ? "" : files.Count == 1 ? files[0].Name : $"{files.Count} files";
    public Visibility HasNote => Ui.Show(NoteText != "");
    public string NoteGlyph => Files != "" ? NoteDialogs.FileGlyph : NoteDialogs.Glyph;
    public string NoteText => string.Join(" · ", new[] { Files, Note.ReplaceLineEndings(" ") }.Where(t => t != ""));
    /// <summary>Room for it, less the icon in front.</summary>
    public double NoteWidth(double width) => Math.Max(0, width - 20);
    public string NoteTip => string.Join(Environment.NewLine, new[] { Note, string.Join(", ", AppServices.Workspace.FilesOf(Id).Select(f => f.Name)) }.Where(t => t != ""));

    // ------------------------------------------------------------ classification

    public Style RowStyle => Ui.Style(Row.LikelyTransfer is not null && Row.NeedsReview ? "NoticeRowStyle"
        : Row is { CategoryId: null, IsSplit: false, IsPayingBack: false } ? "CautionRowStyle" : "RowStyle");

    public Visibility IsDone => Ui.Show((Row.IsReviewed || Row.IsUserCategory || (Row.IsSplit && !Row.IsFromPastChoices)) && !Row.NeedsReview);

    private string PaysBack => $"Paying back · {SharingText.Partner}";

    public string CategoryPath => Row.IsPayingBack ? PaysBack : Row.IsSplit
        ? string.Join(Environment.NewLine, Row.Split.Select(l => $"{Money.Format(l.Amount, Row.Tx.Currency)}  {(Tree.Leaf(l.CategoryId) is { } leaf ? Tree.Path(leaf.Id) : Categorizer.UncategorizedCategory)}"))
        : Row.CategoryId is { } id ? Tree.Path(id) : Row.LikelyTransfer is null ? Categorizer.UncategorizedCategory : "Own transfer?";

    public string CategoryStart => Row.IsPayingBack || Row.IsSplit || Row.CategoryId is null ? "" : CategoryPath[..(CategoryPath.LastIndexOf('›') + 2)];
    public string CategoryEnd => Row.IsPayingBack ? PaysBack : Row.IsSplit ? $"Split into {Row.Split.Count}" : Row.CategoryId is null ? CategoryPath : CategoryPath[(CategoryPath.LastIndexOf('›') + 2)..];
    public string CategoryName => $"Category: {CategoryPath}. Change";
    public Visibility IsUncategorized => Ui.Show(Row is { CategoryId: null, IsSplit: false, IsPayingBack: false, LikelyTransfer: null });

    public Visibility HasTag => Ui.Show(Layout.SharesCosts && !Row.IsTransfer && !Row.IsSplit && !Row.IsPayingBack);
    public Visibility HasNoTag => Ui.Show(Layout.SharesCosts && (Row.IsTransfer || Row.IsSplit || Row.IsPayingBack));
    public string NoTagText => Row.IsPayingBack ? "Neither" : Row.IsSplit ? "Per line" : "Not tagged";
    public bool IsShared => Row.Tag == Tags.Shared;
    public bool IsPrivate => Row.Tag == Tags.Private;

    private static Sharing Sharing => AppServices.Workspace.Sharing;
    internal string? KindId => Row.Parts is [{ KindId: { } id }] ? id : null;

    /// <summary>"Shared", or the name of its kind when that isn't the usual one.</summary>
    public string SharedLabel => Sharing.HasKinds && Sharing.Find(KindId) is { } kind && kind != Sharing.Usual ? kind.Name : Tags.Shared;
    public string SharedTip => Sharing.Find(KindId) is { } kind ? $"{(Sharing.HasKinds ? kind.Name : Tags.Shared)}: {SharingText.Pair(kind.On(Row.Tx.Date).Mine)}" : "Shared: you pay for it together";
    // Only spending is divided.
    public Visibility HasKindArrow => Ui.Show(Sharing.HasKinds && Row.Parts is [{ SectionId: CategoryTree.Spending or null }]);
    public string KindName => $"Kind of shared for {Description}";

    public Visibility HasSource => Ui.Show(!Row.IsPayingBack && (Row.Source != RowSource.None || Reason != ""));
    public string SourceLabel => Row.Source switch
    {
        RowSource.Rule => "Rule",
        RowSource.Learned => "Learned",
        RowSource.Suggested => "Suggested",
        RowSource.You => "You",
        RowSource.OwnAccount => "Own account",
        _ => "Rule",
    };
    public string SourceGlyph => Row.Source switch
    {
        RowSource.Learned => "",
        RowSource.Suggested => "",
        RowSource.OwnAccount => "\uE8AB",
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
            var tag = !Layout.SharesCosts || Row.IsTransfer || Row.IsSplit || Row.Tag is null ? ""
                : Row.IsUserTag ? $" You tagged it {Row.Tag}."
                : Row.TagRuleName != "" ? $" Tagged {Row.Tag} by rule '{Row.TagRuleName}'." : "";
            var doubt = Row is { IsDoubtfulRepayment: true, RepaysCard: { } month }
                ? $" It isn't exactly what your credit card's payments of {month.Label} add up to, and those are here too." : "";
            return (Row.Reason.TrimEnd('.') + (Row.Reason == "" ? "" : ".") + tag + doubt).TrimStart();
        }
    }

    // -------------------------------------------------------------- past choices

    /// <summary>What to pick from in one tap: past choices for this merchant, or else the suggestion itself.</summary>
    public IReadOnlyList<ChoiceChip> Choices
    {
        get
        {
            if (!Row.NeedsReview || Row.LikelyTransfer is not null)
                return [];
            var offered = Row.PastChoices.Count > 0 ? Row.PastChoices
                : Row.Source == RowSource.Suggested ? [new PastChoice(Row.CategoryId, Row.Tag, [], 0)] : [];
            // A past choice that is only offered comes first without being what the row is filed as.
            var isFirstFiled = Row.Source == RowSource.Suggested && (Row.IsFromPastChoices || Row.PastChoices.Count == 0);
            return offered.Select((c, i) => new ChoiceChip(this, c, isFiled: i == 0 && isFirstFiled)).ToList();
        }
    }

    public Visibility HasChoices => Ui.Show(Choices.Count > 0);

    // ----------------------------------------------------------- merchant groups

    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    partial void OnIsTickedChanged(bool value) => TickChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>A tick was set or taken away, which changes what the group's buttons apply to.</summary>
    public event EventHandler? TickChanged;

    /// <summary>On the first row of a merchant's group, what stands above it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroup))]
    public partial GroupHeader Header { get; set; } = GroupHeader.None;

    public Visibility HasGroup => Ui.Show(Header != GroupHeader.None);

    /// <summary>The question whether these are transfers is asked above the group, for all of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLikelyTransfer), nameof(IsLikelyInGroup))]
    public partial bool IsAskedInGroup { get; set; }

    // ----------------------------------------------------------------- transfers

    public string PairId => Row.PairId ?? "";
    public Visibility HasPair => Ui.Show(Row.PairId is not null);
    public Visibility IsOneSided => Ui.Show(Row.IsOneSided);
    public Visibility IsLikelyTransfer => Ui.Show(IsLikely && !IsAskedInGroup);
    public Visibility IsLikelyInGroup => Ui.Show(IsLikely && IsAskedInGroup);
    internal bool IsLikely => Row.LikelyTransfer is not null && Row.NeedsReview;
    public string LikelyReason => Row.LikelyTransfer ?? "";

    // ---------------------------------------------------- what follows a change

    /// <summary>The change just made, which Undo takes back.</summary>
    internal UndoStep? LastChange { get; private set; }
    internal IReadOnlyList<LedgerRow> Similar { get; private set; } = [];

    /// <summary>Filing the similar rows too settles the merchant, so it holds for rows that come in later.</summary>
    internal bool IsForLater { get; private set; }

    /// <summary>The question is about the tag, as that is all the user chose.</summary>
    internal bool IsTagOnly { get; private set; }
    internal IReadOnlyList<RelatedMerchant> Related { get; private set; } = [];
    internal string? NewRuleId { get; private set; }
    private bool _isAsking;

    public string InfoTitle { get; private set; } = "";
    public string InfoText { get; private set; } = "";
    public Visibility HasInfo => Ui.Show(InfoText != "");
    public Visibility IsAsking => Ui.Show(_isAsking);
    public Visibility IsDoneInfo => Ui.Show(!_isAsking && LastChange is not null);
    public string AskLabel { get; private set; } = "";
    public Visibility HasNewRule => Ui.Show(NewRuleId is not null);
    public Visibility HasRelated => Ui.Show(Related.Count > 0);
    public string RelatedLabel => Related.Count == 1 ? $"'{Related[0].Name}' too?" : $"{Related.Count:N0} similar names too?";
    public InfoBarSeverity InfoSeverity => _isAsking ? InfoBarSeverity.Informational : InfoBarSeverity.Success;

    internal void Ask(string title, string text, string label, IReadOnlyList<LedgerRow> similar, bool isForLater, bool isTagOnly, UndoStep change, string done)
    {
        InfoTitle = title;
        (_isAsking, InfoText, AskLabel, Similar, IsForLater, IsTagOnly, Related, LastChange, NewRuleId) = (true, text, label, similar, isForLater, isTagOnly, [], change, null);
        Describe(change, done);
        OnPropertyChanged(string.Empty);
    }

    internal void Say(string text, UndoStep change, string? newRuleId = null, IReadOnlyList<RelatedMerchant>? related = null)
    {
        InfoTitle = "";
        (_isAsking, InfoText, Similar, Related, LastChange, NewRuleId) = (false, text, [], related ?? [], change, newRuleId);
        Describe(change, text);
        OnPropertyChanged(string.Empty);
    }

    // Away from the row, the words have to say which one it is.
    private void Describe(UndoStep change, string text) =>
        Services.AppServices.Workspace.Describe(change, text.Contains(Merchant.Stem(Merchant.Text(Row.Tx)), StringComparison.OrdinalIgnoreCase) ? text : $"{Description}: {text}");

    internal void ClearInfo()
    {
        InfoTitle = "";
        (_isAsking, InfoText, Similar, Related, LastChange, NewRuleId) = (false, "", [], [], null, null);
        OnPropertyChanged(string.Empty);
    }
}
