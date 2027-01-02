using System.Security.Cryptography;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>A device that keeps its sync folder in step with the cloud by itself, next to a PC where OneDrive does it.</summary>
[Collection("Bridge")]
public sealed class CloudMirrorTests : IDisposable
{
    private const string Passphrase = "correct horse battery", Note = "encryption-0001-0123456789ab.json", Theirs = "device-aaaa/000001-aaaaaaaa.jsonl";

    private readonly string _place = Directory.CreateTempSubdirectory("ft-mirror").FullName;
    private readonly Clock _clock = new();
    private readonly Dictionary<string, string> _ids = [];
    private string Cloud => Path.Combine(_place, "cloud");

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public CloudMirrorTests() => Directory.CreateDirectory(Cloud);

    public void Dispose()
    {
        SharedFiles.Mirror = null;
        Directory.Delete(_place, true);
    }

    private CloudMirror Mirror() => new(Path.Combine(_place, "device"), _clock);

    private void Put(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Cloud, name))!);
        File.WriteAllText(Path.Combine(Cloud, name), text);
    }

    private CloudFile Entry(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Cloud, name));
        if (!_ids.TryGetValue(name, out var id))
            _ids[name] = id = Guid.NewGuid().ToString("N");
        return new(name, id, Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
    }

    private List<CloudFile> List() => [.. Directory.EnumerateFiles(Cloud, "*", SearchOption.AllDirectories).Select(f => Entry(Path.GetRelativePath(Cloud, f).Replace('\\', '/')))];

    private sealed class NoNetworkException : Exception;

    // What the app does in each round, where the network can fail at any step.
    private bool Fetch(CloudMirror mirror, Action fail, List<CloudFile>? list = null)
    {
        fail();
        var fetched = Path.Combine(_place, "fetched");
        foreach (var file in mirror.Listed("root", list ?? List())!)
        {
            fail();
            if (!File.Exists(Path.Combine(Cloud, file.Name)))
                return false;
            File.Copy(Path.Combine(Cloud, file.Name), fetched, true);
            Assert.True(mirror.Arrived(file, fetched));
        }
        return true;
    }

    private void Send(CloudMirror mirror, Action fail)
    {
        foreach (var name in mirror.ToSend())
        {
            fail();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Cloud, name))!);
            File.Copy(Path.Combine(mirror.Folder, name), Path.Combine(Cloud, name), true);
            // The cloud has it, but the app never hears of it.
            fail();
            mirror.Sent(Entry(name));
        }
        foreach (var (name, id) in mirror.ToRemove())
        {
            fail();
            // Otherwise another device was first.
            if (_ids.TryGetValue(name, out var now) && now == id)
            {
                File.Delete(Path.Combine(Cloud, name));
                _ids.Remove(name);
            }
            fail();
            mirror.Removed(name);
        }
    }

    private static void Never() { }

    private static string[] In(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public void Brings_what_the_cloud_has_with_the_notes_first()
    {
        Put(Theirs, "one");
        Put(Note, "{}");
        Put("device-aaaa/000002-bbbbbbbb.jsonl.tmp", "half");
        Put("photo.jpg", "not ours");
        var mirror = Mirror();
        Assert.Equal([Note, Theirs], mirror.Listed("root", List())!.Select(f => f.Name));
        Fetch(mirror, Never);
        Assert.Equal([Theirs, Note], In(mirror.Folder));
        // Nothing of it is fetched again or sent back, also after the app was started again.
        Assert.Empty(Mirror().Listed("root", List())!);
        Assert.Empty(Mirror().ToSend());
    }

    [Theory]
    [InlineData("../encryption-0001-x.json")]
    [InlineData("device-a/../../x.jsonl")]
    [InlineData("device-a/..jsonl/x.jsonl")]
    [InlineData("device-a\\x/a.jsonl")]
    [InlineData("/encryption-1.json")]
    [InlineData("device-a/")]
    public void A_name_never_leads_out_of_the_folder(string name)
    {
        var mirror = Mirror();
        Assert.Empty(mirror.Listed("root", [new(name, "1", "1", 1)])!);
        var fetched = Path.Combine(_place, "fetched");
        File.WriteAllText(fetched, "x");
        Assert.False(mirror.Arrived(new(name, "1", "1", 1), fetched));
    }

    [Fact]
    public void A_file_that_was_cut_short_is_not_taken()
    {
        Put(Theirs, "all of it");
        var mirror = Mirror();
        var file = Assert.Single(mirror.Listed("root", List())!);
        var fetched = Path.Combine(_place, "fetched");
        File.WriteAllText(fetched, "all");
        Assert.False(mirror.Arrived(file, fetched));
        Assert.Empty(In(mirror.Folder));
        Assert.Single(mirror.Listed("root", List())!);
    }

    [Fact]
    public void Another_folder_changes_nothing()
    {
        Put(Theirs, "one");
        var mirror = Mirror();
        Fetch(mirror, Never);
        Assert.Null(mirror.Listed("another", []));
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Null(mirror.Listed("another", []));
        Assert.Equal([Theirs], In(mirror.Folder));
    }

    [Fact]
    public void What_is_gone_here_without_the_sync_is_fetched_again_and_never_removed_there()
    {
        Put(Theirs, "one");
        var mirror = Mirror();
        Fetch(mirror, Never);
        Directory.Delete(mirror.Folder, true);
        mirror = Mirror();
        Assert.Empty(mirror.ToRemove());
        Fetch(mirror, Never);
        Assert.Equal([Theirs], In(mirror.Folder));
    }

    [Fact]
    public void A_list_that_is_behind_removes_nothing_at_first()
    {
        Put(Theirs, "one");
        var mirror = Mirror();
        Fetch(mirror, Never);
        mirror.Listed("root", []);
        _clock.Now += TimeSpan.FromSeconds(30);
        mirror.Listed("root", []);
        Assert.Equal([Theirs], In(mirror.Folder));
        // It was only late.
        mirror.Listed("root", List());
        _clock.Now += TimeSpan.FromMinutes(5);
        mirror.Listed("root", []);
        Assert.Equal([Theirs], In(mirror.Folder));
        _clock.Now += CloudMirror.Patience;
        mirror.Listed("root", []);
        Assert.Empty(In(mirror.Folder));
        Assert.Empty(mirror.ToSend());
    }

    [Fact]
    public void What_the_sync_removes_goes_from_the_cloud_and_does_not_come_back()
    {
        Put(Theirs, "one");
        var mirror = Mirror();
        SharedFiles.Mirror = mirror;
        Fetch(mirror, Never);
        var late = List();
        SharedFiles.Delete(Path.Combine(mirror.Folder, Theirs));
        // Also when the app was stopped before it could tell the cloud.
        mirror = Mirror();
        SharedFiles.Mirror = mirror;
        Assert.Empty(mirror.Listed("root", late)!);
        Send(mirror, Never);
        Assert.Empty(In(Cloud));
        Assert.Empty(mirror.Listed("root", late)!);
        Assert.Empty(mirror.ToRemove());
    }

    [Fact]
    public void Nothing_is_removed_from_the_cloud_while_a_new_file_was_not_sent()
    {
        Put(Theirs, "one");
        var mirror = Mirror();
        SharedFiles.Mirror = mirror;
        Fetch(mirror, Never);
        var combined = Path.Combine(mirror.Folder, Theirs.Replace(".jsonl", "9.jsonl", StringComparison.Ordinal));
        File.WriteAllText(combined, "one, in a new file");
        SharedFiles.Delete(Path.Combine(mirror.Folder, Theirs));
        // It couldn't be read, or came after the list of what to send.
        Assert.Empty(mirror.ToRemove());
        Send(mirror, Never);
        Assert.Equal([SyncJob.NameOf(mirror.Folder, combined)], In(Cloud));
    }

    [Fact]
    public void Nothing_readable_goes_to_a_folder_that_was_encrypted_meanwhile()
    {
        var mirror = Mirror();
        Directory.CreateDirectory(Path.Combine(mirror.Folder, "device-bbbb"));
        File.WriteAllText(Path.Combine(mirror.Folder, "device-bbbb/000001-bbbbbbbb.jsonl"), "{\"end\":0}\n");
        Assert.Single(mirror.ToSend());
        var (seal, _) = SyncEncryption.Create(Passphrase, 1);
        SyncJob.Write(Cloud, seal);
        Fetch(mirror, Never);
        Assert.Empty(mirror.ToSend());
    }

    private const string Taken = "snapshots/0123456789abcdef0123456789abcdef.snapshot";

    [Fact]
    public void A_snapshot_stays_in_the_cloud_until_somebody_goes_back_to_it()
    {
        Put(Taken, "another device's");
        Put("snapshots/../escape.snapshot", "not ours");
        var mirror = Mirror();
        Assert.Empty(mirror.Listed("root", List())!);
        Assert.Empty(In(mirror.Folder));
        Assert.True(mirror.IsInCloud(Path.Combine(mirror.Folder, Taken)));
        // Deleted here: it goes there too, though it was never on this device.
        SharedFiles.Mirror = mirror;
        Assert.Equal([Path.Combine(mirror.Folder, Taken)], SharedFiles.Snapshots(mirror.Folder));
        SharedFiles.Delete(Path.Combine(mirror.Folder, Taken));
        Assert.Equal([Taken], mirror.ToRemove().Select(r => r.Name));
        Assert.Empty(SharedFiles.Snapshots(mirror.Folder));
    }

    [Fact]
    public void A_snapshot_from_here_is_sent_last_and_again_when_the_cloud_lost_it()
    {
        var data = new Workspace(new StateStore(":memory:", () => _clock.Now));
        TestWorkspace.Add(data, [Tx(-12m, "RIMI")]);
        var mirror = SharedFiles.Mirror = Mirror();
        data.Sync.Connect(mirror.Folder);
        var id = data.TakeSnapshot().Id;
        void Sync()
        {
            Fetch(mirror, Never);
            for (var isMore = true; isMore;)
            {
                var job = data.Sync.Prepare()!;
                job.Run();
                isMore = data.FinishSync(job).IsMore;
            }
        }
        Sync();
        Assert.Equal($"snapshots/{id}.snapshot", mirror.ToSend()[^1]);
        Send(mirror, Never);
        Assert.DoesNotContain(In(mirror.Folder), CloudMirror.IsSnapshot);
        Sync();
        Assert.Empty(mirror.ToSend());
        Directory.Delete(Path.Combine(Cloud, "snapshots"), true);
        for (var i = 0; i < 3; i++)
        {
            _clock.Now += TimeSpan.FromMinutes(2);
            Sync();
        }
        Assert.Equal([$"snapshots/{id}.snapshot"], mirror.ToSend());
        data.Dispose();
    }

    private static int Seeds => int.TryParse(Environment.GetEnvironmentVariable("FINANCETRACKER_SEEDS"), out var n) ? n : 25;
    private static int FirstSeed => int.TryParse(Environment.GetEnvironmentVariable("FINANCETRACKER_FIRST_SEED"), out var n) ? n : 0;

    /// <summary>A PC and two such devices change, encrypt and lose their network in any order, and agree in the end with nothing lost and nothing left readable.</summary>
    [Fact]
    public void All_agree_in_the_end_whatever_fails_on_the_way()
    {
        for (var seed = FirstSeed; seed < FirstSeed + Seeds; seed++)
            Run(seed);
    }

    /// <summary>The same, where each of them also resets all data or goes back to a snapshot.</summary>
    [Fact]
    public void A_reset_or_a_snapshot_counts_on_all_whatever_fails_on_the_way()
    {
        for (var seed = FirstSeed; seed < FirstSeed + Seeds; seed++)
            Run(seed, replaces: true);
        Assert.True(_snapshots > 0);
    }

    private int _snapshots;

    /// <summary>The same, where each of them soon puts its small files together and removes them a day later. A new device then gets all of it too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_that_are_combined_lose_nothing_whatever_fails_on_the_way(bool replaces)
    {
        for (var seed = FirstSeed; seed < FirstSeed + Seeds; seed++)
            Run(seed, replaces, combines: true);
        Assert.True(_combined > 0);
    }

    private int _combined;

    private void Run(int seed, bool replaces = false, bool combines = false)
    {
        var random = new Random(seed);
        Directory.Delete(Cloud, true);
        Directory.CreateDirectory(Cloud);
        _ids.Clear();
        var chance = 0.15;
        void Fail()
        {
            if (random.NextDouble() < chance)
                throw new NoNetworkException();
        }
        Workspace Made() => new(new StateStore(":memory:", () => _clock.Now));
        var pc = Made();
        TestWorkspace.Add(pc, [Tx(-12m, "RIMI"), Tx(-40m, "FUEL STOP")]);
        pc.Sync.Connect(Cloud);
        var devices = Enumerable.Range(0, 2).Select(i =>
        {
            var mirror = new CloudMirror(Path.Combine(_place, $"{seed}-{i}-{replaces}-{combines}"), _clock);
            var data = Made();
            data.Sync.Connect(mirror.Folder);
            return (Mirror: mirror, Data: data);
        }).ToList();
        if (combines)
            foreach (var each in devices.Select(d => d.Data).Append(pc))
                each.Sync.CombineFrom = replaces ? 2 : 4;
        var passphrase = (string?)null;

        void Sync(Workspace w)
        {
            _clock.Now = _clock.Now.AddSeconds(random.Next(1, 40));
            SyncResult result;
            do
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                result = w.FinishSync(job);
                _combined += job.CombinedFile is null ? 0 : 1;
                if (w.Sync.Locked is { Key: not null } seal && passphrase is not null && SyncEncryption.Open(seal, passphrase) is { } key)
                    w.Sync.Unlock(seal, key);
            }
            while (result.IsMore);
        }

        void Round((CloudMirror Mirror, Workspace Data) device, bool isSure = false)
        {
            SharedFiles.Mirror = device.Mirror;
            try
            {
                if (!Fetch(device.Mirror, isSure ? Never : Fail))
                    return;
                Sync(device.Data);
                Send(device.Mirror, isSure ? Never : Fail);
            }
            catch (NoNetworkException)
            {
            }
            finally
            {
                SharedFiles.Mirror = null;
            }
        }

        // A device reads the snapshot of another one from where the app put it, and doesn't keep the file.
        void GoBack(Workspace data, Snapshot snapshot)
        {
            var file = Path.Combine(Cloud, "snapshots", snapshot.Id + ".snapshot");
            var fetch = data.Fetch(snapshot.Id, file);
            fetch.Run();
            Assert.Equal((seed, !snapshot.IsFromElsewhere || File.Exists(file)), (seed, data.Restore(fetch)));
        }

        var goal = 0;
        for (var step = 0; step < 40; step++)
        {
            var who = random.Next(3);
            var data = who == 2 ? pc : devices[who].Data;
            if (replaces && random.Next(6) == 0)
            {
                _clock.Now = _clock.Now.AddSeconds(1);
                if (random.Next(3) == 0)
                    data.TakeSnapshot();
                else if (data.Snapshots is { Count: > 0 } some && random.Next(2) == 0)
                    GoBack(data, some[random.Next(some.Count)]);
                else
                    data.Reset(withSnapshots: random.Next(4) == 0);
                continue;
            }
            switch (random.Next(8))
            {
                case 0 or 1:
                    _clock.Now = _clock.Now.AddSeconds(1);
                    // Never the same one twice, which would be no change where it is still the old one.
                    data.InvestingGoal = InvestingGoal.OfIncome(++goal);
                    break;
                case 2 when passphrase is null && step > 8:
                    Round(devices[0], true);
                    passphrase = Passphrase;
                    SharedFiles.Mirror = devices[0].Mirror;
                    var (made, key) = SyncEncryption.Create(passphrase, devices[0].Data.Sync.NextNumber());
                    if (!devices[0].Data.Sync.Encrypt(made, key))
                        passphrase = null;
                    SharedFiles.Mirror = null;
                    break;
                case 3:
                    _clock.Now = _clock.Now.AddMinutes(random.Next(1, combines ? 2000 : 15));
                    break;
                default:
                    if (who == 2)
                        Sync(pc);
                    else
                        Round(devices[who]);
                    break;
            }
        }
        void Settle()
        {
            for (var i = 0; i < 8; i++)
            {
                _clock.Now = _clock.Now.AddMinutes(combines ? 800 : 11);
                Sync(pc);
                devices.ForEach(d => Round(d, true));
            }
        }
        Settle();
        Assert.All(devices, d => Assert.Equal((seed, pc.InvestingGoal?.Percent, replaces ? pc.Rows.Count : 2), (seed, d.Data.InvestingGoal?.Percent, d.Data.Rows.Count)));
        if (replaces)
        {
            // From each of them in turn, while the others have something that was never sent.
            foreach (var who in new[] { pc, devices[0].Data, devices[1].Data })
            {
                foreach (var other in new[] { pc, devices[0].Data, devices[1].Data }.Where(w => w != who))
                    other.InvestingGoal = InvestingGoal.OfIncome(++goal);
                _clock.Now = _clock.Now.AddSeconds(1);
                who.Reset();
                who.OwnNames = [$"YOUR NAME {++goal}"];
                Settle();
                Assert.All([pc, .. devices.Select(d => d.Data)], w => Assert.Equal((seed, null, 0, $"YOUR NAME {goal}"), (seed, w.InvestingGoal?.Percent, w.Rows.Count, string.Join(",", w.OwnNames))));
            }
            Assert.Single(In(Cloud).Where(n => n.StartsWith("device-", StringComparison.Ordinal)).Select(Edition.Of).Distinct());
        }
        else
        {
            Assert.Equal((seed, goal == 0 ? null : (decimal?)goal), (seed, pc.InvestingGoal?.Percent));
        }
        // Every snapshot that is shared is in the cloud and on every list, and on no device as a file.
        var snapshots = In(Cloud).Where(CloudMirror.IsSnapshot).ToList();
        _snapshots += snapshots.Count;
        Assert.All(devices, d => Assert.Equal(In(Cloud).Except(snapshots), In(d.Mirror.Folder)));
        IEnumerable<string> Shared(Workspace w) => w.Snapshots.Where(s => s.Reason is SnapshotReason.User or SnapshotReason.Import).Select(s => $"snapshots/{s.Id}.snapshot").Order(StringComparer.Ordinal);
        Assert.All([pc, .. devices.Select(d => d.Data)], w => Assert.Equal((seed, string.Join(" ", snapshots)), (seed, string.Join(" ", Shared(w)))));
        if (combines)
        {
            var (mirror, data) = (new CloudMirror(Path.Combine(_place, $"{seed}-new-{replaces}"), _clock), Made());
            data.Sync.Connect(mirror.Folder);
            // The second time with the passphrase, where there is one.
            Round((mirror, data), true);
            Round((mirror, data), true);
            Assert.Equal(snapshots, Shared(data));
            Assert.Equal((seed, pc.InvestingGoal?.Percent, pc.Rows.Count, string.Join(",", pc.OwnNames)), (seed, data.InvestingGoal?.Percent, data.Rows.Count, string.Join(",", data.OwnNames)));
        }
        if (passphrase is not null)
            Assert.Equal((seed, ""), (seed, string.Join(" ", In(Cloud).Where(n => File.ReadAllText(Path.Combine(Cloud, n)).Contains("\"kind\"", StringComparison.Ordinal)))));
    }
}
