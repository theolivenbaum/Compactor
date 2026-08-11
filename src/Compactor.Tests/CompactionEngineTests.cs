using Compactor.Core;
using Compactor.Core.Configuration;
using Compactor.Core.Jobs;
using Compactor.Core.Persistence;
using Compactor.Core.Platform;
using Compactor.Core.Scanning;
using Compactor.Tests.Fakes;

namespace Compactor.Tests;

/// <summary>
/// Exercises the engine against a fake backend: which bucket a file ends up in,
/// what the counters say, and what happens when a run is stopped.
/// </summary>
public sealed class CompactionEngineTests
{
    [Fact]
    public async Task SuccessfulCompaction_MovesFilesToCompressed()
    {
        using var tree = new TempTree();
        tree.AddFile("a.txt", 64 * 1024);
        tree.AddFile("b.txt", 64 * 1024);

        var backend = new FakeCompactionBackend();
        var folder = Scan(tree);

        // Report a smaller on-disk size afterwards, as a real compaction would.
        var engine = new CompactionEngine(backend)
        {
            SizeProbe = (_, logical) => logical / 2,
            UseEstimator = false,
        };

        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.True(result.Completed);
        Assert.Equal(2, result.Processed);
        Assert.Equal(2, result.Succeeded);
        Assert.Equal(0, result.Failed);
        Assert.Equal(2, folder.Count(FileKind.Compressed));
        Assert.Equal(0, folder.Count(FileKind.Compressible));
        Assert.Equal(64 * 1024, result.Saved);
        Assert.All(backend.CompressCalls, a => Assert.Equal(CompressionAlgorithm.Xpress8k, a));
    }

    [Fact]
    public async Task WindowsReportingSuccessWithoutShrinking_IsTreatedAsIncompressible()
    {
        using var tree = new TempTree();
        tree.AddFile("stubborn.bin", 64 * 1024);

        var filter = new HashFilter();
        var folder = Scan(tree);

        // The backend claims success but the file is exactly as big as before —
        // the case the Rust original had to work around by re-measuring.
        var engine = new CompactionEngine(new FakeCompactionBackend(), filter)
        {
            SizeProbe = (_, logical) => logical,
            UseEstimator = false,
        };

        await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.Equal(1, folder.Count(FileKind.Skipped));
        Assert.Equal(0, folder.Count(FileKind.Compressed));
        Assert.Equal(1, filter.Count);
    }

    [Fact]
    public async Task NotBeneficial_IsRememberedForNextTime()
    {
        using var tree = new TempTree();
        var path = tree.AddFile("random.bin", 64 * 1024);

        var backend = new FakeCompactionBackend().Script(CompactionOutcome.NotBeneficial);
        var filter = new HashFilter();
        var folder = Scan(tree);

        var engine = new CompactionEngine(backend, filter) { UseEstimator = false };
        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Lzx);

        Assert.Equal(1, result.Incompressible);
        Assert.Equal(0, result.Succeeded);
        Assert.Equal(1, folder.Count(FileKind.Skipped));
        Assert.True(filter.Contains(path));
    }

    [Fact]
    public async Task TheEstimatorRejectsRandomDataBeforeTheBackendSeesIt()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "noise.bin");
        var noise = new byte[256 * 1024];
        Random.Shared.NextBytes(noise);
        await File.WriteAllBytesAsync(path, noise);

        var backend = new FakeCompactionBackend();
        var folder = Scan(tree);

        var engine = new CompactionEngine(backend) { UseEstimator = true };
        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.Equal(1, result.Incompressible);
        Assert.Empty(backend.CompressCalls);
    }

    [Fact]
    public async Task Expansion_MovesFilesBackToCompressible()
    {
        using var tree = new TempTree();
        tree.AddFile("a.bin", 100 * 1024);
        tree.SetPhysicalSize("a.bin", 30 * 1024);

        var backend = new FakeCompactionBackend();
        var folder = Scan(tree);

        Assert.Equal(1, folder.Count(FileKind.Compressed));

        var engine = new CompactionEngine(backend);
        var result = await engine.ExpandAsync(folder);

        Assert.True(result.Completed);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, backend.ExpandCalls);
        Assert.Equal(1, folder.Count(FileKind.Compressible));
        Assert.Equal(0, folder.Count(FileKind.Compressed));

        // Expanding costs disk, so Saved is negative.
        Assert.Equal(-(70 * 1024), result.Saved);
    }

    [Fact]
    public async Task FailedFiles_AreCountedAndReported()
    {
        using var tree = new TempTree();
        tree.AddFile("a.txt", 64 * 1024);

        var backend = new FakeCompactionBackend
        {
            ThrowOnCompress = () => new IOException("access denied"),
        };

        var folder = Scan(tree);
        var engine = new CompactionEngine(backend) { UseEstimator = false };

        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Succeeded);
        Assert.True(result.Completed);
        Assert.Contains("access denied", Assert.Single(result.Errors));
        Assert.Equal(1, folder.Count(FileKind.Skipped));
    }

    [Fact]
    public async Task AnUnsupportedBackend_RefusesRatherThanPretending()
    {
        using var tree = new TempTree();
        tree.AddFile("a.txt", 64 * 1024);

        var backend = new FakeCompactionBackend
        {
            IsSupported = false,
            UnsupportedReason = "no WOF here",
        };

        var folder = Scan(tree);
        var engine = new CompactionEngine(backend);

        var thrown = await Assert.ThrowsAsync<PlatformNotSupportedException>(
            () => engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k));

        Assert.Equal("no WOF here", thrown.Message);

        // The queue must be intact: nothing was attempted.
        Assert.Equal(1, folder.Count(FileKind.Compressible));
    }

    [Fact]
    public async Task StoppingMidRun_LeavesTheRemainderQueued()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 50; i++)
        {
            tree.AddFile($"file{i}.txt", 8 * 1024);
        }

        using var cancellation = new CancellationTokenSource();
        var folder = Scan(tree);

        var engine = new CompactionEngine(new FakeCompactionBackend())
        {
            SizeProbe = (_, logical) => logical / 2,
            UseEstimator = false,
            ProgressInterval = TimeSpan.Zero,
        };

        var seen = 0;
        var progress = new SynchronousProgress<CompactionProgress>(_ =>
        {
            if (++seen == 4)
            {
                cancellation.Cancel();
            }
        });

        var result = await engine.CompressAsync(
            folder,
            CompressionAlgorithm.Xpress8k,
            progress,
            cancellationToken: cancellation.Token);

        Assert.False(result.Completed);
        Assert.True(result.Processed < 50, $"processed {result.Processed} of 50");

        // Everything not consumed is back in the compressible queue, so a second
        // run picks up exactly where this one stopped.
        Assert.Equal(50 - result.Processed, folder.Count(FileKind.Compressible));
        Assert.Equal(50, folder.Summary.TotalCount);
    }

    [Fact]
    public async Task RunningInParallel_StillAccountsForEveryFile()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 40; i++)
        {
            tree.AddFile($"file{i}.txt", 8 * 1024);
        }

        var folder = Scan(tree);
        var engine = new CompactionEngine(new FakeCompactionBackend())
        {
            Parallelism = 4,
            SizeProbe = (_, logical) => logical / 2,
            UseEstimator = false,
        };

        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.True(result.Completed);
        Assert.Equal(40, result.Processed);
        Assert.Equal(40, folder.Count(FileKind.Compressed));
        Assert.Equal(40, folder.Summary.TotalCount);
    }

    [Fact]
    public async Task NothingToDo_CompletesImmediately()
    {
        using var tree = new TempTree();
        tree.AddFile("tiny.txt", 100);

        var folder = Scan(tree);
        var engine = new CompactionEngine(new FakeCompactionBackend());

        var result = await engine.CompressAsync(folder, CompressionAlgorithm.Xpress8k);

        Assert.True(result.Completed);
        Assert.Equal(0, result.Processed);
        Assert.Equal(0, result.Saved);
    }

    private static FolderInfo Scan(TempTree tree) =>
        new FolderScanner(GlobSet.Empty) { SizeProbe = tree.SizeProbe }.Scan(tree.Root).Folder;
}
