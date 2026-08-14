using Compactor.Core.Persistence;

namespace Compactor.Tests;

/// <summary>
/// Mirrors the Rust <c>hashfilter</c> crate's own test, plus the corruption cases
/// its append-only format has to survive.
/// </summary>
public sealed class HashFilterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("compactor-hashfilter").FullName;

    private string DbPath => Path.Combine(_directory, "test.dat");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void SurvivesRoundTripAndSeesAnotherInstancesWrites()
    {
        string[] paths =
        [
            "/path/to/some/file0",
            "/path/to/some/file1",
            "/path/to/some/file2",
            "/path/to/some/file3",
        ];

        var first = new HashFilter(DbPath);
        first.Load();

        foreach (var path in paths)
        {
            Assert.True(first.Insert(path));
        }

        first.Save();

        var second = new HashFilter(DbPath);
        second.Load();

        foreach (var path in paths)
        {
            Assert.True(second.Contains(path));
        }

        second.Insert("/path/to/some/file10");
        second.Save();

        // An incremental load picks up the other instance's append.
        first.Load();
        Assert.True(first.Contains("/path/to/some/file10"));
    }

    [Fact]
    public void InsertingTwice_ReportsTheSecondAsRedundant()
    {
        var filter = new HashFilter();

        Assert.True(filter.Insert("/a/b/c"));
        Assert.False(filter.Insert("/a/b/c"));
        Assert.Equal(1, filter.Count);
    }

    [Fact]
    public void MissingFile_LoadsAsEmpty()
    {
        var filter = new HashFilter(Path.Combine(_directory, "does-not-exist.dat"));

        filter.Load();

        Assert.Equal(0, filter.Count);
    }

    [Fact]
    public void TornTrailingRecord_IsDiscardedOnSave()
    {
        // Simulate a save interrupted mid-record.
        File.WriteAllBytes(DbPath, new byte[16 + 7]);

        var filter = new HashFilter(DbPath);
        filter.Insert("/a/b/c");
        filter.Save();

        Assert.Equal(0, new FileInfo(DbPath).Length % 16);

        var reloaded = new HashFilter(DbPath);
        reloaded.Load();
        Assert.True(reloaded.Contains("/a/b/c"));
    }

    [Fact]
    public void PartialTrailingRecord_IsIgnoredOnLoad()
    {
        var filter = new HashFilter(DbPath);
        filter.Insert("/a/b/c");
        filter.Save();

        // Append a half record, as an interrupted writer would leave behind.
        using (var stream = new FileStream(DbPath, FileMode.Append))
        {
            stream.Write(new byte[9]);
        }

        var reloaded = new HashFilter(DbPath);
        reloaded.Load();

        Assert.Equal(1, reloaded.Count);
        Assert.True(reloaded.Contains("/a/b/c"));
    }

    [Fact]
    public void Clear_ForgetsEverythingIncludingTheFile()
    {
        var filter = new HashFilter(DbPath);
        filter.Insert("/a/b/c");
        filter.Save();

        Assert.True(File.Exists(DbPath));

        filter.Clear();

        Assert.Equal(0, filter.Count);
        Assert.False(filter.Contains("/a/b/c"));
        Assert.False(File.Exists(DbPath));
    }

    [Fact]
    public void SaveWithNothingPending_DoesNotCreateAFile()
    {
        var filter = new HashFilter(DbPath);

        filter.Save();

        Assert.False(File.Exists(DbPath));
    }

    [Fact]
    public void UnbackedFilter_StillWorksInMemory()
    {
        var filter = new HashFilter();

        filter.Insert("/a");
        filter.Save();
        filter.Load();

        Assert.True(filter.Contains("/a"));
    }

    [Fact]
    public void ConcurrentInserts_AreSafe()
    {
        var filter = new HashFilter();

        Parallel.For(0, 2000, i => filter.Insert($"/path/{i % 500}"));

        Assert.Equal(500, filter.Count);
    }
}
