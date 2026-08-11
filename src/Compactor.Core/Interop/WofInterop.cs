using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Compactor.Core.Interop;

/// <summary>
/// P/Invoke surface for the Windows Overlay Filesystem file provider — the API
/// behind <c>compact.exe /EXE</c>.
/// </summary>
/// <remarks>
/// Declared with <see cref="LibraryImportAttribute"/> so the marshalling stubs
/// are source-generated, which keeps the tool trimmable and NativeAOT-friendly.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static partial class WofInterop
{
    internal const uint WofProviderFile = 2;
    internal const uint WofCurrentVersion = 1;
    internal const uint FileProviderCurrentVersion = 1;

    private const uint FileDeviceFileSystem = 0x0000_0009;
    private const uint MethodBuffered = 0;
    private const uint FileAnyAccess = 0;

    /// <summary><c>FSCTL_SET_EXTERNAL_BACKING</c> — 0x9030C.</summary>
    internal const uint FsctlSetExternalBacking =
        (FileDeviceFileSystem << 16) | (FileAnyAccess << 14) | (195 << 2) | MethodBuffered;

    /// <summary><c>FSCTL_DELETE_EXTERNAL_BACKING</c> — 0x90314.</summary>
    internal const uint FsctlDeleteExternalBacking =
        (FileDeviceFileSystem << 16) | (FileAnyAccess << 14) | (197 << 2) | MethodBuffered;

    /// <summary>Windows' way of saying "compressing this would make it bigger".</summary>
    internal const int ErrorCompressionNotBeneficial = 344;

    internal const int ErrorInvalidFunction = 1;
    internal const int ErrorNotSupported = 50;
    internal const int ErrorInvalidDeviceRequest = 1_001;

    /// <summary>Returned by <c>GetCompressedFileSize</c> on failure.</summary>
    internal const uint InvalidFileSize = 0xFFFF_FFFF;

    /// <summary><c>WOF_EXTERNAL_INFO</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WofExternalInfo
    {
        public uint Version;
        public uint Provider;
    }

    /// <summary><c>FILE_PROVIDER_EXTERNAL_INFO_V1</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileProviderExternalInfoV1
    {
        public uint Version;
        public uint Algorithm;
        public uint Flags;
    }

    /// <summary>
    /// The <c>WOF_EXTERNAL_INFO</c> + <c>FILE_PROVIDER_EXTERNAL_INFO_V1</c> pair
    /// that <c>FSCTL_SET_EXTERNAL_BACKING</c> expects as a single input buffer.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SetExternalBackingInput
    {
        public WofExternalInfo Wof;
        public FileProviderExternalInfoV1 Provider;

        public static SetExternalBackingInput Create(uint algorithm) => new()
        {
            Wof = new WofExternalInfo
            {
                Version = WofCurrentVersion,
                Provider = WofProviderFile,
            },
            Provider = new FileProviderExternalInfoV1
            {
                Version = FileProviderCurrentVersion,
                Algorithm = algorithm,
                Flags = 0,
            },
        };
    }

    /// <summary><c>WOF_FILE_COMPRESSION_INFO_V1</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WofFileCompressionInfoV1
    {
        public uint Algorithm;
        public uint Flags;
    }

    /// <summary><c>DeviceIoControl</c> with no input buffer.</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeviceIoControl(
        nint hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        uint nInBufferSize,
        nint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    /// <summary>
    /// <c>DeviceIoControl</c> taking the external-backing request by reference, so
    /// setting file backing needs no <c>unsafe</c> block or manual marshalling.
    /// </summary>
    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeviceIoControl(
        nint hDevice,
        uint dwIoControlCode,
        ref SetExternalBackingInput lpInBuffer,
        uint nInBufferSize,
        nint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW",
        StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial uint GetCompressedFileSize(string lpFileName, out uint lpFileSizeHigh);

    /// <summary>
    /// <c>WofIsExternalFile</c> — reports whether a path is backed by a WOF
    /// provider, and with which algorithm.
    /// </summary>
    [LibraryImport("WofUtil.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int WofIsExternalFile(
        string FilePath,
        out int IsExternalFile,
        out uint Provider,
        ref WofFileCompressionInfoV1 ExternalFileInfo,
        ref uint BufferLength);

    /// <summary>
    /// <c>WofGetDriverVersion</c> — non-zero version means the volume behind the
    /// handle has a working WOF file provider.
    /// </summary>
    [LibraryImport("WofUtil.dll")]
    internal static partial int WofGetDriverVersion(
        nint FileOrVolumeHandle,
        uint Provider,
        out uint WofVersion);

    /// <summary>True for an <c>HRESULT</c> that indicates success.</summary>
    internal static bool Succeeded(int hresult) => hresult >= 0;

    /// <summary>Extracts the Win32 code from an <c>HRESULT</c>, per <c>HRESULT_CODE</c>.</summary>
    internal static int HresultCode(int hresult) => hresult & 0xFFFF;
}
