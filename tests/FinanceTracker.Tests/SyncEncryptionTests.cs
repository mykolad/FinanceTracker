using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>The files PCs share, encrypted with a passphrase.</summary>
public sealed class SyncEncryptionTests : IDisposable
{
    private const string Passphrase = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("ft-encrypt").FullName;
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-11-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose() => Directory.Delete(_folder, true);

    private Workspace Pc(params Models.Transaction[] rows)
    {
        var w = new Workspace(new StateStore(":memory:", () => _now));
        if (rows.Length > 0)
            TestWorkspace.Add(w, rows);
        w.Sync.Connect(_folder);
        return w;
    }

    private string? Sync(params Workspace[] pcs)
    {
        string? waiting = null;
        foreach (var w in pcs)
        {
            _now = _now.AddSeconds(1);
            var job = w.Sync.Prepare()!;
            job.Run();
            waiting = w.FinishSync(job).Waiting;
        }
        return waiting;
    }

    private static void Encrypt(Workspace w, string passphrase = Passphrase)
    {
        var (seal, key) = SyncEncryption.Create(passphrase, w.Sync.NextNumber());
        w.Sync.Encrypt(seal, key);
    }

    private static bool Unlock(Workspace w, string passphrase = Passphrase)
    {
        if (SyncEncryption.Open(w.Sync.Locked!, passphrase) is not { } key)
            return false;
        w.Sync.Unlock(w.Sync.Locked!, key);
        return true;
    }

    private string[] Files => Directory.GetFiles(_folder, "*.jsonl", SearchOption.AllDirectories);
    private string AllText => string.Join("\n", Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
    private int SealCount => Directory.GetFiles(_folder, "encryption-*.json").Length;

    // Some syncs with more than ten minutes between them.
    private void LetTimePass(params Workspace[] pcs)
    {
        for (var i = 0; i < 4; i++)
        {
            _now = _now.AddMinutes(11);
            Sync(pcs);
        }
    }

    private SyncFolderLook? Look(Workspace w) => SyncFolder.Look(_folder, w.Sync.OwnName);

    [Fact]
    public void Only_a_file_that_the_last_sync_did_not_see_is_news()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        IReadOnlySet<string> SyncAndSee(Workspace w)
        {
            _now = _now.AddSeconds(1);
            var job = w.Sync.Prepare()!;
            job.Run();
            w.FinishSync(job);
            return job.Names;
        }

        // What it wrote itself is none.
        var seen = SyncAndSee(a);
        Assert.False(SyncFolder.HasNews(_folder, seen));
        SyncAndSee(b);
        seen = SyncAndSee(b);
        Assert.False(SyncFolder.HasNews(_folder, seen));

        a.SetTag([a.Rows[0].Id], Tags.Private);
        Assert.False(SyncFolder.HasNews(_folder, seen));
        SyncAndSee(a);
        Assert.True(SyncFolder.HasNews(_folder, seen));
        seen = SyncAndSee(b);
        Assert.False(SyncFolder.HasNews(_folder, seen));
        Assert.Equal(Tags.Private, b.Rows[0].Tag);

        // A note about encryption counts too.
        Encrypt(a);
        Assert.True(SyncFolder.HasNews(_folder, seen));
        Assert.False(SyncFolder.HasNews(Path.Combine(_folder, "not there"), seen));
    }

    [Fact]
    public void A_look_at_a_folder_finds_the_data_of_another_pc_and_changes_nothing()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var fresh = new Workspace(new StateStore(":memory:", () => _now));
        Assert.Equal(new SyncFolderLook(false, false), Look(fresh));
        Assert.Equal(new SyncFolderLook(false, false), SyncFolder.Look(Path.Combine(_folder, "not there"), fresh.Sync.OwnName));

        Sync(a);
        var before = AllText;
        Assert.Equal(new SyncFolderLook(true, false), Look(fresh));
        // Its own files are no news.
        Assert.Equal(new SyncFolderLook(false, false), Look(a));

        Encrypt(a);
        Sync(a);
        Assert.Equal(new SyncFolderLook(true, true), Look(fresh));
        a.Sync.StopEncrypting();
        Sync(a);
        Assert.Equal(new SyncFolderLook(true, false), Look(fresh));
        Assert.NotEqual(before, AllText);
        before = AllText;
        Look(fresh);
        Assert.Equal(before, AllText);
        Assert.Null(fresh.Sync.Path);
    }

    [Fact]
    public void A_look_goes_by_names_alone_while_the_files_are_still_on_their_way()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
            File.WriteAllText(file, "");
        using var fresh = Pc();
        Assert.Equal(new SyncFolderLook(true, true), Look(fresh));
        // The sync can't ask for the passphrase yet, which the setup goes by.
        Sync(fresh);
        Assert.Null(fresh.Sync.Locked);
        Assert.False(fresh.Sync.IsEncrypted);
        Assert.True(fresh.Sync.IsKeyMissing);
    }

    // Two PCs with the same data in an encrypted folder. It is emptied, and the first one starts over there with a new key, as after a new installation.
    private Workspace SetUpAgain(Workspace old, bool isOldFirst)
    {
        foreach (var folder in Directory.GetDirectories(_folder))
            Directory.Delete(folder, true);
        foreach (var file in Directory.GetFiles(_folder))
            File.Delete(file);
        var w = Pc(Tx(-10, "QUIBBLE"), Tx(-20, "OTHER"));
        // Of two notes with the same number, the name of the key decides, and that is random.
        while (true)
        {
            var (seal, key) = SyncEncryption.Create(Passphrase, 1);
            if (old.Sync.InUse!.IsAfter(seal) != isOldFirst)
                continue;
            w.Sync.Encrypt(seal, key);
            Sync(w, w);
            return w;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_PC_with_the_key_from_before_asks_when_the_folder_was_set_up_again(bool isOldFirst, bool isPassphraseChanged)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        // Its own note then has a higher number than the new one.
        if (isPassphraseChanged)
            Encrypt(laptop);
        Sync(laptop, laptop);
        using var home = SetUpAgain(laptop, isOldFirst || isPassphraseChanged);
        var before = AllText;
        _now = _now.AddMinutes(1);
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);

        Sync(laptop);
        LetTimePass(laptop);
        Assert.Equal(home.Sync.InUse, laptop.Sync.Locked);
        // Nothing of it bothers the other PC, such as the note from before.
        Assert.Equal(before, AllText);
        Assert.Null(Sync(home));

        Assert.False(Unlock(laptop, "another passphrase"));
        Assert.True(Unlock(laptop));
        Assert.Null(Sync(laptop, home, laptop));
        Assert.Null(home.Sync.Locked);
        foreach (var w in new[] { home, laptop })
        {
            Assert.Equal(2, w.Rows.Count);
            Assert.Equal(Tags.Private, w.Rows.Single(r => r.Tx.Amount == -10).Tag);
        }
        LetTimePass(laptop, home);
        Assert.Null(Sync(laptop, home));
        Assert.Equal((1, home.Sync.InUse), (SealCount, laptop.Sync.InUse));

        // The keys from before are no part of it any more: turning it off needs no question.
        home.Sync.StopEncrypting();
        Assert.Null(Sync(home, laptop));
        Assert.Null(laptop.Sync.Locked);
        Assert.False(laptop.Sync.IsEncrypted);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("file")]
    [InlineData("note and end of the file")]
    [InlineData("all but the file's name")]
    public void Nothing_goes_to_a_folder_that_was_set_up_again_while_only_a_part_of_it_is_there(string missing)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        using var home = SetUpAgain(laptop, true);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var text = File.ReadAllText(note);
        // Not there at all, or only by its name.
        var file = Files.Single();
        var data = File.ReadAllText(file);
        if (missing != "file")
        {
            File.Delete(note);
            File.WriteAllText(file, missing == "note" ? data : missing == "note and end of the file" ? data[..12] : "");
        }
        else
        {
            File.WriteAllText(note, "");
            Directory.Delete(Path.Combine(_folder, home.Sync.OwnName), true);
        }
        var before = AllText;
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        Assert.NotNull(Sync(laptop));
        Assert.Null(laptop.Sync.Locked);
        Assert.Equal(before, AllText);
        // Nor once that is out of sight again.
        foreach (var f in Directory.GetFiles(_folder, "*.json*", SearchOption.AllDirectories))
            File.Delete(f);
        Assert.NotNull(Sync(laptop));
        Assert.Equal("", AllText);

        File.WriteAllText(note, text);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, data);
        Sync(laptop);
        Assert.True(Unlock(laptop));
        Assert.Null(Sync(laptop));
        Assert.Equal(2, laptop.Rows.Count);
    }

    // The other PC's folder was emptied once more, so what this one waits for never comes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_PC_that_waits_in_vain_goes_on_once_the_same_folder_is_chosen_again(bool isOff)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        using (SetUpAgain(laptop, true))
            Sync(laptop);
        foreach (var f in Directory.GetFiles(_folder, "*.json*", SearchOption.AllDirectories))
            File.Delete(f);
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        for (var i = 0; i < 3; i++)
            Assert.Contains("choose the same folder again", Sync(laptop), StringComparison.Ordinal);
        Assert.Equal("", AllText);

        if (isOff)
            laptop.Sync.Disconnect();
        laptop.Sync.Connect(_folder, asks: true);
        Assert.Null(Sync(laptop, laptop));
        using var other = Pc();
        Sync(other);
        Assert.True(Unlock(other));
        Assert.Null(Sync(other));
        Assert.Equal(Tags.Private, other.Rows.Single().Tag);
        Assert.DoesNotContain("QUIBBLE", AllText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_set_up_again_while_a_sync_runs_gets_nothing_either()
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        Workspace? home = null;
        var before = "";
        var job = laptop.Sync.Prepare()!;
        job.Received = () => (home, before) = (SetUpAgain(laptop, true), AllText);
        job.Run();
        Assert.NotNull(laptop.FinishSync(job).Waiting);
        Assert.Equal(before, AllText);
        Sync(laptop);
        Assert.True(Unlock(laptop));
        Assert.Null(Sync(laptop, home!));
        home!.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_PC_that_waited_for_the_passphrase_from_before_asks_for_the_new_one(bool hadAKey)
    {
        using var first = Pc(Tx(-10, "QUIBBLE"));
        using var laptop = Pc();
        Encrypt(first);
        Sync(first, first, laptop);
        if (hadAKey)
        {
            Unlock(laptop);
            Sync(laptop);
        }
        Encrypt(first, "another passphrase");
        Encrypt(first, "yet another passphrase");
        Sync(first, laptop);
        Assert.Equal(first.Sync.InUse, laptop.Sync.Locked);
        using var home = SetUpAgain(first, true);
        Sync(laptop);
        Assert.Equal(home.Sync.InUse, laptop.Sync.Locked);
        Assert.True(Unlock(laptop));
        Assert.Null(Sync(laptop, home, laptop));
        Assert.Equal((2, 2), (laptop.Rows.Count, home.Rows.Count));
        home.Sync.StopEncrypting();
        Assert.Null(Sync(home, laptop));
        Assert.Null(laptop.Sync.Locked);
    }

    [Fact]
    public void A_PC_from_when_the_folder_was_readable_again_asks_too()
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        laptop.Sync.StopEncrypting();
        Sync(laptop, laptop);
        foreach (var d in Directory.GetDirectories(_folder))
            Directory.Delete(d, true);
        foreach (var f in Directory.GetFiles(_folder))
            File.Delete(f);
        using var home = Pc(Tx(-20, "OTHER"));
        Encrypt(home);
        Sync(home);
        var before = AllText;
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        Sync(laptop);
        Assert.Equal(before, AllText);
        Assert.Equal(home.Sync.InUse, laptop.Sync.Locked);
    }

    // The first PC's folder was made readable. Another one starts over there with encryption, and of that only one file is seen, by its name or its beginning.
    [Theory]
    [InlineData("")]
    [InlineData("{\"encr")]
    [InlineData("{\"encrypted\":1")]
    public void Nothing_readable_goes_to_a_folder_that_may_be_encrypted_again(string beginning)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        laptop.Sync.StopEncrypting();
        Sync(laptop, laptop);
        foreach (var d in Directory.GetDirectories(_folder))
            Directory.Delete(d, true);
        foreach (var f in Directory.GetFiles(_folder))
            File.Delete(f);
        using var home = Pc(Tx(-10, "QUIBBLE"), Tx(-20, "OTHER"));
        Encrypt(home);
        Sync(home);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var (noteText, file) = (File.ReadAllText(note), Files.Single());
        var data = File.ReadAllText(file);
        File.Delete(note);
        File.WriteAllText(file, beginning);
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        Assert.NotNull(Sync(laptop));
        // Out of sight again.
        File.Delete(file);
        for (var i = 0; i < 3; i++)
            Assert.NotNull(Sync(laptop));
        Assert.Equal("", AllText);

        File.WriteAllText(note, noteText);
        File.WriteAllText(file, data);
        Sync(laptop);
        Assert.Equal(home.Sync.InUse, laptop.Sync.Locked);
        Assert.True(Unlock(laptop));
        Assert.Null(Sync(laptop, home));
        Assert.DoesNotContain("QUIBBLE", AllText, StringComparison.Ordinal);
        Assert.Equal((2, 2), (laptop.Rows.Count, home.Rows.Count));
    }

    // Choosing the same folder again isn't enough here, as something in it was encrypted for certain. Then the user is told to encrypt it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_readable_folder_where_an_encrypted_file_never_arrives_can_be_encrypted_to_go_on(bool isGone)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        laptop.Sync.StopEncrypting();
        Sync(laptop, laptop);
        foreach (var f in Directory.GetFiles(_folder, "*.json*", SearchOption.AllDirectories))
            File.Delete(f);
        var other = Directory.CreateDirectory(Path.Combine(_folder, "device-other")).FullName;
        File.WriteAllText(Path.Combine(other, "000001-aaaaaaaa.jsonl"), "{\"encrypted\":1");
        Sync(laptop);
        if (isGone)
            Directory.Delete(other, true);
        var before = AllText;
        Assert.Contains("encrypt the sync folder in Settings", Sync(laptop), StringComparison.Ordinal);
        laptop.Sync.Connect(_folder, asks: true);
        Assert.Contains("encrypt the sync folder in Settings", Sync(laptop), StringComparison.Ordinal);
        Assert.Equal(before, AllText);

        var (seal, key) = SyncEncryption.Create(Passphrase, laptop.Sync.NextNumber());
        var job = laptop.Sync.PrepareEncrypting(seal, key, isAnyway: true);
        job.Run();
        Assert.True(laptop.Sync.Finish(job));
        // The file itself is still mentioned while it is there, but holds nothing up.
        Assert.Equal(isGone, Sync(laptop) is null);
        using var fresh = Pc();
        Sync(fresh);
        Assert.True(Unlock(fresh));
        Assert.Equal(isGone, Sync(fresh) is null);
        Assert.Single(fresh.Rows);
        Assert.DoesNotContain("QUIBBLE", AllText, StringComparison.Ordinal);
    }

    // The whole file was seen, and its note has a lower number than the one that said "readable".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choosing_a_folder_again_that_may_be_encrypted_sends_nothing_readable_unasked(bool isAllowed)
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        laptop.Sync.StopEncrypting();
        Sync(laptop, laptop);
        foreach (var d in Directory.GetDirectories(_folder))
            Directory.Delete(d, true);
        foreach (var f in Directory.GetFiles(_folder))
            File.Delete(f);
        using var home = Pc(Tx(-20, "OTHER"));
        Encrypt(home);
        Sync(home);
        File.Delete(Directory.GetFiles(_folder, "encryption-*.json").Single());
        Sync(laptop);
        Directory.Delete(Path.Combine(_folder, home.Sync.OwnName), true);
        Assert.Contains("choose the same folder again", Sync(laptop), StringComparison.Ordinal);

        laptop.Sync.Connect(_folder, asks: true);
        for (var i = 0; i < 2; i++)
            Assert.Contains("until you say whether to encrypt it", Sync(laptop), StringComparison.Ordinal);
        Assert.True(laptop.Sync.IsHeld);
        Assert.Equal("", AllText);
        if (isAllowed)
            laptop.Sync.SendReadable();
        else
            Encrypt(laptop);
        Assert.Null(Sync(laptop, laptop));
        Assert.Equal(isAllowed, AllText.Contains("QUIBBLE", StringComparison.Ordinal));
        Assert.Equal(1, SealCount);
    }

    [Fact]
    public void A_PC_goes_on_by_itself_when_its_own_note_was_only_out_of_sight()
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var text = File.ReadAllText(note);
        using var home = SetUpAgain(laptop, true);
        Sync(laptop);
        Assert.NotNull(laptop.Sync.Locked);
        File.WriteAllText(note, text);
        Sync(laptop);
        Assert.Null(laptop.Sync.Locked);
        Assert.True(laptop.Sync.IsEncrypted);
    }

    [Fact]
    public void A_key_is_missing_when_the_files_come_before_the_note()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        Assert.False(a.Sync.IsKeyMissing);
        var note = Assert.Single(Directory.GetFiles(_folder, "encryption-*.json"));
        var text = File.ReadAllText(note);
        File.Delete(note);
        using var fresh = Pc();
        Assert.Equal(new SyncFolderLook(true, false), Look(fresh));
        Sync(fresh);
        Assert.True(fresh.Sync.IsKeyMissing);

        File.WriteAllText(note, text);
        Sync(fresh);
        Assert.NotNull(fresh.Sync.Locked);
        Assert.False(fresh.Sync.IsKeyMissing);
        Assert.True(Unlock(fresh));
        Assert.False(fresh.Sync.IsKeyMissing);
    }

    [Fact]
    public void Old_files_are_only_mentioned_where_there_were_some()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        // As in the setup: nothing goes to the new folder before it is encrypted.
        a.Sync.Connect(_folder, asks: true);
        Sync(a);
        Assert.Empty(Files);
        Encrypt(a);
        Assert.Null(Sync(a));
        Assert.True(a.Sync.IsEncrypted);
        Assert.NotEmpty(Files);
        Assert.False(a.Sync.TellsOfOldFiles);

        // A new passphrase leaves the files made with the one before.
        Encrypt(a, "another long passphrase");
        Sync(a);
        Assert.True(a.Sync.TellsOfOldFiles);
        LetTimePass(a);
        Assert.False(a.Sync.TellsOfOldFiles);
    }

    [Fact]
    public void An_old_file_that_arrives_after_the_switch_is_mentioned()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE"));
        a.Sync.Connect(_folder, asks: true);
        Encrypt(a);
        Sync(a);
        Assert.False(a.Sync.TellsOfOldFiles);
        var late = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "device-late")).FullName, "000001-aaaaaaaa.jsonl");
        var other = Directory.CreateTempSubdirectory("ft-late").FullName;
        b.Sync.Connect(other);
        b.Sync.Sync();
        File.Copy(Directory.GetFiles(other, "*.jsonl", SearchOption.AllDirectories).First(), late);
        var whole = File.ReadAllText(late);
        // Also while it isn't there in full, and only half written.
        File.WriteAllText(late, whole[..^20]);
        Sync(a);
        Assert.True(a.Sync.TellsOfOldFiles);
        File.Move(late, late + ".tmp");
        Sync(a);
        Assert.True(a.Sync.TellsOfOldFiles);
        File.Delete(late + ".tmp");
        Sync(a);
        Assert.False(a.Sync.TellsOfOldFiles);
        File.WriteAllText(late, whole);
        Sync(a);
        Assert.True(a.Sync.TellsOfOldFiles);
        Directory.Delete(other, true);
    }

    [Fact]
    public void A_PC_that_joins_an_encrypted_folder_without_old_files_is_not_told_of_any()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        a.Sync.Connect(_folder, asks: true);
        Encrypt(a);
        Sync(a);
        using var b = Pc();
        Sync(b);
        Assert.True(Unlock(b));
        Assert.Null(Sync(b));
        Assert.True(b.Sync.HasOldFiles);
        Assert.False(b.Sync.TellsOfOldFiles);
        Assert.Equal("QUIBBLE", b.Row(0).Tx.Description);
    }

    [Fact]
    public void Once_encrypted_nothing_in_the_folder_can_be_read_and_both_PCs_go_on()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        Assert.Contains("QUIBBLE", AllText);

        Encrypt(a);
        Sync(a);
        Assert.True(a.Sync.IsEncrypted);
        // The old files are there for a while, until OneDrive has sent the new ones.
        Assert.True(a.Sync.HasOldFiles);
        Assert.Contains("QUIBBLE", AllText);

        Assert.Contains("passphrase", Sync(b));
        Assert.False(Unlock(b, "something else"));
        Assert.NotNull(b.Sync.Locked);
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        var before = Files.Length;
        Sync(b);
        Assert.Equal(before, Files.Length);

        Assert.True(Unlock(b));
        Assert.Null(Sync(b));
        Sync(a);
        Assert.Equal(TestWorkspace.Takeaway, a.Row(0).CategoryId);
        LetTimePass(a, b);
        Assert.DoesNotContain("QUIBBLE", AllText);
        Assert.DoesNotContain("takeaway", AllText);
        Assert.False(a.Sync.HasOldFiles || b.Sync.HasOldFiles);

        a.SetTag(["r0"], Tags.Private);
        Assert.Null(Sync(a, b));
        Assert.Equal(Tags.Private, b.Row(0).Tag);
        Assert.All(Files, f => Assert.Contains("\"encrypted\"", File.ReadLines(f).First()));
    }

    [Fact]
    public void A_new_PC_gets_everything_with_the_passphrase_and_nothing_without()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        Encrypt(a);
        Sync(a);
        LetTimePass(a);
        using var c = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Assert.Contains("passphrase", Sync(c));
        Assert.DoesNotContain(c.Rows, r => r.Tx.Description == "QUIBBLE");
        Assert.DoesNotContain("ZORBLE", AllText);
        Assert.True(Unlock(c));
        Sync(c, a, c);
        Assert.Contains(c.Rows, r => r.Tx.Description is "QUIBBLE" or "ZORBLE");
        Assert.Equal(c.Rows.Select(r => r.Tx.Description), a.Rows.Select(r => r.Tx.Description));
    }

    [Fact]
    public void What_a_PC_wrote_before_it_heard_of_it_goes_on_to_the_others_and_its_file_goes()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b, a);
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        // Both work at the same time: the file of one arrives only once the other has encrypted the folder.
        var (job, before) = (b.Sync.Prepare()!, Files);
        job.Run();
        var late = Files.Except(before).Single();
        var hidden = late + ".later";
        File.Move(late, hidden);
        b.FinishSync(job);
        Encrypt(a);
        Sync(a);
        LetTimePass(a);
        File.Move(hidden, late);
        LetTimePass(a);
        Assert.Equal(TestWorkspace.Takeaway, a.Row(0).CategoryId);
        Assert.False(File.Exists(late));

        using var c = Pc();
        Sync(c);
        Unlock(c);
        Sync(c);
        Assert.Equal(TestWorkspace.Takeaway, c.Row(0).CategoryId);
    }

    [Fact]
    public void A_change_while_it_is_switched_on_is_not_lost()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b);
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(b);
        // Runs in the background while the user enters a passphrase.
        var job = a.Sync.Prepare()!;
        job.Run();
        Encrypt(a);
        a.FinishSync(job);
        LetTimePass(a);
        Assert.DoesNotContain("QUIBBLE", AllText);
        using var c = Pc();
        Sync(c);
        Unlock(c);
        Sync(c);
        Assert.Equal(TestWorkspace.Takeaway, c.Row(0).CategoryId);
    }

    [Fact]
    public void Another_passphrase_means_another_key_and_the_old_one_opens_nothing_any_more()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        LetTimePass(a, b);
        Encrypt(a, "a brand new passphrase");
        Sync(a);
        Assert.Contains("passphrase", Sync(b));
        Assert.False(Unlock(b));
        Assert.True(Unlock(b, "a brand new passphrase"));
        LetTimePass(b, a);
        Assert.Equal(1, SealCount);
        using var c = Pc();
        Sync(c);
        Assert.False(Unlock(c));
        Assert.True(Unlock(c, "a brand new passphrase"));
        Assert.Null(Sync(c));
        Assert.Single(c.Rows);
    }

    [Fact]
    public void Made_readable_again_every_PC_goes_along_without_being_asked()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        b.Sync.StopEncrypting();
        Sync(b);
        Assert.Null(Sync(a));
        LetTimePass(a, b);
        Assert.False(a.Sync.IsEncrypted || b.Sync.IsEncrypted);
        Assert.All(Files, f => Assert.DoesNotContain("\"encrypted\"", File.ReadLines(f).First()));
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(a, b);
        Assert.Equal(TestWorkspace.Takeaway, b.Row(0).CategoryId);
        using var c = Pc();
        Assert.Null(Sync(c));
        Assert.Single(c.Rows);
    }

    [Fact]
    public void The_passphrase_in_use_can_be_checked_before_it_is_switched_off()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Assert.Null(a.Sync.InUse);
        Encrypt(a);
        Assert.Null(SyncEncryption.Open(a.Sync.InUse!, "something else"));
        Assert.NotNull(SyncEncryption.Open(a.Sync.InUse!, Passphrase));
        Encrypt(a, "a brand new passphrase");
        Assert.Null(SyncEncryption.Open(a.Sync.InUse!, Passphrase));
        Assert.NotNull(SyncEncryption.Open(a.Sync.InUse!, "a brand new passphrase"));
    }

    [Fact]
    public void Nobody_without_the_key_can_make_the_PCs_write_readable_files()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        LetTimePass(a);
        SyncJob.Write(_folder, SyncEncryption.Off([new SyncKey("other", new byte[32])], 9));
        SyncJob.Write(_folder, new SyncSeal(1, 10, null));
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(a);
        Assert.True(a.Sync.IsEncrypted);
        Assert.DoesNotContain("QUIBBLE", AllText);
        Assert.DoesNotContain("takeaway", AllText);
    }

    [Fact]
    public void Two_PCs_that_encrypt_it_at_the_same_time_settle_on_one_key()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Sync(a, b, a);
        var (first, firstKey) = SyncEncryption.Create("the first passphrase", 1);
        var (second, secondKey) = SyncEncryption.Create("the second passphrase", 1);
        Assert.True(a.Sync.Encrypt(first, firstKey));
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        File.Move(note, note + ".later");
        Assert.True(b.Sync.Encrypt(second, secondKey));
        File.Move(note + ".later", note);
        Assert.Equal(2, SealCount);
        Sync(a, b, a, b);
        var (locked, other, passphrase) = a.Sync.Locked is not null ? (a, b, "the second passphrase") : (b, a, "the first passphrase");
        Assert.Null(other.Sync.Locked);
        Assert.True(Unlock(locked, passphrase));
        LetTimePass(a, b);
        Assert.Null(Sync(a, b));
        Assert.Equal(1, SealCount);
        Assert.Equal(a.Rows.Select(r => r.Id), b.Rows.Select(r => r.Id));
        Assert.Single(Files.Select(f => SyncEncryption.HeadOf(File.ReadLines(f).First())?.Key).Distinct());
    }

    [Fact]
    public void Without_the_note_about_the_key_nothing_readable_is_written()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        File.Move(note, note + ".later");
        using var c = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Assert.Contains("hasn't arrived", Sync(c));
        Assert.DoesNotContain("ZORBLE", AllText);
        // The PC that has the key puts it back.
        Sync(a);
        Sync(c);
        Assert.True(Unlock(c));
    }

    [Fact]
    public void Nothing_is_written_while_a_note_or_what_comes_with_it_is_still_on_its_way()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var text = File.ReadAllText(note);
        File.WriteAllText(note, text[..20]);
        using var c = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Assert.Contains("hasn't arrived", Sync(c));
        Assert.Empty(Files);
        Assert.False(TryEncrypt(c));
        File.WriteAllText(note, text);
        Assert.Contains("passphrase", Sync(c));

        // Turned off, and on again by another PC: its first file is there before its note.
        Unlock(c);
        Sync(a, c);
        a.Sync.StopEncrypting();
        Sync(a, c, a);
        LetTimePass(a, c);
        Encrypt(a, "a brand new passphrase");
        var next = Directory.GetFiles(_folder, "encryption-*.json").Single(f => !f.Contains("off"));
        Sync(a);
        File.Move(next, next + ".later");
        c.SetCategory(["r0"], TestWorkspace.Takeaway);
        var before = Files.Length;
        Assert.Contains("hasn't arrived", Sync(c));
        Assert.Equal(before, Files.Length);
        Assert.False(TryEncrypt(c));
        File.Move(next + ".later", next);
        Sync(c);
        Assert.True(Unlock(c, "a brand new passphrase"));
    }

    private static bool TryEncrypt(Workspace w)
    {
        var (seal, key) = SyncEncryption.Create(Passphrase, w.Sync.NextNumber());
        return w.Sync.Encrypt(seal, key);
    }

    [Fact]
    public void Without_its_key_a_PC_does_not_believe_that_the_files_are_readable_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        LetTimePass(a);
        a.Sync.Unprotect = _ => throw new System.Security.Cryptography.CryptographicException();
        SyncJob.Write(_folder, new SyncSeal(1, 5, null));
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Assert.Contains("asks you", Sync(a));
        Assert.DoesNotContain("takeaway", AllText);
        a.Sync.Unprotect = key => key;
        Assert.True(TryEncrypt(a));
        Assert.Null(Sync(a));
        // Nor after connecting again, as it still has the key to what the folder holds.
        a.Sync.Connect(_folder);
        Sync(a);
        Assert.True(a.Sync.IsEncrypted);
        Assert.DoesNotContain("takeaway", AllText);
    }

    [Fact]
    public void A_readable_file_that_OneDrive_brings_back_is_removed_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (old, text) = (Files.Single(), File.ReadAllText(Files.Single()));
        Encrypt(a);
        LetTimePass(a);
        Assert.False(File.Exists(old) || a.Sync.HasOldFiles);
        File.WriteAllText(old, text);
        // After the app was started again, or at once when it is a name that was never looked at.
        LetTimePass(a);
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void A_readable_change_found_while_locked_goes_on_after_the_passphrase_was_entered_meanwhile()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        using var old = Pc();
        Sync(a, b, old);
        old.SetCategory(["r0"], TestWorkspace.Takeaway);
        var (late, before) = (old.Sync.Prepare()!, Files);
        late.Run();
        var file = Files.Except(before).Single();
        File.Move(file, file + ".later");
        Encrypt(a);
        Sync(a, b);
        File.Move(file + ".later", file);
        var job = b.Sync.Prepare()!;
        job.Run();
        Assert.True(Unlock(b));
        b.FinishSync(job);
        Assert.Null(b.Sync.Locked);
        LetTimePass(b);
        using var c = Pc();
        Sync(c);
        Unlock(c);
        Sync(c);
        Assert.Equal(TestWorkspace.Takeaway, c.Row(0).CategoryId);
    }

    [Fact]
    public void Old_files_are_not_removed_by_a_PC_that_has_just_heard_of_another_change()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b);
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        b.Sync.StopEncrypting();
        // Time for a to remove what was readable before, but by now the encrypted files are the old ones.
        _now = _now.AddMinutes(11);
        var encrypted = Files.Where(f => SyncEncryption.HeadOf(File.ReadLines(f).First()) is not null).ToList();
        Sync(a);
        Assert.All(encrypted, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void Other_PCs_hear_of_no_key_that_this_one_could_not_keep()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        a.Sync.Protect = _ => throw new System.Security.Cryptography.CryptographicException();
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => TryEncrypt(a));
        Assert.Equal(0, SealCount);
        Assert.False(a.Sync.IsEncrypted);
    }

    [Fact]
    public void Two_PCs_that_stop_encrypting_at_the_same_time_do_not_write_over_each_other()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a);
        LetTimePass(a);
        Encrypt(a, "a brand new passphrase");
        Sync(a, b);
        Unlock(b, "a brand new passphrase");
        Sync(b, a);
        LetTimePass(a, b);
        // The first has an older key too, so the two don't say the same.
        var (one, other) = (a.Sync.PrepareStopping()!, b.Sync.PrepareStopping()!);
        one.Run();
        // Neither has heard of the other.
        var note = Directory.GetFiles(_folder, "encryption-*-off-*.json").Single();
        File.Move(note, note + ".later");
        other.Run();
        File.Move(note + ".later", note);
        Assert.True(a.Sync.Finish(one) && b.Sync.Finish(other));
        Assert.Equal(3, SealCount);
        LetTimePass(a, b);
        Assert.Null(Sync(a, b));
        Assert.Equal(1, SealCount);
        Assert.False(a.Sync.IsEncrypted || b.Sync.IsEncrypted);
    }

    [Fact]
    public void A_PC_that_missed_a_new_passphrase_asks_before_it_believes_that_the_files_are_readable()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        LetTimePass(a, b);
        Encrypt(a, "a brand new passphrase");
        Sync(a);
        LetTimePass(a);
        // Only has the new key.
        using var c = Pc();
        Sync(c);
        Unlock(c, "a brand new passphrase");
        Sync(c);
        Assert.True(c.Sync.StopEncrypting());
        LetTimePass(c, a);
        Assert.Equal(1, SealCount);

        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        var before = Files.Length;
        Assert.Contains("asks you", Sync(b));
        Assert.Equal(before, Files.Length);
        b.Sync.AcceptReadable(b.Sync.Locked!);
        Assert.Null(Sync(b));
        Sync(a);
        Assert.Equal(TestWorkspace.Takeaway, a.Row(0).CategoryId);
    }

    [Fact]
    public void What_was_seen_in_the_folder_still_counts_when_OneDrive_shows_it_no_longer()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a, b);
        Encrypt(a);
        Sync(a);
        Assert.Contains("passphrase", Sync(b));
        var hidden = Files.Where(f => SyncEncryption.HeadOf(File.ReadLines(f).First()) is not null).Append(Directory.GetFiles(_folder, "encryption-*.json").Single()).ToList();
        foreach (var f in hidden)
            File.Move(f, f + ".later");
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        var before = Files;
        Assert.Contains("passphrase", Sync(b));
        Assert.Equal(before, Files);
        Assert.False(TryEncrypt(b));
        Assert.True(Unlock(b));
        Assert.Null(Sync(b));
        Assert.NotNull(SyncEncryption.HeadOf(File.ReadLines(Files.Except(before).Single()).First()));
    }

    [Fact]
    public void Connected_again_with_the_key_a_PC_waits_for_the_note_each_time()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        File.Move(note, note + ".later");
        // In another place, so that nothing is known of it.
        var moved = Path.Combine(_folder, "moved");
        Directory.CreateDirectory(moved);
        foreach (var d in Directory.GetDirectories(_folder, "device-*"))
            Directory.Move(d, Path.Combine(moved, Path.GetFileName(d)));
        a.Sync.Connect(moved);
        for (var i = 0; i < 3; i++)
            Assert.Contains("hasn't arrived", Sync(a));
        Assert.Single(Files);
        File.Move(note + ".later", Path.Combine(moved, Path.GetFileName(note)));
        Assert.Null(Sync(a));
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Fact]
    public void Of_two_notes_with_one_number_the_one_still_arriving_is_waited_for_if_it_would_count()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        var (off, changed) = (a.Sync.PrepareStopping()!, SyncEncryption.Create("a brand new passphrase", b.Sync.NextNumber()));
        off.Run();
        File.WriteAllText(Path.Combine(_folder, changed.Seal.FileName), "{\"vers");
        Assert.Contains("hasn't arrived", Sync(b));
        Assert.False(b.Sync.StopEncrypting());
        Assert.DoesNotContain("QUIBBLE", AllText);
        SyncJob.Write(_folder, changed.Seal);
        Assert.Contains("passphrase", Sync(b));
    }

    [Fact]
    public void A_file_that_looks_empty_for_a_while_is_not_taken_for_an_old_one()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        Encrypt(a);
        Sync(a);
        var file = Files.Single(f => SyncEncryption.HeadOf(File.ReadLines(f).First()) is not null);
        var text = File.ReadAllText(file);
        foreach (var part in new[] { "", text[..15] })
        {
            File.WriteAllText(file, part);
            LetTimePass(a);
            Assert.True(File.Exists(file));
        }
        File.WriteAllText(file, text);
        LetTimePass(a);
        Assert.Equal(file, Files.Single());
    }

    [Fact]
    public void Connected_to_the_same_folder_again_it_is_still_encrypted_although_OneDrive_shows_nothing()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Sync(a);
        Encrypt(a);
        Sync(a, b);
        foreach (var f in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
            File.Delete(f);
        a.Sync.Disconnect();
        a.Sync.Connect(_folder + Path.DirectorySeparatorChar);
        Sync(a);
        Assert.True(a.Sync.IsEncrypted);
        // This one never had the key.
        b.Sync.Connect(_folder);
        Assert.Contains("passphrase", Sync(b));
        Assert.DoesNotContain("QUIBBLE", AllText);
        Sync(a);
        Assert.Equal(1, SealCount);
    }

    [Fact]
    public void The_question_stays_until_it_is_answered()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Encrypt(a);
        Sync(a);
        Assert.Contains("passphrase", Sync(b));
        File.Delete(Directory.GetFiles(_folder, "encryption-*.json").Single());
        SyncJob.Write(_folder, new SyncSeal(1, 5, null));
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains("asks you", Sync(b));
            Assert.NotNull(b.Sync.Locked);
        }
        b.Sync.Connect(_folder);
        Assert.Contains("asks you", Sync(b));
        Assert.DoesNotContain("ZORBLE", AllText);
        b.Sync.AcceptReadable(b.Sync.Locked!);
        Sync(b);
        Assert.Contains("ZORBLE", AllText);
    }

    [Fact]
    public void Stopped_right_after_the_note_was_written_everything_is_still_written_anew()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        a.Sync.PrepareEncrypting(seal, key).Run();
        LetTimePass(a);
        Assert.DoesNotContain("QUIBBLE", AllText);
        using var b = Pc();
        Sync(b);
        Unlock(b);
        Sync(b);
        Assert.Single(b.Rows);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stopped_around_writing_the_note_nothing_readable_goes_out_although_it_is_not_there(bool isWritten)
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        var job = a.Sync.PrepareEncrypting(seal, key);
        if (isWritten)
        {
            job.Run();
            File.Delete(Directory.GetFiles(_folder, "encryption-*.json").Single());
        }
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        var before = Files;
        Sync(a);
        Assert.All(Files.Except(before), f => Assert.NotNull(SyncEncryption.HeadOf(File.ReadLines(f).First())));
        LetTimePass(a);
        Assert.True(a.Sync.IsEncrypted);
        Assert.Equal(1, SealCount);
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Fact]
    public void When_the_note_can_not_be_written_all_stays_as_it_was()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        var moved = _folder + "-away";
        Directory.Move(_folder, moved);
        Assert.ThrowsAny<IOException>(() => a.Sync.Encrypt(seal, key));
        Directory.Move(moved, _folder);
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Assert.Null(Sync(a));
        Assert.False(a.Sync.IsEncrypted);
        Assert.All(Files, f => Assert.Null(SyncEncryption.HeadOf(File.ReadLines(f).First())));
    }

    [Fact]
    public void A_note_that_arrives_while_the_files_are_read_stops_the_sending()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        var job = a.Sync.Prepare()!;
        job.Received = () => SyncJob.Write(_folder, SyncEncryption.Create(Passphrase, 1).Seal);
        job.Run();
        a.FinishSync(job);
        Assert.Empty(Files);
        Assert.Contains("passphrase", Sync(a));
        Assert.True(Unlock(a));
        Sync(a);
        Assert.Single(Files);
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Theory]
    [InlineData("{\"number\":9}")]
    [InlineData("{\"version\":0,\"number\":9}")]
    [InlineData("{\"version\":-1,\"number\":9}")]
    public void A_note_in_a_form_that_never_was_changes_nothing(string text)
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        File.WriteAllText(Path.Combine(_folder, "encryption-0009-off.json"), text);
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Assert.Contains("hasn't arrived", Sync(a));
        Assert.True(a.Sync.IsEncrypted);
        Assert.Single(Files);
    }

    [Fact]
    public void An_old_key_is_no_proof_that_the_files_are_readable_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        a.Sync.Encrypt(seal, key);
        Encrypt(a, "a brand new passphrase");
        Sync(a);
        SyncJob.Write(_folder, SyncEncryption.Off([key], 7));
        Assert.Contains("asks you", Sync(a));
        Assert.True(a.Sync.IsEncrypted);
    }

    [Fact]
    public void A_key_seen_once_is_remembered_for_the_proof_when_its_note_is_gone()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        a.Sync.Encrypt(seal, key);
        Sync(a);
        var changed = SyncEncryption.Create("a brand new passphrase", 2).Seal;
        SyncJob.Write(_folder, changed);
        // By somebody who was shut out.
        SyncJob.Write(_folder, SyncEncryption.Off([key], 3));
        Assert.Contains("asks you", Sync(a));
        File.Delete(Path.Combine(_folder, changed.FileName));
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        for (var i = 0; i < 2; i++)
            Assert.Contains("asks you", Sync(a));
        a.Sync.Connect(_folder);
        Assert.Contains("asks you", Sync(a));
        Assert.Single(Files);
        // Once answered it isn't asked again.
        a.Sync.AcceptReadable(a.Sync.Locked!);
        Assert.Null(Sync(a));
        a.Sync.Connect(_folder);
        Assert.Null(Sync(a));
        Assert.False(a.Sync.IsEncrypted);
    }

    [Fact]
    public void A_new_PC_asks_too_when_it_sees_that_the_folder_was_encrypted_just_before()
    {
        SyncJob.Write(_folder, SyncEncryption.Create(Passphrase, 1).Seal);
        SyncJob.Write(_folder, new SyncSeal(1, 2, null));
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Assert.Contains("asks you", Sync(a));
        Assert.Empty(Files);
    }

    [Fact]
    public void A_renamed_copy_of_an_old_note_goes_and_a_note_can_not_name_another_file()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var first = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var copy = first.Replace(".json", "-LAPTOP.json");
        File.Copy(first, copy);
        var outside = Path.Combine(Path.GetDirectoryName(_folder)!, Path.GetFileName(_folder) + "-outside.json");
        File.WriteAllText(outside, "kept");
        var (seal, _) = SyncEncryption.Create(Passphrase, 0);
        File.WriteAllText(Path.Combine(_folder, "encryption-0000-x.json"), System.Text.Json.JsonSerializer.Serialize(seal with { Key = "/../../" + Path.GetFileName(_folder) + "-outside" }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        Encrypt(a, "a brand new passphrase");
        LetTimePass(a);
        Assert.True(File.Exists(outside));
        File.Delete(outside);
        Assert.False(File.Exists(copy) || File.Exists(first));
    }

    [Fact]
    public void Encrypted_files_without_their_note_are_reason_enough_to_ask()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        File.Delete(Directory.GetFiles(_folder, "encryption-*.json").Single());
        SyncJob.Write(_folder, new SyncSeal(1, 2, null));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        for (var i = 0; i < 2; i++)
        {
            Assert.Contains("asks you", Sync(b));
            Assert.NotNull(b.Sync.Locked);
        }
        Assert.Single(Files);
        b.Sync.AcceptReadable(b.Sync.Locked!);
        Sync(b);
        Assert.Contains("ZORBLE", AllText);
    }

    [Fact]
    public void The_beginning_of_an_encrypted_file_still_counts_when_it_is_out_of_sight_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Encrypt(a);
        Sync(a);
        var (note, file) = (Directory.GetFiles(_folder, "encryption-*.json").Single(), Files.Single());
        var (noteText, text) = (File.ReadAllText(note), File.ReadAllText(file));
        File.Delete(note);
        File.WriteAllText(file, text[..20]);
        Assert.Contains("arrived", Sync(b));
        File.Delete(file);
        Assert.Contains("arrived", Sync(b));
        b.Sync.Connect(_folder);
        Assert.Contains("arrived", Sync(b));
        Assert.Empty(Files);
        Assert.False(TryEncrypt(b));
        Assert.Contains("arrived", Sync(b));
        Assert.Equal(0, SealCount);
        File.WriteAllText(note, noteText);
        Assert.Contains("passphrase", Sync(b));
        Assert.True(Unlock(b));
        Assert.Null(Sync(b));
        Assert.DoesNotContain("ZORBLE", AllText);
    }

    [Theory]
    [InlineData("{\"encrypted\":1", true)]
    [InlineData("{\"encrypted\":1", false)]
    [InlineData("", false)]
    public void A_file_that_never_comes_does_not_keep_the_user_from_encrypting(string beginning, bool isGone)
    {
        var other = Directory.CreateDirectory(Path.Combine(_folder, "device-other")).FullName;
        File.WriteAllText(Path.Combine(other, "000001-aaaaaaaa.jsonl"), beginning);
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        if (isGone)
            Directory.Delete(other, true);
        Assert.Contains("arrived", Sync(a));
        Assert.False(TryEncrypt(a));
        Assert.True(a.Sync.IsWaitingForFiles);
        var (seal, key) = SyncEncryption.Create(Passphrase, a.Sync.NextNumber());
        var job = a.Sync.PrepareEncrypting(seal, key, isAnyway: true);
        job.Run();
        Assert.True(a.Sync.Finish(job));
        Sync(a);
        Assert.Equal(isGone ? 1 : 2, Files.Length);
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Fact]
    public void What_was_decided_before_a_stop_gives_way_to_what_another_PC_did_meanwhile()
    {
        // The names of the keys are random, and either may come last.
        for (var i = 0; i < 6; i++)
        {
            foreach (var f in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
                File.Delete(f);
            using var a = Pc(Tx(-10, "QUIBBLE"));
            using var b = Pc();
            Encrypt(a);
            Sync(a, b);
            Unlock(b);
            Sync(b, a);
            var (mine, key) = SyncEncryption.Create("mine", 2);
            a.Sync.PrepareEncrypting(mine, key);
            Encrypt(b, "a brand new passphrase");
            Assert.Contains("passphrase", Sync(a));
            Assert.False(File.Exists(Path.Combine(_folder, mine.FileName)));
            Assert.True(Unlock(a, "a brand new passphrase"));
            Assert.Null(Sync(a));
            Assert.False(File.Exists(Path.Combine(_folder, mine.FileName)));
        }
    }

    [Fact]
    public void Turning_it_off_is_signed_with_the_keys_of_this_folder_only()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        a.Sync.Encrypt(seal, key);
        Sync(a);
        a.Sync.Connect(Path.Combine(_folder, "other"));
        var ids = new List<string>();
        foreach (var passphrase in new[] { "another folder", "another folder again" })
        {
            var (there, its) = SyncEncryption.Create(passphrase, a.Sync.NextNumber());
            Assert.True(a.Sync.Encrypt(there, its));
            ids.Add(its.Id);
        }
        Assert.True(a.Sync.StopEncrypting());
        var off = File.ReadAllText(Directory.GetFiles(Path.Combine(_folder, "other"), "encryption-*-off-*.json").Single());
        Assert.All(ids, id => Assert.Contains(id, off));
        Assert.DoesNotContain(key.Id, off);
    }

    [Fact]
    public void Nothing_comes_in_while_the_passphrase_is_missing()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        using var late = Pc();
        Sync(a, b, late);
        late.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(late);
        Encrypt(a);
        var job = b.Sync.Prepare()!;
        job.Run();
        b.FinishSync(job);
        Assert.NotEqual(TestWorkspace.Takeaway, b.Row(0).CategoryId);
        Unlock(b);
        Sync(b);
        Assert.Equal(TestWorkspace.Takeaway, b.Row(0).CategoryId);
    }

    [Fact]
    public void The_old_files_stay_until_the_new_ones_are_there_in_full()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var old = Files.Single();
        Encrypt(a);
        Sync(a);
        var file = Files.Single(f => f != old);
        var text = File.ReadAllText(file);
        File.WriteAllText(file, text[..^20]);
        LetTimePass(a);
        Assert.True(File.Exists(old));
        // Gone altogether: all of it is written again before the old ones go.
        File.Delete(file);
        _now = _now.AddMinutes(11);
        Sync(a);
        Assert.Equal([old], Files);
        // However long it takes until then, the old one isn't removed along with the writing.
        _now = _now.AddHours(5);
        Sync(a);
        Assert.Equal(2, Files.Length);
        LetTimePass(a);
        Assert.False(File.Exists(old));
        using var b = Pc();
        Sync(b);
        Unlock(b);
        Sync(b);
        Assert.Single(b.Rows);
    }

    [Fact]
    public void An_old_file_that_is_only_partly_back_is_left_until_all_of_it_is_there()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var old = Files.Single();
        var text = File.ReadAllText(old);
        Encrypt(a);
        File.WriteAllText(old, text[..(text.IndexOf('\n') + 5)]);
        LetTimePass(a);
        Assert.True(File.Exists(old) && a.Sync.HasOldFiles);
        File.WriteAllText(old, text);
        LetTimePass(a);
        Assert.False(File.Exists(old) || a.Sync.HasOldFiles);
        using var b = Pc();
        Sync(b);
        Unlock(b);
        Sync(b);
    }

    [Fact]
    public void Nothing_readable_goes_to_a_new_folder_without_asking_when_the_one_before_was_encrypted()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var (second, third) = (Path.Combine(_folder, "second"), Path.Combine(_folder, "third"));
        // Also when sync was off in between, and for the folder after that one.
        a.Sync.Disconnect();
        a.Sync.Connect(second);
        Assert.Contains("asks you", Sync(a));
        a.Sync.Connect(third);
        Assert.Contains("asks you", Sync(a));
        Assert.True(a.Sync.IsHeld);
        Assert.DoesNotContain("QUIBBLE", AllText);
        a.Sync.Connect(second);
        Encrypt(a, "a brand new passphrase");
        Assert.Null(Sync(a));
        Assert.False(a.Sync.IsHeld);
        Assert.DoesNotContain("QUIBBLE", AllText);
        a.Sync.Connect(third);
        Sync(a);
        a.Sync.SendReadable();
        Assert.Null(Sync(a));
        Assert.Contains("QUIBBLE", AllText);
        // Back to the first, which is known to be encrypted.
        a.Sync.Connect(_folder);
        Assert.False(a.Sync.IsHeld);
        Assert.Null(Sync(a));
    }

    [Fact]
    public void Somebody_who_forgot_the_passphrase_starts_over_in_an_empty_folder_and_loses_nothing()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b, a);
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        // Not sent anywhere before the folder is left.
        b.SetTag(["r0"], Tags.Private);

        var empty = Path.Combine(_folder, "empty");
        a.Sync.Connect(empty, asks: true);
        Encrypt(a, "a brand new passphrase");
        Assert.Null(Sync(a));
        b.Sync.Connect(empty, asks: true);
        Sync(b);
        Assert.False(Unlock(b));
        Assert.True(Unlock(b, "a brand new passphrase"));
        Sync(b, a);
        Assert.All([a, b], w => Assert.Equal((TestWorkspace.Takeaway, Tags.Private), (w.Row(0).CategoryId, w.Row(0).Tag)));

        // A PC with nothing of it needs the new one only.
        using var c = Pc();
        c.Sync.Connect(empty, asks: true);
        Sync(c);
        Assert.True(Unlock(c, "a brand new passphrase"));
        Sync(c);
        Assert.Equal((TestWorkspace.Takeaway, Tags.Private), (c.Row(0).CategoryId, c.Row(0).Tag));
    }

    [Fact]
    public void A_folder_that_says_nothing_about_encryption_is_not_taken_for_a_readable_one_unasked()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        var shared = Path.Combine(_folder, "shared");
        a.Sync.Connect(shared, asks: true);
        Assert.Contains("Settings asks", Sync(a));
        Assert.True(a.Sync.IsHeldUnknown);
        Assert.DoesNotContain("QUIBBLE", AllText);
        // Readable files can be from before another PC encrypted it.
        b.Sync.Connect(shared);
        Sync(b);
        Assert.Contains("Settings asks", Sync(a));
        Assert.DoesNotContain("QUIBBLE", AllText);
        a.Sync.SendReadable();
        Assert.Null(Sync(a));
        Assert.Contains("QUIBBLE", AllText);

        // A note settles it, also one that says "readable".
        using var d = Pc(Tx(-40, "GRUMBLE", account: "Fourth"));
        Encrypt(b);
        Assert.True(b.Sync.StopEncrypting());
        LetTimePass(b);
        d.Sync.Connect(shared, asks: true);
        var before = Files.Length;
        Assert.Null(Sync(d));
        Assert.False(d.Sync.IsHeld);
        Assert.True(Files.Length > before);

        // A new PC without anything asks too, as the first import would follow.
        using var fresh = Pc();
        fresh.Sync.Connect(Path.Combine(_folder, "fresh"), asks: true);
        Assert.Contains("Settings asks", Sync(fresh));

        // And one that was encrypted.
        var other = Path.Combine(_folder, "other");
        using var c = Pc(Tx(-30, "WIMBLE", account: "Third"));
        c.Sync.Connect(other, asks: true);
        Sync(c);
        a.Sync.Connect(other);
        Encrypt(a);
        Sync(a);
        Assert.Contains("passphrase", Sync(c));
        Assert.True(Unlock(c));
        Assert.Null(Sync(c));
        Assert.False(c.Sync.IsHeld);
        Assert.DoesNotContain("WIMBLE", AllText);
    }

    [Fact]
    public void A_change_in_a_damaged_file_is_written_again_before_that_file_goes()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (old, text) = (Files.Single(), File.ReadAllText(Files.Single()));
        Encrypt(a);
        LetTimePass(a);
        var snapshot = Files.Single();
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(a);
        var edit = Files.Single(f => f != snapshot);
        File.WriteAllText(edit, File.ReadAllText(edit)[..^20]);
        File.SetLastWriteTimeUtc(edit, DateTime.UtcNow.AddHours(-2));
        // Starts the cleanup again.
        File.WriteAllText(old, text);
        for (var i = 0; i < 4; i++)
            LetTimePass(a);
        Assert.False(File.Exists(edit) || File.Exists(old));
        using var b = Pc();
        Sync(b);
        Unlock(b);
        Assert.Null(Sync(b));
        Assert.Equal(TestWorkspace.Takeaway, b.Row(0).CategoryId);
    }

    [Fact]
    public void A_half_written_note_goes_too()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        LetTimePass(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var half = note + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.Copy(note, half);
        File.SetLastWriteTimeUtc(half, DateTime.UtcNow.AddHours(-1));
        LetTimePass(a);
        Assert.False(File.Exists(half) || a.Sync.HasOldFiles);
        Assert.True(File.Exists(note));
    }

    [Fact]
    public void A_PC_that_never_had_the_key_asks_too_before_it_goes_to_another_folder()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Encrypt(a);
        Sync(a);
        Assert.Contains("passphrase", Sync(b));
        b.Sync.Connect(Path.Combine(_folder, "other"));
        Assert.Contains("Settings asks", Sync(b));
        Assert.DoesNotContain("ZORBLE", AllText);
    }

    [Fact]
    public void New_files_behind_a_link_do_not_count_as_there()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(b, a);
        var others = Files.Single(f => !File.ReadAllText(f).Contains("QUIBBLE", StringComparison.Ordinal));
        Encrypt(a);
        Sync(a);
        var own = Path.GetDirectoryName(Files.First(f => SyncEncryption.HeadOf(File.ReadLines(f).First()) is not null))!;
        var moved = Directory.CreateTempSubdirectory("ft-elsewhere").FullName;
        Directory.Delete(moved);
        Directory.Move(own, moved);
        Link(own, moved);
        LetTimePass(a);
        Assert.True(File.Exists(others));
        Directory.Delete(own);
        Directory.Delete(moved, true);
        LetTimePass(a);
        Assert.False(File.Exists(others));
    }

    [Fact]
    public void What_waits_goes_out_under_the_new_key_only()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        var job = a.Sync.Prepare()!;
        job.IsReadOnly = true;
        job.Run();
        Assert.Null(a.FinishSync(job).Waiting);
        Assert.Empty(Files);
        Encrypt(a);
        Sync(a);
        Assert.Single(Files);
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Fact]
    public void Stopped_after_note_and_file_were_written_it_goes_on_with_only_the_file_in_sight()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (seal, key) = SyncEncryption.Create(Passphrase, 1);
        a.Sync.PrepareEncrypting(seal, key);
        // Writes both, and is never finished.
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        a.Sync.Prepare()!.Run();
        Assert.Equal(2, Files.Length);
        File.Delete(Directory.GetFiles(_folder, "encryption-*.json").Single());
        Assert.Null(Sync(a));
        Assert.True(a.Sync.IsEncrypted);
        Assert.Equal(1, SealCount);
        LetTimePass(a);
        Assert.DoesNotContain("QUIBBLE", AllText);
    }

    [Fact]
    public void A_new_file_that_stays_damaged_is_written_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var old = Files.Single();
        Encrypt(a);
        Sync(a);
        var file = Files.Single(f => f != old);
        File.WriteAllText(file, File.ReadAllText(file)[..^20]);
        LetTimePass(a);
        Assert.True(File.Exists(old));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
        LetTimePass(a);
        Assert.False(File.Exists(old) || File.Exists(file));
        using var b = Pc();
        Sync(b);
        Unlock(b);
        Assert.Null(Sync(b));
        Assert.Single(b.Rows);
    }

    [Fact]
    public void An_old_file_stays_when_its_key_is_gone()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var old = Files.Single();
        Encrypt(a, "a brand new passphrase");
        // Windows can read the new one only.
        var secrets = new List<byte[]>();
        a.Sync.Unprotect = key => { secrets.Add(key); return key; };
        a.Sync.Prepare();
        a.Sync.Unprotect = key => key.SequenceEqual(secrets[0]) ? throw new System.Security.Cryptography.CryptographicException() : key;
        LetTimePass(a);
        Assert.True(File.Exists(old) && a.Sync.HasOldFiles);
        a.Sync.Unprotect = key => key;
        LetTimePass(a);
        Assert.False(File.Exists(old) || a.Sync.HasOldFiles);
    }

    [Fact]
    public void An_old_note_that_comes_back_goes_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        var text = File.ReadAllText(note);
        Sync(a);
        Encrypt(a, "a brand new passphrase");
        LetTimePass(a);
        Assert.False(File.Exists(note));
        File.WriteAllText(note, text);
        LetTimePass(a);
        Assert.False(File.Exists(note) || a.Sync.HasOldFiles);
    }

    // The laptop put its old note back in a folder that was set up again, and the other PC followed. Only that one can open its old file.
    [Fact]
    public void Old_files_of_another_PC_are_no_reason_to_wait()
    {
        using var laptop = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(laptop);
        Sync(laptop, laptop);
        using var home = SetUpAgain(laptop, true);
        var first = home.Sync.InUse;
        SyncJob.Write(_folder, laptop.Sync.InUse!);
        Sync(home);
        Assert.True(Unlock(home));
        Assert.NotEqual(first, home.Sync.InUse);
        Sync(home);
        Assert.Null(Sync(laptop));
        Assert.True(laptop.Sync.HasOthersOldFiles && !home.Sync.HasOthersOldFiles);
        Assert.Equal(2, laptop.Rows.Count);
        laptop.SetTag([laptop.Rows[0].Id], Tags.Private);
        Assert.True(laptop.Sync.HasUnsent);
        Assert.Null(Sync(laptop, home, laptop));
        Assert.False(laptop.Sync.HasUnsent);
        Assert.Equal(Tags.Private, home.Row(int.Parse(laptop.Rows[0].Id[1..], System.Globalization.CultureInfo.InvariantCulture)).Tag);
        LetTimePass(home);
        Assert.Null(Sync(laptop));
        Assert.False(laptop.Sync.HasOthersOldFiles);
    }

    [Fact]
    public void A_locked_app_waits_for_its_old_files_only_until_it_has_tried_once()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        Assert.Null(a.Sync.RemovesOldFilesAt);
        Encrypt(a);
        Assert.True(a.Sync.RemovesOldFilesAt > _now);
        Assert.True(a.Sync.HasUnsent);
        Sync(a);
        Assert.Equal(_now + SyncFolder.CleanupDelay, a.Sync.RemovesOldFilesAt);
        // A file that nobody can open is left, so it is tried again later, but without anybody waiting for it.
        var other = Directory.CreateDirectory(Path.Combine(_folder, "device-other")).FullName;
        File.WriteAllLines(Path.Combine(other, "000001-aaaaaaaa.jsonl"), SyncEncryption.Encrypt("made up", SyncEncryption.Create(Passphrase, 0).Key, 0).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        _now += SyncFolder.CleanupDelay;
        Sync(a);
        Assert.True(a.Sync.HasOldFiles && a.Sync.CouldSend);
        // Nobody knows whether something is in it that was never sent again.
        Assert.False(a.Sync.HasOthersOldFiles);
        Assert.Contains("unlock the app there", Sync(a), StringComparison.Ordinal);
        Assert.Null(a.Sync.RemovesOldFilesAt);
        File.Delete(Path.Combine(other, "000001-aaaaaaaa.jsonl"));
        LetTimePass(a);
        Assert.False(a.Sync.HasOldFiles);
        Encrypt(a, "another passphrase");
        Assert.NotNull(a.Sync.RemovesOldFilesAt);
        a.Sync.Disconnect();
        Assert.Null(a.Sync.RemovesOldFilesAt);
        Assert.False(a.Sync.HasUnsent);
    }

    [Fact]
    public void A_locked_app_does_not_wait_where_there_are_no_old_files()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a, a);
        using var fresh = Pc();
        Sync(fresh);
        Assert.False(fresh.Sync.CouldSend);
        Assert.True(Unlock(fresh));
        Sync(fresh, fresh);
        Assert.True(fresh.Sync.CouldSend);
        Assert.Null(fresh.Sync.RemovesOldFilesAt);
    }

    // It was offline when the passphrase was changed, and a PC that is new since then can't open what it wrote.
    [Fact]
    public void A_change_written_with_the_old_key_is_waited_for_until_it_is_sent_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var late = Pc();
        Encrypt(a);
        Sync(a, late);
        Unlock(late);
        Sync(late, a, late);
        late.SetTag([late.Rows[0].Id], Tags.Private);
        var job = late.Sync.Prepare()!;
        Encrypt(a, "another passphrase");
        Sync(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").MaxBy(f => SyncSeal.Expected(f)!.Number)!;
        var text = File.ReadAllText(note);
        var files = Files.Where(f => f.Contains(a.Sync.OwnName, StringComparison.Ordinal)).ToDictionary(f => f, File.ReadAllText);
        // Not there yet for the late one.
        File.Delete(note);
        foreach (var f in files.Keys)
            File.Delete(f);
        job.Run();
        late.FinishSync(job);
        File.WriteAllText(note, text);
        foreach (var (name, data) in files)
            File.WriteAllText(name, data);
        using var fresh = Pc();
        Sync(fresh);
        Assert.True(Unlock(fresh, "another passphrase"));
        Assert.Contains("unlock the app there", Sync(fresh), StringComparison.Ordinal);
        Sync(late);
        Assert.True(Unlock(late, "another passphrase"));
        Sync(late);
        Assert.Null(Sync(fresh));
        Assert.True(fresh.Sync.HasOthersOldFiles);
        Assert.Equal(Tags.Private, fresh.Rows.Single().Tag);
    }

    [Fact]
    public void One_old_file_that_can_not_be_opened_holds_nothing_up()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        using (new FileStream(Files.Single(), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(Sync(a));
        Assert.Equal(2, Files.Length);
    }

    [Fact]
    public void Encrypted_files_have_exactly_two_lines_and_a_form_this_app_knows()
    {
        var (_, key) = SyncEncryption.Create(Passphrase, 1);
        var lines = SyncEncryption.Encrypt("made up", key, 1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("made up", SyncEncryption.Decrypt(lines, key));
        Assert.Null(SyncEncryption.Decrypt([.. lines, "more"], key));
        var newer = lines[0].Replace("\"encrypted\":1", "\"encrypted\":2");
        Assert.Null(SyncEncryption.Decrypt([newer, lines[1]], key));
        Assert.Equal(key.Id, SyncEncryption.HeadOf(newer)?.Key);
    }

    // A symbolic link takes more rights on Windows than a junction.
    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!.WaitForExit();
        else
            Directory.CreateSymbolicLink(link, target);
    }

    [Fact]
    public void Nothing_is_sent_where_no_other_PC_would_read_it()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var file = Files.Single();
        // Its file stays, or the folder would count as emptied.
        using var b = Pc(Tx(-20, "FROBNITZ"));
        Sync(b);
        var (own, elsewhere) = (Path.GetDirectoryName(file)!, Directory.CreateTempSubdirectory("ft-elsewhere").FullName);
        Directory.Delete(own, true);
        Link(own, elsewhere);
        a.SetCategory(["r0"], TestWorkspace.Takeaway);
        Assert.Contains("couldn't be saved", Sync(a));
        Assert.Empty(Directory.GetFiles(elsewhere));
        Directory.Delete(own);
        Directory.Delete(elsewhere);
        // Still waiting to be sent.
        Assert.Null(Sync(a));
        Assert.Single(Directory.GetFiles(own));
    }

    [Fact]
    public void A_folder_that_leads_somewhere_else_is_left_alone()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var (elsewhere, link) = (Directory.CreateTempSubdirectory("ft-elsewhere").FullName, Path.Combine(_folder, "device-link"));
        var file = Path.Combine(elsewhere, "000001-aaaaaaaa.jsonl");
        File.Copy(Files.Single(), file);
        File.Copy(file, file + ".tmp");
        File.SetLastWriteTimeUtc(file + ".tmp", DateTime.UtcNow.AddHours(-1));
        Link(link, elsewhere);
        Assert.True(File.Exists(Path.Combine(link, "000001-aaaaaaaa.jsonl")));
        Encrypt(a);
        LetTimePass(a);
        Assert.False(a.Sync.HasOldFiles);
        Assert.Equal(2, Directory.GetFiles(elsewhere).Length);
        Directory.Delete(link);
        Directory.Delete(elsewhere, true);
    }

    [Fact]
    public void A_PC_that_is_behind_does_not_put_an_old_note_back()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b);
        Encrypt(a, "a brand new passphrase");
        LetTimePass(a);
        var note = Directory.GetFiles(_folder, "encryption-*.json").Single();
        File.WriteAllText(note, "");
        Sync(b);
        Assert.Equal(1, SealCount);
        // Not here at all, but a file that was written under it is.
        File.Delete(note);
        Sync(b);
        Assert.Equal(0, SealCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0")]
    [InlineData("{\"encry")]
    [InlineData("{\"encrypted\":1,\"key\":\"98")]
    public void The_beginning_of_a_file_that_may_be_encrypted_is_enough_to_wait(string beginning)
    {
        var other = Directory.CreateDirectory(Path.Combine(_folder, "device-other")).FullName;
        File.WriteAllText(Path.Combine(other, "000001-aaaaaaaa.jsonl"), beginning);
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Assert.Contains("arrived", Sync(a));
        Assert.False(TryEncrypt(a));
        Assert.Single(Files);
    }

    [Fact]
    public void A_half_written_readable_file_goes_too()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Sync(a);
        var half = Files.Single() + ".tmp";
        File.Copy(Files.Single(), half);
        File.SetLastWriteTimeUtc(half, DateTime.UtcNow);
        Encrypt(a);
        LetTimePass(a);
        // Somebody may be writing it right now.
        Assert.True(File.Exists(half));
        File.SetLastWriteTimeUtc(half, DateTime.UtcNow.AddHours(-1));
        LetTimePass(a);
        Assert.DoesNotContain("QUIBBLE", AllText);
        Assert.False(a.Sync.HasOldFiles);

        // OneDrive brings another one when all of that is over.
        File.WriteAllText(half, "QUIBBLE");
        File.SetLastWriteTimeUtc(half, DateTime.UtcNow.AddHours(-1));
        LetTimePass(a);
        Assert.False(File.Exists(half) || a.Sync.HasOldFiles);
    }

    [Fact]
    public void Something_newer_seen_before_the_passphrase_was_entered_is_still_waited_for()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a);
        Encrypt(a, "a brand new passphrase");
        Sync(a);
        var (newer, file) = (Directory.GetFiles(_folder, "encryption-0002-*.json").Single(), Files.Max()!);
        File.Move(newer, newer + ".later");
        Assert.Contains("passphrase", Sync(b));
        File.Move(file, file + ".later");
        Assert.True(Unlock(b));
        b.SetTag(["r0"], Tags.Private);
        Assert.Contains("hasn't arrived", Sync(b));
        Assert.Single(Files);
        File.Move(newer + ".later", newer);
        Assert.Contains("passphrase", Sync(b));
        Assert.True(Unlock(b, "a brand new passphrase"));
    }

    [Fact]
    public void A_file_that_arrives_before_its_note_while_the_others_are_read_stops_the_sending_too()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc(Tx(-20, "ZORBLE", account: "Other"));
        Encrypt(a);
        Sync(a);
        var (note, file) = (Directory.GetFiles(_folder, "encryption-*.json").Single(), Files.Single());
        var text = File.ReadAllText(file);
        File.Delete(note);
        foreach (var part in new[] { "", text })
        {
            File.Delete(file);
            var job = b.Sync.Prepare()!;
            job.Received = () => File.WriteAllText(file, part);
            job.Run();
            Assert.Contains("arrived", b.FinishSync(job).Waiting);
            Assert.Single(Files);
        }
    }

    [Fact]
    public void A_new_key_gives_way_when_another_note_arrived_while_it_was_made()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        using var b = Pc();
        Encrypt(a);
        Sync(a, b);
        Unlock(b);
        Sync(b);
        var (seal, key) = SyncEncryption.Create("a brand new passphrase", b.Sync.NextNumber());
        a.Sync.StopEncrypting();
        Encrypt(a, "yet another passphrase");
        a.Sync.StopEncrypting();
        Assert.False(b.Sync.Encrypt(seal, key));
        // It never had the key in between.
        Assert.Contains("asks you", Sync(b));
    }

    // Three PCs work, sync, encrypt, change the passphrase and stop encrypting in any order, some of it at the same time.
    [Fact]
    public void Whatever_the_order_all_end_up_with_the_same_data_in_one_kind_of_file()
    {
        for (var seed = 0; seed < 5; seed++)
        {
            foreach (var d in Directory.GetDirectories(_folder))
                Directory.Delete(d, true);
            foreach (var f in Directory.GetFiles(_folder))
                File.Delete(f);
            var random = new Random(seed);
            var pcs = new[] { Pc(Tx(-10, "QUIBBLE"), Tx(-20, "ZORBLE"), Tx(-30, "WIMBLE")), Pc(), Pc() };
            var passphrases = new Dictionary<string, string>();
            var jobs = new SyncJob?[3];
            void UnlockAny(Workspace w)
            {
                if (w.Sync.Locked is { Key: null } readable)
                    w.Sync.AcceptReadable(readable);
                if (w.Sync.Locked is { Key: { } id } && passphrases.TryGetValue(id, out var known))
                    Assert.True(Unlock(w, known));
            }
            for (var i = 0; i < 60; i++)
            {
                _now = _now.AddMinutes(random.Next(8));
                var n = random.Next(3);
                var w = pcs[n];
                switch (random.Next(12))
                {
                    case 0 when w.Sync.Locked is null && passphrases.Count < 4:
                        var (seal, key) = SyncEncryption.Create($"a passphrase {i}", w.Sync.NextNumber());
                        passphrases[key.Id] = $"a passphrase {i}";
                        w.Sync.Encrypt(seal, key);
                        break;
                    case 1 when w.Sync.Locked is null && i > 20: w.Sync.StopEncrypting(); break;
                    case 2 or 3: UnlockAny(w); break;
                    case 4 or 5: w.SetCategory([$"r{random.Next(3)}"], random.Next(2) == 0 ? TestWorkspace.Takeaway : TestWorkspace.Restaurant); break;
                    // Begun now and finished later, with something else in between.
                    case 6 or 7 when jobs[n] is null:
                        jobs[n] = w.Sync.Prepare()!;
                        jobs[n]!.Run();
                        break;
                    default:
                        if (jobs[n] is { } job)
                            w.FinishSync(job);
                        else
                            Sync(w);
                        jobs[n] = null;
                        break;
                }
            }
            for (var i = 0; i < 3; i++)
            {
                if (jobs[i] is { } job)
                    pcs[i].FinishSync(job);
            }
            for (var i = 0; i < 4; i++)
            {
                Sync(pcs);
                foreach (var w in pcs)
                    UnlockAny(w);
            }
            LetTimePass(pcs);
            LetTimePass(pcs);
            var waiting = pcs.Select(w => Sync(w)).ToList();
            Assert.True(waiting.All(t => t is null), $"Seed {seed}: {string.Join(" | ", waiting)} locked {string.Join(" ", pcs.Select(w => w.Sync.Locked?.Key + "/" + w.Sync.Locked?.Number))} files {string.Join(" ", Files.Select(f => Path.GetFileName(f) + "=" + SyncEncryption.HeadOf(File.ReadLines(f).First())?.Key))} notes {string.Join(" ", Directory.GetFiles(_folder, "encryption*").Select(Path.GetFileName))} old {string.Join(" ", pcs.Select(w => w.Sync.HasOldFiles))}");
            Assert.All(pcs, w => Assert.Equal(string.Join(",", pcs[0].Rows.Select(r => $"{r.Id} {r.CategoryId}")), string.Join(",", w.Rows.Select(r => $"{r.Id} {r.CategoryId}"))));
            var kinds = Files.Select(f => SyncEncryption.HeadOf(File.ReadLines(f).First())?.Key).Distinct().ToList();
            Assert.True(kinds.Count == 1 && (kinds[0] is not null) == pcs[0].Sync.IsEncrypted && SealCount <= 1, $"Seed {seed}: {string.Join(", ", kinds)} and {SealCount} notes: {string.Join(" ", Directory.GetFiles(_folder, "encryption*").Select(f => File.ReadAllText(f)[..60]))} old {string.Join(" ", pcs.Select(w => w.Sync.HasOldFiles))}");
            // And somebody new gets all of it from what is there.
            using var late = Pc();
            Sync(late);
            UnlockAny(late);
            Assert.Null(Sync(late));
            Assert.Equal(pcs[0].Rows.Select(r => $"{r.Id} {r.CategoryId}"), late.Rows.Select(r => $"{r.Id} {r.CategoryId}"));
            foreach (var w in pcs)
                w.Dispose();
        }
    }

    [Fact]
    public void A_file_that_is_cut_short_or_changed_is_not_taken_in()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Encrypt(a);
        Sync(a);
        var file = Files.Single();
        var text = File.ReadAllText(file);
        using var b = Pc();
        Sync(b);
        Unlock(b);
        foreach (var broken in new[] { text[..^9], text[..(text.IndexOf('\n') + 1)], text[..^40] + (text[^40] == 'A' ? 'B' : 'A') + text[^39..], "" })
        {
            File.WriteAllText(file, broken);
            Assert.Contains("haven't arrived", Sync(b));
            Assert.Empty(b.Rows);
        }
        File.WriteAllText(file, text);
        Assert.Null(Sync(b));
        Assert.Single(b.Rows);
    }

    [Fact]
    public void A_key_that_Windows_can_not_read_is_asked_for_again()
    {
        using var a = Pc(Tx(-10, "QUIBBLE"));
        a.Sync.Protect = key => [.. key.Reverse()];
        a.Sync.Unprotect = key => [.. key.AsEnumerable().Reverse()];
        Encrypt(a);
        Assert.Null(Sync(a));
        a.Sync.Unprotect = _ => throw new System.Security.Cryptography.CryptographicException();
        Assert.Contains("passphrase", Sync(a));
        Assert.True(Unlock(a));
    }

    [Fact]
    public void A_note_from_a_newer_version_or_one_that_is_too_easy_to_open_is_not_used()
    {
        var (seal, _) = SyncEncryption.Create(Passphrase, 1);
        Assert.NotNull(SyncEncryption.Open(seal, Passphrase));
        Assert.Null(SyncEncryption.Open(seal with { Number = 2 }, Passphrase));
        Assert.Null(SyncEncryption.Open(seal with { Iterations = 1000 }, Passphrase));
        Assert.Null(SyncEncryption.Open(seal with { Version = 2 }, Passphrase));
        Assert.DoesNotContain("correct", System.Text.Json.JsonSerializer.Serialize(seal));
        SyncJob.Write(_folder, seal with { Version = 2 });
        using var a = Pc(Tx(-10, "QUIBBLE"));
        Assert.Contains("newer version", Sync(a));
        Assert.Empty(Files);
    }
}
