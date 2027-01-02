using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

internal static class CategoryDialogs
{
    /// <summary>Asks for a name and a place, adds it, and returns the subcategory to use; null when cancelled.</summary>
    public static async Task<(string Id, UndoStep Undo)?> AddAsync(string name = "", string? underId = null)
    {
        var workspace = AppServices.Workspace;
        var tree = workspace.Tree;
        var nameBox = new TextBox { Text = name };
        var parents = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var section in tree.Sections)
        {
            parents.Items.Add(new ComboBoxItem { Content = $"{section.Name} (new category)", Tag = section.Id });
            // First, and as the section itself: a subcategory there is shown right under it.
            foreach (var category in tree.Children(section.Id).OrderBy(c => !tree.IsRepeat(c)))
                parents.Items.Add(new ComboBoxItem { Content = tree.Path(category.Id), Tag = category.Id, Padding = new Thickness(28, 6, 8, 6) });
        }
        // A subcategory can't hold anything, so a new one goes next to it.
        var start = tree.Leaf(underId)?.ParentId ?? underId ?? CategoryTree.Spending;
        start = tree.RepeatOf(start)?.Id ?? start;
        parents.SelectedItem = parents.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == start);
        var problem = Ui.Text("", "BadTextStyle");
        string? icon = null;
        var iconButton = new IconButton();
        var top = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        var labelled = Ui.Labelled("Name", nameBox);
        Grid.SetColumn(labelled, 1);
        iconButton.VerticalAlignment = VerticalAlignment.Bottom;
        top.Children.Add(iconButton);
        top.Children.Add(labelled);
        var dialog = Ui.Dialog("Add a category", new StackPanel
        {
            Spacing = 12,
            Width = 400,
            Children = { top, Ui.Labelled("Under", parents), problem },
        }, "Add");

        string Parent() => (string)((ComboBoxItem)parents.SelectedItem).Tag;
        void Check()
        {
            var issue = workspace.Tree.NameProblem(nameBox.Text, Parent());
            dialog.IsPrimaryButtonEnabled = issue is null;
            // An empty box explains itself.
            problem.Text = nameBox.Text == "" ? "" : issue ?? "";
            iconButton.Icon = icon ?? CategoryIcons.ForNew(workspace.Tree, Parent());
            iconButton.IsChosen = icon is not null;
        }
        iconButton.Picked += picked =>
        {
            icon = picked;
            Check();
        };
        nameBox.TextChanged += (_, _) => Check();
        parents.SelectionChanged += (_, _) => Check();
        // The dialog puts the cursor in the first thing that Tab gets to, and only after it said that it opened. That has to be the name, not the icon.
        iconButton.IsTabStop = false;
        nameBox.GotFocus += (_, _) => iconButton.IsTabStop = true;
        Check();
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        var (undo, id) = workspace.AddNode(Parent(), nameBox.Text, icon: icon);
        return (workspace.Tree.LeavesUnder(id).First().Id, undo);
    }

    public static async Task<(string Message, UndoStep Undo)?> RenameAsync(CategoryNode node)
    {
        var workspace = AppServices.Workspace;
        var box = new TextBox { Text = node.Name };
        box.SelectAll();
        var problem = Ui.Text("", "BadTextStyle");
        var dialog = Ui.Dialog($"Rename '{node.Name}'", new StackPanel { Spacing = 8, Width = 360, Children = { Ui.Labelled("Name", box), problem } }, "Rename");
        box.TextChanged += (_, _) =>
        {
            problem.Text = workspace.Tree.NameProblem(box.Text, node.ParentId!, node.Id) ?? "";
            dialog.IsPrimaryButtonEnabled = problem.Text == "";
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        var undo = workspace.RenameNode(node.Id, box.Text);
        return undo.IsEmpty ? null : ($"Renamed '{node.Name}' to '{box.Text.Trim()}'.", undo);
    }

    /// <summary>Returns what to say afterwards and how to undo it; null when cancelled.</summary>
    public static async Task<(string Message, UndoStep Undo)?> MergeAsync(CategoryNode node)
    {
        var workspace = AppServices.Workspace;
        var tree = workspace.Tree;
        var isLeaf = tree.Leaf(node.Id) is not null;
        var targets = (isLeaf ? tree.Leaves : tree.Sections.SelectMany(s => tree.Children(s.Id))).Where(n => n.Id != node.Id).ToList();
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = targets.Select(t => tree.Path(t.Id)).ToList(), PlaceholderText = "Choose a category" };
        var rows = workspace.RowsUnder(node.Id).Count() + workspace.PartnerPaymentsUnder(node.Id);
        var dialog = Ui.Dialog($"Merge '{node.Name}' into…", new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children = { Ui.Text($"Its {Ui.Transactions(rows)} and {Ui.Rules(workspace.RulesUnder(node.Id).Count())} go there, and '{node.Name}' is removed."), Ui.Labelled("Merge into", box) },
        }, "Merge");
        dialog.IsPrimaryButtonEnabled = false;
        box.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.SelectedIndex >= 0;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        var target = targets[box.SelectedIndex];
        return ($"Merged '{node.Name}' into {tree.ShortPath(target.Id)}. {Ui.Transactions(rows)} moved.", workspace.MergeInto(node.Id, target.Id));
    }

    public static async Task<(string Message, UndoStep Undo)?> DeleteAsync(CategoryNode node)
    {
        var workspace = AppServices.Workspace;
        var tree = workspace.Tree;
        var gone = tree.LeavesUnder(node.Id).Select(l => l.Id).ToHashSet();
        var rows = workspace.RowsUnder(node.Id).Count() + workspace.PartnerPaymentsUnder(node.Id);
        var rules = workspace.RulesUnder(node.Id).Count();
        var content = new StackPanel { Spacing = 12, Width = 440 };

        // Next to it first: that's the likeliest home.
        var targets = tree.Leaves.Where(l => !gone.Contains(l.Id)).OrderByDescending(l => l.ParentId == node.ParentId).ToList();
        var target = new ComboBox { MinWidth = 320 };
        foreach (var leaf in targets)
            target.Items.Add(tree.ShortPath(leaf.Id));
        target.Items.Add(Categorizer.UncategorizedCategory);
        target.SelectedIndex = 0;
        var keep = new RadioButton { IsChecked = true, GroupName = "rules" };
        var them = rules == 1 ? "it" : "them";
        var drop = new RadioButton { Content = $"Delete {them}", GroupName = "rules" };
        void Name() => keep.Content = $"Keep {them}, filing into {target.SelectedItem}";
        target.SelectionChanged += (_, _) => Name();
        Name();

        if (rows > 0 || rules > 0)
        {
            content.Children.Add(Ui.Text($"It has {Ui.Transactions(rows)} and {Ui.Rules(rules)}. Where should {(rows + rules == 1 ? "it" : "they")} go?"));
            content.Children.Add(Ui.Labelled(rows > 0 ? $"Move its {Ui.Transactions(rows)} to" : "File into", target));
        }
        else
        {
            content.Children.Add(Ui.Text("It has no transactions and no rules."));
        }
        if (rules > 0)
            content.Children.Add(new StackPanel { Children = { Ui.Text($"Its {Ui.Rules(rules)}", "MutedCaptionStyle"), keep, drop } });

        var dialog = Ui.Dialog($"Delete '{node.Name}'?", content, rows > 0 ? "Delete and move" : "Delete");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;

        var keepRules = keep.IsChecked == true;
        var targetId = target.SelectedIndex < targets.Count ? targets[target.SelectedIndex].Id : null;
        var message = $"Deleted '{node.Name}'."
            + (rows > 0 ? $" {Ui.Transactions(rows)} moved to {target.SelectedItem}." : "")
            + (rules == 0 ? "" : keepRules ? $" Its {Ui.Rules(rules)} now {(rules == 1 ? "files" : "file")} there too." : $" Its {Ui.Rules(rules)} {(rules == 1 ? "was" : "were")} deleted.");
        return (message, workspace.DeleteNode(node.Id, targetId, keepRules));
    }
}

internal static class RowDialogs
{
    /// <param name="Saved">The line as it was saved before, when the split is being changed.</param>
    private sealed record Line(Grid View, CategoryButton Category, ComboBox Tag, ComboBox Event, TextBox Amount, SplitLine? Saved, int EventWas, string? StoredEvent, Func<(string? Tag, string? Kind)> Filed);

    /// <summary>Splits a transaction into lines that add up to it. True when it was changed.</summary>
    public static async Task<EventDone?> SplitAsync(LedgerRow row)
    {
        var workspace = AppServices.Workspace;
        var total = row.Tx.Amount;
        // Lines are typed as plain amounts; the transaction's own sign is put back on them.
        var sign = total < 0 ? -1 : 1;
        var lines = new List<Line>();
        var list = new StackPanel { Spacing = 8 };
        var status = new InfoBar { IsOpen = true, IsClosable = false };
        var dialog = Ui.Dialog("Split transaction", null!, "Split");
        // Each line can be in an event of its own. Without any there is nothing to choose.
        var events = workspace.Events.All;
        string[] eventNames = ["No event", .. events.Select(e => e.Name)];

        // Each kind of shared by its name, where there are several.
        var kinds = workspace.Sharing.HasRatio ? workspace.Sharing.Choices.Cast<SharedKind?>().ToList() : [null];
        string[] tagNames = [.. kinds.Select(k => k is null ? Tags.Shared : SharingText.Label(k)), Tags.Private];

        // The top line is never typed in: it gets what the others leave, so the lines always add up.
        decimal? Typed(Line line) => Money.TryParse(line.Amount.Text, out var a) ? a : null;
        decimal Rest() => Math.Abs(total) - lines.Skip(1).Sum(l => Typed(l) ?? 0);

        void Check()
        {
            var rest = Rest();
            lines[0].Amount.Text = Money.ForBox(rest);
            // One below zero, such as a discount, is right only where the user split it so before.
            var isPossible = rest > 0 || (rest < 0 && lines[0].Saved is { } before && before.Amount * sign == rest);
            var isComplete = lines.Skip(1).All(l => Typed(l) is not null and not 0) && lines.All(l => l.Category.SelectedId is not null);
            status.Severity = !isPossible ? InfoBarSeverity.Warning : isComplete ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
            status.Message = isPossible ? $"The top line gets the rest: {Money.Format(rest, row.Tx.Currency)}"
                : rest == 0 ? "Nothing is left for the top line"
                : $"The other lines are {Money.Format(-rest, row.Tx.Currency)} more than the transaction";
            dialog.IsPrimaryButtonEnabled = isPossible && isComplete && lines.Count > 1;
        }

        void Add(string? categoryId, string? tag, decimal? amount, LedgerPart part, SplitLine? saved = null)
        {
            var category = new CategoryButton { SelectedId = categoryId, HorizontalAlignment = HorizontalAlignment.Stretch };
            var tags = new ComboBox { ItemsSource = tagNames, HorizontalAlignment = HorizontalAlignment.Stretch };
            var inEvent = new ComboBox { ItemsSource = eventNames, SelectedIndex = events.ToList().FindIndex(e => e.Id == part.EventId) + 1, HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Ui.Show(events.Count > 0) };
            AutomationProperties.SetName(inEvent, "Event");
            var box = new TextBox { Text = amount is { } a ? Money.ForBox(a) : "", PlaceholderText = Money.ForBox(0), TextAlignment = TextAlignment.Right };
            var remove = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "", FontSize = 12 } };
            AutomationProperties.SetName(tags, "Tag");
            AutomationProperties.SetName(box, "Amount");
            AutomationProperties.SetName(remove, "Remove line");
            if (lines.Count == 0)
            {
                (box.IsReadOnly, box.IsTabStop, box.BorderThickness, box.Background) = (true, false, new Thickness(0), new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent));
                AutomationProperties.SetName(box, "Amount, what the other lines leave");
                ToolTipService.SetToolTip(box, "What the other lines leave");
                remove.Visibility = Visibility.Collapsed;
            }
            else
            {
                box.TextChanged += (_, _) => Check();
            }
            var view = Columns();
            FrameworkElement[] cells = [category, tags, inEvent, box, remove];
            for (var i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                view.Children.Add(cells[i]);
            }
            // The kind the user picked for this line. Without one it goes with its event or category, also when those change.
            var kind = saved is not null ? saved.Kind : !row.IsSplit && workspace.HasChosenKind(row.Id) ? part.KindId : null;
            // What is stored, also where what it shows is another: a kind or event that is private now can be back after an undo.
            var stored = tag == Tags.Private ? Tags.Private : Tags.Shared;
            var (isShowing, isChosen) = (false, false);
            // Its category can have been deleted on another PC.
            bool HasTags() => workspace.Tree.Leaf(category.SelectedId) is not { } leaf || CategoryTree.HasTags(workspace.Tree.SectionOf(leaf.Id));
            var hadTags = HasTags();
            string? UsualKind() => workspace.Sharing.Resolve((inEvent.SelectedIndex > 0 ? events[inEvent.SelectedIndex - 1].Kind : null) ?? (category.SelectedId is { } id ? workspace.Tree.DefaultKind(id) : null));
            void ShowTag()
            {
                isShowing = true;
                tags.Visibility = Ui.Show(workspace.SharesCosts && (HasTags()));
                var now = kind is null ? UsualKind() : workspace.Sharing.Resolve(kind);
                // A kind that was deleted can have become private.
                tags.SelectedIndex = stored == Tags.Private || now == Tags.Private ? kinds.Count : Math.Max(0, kinds.FindIndex(k => k?.Id == now));
                isShowing = false;
            }
            ShowTag();
            tags.SelectionChanged += (_, _) =>
            {
                if (isShowing || tags.SelectedIndex < 0)
                    return;
                isChosen = true;
                stored = tags.SelectedIndex == kinds.Count ? Tags.Private : Tags.Shared;
                var picked = tags.SelectedIndex == kinds.Count ? null : kinds[tags.SelectedIndex]?.Id;
                // With one kind Shared names none, unless the event or category goes another way. What is for the partner is always kept, as another
                // category for the line would make it Shared again.
                kind = !workspace.Sharing.HasKinds && picked == workspace.Sharing.Usual?.Id && picked == UsualKind() ? null : picked;
            };
            inEvent.SelectionChanged += (_, _) => ShowTag();
            var line = new Line(view, category, tags, inEvent, box, saved, inEvent.SelectedIndex, part.StoredEventId,
                () => (stored, kind));
            lines.Add(line);
            list.Children.Add(view);
            category.Picked += (_, _) =>
            {
                // What was hidden while the line was an investment says nothing about a cost.
                if (!hadTags && HasTags())
                    (isChosen, kind) = (false, null);
                hadTags = HasTags();
                // What the user picked for the line stays, now or when it was split.
                if (!isChosen && kind is null)
                    stored = workspace.Tree.DefaultTag(category.SelectedId!) ?? stored;
                ShowTag();
                Check();
            };
            remove.Click += (_, _) =>
            {
                if (lines.Count <= 2)
                    return;
                lines.Remove(line);
                list.Children.Remove(view);
                Check();
            };
        }

        var head = Columns();
        string[] titles = ["Category", workspace.SharesCosts ? "Tag" : "", events.Count > 0 ? "Event" : "", $"Amount ({row.Tx.Currency})"];
        for (var i = 0; i < titles.Length; i++)
        {
            var title = Ui.Text(titles[i], "MutedCaptionStyle");
            title.HorizontalAlignment = i == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Grid.SetColumn(title, i);
            head.Children.Add(title);
        }
        var addLine = new HyperlinkButton { Content = "Add line", Style = Ui.Style("LinkStyle") };
        addLine.Click += (_, _) => { Add(null, row.Tag, null, row.Parts[0]); Check(); };

        if (row.IsSplit)
        {
            foreach (var (line, i) in row.Split.Select((l, i) => (l, i)))
                Add(line.CategoryId, line.Tag, line.Amount * sign, row.Parts[i], line);
            dialog.SecondaryButtonText = "Remove split";
        }
        else
        {
            Add(row.CategoryId, row.Tag, Math.Abs(total), row.Parts[0]);
            Add(null, row.Tag, null, row.Parts[0]);
        }
        dialog.Content = new StackPanel
        {
            Spacing = 10,
            Width = (events.Count > 0 ? 680 : 560) + (workspace.Sharing.HasRatio ? 40 : 0),
            Children = { Ui.Text($"{row.Tx.Description} · {Ui.ShortDate(row.Tx.Date)} · {Money.Format(total, row.Tx.Currency)}", "MutedTextStyle"), head, list, addLine, status },
        };
        dialog.Resources["ContentDialogMaxWidth"] = events.Count > 0 ? 820.0 : 720.0;
        Check();

        switch (await Ui.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                var split = workspace.Split(row, lines.Select(l =>
                {
                    var amount = l == lines[0] ? Rest() : Typed(l) ?? 0;
                    // While tags are hidden the user can't see one change, so a line keeps its own, or the one the user gave the row.
                    var (chosen, kind) = l.Filed();
                    var tag = workspace.SharesCosts ? chosen
                        : l.Saved is { } before ? before.Tag : row.IsUserTag ? row.Tag : chosen;
                    return (l.Saved ?? new SplitLine(null, null, 0)) with
                    {
                        CategoryId = l.Category.SelectedId, Tag = tag, Kind = kind, Amount = amount * sign,
                    };
                // Left as it was, it stays as stored: an event that was deleted or merged can come back with an undo.
                // And with none of them changed they aren't written at all, as a sync can have brought others meanwhile.
                }).ToList(), lines.All(l => l.Event.SelectedIndex == l.EventWas) && (!row.Events.IsPerLine || lines.Select(l => l.Saved).SequenceEqual(row.Split)) ? null : lines.Select(l => l.Event.SelectedIndex == l.EventWas ? l.StoredEvent : l.Event.SelectedIndex > 0 ? events[l.Event.SelectedIndex - 1].Id : null).ToList());
                return split.IsEmpty ? null : new EventDone(row.IsSplit ? "Changed how it is split." : $"Split into {lines.Count} parts.", split);
            case ContentDialogResult.Secondary:
                return new EventDone("It is one payment again.", workspace.Join(row));
            default:
                return null;
        }

        Grid Columns() => new()
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(!AppServices.Workspace.SharesCosts ? 0 : AppServices.Workspace.Sharing.HasRatio ? 150 : 110) }, new ColumnDefinition { Width = new GridLength(events.Count > 0 ? 150 : 0) },
                new ColumnDefinition { Width = new GridLength(110) }, new ColumnDefinition { Width = new GridLength(32) },
            },
        };
    }

    public static Task ShowCsvLineAsync(LedgerRow row)
    {
        var dialog = Ui.Dialog("The bank's own line", new ScrollViewer { Content = new BankLineView(row.Tx) { Width = 600, Padding = new Thickness(0, 0, 12, 0) } }, close: "Close");
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        return Ui.ShowAsync(dialog);
    }

    /// <summary>The user's names as banks write them: asked once, then kept. Null when there are none that can be told from others.</summary>
    public static async Task<IReadOnlyList<string>?> OwnNamesAsync()
    {
        static List<string> Usable() => AppServices.Workspace.OwnNames.Where(n => new Matching.OwnName(n).IsUsable).ToList();
        if (Usable() is { Count: > 0 } known)
            return known;
        var box = new TextBox { PlaceholderText = "First and last name" };
        var dialog = Ui.Dialog("Your name", new StackPanel
        {
            Spacing = 12,
            Width = 380,
            Children = { Ui.Text("Write it the way it appears on your bank statements."), Ui.Labelled("Name", box) },
        }, "Save");
        dialog.IsPrimaryButtonEnabled = false;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = new Matching.OwnName(box.Text).IsUsable;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        // In place of what can't be used, such as a first name alone.
        AppServices.Workspace.ChangeOwnNames(AppServices.Workspace.OwnNames.Where(n => !new Matching.OwnName(n).IsUsable).ToList(), [box.Text]);
        return Usable();
    }
}

internal static class FormatDialog
{
    /// <summary>Describes an unknown file's format: which column is which. Returns the account it was saved with; null when cancelled.</summary>
    /// <param name="change">A format described before, to change with this file as the example.</param>
    public static async Task<string?> ShowAsync(string path, KeyValuePair<string, CsvFormat>? change = null)
    {
        var known = change?.Value;
        var guess = CsvGuess.FromFile(path);
        var bank = new TextBox { PlaceholderText = "LHV" };
        var account = new TextBox { PlaceholderText = "LHV Everyday" };
        var dateFormat = new ComboBox { ItemsSource = CsvGuess.DateFormats, SelectedItem = guess.DateFormat, HorizontalAlignment = HorizontalAlignment.Stretch };
        var separator = new ComboBox { ItemsSource = new[] { "1234,56", "1234.56" }, SelectedIndex = guess.DecimalSeparator == ',' ? 0 : 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var currencyCode = new TextBox { Text = AppServices.Workspace.BaseCurrency, MaxLength = 3 };
        ComboBox Column(int? guessed, bool isOptional)
        {
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            box.Items.Add(isOptional ? "Not in the file" : "Choose a column");
            foreach (var column in guess.Columns)
                box.Items.Add(column == "" ? "(no name)" : column);
            box.SelectedIndex = guessed is { } g ? g + 1 : 0;
            return box;
        }
        var date = Column(guess.Date, false);
        var description = Column(guess.Description, false);
        var amount = Column(guess.Amount, false);
        var counterparty = Column(guess.Counterparty, true);
        var currency = Column(guess.Currency, true);
        var balance = Column(guess.Balance, true);
        var reference = Column(guess.Reference, true);
        var accountColumn = Column(guess.Account, true);
        var moneyIn = Column(null, true);
        var direction = Column(guess.Direction, true);
        if (known is not null)
        {
            (bank.Text, account.Text, currencyCode.Text) = (known.Bank, known.Account, known.Currency);
            (dateFormat.SelectedItem, separator.SelectedIndex) = (known.DateFormat, known.DecimalSeparator == ',' ? 0 : 1);
            // A column the file doesn't have is left to be chosen again.
            foreach (var (box, column) in new (ComboBox, int?)[] { (date, known.DateColumn), (description, known.DescriptionColumn), (amount, known.AmountColumn), (counterparty, known.CounterpartyColumn),
                (currency, known.CurrencyColumn), (balance, known.BalanceColumn), (reference, known.ReferenceColumn), (accountColumn, known.AccountColumn),
                (moneyIn, known.MoneyInColumn), (direction, known.DirectionColumn) })
                box.SelectedIndex = column is { } c && c < guess.Columns.Length ? c + 1 : 0;
        }
        static int? Index(ComboBox box) => box.SelectedIndex <= 0 ? null : box.SelectedIndex - 1;

        var preview = new StackPanel { Spacing = 2 };
        var dialog = Ui.Dialog(known is null ? "Set up a bank" : $"Columns of {known.Bank}", null!, known is null ? "Save and import" : "Save");

        CsvFormat? Format() => Index(date) is not { } d || Index(description) is not { } t || Index(amount) is not { } a ? null : new CsvFormat
        {
            Unknown = known?.Unknown,
            Bank = bank.Text.Trim(),
            Account = account.Text.Trim() == "" ? bank.Text.Trim() : account.Text.Trim(),
            Header = guess.Header,
            Delimiter = guess.Delimiter,
            DateFormat = (string)dateFormat.SelectedItem,
            DecimalSeparator = separator.SelectedIndex == 0 ? ',' : '.',
            DateColumn = d,
            DescriptionColumn = t,
            AmountColumn = a,
            CounterpartyColumn = Index(counterparty),
            CurrencyColumn = Index(currency),
            BalanceColumn = Index(balance),
            ReferenceColumn = Index(reference),
            AccountColumn = Index(accountColumn),
            MoneyInColumn = Index(moneyIn),
            DirectionColumn = Index(direction),
            Currency = currencyCode.Text.Trim().Length == 3 ? currencyCode.Text.Trim().ToUpperInvariant() : "EUR",
        };

        void Check()
        {
            preview.Children.Clear();
            var readable = 0;
            if (Format() is { } format)
            {
                StatementParseResult result;
                try
                {
                    result = new CsvFormatParser(format).Read(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    preview.Children.Add(Ui.Text("The file can't be opened. Is it open in another program?", "BadTextStyle"));
                    dialog.IsPrimaryButtonEnabled = false;
                    return;
                }
                readable = result.Transactions.Count;
                foreach (var t in result.Transactions.Take(10))
                    preview.Children.Add(Ui.Text($"{Ui.ShortDate(t.Date)} {t.Date.Year}   {Money.Format(t.Amount, t.Currency)}   {t.Description}", "MonoStyle"));
                if (result.Problems.Count > 0)
                    preview.Children.Add(Ui.Text($"{Ui.Rows(result.Problems.Count)} can't be read. {result.Problems[0].Message}", "BadTextStyle"));
                // All of it would count as income.
                if (readable > 0 && result.Transactions.All(t => t.Amount >= 0))
                    preview.Children.Add(Ui.Text("Every payment here is money coming in. If that is wrong, choose the column for money in, or the one that says D or C.", "BadTextStyle"));
            }
            dialog.IsPrimaryButtonEnabled = readable > 0 && bank.Text.Trim() != "";
        }
        foreach (var box in new[] { date, description, amount, counterparty, currency, balance, reference, accountColumn, moneyIn, direction, dateFormat, separator })
            box.SelectionChanged += (_, _) => Check();
        bank.TextChanged += (_, _) => Check();
        currencyCode.TextChanged += (_, _) => Check();

        var fields = new Grid { ColumnSpacing = 12, RowSpacing = 10, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition(), new ColumnDefinition() } };
        (string Label, FrameworkElement Control)[] all =
        [
            ("Bank", bank), ("Account", account), ("Currency", currencyCode),
            ("Date", date), ("Description", description), ("Amount", amount),
            ("Date format", dateFormat), ("Amount format", separator), ("Counterparty", counterparty),
            ("Currency column", currency), ("Balance", balance), ("Reference", reference),
            ("Account column", accountColumn), ("Money in, if separate", moneyIn), ("D or C, for out or in", direction),
        ];
        for (var i = 0; i < all.Length; i++)
        {
            if (i % 3 == 0)
                fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = Ui.Labelled(all[i].Label, all[i].Control);
            Grid.SetColumn(cell, i % 3);
            Grid.SetRow(cell, i / 3);
            fields.Children.Add(cell);
        }
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 640,
                Children =
                {
                    Ui.Text($"Show which column is which in {Path.GetFileName(path)}. The format is reused for future files from this bank."),
                    fields, Ui.Text("First 10 rows", "BodyStrongTextBlockStyle"), preview,
                },
            },
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        Check();
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Format() is not { } chosen)
            return null;
        AppServices.Workspace.Describe(AppServices.Workspace.SaveFormat(change?.Key ?? AppRule.NewId(), chosen), $"Changed the format of {chosen.Bank}");
        return chosen.Account;
    }
}
