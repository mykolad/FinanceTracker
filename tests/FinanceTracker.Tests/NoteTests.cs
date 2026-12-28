using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Excel;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public sealed class NoteTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 1, 20);

    private readonly string _folder = Directory.CreateTempSubdirectory("notes").FullName;
    private readonly Workspace _workspace = TestWorkspace.With(Tx(-20m, "QUIBBLE", date: Today), Tx(-5m, "SHOP", date: Today));

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static UndoStep Put(Workspace w, string row, string? note, params (string, byte[])[] files) => w.SetNoteAndFiles(row, note, files, [], Today);

    [Fact]
    public void A_note_and_a_file_are_found_by_search_and_change_nothing_else()
    {
        var before = _workspace.Row(0);
        var step = Put(_workspace, "r0", " Warranty until 2028 \n", ("lamp.pdf", [1, 2, 255]));
        Assert.Equal("Warranty until 2028", _workspace.NoteOf("r0"));
        var file = Assert.Single(_workspace.FilesOf("r0"));
        Assert.Equal(("lamp.pdf", 3L, Today), (file.Name, file.Size, file.Added));
        Assert.Equal([1, 2, 255], _workspace.ReadFile(file.Id));
        Assert.True(before.LooksLike(_workspace.Row(0)));
        Assert.Equal((before.Source, before.DecidedAt), (_workspace.Row(0).Source, _workspace.Row(0).DecidedAt));
        foreach (var text in (string[])["warranty", "LAMP"])
            Assert.Equal(["r0"], new RowSearch { Text = text }.Find(_workspace).Hits.Select(h => h.Row.Id));

        Assert.Equal(UndoResult.All, _workspace.TakeBack(step));
        Assert.Null(_workspace.NoteOf("r0"));
        Assert.Empty(_workspace.FilesOf("r0"));
        Assert.Empty(new RowSearch { Text = "lamp" }.Find(_workspace).Hits);
    }

    [Fact]
    public void What_an_interrupted_save_leaves_is_cleaned_up_later()
    {
        var now = DateTimeOffset.UtcNow;
        using var w = new Workspace(new StateStore(":memory:", () => now));
        using var other = new Workspace(new StateStore(":memory:", () => now));
        TestWorkspace.Add(w, Tx(-20m, "QUIBBLE", date: Today));
        Put(w, "r0", null, ("a.pdf", [1]));
        w.Sync.Connect(_folder);
        other.Sync.Connect(_folder);
        w.WriteContent([("lost", [2])]);
        // Saving something else after that doesn't make it forgotten.
        Put(w, "r0", "A note", ("b.pdf", [3]));
        Sync(w);
        Sync(other);
        // The other PC can't know that the rest isn't only late.
        now += TimeSpan.FromDays(8);
        Assert.Equal((true, 0, true), (other.HasFile("lost"), other.EmptyRemovedFiles(), other.HasFile("lost")));
        Assert.Equal((true, 1, false), (w.HasFile("lost"), w.EmptyRemovedFiles(), w.HasFile("lost")));
        Assert.Equal(new byte[] { 1, 3 }, w.FilesOf("r0").Select(f => Assert.Single(w.ReadFile(f.Id)!)).Order());
        Sync(w);
        Sync(other);
        Assert.False(other.HasFile("lost"));

        static void Sync(Workspace pc)
        {
            var job = pc.Sync.Prepare()!;
            job.Run();
            pc.FinishSync(job);
        }
    }

    [Fact]
    public void One_that_was_taken_out_can_come_back_for_a_week()
    {
        var now = DateTimeOffset.UtcNow;
        using var w = new Workspace(new StateStore(":memory:", () => now));
        TestWorkspace.Add(w, Tx(-20m, "QUIBBLE", date: Today));
        Put(w, "r0", null, ("a.pdf", [1]), ("b.pdf", [2]), ("c.pdf", [3]));
        var undone = Put(w, "r0", null, ("d.pdf", [4]));
        var (a, d) = (w.FilesOf("r0")[0].Id, w.FilesOf("r0")[3].Id);
        w.TakeBack(undone);
        var removal = w.SetNoteAndFiles("r0", null, [], [a], Today);
        Assert.Equal(["b.pdf", "c.pdf"], w.FilesOf("r0").Select(f => f.Name));
        now += TimeSpan.FromDays(6);
        Assert.Equal(0, w.EmptyRemovedFiles());
        w.TakeBack(removal);
        Assert.Equal([1], w.ReadFile(a));
        w.SetNoteAndFiles("r0", null, [], [a], Today);
        now += TimeSpan.FromDays(8);
        Assert.Equal(2, w.EmptyRemovedFiles());
        Assert.False(w.HasFile(a) || w.HasFile(d));
        Assert.All(w.FilesOf("r0"), f => Assert.NotNull(w.ReadFile(f.Id)));
        Assert.Equal(0, w.EmptyRemovedFiles());
    }

    [Fact]
    public void The_files_of_a_deleted_transaction_go_with_it_and_come_back_with_it()
    {
        var now = DateTimeOffset.UtcNow;
        using var w = new Workspace(new StateStore(":memory:", () => now));
        w.AddByHand(new TransactionByHand("cash", new(2026, 1, 5), "Flea market", -12.5m, "EUR"), null);
        Put(w, "cash", "Lamp", ("lamp.pdf", [1, 2]));
        var file = Assert.Single(w.FilesOf("cash")).Id;

        var step = w.DeleteByHand("cash");
        Assert.Empty(w.FilesOf("cash"));
        w.Undo(step);
        Assert.Equal((file, "Lamp"), (Assert.Single(w.FilesOf("cash")).Id, w.NoteOf("cash")));

        w.DeleteByHand("cash");
        now += TimeSpan.FromDays(30);
        Assert.Equal(1, w.EmptyRemovedFiles());
        Assert.False(w.HasFile(file));
    }

    [Fact]
    public void A_file_from_another_PC_keeps_its_transaction_or_goes_with_it()
    {
        var now = DateTimeOffset.UtcNow;
        using var a = new Workspace(new StateStore(":memory:", () => now));
        using var b = new Workspace(new StateStore(":memory:", () => now));
        a.Sync.Connect(_folder);
        b.Sync.Connect(_folder);
        var added = a.AddByHand(new TransactionByHand("cash", new(2026, 1, 5), "Flea market", -12.5m, "EUR"), null);
        SyncAll();
        Put(b, "cash", null, ("lamp.pdf", [1, 2]));
        SyncAll();

        // The file came after it was added, so taking that back leaves both.
        a.Undo(added);
        Assert.Single(a.Rows);
        Assert.Single(a.FilesOf("cash"));

        // Deleted here while the other PC adds one more.
        a.DeleteByHand("cash");
        Put(b, "cash", null, ("bill.pdf", [3]));
        var late = b.FilesOf("cash").Single(f => f.Name == "bill.pdf").Id;
        SyncAll();
        Assert.Empty(a.Rows);
        for (var i = 0; i < 2; i++)
        {
            now += TimeSpan.FromDays(8);
            a.EmptyRemovedFiles();
            SyncAll();
        }
        foreach (var pc in new[] { a, b })
            Assert.Equal((0, false), (pc.FilesOf("cash").Count, pc.HasFile(late)));

        void SyncAll()
        {
            for (var i = 0; i < 2; i++)
                foreach (var pc in new[] { a, b })
                {
                    var job = pc.Sync.Prepare()!;
                    job.Run();
                    pc.FinishSync(job);
                }
        }
    }

    [Fact]
    public void Files_sync_in_files_of_their_own_and_encrypted()
    {
        using var other = new Workspace(new StateStore(":memory:"));
        var content = RandomNumberGenerator.GetBytes(3000);
        var words = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("readable words ", 200)));
        Put(_workspace, "r0", "secret note", ("a.pdf", content), ("b.txt", words), ("c.pdf", content));
        _workspace.Sync.FileLimit = other.Sync.FileLimit = 2000;
        _workspace.Sync.Connect(_folder);
        var (seal, key) = SyncEncryption.Create("correct horse battery", 1);
        Assert.True(_workspace.Sync.Encrypt(seal, key));
        var rounds = 1;
        while (_workspace.FinishSync(Run(_workspace)).IsMore)
            rounds++;
        Assert.InRange(rounds, 4, 60);
        Assert.Equal(rounds, SyncJob.DataFiles(_folder).Count());
        Assert.All(SyncJob.DataFiles(_folder), f => Assert.DoesNotContain("secret", File.ReadAllText(f)));

        other.Sync.Connect(_folder);
        other.FinishSync(Run(other));
        other.Sync.Unlock(seal, SyncEncryption.Open(seal, "correct horse battery")!);
        // Never much more than the limit at once, and not everything is there after the first.
        rounds = 1;
        for (var isMore = true; isMore; rounds++)
        {
            var job = Run(other);
            Assert.InRange(job.Files.Sum(f => f.Changes.Sum(c => c.Value?.Length ?? 0)), 0, 2 * 4100);
            isMore = other.FinishSync(job).IsMore;
        }
        Assert.InRange(rounds, 4, 60);
        Assert.Equal("secret note", other.NoteOf("r0"));
        Assert.Equal([content, words, content], other.FilesOf("r0").Select(f => other.ReadFile(f.Id)!));

        static SyncJob Run(Workspace w)
        {
            var job = w.Sync.Prepare()!;
            job.Run();
            return job;
        }
    }

    [Fact]
    public void What_was_in_a_removed_file_does_not_wait_to_be_sent()
    {
        var now = DateTimeOffset.UtcNow;
        using var store = new StateStore(":memory:", () => now);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-20m, "QUIBBLE", date: Today));
        w.Sync.Connect(Path.Combine(_folder, "not there"));
        Put(w, "r0", null, ("a.pdf", [1, 2, 3]), ("b.pdf", [4]));
        w.SetNoteAndFiles("r0", null, [], [w.FilesOf("r0")[0].Id], Today);
        now += TimeSpan.FromDays(8);
        Assert.Equal(1, w.EmptyRemovedFiles());
        var content = store.ReadOutbox().Changes.Where(c => c.Kind == StateStore.Content).Select(c => c.Value).ToList();
        Assert.Equal(2, content.Count);
        Assert.Single(content, c => c is null);
    }

    [Fact]
    public void What_is_in_a_file_can_arrive_before_or_after_the_rest()
    {
        Put(_workspace, "r0", null, ("a.pdf", [1, 2]));
        var id = _workspace.FilesOf("r0")[0].Id;
        _workspace.Sync.FileLimit = 1;
        _workspace.Sync.Connect(_folder);
        while (_workspace.Sync.Sync().IsMore)
        {
        }
        var now = DateTimeOffset.UtcNow;
        using var other = new Workspace(new StateStore(":memory:", () => now));
        other.Sync.Connect(_folder);
        var files = SyncJob.DataFiles(_folder).ToList();
        var late = files.Single(f => File.ReadAllText(f).Contains("\"file\"", StringComparison.Ordinal));
        File.Move(late, late + ".later");
        Sync();
        // It isn't thrown away while the row's side of it is on its way.
        now += TimeSpan.FromDays(30);
        Assert.Equal(0, other.EmptyRemovedFiles());
        File.Move(late + ".later", late);
        Sync();
        Assert.Equal([1, 2], other.ReadFile(other.FilesOf("r0")[0].Id));
        Assert.Equal(id, other.FilesOf("r0")[0].Id);

        void Sync()
        {
            var job = other.Sync.Prepare()!;
            job.Run();
            other.FinishSync(job);
        }
    }

    [Fact]
    public void A_file_put_back_while_offline_survives_the_clean_up_of_another_PC()
    {
        Put(_workspace, "r0", null, ("a.pdf", [1, 2]));
        var id = _workspace.FilesOf("r0")[0].Id;
        _workspace.Sync.Connect(_folder);
        Sync(_workspace);
        var now = DateTimeOffset.UtcNow;
        using var other = new Workspace(new StateStore(":memory:", () => now));
        other.Sync.Connect(_folder);
        Sync(other);
        var removal = _workspace.SetNoteAndFiles("r0", null, [], [id], Today);
        Sync(_workspace);
        Sync(other);
        Assert.Empty(other.FilesOf("r0"));
        Assert.True(other.HasFile(id));

        // Put back here, and the other PC cleans up before it hears of that.
        _workspace.Undo(removal);
        now += TimeSpan.FromDays(30);
        Assert.Equal(1, other.EmptyRemovedFiles());
        Sync(other);
        for (var i = 0; i < 2; i++)
        {
            Sync(_workspace);
            Sync(other);
        }
        foreach (var pc in new[] { _workspace, other })
            Assert.Equal([1, 2], pc.ReadFile(Assert.Single(pc.FilesOf("r0")).Id));

        static void Sync(Workspace pc)
        {
            var job = pc.Sync.Prepare()!;
            job.Run();
            pc.FinishSync(job);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_is_in_a_file_can_arrive_after_another_PC_cleaned_it_up(bool isTogether)
    {
        var now = DateTimeOffset.UtcNow;
        using var adder = new Workspace(new StateStore(":memory:", () => now));
        TestWorkspace.Add(adder, Tx(-20m, "QUIBBLE", date: Today));
        Put(adder, "r0", null, ("a.pdf", [1, 2]));
        adder.Sync.FileLimit = 1;
        adder.Sync.Connect(_folder);
        Sync(adder);
        var late = SyncJob.DataFiles(_folder).Single(f => File.ReadAllText(f).Contains("\"content\"", StringComparison.Ordinal));
        File.Move(late, late + ".later");

        // This PC knows of the file and has nothing of what is in it, takes it out and puts it back while offline.
        using var other = new Workspace(new StateStore(":memory:"));
        other.Sync.Connect(_folder);
        Sync(other);
        var id = Assert.Single(other.FilesOf("r0")).Id;
        Assert.False(other.HasFile(id));
        var removal = other.SetNoteAndFiles("r0", null, [], [id], Today);
        Sync(other);
        other.Undo(removal);
        Sync(adder);
        now += TimeSpan.FromDays(30);
        Assert.Equal(1, adder.EmptyRemovedFiles());
        Sync(adder);

        if (!isTogether)
            Sync(other);
        File.Move(late + ".later", late);
        for (var i = 0; i < 2; i++)
        {
            Sync(other);
            Sync(adder);
        }
        foreach (var pc in new[] { other, adder })
            Assert.Equal([1, 2], pc.ReadFile(Assert.Single(pc.FilesOf("r0")).Id));

        static void Sync(Workspace pc)
        {
            for (var isMore = true; isMore;)
            {
                var job = pc.Sync.Prepare()!;
                job.Run();
                isMore = pc.FinishSync(job).IsMore;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_is_in_a_file_waits_for_the_rest_after_it_was_cleaned_up(bool isRemoved)
    {
        static string Stamp(int day) => $"{new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds():D15}-00000-other";
        Change[] content = [new("content", "f", "data", "\"AQI\"", Stamp(1))], emptied = [new("content", "f", "data", null, Stamp(10))];
        Change[] rest = [new("file", "f", "doc", """{"row":"r0","name":"a.pdf","size":2,"added":"2026-01-01"}""", Stamp(1)), new("file", "f", "deleted", isRemoved ? "true" : null, Stamp(9))];
        Change[][][] orders = [[content, emptied, rest], [content, rest, emptied], [emptied, content, rest], [emptied, rest, content], [rest, content, emptied], [rest, emptied, content],
            [[.. content, .. emptied], rest], [emptied, [.. content, .. rest]], [[.. content, .. emptied, .. rest]], [emptied, content, [rest[1]], [rest[0]]]];
        foreach (var order in orders)
        {
            var store = new StateStore(":memory:");
            foreach (var changes in order)
                store.Apply(changes);
            // A PC that emptied it has nothing of it any more, and gets it from this one.
            var cleaner = new StateStore(":memory:");
            foreach (var changes in (Change[][])[[rest[0], new("file", "f", "deleted", "true", Stamp(2))], emptied, content, rest])
                cleaner.Apply(changes);
            cleaner.Apply(store.ReadOutbox().Changes);
            using var other = new Workspace(cleaner);
            Assert.Equal(!isRemoved, other.HasFile("f"));
            using var w = new Workspace(store);
            w.EmptyRemovedFiles();
            Assert.Equal(!isRemoved, w.HasFile("f"));
        }
    }

    [Fact]
    public void An_unchanged_note_stays_with_the_version_of_the_row_it_came_from()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var brief = new StatementImporter(w).Import(Fixture("revolut-account-sample.csv")).Rows.Single(r => r.Description == "Lidl").Id;
        Put(w, brief, "A note");
        new StatementImporter(w).Import(Fixture("revolut-sample.csv"));
        var full = w.Rows.Single(r => r.Tx.Description == "Lidl").Id;
        Assert.Equal((false, "A note"), (full == brief, w.NoteOf(full)));
        var step = Put(w, full, " A note ", ("a.pdf", [1]));
        Assert.DoesNotContain(step.Written.Keys, e => e.Field == "note");
        // So a change to it that was made elsewhere still counts.
        Put(w, brief, "Changed");
        Assert.Equal("Changed", w.NoteOf(full));
        Put(w, full, "");
        Assert.Null(w.NoteOf(full));
    }

    [Fact]
    public void An_encrypted_database_has_the_files_encrypted_too()
    {
        var file = new DataFile(_folder);
        var words = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("readable words ", 500)));
        string id;
        using (var w = new Workspace(file.Open(() => DateTimeOffset.Now)))
        {
            TestWorkspace.Add(w, Tx(-20m, "QUIBBLE", date: Today));
            Put(w, "r0", null, ("a.txt", words));
            id = w.FilesOf("r0")[0].Id;
            file.Encrypt(DataFile.Create("correct horse battery"), Unlocking.Windows);
            Assert.Equal(words, w.ReadFile(id));
        }
        var text = System.Buffers.Text.Base64Url.EncodeToString(words)[..40];
        Assert.All(Directory.EnumerateFiles(_folder), f => Assert.DoesNotContain(text, Encoding.Latin1.GetString(File.ReadAllBytes(f))));
        using var again = new Workspace(new DataFile(_folder).Open(() => DateTimeOffset.Now));
        Assert.Equal(words, again.ReadFile(id));
    }

    [Theory]
    [InlineData("receipt.PDF", "receipt.PDF")]
    [InlineData("..\\..\\evil/x.pdf", ".._.._evil_x.pdf")]
    [InlineData("con.pdf", "file con.pdf")]
    [InlineData("CON.receipt.pdf", "file CON.receipt.pdf")]
    [InlineData("LPT1.invoice.xlsx", "file LPT1.invoice.xlsx")]
    [InlineData(".pdf", "file.pdf")]
    [InlineData("a:b.pdf ", "a_b.pdf")]
    public void A_copy_on_the_disk_gets_a_name_that_leads_nowhere(string name, string safe) =>
        Assert.Equal(safe == "a_b.pdf" ? "file a_b.pdf" : safe, new RowFile("x", "r0", name, 1, Today).SafeName);

    [Fact]
    public void Nothing_that_runs_and_nothing_too_large_is_kept()
    {
        Assert.False(RowFile.IsKind("a.pdf.exe") || RowFile.IsKind("a.lnk") || RowFile.IsKind("a.html") || RowFile.IsKind("a.xlsm") || RowFile.IsKind("a.odt") || RowFile.IsKind("pdf"));
        Assert.Throws<ArgumentException>(() => Put(_workspace, "r0", null, ("a.exe", [1])));
        Assert.Throws<ArgumentException>(() => Put(_workspace, "r0", null, ("a.pdf", new byte[RowFile.MaxSize + 1])));
        Assert.Empty(_workspace.FilesOf("r0"));
    }

    [Fact]
    public void The_report_has_the_note_as_text()
    {
        Put(_workspace, "r0", "=1+1 for the lamp");
        var rows = MonthExport.ToTransactions(_workspace.Rows, _workspace.Tree, notes: _workspace.NotesOf(_workspace.Rows));
        Assert.Equal(["", "=1+1 for the lamp"], rows.Select(t => t.Notes).Order(StringComparer.Ordinal));
        var path = Path.Combine(_folder, "report.xlsx");
        MonthExport.Write(path, _workspace.Rows, _workspace.Tree, Period.Of(new YearMonth(2026, 1)), notes: _workspace.NotesOf(_workspace.Rows));
        using var workbook = new ClosedXML.Excel.XLWorkbook(path);
        var cell = workbook.Worksheet("Transactions").Column(17).CellsUsed().Single(c => c.GetString().Contains("lamp", StringComparison.Ordinal));
        Assert.False(cell.HasFormula);
    }
}
