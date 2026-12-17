namespace FinanceTracker.Parsing;

/// <summary>What Revolut's two statement layouts call the same account.</summary>
public static class RevolutAccounts
{
    public const string Bank = "Revolut";

    // Currency stays in the name: "Personal Account" exists per currency, and merging EUR
    // with USD would silently add up amounts that are not comparable.
    public static string Name(string account, string currency) => $"{Bank} {account} ({currency})";

    /// <summary>
    /// The account behind a product of the single-account statement, or null for one the app doesn't know.
    /// "Savings" is every pocket of a currency together, with one running balance, and nothing in the
    /// file says which pocket a payment came from.
    /// </summary>
    public static string? FromProduct(string product, string currency) => product switch
    {
        "Current" => Name("Personal Account", currency),
        "Savings" => Pockets(currency),
        _ => null,
    };

    public static string Pockets(string currency) => Name("Pockets", currency);

    /// <summary>
    /// The account as a transaction's id has it. The consolidated statement names the pocket and the
    /// single-account one can't, so an id that included the name would make two rows out of one.
    /// </summary>
    public static string ForId(string bank, string account, string currency) =>
        bank != Bank || account == Name("Personal Account", currency) ? account : Pockets(currency);
}
