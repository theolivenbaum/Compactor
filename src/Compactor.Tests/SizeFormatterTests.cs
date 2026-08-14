using Compactor.Core;

namespace Compactor.Tests;

/// <summary>Covers the size and duration rendering the whole UI depends on.</summary>
public sealed class SizeFormatterTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1, "1 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.00 KiB")]
    [InlineData(1536, "1.50 KiB")]
    [InlineData(1024L * 1024, "1.00 MiB")]
    [InlineData(2_608_857_907, "2.43 GiB")]
    public void BinaryUnitsAreTheDefault(long bytes, string expected) =>
        Assert.Equal(expected, SizeFormatter.Format(bytes));

    [Theory]
    [InlineData(1000, "1.00 kB")]
    [InlineData(1_000_000, "1.00 MB")]
    [InlineData(2_430_000_000, "2.43 GB")]
    public void DecimalUnitsOnRequest(long bytes, string expected) =>
        Assert.Equal(expected, SizeFormatter.Format(bytes, useDecimal: true));

    [Fact]
    public void NegativeSizesKeepTheirSign() =>
        Assert.Equal("-1.00 KiB", SizeFormatter.Format(-1024));

    [Fact]
    public void VeryLargeSizesDoNotRunOutOfUnits() =>
        Assert.EndsWith("EiB", SizeFormatter.Format(long.MaxValue));

    [Theory]
    [InlineData(0.59, "0.59x")]
    [InlineData(1.0, "1.00x")]
    public void RatiosRenderWithTwoDecimals(double ratio, string expected) =>
        Assert.Equal(expected, SizeFormatter.FormatRatio(ratio));

    [Fact]
    public void NonFiniteRatiosRenderAsADash()
    {
        Assert.Equal("-", SizeFormatter.FormatRatio(double.NaN));
        Assert.Equal("-", SizeFormatter.FormatRatio(double.PositiveInfinity));
    }

    [Theory]
    [InlineData(250, "250ms")]
    [InlineData(1500, "1.50s")]
    [InlineData(95_000, "1m 35s")]
    [InlineData(3_725_000, "1h 2m")]
    public void DurationsPickASensibleUnit(int milliseconds, string expected) =>
        Assert.Equal(expected, SizeFormatter.FormatDuration(TimeSpan.FromMilliseconds(milliseconds)));

    [Fact]
    public void FormattingIsCultureInvariant()
    {
        // A German thread culture must not turn "1.50 KiB" into "1,50 KiB": these
        // strings go into logs and comparisons, not just onto the screen.
        var original = Thread.CurrentThread.CurrentCulture;

        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            Assert.Equal("1.50 KiB", SizeFormatter.Format(1536));
            Assert.Equal("0.59x", SizeFormatter.FormatRatio(0.59));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }
}
