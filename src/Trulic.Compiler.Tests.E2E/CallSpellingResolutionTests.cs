using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One syntax spells several constructs (ADR-0030), and a consumer asking "what
/// slot does this argument bind into" does not face an ambiguity — it faces an
/// answer it can look up. Declining instead silences the check on a position the
/// emitter has already resolved, and the program then reaches Roslyn with
/// nothing having typed it.
/// <para>
/// The owner the call door and the emitters genuinely share is the IMPORT
/// DISCIPLINE — <c>ImportBindings.QualifiersOf</c> plus the import's selective
/// list — not <c>VariantConstructionAnalyzer.VariantCallResolver</c>. That
/// resolver is an emit-time SUPPRESSION predicate: <c>ExpressionEmitter</c> asks
/// it whether to lower a construction instead of a call, and it applies its
/// shadowing set to BARE names only. Its qualified arm reads the spelling's last
/// two segments against the variant index with no shadowing test and no
/// import-qualifier test, so on a qualified collision it and the emitter
/// disagree. These tests measure exactly where.
/// </para>
/// </summary>
public class CallSpellingResolutionTests
{
    /// <summary>
    /// Where the call door and the construction resolver both claim a node, the
    /// spelling is always qualified by a name this module's own imports admit.
    /// <para>
    /// That is the true statement. The one it replaces — "the two owners never
    /// both claim a node" — is false, and it passed only because the sweep
    /// excluded <c>probes/</c>, where the counterexample was committed by the
    /// same pull request. On a BARE spelling the resolver applies its shadowing
    /// set, so a name a function shares is never called a construction and the
    /// two cannot both claim it. On a QUALIFIED spelling it applies neither
    /// shadowing nor the import discipline: it claims <c>Q.N</c> whenever some
    /// visible union <c>Q</c> declares <c>N</c>, while a key exists in the call
    /// index only because an import supplied <c>Q</c>. The emitter follows the
    /// import there, so the call door's answer is the one that matches.
    /// </para>
    /// <para>
    /// Read off the UFCS-rewritten tree, because that is what both the analyzer
    /// consumers and the emitters take as input; a raw-source sweep measures
    /// nodes neither stage sees.
    /// </para>
    /// </summary>
    [Fact]
    public void WhereBothOwnersClaimANode_TheSpellingIsQualifiedByAnImport()
    {
        var parsed = ShippedModules();
        Assert.True(parsed.Count > 100, $"expected a real corpus, parsed {parsed.Count}");

        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var (_, module) in parsed)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;

        var offenders = new List<string>();
        var shared = new List<string>();
        var constructions = 0;
        foreach (var (file, raw) in parsed)
        {
            var scope = new List<ModuleDecl> { raw };
            foreach (var import in raw.Imports)
                if (byName.TryGetValue(import.ModulePath, out var source)
                    && !ReferenceEquals(source, raw))
                {
                    scope.Add(source);
                }

            var module = Rewritten(raw, scope);
            var resolver = VariantConstructionAnalyzer.BuildCallResolver(scope);
            var analysis = ModuleAnalysis.Build(module, scope);

            // Every qualifier this module's imports admit, read from the owner
            // the emitters read. Derived from the declarations, never listed.
            var importQualifiers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var import in module.Imports)
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    importQualifiers.Add(qualifier);

            foreach (var call in Calls(module))
            {
                if (!resolver.IsVariantConstruction(call.Target))
                    continue;
                constructions++;
                if (analysis.CallParameterSlots(call.Target) is null)
                    continue;

                var where = $"  {Path.GetRelativePath(GoldenFile.RepoRoot(), file)}: "
                    + Spelling(call.Target);
                shared.Add(where);
                if (call.Target is not QualifiedIdentifierExpr q || q.Parts.Count < 2
                    || !importQualifiers.Contains(q.Parts[^2]))
                {
                    offenders.Add(where);
                }
            }
        }

        // Non-vacuity, both halves: a sweep that met no construction never asked
        // the question, and one that met no shared node would pass whatever the
        // claim below said.
        Assert.True(constructions > 0, "the corpus holds no variant construction to disagree about");
        Assert.True(shared.Count > 0,
            "no node is claimed by both owners, so the claim below was never tested — the "
            + "qualified-collision probes are what make it non-vacuous");

        Assert.True(offenders.Count == 0,
            "The call door and the construction resolver both claim a node whose spelling is "
            + "NOT qualified by one of this module's import qualifiers. The resolver's bare arm "
            + "is supposed to make that impossible, so either it or the call index is wrong "
            + "about what the emitted code does:\n" + string.Join("\n", offenders));
    }

    /// <summary>The UFCS-rewritten module — what <c>SemanticAnalyzer</c>'s
    /// consumers and the emitters both take as input.</summary>
    private static ModuleDecl Rewritten(ModuleDecl module, IReadOnlyList<ModuleDecl> scope)
    {
        var tables = new Dictionary<string, SymbolTable>(StringComparer.Ordinal);
        foreach (var m in scope)
        {
            if (tables.ContainsKey(m.Name))
                continue;
            var table = new SymbolTable(m.Name);
            table.Register(m);
            tables[m.Name] = table;
        }
        foreach (var m in scope)
            foreach (var import in m.Imports)
                if (!string.Equals(import.ModulePath, m.Name, StringComparison.Ordinal)
                    && tables.TryGetValue(import.ModulePath, out var source))
                {
                    tables[m.Name].ImportFrom(source, import);
                }

        return UfcsRewriter.RewriteModule(
            module,
            tables[module.Name],
            allModules: scope,
            moduleLookup: UfcsRewriter.BuildModuleLookup(scope),
            calleeEmits: UfcsRewriter.BuildCalleeEmits(scope));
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
        // `probes/` is swept too. It is where this repo commits the spellings
        // that are hard, so a sweep that excludes it measures a narrower set
        // than the rule it certifies — and the counterexample to the invariant
        // this file used to assert lives there.
        string[] gated = ["examples", "stdlib", "patterns", "samples", "src", "probes"];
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
