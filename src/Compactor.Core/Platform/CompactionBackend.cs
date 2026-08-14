namespace Compactor.Core.Platform;

/// <summary>Chooses the compaction backend for the running platform.</summary>
public static class CompactionBackend
{
    private static ICompactionBackend? _current;

    /// <summary>The backend for this machine. Resolved once, then cached.</summary>
    public static ICompactionBackend Current => _current ??= Create();

    /// <summary>
    /// Replaces the cached backend. Intended for tests; pass <c>null</c> to go back
    /// to platform detection.
    /// </summary>
    public static void Override(ICompactionBackend? backend) => _current = backend;

    private static ICompactionBackend Create()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new UnsupportedCompactionBackend(
                $"Filesystem compaction needs the Windows Overlay Filesystem, which "
                + $"{RuntimeInformationDescription()} does not provide. Analysis and "
                + "reporting still work.");
        }

        // WOF's file provider arrived in Windows 10. The Rust build probed
        // WofUtil.dll's file version to decide; the OS version is both cheaper and
        // harder to get wrong.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            return new UnsupportedCompactionBackend(
                "Filesystem compaction requires Windows 10 or later.");
        }

        return new WindowsWofBackend();
    }

    private static string RuntimeInformationDescription() =>
        System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim();
}
