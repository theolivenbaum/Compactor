using System.Globalization;

namespace Compactor.Core;

/// <summary>
/// Renders byte counts the way the original's <c>humansize</c> did — three
/// significant figures and a unit, binary by default.
/// </summary>
public static class SizeFormatter
{
    private static readonly string[] BinaryUnits =
        ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    private static readonly string[] DecimalUnits =
        ["B", "kB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>Formats <paramref name="bytes"/>, e.g. <c>1.42 GiB</c>.</summary>
    /// <param name="bytes">The count. Negative values keep their sign.</param>
    /// <param name="useDecimal">Use powers of 1000 and SI units instead of 1024.</param>
    public static string Format(long bytes, bool useDecimal = false)
    {
        var units = useDecimal ? DecimalUnits : BinaryUnits;
        double divisor = useDecimal ? 1000 : 1024;

        var sign = bytes < 0 ? "-" : string.Empty;
        var magnitude = bytes < 0 ? -(double)bytes : bytes;
        var unit = 0;

        while (magnitude >= divisor && unit < units.Length - 1)
        {
            magnitude /= divisor;
            unit++;
        }

        // Bytes are whole things; larger units get two decimals.
        var formatted = unit == 0
            ? magnitude.ToString("F0", CultureInfo.InvariantCulture)
            : magnitude.ToString("F2", CultureInfo.InvariantCulture);

        return $"{sign}{formatted} {units[unit]}";
    }

    /// <summary>Formats a ratio as <c>0.59x</c>.</summary>
    public static string FormatRatio(double ratio) =>
        double.IsFinite(ratio)
            ? string.Create(CultureInfo.InvariantCulture, $"{ratio:F2}x")
            : "-";

    /// <summary>Formats a duration the way the status line wants it.</summary>
    public static string FormatDuration(TimeSpan elapsed) => elapsed switch
    {
        { TotalMilliseconds: < 1000 } =>
            string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalMilliseconds:F0}ms"),
        { TotalSeconds: < 60 } =>
            string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:F2}s"),
        { TotalHours: < 1 } =>
            string.Create(CultureInfo.InvariantCulture, $"{elapsed.Minutes}m {elapsed.Seconds}s"),
        _ =>
            string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m"),
    };
}
