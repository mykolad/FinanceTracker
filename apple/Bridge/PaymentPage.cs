using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>What the details, the split and the menu of one payment need besides its row.</summary>
/// <param name="Lines">Of a split payment, as they were typed.</param>
/// <param name="EventId">The one event that all of it is in, or null.</param>
/// <param name="BankLine">The bank's columns, or none for a payment that was typed in.</param>
/// <param name="BankText">The bank's line as it is, where it has no columns.</param>
public sealed record PaymentDetails(string? Note, IReadOnlyList<PaymentFile> Files, IReadOnlyList<SplitPart> Lines, bool CanSplit, bool CanBeInEvent, string? EventId, bool IsByHand, IReadOnlyList<BankField> BankLine, string? BankText);

/// <param name="IsHere">False until it has arrived from the other device.</param>
public sealed record PaymentFile(string Id, string Name, long Size, bool IsHere);

/// <param name="Amount">Without the payment's own sign.</param>
/// <param name="Tag">The id of a <see cref="TagChoice"/>.</param>
public sealed record SplitPart(string? CategoryId, string Group, string Name, string Icon, string? Tag, string Amount);

public sealed record BankField(string Name, string Value);

/// <param name="Amount">Of the first line it is ignored: that gets what the others leave.</param>
/// <param name="Was">Which of the lines it was so far, counted from 0, or null for a new one.</param>
public sealed record SplitWish(string CategoryId, string? Tag, string? Amount, int? Was = null);

/// <param name="Id">Of the one that is changed, or null for a new one.</param>
/// <param name="Amount">Negative for money out.</param>
/// <param name="Category">Only for a new one. Null leaves it to the rules, or it waits.</param>
public sealed record TypedPayment(string? Id, string Date, string What, string Amount, string? Category = null, string? Tag = null);

/// <summary>Something the user can put right. Its message is for them, unlike that of any other exception.</summary>
public sealed class RefusedException(string message) : Exception(message);

/// <summary>What can be done to one payment or to several that were selected, by the same rules as the Windows app.</summary>
public static class PaymentPage
{
    public static PaymentDetails Details(Workspace data, string rowId)
    {
        var row = Row(data, rowId);
        var sign = row.Tx.Amount < 0 ? -1 : 1;
        var parts = row.IsSplit ? row.Split.Select((line, i) =>
        {
            var choice = line.CategoryId is { } id && data.Tree.Leaf(id) is not null ? TransactionsPage.Choice(data.Tree, id) : null;
            return new SplitPart(choice?.Id, choice?.Group ?? "", choice?.Name ?? "", choice?.Icon ?? "", ShownTag(data, row, i), TransactionsPage.Amount(line.Amount * sign));
        }).ToList() : [];
        var columns = BankLine.Columns(row.Tx, data.Formats.Values);
        var text = row.Tx.RawLine == "" || columns is not null ? null : BankLine.Xml(row.Tx.RawLine) is { } xml ? string.Concat(xml.Select(p => p.Text)) : row.Tx.RawLine;
        return new(data.NoteOf(rowId), [.. data.FilesOf(rowId).Select(f => new PaymentFile(f.Id, f.Name, f.Size, data.HasFile(f.Id)))], parts, row is { IsPayingBack: false, OtherSide: null }, row.CanBeInEvent,
            row.EventIds is [var one] && row.Parts.All(p => p.EventId == one) ? one : null, row.Tx.IsByHand, [.. (columns ?? []).Select(c => new BankField(c.Name, c.Value))], text);
    }

    /// <summary>Of several that were selected. Both sides of a transfer go along where it stays one.</summary>
    public static void SetCategory(Workspace data, IReadOnlyCollection<string> rowIds, string categoryId)
    {
        if (rowIds.Count == 1)
        {
            TransactionsPage.SetCategory(data, rowIds.First(), categoryId);
            return;
        }
        var rows = data.Rows.Where(r => rowIds.Contains(r.Id)).ToList();
        var isTransfer = data.Tree.SectionOf(categoryId) == CategoryTree.Transfers;
        data.Describe(data.SetCategory(rows.SelectMany(r => isTransfer && r.OtherSide is { } other ? new[] { r.Id, other.Id } : [r.Id]), categoryId),
            $"{TransactionsPage.Count(rows.Count, "payment")} filed as {data.Tree.Path(categoryId)}");
    }

    /// <summary>Of those among them that can have a tag. A split payment has one for each line, which this leaves alone.</summary>
    public static void SetTag(Workspace data, IReadOnlyCollection<string> rowIds, string tag)
    {
        var ids = data.Rows.Where(r => rowIds.Contains(r.Id) && r is { IsSplit: false, IsPayingBack: false } && CategoryTree.HasTags(r.SectionId)).Select(r => r.Id).ToList();
        if (ids.Count == 0)
            return;
        if (ids.Count == 1)
        {
            TransactionsPage.SetTag(data, ids[0], tag);
            return;
        }
        var (stored, kind) = TransactionsPage.Stored(tag);
        data.Describe(data.SetTag(ids, stored, kind), $"{TransactionsPage.Count(ids.Count, "payment")} tagged {TransactionsPage.TagName(data, tag)}");
    }

    /// <param name="eventId">Null with no name either takes them out of the events they are in.</param>
    /// <param name="newName">Makes an event of this name first, as one change with putting them in.</param>
    public static void SetEvent(Workspace data, IReadOnlyCollection<string> rowIds, string? eventId, string? newName)
    {
        var rows = data.Rows.Where(r => rowIds.Contains(r.Id) && r.CanBeInEvent).ToList();
        if (rows.Count == 0)
            return;
        var what = rows.Count == 1 ? rows[0].Tx.Description : TransactionsPage.Count(rows.Count, "payment");
        if (eventId is null && newName is null)
        {
            var events = rows.SelectMany(r => r.EventIds).Distinct().ToList();
            if (events.Count == 0)
                return;
            data.Gather();
            foreach (var one in events)
                data.TakeOut(rows.Select(r => r.Id), one);
            if (data.KeepGathered() is { } all)
                data.Describe(all, $"{what} taken out of {(events.Count == 1 ? data.Events.Find(events[0])!.Name : "their events")}");
            return;
        }
        UndoStep? made = null;
        if (eventId is null)
        {
            if (data.Events.NameProblem(newName!) is { } problem)
                throw new RefusedException(problem);
            (made, eventId) = data.AddEvent(newName!);
        }
        data.Describe(data.After(made, () => data.SetEvent(rows.Select(r => r.Id), eventId)), $"{what} added to {data.Events.Find(eventId)!.Name}");
    }

    private static string? ShownTag(Workspace data, LedgerRow row, int line) => row.Parts.ElementAtOrDefault(line) is var part ? TransactionsPage.TagId(data, part?.Tag ?? row.Split[line].Tag, part?.KindId) : null;

    /// <summary>The first line gets what the others leave, so the lines always add up.</summary>
    public static void Split(Workspace data, string rowId, IReadOnlyList<SplitWish> wishes)
    {
        var row = Row(data, rowId);
        var sign = row.Tx.Amount < 0 ? -1 : 1;
        var others = wishes.Skip(1).Select(w => Number(w.Amount)).ToList();
        var rest = Math.Abs(row.Tx.Amount) - others.Sum();
        // One below zero, such as a discount, is right only where the user split it so before.
        if (others.Count == 0 || others.Contains(0) || rest == 0 || (rest < 0 && row.Split.ElementAtOrDefault(0)?.Amount != rest * sign))
            throw new RefusedException("Nothing is left for the first line.");
        int? Was(SplitWish w) => w.Was is { } at && at >= 0 && at < row.Split.Count ? at : null;
        var lines = wishes.Select((w, i) =>
        {
            var amount = (i == 0 ? rest : others[i - 1]) * sign;
            var was = Was(w) is { } at ? row.Split[at] : null;
            // What nobody changed stays as it is stored, as more can be to it than shows, such as what is for the partner while nothing is shared.
            if (was is not null && w.Tag == ShownTag(data, row, w.Was!.Value) && (was.CategoryId == w.CategoryId || !data.Sharing.HasRatio))
                return was with { CategoryId = w.CategoryId, Amount = amount };
            var (tag, kind) = w.Tag is null ? (null, null) : TransactionsPage.Stored(w.Tag);
            // What its category says anyway isn't stored, so the line follows when that changes.
            var usual = data.Sharing.Resolve(data.Tree.DefaultKind(w.CategoryId));
            return (was ?? new SplitLine(null, null, 0)) with { CategoryId = w.CategoryId, Tag = tag, Amount = amount, Kind = kind == usual ? null : kind };
        }).ToList();
        // Where each line has an event of its own, it keeps that when another line comes or goes. A new one starts in that of the first.
        var events = !row.Events.IsPerLine || wishes.Select(Was).SequenceEqual(Enumerable.Range(0, row.Split.Count).Select(i => (int?)i)) ? null
            : wishes.Select(w => row.Parts.ElementAtOrDefault(Was(w) ?? 0)?.StoredEventId).ToList();
        data.Describe(data.Split(row, lines, events), $"{row.Tx.Description} split into {lines.Count}");
    }

    public static void Join(Workspace data, string rowId)
    {
        var row = Row(data, rowId);
        data.Describe(data.Join(row), $"{row.Tx.Description} is whole again");
    }

    public static void SetNote(Workspace data, string rowId, string? note)
    {
        if ((string.IsNullOrWhiteSpace(note) ? null : note.Trim()) != data.NoteOf(rowId))
            data.Describe(data.SetNoteAndFiles(rowId, note, [], [], default), $"Note of {Row(data, rowId).Tx.Description} saved");
    }

    /// <param name="path">A copy that the app may read. What is in it goes into the database.</param>
    public static void AddFile(Workspace data, string rowId, string path, DateOnly today)
    {
        var name = Path.GetFileName(path);
        if (!RowFile.IsKind(name))
            throw new RefusedException($"{name} isn't a picture or a document that can be kept.");
        if (new FileInfo(path).Length > RowFile.MaxSize)
            throw new RefusedException($"{name} is larger than 10 MB.");
        data.Describe(data.SetNoteAndFiles(rowId, data.NoteOf(rowId), [(name, File.ReadAllBytes(path))], [], today), $"{name} added to {Row(data, rowId).Tx.Description}");
    }

    public static void RemoveFile(Workspace data, string rowId, string fileId)
    {
        var name = data.FilesOf(rowId).First(f => f.Id == fileId).Name;
        data.Describe(data.SetNoteAndFiles(rowId, data.NoteOf(rowId), [], [fileId], default), $"{name} removed");
    }

    /// <summary>Writes a copy to look at, in a folder of its own that the caller empties.</summary>
    /// <returns>Its path, or null when the file hasn't arrived from the other device.</returns>
    public static string? OpenFile(Workspace data, string rowId, string fileId, string folder)
    {
        if (data.FilesOf(rowId).FirstOrDefault(f => f.Id == fileId) is not { } file || !RowFile.IsKind(file.Name) || data.ReadFile(fileId) is not { } content)
            return null;
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, file.Id)).FullName, file.SafeName);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>The tag that one gets by itself, or null where the category has none or the money came in.</summary>
    public static string? UsualTag(Workspace data, TypedPayment typed)
    {
        if (typed.Category is not { } category || !data.SharesCosts || data.Tree.SectionOf(category) != CategoryTree.Spending)
            return null;
        var (tag, kind) = data.UsualTag(ByHand(data, typed), category);
        return TransactionsPage.TagId(data, tag, kind);
    }

    /// <summary>Adds one that is in no statement, or changes one that was typed in.</summary>
    /// <returns>Its id.</returns>
    public static string Save(Workspace data, TypedPayment typed)
    {
        var payment = ByHand(data, typed);
        if (payment.What == "" || payment.Amount == 0)
            throw new RefusedException("Fill in what it was for and the amount.");
        if (typed.Id is not null)
        {
            data.Describe(data.ChangeByHand(payment), $"Saved {payment.What}");
            return payment.Id;
        }
        // Left at the usual tag, it goes with its category.
        var (tag, kind) = typed.Tag is null || UsualTag(data, typed) is not { } usual || typed.Tag == usual ? (null, null) : TransactionsPage.Stored(typed.Tag);
        data.Describe(data.AddByHand(payment, typed.Category, tag, kind), $"Added {payment.What}");
        // It stays in view, also when nothing is left to decide about it.
        data.KeepInReview([payment.Id]);
        return payment.Id;
    }

    public static void Delete(Workspace data, string rowId)
    {
        var row = Row(data, rowId);
        if (!row.Tx.IsByHand)
            throw new RefusedException("What the bank says stays.");
        data.Describe(data.DeleteByHand(rowId), $"Deleted {row.Tx.Description}");
    }

    private static TransactionByHand ByHand(Workspace data, TypedPayment typed) => new(typed.Id ?? Rules.AppRule.NewId(), DateOnly.ParseExact(typed.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), typed.What.Trim(),
        Number(typed.Amount), typed.Id is { } id ? Row(data, id).Tx.Currency : data.BaseCurrency);

    private static LedgerRow Row(Workspace data, string rowId) => data.Rows.First(r => r.Id == rowId);

    // The screen sends amounts with a dot and two decimals at most.
    private static decimal Number(string? text) => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? Math.Round(amount, 2) : 0;
}
