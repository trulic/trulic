using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One syntax spells several constructs (ADR-0030), but the language RESOLVES
/// the spelling, and one owner decides it:
/// <c>VariantConstructionAnalyzer.VariantCallResolver</c>, which
/// <c>ExpressionEmitter</c> consults to choose between lowering a construction
/// and lowering a call.
/// <para>
/// So a consumer asking "what slot does this argument bind into" does not face
/// an ambiguity — it faces an answer it can look up. Declining instead silences
/// the check on a position the emitter has already resolved, and the program
/// then reaches Roslyn with nothing having typed it. These tests pin the
/// AGREEMENT: the call door answers exactly where the resolver says the
/// spelling is not a construction.
/// </para>
/// </summary>
public class CallSpellingResolutionTests
{
    /// <summary>
    /// The two owners must never both claim one node. A spelling the resolver
    /// calls a construction must not also carry parameter slots, and this is
    /// swept over the shipped corpus rather than argued.
    /// </summary>
    [Fact]
    public void NoShippedCall_IsClaimedByBothTheCallDoorAndTheConstructionResolver()
    {
        var parsed = ShippedModules();
        Assert.True(parsed.Count > 100, $"expected a real corpus, parsed {parsed.Count}");

        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var (_, module) in parsed)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;

        var conflicts = new List<string>();
        var constructions = 0;
        foreach (var (file, module) in parsed)
        {
            var scope = new List<ModuleDecl> { module };
            foreach (var import in module.Imports)
                if (byName.TryGetValue(import.ModulePath, out var source)
                    && !ReferenceEquals(source, module))
                {
                    scope.Add(source);
                }

            var resolver = VariantConstructionAnalyzer.BuildCallResolver(scope);
            var analysis = ModuleAnalysis.Build(module, scope);

            foreach (var call in Calls(module))
            {
                if (!resolver.IsVariantConstruction(call.Target))
                    continue;
                constructions++;
                if (analysis.CallParameterSlots(call.Target) is not null)
                {
                    conflicts.Add(
                        $"  {Path.GetRelativePath(GoldenFile.RepoRoot(), file)}: "
                        + Spelling(call.Target));
                }
            }
        }

        // Non-vacuity: a sweep that met no construction at all would pass by
        // never asking the question.
        Assert.True(constructions > 0, "the corpus holds no variant construction to disagree about");

        Assert.True(conflicts.Count == 0,
            "A call spelling is claimed as a construction by the resolver the emitter uses AND "
            + "answered for by the call door. One of them is wrong about what the emitted code "
            + "does:\n" + string.Join("\n", conflicts));
    }

    /// <summary>
    /// The rule in miniature, and the regression guard. `Ready` names a
    /// function and a variant. <c>BuildShadowingNames</c> holds every function
    /// name in scope, so the resolver refuses the construction and the emitter
    /// lowers a call — which means the call door's answer is the RIGHT one and
    /// withholding it loses a real check.
    /// <c>probes/763-a-function-and-a-variant-share-a-spelling</c> pins the
    /// end-to-end classification.
    /// </summary>
    [Fact]
    public void ASpellingAFunctionAndAVariantShare_ResolvesToTheFunction()
    {
        var module = TrulicParser.Parse("""
            module Test.Shared
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(k: Integer): Integer { return k; }
            pure Consume(a: Integer): Integer { return Ready(a / 2); }
            """);

        var resolver = VariantConstructionAnalyzer.BuildCallResolver([module]);
        var analysis = ModuleAnalysis.Build(module);
        var call = Calls(module).Single(c =>
            c.Target is IdentifierExpr { Name: "Ready" } && c.Arguments.Count == 1
            && c.Arguments[0] is BinaryExpr);

        Assert.False(resolver.IsVariantConstruction(call.Target));

        var slots = analysis.CallParameterSlots(call.Target);
        Assert.NotNull(slots);
        var slot = Assert.Single(slots!);
        Assert.NotNull(slot);
        Assert.Equal("Integer", slot!.Type.Name);
    }

    private static string Spelling(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        _ => target.GetType().Name,
    };

    private static List<CallExpr> Calls(ModuleDecl module)
    {
        var found = new List<CallExpr>();
        foreach (var root in VariantConstructionAnalyzer.RootNodes(module))
            foreach (var node in Walk(root))
                if (node is CallExpr call)
                    found.Add(call);
        return found;

        static IEnumerable<AstNode> Walk(AstNode node)
        {
            yield return node;
            foreach (var child in AstWalk.Children(node))
                foreach (var inner in Walk(child))
                    yield return inner;
        }
    }

    private static List<(string File, ModuleDecl Module)> ShippedModules()
    {
        var root = GoldenFile.RepoRoot();
        string[] gated = ["examples", "stdlib", "patterns", "samples", "src"];
        var parsed = new List<(string, ModuleDecl)>();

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
                // `samples/bad` is the deliberate parse-failure corpus.
                try { parsed.Add((file, TrulicParser.Parse(File.ReadAllText(file)))); }
                catch (Exception) { }
            }
        }
        return parsed;
    }
}
