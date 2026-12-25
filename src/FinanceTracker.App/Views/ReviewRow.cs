using System.Globalization;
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

/// <summary>What stands above a merchant's rows: who it is, and what its buttons would do right now.</summary>
public sealed class GroupHeader
{
    internal static readonly GroupHeader None = new();

    public string Title { get; init; } = "";

    /// <summary>A category's, or "" for any other group.</summary>
    public string Icon { get; init; } = "";
    public Microsoft.UI.Xaml.Media.FontFamily IconFont => Ui.IconFont(Icon);
    public Visibility HasIcon => Ui.Show(Icon != "");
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
    /// <summary>What was chosen for the group and waits for Apply.</summary>
    public string CategoryLabel { get; init; } = "";
    public string SharedLabel { get; init; } = Tags.Shared;
    public bool IsShared { get; init; }
    public bool IsPrivate { get; init; }
    public bool HasPick { get; init; }
    public bool CanApply { get; init; }

    /// <summary>Not for split rows and paying back only: those keep what they are.</summary>
    public bool CanFile { get; init; } = true;
    public string ApplyTip { get; init; } = "";

    /// <summary>The category that was chosen is among the transfers, which have no tag.</summary>
    public bool IsToTransfers { get; init; }
    public string CategoryTip { get; init; } = "";
    public string SharedTip { get; init; } = "";
    public string PrivateTip { get; init; } = "";
    public string ConfirmTip { get; init; } = "";
    public string EventLabel { get; init; } = "";
    public string EventTip { get; init; } = "";

    public string LeaveOutTip { get; init; } = "";

    public Visibility HasMore => Ui.Show(More != "");
    public Visibility CanLeaveOut => Ui.Show(HasTicks);
    public Visibility CanClear => Ui.Show(HasTicks || HasPick);
    public Visibility HasActions => Ui.Show(!IsTransfer);
    public Visibility HasFileActions => Ui.Show(!IsTransfer && CanFile);
    public Visibility AsksTransfer => Ui.Show(IsTransfer);
    public Visibility HasTagActions => Ui.Show(!IsTransfer && CanFile && !IsToTransfers && AppServices.Workspace.SharesCosts);
    public Visibility HasKinds => Ui.Show(AppServices.Workspace.Sharing.HasKinds);
}

/// <summary>
/// Column widths shared by every row: on a narrow window the account moves under the description. Description, account and
/// category share what the others leave, as the user dragged them on this PC or else by the room there is.
/// </summary>
public sealed partial class ReviewLayout : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth))]
    public partial bool IsNarrow { get; set; }

    /// <summary>Rows are grouped by merchant and can be ticked to set them together.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TickWidth))]
    public partial Visibility IsGrouped { get; set; } = Visibility.Collapsed;

    /// <summary>Room for the tick in front of the first column, in rows and in the header alike.</summary>
    public GridLength TickWidth => new(IsGrouped == Visibility.Visible ? 26 : 0);
    public GridLength DateWidth => new(46);

    private const double UsualAccount = 92, UsualCategory = 212, LeastDescription = 120, LeastAccount = 60, LeastCategory = 150;
    private double _pageWidth;

    // What the user dragged them to. Null for the usual width.
    private double? _account, _category;
    private (double Description, double Account, double Category) _start;

    public ReviewLayout()
    {
        var saved = (AppServices.Workspace.GetLocal("reviewColumns") ?? "").Split(';');
        double? Read(int at, double least) => at < saved.Length && double.TryParse(saved[at], CultureInfo.InvariantCulture, out var width) && width >= least && width < 5000 ? width : null;
        (_account, _category) = (Read(0, LeastAccount), Read(1, LeastCategory));
    }

    [ObservableProperty]
    public partial GridLength AccountWidth { get; set; } = new(UsualAccount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategoryRoom), nameof(CategoryEndRoom))]
    public partial GridLength CategoryWidth { get; set; } = new(UsualCategory);

    public double CategoryRoom => CategoryWidth.Value;

    /// <summary>For the last part of the path, less the button's own edges and signs.</summary>
    public double CategoryEndRoom => CategoryWidth.Value - 80;

    /// <summary>Whether spending is split into Shared and Private at all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth), nameof(HasTags))]
    public partial bool SharesCosts { get; set; } = true;

    /// <summary>There is more than one kind of shared to choose from. The arrow to do it and their names take room.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagWidth))]
    public partial bool HasKinds { get; set; }

    public GridLength TagWidth => new(!SharesCosts ? 0 : HasKinds ? IsNarrow ? 104 : 216 : IsNarrow ? 76 : 158);
    public Visibility HasTags => Ui.Show(SharesCosts);

    [ObservableProperty]
    public partial double DescriptionWidth { get; set; } = 300;

    public void Fit(double pageWidth)
    {
        if (pageWidth == 0)
            return;
        _pageWidth = pageWidth;
        IsNarrow = pageWidth < 1040;
        // What the fixed columns, the gaps and the margins leave. One that isn't shown leaves its gap of 8 too.
        bool IsShown(string column) => Columns.Chosen.IsShown(column);
        var hasAccount = !IsNarrow && IsShown(ListColumns.Account);
        var room = pageWidth - 360 - TickWidth.Value - DateWidth.Value - (IsShown(ListColumns.Tag) ? TagWidth.Value : -8)
            + (IsShown(ListColumns.Source) ? 0 : 120) + (IsShown(ListColumns.Account) ? 0 : 8);
        var extra = Math.Max(0, room - 180 - (hasAccount ? UsualAccount : 0) - UsualCategory);
        var account = !hasAccount ? 0 : _account ?? UsualAccount + Math.Min(110, extra * 0.45);
        var category = _category ?? UsualCategory + Math.Min(148, extra * 0.35);
        // Without room for all of them the account gives way first, as it says the same in most rows, and then the category.
        if (hasAccount)
            account = Math.Max(LeastAccount, Math.Min(account, room - category - LeastDescription));
        category = Math.Max(LeastCategory, Math.Min(category, room - account - LeastDescription));
        AccountWidth = new GridLength(account);
        CategoryWidth = new GridLength(category);
        DescriptionWidth = Math.Max(LeastDescription, room - account - category);
    }

    // The tick in front of the date takes room as well.
    partial void OnIsGroupedChanged(Visibility value) => Fit(_pageWidth);

    public void StartDrag() => _start = (DescriptionWidth, AccountWidth.Value, CategoryWidth.Value);

    /// <summary>
    /// The columns that share the room, which are the nearest ones before and after an edge. Null where there is none on one side, as nothing
    /// could change there.
    /// </summary>
    public (string Before, string After)? Beside(IReadOnlyList<string> columns, int edge)
    {
        bool Shares(string column) => column is ListColumns.Description or ListColumns.Category || (column == ListColumns.Account && !IsNarrow);
        return columns.Take(edge).LastOrDefault(Shares) is { } before && columns.Skip(edge).FirstOrDefault(Shares) is { } after ? (before, after) : null;
    }

    /// <summary>Moves an edge that far to the right: what is before it gets the room of what is after it.</summary>
    public void Drag((string Before, string After) beside, double by)
    {
        (double Now, double Least) Of(string column) => column switch
        {
            ListColumns.Account => (_start.Account, LeastAccount),
            ListColumns.Category => (_start.Category, LeastCategory),
            _ => (_start.Description, LeastDescription),
        };
        var (before, after) = (Of(beside.Before), Of(beside.After));
        var least = Math.Min(0, before.Least - before.Now);
        by = Math.Clamp(by, least, Math.Max(least, after.Now - after.Least));
        Set(beside.Before, before.Now + by);
        Set(beside.After, after.Now - by);
        Fit(_pageWidth);
    }

    public void ResetWidths((string Before, string After) beside)
    {
        Set(beside.Before, null);
        Set(beside.After, null);
        Fit(_pageWidth);
        SaveWidths();
    }

    // The description takes what the others leave, so it has no width of its own to keep.
    private void Set(string column, double? width)
    {
        if (column == ListColumns.Account)
            _account = width;
        else if (column == ListColumns.Category)
            _category = width;
    }

    public void SaveWidths()
    {
        static string Text(double? width) => width?.ToString("0", CultureInfo.InvariantCulture) ?? "";
        AppServices.Workspace.SetLocal("reviewColumns", $"{Text(_account)};{Text(_category)}");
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

    /// <summary>What a column says, in full.</summary>
    internal string TextOf(string column) => column switch
    {
        ListColumns.Date => Date.Replace('\n', ' '),
        ListColumns.Amount => Amount,
        ListColumns.Category => CategoryPath,
        ListColumns.Tag => HasTag == Visibility.Collapsed ? "" : IsShared ? SharedLabel : IsPrivate ? Tags.Private : "",
        ListColumns.Account => Account,
        ListColumns.Source => HasSource == Visibility.Visible ? SourceLabel : "",
        _ => Description,
    };

    public string TickName => $"Select {Description}, {Date.Replace('\n', ' ')}";
    public string MoreName => $"More actions for {Description}";

    public string SecondLine(bool isNarrow)
    {
        var counterparty = Row.Tx.Counterparty == Row.Tx.Description ? Row.Tx.BankCategory : Row.Tx.Counterparty;
        var joint = AppServices.Workspace.Sharing.IsJoint(Row.Tx) ? "joint account" : "";
        return string.Join(" · ", new[] { counterparty, isNarrow && Columns.Chosen.IsShown(ListColumns.Account) ? Account : "", joint, Row.Tx.IsByHand ? "added by you" : "" }.Where(t => t != ""));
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

    public Visibility IsDone => Ui.Show(!OwesText.IsOpen(Row) && (Row.IsReviewed || Row.IsUserCategory || Row.IsUserTag || (Row.IsSplit && !Row.IsFromPastChoices) || AppServices.Workspace.InReview.Contains(Id)));

    private string PaysBack => $"Paying back · {SharingText.Partner}";

    public string CategoryPath => Row.IsPayingBack ? PaysBack : Row.IsSplit
        ? string.Join(Environment.NewLine, Row.Split.Select(l => $"{Money.Format(l.Amount, Row.Tx.Currency)}  {(Tree.Leaf(l.CategoryId) is { } leaf ? Tree.Path(leaf.Id) : Categorizer.UncategorizedCategory)}"))
        : Row.CategoryId is { } id ? Tree.Path(id) : Row.LikelyTransfer is null ? Categorizer.UncategorizedCategory : "Own transfer?";

    public string CategoryStart => Row.IsPayingBack || Row.IsSplit || Row.CategoryId is null ? "" : CategoryPath[..(CategoryPath.LastIndexOf('›') + 2)];
    public string CategoryEnd => Row.IsPayingBack ? PaysBack : Row.IsSplit ? $"Split into {Row.Split.Count}" : Row.CategoryId is null ? CategoryPath : CategoryPath[(CategoryPath.LastIndexOf('›') + 2)..];
    public string CategoryName => $"Category: {CategoryPath}. Change";
    public string CategoryIcon => Row.IsPayingBack || Row.IsSplit ? "" : CategoryIcons.Of(Tree, Row.CategoryId);
    public Visibility HasCategoryIcon => Ui.Show(CategoryIcon != "");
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

    /// <summary>The answer is given above the list, where all such payments are together.</summary>
    public Visibility IsAskedPayBack => Ui.Show(OwesText.IsAsked(Row));
    public string AskedText => $"Is it {(Row.Tx.Amount > 0 ? $"{SharingText.Partner} paying you back" : $"you paying {SharingText.Partner}")}? Answer above the list.";

    // ----------------------------------------------------------------- transfers

    public string PairId => Row.PairId ?? "";
    public Visibility HasPair => Ui.Show(Row.PairId is not null);
    public Visibility IsOneSided => Ui.Show(Row.IsSideMissing);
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

    /// <summary>What is said of the row where it isn't next to it: with its name, unless that is in there.</summary>
    internal string Named(string text) =>
        text.Contains(Merchant.Stem(Merchant.Text(Row.Tx)), StringComparison.OrdinalIgnoreCase) ? text : $"{Description}: {text}";

    public string InfoTitle { get; private set; } = "";
    public string InfoText { get; private set; } = "";
    public Visibility HasInfo => Ui.Show(InfoText != "");
    public Visibility IsAsking => Ui.Show(_isAsking);
    public Visibility IsDoneInfo => Ui.Show(!_isAsking && LastChange is not null);
    public string AskLabel { get; private set; } = "";
    public Visibility HasNewRule => Ui.Show(NewRuleId is not null);
    public Visibility HasRelated => Ui.Show(Related.Count > 0);
    public string RelatedLabel => LabelFor(Related);
    internal static string LabelFor(IReadOnlyList<RelatedMerchant> related) => related.Count == 1 ? $"'{related[0].Name}' too?" : $"{related.Count:N0} similar names too?";
    public InfoBarSeverity InfoSeverity => _isAsking ? InfoBarSeverity.Informational : InfoBarSeverity.Success;

    /// <summary>What a yes would change, a few at first.</summary>
    public IReadOnlyList<AskedRow> Asked => Similar.Take(_showsAllAsked ? int.MaxValue : AskedAtFirst).Select(r => new AskedRow(r)).ToList();
    public string AskedLater { get; private set; } = "";
    public Visibility HasAskedLater => Ui.Show(AskedLater != "");
    public Visibility HasMoreAsked => Ui.Show(!_showsAllAsked && Similar.Count > AskedAtFirst);
    public string MoreAsked => $"Show all {Similar.Count:N0}";
    private const int AskedAtFirst = 3;
    private bool _showsAllAsked;

    internal void ShowAllAsked()
    {
        _showsAllAsked = true;
        OnPropertyChanged(string.Empty);
    }

    private IReadOnlyList<AskChoice> _askChoices = [];
    private int _asked;

    /// <summary>The user chose to go by the description too, and not by the name alone.</summary>
    internal bool IsAskedByText => _isAsking && _askChoices[_asked].ByText;

    /// <summary>The question is about later payments of exactly this amount.</summary>
    internal bool IsAskedByAmount => _isAsking && _askChoices[_asked].IsAmountOnly;
    public Visibility HasAskChoices => Ui.Show(_isAsking && _askChoices.Count > 1);
    public string ByNameLabel => _askChoices.Count > 0 ? _askChoices[0].Option : "";
    public string ByTextLabel => _askChoices.Count > 1 ? _askChoices[1].Option : "";
    public bool IsByName => _asked == 0;
    public bool IsByText => _asked == 1;

    /// <param name="choices">What it can be about: the name alone, and the name with the description.</param>
    internal void Ask(IReadOnlyList<AskChoice> choices, int chosen, bool isTagOnly, UndoStep change, string done)
    {
        (_isAsking, _askChoices, IsTagOnly, Related, LastChange, NewRuleId) = (true, choices, isTagOnly, [], change, null);
        Describe(change, done);
        ChooseAsked(Math.Min(chosen, choices.Count - 1));
    }

    internal void ChooseAsked(int index)
    {
        if (!_isAsking || index >= _askChoices.Count)
            return;
        var choice = _askChoices[index];
        (_asked, _showsAllAsked, InfoTitle, InfoText, AskedLater, AskLabel, Similar, IsForLater) = (index, false, choice.Title, choice.Text, choice.Later, choice.Label, choice.Similar, choice.IsForLater);
        OnPropertyChanged(string.Empty);
    }

    internal void Say(string text, UndoStep change, string? newRuleId = null, IReadOnlyList<RelatedMerchant>? related = null)
    {
        InfoTitle = "";
        (_isAsking, InfoText, Similar, Related, LastChange, NewRuleId) = (false, text, [], related ?? [], change, newRuleId);
        Describe(change, text);
        OnPropertyChanged(string.Empty);
    }

    private void Describe(UndoStep change, string text) => Services.AppServices.Workspace.Describe(change, Named(text));

    internal void ClearInfo()
    {
        InfoTitle = "";
        (_isAsking, InfoText, Similar, Related, LastChange, NewRuleId) = (false, "", [], [], null, null);
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>One way to understand the question under a row.</summary>
/// <param name="Later">What a yes means for payments that come in later, or nothing.</param>
internal sealed record AskChoice(string Option, string Title, string Text, string Later, string Label, IReadOnlyList<LedgerRow> Similar, bool IsForLater, bool ByText)
{
    public bool IsAmountOnly { get; init; }
}

/// <summary>One of the rows that a yes to the question under a row would change.</summary>
public sealed class AskedRow(LedgerRow row)
{
    public string Date => $"{Ui.ShortDate(row.Tx.Date)} {row.Tx.Date.Year}";
    public string Text => Merchant.IsCounterparty(row.Tx) ? $"{row.Tx.Description} · {row.Tx.Counterparty}" : row.Tx.Description;
    public string Account => row.Tx.Account;
    public string Amount => Services.Money.Signed(row.Tx.Amount, row.Tx.Currency);
}
