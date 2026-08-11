using Compactor.Core.Configuration;
using Compactor.Core.Jobs;
using Compactor.Core.Persistence;
using Compactor.Core.Scanning;
using Compactor.Tests.Fakes;

namespace Compactor.Tests;

/// <summary>Covers how files get sorted into the three buckets, and pruning.</summary>
public sealed class FolderScannerTests
{
    [Fact]
    public void FilesLargerThanTheFloor_AreCompressible()
    {
        using var tree = new TempTree();
        tree.AddFile("big.txt", 64 * 1024);

        var result = Scan(tree, GlobSet.Empty);

        Assert.Equal(1, result.Folder.Count(FileKind.Compressible));
        Assert.Equal(0, result.Folder.Count(FileKind.Skipped));
        Assert.True(result.Completed);
    }

    [Fact]
    public void TinyFiles_AreSkipped()
    {
        using var tree = new TempTree();
        tree.AddFile("tiny.txt", 100);
        tree.AddFile("exactly-at-the-floor.txt", FolderScanner.MinimumCompressibleSize);

        var result = Scan(tree, GlobSet.Empty);

        Assert.Equal(0, result.Folder.Count(FileKind.Compressible));
        Assert.Equal(2, result.Folder.Count(FileKind.Skipped));
    }

    [Fact]
    public void FilesSmallerOnDiskThanTheirLength_AreAlreadyCompressed()
    {
        using var tree = new TempTree();
        tree.AddFile("compressed.bin", 100 * 1024);
        tree.SetPhysicalSize("compressed.bin", 40 * 1024);

        var result = Scan(tree, GlobSet.Empty);

        Assert.Equal(1, result.Folder.Count(FileKind.Compressed));
        Assert.Equal(40 * 1024, result.Folder.Summary.Compressed.PhysicalSize);
        Assert.Equal(100 * 1024, result.Folder.Summary.Compressed.LogicalSize);
    }

    [Fact]
    public void ExcludedFiles_AreSkippedButStillCounted()
    {
        using var tree = new TempTree();
        tree.AddFile("keep.txt", 64 * 1024);
        tree.AddFile("movie.mkv", 64 * 1024);

        var result = Scan(tree, GlobSet.Build(["*.mkv"]));

        Assert.Equal(1, result.Folder.Count(FileKind.Compressible));
        Assert.Equal(1, result.Folder.Count(FileKind.Skipped));

        // Excluded is not invisible: the folder total still reflects the file.
        Assert.Equal(2, result.Folder.Summary.TotalCount);
        Assert.Equal(128 * 1024, result.Folder.Summary.LogicalSize);
    }

    [Fact]
    public void ExcludedDirectories_AreNotDescendedInto()
    {
        using var tree = new TempTree();
        tree.AddFile("keep/a.txt", 64 * 1024);
        tree.AddFile("node_modules/deep/nested/b.txt", 64 * 1024);

        var result = Scan(tree, GlobSet.Build(["*node_modules*"]));

        // Pruning means the file inside is never seen at all, not merely skipped.
        Assert.Equal(1, result.Folder.Summary.TotalCount);
        Assert.Equal(1, result.Folder.Count(FileKind.Compressible));
    }

    [Fact]
    public void KnownIncompressibleFiles_AreSkipped()
    {
        using var tree = new TempTree();
        var path = tree.AddFile("already-tried.bin", 64 * 1024);

        var filter = new HashFilter();
        filter.Insert(path);

        var result = Scan(tree, GlobSet.Empty, filter);

        Assert.Equal(0, result.Folder.Count(FileKind.Compressible));
        Assert.Equal(1, result.Folder.Count(FileKind.Skipped));
    }

    [Fact]
    public void ReadOnlyFiles_AreSkipped()
    {
        using var tree = new TempTree();
        tree.AddFile("locked.txt", 64 * 1024, FileAttributes.ReadOnly);

        var result = Scan(tree, GlobSet.Empty);

        Assert.Equal(1, result.Folder.Count(FileKind.Skipped));
    }

    [Fact]
    public void RelativePaths_AreRelativeToTheRoot()
    {
        using var tree = new TempTree();
        tree.AddFile(Path.Combine("sub", "dir", "file.txt"), 64 * 1024);

        var result = Scan(tree, GlobSet.Empty);
        var file = Assert.Single(result.Folder.Files(FileKind.Compressible));

        Assert.Equal(Path.Combine("sub", "dir", "file.txt"), file.RelativePath);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(tree.Root, "sub", "dir", "file.txt")),
            result.Folder.FullPath(file));
    }

    [Fact]
    public void ProgressIsReported()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 40; i++)
        {
            tree.AddFile($"file{i}.txt", 8 * 1024);
        }

        var reports = new List<ScanProgress>();
        var scanner = new FolderScanner(GlobSet.Empty)
        {
            SizeProbe = tree.SizeProbe,
            ProgressInterval = TimeSpan.Zero,
        };

        scanner.Scan(tree.Root, new SynchronousProgress<ScanProgress>(reports.Add));

        Assert.NotEmpty(reports);
        Assert.Equal(40, reports[^1].Summary.TotalCount);
    }

    [Fact]
    public void CancellationYieldsAPartialResultRatherThanNothing()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 200; i++)
        {
            tree.AddFile($"file{i}.txt", 1024);
        }

        using var cancellation = new CancellationTokenSource();
        var scanner = new FolderScanner(GlobSet.Empty)
        {
            SizeProbe = tree.SizeProbe,

            // Without this the default 50 ms throttle means a small tree finishes
            // before any report lands, and nothing ever cancels.
            ProgressInterval = TimeSpan.Zero,
        };

        // Cancel as soon as the first progress report lands.
        var progress = new SynchronousProgress<ScanProgress>(_ => cancellation.Cancel());
        var result = scanner.Scan(
            tree.Root,
            progress,
            pause: default,
            cancellationToken: cancellation.Token);

        Assert.False(result.Completed);
        Assert.True(result.Folder.Summary.TotalCount < 200);
    }

    [Fact]
    public async Task PausedScan_MakesNoProgressUntilResumed()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 500; i++)
        {
            tree.AddFile($"file{i}.txt", 1024);
        }

        using var pauseSource = new PauseTokenSource();
        pauseSource.Pause();

        var scanner = new FolderScanner(GlobSet.Empty) { SizeProbe = tree.SizeProbe };
        var task = scanner.ScanAsync(tree.Root, pause: pauseSource.Token);

        // It cannot finish while held. A pass here after a short wait is evidence
        // the pause gate is actually being observed.
        var finishedWhilePaused = await Task.WhenAny(task, Task.Delay(150)) == task;
        Assert.False(finishedWhilePaused);

        pauseSource.Resume();
        var result = await task;

        Assert.True(result.Completed);
        Assert.Equal(500, result.Folder.Summary.TotalCount);
    }

    [Fact]
    public void EmptyFolder_ScansToAnEmptySummary()
    {
        using var tree = new TempTree();

        var result = Scan(tree, GlobSet.Empty);

        Assert.True(result.Completed);
        Assert.Equal(0, result.Folder.Summary.TotalCount);
        Assert.Equal(1.0, result.Folder.Summary.Ratio);
    }

    private static ScanResult Scan(TempTree tree, GlobSet excludes, HashFilter? filter = null) =>
        new FolderScanner(excludes, filter) { SizeProbe = tree.SizeProbe }.Scan(tree.Root);
}

/// <summary>
/// An <see cref="IProgress{T}"/> that invokes inline. <see cref="Progress{T}"/>
/// posts to a synchronization context, which in a test means reports arrive after
/// the assertions.
/// </summary>
internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
