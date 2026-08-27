using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The reading that the gates over <c>docs/testing/</c> share: where the
/// documents are, how a Markdown table under a heading is split into rows, and
/// which projects under <c>src/</c> ship rather than test.
/// </summary>
/// <remarks>
/// One answer, in one place, because three gates asking the same question
/// separately would give three answers and the narrowest would go quiet
/// without saying so — the reason
/// <see cref="CitationIntegrityTests.AuthoredMarkdown"/> is shared rather than
/// re-derived.
/// </remarks>
internal static class TestingDocuments
{
    public const string Folder = "docs/testing";
    public const string Taxonomy = "docs/testing/unfalsifiable-surface-taxonomy.md";
    public const string AltitudeAudit = "docs/testing/harness-altitude-audit.md";
    public const string OutputInventory = "docs/testing/output-validation-inventory.md";

    /// <summary>Every token a document wraps in backticks, in source order.</summary>
    public static readonly Regex BacktickToken = new(@"`([^`\n]+)`", RegexOptions.Compiled);

    /// <summary>A relative Markdown link: the target half of <c>[text](target)</c>.</summary>
    public static readonly Regex RelativeLink = new(@"\]\((?!https?:)([^)#]+)\)", RegexOptions.Compiled);

    private static readonly Regex TableSeparator = new(@"^\|[\s:|-]+\|$", RegexOptions.Compiled);

    public static string PathOf(string relative) =>
        Path.Combine(GoldenFile.RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));

    public static string Text(string relative) => File.ReadAllText(PathOf(relative));

    /// <summary>
    /// Every Markdown document this repository has under <c>docs/testing/</c>,
    /// at any depth.
    ///
    /// <para>Two narrowings, and each closes a different escape. The walk
    /// recurses, because a document one directory down is the same instance
    /// arriving in the same place and a top-level walk would leave the axis
    /// table's population defined by where a file was put. And it keeps only
    /// what git tracks, which is the answer
    /// <see cref="CitationIntegrityTests.TrackedMarkdown"/> already gives the
    /// two prose gates beside this one — a stray working-tree file is somebody's
    /// measurement error rather than a sixth instance, and three gates in one
    /// assembly answering "which documents are ours" differently is the shape
    /// this type exists to prevent.</para>
    /// </summary>
    public static IEnumerable<string> All()
    {
        var tracked = CitationIntegrityTests.TrackedMarkdown();

        return Directory
            .EnumerateFiles(PathOf(Folder), "*.md", SearchOption.AllDirectories)
            .Where(path => tracked.Contains(Path.GetFullPath(path)))
            .Select(path => Folder + "/" + Path
                .GetRelativePath(PathOf(Folder), path)
                .Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(path => path, StringComparer.Ordinal);
    }

    /// <summary>
    /// The body rows of the first table under a heading, each split into cells.
    ///
    /// <para>Bounded to ONE heading rather than swept over the file: a document
    /// carries several tables, and a gate that read them all would compare a
    /// vocabulary table's rows against a population and fail for a reason that
    /// is not the one it exists to report.</para>
    /// </summary>
    public static List<string[]> RowsUnder(string relative, string heading)
    {
        var lines = Text(relative).Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(line => line.Trim() == heading);
        Assert.True(start >= 0, relative + " carries no '" + heading + "' heading; the gate has nothing to read.");

        var rows = new List<string[]>();
        var separatorSeen = false;

        foreach (var line in lines.Skip(start + 1))
        {
            var text = line.Trim();
            if (text.StartsWith("##", StringComparison.Ordinal))
            {
                break;
            }

            if (!text.StartsWith('|'))
            {
                if (rows.Count > 0 || separatorSeen)
                {
                    break;
                }

                continue;
            }

            if (TableSeparator.IsMatch(text))
            {
                separatorSeen = true;
                continue;
            }

            if (separatorSeen)
            {
                rows.Add([.. text.Trim('|').Split('|').Select(cell => cell.Trim())]);
            }
        }

        Assert.NotEmpty(rows);
        return rows;
    }

    /// <summary>
    /// Every <c>.cs</c> file of a project under <c>src/</c> that ships rather
    /// than tests, asked of each project file's own <c>IsTestProject</c>.
    /// </summary>
    public static IEnumerable<string> ShippingSources()
    {
        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            if (IsTestProject(project))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(
                Path.GetDirectoryName(project)!, "*.cs", SearchOption.AllDirectories))
            {
                var normalized = path.Replace('\\', '/');
                if (normalized.Contains("/bin/", StringComparison.Ordinal)
                    || normalized.Contains("/obj/", StringComparison.Ordinal)
                    || normalized.EndsWith(".g.cs", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return path;
            }
        }
    }

    /// <summary>
    /// Every type or member name a C# file REFERENCES, read from its syntax
    /// tree rather than its text.
    ///
    /// <para>A name in a comment, a string or an XML doc tag is trivia and does
    /// not appear here. That is the whole point: a gate asking whether one type
    /// reaches another is asking about a relation, and a token match answers a
    /// question about spelling instead — the reason
    /// <see cref="ProseSeverityClaimTests"/> walks syntax for its raise
    /// sites.</para>
    ///
    /// <para>A <c>nameof</c> argument is excluded too. It survives the parse as
    /// a real name, but it MENTIONS its target rather than reaching it, which
    /// puts it on the comment's side of the line this method draws.</para>
    /// </summary>
    public static HashSet<string> IdentifiersIn(string path) =>
        CSharpSyntaxTree
            .ParseText(File.ReadAllText(path))
            .GetRoot()
            .DescendantNodes()
            .OfType<SimpleNameSyntax>()
            .Where(name => !name.Ancestors().OfType<InvocationExpressionSyntax>().Any(call =>
                call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }))
            .Select(name => name.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

    private static bool IsTestProject(string projectPath) =>
        XDocument.Load(projectPath)
            .Descendants()
            .Where(element => element.Name.LocalName == "IsTestProject")
            .Any(element => bool.TryParse(element.Value.Trim(), out var flag) && flag);
}
