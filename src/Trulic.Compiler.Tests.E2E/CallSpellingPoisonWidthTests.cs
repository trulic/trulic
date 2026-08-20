using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <c>ModuleAnalysis.CallParameterSlots</c> refuses to answer for a spelling
/// that a function AND a constructor form both claim (ADR-0030: one syntax,
/// five constructs). That poison silences the narrowing check on such a
/// spelling, so its WIDTH is the rule's cost, and a number in a comment cannot
/// fail when the corpus grows.
/// <para>
/// The rule was adopted because the cost is zero on shipped code. This re-takes
/// that measurement: a collision in <c>examples</c>, <c>stdlib</c>,
/// <c>patterns</c>, <c>samples</c> or the dogfooded <c>src/**</c> fails here.
/// <c>probes/</c> is excluded because a probe that collides deliberately is the
/// evidence, not a regression — <c>probes/763-poisoned-spelling-declines</c>
/// pins what the poison costs when it does bite.
/// </para>
/// </summary>
public class CallSpellingPoisonWidthTests
{
    [Fact]
    public void NoShippedModule_SpellsAFunctionAndAConstructorTheSame()
    {
        var root = GoldenFile.RepoRoot();
        string[] gated = ["examples", "stdlib", "patterns", "samples", "src"];

        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        var parsed = new List<(string File, ModuleDecl Module)>();
        foreach (var dir in gated)
        {
            var path = Path.Combine(root, dir);
            if (!Directory.Exists(path)) continue;
            foreach (var file in Directory.GetFiles(path, "*.trulic", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                    || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }
                // `samples/bad` is the deliberate parse-failure corpus; a file
                // that does not parse carries no spellings to collide.
                ModuleDecl module;
                try { module = TrulicParser.Parse(File.ReadAllText(file)); }
                catch (Exception) { continue; }
                parsed.Add((file, module));
                byName[module.Name] = module;
            }
        }

        // Non-vacuity: a sweep that parsed nothing would pass silently.
        Assert.True(parsed.Count > 100, $"expected a real corpus, parsed {parsed.Count}");

        var collisions = new List<string>();
        foreach (var (file, module) in parsed)
        {
            var visible = new List<ModuleDecl> { module };
            foreach (var import in module.Imports)
            {
                if (byName.TryGetValue(import.ModulePath, out var source)
                    && !ReferenceEquals(source, module))
                {
                    visible.Add(source);
                }
            }

            var functions = new HashSet<string>(
                visible.SelectMany(m => m.Declarations.OfType<FunctionDecl>().Select(f => f.Name)),
                StringComparer.Ordinal);

            // The SAME set production subtracts, not a re-derivation. A gate
            // that computes its own answers a different question and certifies
            // a claim it never measured — which is what the first version of
            // this file did, reproducing the exact raw-AST read the #613
            // ratchet had already rejected in production.
            var constructors = ModuleAnalysis.ConstructorSpellings(
                module, parsed.Select(x => x.Module).ToList());

            foreach (var hit in functions.Intersect(constructors, StringComparer.Ordinal)
                         .OrderBy(h => h, StringComparer.Ordinal))
            {
                collisions.Add($"  {Path.GetRelativePath(root, file)} [{module.Name}]: {hit}");
            }
        }

        Assert.True(collisions.Count == 0,
            "A shipped module spells a function and a constructor form the same. "
            + "`CallParameterSlots` poisons that spelling, so the numeric narrowing check "
            + "goes silent on it — see probes/763-poisoned-spelling-declines for what that "
            + "costs. Rename one of them, or record the new cost:\n"
            + string.Join("\n", collisions));
    }

}
