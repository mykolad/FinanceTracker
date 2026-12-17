using FinanceTracker.Categorization;
using FinanceTracker.Models;

namespace FinanceTracker.Tests;

/// <summary>Paths to the sanitised fixtures and the tracked config templates, plus a terse transaction builder.</summary>
internal static class TestData
{
    private static string BaseDir => AppContext.BaseDirectory;

    public static string Fixture(string name) => Path.Combine(BaseDir, "Fixtures", name);

    public static string SebSample => Fixture("seb-sample.csv");
    public static string RevolutSample => Fixture("revolut-sample.csv");
    public static string RevolutAccountSample => Fixture("revolut-account-sample.csv");

    public static string ExampleConfig(string name) => Path.Combine(BaseDir, "Config", $"{name}.example.json");

    public static List<Rule> ExampleRules() =>
        System.Text.Json.JsonSerializer.Deserialize<RulesConfig>(
            File.ReadAllText(ExampleConfig("rules")), ConfigJson.Options)!.Rules;

    public static Transaction Tx(
        decimal amount,
        string description = "",
        string counterparty = "",
        string account = "Account A",
        string bank = "SEB",
        string currency = "EUR",
        DateOnly? date = null,
        string category = "",
        string bankCategory = "") =>
        new()
        {
            Date = date ?? new DateOnly(2026, 1, 10),
            Bank = bank,
            Account = account,
            Description = description,
            Counterparty = counterparty,
            Amount = amount,
            Currency = currency,
            Category = category,
            BankCategory = bankCategory,
        };
}
