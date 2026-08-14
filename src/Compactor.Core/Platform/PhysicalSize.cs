using System.Runtime.InteropServices;
using Compactor.Core.Interop;

namespace Compactor.Core.Platform;

/// <summary>
/// Reports how much disk a file actually occupies — the number Compactor's whole
/// user interface is built around.
/// </summary>
/// <remarks>
/// <para>
/// The Rust original leaned on the <c>filesize</c> crate, which is
/// <c>GetCompressedFileSizeW</c> on Windows and <c>st_blocks * 512</c> elsewhere.
/// This is the same idea, done with what .NET offers:
/// </para>
/// <list type="bullet">
///   <item><description><b>Windows</b> — <c>GetCompressedFileSizeW</c>.</description></item>
///   <item><description><b>Linux</b> — <c>statx</c>, whose <c>struct statx</c> is
///   architecture-independent, unlike <c>struct stat</c>.</description></item>
///   <item><description><b>Anything else</b> — the logical length. Physical size
///   equals logical size, which is what you would see on a filesystem with
///   neither compression nor sparse files.</description></item>
/// </list>
/// </remarks>
public static partial class PhysicalSize
{
    private static bool _statxUnavailable;

    /// <summary>
    /// Signature for measuring a file: given a path and its logical length, return
    /// the bytes it occupies. The seam that lets the scanner and the compaction
    /// engine be tested on a platform whose real answer never changes.
    /// </summary>
    public delegate long Probe(string path, long logicalSize);

    /// <summary>The platform probe, as a delegate.</summary>
    public static Probe Default { get; } = Get;

    /// <summary>True when this platform can report a real on-disk size.</summary>
    public static bool IsSupported =>
        OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && !_statxUnavailable);

    /// <summary>
    /// Returns the bytes <paramref name="path"/> occupies on disk, or
    /// <paramref name="logicalSize"/> when the platform cannot say.
    /// </summary>
    public static long Get(string path, long logicalSize)
    {
        if (OperatingSystem.IsWindows())
        {
            return GetWindows(path, logicalSize);
        }

        if (OperatingSystem.IsLinux() && !_statxUnavailable)
        {
            return GetLinux(path, logicalSize);
        }

        return logicalSize;
    }

    private static long GetWindows(string path, long logicalSize)
    {
        var low = WofInterop.GetCompressedFileSize(path, out var high);

        if (low == WofInterop.InvalidFileSize && Marshal.GetLastWin32Error() != 0)
        {
            return logicalSize;
        }

        return (long)(((ulong)high << 32) | low);
    }

    private static long GetLinux(string path, long logicalSize)
    {
        try
        {
            var buffer = default(Statx);

            // AT_FDCWD with an absolute or cwd-relative path; AT_SYMLINK_NOFOLLOW
            // is deliberately omitted so we measure the file the scanner saw.
            if (statx(AtFdCwd, path, AtStatxSyncAsStat, StatxBlocks, ref buffer) != 0)
            {
                return logicalSize;
            }

            if ((buffer.Mask & StatxBlocks) == 0)
            {
                return logicalSize;
            }

            // stx_blocks is always in 512-byte units, regardless of stx_blksize.
            return checked((long)buffer.Blocks * 512);
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            // glibc older than 2.28 has no statx wrapper. Stop trying.
            _statxUnavailable = true;
            return logicalSize;
        }
        catch (OverflowException)
        {
            return logicalSize;
        }
    }

    private const int AtFdCwd = -100;
    private const int AtStatxSyncAsStat = 0x0000;
    private const uint StatxBlocks = 0x0000_0400; // STATX_BLOCKS

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8,
        SetLastError = true)]
    private static partial int statx(
        int dirfd,
        string pathname,
        int flags,
        uint mask,
        ref Statx statxbuf);

    /// <summary>
    /// <c>struct statx</c> from <c>linux/stat.h</c>. The layout is fixed across
    /// architectures, which is the entire reason this uses <c>statx</c> rather
    /// than <c>stat</c>. Only the fields up to <c>stx_blocks</c> are named; the
    /// rest is padding to the documented 256-byte size.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Size = 256)]
    private struct Statx
    {
        public uint Mask;         // stx_mask
        public uint BlockSize;    // stx_blksize
        public ulong Attributes;  // stx_attributes
        public uint HardLinks;    // stx_nlink
        public uint Uid;          // stx_uid
        public uint Gid;          // stx_gid
        public ushort Mode;       // stx_mode
        private readonly ushort _spare0;
        public ulong Inode;       // stx_ino
        public ulong Size;        // stx_size
        public ulong Blocks;      // stx_blocks
    }
}
