using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace Compactor.Core.Configuration;

/// <summary>Thrown when an exclusion pattern cannot be compiled.</summary>
public sealed class GlobPatternException(string pattern, string reason)
    : FormatException($"Invalid pattern \"{pattern}\": {reason}")
{
    /// <summary>The pattern that failed to compile.</summary>
    public string Pattern { get; } = pattern;

    /// <summary>Why it failed.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// A compiled set of shell-style exclusion patterns, matched against whole paths.
/// </summary>
/// <remarks>
/// <para>
/// The dialect mirrors the Rust <c>globset</c> crate as the original Compactor
/// configured it, so existing <c>config.json</c> exclusion lists keep working:
/// </para>
/// <list type="bullet">
///   <item><description><c>?</c> — exactly one character.</description></item>
///   <item><description><c>*</c> — any run of characters, <em>including</em>
///   directory separators (<c>globset</c>'s <c>literal_separator</c> is off by
///   default, which is why <c>*:\Windows*</c> matches
///   <c>C:\Windows\System32\x.txt</c>).</description></item>
///   <item><description><c>**</c> — treated the same as <c>*</c>.</description></item>
///   <item><description><c>[abc]</c>, <c>[a-z]</c>, <c>[!abc]</c> — character
///   classes.</description></item>
///   <item><description><c>{a,b}</c> — alternation, may nest.</description></item>
/// </list>
/// <para>
/// Two deliberate differences from the Rust original: matching is
/// case-insensitive (Windows paths are, and <c>*.jpg</c> failing to exclude
/// <c>PHOTO.JPG</c> was a latent bug), and <c>/</c> and <c>\</c> are treated as
/// the same separator in both patterns and paths so a pattern list authored for
/// Windows still behaves sensibly when scanning a Unix path.
/// </para>
/// </remarks>
public sealed class GlobSet
{
    private readonly Regex? _regex;

    private GlobSet(Regex? regex, IReadOnlyList<string> patterns)
    {
        _regex = regex;
        Patterns = patterns;
    }

    /// <summary>An empty set, matching nothing.</summary>
    public static GlobSet Empty { get; } = new(null, []);

    /// <summary>The source patterns, in the order supplied.</summary>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>Compiles <paramref name="patterns"/>, throwing on the first bad one.</summary>
    /// <exception cref="GlobPatternException">A pattern is malformed.</exception>
    public static GlobSet Build(IEnumerable<string> patterns)
    {
        var kept = new List<string>();
        var alternatives = new List<string>();

        foreach (var pattern in patterns)
        {
            // Blank lines are how the settings editor separates groups; ignore them
            // rather than compiling a pattern that matches every path.
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            kept.Add(pattern);
            alternatives.Add(Translate(pattern));
        }

        if (kept.Count == 0)
        {
            return Empty;
        }

        // Each alternative is individually grouped so the anchors bind to the
        // whole alternation rather than to the first and last branches.
        var combined = $"^(?:(?:{string.Join(")|(?:", alternatives)}))$";
        var regex = new Regex(
            combined,
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        return new GlobSet(regex, kept);
    }

    /// <summary>Compiles <paramref name="patterns"/>, reporting the first failure.</summary>
    public static bool TryBuild(
        IEnumerable<string> patterns,
        [NotNullWhen(true)] out GlobSet? set,
        [NotNullWhen(false)] out string? error)
    {
        try
        {
            set = Build(patterns);
            error = null;
            return true;
        }
        catch (GlobPatternException e)
        {
            set = null;
            error = e.Message;
            return false;
        }
    }

    /// <summary>True if <paramref name="path"/> matches any pattern in the set.</summary>
    public bool IsMatch(string path) => _regex is not null && _regex.IsMatch(Normalize(path));

    /// <summary>Rewrites a path so <c>/</c> and <c>\</c> compare equal.</summary>
    internal static string Normalize(string path) => path.Replace('\\', '/');

    /// <summary>Translates a single glob into an anchorless regex fragment.</summary>
    internal static string Translate(string pattern)
    {
        var normalized = Normalize(pattern);
        var builder = new StringBuilder(normalized.Length * 2);
        var index = 0;

        TranslateInto(normalized, pattern, builder, ref index, terminator: null);

        return builder.ToString();
    }

    /// <summary>
    /// Consumes <paramref name="source"/> from <paramref name="index"/> until either the
    /// end of input or an unescaped <paramref name="terminator"/>, appending regex to
    /// <paramref name="builder"/>. Recurses for each <c>{…}</c> alternation group.
    /// </summary>
    private static void TranslateInto(
        string source,
        string original,
        StringBuilder builder,
        ref int index,
        char? terminator)
    {
        while (index < source.Length)
        {
            var c = source[index];

            if (terminator is not null && (c == terminator || (terminator == '}' && c == ',')))
            {
                return;
            }

            index++;

            switch (c)
            {
                case '?':
                    builder.Append('.');
                    break;

                case '*':
                    // Collapse `**` (and longer runs) into a single wildcard: `*`
                    // already crosses separators in this dialect.
                    while (index < source.Length && source[index] == '*')
                    {
                        index++;
                    }

                    builder.Append(".*");
                    break;

                case '[':
                    AppendCharacterClass(source, original, builder, ref index);
                    break;

                case '{':
                    AppendAlternation(source, original, builder, ref index);
                    break;

                case ']':
                    // globset rejects a stray close bracket; so do we.
                    throw new GlobPatternException(original, "unmatched ']'");

                default:
                    builder.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        if (terminator is not null)
        {
            throw new GlobPatternException(
                original,
                terminator == '}' ? "unmatched '{'" : $"unmatched '{terminator}'");
        }
    }

    /// <summary>Translates <c>{a,b,c}</c> into <c>(?:a|b|c)</c>, allowing nesting.</summary>
    private static void AppendAlternation(
        string source,
        string original,
        StringBuilder builder,
        ref int index)
    {
        builder.Append("(?:");

        while (true)
        {
            TranslateInto(source, original, builder, ref index, terminator: '}');

            if (index >= source.Length)
            {
                throw new GlobPatternException(original, "unmatched '{'");
            }

            var delimiter = source[index++];

            if (delimiter == '}')
            {
                break;
            }

            builder.Append('|');
        }

        builder.Append(')');
    }

    /// <summary>Translates <c>[a-z]</c> / <c>[!abc]</c> into a regex character class.</summary>
    private static void AppendCharacterClass(
        string source,
        string original,
        StringBuilder builder,
        ref int index)
    {
        var negated = index < source.Length && (source[index] == '!' || source[index] == '^');
        if (negated)
        {
            index++;
        }

        var body = new StringBuilder();

        // A ']' in the first position is a literal, per POSIX and globset.
        var first = true;

        while (index < source.Length && (source[index] != ']' || first))
        {
            var c = source[index++];
            first = false;

            // Ranges pass through; the endpoints still need escaping.
            if (c == '-' && body.Length > 0 && index < source.Length && source[index] != ']')
            {
                body.Append('-');
                continue;
            }

            body.Append(c switch
            {
                '\\' or '^' or ']' or '-' or '[' => "\\" + c,
                _ => Regex.Escape(c.ToString()),
            });
        }

        if (index >= source.Length)
        {
            throw new GlobPatternException(original, "unmatched '['");
        }

        index++; // consume ']'

        if (body.Length == 0)
        {
            throw new GlobPatternException(original, "empty character class");
        }

        builder.Append('[').Append(negated ? "^" : string.Empty).Append(body).Append(']');
    }
}
