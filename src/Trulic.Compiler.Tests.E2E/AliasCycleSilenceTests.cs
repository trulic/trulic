using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence side of TRULIC2127 (#968): over <c>examples/</c>,
/// <c>stdlib/</c>, <c>patterns/</c> and every probe, the rule fires in exactly
/// the probes whose <c>expected.txt</c> pins it. The three corpora hold only
/// one-hop aliases; the chains of more than one alias come from the probes,
/// whose classification also compiles the emitted C#
/// (<c>probes/968-alias-chains-acyclic</c>). <c>AliasCycleTests</c> holds the
/// fire cells.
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

            if (Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
                .Any(d => d.Code == DiagnosticCodes.AliasCycle))
                firing.Add(name);
            if (PinsAliasCycle(dir))
            {
                pinned.Add(name);
                continue;
            }

            // The population the silence claim is about: in a program that pins
            // no cycle, aliases whose base is another alias of that program.
            var aliases = modules.SelectMany(m => m.Declarations.OfType<TypeAliasDecl>()).ToList();
            var aliasNames = aliases.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            chainedAliases += aliases.Count(a => aliasNames.Contains(a.BaseType.Name.Split('.')[^1]));
        }

        Assert.Equal(
            ["probes/968-alias-self-cycle", "probes/968-alias-three-cycle", "probes/968-alias-two-cycle"],
            pinned);
        Assert.Equal(pinned, firing);
        Assert.True(chainedAliases > 0,
            "No program that pins no cycle declares an alias over another alias, so the " +
            "silence claim covers no chain longer than one hop.");
    }
}
