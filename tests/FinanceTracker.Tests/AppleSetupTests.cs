using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's setup, and where it puts the data. Two devices share a folder of this PC.</summary>
[Collection("Bridge")]
public sealed class AppleSetupTests : IDisposable
{
    private const string Good = "correct horse battery";
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly List<Workspace> _opened = [];
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), _secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private string Shared => Directory.CreateDirectory(Path.Combine(_folder, "shared")).FullName;

    public void Dispose()
    {
        Bridge.Handle("""{"do":"close"}""");
        foreach (var data in _opened)
            data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static JsonObject Ask(JsonObject question)
    {
        var answer = JsonNode.Parse(Bridge.Handle(question.ToJsonString()))!.AsObject();
        Assert.True((bool)answer["ok"]!, (string?)answer["error"]);
        return answer;
    }

    /// <summary>What Swift does when the app keeps the folder in step with OneDrive itself.</summary>
    [Fact]
    public void TheFolderCanBeACopyOfOneInTheCloud()
    {
        JsonObject Open(string home) => Ask(new() { ["do"] = "mirrorOpen", ["folder"] = Path.Combine(_folder, home, "OneDrive-1234") });
        try
        {
            var copy = (string)Open("before")["value"]!;
            Ask(new() { ["do"] = "open", ["folder"] = Path.Combine(_folder, "ipad"), ["deviceKey"] = _key });
            var listed = Ask(new() { ["do"] = "mirrorListed", ["name"] = "root", ["clouds"] = new JsonArray() });
            Assert.Equal((false, 0), ((bool)listed["isOther"]!, listed["fetch"]!.AsArray().Count));
            Ask(new() { ["do"] = "placeData", ["place"] = new JsonObject { ["folder"] = copy, ["isKnown"] = false } });
            var names = Ask(new() { ["do"] = "mirrorToSend" })["names"]!.AsArray().Select(n => (string)n!).ToList();
            Assert.NotEmpty(names);
            foreach (var name in names)
                Ask(new() { ["do"] = "mirrorSent", ["cloud"] = new JsonObject { ["name"] = name, ["id"] = name, ["tag"] = "1", ["size"] = new FileInfo(Path.Combine(copy, name)).Length } });
            Assert.Empty(Ask(new() { ["do"] = "mirrorToSend" })["names"]!.AsArray());
            Assert.Empty(Ask(new() { ["do"] = "mirrorToRemove" })["files"]!.AsArray());
            Assert.True((bool)Ask(new() { ["do"] = "mirrorListed", ["name"] = "another", ["clouds"] = new JsonArray() })["isOther"]!);

            // An update of the app moved everything. It is the same folder, so nothing is sent again.
            Directory.Move(Path.Combine(_folder, "before"), Path.Combine(_folder, "after"));
            var moved = (string)Open("after")["value"]!;
            Assert.NotEqual(copy, moved);
            Ask(new() { ["do"] = "folderIsAt", ["folder"] = moved });
            Ask(new() { ["do"] = "syncNow" });
            Assert.Equal(moved, (string?)Ask(new() { ["do"] = "setup" })["data"]!["folder"]);
            Assert.Empty(Ask(new() { ["do"] = "mirrorToSend" })["names"]!.AsArray());
        }
        finally
        {
            Ask(new() { ["do"] = "mirrorClose" });
        }
    }

    private (DataFile File, Workspace Data) Device(string name, string? passphrase = null, string? secret = null)
    {
        var (protect, unprotect) = SetupPage.KeptWith(_key);
        var file = new DataFile(Directory.CreateDirectory(Path.Combine(_folder, name)).FullName) { Protect = protect, Unprotect = unprotect };
        if (!file.IsOpen)
            file.Unlock(SetupPage.Key(file.Note!, passphrase, secret)!);
        var data = new Workspace(file.Open());
        (data.Sync.Protect, data.Sync.Unprotect) = (protect, unprotect);
        _opened.Add(data);
        return (file, data);
    }

    private void Close(Workspace data)
    {
        _opened.Remove(data);
        data.Dispose();
    }

    private bool IsReadable(string text) => Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Any(f => File.ReadAllBytes(f).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0);

    private static DataWish Wish(string? folder = null, string? passphrase = null, string? secret = null, bool isKnown = false) => new(folder, passphrase, secret, isKnown);

    [Fact]
    public void TheQuestionsAreKept()
    {
        var (file, data) = Device("one");
        var asked = SetupPage.Answer(file, data);
        Assert.Equal((false, false, null, null, null), (asked.IsDone, asked.IsAnswered, asked.Shares, asked.Mine, asked.Goal));
        Assert.Contains(asked.Categories, c => c is { Name: "Groceries", IsShared: true });
        Assert.Contains(asked.Categories, c => c is { Name: "Shopping", IsShared: false });

        SetupPage.SaveNames(data, ["YOUR NAME", " ", "Y. NAME"]);
        var shared = asked.Categories.Where(c => c.Name is "Groceries" or "Shopping").Select(c => c.Id).ToList();
        SetupPage.SaveSharing(data, new(true, "Maya", "3/5", shared));
        SetupPage.SaveGoal(data, 10);
        var answered = SetupPage.Answer(file, data);
        Assert.Equal(["Y. NAME", "YOUR NAME"], answered.Names.Order(StringComparer.Ordinal));
        Assert.Equal((true, "Maya", "3/5", 10), (answered.Shares, answered.Partner, answered.Mine, answered.Goal));
        Assert.Equal(shared, answered.Categories.Where(c => c.IsShared).Select(c => c.Id));
        Assert.Equal(Tags.Private, data.Tree.DefaultTag(data.Tree.Children(CategoryTree.Spending).First(c => c.Name == "Kids").Id));

        // Going back changes the answers, and doesn't add a second ratio.
        SetupPage.SaveSharing(data, new(true, "Maya", "1/2", shared[..1]));
        Assert.Equal(new Ratio(1, 2), Assert.Single(Assert.Single(data.Sharing.Kinds).Steps).Mine);
        Assert.Equal(shared[..1], SetupPage.Answer(file, data).Categories.Where(c => c.IsShared).Select(c => c.Id));
        SetupPage.SaveGoal(data, null);
        SetupPage.Finish(data);
        Assert.Equal((true, null), (SetupPage.Answer(file, data).IsDone, data.LastChange));
        // Who owes whom is only counted once the user says from when.
        Assert.Null(data.Sharing.Start);
    }

    [Fact]
    public void WhoBudgetsAloneSharesNothing()
    {
        var (file, data) = Device("one");
        SetupPage.SaveSharing(data, new(false, null, null, []));
        Assert.Equal((false, false), (SetupPage.Answer(file, data).Shares, data.SharesCosts));
        SetupPage.SaveSharing(data, new(true, "Maya", "1/2", []));
        Assert.True(data.SharesCosts);
        Assert.Throws<RefusedException>(() => SetupPage.SaveSharing(data, new(true, "Maya", "5/3", [])));
    }

    [Fact]
    public void OnThisDeviceAloneWithFaceAndPassphrase()
    {
        var (file, data) = Device("one");
        Assert.Throws<RefusedException>(() => SetupPage.Place(file, data, Wish(passphrase: "short")));
        Assert.False(file.IsEncrypted);
        SetupPage.Place(file, data, Wish(passphrase: Good, secret: _secret));
        SetupPage.SaveNames(data, ["YOUR NAME"]);
        Assert.Equal((null, true, "face"), (SetupPage.State(file, data).Folder, SetupPage.State(file, data).IsEncrypted, SetupPage.State(file, data).Way));
        Close(data);
        Assert.False(IsReadable("YOUR NAME"));

        var note = new DataFile(Path.Combine(_folder, "one")).Note!;
        Assert.Null(SetupPage.Key(note, "another passphrase", null));
        Assert.Null(SetupPage.Key(note, null, Convert.ToBase64String(new byte[32])));
        Assert.Null(SetupPage.Key(note, null, null));
        Close(Device("one", secret: _secret).Data);
        (file, data) = Device("one", passphrase: Good);
        Assert.Equal(["YOUR NAME"], data.OwnNames);
        // Whoever finds the app open can't change how it opens.
        Assert.Throws<RefusedException>(() => SetupPage.SetWay(file, "another passphrase", null));
        SetupPage.SetWay(file, Good, null);
        Assert.Equal("passphrase", SetupPage.State(file, data).Way);
        Assert.Null(SetupPage.Key(file.Note!, null, _secret));
    }

    [Fact]
    public void ASecondDeviceTakesWhatTheFirstHas()
    {
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, Good));
        SampleData.Fill(data, Path.Combine(_folder, "files"));
        Assert.Throws<RefusedException>(() => SetupPage.UnlockFolder(file, data, Good));
        data.Sync.Sync();
        Assert.Equal((true, true, null), (SetupPage.State(file, data).IsEncrypted, SetupPage.State(file, data).IsFolderEncrypted, SetupPage.State(file, data).Needs));

        var (other, its) = Device("two");
        Assert.Equal((true, true), SyncFolder.Look(Shared, its.Sync.OwnName) is { } look ? (look.HasData, look.IsEncrypted) : default);
        Assert.Contains("Enter its passphrase", Assert.Throws<RefusedException>(() => SetupPage.Place(other, its, Wish(Shared, isKnown: true))).Message);
        Assert.Contains("isn’t the passphrase", Assert.Throws<RefusedException>(() => SetupPage.Place(other, its, Wish(Shared, "another passphrase", isKnown: true))).Message);
        Assert.Equal((false, 0), (other.IsEncrypted, its.Rows.Count));
        SetupPage.Place(other, its, Wish(Shared, Good, _secret, isKnown: true));
        var answer = SetupPage.Answer(other, its);
        Assert.Equal((true, true, "Maya", "face"), (answer.IsDone, answer.IsAnswered, answer.Partner, answer.Data.Way));
        Assert.Equal(data.Rows.Count, its.Rows.Count);
        Assert.Equal("473.33", PartnerPage.Answer(its, "2026-12").Now);
    }

    [Fact]
    public void AFolderWithoutDataIsSaidToHaveNone()
    {
        var (file, data) = Device("one");
        Assert.Contains("no data", Assert.Throws<RefusedException>(() => SetupPage.Place(file, data, Wish(Shared, isKnown: true))).Message);
        Assert.Null(data.Sync.Path);
        // Without a passphrase it is readable, which is what the user chose.
        SetupPage.Place(file, data, Wish(Shared));
        SetupPage.SaveNames(data, ["YOUR NAME"]);
        data.Sync.Sync();
        Assert.Equal((Shared, false, null), (SetupPage.State(file, data).Folder, SetupPage.State(file, data).IsFolderEncrypted, SetupPage.State(file, data).Needs));
        Assert.True(IsReadable("YOUR NAME"));
        SetupPage.Place(file, data, Wish());
        Assert.Null(data.Sync.Path);
    }

    [Fact]
    public void TheKeyOfTheDeviceIsNeededToReadWhatItKeeps()
    {
        var (protect, unprotect) = SetupPage.KeptWith(_key);
        var kept = protect([1, 2, 3]);
        Assert.Equal([1, 2, 3], unprotect(kept));
        Assert.Throws<AuthenticationTagMismatchException>(() => SetupPage.KeptWith(_secret).Unprotect(kept));
        Assert.Throws<CryptographicException>(() => SetupPage.KeptWith(null).Protect([1]));
    }

    [Fact]
    public void AnswersThroughTheBridge()
    {
        JsonObject Ask(JsonObject asked) => JsonNode.Parse(Bridge.Handle(asked.ToJsonString()))!.AsObject();
        JsonObject Open(string? passphrase = null, string? secret = null) => Ask(new() { ["do"] = "open", ["folder"] = Path.Combine(_folder, "one"), ["deviceKey"] = _key, ["passphrase"] = passphrase, ["secret"] = secret });
        Assert.False((bool)Open()["isLocked"]!);
        Assert.False((bool)Ask(new() { ["do"] = "setup" })["isDone"]!);
        Assert.False((bool)Ask(new() { ["do"] = "lookAt", ["folder"] = Shared })["hasData"]!);
        var placed = Ask(new() { ["do"] = "placeData", ["place"] = new JsonObject { ["folder"] = Shared, ["passphrase"] = Good, ["secret"] = _secret, ["isKnown"] = false } });
        Assert.Equal((true, "face"), ((bool)placed["ok"]!, (string?)placed["data"]!["way"]));
        Assert.True((bool)Ask(new() { ["do"] = "saveNames", ["names"] = new JsonArray("YOUR NAME") })["ok"]!);
        Assert.True((bool)Ask(new() { ["do"] = "saveSharing", ["sharing"] = new JsonObject { ["shares"] = true, ["partner"] = "Maya", ["mine"] = "3/5", ["categories"] = new JsonArray() } })["ok"]!);
        Assert.Equal(15, (int?)Ask(new() { ["do"] = "saveGoal", ["percent"] = 15 })["goal"]);
        Assert.True((bool)Ask(new() { ["do"] = "finishSetup" })["isDone"]!);
        Assert.Equal(0, (int?)Ask(new() { ["do"] = "syncNow" })["received"]);
        Assert.Null((string?)Ask(new() { ["do"] = "setup" })["data"]!["waiting"]);
        Ask(new() { ["do"] = "close" });
        Assert.Equal((true, "face"), Open() is var locked ? ((bool)locked["isLocked"]!, (string?)locked["way"]) : default);
        Assert.True((bool)Open(passphrase: "another passphrase")["isLocked"]!);
        Assert.False((bool)Open(secret: _secret)["isLocked"]!);
        Assert.True((bool)Ask(new() { ["do"] = "setup" })["isDone"]!);
    }

    // ------------------------------------------------------------------ later, in Settings

    [Fact]
    public void EncryptedDataNeverGoesToAReadableFolder()
    {
        var (file, data) = Device("one");
        SetupPage.TurnOn(file, data, Good, _secret);
        data.OwnNames = ["YOUR NAME"];
        Assert.Throws<RefusedException>(() => SetupPage.Move(file, data, Shared, null));
        Assert.Throws<RefusedException>(() => SetupPage.Move(file, data, Shared, "another passphrase"));
        Assert.Null(data.Sync.Path);
        SetupPage.Move(file, data, Shared, Good);
        Assert.Equal((true, true, "face", null), (SetupPage.State(file, data) is var s && s.IsEncrypted, s.IsFolderEncrypted, s.Way, s.Needs));
        Assert.False(IsReadable("YOUR NAME"));
        SetupPage.Move(file, data, null, null);
        Assert.Null(SetupPage.State(file, data).Folder);
    }

    [Fact]
    public void OnePassphraseIsChangedForBoth()
    {
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, Good, _secret));
        const string next = "another few words";
        Assert.Throws<RefusedException>(() => SetupPage.ChangePassphrase(file, data, "wrong words here", next));
        Assert.Throws<RefusedException>(() => SetupPage.ChangePassphrase(file, data, Good, "short"));
        SetupPage.ChangePassphrase(file, data, Good, next);
        Assert.Null(SetupPage.Key(file.Note!, Good, null));
        Assert.NotNull(SetupPage.Key(file.Note!, next, null));
        // The device's own lock goes on opening it.
        Assert.NotNull(SetupPage.Key(file.Note!, null, _secret));
        var (other, its) = Device("two");
        Assert.Throws<RefusedException>(() => SetupPage.Place(other, its, Wish(Shared, Good)));
        SetupPage.Place(other, its, Wish(Shared, next));
        Assert.True(SetupPage.State(other, its).IsEncrypted);
    }

    [Fact]
    public void ThePassphraseIsChangedWithoutAFolder()
    {
        var (file, data) = Device("one");
        SetupPage.TurnOn(file, data, Good, null);
        SetupPage.ChangePassphrase(file, data, Good, "another few words");
        Assert.NotNull(SetupPage.Key(file.Note!, "another few words", null));
    }

    [Fact]
    public void TurningItOffAsksForThePassphrase()
    {
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, Good));
        Assert.Throws<RefusedException>(() => SetupPage.TurnOff(file, data, "wrong words here"));
        SetupPage.TurnOff(file, data, Good);
        Assert.Equal((false, false, null), (SetupPage.State(file, data) is var s && s.IsEncrypted, s.IsFolderEncrypted, s.Needs));
        data.OwnNames = ["YOUR NAME"];
        SetupPage.TurnOn(file, data, Good, null);
        Assert.Equal((true, true), (SetupPage.State(file, data) is var t && t.IsEncrypted, t.IsFolderEncrypted));
    }

    [Fact]
    public void TheOtherDeviceIsAskedOnce()
    {
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, Good));
        var (other, its) = Device("two");
        SetupPage.Place(other, its, Wish(Shared, Good));
        SetupPage.ChangePassphrase(file, data, Good, "another few words");
        var job = its.Sync.Prepare()!;
        job.Run();
        its.FinishSync(job);
        Assert.Equal("passphrase", SetupPage.State(other, its).Needs);
        Assert.Throws<RefusedException>(() => SetupPage.ChangePassphrase(other, its, Good, "yet another one"));
        SetupPage.UnlockFolder(other, its, "another few words");
        Assert.Null(SetupPage.State(other, its).Needs);
        Assert.NotNull(SetupPage.Key(other.Note!, "another few words", null));
    }

    private void EmptyTheFolder()
    {
        Directory.Delete(Shared, true);
        Directory.CreateDirectory(Shared);
    }

    [Fact]
    public void AFolderThatWasSetUpAgainAsksForItsNewPassphrase()
    {
        const string next = "another few words";
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, "the first few words"));
        // Its own note then has a higher number than the new one, which is what makes it a folder that was set up again.
        SetupPage.ChangePassphrase(file, data, "the first few words", Good);
        data.OwnNames = ["YOUR NAME"];
        SetupPage.Sync(data);
        EmptyTheFolder();
        var (other, its) = Device("two");
        SetupPage.Place(other, its, Wish(Shared, next));
        its.InvestingGoal = InvestingGoal.OfIncome(10);
        SetupPage.Sync(its);

        SetupPage.Sync(data);
        var state = SetupPage.State(file, data);
        Assert.Equal("passphrase", state.Needs);
        Assert.Contains("on another device", state.Waiting);
        Assert.Throws<RefusedException>(() => SetupPage.UnlockFolder(file, data, Good));
        SetupPage.UnlockFolder(file, data, next);
        SetupPage.Sync(data);
        SetupPage.Sync(its);
        Assert.Equal((null, null), (SetupPage.State(file, data).Needs, SetupPage.State(file, data).Waiting));
        Assert.Null(SetupPage.State(other, its).Needs);
        Assert.NotNull(data.InvestingGoal);
        Assert.Equal(["YOUR NAME"], its.OwnNames);
        Assert.NotNull(SetupPage.Key(file.Note!, next, null));
    }

    [Fact]
    public void ChoosingTheSameFolderAgainEndsTheWait()
    {
        var (file, data) = Device("one");
        SetupPage.Place(file, data, Wish(Shared, "the first few words"));
        SetupPage.ChangePassphrase(file, data, "the first few words", Good);
        SetupPage.Sync(data);
        EmptyTheFolder();
        // No more than the first sign of another key, and then that is gone too.
        var (made, _) = SyncEncryption.Create("another few words", 1);
        var sign = Path.Combine(Shared, made.FileName);
        File.WriteAllText(sign, "");
        SetupPage.Sync(data);
        File.Delete(sign);
        SetupPage.Sync(data);
        Assert.Contains("choose the same folder again", SetupPage.State(file, data).Waiting);
        Assert.Empty(Directory.GetFileSystemEntries(Shared));

        SetupPage.Move(file, data, Shared, Good);
        Assert.Equal((null, null, true), (SetupPage.State(file, data).Needs, SetupPage.State(file, data).Waiting, SetupPage.State(file, data).IsFolderEncrypted));
        Assert.NotEmpty(Directory.GetFiles(Shared, "*.jsonl", SearchOption.AllDirectories));
    }

    [Fact]
    public void TheSystemHearsOfEachChangeInTheFolder()
    {
        var (file, data) = Device("one");
        var heard = new List<string>();
        var isAllowed = true;
        // Other tests write to folders of their own meanwhile.
        SharedFiles.Coordinate = (path, isDelete, work) =>
        {
            var isOurs = path.StartsWith(Shared, StringComparison.Ordinal);
            if (isOurs)
                heard.Add(path);
            if (isOurs && !isAllowed)
                return false;
            work();
            return true;
        };
        try
        {
            SetupPage.Place(file, data, Wish(Shared, Good));
            data.OwnNames = ["YOUR NAME"];
            SetupPage.Sync(data);
            Assert.All(Directory.GetFileSystemEntries(Shared, "*", SearchOption.AllDirectories), path => Assert.Contains(path, heard));

            // It says no: nothing is lost, and it goes the next time.
            isAllowed = false;
            var before = Directory.GetFiles(Shared, "*", SearchOption.AllDirectories);
            data.OwnNames = ["Y. NAME"];
            SetupPage.Sync(data);
            Assert.NotNull(SetupPage.State(file, data).Waiting);
            Assert.True(data.Sync.HasUnsent);
            Assert.Equal(before, Directory.GetFiles(Shared, "*", SearchOption.AllDirectories));
            isAllowed = true;
            SetupPage.Sync(data);
            Assert.Null(SetupPage.State(file, data).Waiting);
            Assert.False(data.Sync.HasUnsent);
        }
        finally
        {
            SharedFiles.Coordinate = null;
        }
    }
}
