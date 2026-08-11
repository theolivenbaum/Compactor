using Compactor.Core.Platform;

namespace Compactor.Tests.Fakes;

/// <summary>A throwaway directory tree, plus a scriptable on-disk-size probe.</summary>
internal sealed class TempTree : IDisposable
{
    private readonly Dictionary<string, long> _physicalSizes = new(StringComparer.Ordinal);

    public TempTree() =>
        Root = Directory.CreateTempSubdirectory("compactor-tree").FullName;

    /// <summary>The tree's root.</summary>
    public string Root { get; }

    /// <summary>
    /// A size probe honouring whatever <see cref="SetPhysicalSize"/> recorded, and
    /// otherwise reporting the logical size — i.e. "nothing is compressed".
    /// </summary>
    public PhysicalSize.Probe SizeProbe => (path, logical) =>
        _physicalSizes.TryGetValue(Path.GetFullPath(path), out var physical) ? physical : logical;

    /// <summary>Creates a file of <paramref name="size"/> bytes of compressible data.</summary>
    public string AddFile(string relativePath, long size, FileAttributes? attributes = null)
    {
        var path = Path.Combine(Root, relativePath);
        var directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Repetitive content so the estimator sees it as compressible.
        var block = System.Text.Encoding.ASCII.GetBytes(
            "compactor test payload, highly repetitive so LZ4 has something to chew on\n");

        using (var stream = File.Create(path))
        {
            long written = 0;
            while (written < size)
            {
                var take = (int)Math.Min(block.Length, size - written);
                stream.Write(block, 0, take);
                written += take;
            }
        }

        if (attributes is { } value)
        {
            File.SetAttributes(path, File.GetAttributes(path) | value);
        }

        return path;
    }

    /// <summary>Pretends a file occupies <paramref name="physical"/> bytes on disk.</summary>
    public void SetPhysicalSize(string relativePath, long physical) =>
        _physicalSizes[Path.GetFullPath(Path.Combine(Root, relativePath))] = physical;

    public void Dispose()
    {
        try
        {
            // Clear read-only bits first, or the delete fails on Windows.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A leaked temp directory is not worth failing a test over.
        }
    }
}
