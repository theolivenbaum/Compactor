namespace Compactor.Core.Scanning;

/// <summary>Which of a folder's three buckets a file belongs to.</summary>
public enum FileKind
{
    /// <summary>Already compacted — occupies less disk than its logical size.</summary>
    Compressed,

    /// <summary>Eligible for compaction.</summary>
    Compressible,

    /// <summary>Excluded, too small, or already known to be incompressible.</summary>
    Skipped,
}

/// <summary>One file, as the scanner saw it.</summary>
/// <param name="RelativePath">Path relative to the scanned root.</param>
/// <param name="LogicalSize">The file's length.</param>
/// <param name="PhysicalSize">What it occupies on disk.</param>
public readonly record struct ScannedFile(string RelativePath, long LogicalSize, long PhysicalSize)
{
    /// <summary>Disk saved relative to the logical size; zero when uncompacted.</summary>
    public long Saved => Math.Max(0, LogicalSize - PhysicalSize);
}

/// <summary>Aggregate counts and sizes for one bucket.</summary>
/// <param name="Count">Number of files.</param>
/// <param name="LogicalSize">Sum of logical sizes.</param>
/// <param name="PhysicalSize">Sum of on-disk sizes.</param>
public readonly record struct GroupSummary(int Count, long LogicalSize, long PhysicalSize)
{
    /// <summary>An empty group.</summary>
    public static GroupSummary Empty => default;

    /// <summary>Physical over logical, or 1.0 for an empty group.</summary>
    public double Ratio => LogicalSize == 0 ? 1.0 : (double)PhysicalSize / LogicalSize;
}

/// <summary>An immutable snapshot of a folder's state, safe to hand to the UI.</summary>
/// <param name="LogicalSize">Sum of every file's logical size.</param>
/// <param name="PhysicalSize">Sum of every file's on-disk size.</param>
/// <param name="Compressible">The compressible bucket.</param>
/// <param name="Compressed">The already-compacted bucket.</param>
/// <param name="Skipped">The skipped bucket.</param>
public readonly record struct FolderSummary(
    long LogicalSize,
    long PhysicalSize,
    GroupSummary Compressible,
    GroupSummary Compressed,
    GroupSummary Skipped)
{
    /// <summary>An empty summary.</summary>
    public static FolderSummary Empty => default;

    /// <summary>Total files across all three buckets.</summary>
    public int TotalCount => Compressible.Count + Compressed.Count + Skipped.Count;

    /// <summary>Disk already saved by existing compaction.</summary>
    public long Saved => Math.Max(0, LogicalSize - PhysicalSize);

    /// <summary>Physical over logical across the whole folder.</summary>
    public double Ratio => LogicalSize == 0 ? 1.0 : (double)PhysicalSize / LogicalSize;
}

/// <summary>A queue of files plus its running totals.</summary>
internal sealed class FileGroup
{
    private readonly Queue<ScannedFile> _files = new();

    public int Count => _files.Count;

    public long LogicalSize { get; private set; }

    public long PhysicalSize { get; private set; }

    public GroupSummary Summary => new(_files.Count, LogicalSize, PhysicalSize);

    public IReadOnlyCollection<ScannedFile> Files => _files;

    public void Push(in ScannedFile file)
    {
        LogicalSize += file.LogicalSize;
        PhysicalSize += file.PhysicalSize;
        _files.Enqueue(file);
    }

    public bool TryPop(out ScannedFile file)
    {
        if (!_files.TryDequeue(out file))
        {
            return false;
        }

        LogicalSize -= file.LogicalSize;
        PhysicalSize -= file.PhysicalSize;
        return true;
    }
}

/// <summary>
/// A scanned folder: three queues of files with running totals, which the
/// compaction engine drains and refills as files move between buckets.
/// </summary>
/// <remarks>
/// Not thread-safe. The engine mutates it from one thread and publishes
/// <see cref="Summary"/> snapshots to the UI.
/// </remarks>
public sealed class FolderInfo(string rootPath)
{
    private readonly FileGroup _compressible = new();
    private readonly FileGroup _compressed = new();
    private readonly FileGroup _skipped = new();

    /// <summary>The folder that was scanned.</summary>
    public string RootPath { get; } = rootPath;

    /// <summary>Sum of every file's logical size.</summary>
    public long LogicalSize { get; private set; }

    /// <summary>Sum of every file's on-disk size.</summary>
    public long PhysicalSize { get; private set; }

    /// <summary>An immutable snapshot of the current totals.</summary>
    public FolderSummary Summary => new(
        LogicalSize,
        PhysicalSize,
        _compressible.Summary,
        _compressed.Summary,
        _skipped.Summary);

    /// <summary>The files in one bucket. Enumerate before mutating.</summary>
    public IReadOnlyCollection<ScannedFile> Files(FileKind kind) => Group(kind).Files;

    /// <summary>How many files are in one bucket.</summary>
    public int Count(FileKind kind) => Group(kind).Count;

    /// <summary>Adds a file to a bucket.</summary>
    public void Push(FileKind kind, in ScannedFile file)
    {
        LogicalSize += file.LogicalSize;
        PhysicalSize += file.PhysicalSize;
        Group(kind).Push(file);
    }

    /// <summary>Removes the oldest file from a bucket.</summary>
    public bool TryPop(FileKind kind, out ScannedFile file)
    {
        if (!Group(kind).TryPop(out file))
        {
            return false;
        }

        LogicalSize -= file.LogicalSize;
        PhysicalSize -= file.PhysicalSize;
        return true;
    }

    /// <summary>Resolves a scanned file's path back to something openable.</summary>
    public string FullPath(in ScannedFile file) => Path.Combine(RootPath, file.RelativePath);

    private FileGroup Group(FileKind kind) => kind switch
    {
        FileKind.Compressible => _compressible,
        FileKind.Compressed => _compressed,
        FileKind.Skipped => _skipped,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
