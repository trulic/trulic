using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.SourceGenerator;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One host of the C# axis (#1241, D7): the language version and the
/// runtime's reference assemblies a project compiles the emitted code with.
/// The form the emitter writes for it is the source generator's own choice
/// (<see cref="TrulicGenerator.HostOf"/>), read off an empty compilation of
/// the host, so the axis tests the decision the build makes.
/// </summary>
/// <param name="Name">The host as a row names it.</param>
/// <param name="Language">The host's <c>LangVersion</c>.</param>
/// <param name="References">The runtime the host compiles against.</param>
/// <param name="Expected">The form the generator should choose.</param>
/// <param name="Runs">Whether this test process can load what the host
/// builds: a <c>net11.0</c> assembly is compiled, not run, by a
/// <c>net10.0</c> test.</param>
internal sealed record HostCell(
    string Name,
    LanguageVersion Language,
    IReadOnlyList<MetadataReference> References,
    CSharpHost Expected,
    bool Runs)
{
    public CSharpParseOptions ParseOptions => new(Language);

    /// <summary>The form the generator chooses for this host.</summary>
    public CSharpHost Host => TrulicGenerator.HostOf(ParseOptions, CSharpCompilation.Create(
        "Host", [], References, RoslynReferences.NrtStrictOptions));

    public override string ToString() => Name;
}

/// <summary>
/// The hosts of the C# axis (#1241, D7): <c>net10.0</c> with C# 14, the
/// form every host had before; <c>net10.0</c> with C# 15, whose runtime does
/// not declare <c>IsClosedTypeAttribute</c>, so the emitted code carries its
/// own; and <c>net11.0</c>, whose runtime does. C# 15 is <c>preview</c> in the
/// Roslyn the tests compile with.
/// </summary>
internal static class CSharpHostAxis
{
    public static readonly HostCell Net10CSharp14 = new(
        "net10.0, C# 14", LanguageVersion.CSharp14, RoslynReferences.Shared, CSharpHost.CSharp14, Runs: true);

    public static readonly HostCell Net10CSharp15 = new(
        "net10.0, C# 15", LanguageVersion.Preview, RoslynReferences.Shared, CSharpHost.CSharp15WithoutTheAttribute, Runs: true);

    public static readonly HostCell Net11CSharp15 = new(
        "net11.0, C# 15", LanguageVersion.Preview, Net11References(), CSharpHost.CSharp15, Runs: false);

    public static IReadOnlyList<HostCell> All { get; } = [Net10CSharp14, Net10CSharp15, Net11CSharp15];

    public static HostCell Named(string name) => All.Single(host => host.Name == name);

    /// <summary>The <c>net11.0</c> reference assemblies, restored as the
    /// <c>Microsoft.NETCore.App.Ref</c> package (the test project's
    /// <c>PackageDownload</c>), and the Trulic runtime.</summary>
    private static MetadataReference[] Net11References()
    {
        var folder = typeof(CSharpHostAxis).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "Net11ReferencePack").Value!;
        if (!Directory.Exists(folder))
            throw new InvalidOperationException(
                $"The net11.0 reference assemblies are not at '{folder}'. Restore the E2E project: it downloads them.");
        return
        [
            .. Directory.GetFiles(folder, "*.dll").Order(StringComparer.Ordinal)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(Trulic.Runtime.Result).Assembly.Location),
        ];
    }
}
