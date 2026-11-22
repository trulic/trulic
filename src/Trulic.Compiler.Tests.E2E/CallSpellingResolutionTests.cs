using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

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
/// <para>
/// NEITHER SIDE OF A COMPARISON HERE MAY READ <c>ImportBindings.QualifiersOf</c>.
/// <c>ModuleAnalysis.BuildCallParameterSlots</c> keys its qualified entries by
/// iterating that accessor, so an expectation taken from it moves with the
/// subject: drop a qualifier and the call simply leaves the swept set, add one
/// and the expectation admits it. The two independent sources are the import
/// DECLARATIONS as written (<see cref="SpelledByAnImport"/>) and the EMITTED C#
/// (<see cref="WhereBothOwnersClaimANode_TheEmittedCallNamesTheFunction"/>).
/// The accessor's own contract is pinned where it is declared, by
/// <c>ImportBindingsAgreementTests.QualifiersOf_ReturnsExactlyWhatTheImportLineSpells</c>
/// and <c>EverySpellingOfAnImport_Resolves_AndAgrees</c>; a corpus sweep cannot
/// stand in for it, because it can only speak about spellings the corpus writes.
/// </para>
/// </summary>
public class CallSpellingResolutionTests
{
    /// <summary>
    /// Where the call door and the construction resolver both claim a node, the
    /// EMITTED C# is a call to the function — not a construction of the variant
    /// the resolver claimed. That is the fact the call door's answer rests on,
    /// and the emitter is the only witness to it.
    /// <para>
    /// The analyzer supplies the sites and the emitter supplies the verdict, so
    /// the comparison crosses the seam it names: an index that starts answering
    /// for a spelling the emitter constructs adds a site whose emitted call
    /// binds to the union's variant factory, and this reddens.
    /// </para>
    /// <para>
    /// A module analysis rejects never reaches the emitter, so the agreement is
    /// unobservable there; such a site is reported rather than skipped.
    /// </para>
    /// </summary>
    [Fact]
    public void WhereBothOwnersClaimANode_TheEmittedCallNamesTheFunction()
    {
        var (shared, constructions) = SharedSites();
        AssertNonVacuous(shared, constructions);

        var measured = new List<string>();
        var offenders = new List<string>();
        var unemitted = new List<string>();

        foreach (var byDirectory in shared.GroupBy(
            s => Path.GetDirectoryName(s.File)!, StringComparer.Ordinal))
        {
            var project = ParseDirectory(byDirectory.Key);
            var errors = SemanticAnalyzer.Analyze(project.Modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count > 0)
            {
                unemitted.AddRange(byDirectory.Select(s => s.Where + " — "
                    + string.Join(", ", errors.Select(d => d.Code).Distinct())));
                continue;
            }

            var emitted = CodeGenPipeline.EmitProject(
                project.Modules, project.Paths, config: null).ToList();
            var trees = emitted
                .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
                .ToList();
            var compilation = CSharpCompilation.Create(
                "CallSpelling_" + Guid.NewGuid().ToString("N"),
                trees,
                RoslynReferences.Shared,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            // Every union this project emits. Their generated members —
            // `Parse`, the arity factories — construct by design and are not
            // lowered from any Trulic expression, so an invocation written
            // INSIDE one of these types is scaffolding, not a spelling.
            var unionTypes = project.Modules
                .SelectMany(m => m.Declarations.OfType<UnionDecl>().Select(u => m.Name + "." + u.Name))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var site in byDirectory)
            {
                // What the CONSTRUCTION owner claimed this spelling names: a
                // variant factory on the union `site.Qualifier`. What the call
                // door claimed: a function of that name, whose emitted members
                // live in its declaring module's namespace.
                var variantFactories = unionTypes
                    .Where(t => t.EndsWith("." + site.Qualifier, StringComparison.Ordinal))
                    .ToHashSet(StringComparer.Ordinal);
                var functionModules = project.Modules
                    .Where(m => m.Declarations.OfType<FunctionDecl>()
                        .Any(f => string.Equals(f.Name, site.Name, StringComparison.Ordinal)))
                    .Select(m => m.Name)
                    .ToHashSet(StringComparer.Ordinal);

                var calls = 0;
                foreach (var tree in trees.Where(t => EmittedFor(t, site.Module.Name)))
                {
                    var model = compilation.GetSemanticModel(tree);
                    foreach (var invocation in tree.GetRoot()
                        .DescendantNodes()
                        .OfType<InvocationExpressionSyntax>()
                        .Where(i => InvokedName(i) == site.Name))
                    {
                        var host = model.GetEnclosingSymbol(invocation.SpanStart)?
                            .ContainingType?.ToDisplayString();
                        if (host is not null && unionTypes.Any(
                            u => host == u || host.StartsWith(u + ".", StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
                        {
                            offenders.Add($"{site.Where}: emitted `{invocation}` binds to no symbol");
                            continue;
                        }

                        var owner = method.ContainingType.ToDisplayString();
                        if (variantFactories.Any(
                            u => owner == u || owner.StartsWith(u + ".", StringComparison.Ordinal)))
                        {
                            offenders.Add($"{site.Where}: emitted `{invocation}` constructs "
                                + $"`{owner}.{site.Name}`, so the emitter read the spelling as the "
                                + "resolver did and the call index answered about a different "
                                + "declaration");
                        }
                        else if (functionModules.Contains(
                            method.ContainingNamespace.ToDisplayString()))
                        {
                            calls++;
                        }
                    }
                }

                if (calls == 0)
                {
                    offenders.Add($"{site.Where}: no emitted call named `{site.Name}` in "
                        + $"`{site.Module.Name}`, so nothing witnesses what the spelling lowered to");
                }
                else
                {
                    measured.Add(site.Where);
                }
            }
        }

        Assert.True(unemitted.Count == 0,
            "A module carrying a spelling both owners claim does not analyse clean, so the "
            + "emitter never sees it and this agreement has no witness there. Record the site "
            + "rather than absorbing it:\n" + string.Join("\n", unemitted));
        Assert.True(offenders.Count == 0,
            "The call index answered for a spelling the emitted C# does not lower as a call to "
            + "that function:\n" + string.Join("\n", offenders));
        Assert.True(measured.Count > 0, "no shared spelling reached the emitter");
    }

    /// <summary>
    /// Where the call door and the construction resolver both claim a node, the
    /// spelling is qualified by a name this module's own <c>import</c>
    /// declarations write — the <c>as</c> alias, the module path's last
    /// segment, or the whole path (<c>docs/language-reference.md</c>
    /// §"Qualified names").
    /// <para>
    /// On a BARE spelling the resolver applies its shadowing set, so a name a
    /// function shares is never called a construction and the two cannot both
    /// claim it. On a QUALIFIED spelling it applies neither shadowing nor the
    /// import discipline: it claims <c>Q.N</c> whenever some visible union
    /// <c>Q</c> declares <c>N</c>, while a key exists in the call index only
    /// because an import supplied <c>Q</c>. The emitter follows the import
    /// there, so the call door's answer is the one that matches.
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
        var (shared, constructions) = SharedSites();
        AssertNonVacuous(shared, constructions);

        var offenders = shared
            .Where(s => s.Qualifier is null || !SpelledByAnImport(s.Module, s.Qualifier))
            .Select(s => s.Where)
            .ToList();

        Assert.True(offenders.Count == 0,
            "The call door and the construction resolver both claim a node whose spelling is "
            + "NOT qualified by a name this module's imports write. The resolver's bare arm is "
            + "supposed to make that impossible, so either it or the call index is wrong about "
            + "what the emitted code does:\n" + string.Join("\n", offenders));
    }

    /// <summary>
    /// Whether one <c>import</c> declaration in this module writes
    /// <paramref name="qualifier"/>, read from the DECLARATION and never from
    /// <c>ImportBindings.QualifiersOf</c> — the index under test keys its
    /// qualified entries off that accessor, so an expectation taken from it
    /// would move with the subject and could not fail.
    /// </summary>
    private static bool SpelledByAnImport(ModuleDecl module, string qualifier)
    {
        foreach (var import in module.Imports)
        {
            if (string.Equals(import.Alias, qualifier, StringComparison.Ordinal))
                return true;
            if (string.Equals(import.ModulePath, qualifier, StringComparison.Ordinal))
                return true;
            var dot = import.ModulePath.LastIndexOf('.');
            if (dot >= 0 && string.Equals(
                import.ModulePath.Substring(dot + 1), qualifier, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The corpus sweep both claims read: every node the call index answers for
    /// AND the construction resolver claims, plus the construction count that
    /// says the sweep met the question at all.
    /// </summary>
    private static (List<SharedSite> Shared, int Constructions) SharedSites()
    {
        var parsed = ShippedModules();
        Assert.True(parsed.Count > 100, $"expected a real corpus, parsed {parsed.Count}");

        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var (_, module) in parsed)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;

        var shared = new List<SharedSite>();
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
            var resolver = VariantConstructionAnalyzer.BuildCallResolver(raw, scope);
            var analysis = ModuleAnalysis.Build(module, scope);

            foreach (var call in Calls(module))
            {
                if (!resolver.IsVariantConstruction(call.Target))
                    continue;
                constructions++;
                if (analysis.CallParameterSlots(call.Target) is null)
                    continue;

                var qualified = call.Target as QualifiedIdentifierExpr;
                var parts = qualified?.Parts;
                shared.Add(new SharedSite(
                    File: file,
                    Module: module,
                    Qualifier: parts is { Count: >= 2 } ? parts[^2] : null,
                    Name: parts is { Count: >= 2 } ? parts[^1] : Spelling(call.Target),
                    Where: $"  {Path.GetRelativePath(GoldenFile.RepoRoot(), file)}: "
                        + Spelling(call.Target)));
            }
        }

        return (shared, constructions);
    }

    /// <summary>
    /// Both halves: a sweep that met no construction never asked the question,
    /// and one that met no shared node would pass whatever claim followed.
    /// </summary>
    private static void AssertNonVacuous(List<SharedSite> shared, int constructions)
    {
        Assert.True(constructions > 0, "the corpus holds no variant construction to disagree about");
        Assert.True(shared.Count > 0,
            "no node is claimed by both owners, so the claim below was never tested — the "
            + "qualified-collision probes are what make it non-vacuous");
    }

    private sealed record SharedSite(
        string File, ModuleDecl Module, string? Qualifier, string Name, string Where);

    private static (List<ModuleDecl> Modules, List<string> Paths) ParseDirectory(string directory)
    {
        var modules = new List<ModuleDecl>();
        var paths = new List<string>();
        foreach (var file in Directory
            .GetFiles(directory, "*.trulic")
            .OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                modules.Add(TrulicParser.Parse(File.ReadAllText(file)));
                paths.Add(file);
            }
            catch (Exception)
            {
            }
        }
        return (modules, paths);
    }

    /// <summary>Whether an emitted file holds the code lowered for one module —
    /// its own namespace or a nested one such as <c>.Verification</c>.</summary>
    private static bool EmittedFor(SyntaxTree tree, string moduleName)
    {
        var declared = tree.GetRoot()
            .DescendantNodes()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Select(n => n.Name.ToString())
            .FirstOrDefault();
        return declared is not null
            && (string.Equals(declared, moduleName, StringComparison.Ordinal)
                || declared.StartsWith(moduleName + ".", StringComparison.Ordinal));
    }

    private static string? InvokedName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null,
        };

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

        var resolver = VariantConstructionAnalyzer.BuildCallResolver(module, [module]);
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
        // `src` includes the probe corpus under Trulic.Compiler.Tests.E2E. It is
        // where this repo commits the spellings that are hard, so a sweep that
        // excludes it measures a narrower set than the rule it certifies.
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
