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
    /// Every type a C# file DECLARES, read from its syntax tree.
    ///
    /// <para>A pattern over the file's text does not answer this question, it
    /// answers a question about spelling: <c>// … record its type</c> declares
    /// a type called <c>its</c>, and <c>/// … class to avoid</c> one called
    /// <c>to</c>. This tree carries hundreds of such words, and a gate keyed on
    /// them admits whichever files happen to contain one — so whether it catches
    /// a defect depends on a comment elsewhere in the file.</para>
    /// </summary>
    public static IEnumerable<string> DeclaredTypesIn(string path) =>
        CSharpSyntaxTree
            .ParseText(File.ReadAllText(path))
            .GetRoot()
            .DescendantNodes()
            .OfType<BaseTypeDeclarationSyntax>()
            .Select(type => type.Identifier.ValueText);

    /// <summary>
    /// Every type a C# file REACHES: the receiver of a call it makes, and the
    /// type of anything it constructs. Read from the syntax tree, so a name in
    /// a comment, a string or an XML doc tag is trivia and never appears.
    ///
    /// <para>Calls and constructions, not every name. A <c>nameof</c> argument
    /// and a <c>typeof</c> operand name a type without reaching it, and so does
    /// a bare mention in a doc tag — all three are on the same side of the line
    /// this method draws. The producers that rely on being reached are measured:
    /// every one is a <c>public static class</c>, which C# forbids holding as a
    /// field, a parameter or a generic argument, and every one is reached at a
    /// call. So nothing is lost by asking for the edge rather than the name.</para>
    /// </summary>
    public static HashSet<string> ReachedTypesIn(string path)
    {
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
        var reached = new HashSet<string>(StringComparer.Ordinal);

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberAccessExpressionSyntax access
                && access.Expression is SimpleNameSyntax receiver)
            {
                reached.Add(receiver.Identifier.ValueText);
            }
        }

        foreach (var construction in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (construction.Type is SimpleNameSyntax created)
            {
                reached.Add(created.Identifier.ValueText);
            }
        }

        return reached;
    }

    private static bool IsTestProject(string projectPath) =>
        XDocument.Load(projectPath)
            .Descendants()
            .Where(element => element.Name.LocalName == "IsTestProject")
            .Any(element => bool.TryParse(element.Value.Trim(), out var flag) && flag);
}
