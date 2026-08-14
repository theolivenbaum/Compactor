using Compactor.Core.Jobs;
using Compactor.Core.Platform;

namespace Compactor.Tests;

/// <summary>
/// Covers platform detection and the on-disk-size probe. The interesting case is
/// a sparse file, which is the only way to make logical and physical size differ
/// without a Windows volume.
/// </summary>
public sealed class PlatformTests
{
    [Fact]
    public void BackendMatchesTheRunningPlatform()
    {
        var backend = CompactionBackend.Current;

        if (OperatingSystem.IsWindows())
        {
            Assert.True(backend.IsSupported);
            Assert.Null(backend.UnsupportedReason);
        }
        else
        {
            Assert.False(backend.IsSupported);
            Assert.False(string.IsNullOrWhiteSpace(backend.UnsupportedReason));
        }
    }

    [Fact]
    public void AnUnsupportedBackendThrowsRatherThanSilentlyDoingNothing()
    {
        var backend = new UnsupportedCompactionBackend("nope");

        Assert.False(backend.SupportsPath("/anything"));
        Assert.Null(backend.DetectCompression("/anything"));
        Assert.Throws<PlatformNotSupportedException>(() => backend.Expand(null!));
    }

    [Fact]
    public void PhysicalSizeOfAnOrdinaryFileIsAtLeastItsLength()
    {
        var path = Path.Combine(Path.GetTempPath(), $"compactor-size-{Guid.NewGuid():N}.bin");

        try
        {
            File.WriteAllBytes(path, new byte[128 * 1024]);

            var physical = PhysicalSize.Get(path, 128 * 1024);

            // Allocation rounds up to a block, so >= is the only safe assertion.
            Assert.True(physical >= 128 * 1024, $"got {physical}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SparseFilesReportLessOnDiskThanTheirLength()
    {
        if (!OperatingSystem.IsLinux() || !PhysicalSize.IsSupported)
        {
            // Only meaningful where statx works and the filesystem supports holes.
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), $"compactor-sparse-{Guid.NewGuid():N}.bin");

        try
        {
            // SetLength on a fresh file leaves a hole on ext4, btrfs, xfs, and tmpfs.
            using (var stream = File.Create(path))
            {
                stream.SetLength(64 * 1024 * 1024);
            }

            var logical = new FileInfo(path).Length;
            var physical = PhysicalSize.Get(path, logical);

            Assert.Equal(64 * 1024 * 1024, logical);
            Assert.True(physical < logical, $"expected a hole; logical {logical}, physical {physical}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingFilesFallBackToTheLogicalSize()
    {
        var path = Path.Combine(Path.GetTempPath(), $"compactor-absent-{Guid.NewGuid():N}.bin");

        Assert.Equal(1234, PhysicalSize.Get(path, 1234));
    }

    [Fact]
    public void PauseTokenBlocksUntilResumed()
    {
        using var source = new PauseTokenSource();
        var token = source.Token;

        Assert.False(token.IsPaused);
        Assert.False(token.WaitWhilePaused());

        source.Pause();
        Assert.True(token.IsPaused);
        Assert.True(source.IsPaused);

        var released = 0;
        var waiter = Task.Run(() =>
        {
            token.WaitWhilePaused();
            Interlocked.Exchange(ref released, 1);
        });

        Thread.Sleep(50);
        Assert.Equal(0, Volatile.Read(ref released));

        source.Resume();
        Assert.True(waiter.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Volatile.Read(ref released));
    }

    [Fact]
    public void ADefaultPauseTokenIsNeverPaused()
    {
        var token = default(PauseToken);

        Assert.False(token.IsPaused);
        Assert.False(token.WaitWhilePaused());
    }

    [Fact]
    public void TogglingReportsTheNewState()
    {
        using var source = new PauseTokenSource();

        Assert.True(source.Toggle());
        Assert.True(source.IsPaused);
        Assert.False(source.Toggle());
        Assert.False(source.IsPaused);
    }

    [Fact]
    public void CancellingAPausedWaitThrows()
    {
        using var source = new PauseTokenSource();
        using var cancellation = new CancellationTokenSource();

        source.Pause();
        var token = source.Token;

        var waiter = Task.Run(() => token.WaitWhilePaused(cancellation.Token));
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => waiter.GetAwaiter().GetResult());
    }
}
