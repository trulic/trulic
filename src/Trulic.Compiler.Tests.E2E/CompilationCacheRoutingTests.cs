using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Every Roslyn <c>Emit</c> and <c>GetDiagnostics</c> of a compilation in this project goes
/// through <see cref="CompilationCache"/>, so a test cannot bypass the cache key.
/// </summary>
/// <remarks>
/// The sources are bound rather than searched: <c>CSharpEmitter.Emit</c> and
/// <c>SemanticModel.GetDiagnostics</c> share the names, and only the bound method tells them apart.
/// </remarks>
[Collection(CitationIntegrityTests.TreeMutatingCollection)]
public class CompilationCacheRoutingTests
{
    private const string TheCache = "CompilationCache.cs";

    private static readonly string[] Stages = ["Emit", "GetDiagnostics"];

    internal sealed record Site(string File, int Line, string Name, bool Resolved);

    [Fact]
    public void EveryRoslynStage_GoesThroughTheCache()
    {
        var sites = StageSites();

        Assert.Equal(
            Stages.Order(StringComparer.Ordinal),
            sites.Where(site => Path.GetFileName(site.File) == TheCache && site.Resolved)
                .Select(site => site.Name).Distinct().Order(StringComparer.Ordinal));

        var refused = sites.Where(site => Path.GetFileName(site.File) != TheCache || !site.Resolved).ToList();

        Assert.True(
            refused.Count == 0,
            "These sites call Roslyn's Emit or GetDiagnostics on a compilation directly, or name one of "
                + "those stages under a symbol the reading cannot bind. Call CompilationCache.Emit or "
                + "CompilationCache.Diagnostics instead.\n  "
                + string.Join("\n  ", refused.Select(site =>
                    $"{Path.GetRelativePath(GoldenFile.RepoRoot(), site.File)}:{site.Line} {site.Name}"
                    + (site.Resolved ? "" : " (unbound)"))));
    }

    /// <summary>
    /// Every name of a Roslyn stage this project's sources bind to <see cref="Compilation"/>, and
    /// every such name that binds to nothing.
    /// </summary>
    internal static List<Site> StageSites()
    {
        var files = ProjectSources.Files();
        Assert.Contains(files, file => Path.GetFileName(file) == TheCache);

        var parse = ProjectSources.ParseOptions();
        var trees = files
            .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), parse, file))
            .Append(CSharpSyntaxTree.ParseText(File.ReadAllText(ImplicitUsings()), parse))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "SourceReading", trees, References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var roslyn = compilation.GetTypeByMetadataName(typeof(Compilation).FullName!)
            ?? throw new InvalidOperationException("The reading does not reference Roslyn, so it can bind no stage.");

        var sites = new List<Site>();
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
                         .Where(name => Stages.Contains(name.Identifier.ValueText, StringComparer.Ordinal)))
            {
                var info = model.GetSymbolInfo(name);
                var symbols = info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols;
                var line = name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

                if (symbols.IsEmpty)
                    sites.Add(new Site(tree.FilePath, line, name.Identifier.ValueText, Resolved: false));
                else if (symbols.Any(candidate => IsOn(candidate.ContainingType, roslyn)))
                    sites.Add(new Site(tree.FilePath, line, name.Identifier.ValueText, Resolved: true));
            }
        }
        return sites;
    }

    private static bool IsOn(INamedTypeSymbol? type, INamedTypeSymbol roslyn)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, roslyn)) return true;
        }
        return false;
    }

    /// <summary>The global usings the SDK generated for the build this assembly came from.</summary>
    private static string ImplicitUsings()
    {
        var configuration = typeof(CompilationCacheRoutingTests).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration
            ?? throw new InvalidOperationException("This assembly records no configuration.");
        var obj = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "obj", configuration);
        return Directory.EnumerateFiles(obj, "*.GlobalUsings.g.cs", SearchOption.AllDirectories).Single();
    }

    private static IEnumerable<MetadataReference> References() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path));
}
