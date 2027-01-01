using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>A device writes what is in its many small sync files in one, and removes them later.</summary>
public sealed class CombineFilesTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("ft-combine").FullName;
    private readonly List<Workspace> _all = [];
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-11-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private string Folder => Path.Combine(_home, "sync");

    public void Dispose()
    {
        foreach (var w in _all)
            w.Dispose();
        Directory.Delete(_home, true);
    }

    private static void Add(Workspace w, string name) =>
        w.AddImport(new ImportRecord("i", "test.csv", "SEB", "", "2026-01-01", "2026-01-31", 1, 1, 0, []), [Tx(-10, name).WithId(name)]);

    /// <param name="device">For two PCs with a copy of one database, which use the same subfolder.</param>
    private Workspace Pc(string? folder = null, string? device = null, int from = 4, bool isConnected = true)
    {
        var path = device is null ? ":memory:" : Path.Combine(_home, Guid.NewGuid().ToString("N") + ".db");
        if (device is not null)
        {
            using var store = new StateStore(path);
            store.SetMeta("device", device);
        }
        var w = new Workspace(new StateStore(path, () => _now));
        w.Sync.CombineFrom = from;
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
                Assert.True(i < 200, "It never ends.");
                _now = _now.AddSeconds(1);
                var job = w.Sync.Prepare()!;
                job.Run();
                (waiting, isMore) = w.FinishSync(job) is var result ? (result.Waiting, result.IsMore) : default;
            }
        }
        return waiting;
    }

    private void Work(Workspace w, int times, string name = "SHOP")
    {
        for (var i = 0; i < times; i++)
        {
            Add(w, $"{name} {i}");
            Sync(w);
        }
    }

    private string[] Files(Workspace w) => Directory.GetFiles(Path.Combine(w.Sync.Path!, w.Sync.OwnName), "*.jsonl").Order(StringComparer.Ordinal).ToArray();

    private static string All(Workspace w) => string.Join(",", w.Rows.Select(r => $"{r.Id} {r.CategoryId}").Order(StringComparer.Ordinal)) + " " + w.StoredPartner;

    private void ADayLater() => _now = _now.AddHours(25);

    private Workspace Combined(int files = 4)
    {
        var a = Pc();
        Work(a, files);
        Assert.Equal(files, Files(a).Length);
        // Only files that an earlier sync wrote.
        Sync(a);
        Assert.Equal(files + 1, Files(a).Length);
        return a;
    }

    [Fact]
    public void Small_files_become_one_and_go_a_day_later()
    {
        var a = Combined();
        var b = Pc();
        Assert.Null(Sync(b));
        Assert.Equal(All(a), All(b));
        var one = Files(a)[^1];
        _now = _now.AddHours(20);
        Sync(a);
        Assert.Equal(5, Files(a).Length);
        ADayLater();
        Sync(a);
        Assert.Equal([one], Files(a));
        Assert.Null(Sync(a, b));
        // Somebody new needs nothing else.
        var late = Pc();
        Assert.Null(Sync(late));
        Assert.Equal(All(a), All(late));
        // And it goes on, with the one among them.
        Work(a, 3, "LATER");
        Sync(a);
        ADayLater();
        Sync(a, b, late);
        Assert.Single(Files(a));
        Assert.Equal(7, late.Rows.Count);
        Assert.Equal(All(a), All(b));
        // Nothing to do, nothing written.
        Sync(a, b);
        Assert.Single(Files(a));
    }

    [Fact]
    public void Who_has_the_small_ones_finds_nothing_new_in_it()
    {
        var a = Pc();
        var b = Pc();
        Work(a, 4);
        Sync(b);
        Sync(a);
        var changes = 0;
        b.Changed += (_, _) => changes++;
        var job = b.Sync.Prepare()!;
        job.Run();
        Assert.Empty(b.FinishSync(job).Received);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_newer_choice_from_another_device_still_wins()
    {
        var a = Pc();
        Work(a, 2);
        a.SetCategory(["SHOP 0"], TestWorkspace.Takeaway);
        Sync(a);
        var b = Pc();
        Sync(b);
        _now = _now.AddMinutes(1);
        b.SetCategory(["SHOP 0"], TestWorkspace.Restaurant);
        // Only now is the older one written once more.
        Add(a, "LAST");
        Sync(a);
        Sync(a);
        ADayLater();
        Sync(a);
        Assert.Single(Files(a));
        Sync(b, a);
        var late = Pc();
        Sync(late);
        Assert.All([a, b, late], w => Assert.Equal(TestWorkspace.Restaurant, w.Rows.Single(r => r.Id == "SHOP 0").CategoryId));
    }

    [Fact]
    public void A_large_file_stays_as_it_is()
    {
        var a = Pc();
        a.Sync.FileLimit = 20_000;
        Work(a, 1);
        a.SetNoteAndFiles("SHOP 0", null, [("receipt.txt", new byte[30_000])], [], new DateOnly(2026, 11, 1));
        Sync(a);
        var large = Files(a).Single(f => File.ReadAllText(f).Contains("\"kind\":\"content\""));
        Work(a, 4, "OTHER");
        var before = Files(a).Length;
        Sync(a);
        ADayLater();
        Sync(a);
        Assert.Contains(large, Files(a));
        Assert.InRange(Files(a).Length, 2, before - 3);
        var late = Pc();
        Sync(late);
        Assert.Equal(30_000, late.ReadFile(late.FilesOf("SHOP 0").Single().Id)!.Length);
    }

    [Theory]
    [InlineData("gone", false)]
    [InlineData("cut short", false)]
    [InlineData("gone", true)]
    [InlineData("cut short", true)]
    public void Without_the_one_that_replaces_them_nothing_is_lost(string what, bool areSomeGone)
    {
        var a = Combined();
        var one = Files(a)[^1];
        if (areSomeGone)
            File.Delete(Files(a)[0]);
        if (what == "gone")
            File.Delete(one);
        else
            File.WriteAllText(one, File.ReadAllText(one)[..^30]);
        ADayLater();
        Sync(a);
        if (!areSomeGone)
            Assert.True(Files(a).Length >= 4);
        // It is tried again, and what comes of it is complete.
        ADayLater();
        Sync(a);
        ADayLater();
        Sync(a);
        var late = Pc();
        // Nor does anybody wait for the rest of it.
        Assert.Null(Sync(late));
        Assert.Equal(All(a), All(late));
        Assert.Equal(4, late.Rows.Count);
    }

    [Fact]
    public void Nothing_is_lost_when_one_of_them_is_cut_short_as_well()
    {
        var a = Combined();
        foreach (var file in new[] { Files(a)[^1], Files(a)[1] })
            File.WriteAllText(file, File.ReadAllText(file)[..^30]);
        for (var i = 0; i < 4; i++)
        {
            ADayLater();
            Sync(a);
        }
        var late = Pc();
        Sync(late);
        Assert.Equal(All(a), All(late));
        Assert.Equal(4, late.Rows.Count);
    }

    [Fact]
    public void What_was_added_to_a_file_after_it_was_read_is_taken_in_when_it_is_combined()
    {
        var a = Pc(from: 100);
        Work(a, 4);
        var b = Pc();
        Sync(b);
        b.SetCategory(["SHOP 0"], TestWorkspace.Restaurant);
        Sync(b);
        // What the other one wrote is in one of this PC's own files now.
        var (from, to) = (Files(b)[^1], Files(a)[^1]);
        string[] lines = [.. File.ReadAllLines(to)[..^1], .. File.ReadAllLines(from)[..^1]];
        File.WriteAllLines(to, [.. lines, $"{{\"end\":{lines.Length}}}"]);
        File.Delete(from);
        a.Sync.CombineFrom = 4;
        Sync(a);
        Assert.NotNull(a.Sync.Combined);
        Assert.Equal(TestWorkspace.Restaurant, a.Rows.Single(r => r.Id == "SHOP 0").CategoryId);
    }

    [Fact]
    public void Files_that_are_too_much_for_one_are_combined_a_part_at_a_time()
    {
        var a = Pc(from: 100);
        for (var i = 0; i < 13; i++)
        {
            Add(a, $"SHOP {i} {new string('X', 1000)}");
            Sync(a);
        }
        // Three or so fit in one.
        (a.Sync.FileLimit, a.Sync.CombineFrom) = (12_000, 12);
        var before = Files(a).Length;
        Sync(a);
        Assert.Equal(before + 1, Files(a).Length);
        ADayLater();
        Sync(a);
        Assert.InRange(Files(a).Length, 1, before - 1);
    }

    [Fact]
    public void An_encrypted_file_counts_with_the_size_it_has_when_read()
    {
        var a = Pc(from: 100);
        var (seal, key) = SyncEncryption.Create("correct horse battery", a.Sync.NextNumber());
        Assert.True(a.Sync.Encrypt(seal, key));
        Sync(a);
        // So that the switch is over, as nothing is combined before.
        ADayLater();
        Sync(a);
        for (var i = 0; i < 13; i++)
        {
            Add(a, $"SHOP {i} {new string('X', 20_000)}");
            Sync(a);
        }
        // Hardly anything in the folder, as it is compressed, and each too much all the same.
        var before = Files(a);
        Assert.True(before.Count(f => new FileInfo(f).Length < 15_000) >= 13);
        (a.Sync.FileLimit, a.Sync.CombineFrom) = (30_000, 12);
        Sync(a);
        Assert.Equal(before, Files(a));
        // They aren't read again for it at the next sync.
        Assert.True(a.Sync.TooLarge.Count >= 13);
        a.Sync.TooLarge.Clear();
        // A few fit in this.
        a.Sync.FileLimit = 140_000;
        Sync(a);
        Assert.Equal(before.Length + 1, Files(a).Length);
        Assert.InRange(a.Sync.Combined!.Old.Count, 2, 11);
    }

    [Fact]
    public void What_was_in_a_receipt_is_kept_also_where_it_was_emptied()
    {
        var a = Combined();
        var b = Pc();
        Sync(b);
        // An old file that has it, while the new one only says that it was emptied.
        var content = new Entry(StateStore.Content, "f", "data");
        string Text(params Change[] changes) => string.Concat(changes.Select(c => System.Text.Json.JsonSerializer.Serialize(c, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) + "\n")) + $"{{\"end\":{changes.Length}}}\n";
        var one = Files(a)[^1];
        var lines = File.ReadAllLines(one);
        var emptied = Text(new Change(content.Kind, content.Id, content.Field, null, "001000000000009-00000-x")).Split('\n')[0];
        File.WriteAllLines(one, [.. lines[..^1], emptied, $"{{\"end\":{lines.Length}}}"]);
        File.WriteAllText(Files(a)[1], Text(new Change(content.Kind, content.Id, content.Field, "\"AQID\"", "001000000000001-00000-x")));
        ADayLater();
        Sync(a);
        Assert.Equal(2, Files(a).Length);
    }

    [Fact]
    public void One_that_says_more_than_the_new_file_stays()
    {
        var a = Combined();
        var b = Pc();
        Work(b, 1, "ELSEWHERE");
        // Something in it that the new one doesn't have, as after OneDrive mixed up two files.
        File.Copy(Files(b)[0], Files(a)[1], overwrite: true);
        ADayLater();
        Sync(a);
        Assert.Equal(2, Files(a).Length);
    }

    [Fact]
    public void A_new_passphrase_in_the_middle_of_it()
    {
        var a = Combined();
        var b = Pc();
        Sync(b);
        var (seal, key) = SyncEncryption.Create("correct horse battery", a.Sync.NextNumber());
        Assert.True(a.Sync.Encrypt(seal, key));
        Sync(a, b);
        b.Sync.Unlock(b.Sync.Locked!, SyncEncryption.Open(b.Sync.Locked!, "correct horse battery")!);
        Sync(b, a);
        _now = _now.AddMinutes(11);
        Sync(a, b);
        Assert.All(Files(a), f => Assert.NotNull(SyncEncryption.HeadOf(File.ReadLines(f).First())));
        // And it is combined under the new key, also later on, when an old file comes back.
        Work(a, 5, "LATER");
        Sync(a);
        ADayLater();
        Sync(a);
        Assert.InRange(Files(a).Length, 1, 3);
        Assert.All(Files(a), f => Assert.NotNull(SyncEncryption.HeadOf(File.ReadLines(f).First())));
        var count = Files(a).Length;
        Assert.Null(Sync(b, a));
        Assert.Equal(count, Files(a).Length);
        Assert.Equal(All(a), All(b));
        Assert.Equal(9, b.Rows.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reset_or_a_snapshot_in_the_middle_of_it(bool isReset)
    {
        var a = Pc();
        Work(a, 2);
        var snapshot = a.TakeSnapshot();
        Work(a, 2, "LATER");
        var b = Pc();
        Sync(b, a);
        Assert.Equal(5, Files(a).Length);
        if (isReset)
            a.Reset();
        else
            a.Restore(snapshot.Id);
        Sync(a, b);
        ADayLater();
        Sync(a, b);
        Assert.Equal(isReset ? 0 : 2, b.Rows.Count);
        Work(a, 5, "AFTER");
        Sync(a);
        ADayLater();
        Sync(a, b);
        var late = Pc();
        Assert.Null(Sync(late));
        Assert.Equal(All(a), All(late));
        Assert.Equal(All(a), All(b));
        Assert.Equal(isReset ? 5 : 7, late.Rows.Count);
        Assert.Single(Directory.GetFiles(Folder, "*.jsonl", SearchOption.AllDirectories).Select(Edition.Of).Distinct());
    }

    [Fact]
    public void A_reset_while_it_is_at_work()
    {
        var a = Pc();
        Work(a, 4);
        var job = a.Sync.Prepare()!;
        job.Run();
        a.Reset();
        a.FinishSync(job);
        Sync(a);
        ADayLater();
        Sync(a);
        var late = Pc();
        Sync(late);
        Assert.Empty(late.Rows);
        Assert.Single(Files(a));
    }

    [Fact]
    public void Stopped_before_it_was_noted_it_is_done_again()
    {
        var a = Pc();
        Work(a, 4);
        // The file is there and the app knows nothing of it.
        a.Sync.Prepare()!.Run();
        Assert.Equal(5, Files(a).Length);
        Sync(a);
        ADayLater();
        Sync(a);
        ADayLater();
        Sync(a);
        ADayLater();
        Sync(a);
        var late = Pc();
        Sync(late);
        Assert.Equal(All(a), All(late));
        Assert.InRange(Files(a).Length, 1, 3);
    }

    [Fact]
    public void What_is_written_says_the_same_as_the_small_files_in_any_order()
    {
        var random = new Random(3);
        var changes = Enumerable.Range(0, 400).Select(i => new Change(random.Next(3) == 0 ? StateStore.Content : random.Next(2) == 0 ? "assign" : "file", $"{random.Next(12)}", random.Next(2) == 0 ? "doc" : "data",
            random.Next(4) == 0 ? null : $"{i}", $"{1000 + i:D15}-00000-pc{random.Next(3)}")).ToList();
        var merged = SyncJob.Merge(changes.OrderBy(_ => random.Next()));
        Assert.Equal(merged.Count, merged.Distinct().Count());
        foreach (var of in changes.GroupBy(c => c.Entry))
        {
            var left = merged.Where(c => c.Entry == of.Key).ToList();
            Assert.Equal(of.MaxBy(c => c.Stamp, StringComparer.Ordinal), left[^1]);
            if (of.Key.Kind == StateStore.Content && left[^1].Value is null && of.Any(c => c.Value is not null))
                Assert.Equal(of.Where(c => c.Value is not null).MaxBy(c => c.Stamp, StringComparer.Ordinal), left[0]);
            else
                Assert.Single(left);
        }
    }

    /// <summary>
    /// Every device has a folder of its own, as on real PCs, and a cloud in between that brings files and takes them away one at a time, late, in any order and sometimes in part.
    /// Two of the devices share one subfolder, and one joins later. Nothing may get lost, and the latest choice has to win.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Devices_behind_a_slow_cloud_lose_nothing(int seed)
    {
        var random = new Random(seed);
        var cloud = new Cloud(_home, 4);
        var from = random.Next(2, 6);
        Workspace[] pcs = [Pc(cloud.Of(0), "twins000", from), Pc(cloud.Of(1), "twins000", from), Pc(cloud.Of(2), from: from), Pc(cloud.Of(3), from: from, isConnected: false)];
        if (random.Next(3) == 0)
        {
            foreach (var w in pcs)
                w.Sync.FileLimit = 3000;
        }
        // Some runs change the passphrase or begin anew. What the latest choice is can only be told in the others.
        var (passphrases, hasReset) = (new Dictionary<string, string>(), false);
        var shops = new SortedSet<string>(StringComparer.Ordinal) { "FIRST" };
        var partner = "";
        Add(pcs[0], "FIRST");
        var jobs = new SyncJob?[4];

        void Unlock(Workspace w)
        {
            if (w.Sync.Locked is not { Key: { } id } locked)
                return;
            w.Sync.Unlock(locked, SyncEncryption.Open(locked, passphrases[id])!);
            Sync(w);
        }

        void Settle()
        {
            for (var i = 0; i < 8; i++)
            {
                _now = _now.AddMinutes(i < 3 ? 1 : 11);
                for (var n = 0; n < 4; n++)
                {
                    cloud.DeliverAll();
                    if (pcs[n].Sync.Path is null)
                        continue;
                    Sync(pcs[n]);
                    Unlock(pcs[n]);
                }
            }
            cloud.DeliverAll();
        }

        for (var step = 0; step < 220; step++)
        {
            var n = random.Next(4);
            var w = pcs[n];
            _now = _now.AddMinutes(random.Next(12) == 0 ? random.Next(3000) : random.Next(5)).AddSeconds(1);
            switch (random.Next(20))
            {
                case < 3:
                    Add(w, $"SHOP {step}");
                    shops.Add($"SHOP {step}");
                    break;
                case < 5: w.SetSetting("partner", partner = $"Anna {step}"); break;
                case < 13 when w.Sync.Path is not null:
                    if (jobs[n] is { } running)
                        w.FinishSync(running);
                    else
                        Sync(w);
                    jobs[n] = null;
                    break;
                // Begun now and finished later, or never, as when the app is stopped.
                case 13 when w.Sync.Path is not null && jobs[n] is null:
                    var job = w.Sync.Prepare()!;
                    job.Run();
                    jobs[n] = random.Next(4) == 0 ? null : job;
                    break;
                case 14 when step > 120 && w.Sync.Path is null: w.Sync.Connect(cloud.Of(n)); break;
                case 15 when w.Sync.Path is not null && seed % 3 == 1 && random.Next(6) == 0:
                    Settle();
                    jobs = new SyncJob?[4];
                    var (seal, key) = SyncEncryption.Create($"correct horse {step}", w.Sync.NextNumber());
                    passphrases[key.Id] = $"correct horse {step}";
                    Assert.True(w.Sync.Encrypt(seal, key));
                    break;
                case 16 when seed % 3 == 2 && random.Next(6) == 0:
                    w.Reset();
                    hasReset = true;
                    break;
                default: cloud.Deliver(random); break;
            }
        }
        for (var n = 0; n < 4; n++)
        {
            if (jobs[n] is { } job)
                pcs[n].FinishSync(job);
            if (pcs[n].Sync.Path is null)
                pcs[n].Sync.Connect(cloud.Of(n));
        }
        Settle();
        // Long enough for all that waits to be removed, and what comes after that.
        for (var i = 0; i < 3; i++)
        {
            ADayLater();
            Settle();
        }
        var late = Pc(cloud.Of(4), from: from);
        cloud.DeliverAll();
        Sync(late);
        Unlock(late);
        Assert.All(pcs.Append(late), w => Assert.Null(Sync(w)));
        Assert.All(pcs.Append(late), w => Assert.Equal(All(pcs[0]), All(w)));
        if (!hasReset)
        {
            Assert.Equal(shops, late.Rows.Select(r => r.Id).Order(StringComparer.Ordinal));
            Assert.Equal(partner, late.StoredPartner);
        }
        // With a small limit there are as many as it takes.
        if (pcs[0].Sync.FileLimit > 3000)
            Assert.All([pcs[2], pcs[3]], w => Assert.InRange(Files(w).Length, 0, 2 * from + 2));
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(0, int.TryParse(Environment.GetEnvironmentVariable("COMBINE_SEEDS"), out var count) ? count : 12)];

    /// <summary>What OneDrive does between the folders of several PCs.</summary>
    internal sealed class Cloud
    {
        private readonly string _home;
        private readonly Dictionary<string, byte[]> _files = [];
        private readonly HashSet<string> _gone = [];
        // What each PC was told, or told itself. What it has and the cloud doesn't is new, and the other way round it was removed.
        private readonly List<HashSet<string>> _known = [];

        public Cloud(string home, int pcs)
        {
            _home = home;
            for (var i = 0; i < pcs; i++)
                Of(i);
        }

        public string Of(int pc)
        {
            while (_known.Count <= pc)
                _known.Add([]);
            return Directory.CreateDirectory(Path.Combine(_home, $"pc{pc}")).FullName;
        }

        public void Deliver(Random random)
        {
            var pc = random.Next(_known.Count);
            var left = Left(pc);
            // A few of them, in no order.
            foreach (var (name, work) in left.OrderBy(_ => random.Next()).Take(random.Next(1, 6)).ToList())
                work(random.Next(6) == 0);
        }

        public void DeliverAll()
        {
            for (var round = 0; round < 2; round++)
            {
                for (var pc = 0; pc < _known.Count; pc++)
                {
                    foreach (var (_, work) in Left(pc))
                        work(false);
                }
            }
        }

        private List<(string Name, Action<bool> Work)> Left(int pc)
        {
            var (folder, known) = (Of(pc), _known[pc]);
            var here = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal)).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToHashSet();
            var left = new List<(string, Action<bool>)>();
            foreach (var name in here.Where(n => !known.Contains(n) && !_files.ContainsKey(n) && !_gone.Contains(n)))
                left.Add((name, _ => (_files[name], _) = (File.ReadAllBytes(Path.Combine(folder, name)), known.Add(name))));
            foreach (var name in known.Where(n => !here.Contains(n) && !_gone.Contains(n)))
                left.Add((name, _ => (_, _) = (_files.Remove(name), _gone.Add(name))));
            foreach (var (name, text) in _files.Where(f => !known.Contains(f.Key)))
            {
                left.Add((name, isPart =>
                {
                    var path = Path.Combine(folder, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, isPart && name.Contains('/') ? text[..(text.Length * 2 / 3)] : text);
                    // One that came in part comes again.
                    if (!isPart || !name.Contains('/'))
                        known.Add(name);
                }));
            }
            foreach (var name in here.Where(_gone.Contains))
                left.Add((name, _ => File.Delete(Path.Combine(folder, name))));
            return left;
        }
    }
}
