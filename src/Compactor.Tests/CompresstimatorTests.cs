using Compactor.Core.Estimation;
using Compactor.Core.Jobs;

namespace Compactor.Tests;

/// <summary>
/// The estimator only has to separate "worth handing to Windows" from "do not
/// bother", so the assertions are about which side of
/// <see cref="FileCompactor.CompressibilityThreshold"/> a payload lands on.
/// </summary>
public sealed class CompresstimatorTests
{
    private readonly Compresstimator _estimator = new();

    [Fact]
    public void HighlyRedundantData_LooksCompressible()
    {
        var data = new byte[2 * 1024 * 1024]; // all zeroes

        var ratio = Estimate(data);

        Assert.True(ratio < 0.1, $"expected a tiny ratio, got {ratio:F3}");
        Assert.True(ratio < FileCompactor.CompressibilityThreshold);
    }

    [Fact]
    public void RandomData_LooksIncompressible()
    {
        var data = new byte[2 * 1024 * 1024];
        Random.Shared.NextBytes(data);

        var ratio = Estimate(data);

        Assert.True(
            ratio >= FileCompactor.CompressibilityThreshold,
            $"expected random data to be rejected, got {ratio:F3}");
    }

    [Fact]
    public void EnglishishText_LooksCompressible()
    {
        var line = "the quick brown fox jumps over the lazy dog, and then does it again\n";
        var data = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(line, 20_000)));

        var ratio = Estimate(data);

        Assert.True(ratio < FileCompactor.CompressibilityThreshold, $"got {ratio:F3}");
    }

    [Fact]
    public void EmptyStream_IsReportedAsIncompressible()
    {
        Assert.Equal(1.0, Estimate([]));
    }

    [Fact]
    public void SmallFile_IsSampledInFull()
    {
        var estimator = new Compresstimator(blockSize: 4096);

        // 16 KiB is under the small-file threshold, so every block is read.
        Assert.Equal(4, estimator.PlanSampleCount(16 * 1024));
    }

    [Fact]
    public void LargeFile_IsSampledSparsely()
    {
        var estimator = new Compresstimator(blockSize: 8192);

        var blocks = estimator.PlanSampleCount(4L * 1024 * 1024 * 1024);
        var bytesRead = (long)blocks * 8192;

        Assert.InRange(blocks, 8, 512);
        Assert.True(bytesRead < 8 * 1024 * 1024, $"would read {bytesRead} bytes of a 4 GiB file");
    }

    [Fact]
    public void SampleCount_NeverExceedsTheFile()
    {
        var estimator = new Compresstimator(blockSize: 8192);

        Assert.Equal(1, estimator.PlanSampleCount(1));
        Assert.Equal(1, estimator.PlanSampleCount(8192));
    }

    [Fact]
    public void EstimateOnFileStream_RestoresThePosition()
    {
        var path = Path.Combine(Path.GetTempPath(), $"compactor-est-{Guid.NewGuid():N}.bin");

        try
        {
            File.WriteAllBytes(path, new byte[128 * 1024]);

            using var stream = File.OpenRead(path);
            stream.Position = 42;

            _estimator.Estimate(stream);

            Assert.Equal(42, stream.Position);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockSizeBelowTheFloor_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Compresstimator(blockSize: 16));
    }

    private double Estimate(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        return _estimator.Estimate(stream, data.Length);
    }
}
