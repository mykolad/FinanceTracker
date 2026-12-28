using System.Xml;
using System.Xml.Linq;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

public enum XmlPartKind { Mark, Name, Attribute, Value }

/// <summary>A piece of an XML entry that has one colour.</summary>
public sealed record XmlPart(XmlPartKind Kind, string Text);

/// <summary>
/// The bank's own line of a payment, taken apart to be read. Nothing more is stored for it: the parsers take a file only when its columns are
/// the ones they know, so the names of the columns are known here as well, also for payments imported long ago.
/// </summary>
public static class BankLine
{
    // An account's file and a credit card's have the same ones.
    private const string Seb = "Account;Document No.;Date;Beneficiary's account;Beneficiary's name;BIC/SWIFT;Type;(D/C);Amount;Reference no.;Archive ID;Description;Commission fee;Currency;ID code/Registry code";

    // LHV's customers choose the language. The columns are the same in each, and these are the English names.
    private const string Lhv = "Customer account no;Document no;Date;Sender/receiver account;Sender/receiver name;Debit/Credit (D/C);Amount;Reference number;Archiving code;Description;Currency;Personal code or register code;Sender/receiver bank BIC;Ultimate debtor name;Transaction reference;Account servicer reference";
    private const string RevolutAccount = "Type;Product;Started Date;Completed Date;Description;Amount;Fee;Currency;State;Balance";
    private const string Revolut = "Date;Description;Category;Money in/out;Balance;Tax withheld;Other taxes;Fees";

    // Of an account in another currency: what is in two currencies has two columns.
    private const string RevolutInTwo = "Date;Description;Category;Money in/out;Money in/out;Balance;Tax withheld;Tax withheld;Other taxes;Other taxes;Fees;Fees";

    // What follows is only there for a balance that is invested.
    private const string Wise = "TransferWise ID;Date;Date Time;Amount;Currency;Description;Payment Reference;Running Balance;Exchange From;Exchange To;Exchange Rate;Payer Name;Payee Name;Payee Account Number;Merchant;Card Last Four Digits;Card Holder Full Name;Attachment;Note;Total fees;Exchange To Amount;Transaction Type;Transaction Details Type"
        + ";Asset Base Currency Unit Price Amount-0;Asset Base Currency Unit Price Currency-0;Effective trade rate-0;Settlement Currency Unit Price Amount-0;Settlement Currency Unit Price Currency-0;Trade Side-0;Traded Asset Id Type-0;Traded Asset Id Value-0;Traded Units-0";
    private const string SpiirAdvanced = "Id;AccountId;AccountName;AccountType;Date;Description;OriginalDescription;MainCategoryId;MainCategoryName;CategoryId;CategoryName;CategoryType;ExpenseType;Amount;Balance;CounterEntryId;Comment;Tags;Extraordinary;SplitGroupId;CustomDate;Currency;OriginalAmount;OriginalCurrency";

    // The simple export has no names. These are for the columns whose meaning is known.
    private const string SpiirSimple = "AccountName;Date;Description;MainCategoryName;CategoryName;;Amount;;;Currency";

    /// <summary>
    /// Each column's name and what is in it. Null for an XML entry, and for a line that doesn't come apart as a table.
    /// A column whose name isn't known is called by its number.
    /// </summary>
    /// <param name="formats">The formats that the user described, which have the header line of their files.</param>
    public static IReadOnlyList<(string Name, string Value)>? Columns(Transaction tx, IEnumerable<CsvFormat> formats)
    {
        if (tx.RawLine == "" || tx.IsXml)
            return null;
        var (names, fields) = Read(tx, formats);
        if (fields.Length < 2)
            return null;
        // Revolut fills up its shorter tables to the width of the widest.
        return fields.Select((value, i) => (Name: names.At(i) is { Length: > 0 } name ? name : $"Column {i + 1}", Value: value))
            .Where((c, i) => c.Value != "" || !string.IsNullOrEmpty(names.At(i))).ToList();
    }

    private static (string[] Names, string[] Fields) Read(Transaction tx, IEnumerable<CsvFormat> formats)
    {
        string[] Split(char delimiter) => tx.Bank == SpiirCsvParser.Name ? SpiirCsvParser.FieldsOf(tx.RawLine, delimiter) : DelimitedReader.Parse(tx.RawLine, delimiter).FirstOrDefault() ?? [];

        // The user's own come first: such a format can have the name of any bank.
        foreach (var format in formats.Where(f => f.Bank == tx.Bank))
        {
            if (DelimitedReader.Parse(format.Header.TrimStart('\uFEFF'), format.Delimiter) is [var header] && Split(format.Delimiter) is var own && own.Length == header.Length
                && own.At(format.DescriptionColumn) is var text && (text == "" || text == tx.Description))
                return (header, own);
        }
        // Wise and Revolut leave out the last columns where there is nothing for them. Any other line has all of its bank's columns, or isn't what is known here.
        (string Names, char[] Delimiters, int? Least)[] known = tx.Bank switch
        {
            SebCsvParser.Name => [(Seb, [';'], null)],
            LhvCsvParser.Name => [(Lhv, [',', ';', '\t', '|'], null)],
            WiseStatement.Name => [(Wise, [','], 23)],
            SpiirCsvParser.Name => [(SpiirAdvanced, [';', ',', '\t'], null), (SpiirSimple, [';'], null)],
            RevolutAccounts.Bank when tx.IsBrief => [(RevolutAccount, [','], null)],
            RevolutAccounts.Bank => [(RevolutCsvParser.HasTwoAmounts(tx.RawLine) ? RevolutInTwo : Revolut, [','], 5)],
            _ => [],
        };
        foreach (var (names, delimiters, least) in known)
        {
            var header = names.Split(';');
            foreach (var delimiter in delimiters)
            {
                var fields = Split(delimiter);
                // The currency tells columns in another order, which would get each other's names. Numbers are better than those.
                if ((least is null ? fields.Length == header.Length : fields.Length >= least)
                    && (Array.IndexOf(header, "Currency") is var currency && (currency < 0 || fields.At(currency) == tx.Currency)))
                    return (header[..Math.Min(header.Length, fields.Length)], fields);
            }
        }
        return ([], new[] { ';', ',', '\t', '|' }.Select(Split).MaxBy(f => f.Length)!);
    }

    /// <summary>An XML entry with a line for each element, further in the deeper it is. Null when it isn't XML, or has text beside elements, which banks don't write.</summary>
    public static IReadOnlyList<XmlPart>? Xml(string raw)
    {
        if (!raw.StartsWith('<'))
            return null;
        try
        {
            var entry = XElement.Parse(raw);
            if (entry.DescendantsAndSelf().Any(e => e.HasElements && e.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))))
                return null;
            var parts = new List<XmlPart>();
            Add(parts, entry, 0);
            return parts;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static void Add(List<XmlPart> parts, XElement element, int depth)
    {
        void Mark(string text) => parts.Add(new(XmlPartKind.Mark, text));
        void Name(XElement of) => parts.Add(new(XmlPartKind.Name, of.Name.LocalName));

        var start = (depth == 0 ? "" : "\n") + new string(' ', depth * 2);
        Mark(start + "<");
        Name(element);
        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
        {
            // As it has to be written in XML: name="value".
            var (name, value) = attribute.ToString().Split('=', 2) is [var left, var right] ? (left, right) : (attribute.Name.LocalName, "");
            parts.Add(new(XmlPartKind.Attribute, " " + name));
            Mark("=");
            parts.Add(new(XmlPartKind.Value, value));
        }
        if (element.IsEmpty)
        {
            Mark("/>");
            return;
        }
        Mark(">");
        if (element.HasElements)
        {
            foreach (var child in element.Elements())
                Add(parts, child, depth + 1);
            Mark("\n" + new string(' ', depth * 2) + "</");
        }
        else
        {
            if (element.Value != "")
                parts.Add(new(XmlPartKind.Value, new XText(element.Value).ToString()));
            Mark("</");
        }
        Name(element);
        Mark(">");
    }
}
