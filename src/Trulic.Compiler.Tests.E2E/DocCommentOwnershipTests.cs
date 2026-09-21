using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Every documented MEMBER has exactly one <c>&lt;summary&gt;</c>.
/// <para>
/// Two consecutive doc blocks are not a formatting complaint. C# attaches a
/// doc comment to whatever declaration follows it, so inserting a method
/// between a comment and its member silently reassigns the comment: the new
/// member's generated documentation carries BOTH summaries, and the member the
/// comment was written for is left with none. Nothing warns — the build stays
/// clean and the XML is well-formed — so this is the only surface that sees it.
/// </para>
/// <para>
/// Read out of the generated XML rather than the source text, so it makes no
/// claim about how a comment is written and asks only what the documentation
/// ends up saying. The population is every project in <c>src/Trulic.sln</c>,
/// not the assemblies beside this test binary: two of the eight instances that
/// were live when this was written sat in test projects nothing here
/// references.
/// </para>
/// </summary>
public class DocCommentOwnershipTests
{
    /// <summary>
    /// Types are exempt. A <c>partial</c> type may carry a summary in each of
    /// its parts, which is a different question — one type deliberately
    /// documented twice, rather than one member holding a comment that belongs
    /// to another. <c>TypeChecker</c> and <c>Parser</c> are both spelled that
    /// way, so this exemption is load-bearing rather than precautionary.
    /// </summary>
    private const char MemberPrefix = 'M';

    private static readonly Regex ProjectInSolution =
        new(@"""(?<name>Trulic[^""\\]*)\\\k<name>\.csproj""", RegexOptions.None);

    /// <summary>
    /// The doc file is named for the ASSEMBLY, not the project — `Trulic.Cli`
    /// builds `trulic`, so assuming the two agree reads nothing for it.
    /// </summary>
    private static string AssemblyNameOf(string root, string project)
    {
        var csproj = File.ReadAllText(
            Path.Combine(root, "src", project, $"{project}.csproj"));
        var declared = Regex.Match(csproj, @"<AssemblyName>(?<name>[^<]+)</AssemblyName>");
        return declared.Success ? declared.Groups["name"].Value.Trim() : project;
    }

    /// <summary>
    /// The build configuration this assembly sits in, read off its own path —
    /// <c>…/bin/&lt;configuration&gt;/&lt;tfm&gt;/</c>.
    /// </summary>
    private static string ConfigurationOfThisBuild()
    {
        var parts = Path.GetDirectoryName(typeof(DocCommentOwnershipTests).Assembly.Location)!
            .Split(Path.DirectorySeparatorChar);
        var bin = Array.LastIndexOf(parts, "bin");

        Assert.True(bin >= 0 && bin + 1 < parts.Length,
            "This assembly does not sit under a `bin/<configuration>/` path, so the sweep cannot "
            + "tell which build to read: " + typeof(DocCommentOwnershipTests).Assembly.Location);

        return parts[bin + 1];
    }

    [Fact]
    public void EveryDocumentedMember_HasExactlyOneSummary()
    {
        var root = GoldenFile.RepoRoot();
        var solution = File.ReadAllText(Path.Combine(root, "src", "Trulic.sln"));
        var projects = ProjectInSolution.Matches(solution)
            .Select(m => m.Groups["name"].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        // Anti-vacuity: the axis is the solution, so a solution this cannot
        // parse would leave an empty sweep passing.
        Assert.True(projects.Count > 10,
            $"Only {projects.Count} project(s) read out of src/Trulic.sln — the sweep is not "
            + "reading the solution it thinks it is.");

        var doubled = new List<string>();
        var unbuilt = new List<string>();
        var missingDocs = new List<string>();
        var members = 0;

        // The configuration this test itself was built in, so every project is
        // read from the SAME build. Globbing the whole `bin` tree instead lets a
        // stale Release copy answer for a Debug run, which is a gate that fails
        // for a defect the working tree no longer has.
        var configuration = ConfigurationOfThisBuild();

        foreach (var project in projects)
        {
            var bin = Path.Combine(root, "src", project, "bin", configuration);
            if (!Directory.Exists(bin))
            {
                unbuilt.Add(project);
                continue;
            }

            var docs = DocumentationPaths(bin, AssemblyNameOf(root, project));
            if (docs.Length == 0)
            {
                unbuilt.Add(project);
                continue;
            }
            if (docs.Any(path => !File.Exists(path)))
            {
                missingDocs.Add(project);
                continue;
            }

            foreach (var doc in docs)
            foreach (var member in XDocument.Load(doc).Descendants("member"))
            {
                var name = member.Attribute("name")?.Value;
                if (name is null || name.Length < 2 || name[0] != MemberPrefix)
                    continue;

                members++;
                if (member.Elements("summary").Count() > 1)
                    doubled.Add($"{project}: {name}");
            }
        }

        // A project that BUILT and emitted no doc file is a hole in this sweep,
        // not a project without documentation: `GenerateDocumentationFile` is on
        // repo-wide. One that has not been built at all is the accepted limit —
        // said out loud rather than left as a silent gap.
        Assert.True(missingDocs.Count == 0,
            "These projects have an assembly without its XML doc file, so this gate cannot read "
            + "them: " + string.Join(", ", missingDocs)
            + ". `GenerateDocumentationFile` should be producing one.");

        Assert.True(members > 1000,
            $"Only {members} documented members across {projects.Count - unbuilt.Count} built "
            + $"project(s) — too few for the sweep to be reading what it thinks it is. "
            + $"Not built: {(unbuilt.Count == 0 ? "none" : string.Join(", ", unbuilt))}.");

        Assert.True(doubled.Count == 0,
            "These members carry more than one `<summary>`, which means a doc comment written "
            + "for one member is attached to another — and the member it was written for now "
            + "has none. Move the comment down onto its own declaration.\n  "
            + string.Join("\n  ", doubled));
    }

    private static string[] DocumentationPaths(string bin, string assemblyName) =>
        Directory.GetFiles(bin, assemblyName + ".dll", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(bin, path).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "publish" or "ref" or "refint"))
            .Select(path => Path.ChangeExtension(path, ".xml"))
            .ToArray();

    [Fact]
    public void DocumentationPopulation_FollowsEveryBuiltAssembly()
    {
        var work = Directory.CreateTempSubdirectory("trulic-doc-population-");
        try
        {
            Assert.Empty(DocumentationPaths(work.FullName, "Owned"));
            File.WriteAllText(Path.Combine(work.FullName, "Dependency.dll"), "");
            File.WriteAllText(Path.Combine(work.FullName, "Owned.xml"), "stale");
            Assert.Empty(DocumentationPaths(work.FullName, "Owned"));
            foreach (var framework in new[] { "net10.0", "netstandard2.0" })
            {
                var target = Directory.CreateDirectory(Path.Combine(work.FullName, framework));
                File.WriteAllText(Path.Combine(target.FullName, "Owned.dll"), "");
            }
            var published = Directory.CreateDirectory(Path.Combine(work.FullName, "net10.0", "publish"));
            File.WriteAllText(Path.Combine(published.FullName, "Owned.dll"), "");
            var expected = new[] { "net10.0", "netstandard2.0" }
                .Select(framework => Path.Combine(work.FullName, framework, "Owned.xml"))
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, DocumentationPaths(work.FullName, "Owned").Order(StringComparer.Ordinal));
            Assert.All(expected, path => Assert.False(File.Exists(path)));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
