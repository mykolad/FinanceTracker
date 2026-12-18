using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses Revolut's statement of a single account: one flat table, unlike the consolidated
/// statement <see cref="RevolutCsvParser"/> reads.
///
/// Both describe the same transactions, and a user may well import both. So each row is brought into
/// the form the consolidated statement has it in: booked on the completed date, with the fee taken
/// off the amount. <see cref="RevolutAccounts.Pair"/> can then tell which rows are the same.
/// </summary>
public sealed class RevolutAccountCsvParser : IStatementParser
{
    private static readonly string[] Columns =
        ["Type", "Product", "Started Date", "Completed Date", "Description", "Amount", "Fee", "Currency", "State", "Balance"];

    private const int Type = 0, Product = 1, Started = 2, Completed = 3, Description = 4, Amount = 5, Fee = 6, Currency = 7, State = 8, Balance = 9;

    public string Bank => RevolutAccounts.Bank;
    public string Statement => "One account";
    public string FileToExport => "Account statement";
    public string Covers => "One account in each file";

    public bool CanParse(string path) =>
        File.ReadLines(path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } header
        && DelimitedReader.Parse(header.TrimStart('\uFEFF'), ',') is [var columns] && columns.SequenceEqual(Columns);

    public StatementParseResult Read(string path)
    {
        var rows = new List<(DateTime Completed, Transaction Tx)>();
        var problems = new List<RowProblem>();
        var sourceFile = Path.GetFileName(path);
        // Accounts with a row that couldn't be read. Their balances may well add up without it, at the
        // start or end of the file, but the statement isn't complete.
        var incomplete = new HashSet<(string Account, string Currency)>();

        foreach (var row in DelimitedReader.ReadRecords(path, ',').Where(r => !string.IsNullOrWhiteSpace(r.Raw)).Skip(1))
        {
            // Held and let go again, or never taken: a charging station checks the balance this way before
            // the real payment. The consolidated statement leaves these out too.
            if (row.At(State) is "REVERTED" or "DECLINED" or "FAILED")
                continue;
            if (row.At(State) == "PENDING")
            {
                problems.Add(new RowProblem(row.Line, "state", row.At(State), row.Raw, "Not booked yet. Import the statement again once it is."));
                continue;
            }
            // Cut off or garbled: whose row it is may be unclear too, so it is held against the file.
            if (row.At(State) != "COMPLETED" || !RevolutAccounts.IsCurrency(row.At(Currency)))
            {
                var isCurrency = RevolutAccounts.IsCurrency(row.At(Currency));
                problems.Add(isCurrency ? new RowProblem(row.Line, "state", row.At(State), row.Raw, "Expected a state like COMPLETED.")
                    : new RowProblem(row.Line, "currency", row.At(Currency), row.Raw, "Expected a code like EUR."));
                var currency = isCurrency ? row.At(Currency) : rows.Count > 0 ? rows[0].Tx.Currency : "EUR";
                incomplete.Add((RevolutAccounts.FromProduct(row.At(Product), currency) ?? Bank, currency));
                continue;
            }
            if (RevolutAccounts.FromProduct(row.At(Product), row.At(Currency)) is not { } account)
            {
                problems.Add(new RowProblem(row.Line, "product", row.At(Product), row.Raw, "Expected Current or Savings."));
                incomplete.Add((Bank, row.At(Currency)));
                continue;
            }
            if (!DateTime.TryParseExact(row.At(Completed), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var completed))
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(Completed), row.Raw, "a date like 2026-11-30 12:15:00"));
                incomplete.Add((account, row.At(Currency)));
                continue;
            }
            if (Number(row.At(Amount)) is not { } amount || Number(row.At(Fee)) is not { } fee || Number(row.At(Balance)) is not { } balance)
            {
                var (field, value) = Number(row.At(Amount)) is null ? ("amount", row.At(Amount))
                    : Number(row.At(Fee)) is null ? ("fee", row.At(Fee)) : ("balance", row.At(Balance));
                incomplete.Add((account, row.At(Currency)));
                problems.Add(new RowProblem(row.Line, field, value, row.Raw, "Expected a number like -12.40."));
                continue;
            }

            rows.Add((completed, new Transaction
            {
                Date = DateOnly.FromDateTime(completed),
                BookedAt = completed,
                Bank = Bank,
                Account = account,
                Description = row.At(Description),
                Counterparty = row.At(Description),
                Amount = amount - fee,
                Currency = row.At(Currency),
                // The type says how it was paid, not what for, so it is no category. Money put in is the
                // exception: there Revolut's category is just that.
                BankCategory = row.At(Type) == "Topup" ? "Top up" : "",
                Reference = "",
                BalanceAfter = balance,
                IsBrief = true,
                SourceFile = sourceFile,
                SourceLine = row.Line,
                RawLine = row.Raw,
            }));
        }

        return new StatementParseResult(rows.Select(r => r.Tx).ToList(), problems,
            rows.GroupBy(r => (r.Tx.Account, r.Tx.Currency)).Select(g => Check(g.ToList(), incomplete.Remove(g.Key)))
                // What is left had no row that could be read at all.
                .ToList().Concat(incomplete.Select(a => new BalanceCheck(a.Account, a.Currency, 0m, 0m, 0m) { HasUnreadRows = true })).ToList());
    }

    // No balances are stated apart from the running one, so what can be checked is that it adds up.
    private static BalanceCheck Check(List<(DateTime Completed, Transaction Tx)> rows, bool isIncomplete)
    {
        var ordered = InOrder(rows);
        var (first, last) = (ordered[0], ordered[^1]);
        return new BalanceCheck(first.Account, first.Currency, first.BalanceAfter!.Value - first.Amount, last.BalanceAfter!.Value, ordered.Sum(t => t.Amount))
        {
            HasGap = !AddsUp(ordered),
            HasUnreadRows = isIncomplete,
            Rows = ordered,
        };
    }

    // In the order they were booked. Rows of the same second can be listed any way round, and among those
    // the balances say which comes next.
    private static List<Transaction> InOrder(List<(DateTime Completed, Transaction Tx)> rows)
    {
        var moments = rows.GroupBy(r => r.Completed).OrderBy(g => g.Key).Select(g => g.Select(r => r.Tx).ToList()).ToList();
        // What the account had before the first second isn't known. Where its rows end at the balance they began
        // with, several would do, and only what comes after says which.
        var starts = moments[0].Count == 1 ? [] : moments[0].Select(Before).Distinct();
        return starts.Prepend(null).Select(start => Ordered(moments, start)).FirstOrDefault(AddsUp) ?? Ordered(moments, null);
    }

    private static List<Transaction> Ordered(List<List<Transaction>> moments, decimal? start)
    {
        var ordered = new List<Transaction>();
        foreach (var moment in moments)
            ordered.AddRange(Chain(moment, ordered.LastOrDefault()?.BalanceAfter ?? start) ?? moment);
        return ordered;
    }

    // Every row leads from one balance to another, so an order that adds up is a walk over all of them. Taking
    // whatever fits next can end too early when a balance comes back, so loops left out are put in on the way
    // back (Hierholzer's algorithm). Null when there is no such order.
    private static List<Transaction>? Chain(List<Transaction> rows, decimal? start)
    {
        if (rows.Count < 2)
            return rows;
        var from = rows.GroupBy(r => Before(r)!.Value).ToDictionary(g => g.Key, g => new Stack<Transaction>(g.Reverse()));
        // The first rows of all start at the balance that is left once more often than it is reached.
        var first = start ?? from.Keys.OrderByDescending(b => from[b].Count - rows.Count(r => r.BalanceAfter == b)).First();
        var (walk, path) = (new Stack<(decimal Balance, Transaction? Row)>([(first, null)]), new List<Transaction>());
        while (walk.TryPeek(out var at))
        {
            if (from.TryGetValue(at.Balance, out var next) && next.TryPop(out var row))
            {
                walk.Push((row.BalanceAfter!.Value, row));
                continue;
            }
            walk.Pop();
            if (at.Row is not null)
                path.Add(at.Row);
        }
        path.Reverse();
        return path.Count == rows.Count && AddsUp(path) ? path : null;
    }

    private static decimal? Before(Transaction row) => row.BalanceAfter - row.Amount;

    private static bool AddsUp(List<Transaction> rows) =>
        rows.Zip(rows.Skip(1)).All(p => p.First.BalanceAfter == Before(p.Second));

    private static decimal? Number(string value) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;
}
