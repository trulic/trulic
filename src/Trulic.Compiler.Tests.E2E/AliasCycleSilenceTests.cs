using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence side of TRULIC2127 (#968): over <c>examples/</c>,
/// <c>stdlib/</c>, <c>patterns/</c> and every probe, the rule fires in exactly
/// the probes whose <c>expected.txt</c> pins it. <c>AliasCycleTests</c> holds
/// the fire cells.
/// </summary>
public class AliasCycleSilenceTests
{
    private static IEnumerable<(string Name, string Dir, SearchOption Search)> Programs()
    {
        var root = GoldenFile.RepoRoot();
        foreach (var corpus in new[] { "examples", "stdlib", "patterns" })
            yield return (corpus, Path.Combine(root, corpus), SearchOption.AllDirectories);
        var probes = Path.Combine(root, "src", "Trulic.Compiler.Tests.E2E", "probes");
        foreach (var dir in Directory.GetDirectories(probes).OrderBy(d => d, StringComparer.Ordinal))
            yield return ("probes/" + Path.GetFileName(dir), dir, SearchOption.TopDirectoryOnly);
    }

    private static bool PinsAliasCycle(string dir)
    {
        var manifest = Path.Combine(dir, "expected.txt");
        return File.Exists(manifest)
            && File.ReadAllLines(manifest).Any(line =>
                line.StartsWith("status: rejected", StringComparison.Ordinal)
                && line.Contains(DiagnosticCodes.AliasCycle, StringComparison.Ordinal));
    }

    [Fact]
    public void AliasCycle_FiresOnlyWhereAProbePinsIt()
    {
        var firing = new List<string>();
        var pinned = new List<string>();
        var chainedAliases = 0;
        foreach (var (name, dir, search) in Programs())
        {
            var modules = Directory.GetFiles(dir, "*.trulic", search)
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => Syntax.TrulicParser.Parse(File.ReadAllText(f)))
                .ToList();
            Assert.NotEmpty(modules);

            // The population: aliases whose base is another alias of the same
            // program, so the sweep covers chains longer than one hop.
            var aliases = modules.SelectMany(m => m.Declarations.OfType<TypeAliasDecl>()).ToList();
            var aliasNames = aliases.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            chainedAliases += aliases.Count(a => aliasNames.Contains(a.BaseType.Name.Split('.')[^1]));

            if (Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
                .Any(d => d.Code == DiagnosticCodes.AliasCycle))
                firing.Add(name);
            if (PinsAliasCycle(dir))
                pinned.Add(name);
        }

        Assert.Equal(
            ["probes/968-alias-self-cycle", "probes/968-alias-three-cycle", "probes/968-alias-two-cycle"],
            pinned);
        Assert.Equal(pinned, firing);
        Assert.True(chainedAliases > pinned.Count,
            $"Only {chainedAliases} alias-over-alias declarations were swept; the silence claim " +
            "needs acyclic chains beyond the pinned cycles.");
    }
}
