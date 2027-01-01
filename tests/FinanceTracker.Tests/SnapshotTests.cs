using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Snapshots, and a reset or a restore that counts on every device.</summary>
public sealed class SnapshotTests : IDisposable
{
    private const string Passphrase = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("ft-snapshot").FullName;
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-11-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose() => Directory.Delete(_folder, true);

    private static void Add(Workspace w, params Models.Transaction[] rows) =>
        w.AddImport(new ImportRecord("i", "test.csv", "SEB", "", "2026-01-01", "2026-01-31", rows.Length, rows.Length, 0, []), rows.Select(r => r.WithId(r.Description)));

    private Workspace Alone(params Models.Transaction[] rows)
    {
        var w = new Workspace(new StateStore(":memory:", () => _now));
        if (rows.Length > 0)
            Add(w, rows);
        return w;
    }

    private Workspace Pc(params Models.Transaction[] rows)
    {
        var w = Alone(rows);
        w.Sync.Connect(_folder);
        return w;
    }

    private string? Sync(params Workspace[] pcs)
    {
        string? waiting = null;
        foreach (var w in pcs)
        {
            _now = _now.AddSeconds(1);
            for (var (isMore, i) = (true, 0); isMore; i++)
            {
                Assert.True(i < 20, "It never ends.");
                var job = w.Sync.Prepare()!;
                job.Run();
                (waiting, isMore) = w.FinishSync(job) is var result ? (result.Waiting, result.IsMore) : default;
            }
        }
        return waiting;
    }

    private static void Encrypt(Workspace w, string passphrase = Passphrase)
    {
        var (seal, key) = SyncEncryption.Create(passphrase, w.Sync.NextNumber());
        Assert.True(w.Sync.Encrypt(seal, key));
    }

    private static void Unlock(Workspace w, string passphrase = Passphrase) => w.Sync.Unlock(w.Sync.Locked!, SyncEncryption.Open(w.Sync.Locked!, passphrase)!);

    private string[] Files => Directory.GetFiles(_folder, "*.jsonl", SearchOption.AllDirectories);

    private static string[] Shops(Workspace w) => [.. w.Rows.Select(r => r.Tx.Description).Order(StringComparer.Ordinal)];

    [Fact]
    public void What_is_known_of_a_folder_goes_along_when_it_is_found_somewhere_else()
    {
        using var w = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(w);
        Sync(w);
        var edition = w.Sync.EditionNow;
        Assert.NotNull(edition);
        var moved = Path.Combine(_folder, "moved");
        Directory.CreateDirectory(moved);
        foreach (var entry in Directory.GetFileSystemEntries(_folder).Where(e => e != moved))
            Directory.Move(entry, Path.Combine(moved, Path.GetFileName(entry)));
        // With another passphrase since. A device that was away the whole time has only the first key.
        var (seal, key) = SyncEncryption.Create("another passphrase", w.Sync.NextNumber());
        var first = w.Sync.PrepareStopping()!.New.Signatures!.Split(':')[0];
        Assert.True(w.Sync.Encrypt(seal, key));
        w.Sync.IsNowAt(moved);
        Assert.All([first, key.Id], id => Assert.Contains(id, w.Sync.PrepareStopping()!.New.Signatures!));
        w.Sync.Disconnect();
        w.Sync.Connect(moved);
        Assert.Equal((edition, true, null), (w.Sync.EditionNow, w.Sync.IsEncrypted, w.Sync.Locked));
    }

    [Fact]
    public void A_snapshot_brings_back_everything_as_it_was()
    {
        using var w = Alone(Tx(-10, "QUIBBLE"), Tx(-20, "FROBNITZ"));
        var (quibble, leaf) = (w.Rows.Single(r => r.Tx.Description == "QUIBBLE").Id, w.Tree.Leaves.First(l => w.Tree.SectionOf(l.Id) == CategoryTree.Spending).Id);
        w.SetCategory([quibble], leaf);
        w.SetNoteAndFiles(quibble, "For the trip", [("receipt.txt", [1, 2, 3])], [], new DateOnly(2026, 11, 1));
        var snapshot = w.TakeSnapshot();
        Assert.Equal((2, SnapshotReason.User), (snapshot.Transactions, snapshot.Reason));

        w.SetNoteAndFiles(quibble, null, [], w.FilesOf(quibble).Select(f => f.Id).ToList(), new DateOnly(2026, 11, 1));
        Add(w, Tx(-30, "LATER"));
        _now = _now.AddDays(8);
        Assert.Equal(1, w.EmptyRemovedFiles());

        var told = new List<DataReplaced>();
        w.Replaced += told.Add;
        w.Restore(snapshot.Id);
        Assert.Equal([DataReplaced.Here], told);
        Assert.Equal(["FROBNITZ", "QUIBBLE"], Shops(w));
        Assert.Equal(leaf, w.Rows.Single(r => r.Id == quibble).CategoryId);
        Assert.Equal("For the trip", w.NoteOf(quibble));
        Assert.Equal([1, 2, 3], w.ReadFile(w.FilesOf(quibble).Single().Id));
        Assert.Empty(w.Changes);

        // And the way back from that.
        var before = w.Snapshots.Single(s => s.Reason == SnapshotReason.Restore);
        Assert.Equal(3, before.Transactions);
        w.Restore(before.Id);
        Assert.Equal(["FROBNITZ", "LATER", "QUIBBLE"], Shops(w));
        Assert.Null(w.NoteOf(quibble));
    }

    [Fact]
    public void A_reset_leaves_what_a_new_user_starts_with()
    {
        using var w = Alone(Tx(-10, "QUIBBLE"));
        using var fresh = Alone();
        w.SetSetting("partner", "Anna");
        w.RecordFirstExport(new YearMonth(2026, 10));
        w.Reset();
        Assert.Empty(w.Rows);
        Assert.Equal("", w.StoredPartner);
        Assert.Equal(fresh.Tree.Leaves.Count(), w.Tree.Leaves.Count());
        Assert.Equal(fresh.Rules.Count, w.Rules.Count);
        // It begins no new trial.
        Assert.Equal(new YearMonth(2026, 10), w.FirstExports.Single().Month);
        // Nothing to keep the second time.
        w.Reset();
        Assert.Single(w.Snapshots);
    }

    [Fact]
    public void A_snapshot_the_app_made_goes_after_a_while_and_one_of_the_user_stays()
    {
        using var w = Alone(Tx(-10, "QUIBBLE"));
        w.TakeSnapshot();
        w.Reset();
        Assert.Equal(2, w.Snapshots.Count);
        _now = _now.AddDays(31);
        w.DeleteOldSnapshots();
        Assert.Equal(SnapshotReason.User, w.Snapshots.Single().Reason);
        w.Restore(w.Snapshots.Single().Id);
        Assert.Equal(["QUIBBLE"], Shops(w));
        w.DeleteSnapshot(w.Snapshots.Single().Id);
        Assert.Empty(w.Snapshots);
    }

    [Fact]
    public void A_snapshot_says_from_when_to_when_its_transactions_are()
    {
        using var w = Alone();
        Assert.Equal((0, null, null), Of(w.TakeSnapshot()));
        Add(w, Tx(-10, "QUIBBLE", date: new DateOnly(2026, 10, 30)), Tx(-20, "FROBNITZ", date: new DateOnly(2026, 8, 2)), Tx(-30, "WOMBLE", date: new DateOnly(2026, 9, 1)));
        _now = _now.AddMinutes(1);
        var taken = w.TakeSnapshot();
        Assert.Equal((3, new DateOnly(2026, 8, 2), new DateOnly(2026, 10, 30)), Of(taken));
        Assert.Equal(taken, w.Snapshots[0]);

        static (int, DateOnly?, DateOnly?) Of(Snapshot s) => (s.Transactions, s.First, s.Last);
    }

    [Fact]
    public void The_first_import_of_a_day_that_brings_something_keeps_what_there_was()
    {
        // Noon here, so that the hours below stay within a day wherever this runs.
        _now = new DateTimeOffset(new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Local));
        using var w = Alone();
        // Nothing to keep before the very first one.
        Import(1, 2);
        Assert.Empty(w.Snapshots);
        // The same again brings nothing.
        Import(1, 2);
        Assert.Empty(w.Snapshots);

        Import(1, 2, 3);
        _now = _now.AddHours(5);
        Import(4);
        var kept = w.Snapshots.Single();
        Assert.Equal((SnapshotReason.Import, 2, true), (kept.Reason, kept.Transactions, kept.IsAutomatic));

        _now = _now.AddHours(20);
        Import(5);
        Assert.Equal([4, 2], w.Snapshots.Select(s => s.Transactions));
        w.Restore(kept.Id);
        Assert.Equal(2, w.Rows.Count);

        // The one from before going back goes after a while. Of those before imports the latest six stay, however old they are.
        for (var day = 6; day < 14; day++)
        {
            _now = _now.AddDays(31);
            Import(day);
        }
        w.DeleteOldSnapshots();
        Assert.Equal(Enumerable.Repeat(SnapshotReason.Import, 6), w.Snapshots.Select(s => s.Reason));
        Assert.Equal([9, 8, 7, 6, 5, 4], w.Snapshots.Select(s => s.Transactions));
        _now = _now.AddDays(400);
        w.DeleteOldSnapshots();
        Assert.Equal(6, w.Snapshots.Count);

        void Import(params int[] days)
        {
            var path = Path.Combine(_folder, "statement.csv");
            File.WriteAllText(path, "\"Account\";\"Document No.\";\"Date\";\"Beneficiary's account\";\"Beneficiary's name\";\"Beneficiary's bank code\";\"Type\";\"(D/C)\";\"Amount\";\"Reference number\";\"Archive ID\";\"Description\";\"Fee\";\"Currency\";\"Personal code or register code\"\n" + string.Concat(days.Select(d =>
                $"\"EE000000000000000001\";\"{d}\";\"{d:00}.10.2026\";\"\";\"QUIBBLE\";\"\";\"MK\";\"D\";\"10,00\";\"\";\"20261000000000{d:00}\";\"QUIBBLE {d}\";\"0,00\";\"EUR\";\"\"\n")));
            Assert.Equal(ImportStatus.Imported, new StatementImporter(w).Import(path).Status);
        }
    }

    [Fact]
    public void Payments_that_were_left_out_are_kept_before_an_import_too()
    {
        using var w = Alone(Tx(-10, "QUIBBLE"));
        w.SetLeftOut(["QUIBBLE"], true);
        Assert.Empty(w.Rows);
        w.KeepBeforeImport();
        Assert.Single(w.Snapshots);
    }

    [Fact]
    public void It_says_that_something_was_kept_only_when_it_was()
    {
        using var w = Alone(Tx(-10, "QUIBBLE"));
        var snapshot = w.TakeSnapshot();
        Assert.True(w.HasAnythingToKeep);
        w.Reset();
        Assert.True(w.HasKeptWhatWas);
        Assert.False(w.HasAnythingToKeep);
        w.Restore(snapshot.Id);
        Assert.False(w.HasKeptWhatWas);
        w.Restore(snapshot.Id);
        Assert.True(w.HasKeptWhatWas);
    }

    [Fact]
    public void A_database_from_before_the_days_were_kept_opens()
    {
        var path = Path.Combine(_folder, "old.db");
        using (var w = new Workspace(new StateStore(path)))
        {
            Add(w, Tx(-10, "QUIBBLE"));
            w.TakeSnapshot();
        }
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var drop = db.CreateCommand();
            drop.CommandText = "DROP TABLE snapshot_dates";
            drop.ExecuteNonQuery();
        }
        using var again = new Workspace(new StateStore(path));
        var old = again.Snapshots.Single();
        Assert.Equal((1, null, null), (old.Transactions, old.First, old.Last));
        Assert.NotNull(again.TakeSnapshot().First);
        again.Restore(old.Id);
        Assert.Equal(["QUIBBLE"], Shops(again));
    }

    [Fact]
    public void Snapshots_survive_encrypting_the_database()
    {
        var folder = Path.Combine(_folder, "data");
        var file = new DataFile(Directory.CreateDirectory(folder).FullName);
        using var w = new Workspace(file.Open());
        Add(w, Tx(-10, "QUIBBLE"));
        w.SetNoteAndFiles(w.Rows[0].Id, null, [("receipt.txt", [1, 2, 3])], [], new DateOnly(2026, 11, 1));
        var taken = w.TakeSnapshot();
        file.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows);
        Assert.Equal((taken.First, taken.Last), (w.Snapshots.Single().First, w.Snapshots.Single().Last));
        w.Reset();
        w.Restore(w.Snapshots.Single(s => s.Reason == SnapshotReason.User).Id);
        Assert.Equal([1, 2, 3], w.ReadFile(w.FilesOf(w.Rows.Single().Id).Single().Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_reset_empties_every_device_also_one_that_was_away_with_changes_of_its_own(bool isEncrypted)
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        using var away = Pc();
        if (isEncrypted)
            Encrypt(a);
        Sync(a, b, away);
        if (isEncrypted)
        {
            Unlock(b);
            Unlock(away);
        }
        Sync(a, b, away, a, b, away);
        Assert.Equal(["QUIBBLE"], Shops(away));
        Add(away, Tx(-20, "UNSENT"));

        var told = new List<DataReplaced>();
        b.Replaced += told.Add;
        a.Reset();
        Add(a, Tx(-30, "REAL"));
        Sync(a, b);
        Assert.Equal([DataReplaced.ResetElsewhere], told);
        Assert.Equal(["REAL"], Shops(b));
        // Long after the old files are gone.
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddDays(1);
            Sync(a, b);
        }
        Assert.All(Files, f => Assert.Contains(".reset.", f, StringComparison.Ordinal));

        Assert.Null(Sync(away));
        Assert.Null(Sync(a, b, away));
        foreach (var w in new[] { a, b, away })
            Assert.Equal(["REAL"], Shops(w));
        // What it never sent isn't lost.
        var kept = away.Snapshots.Single();
        Assert.Equal((SnapshotReason.ResetElsewhere, 2), (kept.Reason, kept.Transactions));
        away.Restore(kept.Id);
        Sync(away, a, b);
        foreach (var w in new[] { a, b, away })
            Assert.Equal(["QUIBBLE", "UNSENT"], Shops(w));
    }

    [Fact]
    public void A_file_of_deleted_data_that_arrives_late_changes_nothing_and_is_removed()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        // B was offline: it writes to a folder that doesn't show the reset yet.
        Add(b, Tx(-20, "STALE"));
        var before = Files.ToHashSet();
        Sync(b);
        var late = Files.Except(before).Single();
        var text = File.ReadAllText(late);
        File.Delete(late);

        a.Reset();
        Sync(a);
        File.WriteAllText(late, text);
        Assert.Null(Sync(a));
        Assert.Empty(a.Rows);
        _now = _now.AddMinutes(11);
        Sync(a);
        Assert.False(File.Exists(late));
        Sync(b, a);
        Assert.Empty(b.Rows);
        Assert.Empty(a.Rows);
    }

    [Fact]
    public void Two_devices_that_reset_at_once_settle_on_the_same_data()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        a.Reset();
        Add(a, Tx(-1, "FROM A"));
        b.Reset();
        Add(b, Tx(-2, "FROM B"));
        Sync(a, b, a, b);
        Assert.Equal(Shops(a), Shops(b));
        Assert.Single(a.Rows);
    }

    [Fact]
    public void A_device_that_joins_adds_its_data_whatever_was_reset_before()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        a.Reset();
        Add(a, Tx(-20, "REAL"));
        Sync(a);
        using var joins = Pc(Tx(-30, "OWN"));
        Sync(joins, a);
        Assert.Equal(["OWN", "REAL"], Shops(a));
        Assert.Equal(["OWN", "REAL"], Shops(joins));
        Assert.Empty(joins.Snapshots);
    }

    [Fact]
    public void Nothing_joins_data_that_has_not_arrived_in_full()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        a.Reset();
        Add(a, Tx(-20, "REAL"));
        Sync(a);
        var later = Files.Single(f => f.Contains(".reset.", StringComparison.Ordinal));
        var text = File.ReadAllText(later);
        File.WriteAllText(later, "");
        using var joins = Pc(Tx(-30, "OWN"));
        var count = Files.Length;
        Assert.NotNull(Sync(joins));
        Assert.Equal(count, Files.Length);
        File.WriteAllText(later, text);
        Assert.Null(Sync(joins, a));
        Assert.Contains("OWN", Shops(a));
        Assert.Contains("OWN", Shops(joins));
    }

    [Fact]
    public void A_device_without_the_passphrase_follows_once_it_has_it()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        Encrypt(a);
        Sync(a, b);
        a.Reset();
        Sync(a, b);
        // It can't tell yet.
        Assert.Equal(["QUIBBLE"], Shops(b));
        Unlock(b);
        Sync(b, a);
        Assert.Empty(b.Rows);
        Assert.Empty(a.Rows);
    }

    [Fact]
    public void Somebody_without_the_key_can_not_delete_anything()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        var forged = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "device-forged")).FullName, "000001-abcd1234-000009.reset.abcd1234.jsonl");
        File.WriteAllText(forged, "{\"end\":0,\"edition\":\"000009.reset.abcd1234\"}\n");
        Sync(a, b);
        Assert.Equal(["QUIBBLE"], Shops(a));
        Assert.Equal(["QUIBBLE"], Shops(b));
        Assert.Empty(a.Snapshots);
    }

    [Fact]
    public void A_folder_that_was_emptied_is_asked_about_and_choosing_it_again_goes_on()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        a.Reset();
        Add(a, Tx(-20, "REAL"));
        Sync(a);
        foreach (var file in Files)
            File.Delete(file);
        using var fresh = Pc(Tx(-30, "NEW"));
        Sync(fresh);
        a.SetSetting("partner", "Anna");
        Assert.Contains("choose the same folder again", Sync(a), StringComparison.Ordinal);
        Sync(fresh);
        Assert.Equal(["NEW"], Shops(fresh));
        a.Sync.Connect(_folder);
        Assert.Null(Sync(a, fresh));
        Assert.Equal(["NEW", "REAL"], Shops(fresh));
        Assert.Equal(["NEW", "REAL"], Shops(a));
    }

    [Fact]
    public void A_folder_that_was_emptied_before_any_reset_is_asked_about_too()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Assert.Null(Sync(b, a, b));
        foreach (var file in Files)
            File.Delete(file);
        a.SetSetting("partner", "Anna");
        Assert.Contains("choose the same folder again", Sync(a), StringComparison.Ordinal);
        Assert.Empty(Files);
        a.Sync.Connect(_folder);
        Assert.Null(Sync(a, b));
        Assert.Equal("Anna", b.GetSetting("partner"));
        Assert.Equal(["QUIBBLE"], Shops(a));
    }

    [Fact]
    public void A_new_device_with_nothing_to_send_does_not_miss_any_files()
    {
        using var a = Pc();
        foreach (var file in Files)
            File.Delete(file);
        Assert.Null(Sync(a));
        Assert.Null(Sync(a));
    }

    [Fact]
    public void A_device_that_synced_before_the_app_knew_resets_is_emptied_too()
    {
        var store = new StateStore(":memory:", () => _now);
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = new Workspace(store);
        b.Sync.Connect(_folder);
        Sync(a, b, a);
        foreach (var name in (string[])["syncEdition", "syncEditionFolder", "syncEditionSent", "syncEditionAt"])
            store.SetMeta(name, null);
        a.Reset();
        Sync(a, b, a);
        Assert.Empty(b.Rows);
        Assert.Empty(a.Rows);
        Assert.Equal(1, b.Snapshots[0].Transactions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choosing_the_folder_again_after_an_update_still_follows_a_reset(bool isOffFirst)
    {
        var store = new StateStore(":memory:", () => _now);
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = new Workspace(store);
        b.Sync.Connect(_folder);
        Sync(a, b, a);
        foreach (var name in (string[])["syncEdition", "syncEditionFolder", "syncEditionSent", "syncEditionAt"])
            store.SetMeta(name, null);
        a.Reset();
        Sync(a);
        if (isOffFirst)
            b.Sync.Disconnect();
        b.Sync.Connect(_folder);
        Sync(b, a, b);
        Assert.Empty(a.Rows);
        Assert.Empty(b.Rows);
    }

    [Fact]
    public void A_device_that_was_in_another_folder_meanwhile_follows_a_reset()
    {
        var other = Directory.CreateTempSubdirectory("ft-snapshot-other").FullName;
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        using var c = Alone(Tx(-30, "ELSEWHERE"));
        c.Sync.Connect(other);
        Sync(a, b, a, c);
        // There its data joins, as in any folder that is new to it.
        b.Sync.Connect(other);
        Sync(b, c);
        Assert.Equal(["ELSEWHERE", "QUIBBLE"], Shops(c));
        a.Reset();
        Add(a, Tx(-20, "REAL"));
        Sync(a);
        b.Sync.Connect(_folder);
        Sync(b, a, b);
        Assert.Equal(["REAL"], Shops(a));
        Assert.Equal(["REAL"], Shops(b));
        Assert.Equal(2, b.Snapshots[0].Transactions);
        // And back there, where nothing was reset.
        b.Sync.Connect(other);
        Sync(b, c);
        Assert.Equal(["ELSEWHERE", "QUIBBLE", "REAL"], Shops(c));
        Directory.Delete(other, true);
    }

    [Fact]
    public void Sync_that_was_off_meanwhile_does_not_bring_the_old_data_back()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        b.Sync.Disconnect();
        a.Reset();
        Sync(a);
        b.Sync.Connect(_folder);
        Sync(b, a);
        Assert.Empty(a.Rows);
        Assert.Empty(b.Rows);
    }

    [Fact]
    public void A_reset_while_a_sync_runs_counts()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        Add(b, Tx(-20, "MORE"));
        Sync(b);
        var job = a.Sync.Prepare()!;
        job.Run();
        a.Reset();
        Assert.True(a.FinishSync(job).IsMore);
        Assert.Empty(a.Rows);
        Sync(a, b, a);
        Assert.Empty(a.Rows);
        Assert.Empty(b.Rows);
    }

    [Fact]
    public void A_restore_too_large_for_one_file_arrives_in_full()
    {
        using var a = Pc([.. Enumerable.Range(1, 60).Select(i => Tx(-i, $"SHOP {i}"))]);
        using var b = Pc();
        a.Sync.FileLimit = b.Sync.FileLimit = 2000;
        Sync(a, b, a);
        var snapshot = a.TakeSnapshot();
        a.Reset();
        Sync(a, b);
        Assert.Empty(b.Rows);
        a.Restore(snapshot.Id);
        Sync(a, b);
        Assert.Equal(60, b.Rows.Count);
    }

    /// <summary>Three devices that are on, off, reset, restored and encrypted in any order end up with the same, and with nothing from before the last reset that all know of.</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Any_order_ends_with_the_same_data_everywhere(int seed)
    {
        var random = new Random(seed);
        var made = 0;
        Workspace[] pcs = [Pc(Tx(-1, "FIRST")), Pc(), Pc()];
        string? passphrase = null;
        void Settle()
        {
            for (var i = 0; i < 6; i++)
            {
                _now = _now.AddMinutes(i < 3 ? 0 : 11);
                foreach (var w in pcs)
                {
                    Sync(w);
                    if (w.Sync.Locked is not null)
                    {
                        Unlock(w, passphrase!);
                        Sync(w);
                    }
                }
            }
        }
        try
        {
            Settle();
            for (var step = 0; step < 25; step++)
            {
                var w = pcs[random.Next(3)];
                _now = _now.AddMinutes(random.Next(8));
                switch (random.Next(12))
                {
                    case < 4: Add(w, Tx(-(++made + 1), $"SHOP {made}")); break;
                    case < 8: Sync(w); break;
                    case 8: w.Reset(); break;
                    case 9: w.TakeSnapshot(); break;
                    case 10 when w.Snapshots is { Count: > 0 } some: w.Restore(some[random.Next(some.Count)].Id); break;
                    case 11 when random.Next(3) == 0:
                        Settle();
                        Encrypt(w, passphrase = $"{Passphrase} {step}");
                        break;
                }
            }
            Settle();
            Assert.Equal(Shops(pcs[0]), Shops(pcs[1]));
            Assert.Equal(Shops(pcs[0]), Shops(pcs[2]));
            Assert.All(pcs, w => Assert.Null(Sync(w)));

            pcs[0].Reset();
            Add(pcs[1], Tx(-5000, "STALE"));
            Settle();
            Assert.All(pcs, w => Assert.Empty(w.Rows));
            Assert.Single(Files.Select(Edition.Of).Distinct());
        }
        finally
        {
            foreach (var w in pcs)
                w.Dispose();
        }
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(0, int.TryParse(Environment.GetEnvironmentVariable("SNAPSHOT_SEEDS"), out var count) ? count : 12)];
}
