using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Compactor.Core.Interop;

namespace Compactor.Core.Platform;

/// <summary>
/// Compaction via the Windows Overlay Filesystem file provider — the same
/// mechanism as <c>compact.exe /EXE:XPRESS8K</c>, driven through
/// <c>DeviceIoControl</c> rather than by shelling out.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsWofBackend : ICompactionBackend
{
    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public string? UnsupportedReason => null;

    /// <inheritdoc />
    public bool SupportsPath(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            var hresult = WofInterop.WofGetDriverVersion(
                handle.DangerousGetHandle(),
                WofInterop.WofProviderFile,
                out var version);

            return WofInterop.Succeeded(hresult) && version > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public CompressionAlgorithm? DetectCompression(string path)
    {
        var info = default(WofInterop.WofFileCompressionInfoV1);
        var length = (uint)Marshal.SizeOf<WofInterop.WofFileCompressionInfoV1>();

        var hresult = WofInterop.WofIsExternalFile(
            path,
            out var isExternal,
            out var provider,
            ref info,
            ref length);

        if (!WofInterop.Succeeded(hresult))
        {
            var code = WofInterop.HresultCode(hresult);
            throw new IOException(
                $"WofIsExternalFile failed for '{path}': "
                + new System.ComponentModel.Win32Exception(code).Message,
                hresult);
        }

        if (isExternal == 0 || provider != WofInterop.WofProviderFile)
        {
            return null;
        }

        return Enum.IsDefined(typeof(CompressionAlgorithm), (int)info.Algorithm)
            ? (CompressionAlgorithm)(int)info.Algorithm
            : null;
    }

    /// <inheritdoc />
    public CompactionOutcome Compress(SafeHandle handle, CompressionAlgorithm algorithm)
    {
        var input = WofInterop.SetExternalBackingInput.Create((uint)algorithm);

        var succeeded = WofInterop.DeviceIoControl(
            handle.DangerousGetHandle(),
            WofInterop.FsctlSetExternalBacking,
            ref input,
            (uint)Marshal.SizeOf<WofInterop.SetExternalBackingInput>(),
            nint.Zero,
            0,
            out _,
            nint.Zero);

        if (succeeded)
        {
            return CompactionOutcome.Compressed;
        }

        var error = Marshal.GetLastWin32Error();

        // Not an error: Windows checked and there is nothing to gain here.
        // The Rust original read DeviceIoControl's BOOL as an HRESULT, which made
        // SUCCEEDED() true for both outcomes and hid this case; it then inferred
        // it by re-measuring the file afterwards. We can just ask.
        return error == WofInterop.ErrorCompressionNotBeneficial
            ? CompactionOutcome.NotBeneficial
            : throw new IOException(
                $"FSCTL_SET_EXTERNAL_BACKING failed: {new System.ComponentModel.Win32Exception(error).Message}",
                error);
    }

    /// <inheritdoc />
    public CompactionOutcome Expand(SafeHandle handle)
    {
        var succeeded = WofInterop.DeviceIoControl(
            handle.DangerousGetHandle(),
            WofInterop.FsctlDeleteExternalBacking,
            nint.Zero,
            0,
            nint.Zero,
            0,
            out _,
            nint.Zero);

        if (succeeded)
        {
            return CompactionOutcome.Expanded;
        }

        var error = Marshal.GetLastWin32Error();

        // A file that was never externally backed reports these rather than
        // succeeding; from the caller's point of view it is already expanded.
        if (error is WofInterop.ErrorInvalidFunction
            or WofInterop.ErrorNotSupported
            or WofInterop.ErrorInvalidDeviceRequest)
        {
            return CompactionOutcome.Expanded;
        }

        throw new IOException(
            $"FSCTL_DELETE_EXTERNAL_BACKING failed: {new System.ComponentModel.Win32Exception(error).Message}",
            error);
    }
}
