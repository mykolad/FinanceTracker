using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses Wise's statement of one balance in CSV. Which columns there are depends on what the balance is used for, so they go by name.
/// </summary>
public sealed class WiseCsvParser : IStatementParser
{
    private const string Id = "TransferWise ID", Date = "Date", Amount = "Amount", Currency = "Currency", Description = "Description", Balance = "Running Balance", Fee = "Total fees";
    private static readonly string[] Needed = [Id, Date, Amount, Currency, Description, Balance];

    public string Bank => WiseStatement.Name;
    public string Statement => "Balance statement";
    public string FileToExport => "Statement of a balance";
    public string Covers => "One currency in each file";

    // Its XML is read by Camt053Parser.
    public string FileFormat => "CSV or XML";

    public bool CanParse(string path) =>
        File.ReadLines(path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } header
        && DelimitedReader.Parse(header.TrimStart('\uFEFF'), ',') is [var columns] && Needed.All(columns.Contains);

    public StatementParseResult Read(string path)
    {
        var records = DelimitedReader.ReadRecords(path, ',').Where(r => !string.IsNullOrWhiteSpace(r.Raw)).ToList();
        var columns = records[0].Fields.Select((name, i) => (Name: name.TrimStart('\uFEFF'), i)).GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First().i);
        string At(DelimitedRecord row, string column) => columns.TryGetValue(column, out var i) ? row.At(i) : "";

        var entries = new List<(WiseEntry Entry, decimal Balance)>();
        var problems = new List<RowProblem>();
        foreach (var row in records.Skip(1))
        {
            if (!DateOnly.TryParseExact(At(row, Date), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                problems.Add(RowProblem.BadDate(row.Line, At(row, Date), row.Raw, "a date like 30-11-2026"));
            else if (!RevolutAccounts.IsCurrency(At(row, Currency)))
                problems.Add(new RowProblem(row.Line, "currency", At(row, Currency), row.Raw, "Expected a code like EUR."));
            else if (Number(At(row, Amount)) is not { } amount)
                problems.Add(new RowProblem(row.Line, "amount", At(row, Amount), row.Raw, "Expected a number like -12.40."));
            else if (Number(At(row, Balance)) is not { } balance)
                problems.Add(new RowProblem(row.Line, "balance", At(row, Balance), row.Raw, "Expected a number like 12.40."));
            else if (At(row, Id) == "")
                problems.Add(new RowProblem(row.Line, "TransferWise ID", "", row.Raw, "Expected one like TRANSFER-123."));
            else if (At(row, Fee) != "" && Number(At(row, Fee)) is null)
                problems.Add(new RowProblem(row.Line, "fee", At(row, Fee), row.Raw, "Expected a number like 0.40."));
            else
            {
                var isIn = amount > 0;
                entries.Add((new WiseEntry(date, amount, At(row, Currency), Number(At(row, Fee)) ?? 0m, At(row, Id), At(row, Description), At(row, "Payment Reference"),
                    At(row, isIn ? "Payer Name" : "Payee Name") is { Length: > 0 } name ? name : At(row, "Merchant"),
                    isIn ? "" : AccountNumber.Iban(At(row, "Payee Account Number")), row.Line, row.Raw) { Type = At(row, "Transaction Details Type") }, balance));
            }
        }

        var file = Path.GetFileName(path);
        var checks = entries.GroupBy(e => e.Entry.Currency).Select(g => Check(g.ToList(), file, problems.Count > 0)).ToList();
        if (entries.Count == 0 && problems.Count > 0)
            checks.Add(new BalanceCheck(Bank, "EUR", 0m, 0m, 0m) { HasUnreadRows = true });
        return new StatementParseResult(WiseStatement.Rows(entries.ConvertAll(e => e.Entry), "", file).ToList(), problems, checks)
        {
            // It has a line for each payment and nothing else, not even the currency.
            Empty = records.Count == 1 ? new EmptyStatement(Bank, Bank) : null,
        };
    }

    // The balances are only for this check. They aren't kept with the rows: money that Wise invests moves them all up or down
    // from one export to the next, and a payment would look like another one.
    private static BalanceCheck Check(List<(WiseEntry Entry, decimal Balance)> entries, string file, bool hasUnreadRows)
    {
        var rows = entries.ConvertAll(e => new Transaction
        {
            Date = e.Entry.Date, Bank = WiseStatement.Name, Account = WiseStatement.Account(e.Entry.Currency), Description = e.Entry.Text, Counterparty = e.Entry.Name,
            Amount = e.Entry.Amount, Currency = e.Entry.Currency, BalanceAfter = e.Balance, SourceFile = file, SourceLine = e.Entry.Line, RawLine = e.Entry.Raw,
        });
        // The newest comes first, but that is nowhere said.
        var turned = Enumerable.Reverse(rows).ToList();
        var oldestFirst = Gaps(turned) < Gaps(rows) || (Gaps(turned) == Gaps(rows) && rows[0].Date >= rows[^1].Date) ? turned : rows;
        var (first, last) = (oldestFirst[0], oldestFirst[^1]);
        return new BalanceCheck(first.Account, first.Currency, first.BalanceAfter!.Value - first.Amount, last.BalanceAfter!.Value, rows.Sum(r => r.Amount))
        {
            HasGap = Gaps(oldestFirst) > 0, HasUnreadRows = hasUnreadRows, Rows = oldestFirst,
        };
    }

    private static int Gaps(List<Transaction> rows) => rows.Zip(rows.Skip(1)).Count(p => p.First.BalanceAfter + p.Second.Amount != p.Second.BalanceAfter);

    private static decimal? Number(string value) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;
}
