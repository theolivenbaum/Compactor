using K4os.Compression.LZ4;

namespace Compactor.Core.Estimation;

/// <summary>
/// Guesses how well a file will compress by pushing a handful of evenly spaced
/// blocks through LZ4 and averaging the ratio.
/// </summary>
/// <remarks>
/// <para>
/// A port of the <c>compresstimator</c> crate the Rust build used. The point is
/// to spend a millisecond deciding not to spend a minute: a large incompressible
/// file is rejected after reading a few sampled blocks instead of tying up the
/// disk while Windows compresses and then discards the whole thing.
/// </para>
/// <para>
/// LZ4 at its fastest level is the yardstick, same as the original — it is a
/// stand-in for "is there any redundancy here at all", not a prediction of what
/// XPRESS or LZX will manage.
/// </para>
/// </remarks>
public sealed class Compresstimator
{
    /// <summary>The sample size the original used, and the WOF chunk size for XPRESS8K.</summary>
    public const int DefaultBlockSize = 8192;

    /// <summary>Files at or below this size are always sampled in full.</summary>
    private const long SmallFileThreshold = 64 * 1024;

    /// <summary>Never read more than this much of any single file.</summary>
    private const int MaxSampleBlocks = 512;

    /// <summary>Aim to sample roughly this fraction of a large file.</summary>
    private const double TargetSampleFraction = 0.01;

    private readonly int _blockSize;

    /// <summary>Creates an estimator sampling <paramref name="blockSize"/>-byte blocks.</summary>
    public Compresstimator(int blockSize = DefaultBlockSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(blockSize, 512);
        _blockSize = blockSize;
    }

    /// <summary>
    /// Estimates the compressed-to-original ratio of <paramref name="stream"/>.
    /// Values below 1.0 mean the file looks compressible; 1.0 or above means it
    /// does not.
    /// </summary>
    /// <param name="stream">A readable, seekable stream positioned anywhere.</param>
    /// <param name="length">The file's logical length.</param>
    public double Estimate(Stream stream, long length)
    {
        if (length <= 0)
        {
            return 1.0;
        }

        var blockCount = PlanSampleCount(length);
        var stride = blockCount > 1 ? (length - _blockSize) / (blockCount - 1) : 0;

        var input = new byte[_blockSize];
        var output = new byte[LZ4Codec.MaximumOutputSize(_blockSize)];

        long totalRead = 0;
        long totalCompressed = 0;

        for (var block = 0; block < blockCount; block++)
        {
            var offset = stride > 0 ? block * stride : 0;
            if (offset >= length)
            {
                break;
            }

            stream.Seek(offset, SeekOrigin.Begin);

            var read = ReadAtMost(stream, input, (int)Math.Min(_blockSize, length - offset));
            if (read == 0)
            {
                break;
            }

            var encoded = LZ4Codec.Encode(
                input.AsSpan(0, read),
                output.AsSpan(),
                LZ4Level.L00_FAST);

            totalRead += read;

            // A negative result means the block did not fit in the output buffer,
            // i.e. it grew. Count it as incompressible rather than discarding it.
            totalCompressed += encoded > 0 ? encoded : read;
        }

        return totalRead == 0 ? 1.0 : (double)totalCompressed / totalRead;
    }

    /// <summary>
    /// Estimates the ratio for an already-open file. The stream position is
    /// restored so the caller's handle is left as it was found.
    /// </summary>
    public double Estimate(FileStream stream)
    {
        var position = stream.Position;
        try
        {
            return Estimate(stream, stream.Length);
        }
        finally
        {
            stream.Position = position;
        }
    }

    /// <summary>How many blocks to sample from a file of <paramref name="length"/> bytes.</summary>
    internal int PlanSampleCount(long length)
    {
        var blocksInFile = (int)Math.Min(MaxSampleBlocks, (length + _blockSize - 1) / _blockSize);

        if (length <= SmallFileThreshold)
        {
            // Small enough that reading all of it costs nothing.
            return Math.Max(1, blocksInFile);
        }

        var target = (int)(length * TargetSampleFraction / _blockSize);
        return Math.Clamp(target, 8, Math.Min(MaxSampleBlocks, blocksInFile));
    }

    private static int ReadAtMost(Stream stream, byte[] buffer, int count)
    {
        var total = 0;

        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
