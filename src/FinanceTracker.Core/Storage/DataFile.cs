using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FinanceTracker.Storage;

/// <summary>What opens an encrypted database. The passphrase always does too.</summary>
public enum Unlocking
{
    /// <summary>Only the passphrase, every time.</summary>
    Passphrase,
    /// <summary>Windows Hello, every time.</summary>
    Hello,
    /// <summary>Windows keeps the key for this account, and nobody is asked.</summary>
    Windows,
}

/// <summary>The key once more, for Windows Hello. What opens it is made from the signature under <paramref name="Challenge"/>, which Windows only gives
/// after the user's face, finger or PIN, and which is written down nowhere.</summary>
public sealed record HelloNote(string Challenge, string Nonce, string Wrapped);

/// <summary>
/// Next to an encrypted database: which file that is, and the key to it, which only the passphrase opens. While this note is there, that file
/// is the data. Without it, the readable one is.
/// </summary>
/// <param name="File">The name of the database. Each time it is encrypted there is another one, so that a stop halfway leaves the old one as it was.</param>
/// <param name="Wrapped">The key, encrypted with one made from the passphrase.</param>
/// <param name="Kept">The key again, encrypted by Windows for this account. Null when the app asks at every start.</param>
/// <param name="SyncKey">The name of the sync folder's key whose passphrase this one is too, or null when it was chosen for this database alone.</param>
/// <param name="Hello">The key for Windows Hello, when that is asked. Never together with <paramref name="Kept"/>, or it would protect nothing.</param>
public sealed record DataNote(int Version, string File, int Iterations, string Salt, string Nonce, string Wrapped, string? Kept, string? SyncKey = null, HelloNote? Hello = null);

/// <summary>The note can't be used, so there is no telling what the data is. Nothing is touched then.</summary>
public sealed class DataNoteException(string message) : Exception(message);

/// <summary>
/// The database on this PC, readable or encrypted, and the way from one to the other. The key is random and stays the same while the database is
/// encrypted; a passphrase only opens it, so choosing another one writes nothing but the note.
///
/// Whichever way it goes, the new database is written in full before the note changes, and the note changes in one step. So there is
/// always one that counts, and what a stop halfway leaves behind is removed at the next start.
/// </summary>
public sealed class DataFile(string folder)
{
    public const string Readable = "data.db", NoteFile = "data.key";
    private const string Encrypted = "data-*.db";
    /// <summary>There while the database is switched from one to the other. Only then can both be there without a note and the readable one count.</summary>
    private const string Switching = "data.switch";
    private const int Known = 1, KeySize = 32;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default, WriteIndented = true };

    private byte[]? _key;
    private StateStore? _store;

    /// <summary>How Windows keeps a key for this account. Without it the key is only encoded, which is for tests.</summary>
    public Func<byte[], byte[]> Protect { private get; init; } = key => key;
    public Func<byte[], byte[]> Unprotect { private get; init; } = key => key;

    /// <summary>What is said of the encryption, or null while the database is readable.</summary>
    public DataNote? Note { get; private set; } = Read(folder);

    public bool IsEncrypted => Note is not null;

    /// <summary>Whether somebody has to prove at every start who they are.</summary>
    public bool AsksAtStart => Note is { Kept: null };

    /// <summary>What opens it, while it is encrypted.</summary>
    public Unlocking Way => Note?.Kept is not null ? Unlocking.Windows : Note?.Hello is not null ? Unlocking.Hello : Unlocking.Passphrase;

    /// <summary>Whether the readable database from before is still there, as something else had it open. It goes at the next start.</summary>
    public bool HasReadableCopy => IsEncrypted && Parts(Readable).Any(File.Exists);

    private string PathOf(string name) => Path.Combine(folder, name);

    // What was written last is in a file of its own next to the database, and can be read like it.
    private IEnumerable<string> Parts(string name) => new[] { "-wal", "-shm", "" }.Select(end => PathOf(name + end));

    private static DataNote? Read(string folder)
    {
        var path = Path.Combine(folder, NoteFile);
        // One that was never finished can hold the key, though the note says that only the passphrase opens it.
        TryDelete(path + ".tmp");
        if (!File.Exists(path))
        {
            // Starting with an empty database would look as if everything were gone.
            // Neither is a readable one of any use that only stayed because it couldn't be removed: it is old, and the other would go.
            return !Directory.Exists(folder) || (File.Exists(Path.Combine(folder, Readable)) && File.Exists(Path.Combine(folder, Switching))) || !Directory.EnumerateFiles(folder, Encrypted).Any() ? null
                : throw new DataNoteException($"The data is encrypted, and {NoteFile} with the key is missing.");
        }
        DataNote? note;
        try
        {
            note = JsonSerializer.Deserialize<DataNote>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            note = null;
        }
        return note switch
        {
            { Version: > Known } => throw new DataNoteException("A newer version of the app encrypted the data."),
            { Version: Known, File: { } file, Salt: not null, Nonce: not null, Wrapped: not null } when file == Path.GetFileName(file) && File.Exists(Path.Combine(folder, file)) => note,
            _ => throw new DataNoteException($"{NoteFile} is damaged, or the file it names is missing."),
        };
    }

    // --------------------------------------------------------------------- opening

    /// <summary>Whether it can be opened without asking: it is readable, or Windows still has the key.</summary>
    public bool IsOpen
    {
        get
        {
            if (Note?.Kept is not { } kept || _key is not null)
                return Note is null || _key is not null;
            try
            {
                _key = Unprotect(Convert.FromBase64String(kept));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                // Another account or another PC: the passphrase opens it there.
            }
            return _key is not null;
        }
    }

    /// <summary>The key, or null when the passphrase is another one. Takes a moment, and changes nothing.</summary>
    public static byte[]? Try(DataNote note, string passphrase)
    {
        try
        {
            return SyncEncryption.Unwrap(passphrase, note.Iterations, note.Salt, note.Nonce, note.Wrapped, About(note.File));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The key, or null when Windows Hello signed with another key of its own, as after its PIN was reset.</summary>
    public static byte[]? TryHello(DataNote note, byte[] signature)
    {
        if (note.Hello is not { } hello)
            return null;
        try
        {
            var (challenge, wrapped) = (Convert.FromBase64String(hello.Challenge), Convert.FromBase64String(hello.Wrapped));
            var key = new byte[wrapped.Length - TagSize];
            using var aes = new AesGcm(FromSignature(signature, challenge), TagSize);
            aes.Decrypt(Convert.FromBase64String(hello.Nonce), wrapped.AsSpan(..key.Length), wrapped.AsSpan(key.Length..), key, About(note.File));
            return key;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The key of a database for Windows Hello.</summary>
    /// <param name="signature">What Windows Hello gave for the challenge. It has to give the same every time.</param>
    public static HelloNote ForHello((DataNote Note, byte[] Key) made, byte[] challenge, byte[] signature)
    {
        var (nonce, wrapped) = (RandomNumberGenerator.GetBytes(12), new byte[made.Key.Length + TagSize]);
        using var aes = new AesGcm(FromSignature(signature, challenge), TagSize);
        aes.Encrypt(nonce, made.Key, wrapped.AsSpan(..made.Key.Length), wrapped.AsSpan(made.Key.Length..), About(made.Note.File));
        return new HelloNote(Convert.ToBase64String(challenge), Convert.ToBase64String(nonce), Convert.ToBase64String(wrapped));
    }

    private const int TagSize = 16;

    private static byte[] FromSignature(byte[] signature, byte[] challenge) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, KeySize, challenge, "offworld budget windows hello"u8.ToArray());

    /// <summary>The key and the note of the open database, for <see cref="ForHello"/>.</summary>
    public (DataNote Note, byte[] Key) Opened => Note is { } note && _key is { } key ? (note, key) : throw new InvalidOperationException("It isn't encrypted, or not open.");

    /// <summary>Lets it be opened with a key that <see cref="Try"/> gave. Where Windows was to keep it and couldn't read it, it gets it anew.</summary>
    public void Unlock(byte[] key)
    {
        _key = key;
        if (Note is { Kept: not null } note)
        {
            try
            {
                Write(note with { Kept = Keep(key) });
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // Only asked again next time.
            }
        }
    }

    /// <summary>The store, once. What a switch that was stopped left behind goes first.</summary>
    public StateStore Open(Func<DateTimeOffset>? now = null)
    {
        if (!IsOpen)
            throw new InvalidOperationException("It needs the passphrase.");
        _store = new StateStore(PathOf(Note?.File ?? Readable), now, _key);
        // Only now that the one that counts did open.
        var areGone = RemoveOthers();
        if (areGone || IsEncrypted)
            TryDelete(PathOf(Switching));
        return _store;
    }

    /// <summary>Removes every database but the one that counts.</summary>
    /// <returns>Whether none of them is left. While an encrypted one is, only <see cref="Switching"/> says that the readable one counts.</returns>
    private bool RemoveOthers()
    {
        var areGone = true;
        foreach (var file in Directory.GetFiles(folder, Encrypted).Select(Path.GetFileName).OfType<string>().Append(Readable).Where(f => f != (Note?.File ?? Readable)))
            areGone &= Remove(file);
        return areGone;
    }

    /// <summary>For somebody who doesn't know the passphrase any more. The locked files are kept, in a folder of their own.</summary>
    /// <returns>That folder.</returns>
    public string StartOver(DateTimeOffset now)
    {
        var note = Note ?? throw new InvalidOperationException("It isn't encrypted.");
        var aside = Directory.CreateDirectory(PathOf($"locked-{now:yyyyMMdd-HHmmss}")).FullName;
        foreach (var name in new[] { note.File + "-wal", note.File, NoteFile }.Where(n => File.Exists(PathOf(n))))
            File.Copy(PathOf(name), Path.Combine(aside, name), overwrite: true);
        if (!Remove(Readable))
            throw new IOException($"{Readable} is in use.");
        // An empty one first, then the note: stopped in between, the locked one still counts. What is left of it goes with the next Open.
        File.Create(PathOf(Switching)).Dispose();
        File.Create(PathOf(Readable)).Dispose();
        File.Delete(PathOf(NoteFile));
        (Note, _key) = (null, null);
        return aside;
    }

    // -------------------------------------------------------------------- switching

    /// <summary>A key and its note, for <see cref="Encrypt"/>. Takes a moment, and changes nothing.</summary>
    public static (DataNote Note, byte[] Key) Create(string passphrase)
    {
        var key = RandomNumberGenerator.GetBytes(KeySize);
        return (Wrap(passphrase, key, $"data-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}.db"), key);
    }

    private static DataNote Wrap(string passphrase, byte[] key, string file)
    {
        var (iterations, salt, nonce, wrapped) = SyncEncryption.Wrap(passphrase, key, About(file));
        return new DataNote(Known, file, iterations, salt, nonce, wrapped, null);
    }

    /// <summary>Writes the database anew, encrypted, and removes the readable one.</summary>
    /// <param name="hello">The key for Windows Hello, for that way of opening it.</param>
    /// <param name="syncKey">The sync folder's key, when the passphrase is that one's.</param>
    public void Encrypt((DataNote Note, byte[] Key) made, Unlocking way, string? syncKey = null, HelloNote? hello = null)
    {
        if (IsEncrypted || _store is null)
            throw new InvalidOperationException("It is encrypted already, or not open.");
        var note = Opening(made.Note with { SyncKey = syncKey }, made.Key, way, hello);
        File.Create(PathOf(Switching)).Dispose();
        _store.MoveTo(PathOf(note.File), made.Key, () => Write(note));
        _key = made.Key;
        // Before the readable one goes, as that can fail.
        TryDelete(PathOf(Switching));
        Remove(Readable);
    }

    /// <summary>Writes it anew so that it can be read, and removes the encrypted one.</summary>
    public void Decrypt()
    {
        if (Note is not { } note || _store is null)
            throw new InvalidOperationException("It isn't encrypted, or not open.");
        // One that couldn't be removed when it was encrypted.
        if (!Remove(Readable))
            throw new IOException($"{Readable} is in use.");
        File.Create(PathOf(Switching)).Dispose();
        _store.MoveTo(PathOf(Readable), null, () => File.Delete(PathOf(NoteFile)));
        (Note, _key) = (null, null);
        // Also one from before, that couldn't be removed then.
        if (RemoveOthers())
            TryDelete(PathOf(Switching));
    }

    /// <summary>The note with another passphrase to the same key, for <see cref="Use"/>. Takes a moment, and changes nothing.</summary>
    public DataNote WithPassphrase(string passphrase) =>
        Note is { } note && _key is { } key ? Wrap(passphrase, key, note.File) : throw new InvalidOperationException("It isn't encrypted, or not open.");

    /// <summary>From now on this passphrase opens it. What else does stays as it is.</summary>
    /// <param name="syncKey">The sync folder's key, when the passphrase is that one's.</param>
    /// <returns>False when the database was switched meanwhile, and the note is for one that is gone.</returns>
    public bool Use(DataNote made, string? syncKey = null)
    {
        if (Note is not { } note || note.File != made.File)
            return false;
        Write(made with { Kept = note.Kept, Hello = note.Hello, SyncKey = syncKey });
        return true;
    }

    /// <summary>What opens it from now on, besides the passphrase.</summary>
    /// <param name="hello">The key for Windows Hello, for that way.</param>
    public void SetWay(Unlocking way, HelloNote? hello = null)
    {
        var (note, key) = Opened;
        Write(Opening(note, key, way, hello));
    }

    private DataNote Opening(DataNote note, byte[] key, Unlocking way, HelloNote? hello) => note with
    {
        Kept = way == Unlocking.Windows ? Keep(key) : null,
        Hello = way == Unlocking.Hello ? hello ?? throw new ArgumentNullException(nameof(hello)) : null,
    };

    private string Keep(byte[] key) => Convert.ToBase64String(Protect(key));

    // In one step: a note that is there in part would lock the user out.
    private void Write(DataNote note)
    {
        var (path, draft) = (PathOf(NoteFile), PathOf(NoteFile + ".tmp"));
        try
        {
            using (var file = File.Create(draft))
            {
                file.Write(JsonSerializer.SerializeToUtf8Bytes(note, Json));
                file.Flush(flushToDisk: true);
            }
            File.Move(draft, path, overwrite: true);
        }
        catch
        {
            TryDelete(draft);
            throw;
        }
        Note = note;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next start tries again.
        }
    }

    /// <summary>
    /// Removes a database that doesn't count any more. A readable one is written over first: that is no guarantee, as an SSD can keep the old
    /// content for a while, but it isn't left for any tool that brings back deleted files.
    /// </summary>
    private bool Remove(string name)
    {
        var isGone = true;
        foreach (var path in Parts(name).Where(File.Exists))
        {
            try
            {
                if (name == Readable)
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                    var zeros = new byte[81920];
                    for (var left = file.Length; left > 0; left -= zeros.Length)
                        file.Write(zeros, 0, (int)Math.Min(left, zeros.Length));
                    file.Flush(flushToDisk: true);
                }
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                isGone = false;
            }
        }
        return isGone;
    }

    // Belongs to the key without being secret, so a note can't be put next to another database.
    private static byte[] About(string file) => Encoding.UTF8.GetBytes($"offworld budget data key|{file}");
}
