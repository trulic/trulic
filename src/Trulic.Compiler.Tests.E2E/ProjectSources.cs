using System.Reflection;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// This project's own source text, and the symbols it is read under.
/// </summary>
/// <remarks>
/// <b>Two consumers, and each asks a question source text answers better than
/// the assembly.</b> <see cref="WorkflowReaderSurface.SourceOf"/> asks which
/// FILE declares a reader, so that a pin can quote the member's own words; a
/// built assembly has no files in it. <see cref="CompilationCacheRoutingTests"/>
/// asks which file and line calls Roslyn directly, so that a refusal can point
/// at the call. Every other question these gates ask —
/// which types are readers, what a member does — is asked of
/// the artifact instead, because a reading reconstructed from sources is
/// bounded by what the reconstruction happens to read and cannot report its own
/// narrowing.
/// </remarks>
internal static class ProjectSources
{
    private static IReadOnlyList<string>? _files;

    /// <summary>The <c>.cs</c> files this project compiles.</summary>
    /// <remarks>
    /// Two sources, because a project compiles from two places. The files under
    /// its own directory come from
    /// <see cref="CitationIntegrityTests.CompiledFiles"/>, which honours both
    /// exclusion routes; the files it LINKS IN come from its own
    /// <c>Compile Include</c> items. Containment alone is not the population —
    /// this project links <c>GoldenFile.cs</c> from a sibling.
    /// <para>
    /// Cached: several assertions ask for it, and the answer is a
    /// repository-wide walk that cannot change inside one run.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> Files()
    {
        if (_files is not null) return _files;

        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E");
        var root = directory + Path.DirectorySeparatorChar;

        return _files = CitationIntegrityTests.CompiledFiles()
            .Where(path => path.StartsWith(root, StringComparison.Ordinal))
            .Concat(LinkedFiles(directory))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The <c>.cs</c> files this project pulls in from outside its own
    /// directory, read from its <c>Compile Include</c> items.
    /// </summary>
    /// <remarks>
    /// An item naming a file that is not there throws rather than being
    /// dropped: a link that has stopped resolving is a source the reading would
    /// otherwise lose without saying so.
    /// </remarks>
    private static IEnumerable<string> LinkedFiles(string directory)
    {
        var project = XDocument.Load(Path.Combine(directory, "Trulic.Compiler.Tests.E2E.csproj"));

        foreach (var include in project.Descendants()
            .Where(element => element.Name.LocalName == "Compile")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => value is not null && value.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.GetFullPath(Path.Combine(
                directory, include!.Replace('\\', Path.DirectorySeparatorChar)));

            yield return File.Exists(path)
                ? path
                : throw new InvalidOperationException(
                    "The project links " + include + ", which is not at " + path
                    + ". The reading would lose that source without saying so.");
        }
    }

    /// <summary>The options this project's source text is read under.</summary>
    /// <remarks>
    /// <b>A symbol this does not define removes every declaration behind it.</b>
    /// A member of a reader guarded by <c>#if</c> would be missing from the
    /// member list a pin is held against, and nothing would say so.
    /// <see cref="BuildSymbolFixture"/> is what makes that fail instead:
    /// <c>ReaderSurfaceTests.TheSourceReading_SeesEveryMemberBehindAPreprocessorGuard</c>
    /// names the guarded member.
    /// </remarks>
    public static CSharpParseOptions ParseOptions() => new(preprocessorSymbols: Symbols());

    /// <summary>
    /// The symbols the build defined, read off the assembly it produced.
    /// </summary>
    /// <remarks>
    /// <b>Asked of the built assembly, not written down.</b> The configuration
    /// and the target framework are the two facts the SDK records into every
    /// assembly it builds, and between them they decide every symbol the SDK
    /// itself defines: <c>DEBUG</c> from the first, and the framework ladder
    /// from the second, which moves with the target and which no list a person
    /// maintains stays right across.
    /// <para>
    /// A <c>DefineConstants</c> entry the project sets itself leaves no trace in
    /// the assembly, and the exact set exists only as <c>$(DefineConstants)</c>
    /// after the SDK's own targets have added to it. Reading it therefore means
    /// running MSBuild from a test — a process launch and a second evaluation of
    /// the build graph, whose failure modes have nothing to do with the question
    /// asked here. This project sets no such entry.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> Symbols()
    {
        var assembly = typeof(ProjectSources).Assembly;

        var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration
            ?? throw new InvalidOperationException(
                "This assembly records no configuration, so whether it was compiled under DEBUG "
                + "cannot be read back and the reading would lose every declaration behind it.");

        var framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName
            ?? throw new InvalidOperationException(
                "This assembly records no target framework, so the symbols the SDK derives from "
                + "it cannot be read back and the reading would lose every declaration behind "
                + "one of them.");

        var symbols = new List<string> { "TRACE" };

        if (string.Equals(configuration, "Debug", StringComparison.Ordinal)) symbols.Add("DEBUG");

        symbols.AddRange(FrameworkSymbols(framework));

        return symbols;
    }

    /// <summary>
    /// The symbols the SDK derives from a target framework moniker.
    /// </summary>
    /// <remarks>
    /// The rungs below 5.0 are a closed historical set — those releases shipped
    /// and no more will be added to them — so listing them is not an enumeration
    /// that can go short. Everything from 5.0 up is generated from the version
    /// this assembly was built for, so a retarget carries the ladder with it.
    /// </remarks>
    private static IEnumerable<string> FrameworkSymbols(string framework)
    {
        var name = new FrameworkName(framework);

        if (!string.Equals(name.Identifier, ".NETCoreApp", StringComparison.Ordinal)) yield break;

        yield return "NETCOREAPP";
        yield return "NET";
        yield return $"NET{name.Version.Major}_{name.Version.Minor}";

        foreach (var rung in new[] { "1_0", "1_1", "2_0", "2_1", "2_2", "3_0", "3_1" })
        {
            yield return "NETCOREAPP" + rung + "_OR_GREATER";
        }

        for (var major = 5; major <= name.Version.Major; major++)
        {
            yield return $"NET{major}_0_OR_GREATER";
        }
    }
}
