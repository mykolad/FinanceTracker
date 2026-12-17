using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses Revolut's statement of a single account: one flat table, unlike the consolidated
/// statement <see cref="RevolutCsvParser"/> reads.
///
/// Both describe the same transactions, and a user may well import both. So each row is brought into
/// the form the consolidated statement has it in: booked on the completed date, with the fee taken
/// off the amount. <see cref="TransactionId"/> then gives it the same id, and it comes in once.
/// </summary>
public sealed class RevolutAccountCsvParser : IStatementParser
{
    private static readonly string[] Columns =
        ["Type", "Product", "Started Date", "Completed Date", "Description", "Amount", "Fee", "Currency", "State", "Balance"];

    private const int Type = 0, Product = 1, Started = 2, Completed = 3, Description = 4, Amount = 5, Fee = 6, Currency = 7, State = 8, Balance = 9;

    public string Bank => RevolutAccounts.Bank;

    public bool CanParse(string path) =>
        File.ReadLines(path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } header
        && DelimitedReader.Parse(header.TrimStart('\uFEFF'), ',') is [var columns] && columns.SequenceEqual(Columns);

    public StatementParseResult Read(string path)
    {
        var rows = new List<(DateTime Completed, Transaction Tx)>();
        var problems = new List<RowProblem>();
        var sourceFile = Path.GetFileName(path);

        foreach (var row in DelimitedReader.ReadRecords(path, ',').Where(r => r.Fields.Any(f => f != "")).Skip(1))
        {
            // Held and let go again, or never taken: a charging station checks the balance this way before
            // the real payment. The consolidated statement leaves these out too.
            if (row.At(State) is "REVERTED" or "DECLINED" or "FAILED")
                continue;
            if (row.At(State) != "COMPLETED")
            {
                problems.Add(new RowProblem(row.Line, "state", row.At(State), row.Raw, "Not booked yet. Import the statement again once it is."));
                continue;
            }
            if (RevolutAccounts.FromProduct(row.At(Product), row.At(Currency)) is not { } account)
            {
                problems.Add(new RowProblem(row.Line, "product", row.At(Product), row.Raw, "Expected Current or Savings."));
                continue;
            }
            if (!DateTime.TryParseExact(row.At(Completed), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var completed))
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(Completed), row.Raw, "a date like 2026-11-30 12:15:00"));
                continue;
            }
            if (Number(row.At(Amount)) is not { } amount || Number(row.At(Fee)) is not { } fee)
            {
                var (field, value) = Number(row.At(Amount)) is null ? ("amount", row.At(Amount)) : ("fee", row.At(Fee));
                problems.Add(new RowProblem(row.Line, field, value, row.Raw, "Expected a number like -12.40."));
                continue;
            }

            rows.Add((completed, new Transaction
            {
                Date = DateOnly.FromDateTime(completed),
                Bank = Bank,
                Account = account,
                Description = row.At(Description),
                Counterparty = row.At(Description),
                Amount = amount - fee,
                Currency = row.At(Currency),
                // The consolidated statement's words for the same, so a rule on them works with either.
                BankCategory = row.At(Type) switch { "Card Payment" => "Merchant", "Topup" => "Top up", "Transfer" or "Rev Payment" => "Others", var other => other },
                Reference = "",
                BalanceAfter = Number(row.At(Balance)),
                SourceFile = sourceFile,
                SourceLine = row.Line,
                RawLine = row.Raw,
            }));
        }

        return new StatementParseResult(rows.Select(r => r.Tx).ToList(), problems,
            rows.GroupBy(r => r.Tx.Account).Select(g => Check(g.ToList())).OfType<BalanceCheck>().ToList());
    }

    // No balances are stated apart from the running one, so what can be checked is that it adds up.
    private static BalanceCheck? Check(List<(DateTime Completed, Transaction Tx)> rows)
    {
        if (rows.Any(r => r.Tx.BalanceAfter is null))
            return null;
        // In the order they were booked. Rows of the same second can be listed either way round, so for
        // those the other order may be the one that adds up.
        var oldestFirst = rows.OrderBy(r => r.Completed).Select(r => r.Tx).ToList();
        var reversed = rows.AsEnumerable().Reverse().OrderBy(r => r.Completed).Select(r => r.Tx).ToList();
        var ordered = !AddsUp(oldestFirst) && AddsUp(reversed) ? reversed : oldestFirst;
        var (first, last) = (ordered[0], ordered[^1]);
        return new BalanceCheck(first.Account, first.Currency, first.BalanceAfter!.Value - first.Amount, last.BalanceAfter!.Value, ordered.Sum(t => t.Amount))
        {
            HasGap = !AddsUp(ordered),
        };
    }

    private static bool AddsUp(List<Transaction> rows) =>
        rows.Zip(rows.Skip(1)).All(p => p.First.BalanceAfter + p.Second.Amount == p.Second.BalanceAfter);

    private static decimal? Number(string value) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;
}
