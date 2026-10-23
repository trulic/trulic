using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Config.ConfigSeverityPolicy;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Checks two closed prose grammars against their live owners (#682). The count
/// grammar reads “N [deliberately] overridable band-2 code(s)”. The classification
/// grammar reads “BuiltIn is/as [a] [ScalarClass.]Class”, with optional Markdown
/// backticks or XML <c>c</c> wrappers. Other wording is review-only.
/// </summary>
[Collection(CitationIntegrityTests.TreeMutatingCollection)]
public class DerivedProseClaimTests
{
    private static readonly Regex OverridableCountClaim = new(
        @"\b(?:the\s+)?(?<count>zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|[0-9]+)\s+(?:deliberately[- ])?overridable\s+band-2\s+codes?\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly record struct Claim(string Path, int Line, string Text, Match Match);

    [Fact]
    public void EveryOverridableBand2CountClaim_MatchesThePolicy()
    {
        var codes = typeof(DiagnosticCodes).GetFields()
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => code.Length == 10
                && int.TryParse(code.AsSpan(6), out var number)
                && number is >= 2000 and <= 2999)
            .Distinct(StringComparer.Ordinal)
            .Where(code => ConfigSeverityPolicyFunctions.IsOverridable(2, code))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(codes);
        AssertNoCountMismatch(CountClaims(), codes.Length);
    }

    [Fact]
    public void EveryBuiltInClassificationClaim_MatchesClassOfType()
    {
        var builtIns = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var claims = ClassificationClaims(builtIns, GovernedLines()).ToArray();
        var report = ClassificationMismatchReport(claims);

        Assert.Equal(builtIns.Length, builtIns.Distinct(StringComparer.Ordinal).Count());
        Assert.True(report.Length == 0, report);
    }

    [Fact]
    public void TheRecognizedClaimPopulation_IsPinned()
    {
        var lines = GovernedLines().ToArray();
        var builtIns = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true).ToArray();
        var counts = CountClaims(lines).ToArray();
        var classes = ClassificationClaims(builtIns, lines).ToArray();

        Assert.Equal(10, counts.Length);
        Assert.Equal(3, classes.Length);
        Assert.Equal(
            ["Integer:Integral", "Integer:Integral", "Integer:Integral"],
            classes.Select(claim => claim.Match.Groups["name"].Value + ":"
                + claim.Match.Groups["class"].Value).OrderBy(value => value, StringComparer.Ordinal));
    }

    [Fact]
    public void TheGovernedCorpus_EqualsTheTrackedSourceAndDocumentationPopulation()
    {
        var root = GoldenFile.RepoRoot();
        var fromDisk = GovernedFilesFromDisk(root).ToArray();
        var fromGit = CitationIntegrityTests.TrackedFiles()
            .Where(path => IsTrackedCorpusPath(root, path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(string.Empty, CorpusMismatchReport(fromGit, fromDisk));
    }

    [Fact]
    public void TheCorpusComparison_ReportsCleanFileOmissionsAndAdditions()
    {
        var tracked = new[] { "docs/rules.md", "src/Clean.cs" };

        Assert.Equal(
            "missing from scanner: src/Clean.cs" + Environment.NewLine,
            CorpusMismatchReport(tracked, ["docs/rules.md"]));
        Assert.Equal(
            "not tracked: src/Extra.trulic" + Environment.NewLine,
            CorpusMismatchReport(tracked, [.. tracked, "src/Extra.trulic"]));
    }

    [Fact]
    public void TheCountGrammar_ReportsAStaleClaimAndDeclinesOtherWording()
    {
        var claims = CountClaims(
        [
            ("sample.md", 4, "The three deliberately-overridable band-2 codes are listed."),
            ("sample.md", 5, "The policy has a small overridable set in band 2."),
            ("sample.md", 6, "The four overridable band-2 codes are listed."),
        ]).ToArray();

        Assert.Equal(2, claims.Length);
        var failure = Assert.IsType<Xunit.Sdk.TrueException>(
            Record.Exception(() => AssertNoCountMismatch(claims, 4)));
        Assert.Equal(
            "A prose count disagrees with ConfigSeverityPolicy.IsOverridable (4):"
            + "\n"
            + "sample.md:4 states 3: The three deliberately-overridable band-2 codes are listed."
            + Environment.NewLine,
            failure.Message);
    }

    [Fact]
    public void TheClassificationGrammar_ReportsAWrongClassAndDeclinesOtherWording()
    {
        var claims = ClassificationClaims(
            ["Integer", "Money", "NewBuiltIn"],
            [
                ("sample.cs", 2, "// `Money` is Fractional."),
                ("sample.cs", 3, "// Integer has an integral lowering."),
                ("sample.cs", 4, "// Integer == ScalarClass.Integral."),
                ("sample.cs", 5, "// NewBuiltIn is Opaque."),
            ]).ToArray();

        Assert.Equal(2, claims.Length);
        Assert.Equal(
            "A prose classification disagrees with MatchPatternPolicy.ClassOfType:"
            + Environment.NewLine
            + "sample.cs:2 states Money:Fractional; the policy returns Unclassified."
            + Environment.NewLine,
            ClassificationMismatchReport(claims.Where(claim =>
                claim.Match.Groups["name"].Value != "NewBuiltIn")));
    }

    private static IEnumerable<Claim> CountClaims() => CountClaims(GovernedLines());

    private static IEnumerable<Claim> CountClaims(IEnumerable<(string Path, int Line, string Text)> lines)
    {
        foreach (var (path, line, text) in lines)
        {
            foreach (Match match in OverridableCountClaim.Matches(text))
            {
                yield return new Claim(path, line, text.Trim(), match);
            }
        }
    }

    private static void AssertNoCountMismatch(IEnumerable<Claim> claims, int expected)
    {
        var report = new StringBuilder();
        foreach (var claim in claims)
        {
            var stated = ParseCount(claim.Match.Groups["count"].Value);
            if (stated != expected)
            {
                report.AppendLine($"{claim.Path}:{claim.Line} states {stated}: {claim.Text}");
            }
        }

        Assert.True(
            report.Length == 0,
            $"A prose count disagrees with ConfigSeverityPolicy.IsOverridable ({expected}):\n{report}");
    }

    private static IEnumerable<Claim> ClassificationClaims(
        IEnumerable<string> builtIns,
        IEnumerable<(string Path, int Line, string Text)> lines)
    {
        var names = string.Join('|', builtIns.OrderByDescending(name => name.Length).Select(Regex.Escape));
        var classes = string.Join('|', ScalarClasses().Keys.Select(Regex.Escape));
        var wrapperOpen = @"(?:`|<c>)?";
        var wrapperClose = @"(?:`|</c>)?";
        var grammar = new Regex(
            $@"(?<!\w){wrapperOpen}(?<name>{names}){wrapperClose}\s+(?:is|as)\s+(?:an?\s+)?{wrapperOpen}(?:ScalarClass\.)?(?<class>{classes}){wrapperClose}(?!\w)",
            RegexOptions.CultureInvariant);

        foreach (var (path, line, text) in lines)
        {
            foreach (Match match in grammar.Matches(text))
            {
                yield return new Claim(path, line, text.Trim(), match);
            }
        }
    }

    private static string ClassificationMismatchReport(IEnumerable<Claim> claims)
    {
        var report = new StringBuilder();
        foreach (var claim in claims)
        {
            var name = claim.Match.Groups["name"].Value;
            var variants = ScalarClasses();
            var stated = variants[claim.Match.Groups["class"].Value];
            var actual = MatchPatternPolicyFunctions.ClassOfType(name);
            if (stated != actual)
            {
                var actualName = variants.Single(entry => entry.Value == actual).Key;
                report.AppendLine(
                    $"{claim.Path}:{claim.Line} states {name}:{claim.Match.Groups["class"].Value}; "
                    + $"the policy returns {actualName}.");
            }
        }

        return report.Length == 0
            ? string.Empty
            : "A prose classification disagrees with MatchPatternPolicy.ClassOfType:"
                + Environment.NewLine + report;
    }

    private static int ParseCount(string value) => value.ToLowerInvariant() switch
    {
        "zero" => 0,
        "one" => 1,
        "two" => 2,
        "three" => 3,
        "four" => 4,
        "five" => 5,
        "six" => 6,
        "seven" => 7,
        "eight" => 8,
        "nine" => 9,
        "ten" => 10,
        "eleven" => 11,
        "twelve" => 12,
        _ => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static Dictionary<string, ScalarClass> ScalarClasses() =>
        typeof(ScalarClass).GetFields(System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.Static)
            .Where(field => field.FieldType == typeof(ScalarClass))
            .ToDictionary(
                field => field.Name,
                field => (ScalarClass)field.GetValue(null)!,
                StringComparer.Ordinal);

    private static IEnumerable<(string Path, int Line, string Text)> GovernedLines()
    {
        foreach (var path in GovernedFilesFromDisk(GoldenFile.RepoRoot()))
        {
            var shown = Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/');
            if (path.EndsWith(".cs", StringComparison.Ordinal))
            {
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path);
                foreach (var trivia in tree.GetRoot().DescendantTrivia(descendIntoTrivia: true))
                {
                    if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                        && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                        && !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                        && !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                    {
                        continue;
                    }

                    var firstLine = tree.GetLineSpan(trivia.Span).StartLinePosition.Line + 1;
                    var commentLines = trivia.ToFullString()
                        .Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                    for (var i = 0; i < commentLines.Length; i++)
                    {
                        yield return (shown, firstLine + i, commentLines[i]);
                    }
                }

                continue;
            }

            var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                yield return (shown, i + 1, lines[i]);
            }
        }
    }

    private static IEnumerable<string> GovernedFilesFromDisk(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*", SearchOption.AllDirectories))
            .Where(IsGovernedPath)
            .OrderBy(path => path, StringComparer.Ordinal);

    private static string CorpusMismatchReport(
        IEnumerable<string> tracked,
        IEnumerable<string> scanned)
    {
        var expected = tracked.ToHashSet(StringComparer.Ordinal);
        var actual = scanned.ToHashSet(StringComparer.Ordinal);
        var report = new StringBuilder();

        foreach (var path in expected.Except(actual, StringComparer.Ordinal)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            report.AppendLine("missing from scanner: " + path);
        }

        foreach (var path in actual.Except(expected, StringComparer.Ordinal)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            report.AppendLine("not tracked: " + path);
        }

        return report.ToString();
    }

    private static bool IsTrackedCorpusPath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return (relative.StartsWith("src/", StringComparison.Ordinal)
                && (relative.EndsWith(".cs", StringComparison.Ordinal)
                    || relative.EndsWith(".trulic", StringComparison.Ordinal)))
            || (relative.StartsWith("docs/", StringComparison.Ordinal)
                && relative.EndsWith(".md", StringComparison.Ordinal));
    }

    private static bool IsGovernedPath(string path)
    {
        var normalized = Path.GetFullPath(path).Replace('\\', '/');
        if (normalized.Contains("/bin/", StringComparison.Ordinal)
            || normalized.Contains("/obj/", StringComparison.Ordinal))
        {
            return false;
        }

        var root = GoldenFile.RepoRoot().Replace('\\', '/').TrimEnd('/');
        return (normalized.StartsWith(root + "/src/", StringComparison.Ordinal)
                && (normalized.EndsWith(".cs", StringComparison.Ordinal)
                    || normalized.EndsWith(".trulic", StringComparison.Ordinal)))
            || (normalized.StartsWith(root + "/docs/", StringComparison.Ordinal)
                && normalized.EndsWith(".md", StringComparison.Ordinal));
    }
}
