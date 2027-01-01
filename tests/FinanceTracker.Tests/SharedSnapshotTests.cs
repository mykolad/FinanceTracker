using System.Text;
using FinanceTracker.Importing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Snapshots that every device with the same sync folder can go back to.</summary>
public sealed class SharedSnapshotTests : IDisposable
{
    private const string Passphrase = "correct horse battery";

    private readonly string _home = Directory.CreateTempSubdirectory("ft-shared").FullName;
    private readonly List<Workspace> _all = [];
    private DateTimeOffset _now = new(new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Local));

    private string Folder => Path.Combine(_home, "sync");
    private string[] SnapshotFiles => Directory.Exists(Path.Combine(Folder, "snapshots")) ? Directory.GetFiles(Path.Combine(Folder, "snapshots")) : [];

    public void Dispose()
    {
        foreach (var w in _all)
            w.Dispose();
        Directory.Delete(_home, true);
    }

    private static void Add(Workspace w, params string[] names) =>
        w.AddImport(new ImportRecord("i", "test.csv", "SEB", "", "2026-01-01", "2026-01-31", 1, 1, 0, []), names.Select(n => Tx(-10, n).WithId(n)));

    private static string Shops(Workspace w) => string.Join(" ", w.Rows.Select(r => r.Id).Order(StringComparer.Ordinal));

    private Workspace Pc(string? folder = null, bool isConnected = true, params string[] rows)
    {
        var w = new Workspace(new StateStore(":memory:", () => _now));
        if (rows.Length > 0)
            Add(w, rows);
        if (isConnected)
            w.Sync.Connect(folder ?? Folder);
        _all.Add(w);
        return w;
    }

    private string? Sync(params Workspace[] pcs)
    {
        string? waiting = null;
        foreach (var w in pcs)
        {
            for (var (isMore, i) = (true, 0); isMore; i++)
            {
                Assert.True(i < 50, "It never ends.");
                _now = _now.AddSeconds(1);
                var job = w.Sync.Prepare()!;
                job.Run();
                (waiting, isMore) = w.FinishSync(job) is var result ? (result.Waiting, result.IsMore) : default;
            }
        }
        return waiting;
    }

    private static void Unlock(Workspace w, string passphrase) => w.Sync.Unlock(w.Sync.Locked!, SyncEncryption.Open(w.Sync.Locked!, passphrase)!);

    [Fact]
    public void Another_device_sees_a_snapshot_and_goes_back_to_it()
    {
        var a = Pc(rows: ["QUIBBLE", "FROBNITZ"]);
        a.SetNoteAndFiles("QUIBBLE", "For the trip", [("receipt.txt", Encoding.UTF8.GetBytes("a receipt"))], [], new DateOnly(2026, 11, 1));
        var b = Pc();
        Sync(a, b);
        var taken = a.TakeSnapshot();
        Add(a, "LATER");
        Assert.Null(Sync(a, b));
        var seen = b.Snapshots.Single();
        Assert.Equal(taken with { Made = seen.Made, IsFromElsewhere = true }, seen);
        Assert.Equal(taken.Made.ToUnixTimeMilliseconds(), seen.Made.ToUnixTimeMilliseconds());
        Assert.True(b.IsSnapshotThere(seen));
        Assert.Single(SnapshotFiles);

        Assert.True(b.Restore(seen.Id));
        Assert.Null(Sync(b, a));
        foreach (var w in new[] { a, b })
        {
            Assert.Equal("FROBNITZ QUIBBLE", Shops(w));
            Assert.Equal("For the trip", w.NoteOf("QUIBBLE"));
            Assert.Equal("a receipt", Encoding.UTF8.GetString(w.ReadFile(w.FilesOf("QUIBBLE").Single().Id)!));
            // It is still there, and each has its own of what there was.
            Assert.Contains(w.Snapshots, s => s.Id == taken.Id);
            Assert.Equal(2, w.Snapshots.Count);
        }
        Assert.Equal(SnapshotReason.Restore, b.Snapshots[0].Reason);
        Assert.Equal(SnapshotReason.RestoreElsewhere, a.Snapshots[0].Reason);
    }

    [Fact]
    public void Nothing_of_the_file_can_be_read_and_half_of_it_is_not_used()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        a.SetNoteAndFiles("QUIBBLE", null, [("receipt.txt", Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 7919 >> 5)).ToArray())], [], new DateOnly(2026, 11, 1));
        a.TakeSnapshot();
        var b = Pc();
        Sync(a, b);
        var file = SnapshotFiles.Single();
        var whole = File.ReadAllBytes(file);
        Assert.DoesNotContain("QUIBBLE", Encoding.Latin1.GetString(whole));
        Add(b, "LATER");
        var id = b.Snapshots.Single().Id;
        foreach (var broken in new[] { whole[..^1], whole[..(whole.Length / 2)], whole[..10], [], [.. whole[..^40], (byte)(whole[^40] ^ 1), .. whole[^39..]] })
        {
            File.WriteAllBytes(file, broken);
            Assert.False(b.Restore(id));
            Assert.Equal("LATER QUIBBLE", Shops(b));
        }
        File.Delete(file);
        Assert.False(b.IsSnapshotThere(b.Snapshots.Single()));
        Assert.False(b.Restore(id));
        // The one that took it has it still, and puts it there again.
        Sync(a);
        Assert.True(b.Restore(id));
        Assert.Equal("QUIBBLE", Shops(b));
        Assert.Equal(3_000_000, b.ReadFile(b.FilesOf("QUIBBLE").Single().Id)!.Length);
    }

    [Fact]
    public void A_new_passphrase_changes_nothing_about_them()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        a.TakeSnapshot();
        Sync(a, b);
        foreach (var passphrase in new[] { Passphrase, "another " + Passphrase })
        {
            var (seal, key) = SyncEncryption.Create(passphrase, a.Sync.NextNumber());
            Assert.True(a.Sync.Encrypt(seal, key));
            Sync(a, b);
            Unlock(b, passphrase);
            Sync(b, a);
        }
        _now = _now.AddMinutes(11);
        Sync(a, b);
        // Nothing readable names the key to it any more.
        Assert.All(Directory.GetFiles(Folder, "*.jsonl", SearchOption.AllDirectories), f => Assert.NotNull(SyncEncryption.HeadOf(File.ReadLines(f).First())));
        var late = Pc();
        Sync(late);
        Assert.Empty(late.Snapshots);
        Unlock(late, "another " + Passphrase);
        Sync(late);
        Add(late, "LATER");
        Assert.True(late.Restore(late.Snapshots.Single().Id));
        Assert.Equal("QUIBBLE", Shops(late));
    }

    [Fact]
    public void Deleted_on_one_device_it_goes_on_all()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        var (first, second) = (a.TakeSnapshot(), a.TakeSnapshot());
        Sync(a, b);
        b.DeleteSnapshot(first.Id);
        Assert.Equal([second.Id], b.Snapshots.Select(s => s.Id));
        Sync(b, a);
        Assert.Equal([second.Id], a.Snapshots.Select(s => s.Id));
        Assert.Single(SnapshotFiles);
        Sync(a, b);
        Assert.Single(SnapshotFiles);
    }

    [Fact]
    public void Without_sync_they_stay_here_and_go_along_later()
    {
        var a = Pc(isConnected: false, rows: ["QUIBBLE"]);
        a.TakeSnapshot();
        Assert.False(a.Snapshots.Single().IsFromElsewhere);
        Assert.True(a.IsSnapshotThere(a.Snapshots.Single()));
        a.Sync.Connect(Folder);
        var b = Pc();
        Sync(a, b);
        Assert.Single(b.Snapshots);
        // Another folder gets those that are here.
        a.Sync.Connect(Path.Combine(_home, "other"));
        Sync(a);
        Assert.Single(Directory.GetFiles(Path.Combine(_home, "other", "snapshots")));
        // And without sync what another device took can't be fetched, and doesn't crash.
        b.Sync.Disconnect();
        Assert.False(b.Restore(b.Snapshots.Single().Id));
        Assert.Equal("QUIBBLE", Shops(b));
    }

    [Fact]
    public void Those_before_an_import_count_for_all_devices_together()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        Sync(a, b);
        for (var i = 0; i < 5; i++)
        {
            foreach (var w in new[] { a, b })
            {
                _now = _now.AddDays(3);
                w.KeepBeforeImport();
                Add(w, $"SHOP {i}");
                Sync(w);
            }
        }
        Sync(a, b);
        Sync(a, b);
        foreach (var w in new[] { a, b })
        {
            Assert.Equal(6, w.Snapshots.Count);
            Assert.Equal(3, w.Snapshots.Count(s => s.IsFromElsewhere));
        }
        Assert.Equal(a.Snapshots.Select(s => s.Id), b.Snapshots.Select(s => s.Id));
        Assert.Equal(6, SnapshotFiles.Length);
    }

    [Fact]
    public void A_reset_keeps_them_and_what_each_device_had_stays_there()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        var taken = a.TakeSnapshot();
        Sync(a, b);
        Add(b, "NOT SENT");
        a.Reset();
        Sync(a, b);
        Sync(a, b);
        Assert.Equal([SnapshotReason.ResetElsewhere, SnapshotReason.User], b.Snapshots.Select(s => s.Reason));
        Assert.Equal([SnapshotReason.Reset, SnapshotReason.User], a.Snapshots.Select(s => s.Reason));
        Assert.Single(SnapshotFiles);
        // Somebody new after it sees the shared one too.
        var late = Pc();
        Sync(late);
        Assert.Equal(taken.Id, late.Snapshots.Single().Id);
        Assert.True(late.Restore(taken.Id));
        Sync(late, a, b);
        Assert.All([a, b, late], w => Assert.Equal("QUIBBLE", Shops(w)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_reset_with_all_snapshots_leaves_none_anywhere(bool isMarkerLate)
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        var c = Pc();
        a.TakeSnapshot();
        Sync(a, b, c);
        b.TakeSnapshot();
        Sync(b, a);
        // One that no other device has heard of yet.
        b.TakeSnapshot();
        Add(b, "NOT SENT");
        _now = _now.AddMinutes(1);
        a.Reset(withSnapshots: true);
        Assert.Empty(a.Snapshots);
        Assert.Empty(a.Rows);
        Sync(a);
        var late = Directory.GetFiles(Path.Combine(Folder, a.Sync.OwnName), "*.reset.*").ToDictionary(f => f, File.ReadAllBytes);
        if (isMarkerLate)
        {
            // What the second device hears first comes from a third one.
            Add(c, "AFTER");
            Sync(c);
            Add(c, "AFTER 2");
            Sync(c);
            foreach (var file in late.Keys)
                File.Delete(file);
            Sync(b);
            foreach (var (file, bytes) in late)
                File.WriteAllBytes(file, bytes);
        }
        for (var i = 0; i < 3; i++)
            Sync(a, b, c);
        Assert.All([a, b, c], w => Assert.Empty(w.Snapshots));
        Assert.All([a, b, c], w => Assert.DoesNotContain("QUIBBLE", Shops(w)));
        Assert.Empty(SnapshotFiles);
        // One that is taken after it stays, on all.
        Add(b, "NEW");
        b.TakeSnapshot();
        for (var i = 0; i < 2; i++)
            Sync(a, b, c);
        Assert.All([a, b, c], w => Assert.Single(w.Snapshots));
        var joined = Pc(rows: ["JOINS"]);
        joined.TakeSnapshot();
        for (var i = 0; i < 2; i++)
            Sync(joined, a, b, c);
        Assert.All([a, b, c, joined], w => Assert.Equal(2, w.Snapshots.Count));
    }

    [Fact]
    public void That_all_were_deleted_counts_also_when_it_arrives_after_another_reset()
    {
        var (a, b, c) = (Pc(rows: ["QUIBBLE"]), Pc(), Pc());
        Sync(a, b, c);
        // Nobody else has heard of it.
        b.TakeSnapshot();
        _now = _now.AddMinutes(1);
        a.Reset(withSnapshots: true);
        Sync(a, c);
        Add(c, "AFTER");
        Sync(c);
        // What the first device wrote is late, so the second one only sees what a third one says of the new data, and then of the data after it.
        var late = Directory.GetFiles(Path.Combine(Folder, a.Sync.OwnName), "*.reset.*").ToDictionary(f => f, File.ReadAllBytes);
        foreach (var file in late.Keys)
            File.Delete(file);
        Sync(b);
        Assert.Equal("AFTER", Shops(b));
        _now = _now.AddMinutes(1);
        c.Restore(c.TakeSnapshot().Id);
        Sync(c, b);
        foreach (var (file, bytes) in late)
            File.WriteAllBytes(file, bytes);
        for (var i = 0; i < 3; i++)
            Sync(a, b, c);
        Assert.DoesNotContain(b.Snapshots, s => s.Made < _now.AddMinutes(-2));
        Assert.All([a, b, c], w => Assert.Single(w.Snapshots, s => s.Reason == SnapshotReason.User));
    }

    [Fact]
    public void One_that_the_device_with_the_reset_never_heard_of_goes_too_when_its_own_device_stays_away()
    {
        var (a, b, c) = (Pc(rows: ["QUIBBLE"]), Pc(), Pc());
        Sync(a, b, c);
        c.TakeSnapshot();
        Sync(c, b);
        _now = _now.AddMinutes(1);
        a.Reset(withSnapshots: true);
        Sync(a);
        // The new data has one of its own before this device hears of any of it.
        Add(a, "NEW");
        var taken = a.TakeSnapshot();
        Sync(a, b, a);
        Assert.All([a, b], w => Assert.Equal([taken.Id], w.Snapshots.Select(s => s.Id)));
        var late = Pc();
        Sync(late);
        Assert.Equal([taken.Id], late.Snapshots.Select(s => s.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void That_all_were_deleted_arrives_late_and_the_folder_was_left_meanwhile(bool isSecondResetWithAnEarlierClock)
    {
        var (a, b, c) = (Pc(rows: ["QUIBBLE"]), Pc(), Pc());
        Sync(a, b, c);
        b.TakeSnapshot();
        _now = _now.AddMinutes(1);
        a.Reset(withSnapshots: true);
        Sync(a, c);
        Add(c, "AFTER");
        Sync(c);
        var late = Directory.GetFiles(Path.Combine(Folder, a.Sync.OwnName), "*.reset.*").ToDictionary(f => f, File.ReadAllBytes);
        foreach (var file in late.Keys)
            File.Delete(file);
        Sync(b);
        if (!isSecondResetWithAnEarlierClock)
        {
            b.Sync.Connect(Path.Combine(_home, "other"));
            Sync(b);
            b.Sync.Connect(Folder);
        }
        foreach (var (file, bytes) in late)
            File.WriteAllBytes(file, bytes);
        if (isSecondResetWithAnEarlierClock)
        {
            // Taken of the data between the two resets. The one that resets again sees that there was one, and no more.
            a.TakeSnapshot();
            _now = _now.AddHours(-1);
            var d = Pc();
            d.Reset(withSnapshots: true);
            Sync(d);
            _now = _now.AddHours(1);
            Sync(d);
        }
        for (var i = 0; i < 3; i++)
            Sync(a, b, c);
        Assert.All([a, b, c], w => Assert.DoesNotContain(w.Snapshots, s => s.Reason == SnapshotReason.User));
    }

    [Fact]
    public void One_that_was_deleted_elsewhere_is_gone_also_when_the_app_was_stopped_before_it_was_removed()
    {
        var store = new StateStore(":memory:", () => _now);
        var a = new Workspace(store);
        _all.Add(a);
        Add(a, "QUIBBLE");
        a.Sync.Connect(Folder);
        var b = Pc();
        var id = a.TakeSnapshot().Id;
        Sync(a, b);
        b.DeleteSnapshot(id);
        Sync(b);
        // The store takes it in, and nothing after that happens.
        a.Sync.Sync();
        var again = new Workspace(store);
        Assert.Empty(again.Snapshots);
        Assert.False(again.Restore(id));
        again.DeleteOldSnapshots();
        Assert.Empty(store.Snapshots());
    }

    [Fact]
    public void That_all_were_deleted_says_nothing_about_another_folder()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var b = Pc();
        Sync(a, b);
        for (var i = 0; i < 3; i++)
        {
            a.Reset(withSnapshots: true);
            Sync(a, b);
        }
        var other = Path.Combine(_home, "other");
        foreach (var w in new[] { a, b })
        {
            w.Sync.Connect(other);
            Sync(w);
        }
        Add(b, "NEW");
        b.TakeSnapshot();
        Sync(b, a);
        _now = _now.AddMinutes(1);
        a.Reset();
        Sync(a, b, a);
        // The one of the user, and what the second device had.
        Assert.Contains(b.Snapshots, s => s.Reason == SnapshotReason.User);
        Assert.Contains(b.Snapshots, s => s.Reason == SnapshotReason.ResetElsewhere);
        Assert.Contains(a.Snapshots, s => s.Reason == SnapshotReason.User);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_that_was_deleted_since_it_was_chosen_is_not_gone_back_to(bool isFromElsewhere)
    {
        var (a, b) = (Pc(rows: ["QUIBBLE"]), Pc());
        var id = a.TakeSnapshot().Id;
        Sync(a, b);
        Add(a, "LATER");
        Sync(a, b);
        var (w, by) = isFromElsewhere ? (b, a) : (a, b);
        var fetch = w.Fetch(id);
        fetch.Run();
        Assert.True(fetch.IsReady);
        by.DeleteSnapshot(id);
        Sync(by, w);
        Assert.False(w.Restore(fetch));
        Assert.Equal("LATER QUIBBLE", Shops(w));
    }

    [Fact]
    public void Without_sync_a_reset_can_take_them_too()
    {
        var a = Pc(isConnected: false, rows: ["QUIBBLE"]);
        a.TakeSnapshot();
        a.Reset(withSnapshots: true);
        Assert.Empty(a.Snapshots);
        Assert.False(a.HasKeptWhatWas);
        Assert.Empty(a.Rows);
    }

    [Fact]
    public void Going_back_keeps_what_was_taken_since_and_a_deleted_one_stays_deleted()
    {
        var a = Pc(rows: ["QUIBBLE"]);
        var first = a.TakeSnapshot();
        Add(a, "LATER");
        _now = _now.AddMinutes(1);
        var second = a.TakeSnapshot();
        var third = a.TakeSnapshot();
        a.DeleteSnapshot(third.Id);
        a.Restore(first.Id);
        Assert.Contains(a.Snapshots, s => s.Id == second.Id);
        Assert.DoesNotContain(a.Snapshots, s => s.Id == third.Id);
        var b = Pc();
        Sync(a, b);
        Assert.Equal([second.Id, first.Id], b.Snapshots.Select(s => s.Id));
        Assert.Equal(2, SnapshotFiles.Length);
        b.Restore(second.Id);
        Sync(b, a);
        Assert.Equal("LATER QUIBBLE", Shops(a));
    }

    /// <summary>Devices behind a slow cloud take, delete and go back to snapshots, and reset. In the end all have the same data and the same snapshots, and each can be read by everybody.</summary>
    [Theory]
    [MemberData(nameof(CombineFilesTests.Seeds), MemberType = typeof(CombineFilesTests))]
    public void Any_order_ends_with_the_same_snapshots_everywhere(int seed)
    {
        var random = new Random(seed);
        var cloud = new CombineFilesTests.Cloud(_home, 3);
        var pcs = Enumerable.Range(0, 3).Select(i => Pc(cloud.Of(i))).ToArray();
        foreach (var w in pcs)
            w.Sync.CombineFrom = 4;
        // What was in each when it was taken.
        var was = new Dictionary<string, string>();
        void Settle()
        {
            for (var i = 0; i < 7; i++)
            {
                _now = _now.AddMinutes(i < 4 ? 1 : 11);
                foreach (var w in pcs)
                {
                    cloud.DeliverAll();
                    Sync(w);
                }
            }
            cloud.DeliverAll();
        }
        for (var step = 0; step < 150; step++)
        {
            var w = pcs[random.Next(3)];
            _now = _now.AddMinutes(random.Next(random.Next(15) == 0 ? 3000 : 5)).AddSeconds(1);
            switch (random.Next(22))
            {
                case < 4: Add(w, $"SHOP {step}"); break;
                case < 6: was[w.TakeSnapshot().Id] = Shops(w); break;
                case 6:
                    var before = w.Snapshots.Select(s => s.Id).ToHashSet();
                    w.KeepBeforeImport();
                    foreach (var s in w.Snapshots.Where(s => !before.Contains(s.Id)))
                        was[s.Id] = Shops(w);
                    break;
                case 7 when w.Snapshots is { Count: > 0 } some: w.DeleteSnapshot(some[random.Next(some.Count)].Id); break;
                case 8 when w.Snapshots is { Count: > 0 } some && some[random.Next(some.Count)] is var one:
                    var now = Shops(w);
                    Assert.Equal(w.Restore(one.Id) ? was.GetValueOrDefault(one.Id, Shops(w)) : now, Shops(w));
                    break;
                case 9 when random.Next(3) == 0: w.Reset(withSnapshots: random.Next(2) == 0); break;
                case < 17: Sync(w); break;
                default: cloud.Deliver(random); break;
            }
        }
        Settle();
        _now = _now.AddHours(25);
        Settle();
        static string Shared(Workspace w) => string.Join(" ", w.Snapshots.Where(s => SharedSnapshot.IsShared(s.Reason)).Select(s => s.Id));
        Assert.All(pcs, w => Assert.Equal(Shops(pcs[0]), Shops(w)));
        Assert.All(pcs, w => Assert.Equal(Shared(pcs[0]), Shared(w)));
        var late = Pc(cloud.Of(3));
        cloud.DeliverAll();
        Assert.Null(Sync(late));
        Assert.Equal(Shared(pcs[0]), Shared(late));
        foreach (var s in late.Snapshots)
        {
            Assert.True(late.Restore(s.Id));
            Assert.Equal(was[s.Id], Shops(late));
        }
        var files = Path.Combine(cloud.Of(3), "snapshots");
        Assert.Equal(pcs[0].Snapshots.Count(s => SharedSnapshot.IsShared(s.Reason)), Directory.Exists(files) ? Directory.GetFiles(files).Length : 0);

        pcs = [.. pcs, late];
        Settle();
        pcs[1].Reset(withSnapshots: true);
        pcs[2].TakeSnapshot();
        Settle();
        Assert.All(pcs, w => Assert.Empty(w.Snapshots));
        Assert.All(pcs, w => Assert.Empty(w.Rows));
        Assert.Empty(Directory.GetFiles(Path.Combine(_home), "*.snapshot", SearchOption.AllDirectories));
    }
}
