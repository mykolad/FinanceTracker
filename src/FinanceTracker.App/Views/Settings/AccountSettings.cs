using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings › Accounts and banks: what each account is for, the user's name, bank formats and exchange rates.</summary>
internal sealed partial class AccountSettings : SettingsGroup
{
    /// <summary>An account as the list shows it.</summary>
    /// <param name="Number">What tells it from every other, or null where nothing does, and then it can't be for investing.</param>
    /// <param name="Seen">What is known of it by its number.</param>
    private sealed record Account(string Bank, string Name, string? Number, AccountSeen? Seen)
    {
        public bool HasStatement => Name != "";

        public string Label => !HasStatement ? InvestingAccountsDialog.NameOf(Seen!) : Name.Contains(Bank, StringComparison.OrdinalIgnoreCase) ? Name : $"{Bank} · {Name}";
    }

    private readonly StackPanel _accounts = new(), _spellings = new();
    private readonly TextBox _name = new() { Width = 240, PlaceholderText = "First and last name" };
    private readonly SettingRow _nameRow, _formats, _rates;
    private readonly TextBlock _ratesTitle;
    private readonly List<Action> _texts = [];
    private string? _shown, _shownSpellings;
    private IReadOnlyList<string> _names = [];

    public AccountSettings()
    {
        var first = Heading("Your accounts");
        first.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(Done);
        Children.Add(_accounts);
        Add(new SettingRow("An account for investing without statements", "Money you put in counts as invested, even if you never import its files", SettingRow.Button("Add…", () => OnInvesting(null), "Add an account for investing")));

        Heading("Your name on bank statements");
        _nameRow = Add(new SettingRow("Name", "", _name));
        AutomationProperties.SetName(_name, "Your name on bank statements");
        _name.LostFocus += (_, _) => SaveName();
        _name.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                SaveName();
        };
        Children.Add(_spellings);
        Add(new SettingRow("Written in another way", "If a bank writes your name differently, add that spelling too", SettingRow.Button("Add…", OnAddName, "Add another spelling of your name")));

        Heading("Banks");
        _formats = Add(new SettingRow("Bank formats", "", SettingRow.Button("Manage…", OnFormats, "Manage bank formats"), SettingRow.Button("Set up a bank…", SetUpBank)));
        _ratesTitle = Heading("Other currencies");
        _rates = Add(new SettingRow("", "", SettingRow.Button("Exchange rates…", OnRates)));
    }

    public static string Status()
    {
        var (accounts, banks) = (Accounts().Count, SupportedBank.All(Data.Formats).Count);
        return $"{(accounts == 0 ? "No accounts yet" : accounts == 1 ? "1 account" : $"{accounts} accounts")}, {banks} banks";
    }

    // Those with a statement or typed in, and after them the marked ones that only other statements name.
    private static List<Account> Accounts()
    {
        var (marked, seen, shared) = (Data.InvestingAccounts, Data.AccountsSeen, Data.SharedNumbers);
        var known = Data.Rows.GroupBy(r => (r.Tx.Bank, r.Tx.Account)).OrderBy(g => g.Key).Select(g =>
        {
            var numbers = g.Where(r => !r.Tx.IsCard).Select(r => r.Tx.AccountIban).Where(n => n != "").Distinct().ToList();
            var its = numbers.Count == 1 && !shared.Contains(numbers[0]) ? seen.FirstOrDefault(s => s.Number == numbers[0] && s.Name == g.Key.Account) : null;
            return new Account(g.Key.Bank, g.Key.Account, its?.Number, its);
        }).ToList();
        return [.. known, .. seen.Where(s => marked.ContainsKey(s.Number) && known.All(k => k.Number != s.Number)).Select(s => new Account("", "", s.Number, s))];
    }

    protected override void Fill()
    {
        var accounts = Accounts();
        var isJointOffered = Data.Sharing.HasRatio;
        var shown = string.Join("|", accounts.Select(a => $"{a.Bank},{a.Name},{a.Number},{CanInvest(a)}")) + $"|{isJointOffered}|{SharingText.Partner}";
        if (shown != _shown)
        {
            _shown = shown;
            _accounts.Children.Clear();
            _texts.Clear();
            foreach (var account in accounts)
                _accounts.Children.Add(Row(account, isJointOffered));
            if (accounts.Count == 0)
                _accounts.Children.Add(new SettingRow("No accounts yet", "They are listed here once you import a statement.").View);
        }
        _texts.ForEach(t => t());

        FillNames();
        var added = Data.Formats.Count;
        _formats.Text = $"{string.Join(", ", SupportedBank.All([]).Select(b => b.Name))}{(added == 0 ? "" : $", and {(added == 1 ? "1 format" : $"{added} formats")} you added")}. Standard XML files of any other bank work too.";
        var currencies = Data.Rows.Select(r => r.Tx.Currency).Distinct().Where(c => c != Data.BaseCurrency).Order(StringComparer.Ordinal).ToList();
        _rates.IsShown = currencies.Count > 0;
        _ratesTitle.Visibility = _rates.View.Visibility;
        _rates.Title = string.Join(", ", currencies);
        _rates.Text = RatesDialog.Status();
    }

    // With nothing left under Investments there is no category for it to count in.
    private static bool CanInvest(Account account) => account.Number is { } number && (Data.InvestingLeaf is not null || Data.InvestingAccounts.ContainsKey(number));

    private Border Row(Account account, bool isJointOffered)
    {
        List<AccountRole> roles = [.. account.HasStatement ? [AccountRole.Mine] : Array.Empty<AccountRole>(), .. account.HasStatement && isJointOffered ? [AccountRole.Joint] : Array.Empty<AccountRole>(), .. CanInvest(account) ? [AccountRole.Investing] : Array.Empty<AccountRole>()];
        var names = roles.Select(r => r switch { AccountRole.Joint => $"Joint with {SharingText.Partner}", AccountRole.Investing => "For investing", _ => "Mine" }).ToList();
        // Without a statement there is nothing to say of it but that.
        if (!account.HasStatement)
            names.Add("Not for investing");
        var box = new ComboBox { ItemsSource = names, MinWidth = 190 };
        AutomationProperties.SetName(box, $"{account.Label}: what it is for");
        var category = new HyperlinkButton { Content = "Change where it counts…", Style = Ui.Style("LinkStyle"), Padding = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(category, $"Change where money put into {account.Label} counts");
        category.Click += (_, _) => OnInvesting(account.Number);
        var label = new AccountName { Text = account.Label, Lines = 2 };
        var row = new SettingRow("", "", box).Called(label).With(category);
        // One without a statement is for investing, or it wouldn't be here.
        AccountRole Now() => account.HasStatement ? Data.RoleOf(account.Bank, account.Name, account.Number) : AccountRole.Investing;
        _texts.Add(() =>
        {
            var role = Now();
            var marked = account.Number is null ? null : Data.InvestingAccounts.GetValueOrDefault(account.Number);
            box.SelectedIndex = roles.IndexOf(role);
            label.IsForInvesting = marked is not null;
            category.Visibility = Ui.Show(marked is not null);
            var where = marked is null ? "" : Data.Tree.Leaf(marked.CategoryId) is { } leaf ? leaf.Name : "a category that was deleted";
            row.Text = role switch
            {
                AccountRole.Joint => $"Shared costs paid from it don't make anyone owe anything.{(marked is null ? "" : $" Also counts as an investing account: money you put in counts under {where}.")}",
                AccountRole.Investing => $"{(account.HasStatement || account.Seen is not { Example: not "" } seen ? "" : $"\u201c{seen.Example}\u201d. ")}Money you put in counts under {where}, not as a transfer.",
                _ => "",
            };
        });
        box.SelectionChanged += (_, _) =>
        {
            if (IsFilling || box.SelectedIndex < 0)
                return;
            var role = box.SelectedIndex < roles.Count ? roles[box.SelectedIndex] : AccountRole.Mine;
            if (role != Now())
                Change(account, role);
        };
        return row.View;
    }

    private void Change(Account account, AccountRole role)
    {
        var (before, wasJoint) = (Data.Rows.ToDictionary(r => r.Id), Data.Sharing.JointAccounts.Contains((account.Bank, account.Name)));
        var undo = account.HasStatement ? Data.SetRole(account.Bank, account.Name, account.Number, role) : Data.SetInvestingAccounts(new Dictionary<string, string?> { [account.Number!] = null });
        if (undo.IsEmpty)
        {
            Show();
            return;
        }
        var changed = Data.Rows.Count(r => before.TryGetValue(r.Id, out var old) && !r.LooksLike(old));
        var filed = changed == 0 ? "" : $" {Ui.Rows(changed)} {(changed == 1 ? "is" : "are")} filed differently, in all months.";
        Say(new EventDone($"{account.Label} {role switch { AccountRole.Joint => "belongs to both of you. Nobody owes anything for what is paid from it", AccountRole.Investing => "is for investing", _ => account.HasStatement ? "is yours" : "isn't for investing any more" }}.{filed}{(wasJoint == Data.Sharing.JointAccounts.Contains((account.Bank, account.Name)) ? "" : OwesText.Now())}", undo));
    }

    private async void OnInvesting(string? number) => Say(await InvestingAccountsDialog.AskAsync(number));

    // --------------------------------------------------------------------- names

    // What the box started from stays while the user is in it, as saving compares with that: a name from another PC would otherwise count as taken out.
    private void FillNames(bool isSaved = false)
    {
        var names = Data.OwnNames;
        if (isSaved || _name.FocusState == FocusState.Unfocused)
        {
            _names = names;
            _name.Text = names.FirstOrDefault() ?? "";
        }
        var unused = names.Where(n => !new OwnName(n).IsUsable).ToList();
        _nameRow.Text = unused.Count == 0 ? "First and last name. A payment to or from it is a transfer between your own accounts, not spending or income."
            : $"Not used yet: {string.Join(", ", unused)}. Type both your first and last name, as one alone can be somebody else's.";
        var others = string.Join("|", names.Skip(1));
        if (others == _shownSpellings)
            return;
        _shownSpellings = others;
        _spellings.Children.Clear();
        foreach (var name in names.Skip(1))
            _spellings.Children.Add(new SettingRow(name, "", SettingRow.Button("Remove", () => ChangeNames([.. Data.OwnNames.Where(n => n != name)]), $"Remove {name}")).View);
    }

    private void SaveName()
    {
        var typed = _name.Text.Trim();
        if (typed != (_names.FirstOrDefault() ?? ""))
        {
            Data.ChangeOwnNames(_names, OwnName.Distinct([typed, .. _names.Skip(1)]));
            Show();
        }
        FillNames(isSaved: true);
    }

    private void ChangeNames(IReadOnlyList<string> names)
    {
        Data.ChangeOwnNames(Data.OwnNames, OwnName.Distinct(names));
        Show();
    }

    private async void OnAddName()
    {
        var box = new TextBox { PlaceholderText = "First and last name" };
        var dialog = Ui.Dialog("Add another spelling", new StackPanel
        {
            Spacing = 8, Width = 360,
            Children = { Ui.Labelled("Your name as the bank writes it", box), Ui.Text("Type both your first and last name, as one alone can be somebody else's.", "MutedCaptionStyle") },
        }, "Add");
        dialog.IsPrimaryButtonEnabled = false;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = new OwnName(box.Text.Trim()).IsUsable;
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            ChangeNames([.. Data.OwnNames, box.Text.Trim()]);
    }

    // --------------------------------------------------------------------- banks

    private static void SetUpBank() => App.MainWindow.Go("import", new ImportPage.SetUpRequest());

    private async void OnRates()
    {
        await RatesDialog.ShowAsync();
        Show();
    }

    private async void OnFormats()
    {
        var list = new StackPanel { Spacing = 10, Width = 400 };
        list.Children.Add(Ui.Text("Built in", "BodyStrongTextBlockStyle"));
        foreach (var bank in SupportedBank.All([]))
            list.Children.Add(new StackPanel { Children = { Ui.Text(bank.Name), Ui.Text($"{bank.Statements} · {bank.FileFormat}", "MutedCaptionStyle") } });
        list.Children.Add(Ui.Text("CAMT.053 XML statements of any other bank work as they are.", "MutedCaptionStyle"));
        list.Children.Add(Ui.Text("Added by you", "BodyStrongTextBlockStyle"));
        var none = Ui.Text("None. For the CSV file of another bank, you show once which columns hold the date, amount and description.", "MutedCaptionStyle");
        none.Visibility = Ui.Show(Data.Formats.Count == 0);
        list.Children.Add(none);
        foreach (var (id, format) in Data.Formats)
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            var remove = new Button { Content = "Remove" };
            Grid.SetColumn(remove, 1);
            remove.Click += (_, _) =>
            {
                Data.Describe(Data.DeleteFormat(id), $"Removed the format of {format.Bank}");
                list.Children.Remove(row);
                none.Visibility = Ui.Show(Data.Formats.Count == 0);
            };
            row.Children.Add(new StackPanel { Children = { Ui.Text(format.Bank), Ui.Text(format.Account, "MutedCaptionStyle") } });
            row.Children.Add(remove);
            list.Children.Add(row);
        }
        if (Data.Formats.Count > 0)
            list.Children.Add(Ui.Text("Rows already imported stay when a format is removed.", "MutedCaptionStyle"));
        var dialog = Ui.Dialog("Bank formats", new ScrollViewer { Content = list }, "Add a format…", "Done");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            SetUpBank();
        else
            Show();
    }

#if DEBUG
    public override async Task<bool> DebugStepAsync(string step)
    {
        if (step == "formats")
            OnFormats();
        else if (step == "investing")
            OnInvesting(null);
        else if (step.StartsWith("name ", StringComparison.Ordinal))
            ChangeNames(step[5..].Split('|'));
        else if (step.StartsWith("role ", StringComparison.Ordinal) && step[5..].Split('|') is [var name, var role])
            Change(Accounts().First(a => a.Label.Contains(name, StringComparison.OrdinalIgnoreCase)), Enum.Parse<AccountRole>(role));
        else
            return false;
        await Task.Delay(400);
        return true;
    }
#endif
}
