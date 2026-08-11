using Compactor.Core.Configuration;

namespace Compactor.Tests;

/// <summary>
/// Covers the exclusion dialect, including the exact assertions the Rust
/// <c>config.rs</c> test made, so the default list keeps behaving as it did.
/// </summary>
public sealed class GlobSetTests
{
    [Theory]
    [InlineData(@"C:\foo\bar\hmm.rar")]
    [InlineData(@"C:\Windows\System32\floop\bla.txt")]
    [InlineData(@"C:\x.lz4")]
    public void DefaultExcludes_MatchTheRustTestCases(string path)
    {
        var excludes = CompactorConfig.Default.BuildExcludes();

        Assert.True(excludes.IsMatch(path), $"expected '{path}' to be excluded");
    }

    [Theory]
    [InlineData(@"C:\Games\Stellaris\common\buildings\00_buildings.txt")]
    [InlineData(@"C:\Games\Stellaris\stellaris.exe")]
    [InlineData(@"D:\build\output\App.dll")]
    public void DefaultExcludes_LeaveOrdinaryFilesAlone(string path)
    {
        var excludes = CompactorConfig.Default.BuildExcludes();

        Assert.False(excludes.IsMatch(path), $"expected '{path}' to be scanned");
    }

    [Fact]
    public void Star_CrossesDirectorySeparators()
    {
        // globset's literal_separator is off by default, which is the only reason
        // `*:\Windows*` covers everything under C:\Windows.
        var excludes = GlobSet.Build([@"*:\Windows*"]);

        Assert.True(excludes.IsMatch(@"C:\Windows"));
        Assert.True(excludes.IsMatch(@"C:\Windows\System32\drivers\etc\hosts"));

        // The trailing * is greedy in both directions, so this pattern also covers
        // C:\WindowsApps. That is how the Rust original behaved too; the default
        // list relies on it to catch C:\Windows.old and friends.
        Assert.True(excludes.IsMatch(@"C:\WindowsApps"));

        // But it is still anchored at the drive letter.
        Assert.False(excludes.IsMatch(@"C:\Games\Windows\thing.txt"));
    }

    [Fact]
    public void Braces_ExpandToAlternatives()
    {
        var excludes = GlobSet.Build(["*.{bik,bk2,pc_binkvid}"]);

        Assert.True(excludes.IsMatch("intro.bik"));
        Assert.True(excludes.IsMatch("intro.bk2"));
        Assert.True(excludes.IsMatch(@"movies\intro.pc_binkvid"));
        Assert.False(excludes.IsMatch("intro.bik2"));
    }

    [Fact]
    public void NestedBraces_Expand()
    {
        var excludes = GlobSet.Build(["*.{a,b{c,d}}"]);

        Assert.True(excludes.IsMatch("x.a"));
        Assert.True(excludes.IsMatch("x.bc"));
        Assert.True(excludes.IsMatch("x.bd"));
        Assert.False(excludes.IsMatch("x.b"));
    }

    [Fact]
    public void CharacterClasses_MatchOneOf()
    {
        var excludes = GlobSet.Build(["*.m[24]v", "*.wm[afv]"]);

        Assert.True(excludes.IsMatch("clip.m2v"));
        Assert.True(excludes.IsMatch("clip.m4v"));
        Assert.False(excludes.IsMatch("clip.m3v"));
        Assert.True(excludes.IsMatch("song.wma"));
        Assert.False(excludes.IsMatch("song.wmx"));
    }

    [Fact]
    public void NegatedCharacterClass_Excludes()
    {
        var excludes = GlobSet.Build(["*.[!t]xt"]);

        Assert.True(excludes.IsMatch("a.sxt"));
        Assert.False(excludes.IsMatch("a.txt"));
    }

    [Fact]
    public void QuestionMark_MatchesExactlyOneCharacter()
    {
        var excludes = GlobSet.Build(["*.dl_", "a?c.bin"]);

        Assert.True(excludes.IsMatch("abc.bin"));
        Assert.False(excludes.IsMatch("ac.bin"));
        Assert.False(excludes.IsMatch("abbc.bin"));
    }

    [Fact]
    public void Matching_IgnoresCase()
    {
        // A deliberate departure from the Rust original, whose case-sensitive
        // matching meant *.jpg never excluded PHOTO.JPG on a Windows filesystem.
        var excludes = GlobSet.Build(["*.jpg"]);

        Assert.True(excludes.IsMatch(@"C:\photos\HOLIDAY.JPG"));
    }

    [Fact]
    public void Matching_TreatsBothSeparatorsAlike()
    {
        var excludes = GlobSet.Build([@"*:\System Volume Information*"]);

        Assert.True(excludes.IsMatch(@"C:\System Volume Information\tracking.log"));
        Assert.True(excludes.IsMatch("C:/System Volume Information/tracking.log"));
    }

    [Fact]
    public void DollarPrefix_IsLiteral()
    {
        var excludes = GlobSet.Build([@"*:\$*"]);

        Assert.True(excludes.IsMatch(@"C:\$Recycle.Bin\file"));
        Assert.False(excludes.IsMatch(@"C:\Recycle.Bin\file"));
    }

    [Fact]
    public void BlankLines_AreIgnored()
    {
        // The settings editor lets people separate groups with blank lines. A blank
        // pattern compiled literally would match every path and exclude the world.
        var excludes = GlobSet.Build(["*.rar", string.Empty, "   ", "*.zip"]);

        Assert.Equal(2, excludes.Patterns.Count);
        Assert.True(excludes.IsMatch("a.rar"));
        Assert.False(excludes.IsMatch("a.txt"));
    }

    [Fact]
    public void EmptySet_MatchesNothing()
    {
        Assert.False(GlobSet.Empty.IsMatch(@"C:\anything"));
        Assert.False(GlobSet.Build([]).IsMatch(@"C:\anything"));
    }

    [Theory]
    [InlineData("*.{a,b")]
    [InlineData("*.[abc")]
    [InlineData("*.[]")]
    public void MalformedPatterns_AreRejected(string pattern)
    {
        var thrown = Assert.Throws<GlobPatternException>(() => GlobSet.Build([pattern]));

        Assert.Equal(pattern, thrown.Pattern);
    }

    [Fact]
    public void TryBuild_ReportsTheFailureInsteadOfThrowing()
    {
        Assert.False(GlobSet.TryBuild(["*.{a,b"], out var set, out var error));
        Assert.Null(set);
        Assert.Contains("unmatched", error);
    }

    [Fact]
    public void EveryDefaultPattern_Compiles()
    {
        // The default list is shipped, so a typo in it would break first-run scans.
        foreach (var pattern in CompactorConfig.DefaultExcludes)
        {
            Assert.True(
                GlobSet.TryBuild([pattern], out _, out var error),
                $"default pattern '{pattern}' failed: {error}");
        }
    }
}
