using System.Text.Json.Nodes;
using FinanceTracker.Apple;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Snapshots and "Reset all data" on an iPad, next to a PC in the same folder.</summary>
[Collection("Bridge")]
public sealed class AppleSnapshotTests : IDisposable
{
    private const string Passphrase = "correct horse battery";
    private readonly string _folder = Directory.CreateTempSubdirectory("apple-snapshot").FullName;
    private readonly string _key = Convert.ToBase64String(new byte[32]);
    private readonly Workspace _pc = new(new StateStore(":memory:"));

    private string Shared => Directory.CreateDirectory(Path.Combine(_folder, "shared")).FullName;

    public void Dispose()
    {
        Bridge.Handle("""{"do":"close"}""");
        _pc.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static JsonObject Say(string what, params (string Name, JsonNode? Value)[] more)
    {
        var question = new JsonObject { ["do"] = what };
        foreach (var (name, value) in more)
            question[name] = value;
        return JsonNode.Parse(Bridge.Handle(question.ToJsonString()))!.AsObject();
    }

    private static JsonObject Ask(string what, params (string Name, JsonNode? Value)[] more)
    {
        var answer = Say(what, more);
        Assert.True((bool)answer["ok"]!, (string?)answer["error"]);
        return answer;
    }

    private static int Rows() => Ask("rows")["rows"]!.AsArray().Count;
    private static List<string> Why() => [.. Ask("snapshots")["snapshots"]!.AsArray().Select(s => (string)s!["why"]!)];

    private void SyncPc()
    {
        for (var isMore = true; isMore;)
        {
            var job = _pc.Sync.Prepare()!;
            job.Run();
            isMore = _pc.FinishSync(job).IsMore;
        }
    }

    private void Both(string? passphrase = null)
    {
        TestWorkspace.Add(_pc, [Tx(-12m, "RIMI"), Tx(-40m, "FUEL STOP")]);
        _pc.Sync.Connect(Shared);
        SyncPc();
        Ask("open", ("folder", Path.Combine(_folder, "ipad")), ("deviceKey", _key));
        Ask("placeData", ("place", new JsonObject { ["folder"] = Shared, ["isKnown"] = true, ["passphrase"] = passphrase }));
        Ask("finishSetup");
        Assert.Equal(2, Rows());
    }

    [Fact]
    public void AnImportIsSaidOfItsSnapshotAndHowFarItWent()
    {
        Both();
        Ask("import", ("files", new JsonArray(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seb-sample.csv"))));
        var kept = Ask("snapshots");
        var day = Tx(-1m, "RIMI").Date.ToString("yyyy-MM-dd");
        var made = kept["snapshots"]!.AsArray().Single()!;
        Assert.Equal(("import", 2, day, day), ((string)made["why"]!, (int)made["transactions"]!, (string?)made["from"], (string?)made["to"]));
        Assert.Equal((6, true, false), ((int)kept["imports"]!, (bool)kept["isToKeep"]!, (bool)kept["hasKept"]!));
    }

    [Fact]
    public void AResetHereEmptiesThePcAndASnapshotBringsItBack()
    {
        Both();
        Ask("takeSnapshot");
        Assert.Equal((2, "you", 30), ((int)Ask("snapshots")["snapshots"]![0]!["transactions"]!, Why().Single(), (int)Ask("snapshots")["days"]!));
        var setup = Ask("resetData");
        // The setup doesn't come again.
        Assert.Equal((1, "here", true), ((int)setup["generation"]!, (string?)setup["replaced"], (bool)setup["isDone"]!));
        Assert.Equal(0, Rows());
        Assert.Equal(["reset", "you"], Why().Order());
        Ask("syncNow");
        SyncPc();
        Assert.Empty(_pc.Rows);

        var taken = Ask("snapshots")["snapshots"]!.AsArray().Single(s => (string)s!["why"]! == "you")!;
        Ask("restoreSnapshot", ("id", (string)taken["id"]!));
        Ask("syncNow");
        SyncPc();
        Assert.Equal((2, 2), (Rows(), _pc.Rows.Count));
        Ask("deleteSnapshot", ("id", (string)taken["id"]!));
        Assert.DoesNotContain("you", Why());
    }

    [Fact]
    public void AResetOnThePcWaitsForAnOpenDialogAndThenRefusesWhatWasBegunBefore()
    {
        Both();
        var id = (string)Ask("rows")["rows"]![0]!["id"]!;
        var snapshot = _pc.TakeSnapshot();
        _pc.Reset();
        SyncPc();
        Ask("syncNow", ("yes", false));
        Assert.Equal((2, 0), (Rows(), (int)Ask("setup")["generation"]!));
        // Opened while the sync was on its way.
        Ask("hold", ("yes", true));
        Ask("syncNow", ("yes", true));
        Assert.Equal((2, 0), (Rows(), (int)Ask("setup")["generation"]!));
        Ask("hold", ("yes", false));
        Ask("syncNow", ("yes", true));
        var setup = Ask("setup", ("generation", 0));
        Assert.Equal((0, 1, "reset"), (Rows(), (int)setup["generation"]!, (string?)setup["replaced"]));

        // With a snapshot the payment is there again, and a note that was being typed would fit it.
        _pc.Restore(snapshot.Id);
        SyncPc();
        Ask("syncNow", ("yes", true));
        Assert.Equal((2, "restored"), (Rows(), (string?)Ask("setup")["replaced"]));
        var refused = Say("setNote", ("id", id), ("note", "typed before"), ("generation", 1));
        Assert.Equal((false, true), ((bool)refused["ok"]!, (bool)refused["isStale"]!));
        Assert.Null((string?)Ask("details", ("id", id), ("generation", 2))["note"]);
        Ask("setNote", ("id", id), ("note", "typed now"), ("generation", 2));
    }

    [Fact]
    public void ASnapshotOfThePcCanBeUsedHereAndAResetCanDeleteAll()
    {
        Both();
        var id = _pc.TakeSnapshot().Id;
        // The PC says that there is one before the folder has all of it.
        var job = _pc.Sync.Prepare()!;
        job.Run();
        _pc.FinishSync(job);
        Ask("syncNow");
        JsonNode Seen() => Ask("snapshots")["snapshots"]!.AsArray().Single(s => (string)s!["id"]! == id)!;
        var file = (string)Seen()["file"]!;
        Assert.Equal(($"snapshots/{id}.snapshot", File.Exists(Path.Combine(Shared, file))), (file, (bool)Seen()["isThere"]!));
        SyncPc();
        Assert.True((bool)Seen()["isThere"]!);

        // Cut short, as while it is on its way.
        var path = Path.Combine(Shared, file);
        var all = File.ReadAllBytes(path);
        File.WriteAllBytes(path, all[..^20]);
        Assert.Contains("in full yet", (string)Say("restoreSnapshot", ("id", id))["error"]!);
        // Brought from OneDrive to somewhere else.
        var fetched = Path.Combine(_folder, "fetched");
        File.WriteAllBytes(fetched, all);
        File.WriteAllBytes(path, all);
        Ask("resetData");
        Assert.Equal(0, Rows());
        Ask("restoreSnapshot", ("id", id), ("path", fetched));
        Assert.Equal(2, Rows());
        Ask("takeSnapshot");
        Ask("syncNow");
        SyncPc();
        Assert.Equal(2, _pc.Snapshots.Count(s => s.Reason == SnapshotReason.User));

        Ask("resetData", ("yes", true));
        Assert.Empty(Why());
        Ask("syncNow");
        SyncPc();
        Ask("syncNow");
        Assert.Empty(_pc.Snapshots);
        Assert.Empty(_pc.Rows);
        Assert.Empty(Directory.GetFiles(Path.Combine(Shared, "snapshots")));
        Assert.Contains("deleted", (string)Say("restoreSnapshot", ("id", id))["error"]!);
    }

    [Fact]
    public void AnIPadThatWasClosedFindsTheResetAtItsNextStart()
    {
        Both();
        Ask("saveNames", ("names", new JsonArray("YOUR NAME")));
        Ask("close");
        _pc.Reset();
        SyncPc();
        Ask("open", ("folder", Path.Combine(_folder, "ipad")), ("deviceKey", _key));
        Assert.Equal(2, Rows());
        Ask("syncNow");
        SyncPc();
        Assert.Equal((0, 0), (Rows(), _pc.Rows.Count));
        // What was never sent is in the snapshot only.
        Assert.Empty(_pc.OwnNames);
        Assert.Equal(["resetElsewhere"], Why());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Passphrase)]
    public void AFolderThatWasEmptiedGetsTheDataAgainOnlyWhenTheUserSaysSo(string? passphrase)
    {
        if (passphrase is not null)
        {
            _pc.Sync.Connect(Shared);
            var (seal, key) = SyncEncryption.Create(passphrase, _pc.Sync.NextNumber());
            Assert.True(_pc.Sync.Encrypt(seal, key));
        }
        Both(passphrase);
        foreach (var folder in Directory.GetDirectories(Shared))
            Directory.Delete(folder, true);
        foreach (var file in Directory.GetFiles(Shared))
            File.Delete(file);
        Ask("syncNow");
        Ask("syncNow");
        Assert.Equal("emptied", (string?)Ask("setup")["data"]!["needs"]);
        Assert.Empty(Directory.GetFiles(Shared, "*.jsonl", SearchOption.AllDirectories));

        Ask("moveData", ("folder", Shared), ("passphrase", passphrase));
        Ask("syncNow");
        var now = Ask("setup")["data"]!;
        Assert.Equal((null, null, passphrase is not null), ((string?)now["needs"], (string?)now["waiting"], (bool)now["isFolderEncrypted"]!));
        Assert.NotEmpty(Directory.GetFiles(Shared, "*.jsonl", SearchOption.AllDirectories));
        Assert.Equal(2, Rows());
    }
}
