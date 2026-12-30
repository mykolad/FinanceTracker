using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FinanceTracker.Storage;

/// <summary>
/// What the sync folder says about its files, in a small file of its own next to them: that they are encrypted, and the key
/// to them, which only the passphrase opens. Or that they aren't any more.
/// </summary>
/// <param name="Number">The highest one counts. A clock can be wrong.</param>
/// <param name="Key">The name of the key, or null when the files are readable again.</param>
/// <param name="Wrapped">The key itself, encrypted with one made from the passphrase.</param>
/// <param name="Signatures">For files that are readable again: proof, by the name of a key, that it comes from somebody who has that key.
/// Otherwise anybody who can write to the folder could make every PC put its data there for all to read. With every key there was,
/// as another PC may have missed the last one.</param>
public sealed record SyncSeal(int Version, int Number, string? Key, int Iterations = 0, string? Salt = null, string? Nonce = null, string? Wrapped = null, string? Signatures = null)
{
    internal const string Pattern = "encryption-*.json";

    /// <summary>Made by a newer version of the app, in a form that this one can't open.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsNewerApp => Version > Known;

    /// <summary>The newest form this version of the app can read.</summary>
    internal const int Known = 1;

    /// <summary>Whether it counts rather than another. Two PCs can each encrypt the folder before they hear of each other, and then
    /// both have to settle on the same one. An encrypted folder goes before a readable one.</summary>
    internal bool IsAfter(SyncSeal? other) => other is null || (Number != other.Number ? Number > other.Number
        : Key != other.Key ? string.CompareOrdinal(Key ?? "", other.Key ?? "") > 0 : string.CompareOrdinal(Signatures ?? "", other.Signatures ?? "") > 0);

    /// <summary>Whether both are about one and the same key, however little is known of one of them.</summary>
    internal bool IsSameKey(SyncSeal other) => Key is not null && Key == other.Key && Number == other.Number;

    /// <summary>The last of them, which is the one that counts.</summary>
    internal static SyncSeal? Last(IEnumerable<SyncSeal?> seals) => seals.Aggregate((SyncSeal?)null, (last, s) => s is not null && s.IsAfter(last) ? s : last);

    /// <summary>What is known of a note that isn't here yet, from a file that was written under it.</summary>
    internal static SyncSeal Expected(int number, string? key) => new(Known, number, key);

    /// <summary>The same from the note's name, which is there also while the note itself is still on its way.</summary>
    internal static SyncSeal? Expected(string file) =>
        Path.GetFileNameWithoutExtension(file).Split('-') is [_, var number, var key, ..] && int.TryParse(number, out var n)
            ? key.StartsWith("off", StringComparison.Ordinal) ? Expected(n, null) : key.Length >= KeyName && IsKeyName(key[..KeyName]) ? Expected(n, key[..KeyName]) : null : null;

    private const int KeyName = 12;

    /// <summary>The only form this app gives them. They become part of a file's name, so nothing else may pass.</summary>
    internal static bool IsKeyName(string key) => key.Length == KeyName && key.All(char.IsAsciiHexDigitLower);

    /// <summary>A form this version knows, with all that belongs to it. Otherwise it is as good as not here yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool IsComplete => NeedsNewerApp || (Version == Known && (Key is null || (Wrapped is not null && IsKeyName(Key))));

    /// <summary>Whether it says no more than <see cref="Expected(int, string?)"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool IsExpected => Version == Known && Wrapped is null && Signatures is null;

    // Two PCs can say at the same time that the files are readable again, each with the keys it has. Neither may write over the other's note.
    internal string FileName => $"encryption-{Number:D4}-{Key ?? (Signatures is null ? "off" : "off-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Signatures)))[..8].ToLowerInvariant())}.json";
}

/// <summary>An opened key to the files of a sync folder.</summary>
public sealed record SyncKey(string Id, byte[] Secret);

/// <summary>
/// Encrypts the files PCs share. AES-256-GCM with a random key, and that key wrapped with one derived from the passphrase
/// (PBKDF2, SHA-256), so the passphrase itself is never kept. All of it comes with .NET.
/// </summary>
public static class SyncEncryption
{
    private const int KeySize = 32, NonceSize = 12, TagSize = 16, SaltSize = 16;

    // Slow on purpose, for whoever tries out passphrases: about a third of a second.
    private const int Iterations = 1_000_000, FewestIterations = 100_000, MostIterations = 20_000_000;

    /// <summary>Shorter ones can be found by trying.</summary>
    public const int ShortestPassphrase = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    /// <param name="Number">That of the note it was written under. It tells a file from before from one whose note hasn't arrived yet.</param>
    public sealed record Head(int Encrypted, string Key, int Number, string Nonce);

    /// <summary>A new key and the note for the folder. Takes a moment.</summary>
    /// <param name="number">One more than the folder's newest.</param>
    public static (SyncSeal Seal, SyncKey Key) Create(string passphrase, int number)
    {
        var key = new SyncKey(Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), RandomNumberGenerator.GetBytes(KeySize));
        var (salt, nonce) = (RandomNumberGenerator.GetBytes(SaltSize), RandomNumberGenerator.GetBytes(NonceSize));
        var wrapped = Seal(FromPassphrase(passphrase, salt, Iterations), nonce, key.Secret, About(key.Id, number));
        return (new SyncSeal(SyncSeal.Known, number, key.Id, Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(wrapped)), key);
    }

    /// <summary>The key, or null when the passphrase is another one. Takes a moment.</summary>
    public static SyncKey? Open(SyncSeal seal, string passphrase)
    {
        if (seal is not { Version: SyncSeal.Known, Key: { } id, Salt: { } salt, Nonce: { } nonce, Wrapped: { } wrapped, Iterations: >= FewestIterations and <= MostIterations })
            return null;
        try
        {
            return new SyncKey(id, Unseal(FromPassphrase(passphrase, Convert.FromBase64String(salt), seal.Iterations), Convert.FromBase64String(nonce), Convert.FromBase64String(wrapped), About(id, seal.Number)));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Says that the files are readable again, which takes the key they had.</summary>
    internal static SyncSeal Off(IEnumerable<SyncKey> keys, int number) =>
        new(SyncSeal.Known, number, null, Signatures: string.Join(' ', keys.OrderBy(k => k.Id, StringComparer.Ordinal).Select(k => $"{k.Id}:{Convert.ToHexString(Sign(k, number))}")));

    internal static bool IsSigned(SyncSeal seal, IEnumerable<SyncKey> keys)
    {
        var signatures = (seal.Signatures ?? "").Split(' ');
        return keys.Any(k => signatures.Any(s => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(s), Encoding.UTF8.GetBytes($"{k.Id}:{Convert.ToHexString(Sign(k, seal.Number))}"))));
    }

    private static byte[] Sign(SyncKey key, int number) => HMACSHA256.HashData(key.Secret, Encoding.UTF8.GetBytes($"offworld budget sync off|{number}"));

    /// <summary>As the text of a file: a line that says which key it needs, and one with all the rest.</summary>
    internal static string Encrypt(string text, SyncKey key, int number)
    {
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes(text));
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        return JsonSerializer.Serialize(new Head(1, key.Id, number, Convert.ToBase64String(nonce)), Json) + "\n" + Convert.ToBase64String(Seal(key.Secret, nonce, packed.ToArray(), Content(key.Id, number))) + "\n";
    }

    /// <summary>What an encrypted file says in its first line, or null when it isn't encrypted.</summary>
    internal static Head? HeadOf(string? firstLine)
    {
        try
        {
            return firstLine is not null && firstLine.Contains("\"encrypted\"", StringComparison.Ordinal) ? JsonSerializer.Deserialize<Head>(firstLine, Json) is { Key: { } key, Nonce: not null } head && SyncSeal.IsKeyName(key) ? head : null : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether this can be the first line of an encrypted file of which too little is here to tell.</summary>
    internal static bool IsUnclear(string? firstLine)
    {
        return HeadOf(firstLine) is null && (string.IsNullOrEmpty(firstLine) || firstLine[0] == '\0' || Start.StartsWith(firstLine, StringComparison.Ordinal) || IsMarked(firstLine));
    }

    private const string Start = "{\"encrypted\"";

    /// <summary>Whether the file is encrypted for certain, even if no more than that is here.</summary>
    internal static bool IsMarked(string? firstLine) => firstLine?.StartsWith(Start, StringComparison.Ordinal) == true;

    /// <summary>Whether this is the first line of a file that isn't encrypted, and not the beginning of one that hasn't arrived in full.</summary>
    internal static bool IsReadable(string? firstLine)
    {
        try
        {
            using var json = JsonDocument.Parse(firstLine ?? "");
            return json.RootElement.ValueKind == JsonValueKind.Object && !json.RootElement.TryGetProperty("encrypted", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>What was encrypted, or null when a part of the file is missing or was changed.</summary>
    internal static string? Decrypt(string[] lines, SyncKey key)
    {
        try
        {
            if (lines.Length != 2 || HeadOf(lines[0]) is not { Encrypted: 1 } head)
                return null;
            using var packed = new MemoryStream(Unseal(key.Secret, Convert.FromBase64String(head.Nonce), Convert.FromBase64String(lines[1]), Content(key.Id, head.Number)));
            using var text = new StreamReader(new GZipStream(packed, CompressionMode.Decompress), Encoding.UTF8);
            return text.ReadToEnd();
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A key, encrypted with one made from the passphrase. Takes a moment.</summary>
    internal static (int Iterations, string Salt, string Nonce, string Wrapped) Wrap(string passphrase, byte[] key, byte[] about)
    {
        var (salt, nonce) = (RandomNumberGenerator.GetBytes(SaltSize), RandomNumberGenerator.GetBytes(NonceSize));
        return (Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(Seal(FromPassphrase(passphrase, salt, Iterations), nonce, key, about)));
    }

    /// <exception cref="CryptographicException">The passphrase is another one, or something of it was changed.</exception>
    internal static byte[] Unwrap(string passphrase, int iterations, string salt, string nonce, string wrapped, byte[] about) =>
        iterations is < FewestIterations or > MostIterations ? throw new CryptographicException()
            : Unseal(FromPassphrase(passphrase, Convert.FromBase64String(salt), iterations), Convert.FromBase64String(nonce), Convert.FromBase64String(wrapped), about);

    // What belongs to it without being secret. Changed, it doesn't open any more.
    private static byte[] About(string keyId, int number) => Encoding.UTF8.GetBytes($"offworld budget sync key|{keyId}|{number}");
    private static byte[] Content(string keyId, int number) => Encoding.UTF8.GetBytes($"offworld budget sync file|{keyId}|{number}");

    private static byte[] FromPassphrase(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, KeySize);

    private static byte[] Seal(byte[] key, byte[] nonce, byte[] plain, byte[] about)
    {
        var result = new byte[plain.Length + TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(0, plain.Length), result.AsSpan(plain.Length), about);
        return result;
    }

    private static byte[] Unseal(byte[] key, byte[] nonce, byte[] sealedText, byte[] about)
    {
        if (sealedText.Length < TagSize)
            throw new CryptographicException();
        var result = new byte[sealedText.Length - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, sealedText.AsSpan(0, result.Length), sealedText.AsSpan(result.Length), result, about);
        return result;
    }
}
