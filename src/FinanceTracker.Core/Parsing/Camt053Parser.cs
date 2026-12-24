using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses a CAMT.053 statement (ISO 20022), the XML that most European banks can export. Versions differ in small things,
/// such as a name being one level deeper, so elements are found by name and both places are looked at.
/// </summary>
public sealed partial class Camt053Parser : IStatementParser
{
    // By the bank part of the BIC. Any other bank goes by the name in the file.
    private static readonly Dictionary<string, string> Banks = new() { ["LHVB"] = "LHV", ["EEUH"] = "SEB", ["HABA"] = "Swedbank", ["REVO"] = RevolutAccounts.Bank, ["TRWI"] = WiseStatement.Name };

    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    public string Bank => "Bank";
    public string Statement => "XML statement (CAMT.053)";
    public string FileToExport => "Account statement";
    public string Covers => "One or more accounts in one file";
    public string FileFormat => "XML";

    public bool CanParse(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, Settings);
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "Document" && reader.NamespaceURI.Contains("camt.053", StringComparison.Ordinal);
        }
        catch (XmlException)
        {
            return false;
        }
    }

    public StatementParseResult Read(string path)
    {
        using var reader = XmlReader.Create(path, Settings);
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        var checks = new List<BalanceCheck>();
        var number = 0;
        var until = new Dictionary<string, DateOnly>();
        EmptyStatement? empty = null;
        var root = XDocument.Load(reader).Root!;
        // Some banks say it once for the whole file.
        var made = Day(root.All("BkToCstmrStmt", "GrpHdr").FirstOrDefault()?.Text("CreDtTm") ?? "");
        foreach (var statement in root.All("BkToCstmrStmt", "Stmt"))
        {
            var account = statement.One("Acct");
            var iban = AccountNumber.Iban(account.Text("Id", "IBAN"));
            var bank = BankName(account.One("Svcr", "FinInstnId"));
            var local = iban != "" ? "" : account.Text("Id", "Othr", "Id");
            var isWise = bank == WiseStatement.Name;
            // Wise gives a balance no number in its CSV, and only some of them in its XML.
            var label = isWise ? WiseStatement.Account(account.Text("Ccy")) : AccountNumber.Label(bank, iban != "" ? iban : local);
            // A number of the bank's own is only unique together with the bank.
            var accountNumber = iban != "" || local == "" ? iban : $"{bank} {local}";
            empty ??= new EmptyStatement(bank, label);
            var (first, firstProblem) = (transactions.Count, problems.Count);
            var wise = new List<WiseEntry>();
            foreach (var entry in statement.All("Ntry"))
            {
                number++;
                // Not booked yet, so not in the balance either. It comes with a later statement once it is.
                if (entry.Text("Sts") is "PDNG" or "INFO" or "FUTR" || entry.Text("Sts", "Cd") is "PDNG" or "INFO" or "FUTR")
                    continue;
                if (isWise)
                {
                    // The balances add up without it, and the fee would stay in the payment unseen.
                    if (entry.One("Chrgs", "TtlChrgsAndTaxAmt") is { Value: not "" } fee && Money(fee) is null)
                    {
                        problems.Add(new RowProblem(number, "fee", fee.Value, Raw(entry), "Expected a number like 0.40.") { Unit = "Entry" });
                        continue;
                    }
                    if (entry.Text("BkTxCd", "Prtry", "Cd") == "")
                    {
                        problems.Add(new RowProblem(number, "transaction code", "", Raw(entry), "Expected one like TRANSFER-123.") { Unit = "Entry" });
                        continue;
                    }
                    // One row as in the CSV, or each payment in it would get the whole fee.
                    wise.AddRange(Rows(entry, number, problems, isWhole: true).Select(t => new WiseEntry(t.Date, t.Amount, t.Currency, FeeIn(entry, t.Currency), entry.Text("BkTxCd", "Prtry", "Cd"),
                        entry.Text("AddtlNtryInf"), entry.Text("NtryRef"), t.Name, t.Iban, number, t.Raw)));
                    continue;
                }
                transactions.AddRange(Rows(entry, number, problems).Select(t => new Transaction
                {
                    Date = t.Date, Amount = t.Amount, Currency = t.Currency, Description = t.Description, Counterparty = t.Name, CounterpartyIban = t.Iban, Reference = t.Reference,
                    Bank = bank, Account = label, AccountIban = accountNumber, SourceFile = Path.GetFileName(path), SourceLine = number, RawLine = t.Raw,
                }));
            }
            transactions.AddRange(WiseStatement.Rows(wise, accountNumber, Path.GetFileName(path)));
            // Not every bank gives the period. The closing balance is of its last day.
            if ((Day(statement.Text("FrToDt", "ToDtTm")) ?? ClosingDay(statement)) is { } end)
            {
                // Wise's ends where the next day begins.
                if (isWise && statement.Text("FrToDt", "ToDtTm").Contains("T00:00:00", StringComparison.Ordinal))
                    end = end.AddDays(-1);
                var full = StatementParseResult.LastFullDay(end, Day(statement.Text("CreDtTm")) ?? made);
                until[label] = until.TryGetValue(label, out var other) && other > full ? other : full;
            }
            var (before, after) = (Balance(statement, "OPBD") ?? Balance(statement, "PRCD"), Balance(statement, "CLBD"));
            // Wise always gives both.
            if ((isWise || (before ?? after) is not null) && (before?.Amount is null || after?.Amount is null || before.Currency != after.Currency))
            {
                // One is missing or they can't be used, so nothing says whether the rows are all of them.
                checks.Add(new BalanceCheck(label, after?.Currency ?? before?.Currency ?? account.Text("Ccy"), 0m, 0m, 0m) { HasGap = true, IsUnclear = true, HasUnreadRows = problems.Count > firstProblem });
            }
            else if (before is { Amount: { } opening } && after is { Amount: { } closing })
            {
                checks.Add(new BalanceCheck(label, after.Currency, opening, closing, transactions.Skip(first).Where(t => t.Currency == after.Currency).Sum(t => t.Amount))
                {
                    HasUnreadRows = problems.Count > firstProblem,
                });
            }
        }
        return new StatementParseResult(transactions, problems, checks) { Until = until, Empty = transactions.Count == 0 && problems.Count == 0 && checks.Count > 0 && checks.All(c => c.Passed) ? empty : null };
    }

    private static decimal FeeIn(XElement entry, string currency) =>
        entry.One("Chrgs", "TtlChrgsAndTaxAmt") is { } fee && fee.Attribute("Ccy")?.Value == currency ? Money(fee) ?? 0m : 0m;

    private static DateOnly? ClosingDay(XElement statement) =>
        statement.All("Bal").FirstOrDefault(b => b.Text("Tp", "CdOrPrtry", "Cd") == "CLBD") is { } closing ? Day(FirstOf(closing.Text("Dt", "Dt"), closing.Text("Dt", "DtTm"))) : null;

    private static DateOnly? Day(string text) =>
        text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private sealed record Row(DateOnly Date, decimal Amount, string Currency, string Description, string Name, string Iban, string Reference, string Raw);

    // Usually one payment. A batch, such as salaries sent together, can list each one, and then those are the rows as long as they add up.
    private static List<Row> Rows(XElement entry, int number, List<RowProblem> problems, bool isWhole = false)
    {
        List<Row> Bad(string field, string value, string hint)
        {
            problems.Add(new RowProblem(number, field, value, Raw(entry), hint) { Unit = "Entry" });
            return [];
        }

        var day = FirstOf(entry.Text("BookgDt", "Dt"), entry.Text("BookgDt", "DtTm"), entry.Text("ValDt", "Dt"), entry.Text("ValDt", "DtTm"));
        if (!DateOnly.TryParseExact(day.Length > 10 ? day[..10] : day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return Bad("date", day, "Expected year-month-day.");
        if (Money(entry.One("Amt")) is not { } amount)
            return Bad("amount", entry.Text("Amt"), "Expected a number like 1234.56.");
        if (Sign(entry) is not { } sign)
            return Bad("debit/credit mark", entry.Text("CdtDbtInd"), "Expected DBIT or CRDT.");

        var currency = entry.One("Amt")?.Attribute("Ccy")?.Value is { Length: > 0 } code ? code : "EUR";
        var details = entry.All("NtryDtls", "TxDtls").ToList();
        var reference = FirstOf(entry.Text("AcctSvcrRef"), entry.Text("NtryRef"));
        Row Of(XElement? payment, decimal value, string id, string? raw = null)
        {
            // Who is on the other side depends on the way the money went.
            var other = value < 0 ? "Cdtr" : "Dbtr";
            var parties = payment.One("RltdPties");
            var name = FirstOf(parties.Text(other, "Pty", "Nm"), parties.Text(other, "Nm"), parties.Text("Ultmt" + other, "Pty", "Nm"), parties.Text("Ultmt" + other, "Nm"));
            var text = FirstOf(string.Join(" ", payment.All("RmtInf", "Ustrd").Select(e => e.Value)), payment.Text("AddtlTxInf"), entry.Text("AddtlNtryInf"), payment.Text("RmtInf", "Strd", "CdtrRefInf", "Ref"), name);
            return new Row(date, value, currency, Spaces().Replace(text, " ").Trim(), Spaces().Replace(name, " ").Trim(), AccountNumber.Iban(FirstOf(parties.Text(other + "Acct", "Id", "IBAN"), parties.Text(other + "Acct", "Id", "Othr", "Id"))), id, raw ?? Raw(entry));
        }

        if (details.Count > 1)
        {
            // Only in the currency of the account. What was sent in another one says nothing about what was booked.
            decimal? Booked(XElement? value) => (value?.Attribute("Ccy")?.Value ?? currency) == currency ? Money(value) : null;
            var parts = details.Select(d => (Payment: d, Amount: (Booked(d.One("Amt")) ?? Booked(d.One("AmtDtls", "TxAmt", "Amt"))) * (Sign(d) ?? sign))).ToList();
            if (!isWhole && parts.All(p => p.Amount is not null) && parts.Sum(p => p.Amount) == amount * sign)
            {
                // Each keeps the entry with its own payment only. With all of them, a thousand salaries would be stored a thousand times.
                var shell = new XElement(entry);
                shell.All("NtryDtls", "TxDtls").ToList().ForEach(d => d.Remove());
                string Alone(XElement payment)
                {
                    var alone = new XElement(shell);
                    alone.One("NtryDtls")!.Add(payment);
                    return Raw(alone);
                }
                // Its own reference, as when it comes alone, unless they all just repeat the entry's.
                var own = parts.Select(p => p.Payment.Text("Refs", "AcctSvcrRef")).ToList();
                return parts.Select((p, i) => Of(p.Payment, p.Amount!.Value, FirstOf(own.Count(o => o == own[i]) == 1 ? own[i] : "", reference != "" ? $"{reference}/{i + 1}" : ""), Alone(p.Payment))).ToList();
            }
            // Whoever is named in one of the payments isn't who got all of it.
            var batch = Of(null, amount * sign, reference);
            return [batch.Description != "" ? batch : batch with { Description = $"Batch of {details.Count} payments" }];
        }
        // The payment's own reference first, as in a batch: the next statement can have it in one, or on its own.
        return [Of(details.FirstOrDefault(), amount * sign, FirstOf(details.FirstOrDefault().Text("Refs", "AcctSvcrRef"), reference))];
    }

    private static int? Sign(XElement element) => element.Text("CdtDbtInd") switch { "DBIT" => -1, "CRDT" => 1, _ => null };

    private static decimal? Money(XElement? element) =>
        decimal.TryParse(element?.Value, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : null;

    /// <param name="Amount">Null when it can't be read.</param>
    private sealed record StatedBalance(decimal? Amount, string Currency);

    private static StatedBalance? Balance(XElement statement, string kind) =>
        statement.All("Bal").FirstOrDefault(b => b.Text("Tp", "CdOrPrtry", "Cd") == kind) is { } found
            ? new StatedBalance(Money(found.One("Amt")) * Sign(found), found.One("Amt")?.Attribute("Ccy")?.Value ?? "EUR") : null;

    private static string BankName(XElement? institution)
    {
        var bic = FirstOf(institution.Text("BICFI"), institution.Text("BIC"));
        // Wise gave no BIC so far, and its name depends on the country: "Wise Europe SA", "Wise Payments Ltd.".
        if (bic == "" && institution.Text("Nm").StartsWith("Wise ", StringComparison.Ordinal))
            return WiseStatement.Name;
        return bic.Length >= 4 && Banks.TryGetValue(bic[..4].ToUpperInvariant(), out var known) ? known : FirstOf(institution.Text("Nm"), bic, "Bank");
    }

    // As in the file, less the namespace that would otherwise be repeated in every row.
    private static string Raw(XElement entry) => Namespace().Replace(entry.ToString(SaveOptions.DisableFormatting), "");

    private static string FirstOf(params string[] texts) => texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))?.Trim() ?? "";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\sxmlns(:\w+)?=""[^""]*""")]
    private static partial Regex Namespace();
}

/// <summary>Elements by their name alone: the namespace has the version in it.</summary>
internal static class XmlPaths
{
    public static IEnumerable<XElement> All(this XElement? element, params string[] path) =>
        path.Aggregate(element is null ? [] : (IEnumerable<XElement>)[element], (found, name) => found.SelectMany(e => e.Elements().Where(c => c.Name.LocalName == name)));

    public static XElement? One(this XElement? element, params string[] path) => element.All(path).FirstOrDefault();

    /// <summary>Its text, or "". An element with others in it has none of its own.</summary>
    public static string Text(this XElement? element, params string[] path) => element.One(path) is { HasElements: false } found ? found.Value.Trim() : "";
}
