namespace FinanceTracker.Models;

/// <summary>
/// One normalised transaction from any bank. Amount is signed:
/// negative = money out, positive = money in.
/// </summary>
public sealed class Transaction
{
    /// <summary>Stable id (TransactionId), set when the row is stored. Empty in the console app.</summary>
    public string Id { get => _id; init => _id = value; }
    private string _id = "";

    public required DateOnly Date { get; init; }
    /// <summary>The exact moment, when the statement gives one. Only used to tell its rows apart.</summary>
    public DateTime? BookedAt { get; init; }

    public required string Bank { get; init; }
    public required string Account { get => _account; init => _account = value; }
    private string _account = "";
    /// <summary>
    /// The account's number, and the one on the other side, where the statement gives them. "" otherwise. Where the account
    /// has no IBAN, its own one is the bank's name and the number there, which no other side is ever given as.
    /// </summary>
    public string AccountIban { get => _accountIban; init => _accountIban = value; }
    private string _accountIban = "";
    public string CounterpartyIban { get => _counterpartyIban; init => _counterpartyIban = value; }
    private string _counterpartyIban = "";

    public required string Description { get => _description; init => _description = value; }
    private string _description = "";
    public string Counterparty { get => _counterparty; init => _counterparty = value; }
    private string _counterparty = "";
    public required decimal Amount { get => _amount; init => _amount = value; }
    private decimal _amount;
    public string Currency { get; init; } = "EUR";

    /// <summary>What the statement says the amount is in another currency, where it does, and which one: Revolut gives euros next to dollars.</summary>
    public (decimal Amount, string Currency)? BankValue { get; init; }

    /// <summary>Bank's own category, when it ships one (Revolut does, SEB does not), or the one it had in Spiir.</summary>
    public string BankCategory { get; init; } = "";

    /// <summary>Bank reference/archive id, used to keep rows stable across re-runs.</summary>
    public string Reference { get; init; } = "";

    /// <summary>The account's balance after this row, when the statement gives one.</summary>
    public decimal? BalanceAfter { get => _balanceAfter; init => _balanceAfter = value; }
    private decimal? _balanceAfter;

    /// <summary>From an account that didn't add up and was imported anyway, so the balance can be wrong.</summary>
    public bool IsDoubtful { get => _isDoubtful; init => _isDoubtful = value; }
    private bool _isDoubtful;

    /// <summary>
    /// From a statement that leaves things out: Revolut's single-account one, which names neither the pocket
    /// nor the bank's category. It makes way for the same row from a fuller statement (RevolutAccounts.Pair).
    /// </summary>
    public bool IsBrief { get; init; }

    /// <summary>Typed in by the user, such as cash. It is in no statement, so it says nothing about how far those go.</summary>
    public bool IsByHand { get; init; }

    /// <summary>Where the row came from: shown by "Show original CSV line".</summary>
    public string SourceFile { get; init; } = "";
    public int SourceLine { get; init; }
    public string RawLine { get; init; } = "";

    /// <summary>From an XML statement. A bank's XML and CSV can tell the same payment differently.</summary>
    public bool IsXml => RawLine.StartsWith('<');

    /// <summary>Money sent from account to account, as the statement says, and not a purchase by card.</summary>
    public bool IsBankTransfer => !IsCard && (CounterpartyIban != "" || Parsing.WiseStatement.IsTransfer(this));

    /// <summary>From a credit card's own statement.</summary>
    public bool IsCard => Bank == Parsing.SebCsvParser.Name && Parsing.SebCsvParser.IsCard(Account);

    /// <summary>
    /// What a card's statement says as it is, while it is being imported: the id is made of that (<see cref="Parsing.SebCsvParser.Before"/>).
    /// Not stored.
    /// </summary>
    internal (string Name, string Text, bool IsDebit)? AsOnCard { get; init; }

    /// <summary>
    /// The payments that couldn't be read in the credit card statements this row was in, one a line (<see cref="Matching.CardGaps"/>).
    /// A card's statement has no balances that would show that something is missing.
    /// </summary>
    public string Unread { get => _unread; init => _unread = value; }
    private string _unread = "";

    // Filled in by the Categorizer.
    public string Category { get; set; } = "";
    public string Subcategory { get; set; } = "";
    public string MatchedRule { get; set; } = "";
    /// <summary>Whether a rule matched. Its name is optional, so that alone doesn't tell.</summary>
    public bool HasMatchedRule { get; set; }

    // Filled in by the Tagger. Independent of Category: the tag says whose money
    // it is (Shared vs Private), the category says what it was spent on.
    public string Tag { get; set; } = "";
    public string MatchedTagRule { get; set; } = "";

    /// <summary>
    /// Filled in by the TransferMatcher for Internal rows: a shared id linking the
    /// two legs of one transfer ("T007"), or "unmatched" when the other leg is not
    /// in the data. Empty for everything that is not an internal transfer.
    /// </summary>
    public string Transfer { get; set; } = "";

    /// <summary>The name of the event it belongs to. Only the Windows app has events.</summary>
    public string Event { get; init; } = "";

    /// <summary>The user's share of a shared cost, such as "1/3". Only the Windows app has ratios.</summary>
    public string Ratio { get; init; } = "";

    /// <summary>What the share would be, for a cost that isn't shared: it can be made so in the report.</summary>
    public string RatioIfShared { get; init; } = "";

    /// <summary>All of a shared cost, where <see cref="Amount"/> is only the user's share.</summary>
    public decimal? WholeAmount { get; init; }

    /// <summary>What the bank has, where <see cref="Amount"/> was converted into the currency of the totals. Only the Windows app converts.</summary>
    public decimal? OriginalAmount { get; init; }
    public string OriginalCurrency { get; init; } = "";

    /// <summary>What the user wrote about it.</summary>
    public string Notes { get; init; } = "";

    /// <summary>
    /// Text the rules match against. Without Spiir's category: a rule for "Hotel" is about shops, and would file every flight under "Fly &amp; Hotel".
    /// </summary>
    public string MatchText => _matchText ??= Bank == Parsing.SpiirCsvParser.Name ? $"{Description} {Counterparty}" : $"{Description} {Counterparty} {BankCategory}";

    private string? _matchText;

    public Transaction WithId(string id)
    {
        var copy = (Transaction)MemberwiseClone();
        copy._id = id;
        return copy;
    }

    public Transaction AsDoubtful()
    {
        var copy = (Transaction)MemberwiseClone();
        copy._isDoubtful = true;
        return copy;
    }

    internal Transaction With(string account, string counterparty, string description, decimal amount)
    {
        var copy = (Transaction)MemberwiseClone();
        (copy._account, copy._counterparty, copy._description, copy._amount, copy._matchText) = (account, counterparty, description, amount, null);
        return copy;
    }

    public Transaction WithIbans(string account, string counterparty)
    {
        var copy = (Transaction)MemberwiseClone();
        (copy._accountIban, copy._counterpartyIban) = (account, counterparty);
        return copy;
    }

    /// <summary>With the account numbers that only the same row from another file has, or this very row when that adds none.</summary>
    public Transaction WithMissingIbans(Transaction other) =>
        (AccountIban == "" && other.AccountIban != "") || (CounterpartyIban == "" && other.CounterpartyIban != "")
            ? WithIbans(AccountIban != "" ? AccountIban : other.AccountIban, CounterpartyIban != "" ? CounterpartyIban : other.CounterpartyIban) : this;

    /// <summary>With these too, next to those it has.</summary>
    public Transaction WithUnread(string unread)
    {
        var copy = (Transaction)MemberwiseClone();
        copy._unread = string.Join('\n', $"{_unread}\n{unread}".Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().Order(StringComparer.Ordinal));
        return copy;
    }

    public Transaction WithBalance(decimal balance)
    {
        var copy = (Transaction)MemberwiseClone();
        copy._balanceAfter = balance;
        return copy;
    }
}
