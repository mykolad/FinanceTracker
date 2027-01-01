using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FinanceTracker.Storage;

/// <summary>
/// What is known on every device of a snapshot. It is synced like all else, so the list needs none of the files. Those hold the snapshot itself, and only the device that goes back to one reads it.
/// </summary>
/// <param name="Made">In milliseconds.</param>
/// <param name="Device">The one that took it, which also has it in its own database.</param>
/// <param name="Key">Of its own, so a new passphrase for the folder changes nothing about the file: this is written anew with all the rest.</param>
internal sealed record SharedSnapshot(long Made, string Reason, int Transactions, string? First, string? Last, string Device, string Key)
{
    /// <summary>Other kinds are safety copies of what a single device had when its data was replaced, and stay there.</summary>
    public static bool IsShared(SnapshotReason reason) => reason is SnapshotReason.User or SnapshotReason.Import;
}

/// <summary>
/// A snapshot in the sync folder, in a folder of its own that earlier versions of the app don't look at. Packed, and encrypted in pieces, as receipts can make it large.
/// </summary>
internal static class SnapshotFile
{
    internal const string FolderName = "snapshots", Extension = ".snapshot";
    private const int Piece = 1 << 20, NonceSize = 12, TagSize = 16;
    private static readonly byte[] Start = "OFFWORLD SNAPSHOT 1\n"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    /// <summary>It becomes part of a file's name, so nothing else may pass.</summary>
    internal static bool IsId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    internal static string PathOf(string folder, string id) => Path.Combine(folder, FolderName, id + Extension);

    /// <param name="packed">The state as the database keeps it.</param>
    /// <param name="content">What is in files such as receipts.</param>
    internal static void Write(string path, string id, byte[] key, byte[] packed, IReadOnlyList<Change> content)
    {
        // Under a name nobody reads first, so that no half of one is ever taken for it.
        using (var file = new FileStream(path + ".tmp", FileMode.Create))
        {
            file.Write(Start);
            using var pieces = new Pieces(file, id, key);
            using var zip = new GZipStream(pieces, CompressionLevel.Optimal);
            using (var state = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress))
                state.CopyTo(zip);
            foreach (var change in content)
                zip.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(change, Json) + "\n"));
        }
        File.Move(path + ".tmp", path, overwrite: false);
    }

    /// <summary>All of it, or null when a part is missing or was changed, such as while it is still on its way.</summary>
    internal static List<Change>? Read(string path, string id, byte[] key)
    {
        try
        {
            using var file = File.OpenRead(path);
            var start = new byte[Start.Length];
            file.ReadExactly(start);
            if (!start.AsSpan().SequenceEqual(Start))
                return null;
            using var packed = new MemoryStream();
            using var aes = new AesGcm(key, TagSize);
            var head = new byte[4 + NonceSize];
            for (var (i, isLast) = (0, false); !isLast; i++)
            {
                file.ReadExactly(head);
                var size = BinaryPrimitives.ReadInt32LittleEndian(head);
                // The last one is marked, or a file without its end would pass.
                isLast = size < 0;
                size &= int.MaxValue;
                if (size > Piece)
                    return null;
                var (sealedText, plain) = (new byte[size + TagSize], new byte[size]);
                file.ReadExactly(sealedText);
                aes.Decrypt(head.AsSpan(4), sealedText.AsSpan(0, size), sealedText.AsSpan(size), plain, About(id, i, isLast));
                packed.Write(plain);
            }
            packed.Position = 0;
            using var text = new StreamReader(new GZipStream(packed, CompressionMode.Decompress), Encoding.UTF8);
            var changes = new List<Change>();
            while (text.ReadLine() is { } line)
                changes.Add(JsonSerializer.Deserialize<Change>(line, Json)!);
            return changes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static byte[] About(string id, int number, bool isLast) => Encoding.UTF8.GetBytes($"offworld budget snapshot|{id}|{number}|{(isLast ? "end" : "")}");

    // Encrypts what is written to it, a piece at a time.
    private sealed class Pieces(Stream to, string id, byte[] key) : Stream
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private readonly byte[] _piece = new byte[Piece];
        private int _length, _number;
        private bool _isDone;

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (bytes.Length > 0)
            {
                if (_length == Piece)
                    Seal(isLast: false);
                var part = bytes[..Math.Min(bytes.Length, Piece - _length)];
                part.CopyTo(_piece.AsSpan(_length));
                _length += part.Length;
                bytes = bytes[part.Length..];
            }
        }

        private void Seal(bool isLast)
        {
            var (head, text) = (new byte[4 + NonceSize], new byte[_length + TagSize]);
            BinaryPrimitives.WriteInt32LittleEndian(head, isLast ? _length | int.MinValue : _length);
            RandomNumberGenerator.Fill(head.AsSpan(4));
            _aes.Encrypt(head.AsSpan(4), _piece.AsSpan(0, _length), text.AsSpan(0, _length), text.AsSpan(_length), About(id, _number++, isLast));
            to.Write(head);
            to.Write(text);
            _length = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isDone)
            {
                _isDone = true;
                Seal(isLast: true);
                _aes.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Reads a snapshot that another device took. It can run in the background: OneDrive may have to download the file first.</summary>
public sealed class SnapshotFetch
{
    private readonly string? _path;
    private readonly byte[] _key = [];

    /// <param name="path">Null when there is no such file, as without a sync folder.</param>
    internal SnapshotFetch(string id, bool isHere, string? path, byte[] key) => (Id, IsHere, _path, _key) = (id, isHere, path, key);

    public string Id { get; }

    /// <summary>It is in this device's own database.</summary>
    internal bool IsHere { get; }
    internal IReadOnlyList<Change>? Changes { get; private set; }

    /// <summary>All of it is here. Otherwise it is still on its way, or the folder doesn't have it.</summary>
    public bool IsReady => IsHere || Changes is not null;

    public void Run() => Changes = IsHere || _path is null ? null : SnapshotFile.Read(_path, Id, _key);
}
