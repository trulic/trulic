using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The parse-code vocabulary is a stable contract with a host
/// (<c>docs/parse-codes.md</c>), and until now nothing held the document
/// against the emitter. <c>CheckFailureDescriptor.StandardCodes</c> decides which
/// rejection kind an author writes is a STANDARD code rather than a
/// <c>Custom:</c> one, and the document's table is what a host reads to learn
/// the set. #737 added <c>MissingTimeZone</c> to both by hand; the next code
/// gets this test instead.
///
/// <para>ONE SIDE IS DERIVED, NOT BOTH. The compiler's set is read off the
/// private field by reflection — the subject itself — and the expected set is
/// PARSED OUT OF THE MARKDOWN. A test that read both sides from the same
/// accessor would assert a tautology: a dropped code would shrink both sides
/// together and the gate could never fail.</para>
/// </summary>
public class ParseCodeVocabularyTests
{
    /// <summary>
    /// The rows of the "Standard vocabulary" table, minus the
    /// <c>Invalid&lt;TypeName&gt;</c> row. That row names a FAMILY, not a
    /// code — <c>CheckFailureDescriptor</c> forms it per alias
    /// (<c>Email</c> → <c>InvalidEmail</c>) and cannot hold it in a set — so it
    /// is excluded by the shape of its name rather than by being listed.
    /// </summary>
    private static readonly Regex TableRow = new(
        @"^\|\s*`(?<code>[^`]+)`\s*\|", RegexOptions.Compiled | RegexOptions.Multiline);

    private static IReadOnlyList<string> DocumentedCodes()
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "docs", "parse-codes.md");
        var text = File.ReadAllText(path);

        var start = text.IndexOf("## Standard vocabulary", StringComparison.Ordinal);
        Assert.True(start >= 0,
            "docs/parse-codes.md has no '## Standard vocabulary' section — the "
            + "correspondence below has nothing to read.");
        var end = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = end < 0 ? text[start..] : text[start..end];

        return [.. TableRow.Matches(section)
            .Select(m => m.Groups["code"].Value)
            .Where(code => !code.Contains('<', StringComparison.Ordinal))
            .OrderBy(code => code, StringComparer.Ordinal)];
    }

    private static IReadOnlyList<string> EmitterCodes()
    {
        var field = typeof(CheckFailureDescriptor).GetField(
            "StandardCodes", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new global::System.InvalidOperationException(
                "CheckFailureDescriptor.StandardCodes not found — it was renamed or removed, and this "
                + "test can no longer read the compiler's side of the contract.");

        var codes = (IEnumerable<string>)field.GetValue(null)!;
        return [.. codes.OrderBy(code => code, StringComparer.Ordinal)];
    }

    [Fact]
    public void EveryStandardCode_IsDocumented()
    {
        var undocumented = EmitterCodes().Except(DocumentedCodes(), StringComparer.Ordinal).ToList();

        Assert.True(undocumented.Count == 0,
            "CheckFailureDescriptor recognizes these standard parse codes, and "
            + "docs/parse-codes.md's vocabulary table does not list them — a host reading the "
            + "document would treat them as unknown: " + string.Join(", ", undocumented));
    }

    [Fact]
    public void EveryDocumentedCode_IsRecognizedByTheEmitter()
    {
        var unrecognized = DocumentedCodes().Except(EmitterCodes(), StringComparer.Ordinal).ToList();

        Assert.True(unrecognized.Count == 0,
            "docs/parse-codes.md promises these standard parse codes, and CheckFailureDescriptor does not "
            + "recognize them — an author naming a rejection kind after one would get "
            + "'Custom:' + the name instead: " + string.Join(", ", unrecognized));
    }

    /// <summary>
    /// Non-vacuity. Both assertions above are "the difference is empty", which
    /// two empty sets satisfy — a broken markdown parse or a renamed field would
    /// pass them silently. The document's own prose names the structural codes,
    /// so it is a third source: it must agree with the table, and the table must
    /// be non-empty.
    /// </summary>
    [Fact]
    public void TheStructuralCodesNamedInProse_AreInTheTable()
    {
        var documented = DocumentedCodes();
        Assert.NotEmpty(documented);

        var text = File.ReadAllText(
            Path.Combine(GoldenFile.RepoRoot(), "docs", "parse-codes.md"));
        var start = text.IndexOf("## Structural vs. check-derived codes", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/parse-codes.md no longer explains the structural split.");
        var end = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = end < 0 ? text[start..] : text[start..end];

        var structural = new Regex(@"`(?<code>[A-Z][A-Za-z]+)`")
            .Matches(section)
            .Select(m => m.Groups["code"].Value)
            .Where(code => documented.Contains(code, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(structural);
        Assert.All(structural, code => Assert.Contains(code, EmitterCodes()));
    }
}
