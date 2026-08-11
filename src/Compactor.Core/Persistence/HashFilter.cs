using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

namespace Compactor.Core.Persistence;

/// <summary>
/// An append-only set of path hashes, used to remember which files Windows has
/// already refused to compress so that re-running over a folder skips them.
/// </summary>
/// <remarks>
/// <para>
/// A port of the Rust <c>hashfilter</c> crate. The on-disk format is unchanged in
/// shape — a bare sequence of 16-byte little-endian hashes, safe to append to
/// from several processes at once — but the hash is XxHash128 over the UTF-8 path
/// rather than SipHash-2-4 over Rust's <c>Hash</c> encoding, so the file is not
/// interchangeable with the Rust build's. <see cref="Configuration.AppPaths"/>
/// gives it a different name for exactly that reason.
/// </para>
/// <para>
/// This is a cache, not a database: a lost or truncated file costs a little time
/// on the next run and nothing else. Loads therefore tolerate a trailing partial
/// record instead of failing.
/// </para>
/// </remarks>
public sealed class HashFilter
{
    private const int RecordSize = 16;

    private readonly HashSet<UInt128> _seen = [];
    private readonly List<UInt128> _pending = [];
    private readonly Lock _gate = new();

    private long _loadedOffset;

    /// <summary>Creates a filter backed by <paramref name="path"/>.</summary>
    public HashFilter(string? path = null) => Path = path;

    /// <summary>Where the filter persists, or <c>null</c> for in-memory only.</summary>
    public string? Path { get; private set; }

    /// <summary>How many distinct hashes are known.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _seen.Count;
            }
        }
    }

    /// <summary>Points the filter at a different file, discarding the read offset.</summary>
    public void SetBacking(string path)
    {
        lock (_gate)
        {
            Path = path;
            _loadedOffset = 0;
        }
    }

    /// <summary>
    /// Reads any records added since the last load — including by other processes.
    /// Missing or unreadable files are not an error.
    /// </summary>
    public void Load()
    {
        lock (_gate)
        {
            if (Path is null || !File.Exists(Path))
            {
                return;
            }

            try
            {
                using var stream = new FileStream(
                    Path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                if (_loadedOffset > 0)
                {
                    if (_loadedOffset > stream.Length)
                    {
                        // The file shrank underneath us; start over.
                        _loadedOffset = 0;
                        _seen.Clear();
                    }
                    else
                    {
                        stream.Seek(_loadedOffset, SeekOrigin.Begin);
                    }
                }

                Span<byte> record = stackalloc byte[RecordSize];

                while (stream.ReadAtLeast(record, RecordSize, throwOnEndOfStream: false) == RecordSize)
                {
                    _seen.Add(ReadUInt128(record));
                    _loadedOffset += RecordSize;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A cache we cannot read is a cache we do without.
            }
        }
    }

    /// <summary>
    /// Appends everything inserted since the last save. Uses an exclusive lock over
    /// the appended region so concurrent Compactor instances cannot interleave
    /// half-written records.
    /// </summary>
    public void Save()
    {
        lock (_gate)
        {
            if (Path is null || _pending.Count == 0)
            {
                return;
            }

            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            try
            {
                using var stream = new FileStream(
                    Path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite);

                // Discard a torn trailing record from an interrupted earlier write.
                var end = stream.Length;
                var remainder = end % RecordSize;
                if (remainder != 0)
                {
                    end -= remainder;
                    stream.SetLength(end);
                }

                stream.Seek(0, SeekOrigin.End);

                Span<byte> record = stackalloc byte[RecordSize];
                foreach (var key in _pending)
                {
                    WriteUInt128(record, key);
                    stream.Write(record);
                }

                stream.Flush(flushToDisk: true);

                // If nobody else appended while we held these, our own writes are
                // already in _seen and need not be re-read.
                if (_loadedOffset == end)
                {
                    _loadedOffset = stream.Length;
                }

                _pending.Clear();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Keep _pending so a later Save can retry.
            }
        }
    }

    /// <summary>Records <paramref name="path"/>. Returns false if already known.</summary>
    public bool Insert(string path)
    {
        var key = KeyFor(path);

        lock (_gate)
        {
            if (!_seen.Add(key))
            {
                return false;
            }

            _pending.Add(key);
            return true;
        }
    }

    /// <summary>Whether <paramref name="path"/> has been recorded.</summary>
    public bool Contains(string path)
    {
        var key = KeyFor(path);

        lock (_gate)
        {
            return _seen.Contains(key);
        }
    }

    /// <summary>Forgets everything, on disk and in memory.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _seen.Clear();
            _pending.Clear();
            _loadedOffset = 0;

            if (Path is not null && File.Exists(Path))
            {
                try
                {
                    File.Delete(Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Nothing useful to do; the in-memory set is cleared regardless.
                }
            }
        }
    }

    /// <summary>
    /// Hashes a path. Paths are compared case-insensitively on Windows, matching
    /// how the filesystem itself compares them.
    /// </summary>
    internal static UInt128 KeyFor(string path)
    {
        var normalized = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        var bytes = Encoding.UTF8.GetBytes(normalized);
        var hash = XxHash128.Hash(bytes);
        return ReadUInt128(hash);
    }

    private static UInt128 ReadUInt128(ReadOnlySpan<byte> bytes) => new(
        upper: BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..16]),
        lower: BinaryPrimitives.ReadUInt64LittleEndian(bytes[..8]));

    private static void WriteUInt128(Span<byte> destination, UInt128 value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination[..8], (ulong)value);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..16], (ulong)(value >> 64));
    }
}
