using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Storage;
using Microsoft.Data.Sqlite;

namespace FinanceTracker.Tests;

public sealed class DataFileTests : IDisposable
{
    private const string Passphrase = "correct horse battery", Secret = "QUIBBLE SHOP";

    private readonly string _folder = Directory.CreateTempSubdirectory("datafile").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Windows keeping a key, and an account that isn't the one it was kept for.
    private DataFile Files(bool isOtherAccount = false) => new(_folder)
    {
        Protect = key => [.. key.Select(b => (byte)(b ^ 0x5A))],
        Unprotect = key => isOtherAccount ? throw new CryptographicException() : [.. key.Select(b => (byte)(b ^ 0x5A))],
    };

    private static Entry Entry(string id) => new("tx", id, "doc");

    private static void Put(StateStore store, string id, string value = Secret) => store.Write([(Entry(id), $"\"{value}\"")]);

    private IEnumerable<string> Names => Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order();

    /// <summary>Whether what was stored can be read in any file of the folder, also while the database is open.</summary>
    private bool IsReadableAnywhere() => Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Any(f =>
    {
        using var file = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Secret)) >= 0;
    });

    private (DataFile Files, StateStore Store) Encrypted(Unlocking way = Unlocking.Windows)
    {
        var files = Files();
        var store = files.Open();
        store.SetMeta("syncFolder", "somewhere");
        for (var i = 0; i < 50; i++)
            Put(store, $"r{i}");
        store.Apply([], appliedFile: "a/1.jsonl");
        files.Encrypt(DataFile.Create(Passphrase), way);
        return (files, store);
    }

    [Fact]
    public void Encrypting_keeps_everything_and_leaves_nothing_readable()
    {
        var (files, store) = Encrypted();
        using (store)
        {
            Assert.True(files.IsEncrypted);
            Assert.False(files.HasReadableCopy);
            Assert.False(IsReadableAnywhere());
            // What is written later goes into the -wal file first.
            Put(store, "later");
            Assert.True(new FileInfo(Path.Combine(_folder, files.Note!.File + "-wal")).Length > 0);
            Assert.False(IsReadableAnywhere());
        }
        Assert.Equal([files.Note.File, DataFile.NoteFile], Names);

        var again = Files();
        Assert.True(again.IsOpen);
        using var opened = again.Open();
        Assert.Equal((51, store.DeviceId, "somewhere"), (opened.Ids("tx").Count(), opened.DeviceId, opened.GetMeta("syncFolder")));
        Assert.Equal((51, 1), (opened.ReadOutbox().Changes.Count, opened.AppliedFiles().Count));
    }

    [Fact]
    public void Without_the_key_it_does_not_open()
    {
        var (files, store) = Encrypted();
        store.Dispose();
        var path = Path.Combine(_folder, files.Note!.File);
        Assert.Throws<SqliteException>(() => new StateStore(path));
        Assert.Throws<SqliteException>(() => new StateStore(path, key: new byte[32]));
    }

    [Fact]
    public void The_passphrase_opens_it_where_Windows_does_not()
    {
        var (_, store) = Encrypted();
        store.Dispose();
        var other = Files(isOtherAccount: true);
        Assert.False(other.IsOpen);
        Assert.Throws<InvalidOperationException>(() => other.Open());
        Assert.Null(DataFile.Try(other.Note!, "wrong horse battery"));
        other.Unlock(DataFile.Try(other.Note!, Passphrase)!);
        using (other.Open())
            Assert.False(other.AsksAtStart);
        // From then on Windows has it again.
        Assert.True(Files().IsOpen);
    }

    [Fact]
    public void Asking_at_the_start_leaves_no_key_behind()
    {
        var (files, store) = Encrypted(Unlocking.Passphrase);
        Assert.Equal((true, null), (files.AsksAtStart, files.Note!.Kept));
        files.SetWay(Unlocking.Windows);
        Assert.True(Files().IsOpen);
        files.SetWay(Unlocking.Passphrase);
        Assert.False(Files().IsOpen);
        store.Dispose();
        var again = Files();
        again.Unlock(DataFile.Try(again.Note!, Passphrase)!);
        using (again.Open())
            Assert.False(Files().IsOpen);
    }

    // A key of Windows Hello's own: the same signature every time, and another one after it was set up anew.
    private static byte[] Sign(RSA hello, HelloNote note) => hello.SignData(Convert.FromBase64String(note.Challenge), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

    private static HelloNote For(RSA hello, (DataNote, byte[]) made)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        return DataFile.ForHello(made, challenge, hello.SignData(challenge, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public void Windows_Hello_opens_it_and_so_does_the_passphrase()
    {
        using var hello = RSA.Create(2048);
        using var another = RSA.Create(2048);
        var files = Files();
        using (var store = files.Open())
        {
            Put(store, "r0");
            var made = DataFile.Create(Passphrase);
            files.Encrypt(made, Unlocking.Hello, hello: For(hello, made));
        }
        var again = Files();
        // Not by itself, so Windows Hello isn't only a question in front of a key that is there anyway.
        Assert.Equal((Unlocking.Hello, true, false, null), (again.Way, again.AsksAtStart, again.IsOpen, again.Note!.Kept));
        Assert.Null(DataFile.TryHello(again.Note, Sign(another, again.Note.Hello!)));
        Assert.Null(DataFile.TryHello(again.Note with { File = "data-other.db" }, Sign(hello, again.Note.Hello!)));
        Assert.NotNull(DataFile.Try(again.Note, Passphrase));
        again.Unlock(DataFile.TryHello(again.Note, Sign(hello, again.Note.Hello!))!);
        using var opened = again.Open();
        Assert.Single(opened.Ids("tx"));
        // The key stays the same with another passphrase.
        Assert.True(again.Use(again.WithPassphrase("another horse battery")));
        Assert.NotNull(DataFile.TryHello(Files().Note!, Sign(hello, again.Note!.Hello!)));
    }

    [Fact]
    public void Only_the_way_that_was_chosen_is_left()
    {
        using var hello = RSA.Create(2048);
        var (files, store) = Encrypted();
        using var _ = store;
        files.SetWay(Unlocking.Hello, For(hello, files.Opened));
        Assert.Equal((Unlocking.Hello, null), (Files().Way, Files().Note!.Kept));
        Assert.Throws<ArgumentNullException>(() => files.SetWay(Unlocking.Hello));
        files.SetWay(Unlocking.Passphrase);
        Assert.Equal((Unlocking.Passphrase, null, null), (Files().Way, Files().Note!.Kept, Files().Note!.Hello));
        files.SetWay(Unlocking.Windows);
        Assert.Equal((Unlocking.Windows, null, true), (Files().Way, Files().Note!.Hello, Files().IsOpen));
    }

    [Fact]
    public void Another_passphrase_opens_the_same_database_and_the_old_one_no_longer_does()
    {
        var (files, store) = Encrypted(Unlocking.Passphrase);
        using (store)
        {
            var made = files.WithPassphrase("another horse battery");
            Assert.True(files.Use(made));
            Assert.True(files.AsksAtStart);
            Assert.Null(DataFile.Try(files.Note!, Passphrase));
            // Turned off and on again meanwhile: that note is for a database that is gone.
            var late = files.WithPassphrase(Passphrase);
            files.Decrypt();
            files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows);
            Assert.False(files.Use(late));
        }
        var again = Files(isOtherAccount: true);
        again.Unlock(DataFile.Try(again.Note!, Passphrase)!);
        using var opened = again.Open();
        Assert.Equal(50, opened.Ids("tx").Count());
    }

    [Fact]
    public void Turning_it_off_makes_it_an_ordinary_database_again()
    {
        var (files, store) = Encrypted();
        files.Decrypt();
        Put(store, "later");
        store.Dispose();
        Assert.Equal([DataFile.Readable], Names);
        using var plain = new StateStore(Path.Combine(_folder, DataFile.Readable));
        Assert.Equal(51, plain.Ids("tx").Count());
    }

    [Fact]
    public void A_stop_before_the_note_leaves_the_readable_one_in_use()
    {
        using (var store = Files().Open())
            Put(store, "r0");
        // Written in part, or in full, and the note never came.
        File.WriteAllBytes(Path.Combine(_folder, "data-0011aabb.db"), new byte[5000]);
        File.WriteAllText(Path.Combine(_folder, "data-0011aabb.db-wal"), "x");
        File.WriteAllText(Path.Combine(_folder, DataFile.NoteFile + ".tmp"), "{");
        File.WriteAllText(Path.Combine(_folder, "data.switch"), "");
        using (var store = Files().Open())
            Assert.Single(store.Ids("tx"));
        Assert.DoesNotContain(Names, n => n.StartsWith("data-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stop_after_the_note_removes_the_readable_one_at_the_next_start()
    {
        using (var store = Files().Open())
            Put(store, "r0");
        var before = File.ReadAllBytes(Path.Combine(_folder, DataFile.Readable));
        var files = Files();
        using (var store = files.Open())
            files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows);
        File.WriteAllBytes(Path.Combine(_folder, DataFile.Readable), before);
        Assert.True(IsReadableAnywhere());

        // Not before the encrypted one did open.
        var locked = Files(isOtherAccount: true);
        Assert.False(locked.IsOpen);
        Assert.True(locked.HasReadableCopy);
        using (var store = Files().Open())
            Assert.Single(store.Ids("tx"));
        Assert.False(IsReadableAnywhere());
    }

    [Fact]
    public void When_the_note_cannot_be_written_nothing_changes()
    {
        var files = Files();
        using var store = files.Open();
        Put(store, "r0");
        Directory.CreateDirectory(Path.Combine(_folder, DataFile.NoteFile + ".tmp"));
        Assert.ThrowsAny<Exception>(() => files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows));
        Assert.False(files.IsEncrypted);
        Put(store, "r1");
        Assert.DoesNotContain(Names, n => n.StartsWith("data-", StringComparison.Ordinal));
        Assert.Equal(2, store.Ids("tx").Count());
    }

    [Fact]
    public void A_database_without_its_note_is_never_taken_for_an_empty_one()
    {
        var (_, store) = Encrypted();
        store.Dispose();
        var note = Path.Combine(_folder, DataFile.NoteFile);
        var text = File.ReadAllText(note);
        File.Delete(note);
        Assert.Throws<DataNoteException>(() => Files());
        foreach (var bad in new[] { "", "null", "{", text.Replace("\"version\": 1", "\"version\": 2"), text.Replace("data-", "../data-"), text.Replace("data-", "gone-") })
        {
            File.WriteAllText(note, bad);
            Assert.Throws<DataNoteException>(() => Files());
        }
        File.WriteAllText(note, text);
        using var opened = Files().Open();
        Assert.Equal(50, opened.Ids("tx").Count());
    }

    [Fact]
    public void An_old_readable_copy_does_not_count_when_the_note_goes_missing()
    {
        using (var store = Files().Open())
            Put(store, "r0");
        var (old, note) = (File.ReadAllBytes(Path.Combine(_folder, DataFile.Readable)), Path.Combine(_folder, DataFile.NoteFile));
        var files = Files();
        using (var store = files.Open())
        {
            files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows);
            Put(store, "r1");
        }
        File.WriteAllBytes(Path.Combine(_folder, DataFile.Readable), old);
        File.Move(note, note + ".away");
        Assert.Throws<DataNoteException>(() => Files());
        Assert.Contains(Names, n => n.StartsWith("data-", StringComparison.Ordinal));
        File.Move(note + ".away", note);
        using var again = Files().Open();
        Assert.Equal(2, again.Ids("tx").Count());
    }

    [Fact]
    public void What_is_left_next_to_the_readable_one_is_still_a_readable_copy()
    {
        var (files, store) = Encrypted();
        using var _ = store;
        Assert.False(files.HasReadableCopy);
        File.WriteAllText(Path.Combine(_folder, DataFile.Readable + "-wal"), "x");
        Assert.True(files.HasReadableCopy);
    }

    [Fact]
    public void A_note_that_could_not_be_written_leaves_no_key()
    {
        var (files, store) = Encrypted(Unlocking.Passphrase);
        using var _ = store;
        var (note, draft) = (Path.Combine(_folder, DataFile.NoteFile), Path.Combine(_folder, DataFile.NoteFile + ".tmp"));
        using (File.Open(note, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Only Windows refuses to replace a file that is open.
            if (OperatingSystem.IsWindows())
                Assert.ThrowsAny<Exception>(() => files.SetWay(Unlocking.Windows));
        }
        Assert.False(File.Exists(draft));
        File.WriteAllText(draft, "stopped halfway");
        Files();
        Assert.False(File.Exists(draft));
    }

    [Fact]
    public void An_encrypted_one_left_from_an_earlier_time_does_not_lock_the_readable_one()
    {
        var (files, store) = Encrypted();
        using (store)
        {
            var old = Path.Combine(_folder, files.Note!.File);
            // Something else, such as a virus scanner, has it open.
            using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                files.Decrypt();
                files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows);
                files.Decrypt();
                // Only Windows refuses to delete a file that is open.
                if (OperatingSystem.IsWindows())
                    Assert.True(File.Exists(old));
            }
        }
        using var again = Files().Open();
        Assert.Equal("somewhere", again.GetMeta("syncFolder"));
        Assert.Empty(Directory.GetFiles(_folder, "data-*.db"));
    }

    [Fact]
    public void It_is_known_whether_the_passphrase_is_the_sync_folders()
    {
        var files = Files();
        using var store = files.Open();
        files.Encrypt(DataFile.Create(Passphrase), Unlocking.Windows, "key-a");
        Assert.Equal("key-a", Files().Note!.SyncKey);
        files.SetWay(Unlocking.Passphrase);
        Assert.Equal("key-a", files.Note!.SyncKey);
        files.Use(files.WithPassphrase("chosen while disconnected"));
        Assert.Null(Files().Note!.SyncKey);
    }

    [Fact]
    public void Starting_over_keeps_the_locked_files_aside()
    {
        var (_, store) = Encrypted(Unlocking.Passphrase);
        store.Dispose();
        var files = Files();
        var aside = files.StartOver(new DateTimeOffset(2026, 1, 2, 3, 4, 5, default));
        Assert.True(files.IsOpen);
        using (var fresh = files.Open())
            Assert.Empty(fresh.Ids("tx"));
        Assert.Equal([DataFile.Readable], Names);
        Assert.Equal("locked-20260102-030405", Path.GetFileName(aside));
        // Whoever remembers the passphrase can put them back.
        var back = new DataFile(aside);
        back.Unlock(DataFile.Try(back.Note!, Passphrase)!);
        using var old = back.Open();
        Assert.Equal(50, old.Ids("tx").Count());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void In_any_order_nothing_is_lost(int seed)
    {
        var random = new Random(seed);
        var expected = new Dictionary<string, string>();
        // Made once: each takes a third of a second.
        var passphrase = Passphrase;
        var files = Files();
        var store = files.Open();
        for (var step = 0; step < 60; step++)
        {
            switch (random.Next(5))
            {
                case 0 or 1:
                    var id = $"r{random.Next(20)}";
                    Put(store, id, expected[id] = $"{Secret} {step}");
                    break;
                case 2 when files.IsEncrypted:
                    files.Decrypt();
                    break;
                case 2:
                    files.Encrypt(DataFile.Create(passphrase), random.Next(2) == 0 ? Unlocking.Passphrase : Unlocking.Windows);
                    break;
                case 3 when files.IsEncrypted:
                    files.SetWay(random.Next(2) == 0 ? Unlocking.Passphrase : Unlocking.Windows);
                    break;
                case 4:
                    store.Dispose();
                    files = Files();
                    if (!files.IsOpen)
                        files.Unlock(DataFile.Try(files.Note!, passphrase)!);
                    store = files.Open();
                    break;
            }
            Assert.Equal(files.IsEncrypted || expected.Count == 0, !IsReadableAnywhere());
            Assert.All(expected, e => Assert.Equal($"\"{e.Value}\"", store.Get(Entry(e.Key))));
        }
        store.Dispose();
    }
}
