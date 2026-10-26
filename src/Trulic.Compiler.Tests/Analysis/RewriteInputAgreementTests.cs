using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The analysis path and the code-gen path must rewrite ONE program (#622).
/// <para>
/// Both paths call <c>UfcsRewriter.RewriteModule</c>. The analysis path passes a
/// symbol table as well as the module set, and the variant-domain index used to
/// be narrowed to the module's own declarations on exactly that path — so a
/// module that imported a union was rewritten differently for the analyzers than
/// for the emitter, and every analyzer reading the rewritten AST answered about a
/// program the emitter never sees.
/// </para>
/// <para>
/// The two fixtures below are ONE program in two spellings: the union declared in
/// the consumer, and the same union imported. Every other declaration is
/// byte-identical, so the dumps line up declaration for declaration.
/// </para>
/// </summary>
public class RewriteInputAgreementTests
{
    /// <summary>
    /// The declarations both spellings share. They carry the three positions
    /// the rewrite decides for an imported union: a bare variant pattern over a
    /// payload field and a UFCS call on a payload field, in a fact's
    /// <c>with</c>, and a UFCS call on a <c>let</c> bound from a variant VALUE
    /// of that union, in a pure helper. Re-expressed from one projection
    /// handler (#744, D5), which held all three. The fact reads no field of
    /// the shape: the emitter qualifies a bare field read to <c>self</c>,
    /// which would join the positions the comparison below cancels.
    /// </summary>
    private const string SharedDeclarations = """
        shape Tally {
            Passed: Integer

            transitions {
                init { Passed: 0 }

                handles Ev {
                    Scored(evt): _ => with {
                        Passed: match evt.G {
                            Pass => evt.Amount.Twice()
                            Fail => 0
                        }
                    }
                }
            }
        }

        pure Twice(n: Integer): Integer {
            return n + n;
        }

        pure Describe(g: Grade): Integer {
            return 7;
        }

        pure Pick(): Integer {
            let g = Grade.Pass;
            return g.Describe();
        }
        """;

    private const string UnionDeclarations = """
        union Grade {
            Pass
            Fail
        }

        union Ev {
            Scored(G: Grade, Amount: Integer)
        }
        """;

    private const string LibrarySource = "module Ship689.Lib\n\n" + UnionDeclarations;

    /// <summary>
    /// Every import spelling the grammar accepts for one module path.
    /// <c>Parser.ParseImportDecl</c> takes two independent optional clauses —
    /// <c>as &lt;alias&gt;</c> and <c>{ TypeList }</c> — so the cross is these
    /// four, and it is complete for the axis the widened index newly reaches
    /// (<c>VariantDomains.BuildIndex</c> filters on <c>ImportDecl.TypeList</c> and
    /// keys on <c>ImportDecl.ModulePath</c>).
    /// <para>
    /// OMITTED CELL, with its reason: a list that admits <c>Ev</c> and hides
    /// <c>Grade</c>. The claim below cancels each spelling's divergence against
    /// the spelling that DECLARES the union, and no such counterpart exists for a
    /// type the consumer cannot name — a local declaration is always visible. The
    /// hidden-payload route belongs to the manifest emitter's own closure tests.
    /// </para>
    /// </summary>
    private const string PlainImport = "import Ship689.Lib";
    private const string AliasedImport = "import Ship689.Lib as L";
    private const string SelectiveImport = "import Ship689.Lib { Grade, Ev }";
    private const string AliasedSelectiveImport = "import Ship689.Lib as L { Grade, Ev }";

    private static string ImportingConsumer(string importLine) =>
        "module Ship689.App\n\n" + importLine + "\n\n" + SharedDeclarations;

    private const string ImportingConsumerSource =
        "module Ship689.App\n\n" + PlainImport + "\n\n" + SharedDeclarations;

    private const string OwningConsumerSource =
        "module Ship689.App\n\n" + UnionDeclarations + "\n\n" + SharedDeclarations;

    /// <summary>
    /// Where the two paths' rewritten trees differ, per declaration NAME, with
    /// source spans off so the two spellings compare although their declarations
    /// sit on different lines.
    /// <para>
    /// The positions are DERIVED — every line of a structural dump of the whole
    /// declaration (<see cref="AstDump"/>, the same reflection walk
    /// <c>AstDumpGoldenTests</c> pins) — rather than listed by hand, so a
    /// divergence in a field no analyzer was thought to read still shows.
    /// </para>
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> PathDivergences(
        string consumerSource, string? librarySource)
    {
        var app = TrulicParser.Parse(consumerSource);
        var modules = librarySource is null
            ? (IReadOnlyList<ModuleDecl>)[app]
            : [TrulicParser.Parse(librarySource), app];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);

        // The symbol tables `SemanticAnalyzer` builds: one per module, then each
        // module's imports resolved into it.
        var tables = modules.ToDictionary(
            m => m.Name,
            m =>
            {
                var table = new SymbolTable(m.Name);
                table.Register(m);
                return table;
            },
            StringComparer.Ordinal);
        foreach (var m in modules)
            foreach (var import in m.Imports)
                if (tables.TryGetValue(import.ModulePath, out var source))
                    tables[m.Name].ImportFrom(source, import);

        // The two production call shapes: `SemanticAnalyzer` passes the symbol
        // table with the module set; `ManifestEmitter` passes the module set
        // alone.
        var analysis = UfcsRewriter.RewriteModule(
            app, tables[app.Name], allModules: modules, moduleLookup: lookup, calleeEmits: calleeEmits);
        var codegen = UfcsRewriter.RewriteModule(
            app, allModules: modules, moduleLookup: lookup, calleeEmits: calleeEmits);

        var byName = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (analysisDecl, codegenDecl) in analysis.Declarations.Zip(codegen.Declarations))
        {
            // Kind AND name, so two kinds that share a name stay apart.
            var declared = VariantDomains.DeclaredTypeName(analysisDecl)
                ?? (analysisDecl as FunctionDecl)?.Name;
            var name = $"{analysisDecl.GetType().Name}:{declared ?? "?"}";
            var left = AstDump.Render(analysisDecl, includeSpans: false).Split('\n');
            var right = AstDump.Render(codegenDecl, includeSpans: false).Split('\n');
            var lines = new List<string>();
            for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
            {
                var a = i < left.Length ? left[i] : "<end>";
                var c = i < right.Length ? right[i] : "<end>";
                if (!string.Equals(a, c, StringComparison.Ordinal))
                    lines.Add($"analysis: {a.Trim()} | codegen: {c.Trim()}");
            }
            byName.Add(name, lines);
        }
        return byName;
    }

    /// <summary>
    /// Moving a union to another module must not add a position where the two
    /// paths disagree, in any import spelling. The baseline is MEASURED on the
    /// spelling that declares the union itself — where no index can be missing it
    /// — rather than written down, so the positions the emitter legitimately owns
    /// (a bare variant pattern qualified to <c>Union.Variants.Variant</c>, which
    /// the analyzers read bare) stay out of the claim without being listed.
    /// <para>
    /// WHAT THIS CANNOT CATCH: a new emitter-only transformation that does not
    /// care where the union is declared fires in BOTH spellings and cancels like
    /// the two that exist. Only a transformation whose firing depends on import
    /// locality reddens this comparison.
    /// <see cref="TheExcludedPositions_AreOnlyVariantPatternQualification"/> holds
    /// the other half, so the exclusion set cannot grow in silence.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(PlainImport)]
    [InlineData(AliasedImport)]
    [InlineData(SelectiveImport)]
    [InlineData(AliasedSelectiveImport)]
    public void ImportingTheUnion_AddsNoDivergenceBetweenTheAnalysisAndCodeGenRewrites(string importLine)
    {
        var owning = PathDivergences(OwningConsumerSource, librarySource: null);
        var importing = PathDivergences(ImportingConsumer(importLine), LibrarySource);

        var compared = importing.Keys.Intersect(owning.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        foreach (var name in compared)
            Assert.Equal(owning[name], importing[name]);

        // Every declaration of the importing spelling carries a counterpart, and
        // there are four of them: an intersection that silently shrank would pass
        // the loop above on an empty claim.
        Assert.Equal(importing.Keys.Order(StringComparer.Ordinal).ToList(), compared);
        Assert.Equal(4, compared.Count);
    }

    /// <summary>
    /// The set the comparison above cancels, pinned. Every position where the two
    /// paths differ on the union-owning spelling is one bare variant pattern the
    /// emitter qualifies into the <c>Variants</c> holder. A third emitter-only
    /// transformation over this fixture reddens this test even when it is blind to
    /// import locality, which is the half the cancellation cannot see.
    /// </summary>
    [Fact]
    public void TheExcludedPositions_AreOnlyVariantPatternQualification()
    {
        var excluded = PathDivergences(OwningConsumerSource, librarySource: null)
            .SelectMany(pair => pair.Value.Select(line => $"{pair.Key} {line}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        // Two arms, two dump lines each: the node kind and the name-or-parts field.
        Assert.Equal(4, excluded.Count);
        Assert.All(excluded, line =>
            Assert.True(
                line.Contains("codegen: Pattern: QualifiedIdentifierExpr", StringComparison.Ordinal)
                || line.Contains("codegen: Parts: [\"Grade\", \"Variants\"", StringComparison.Ordinal),
                $"An excluded position is not a variant-pattern qualification: {line}"));
    }

    /// <summary>
    /// The same asymmetry at the diagnostic surface: every analyzer that reads the
    /// rewritten modules must say the same thing about the two spellings. The
    /// comparison is over the WHOLE diagnostic set <c>SemanticAnalyzer</c>
    /// produces, so it covers every consumer of the rewritten modules without
    /// naming one. Both fixtures run: the quiet pair holds the silence half, and
    /// the rejecting pair the fire half.
    /// </summary>
    [Theory]
    [InlineData(ImportingConsumerSource, OwningConsumerSource)]
    [InlineData(RejectingImportingConsumer, RejectingOwningConsumer)]
    public void ImportingTheUnion_ChangesNoAnalyzerDiagnostic(string importing, string owning)
    {
        Assert.Equal(DiagnosticCodesOf(owning), DiagnosticCodesOf(importing, LibrarySource));
    }

    /// <summary>
    /// The fact calls a rejecting function through a UFCS spelling on a value of
    /// the union, so the rewrite is what decides whether
    /// <see cref="DiagnosticCodes.EffectfulCallInCheckClause"/> can see the call
    /// at all: a fact's <c>with</c> has no statement to propagate a rejection
    /// from. Re-expressed from a projection handler (#744, D5), where the call
    /// was TRULIC2095 for want of the projection's <c>rejects</c>. Asserted on
    /// BOTH spellings, so the pair cannot go quiet
    /// together and still pass
    /// <see cref="ImportingTheUnion_ChangesNoAnalyzerDiagnostic"/>.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectingUfcsCallOnAVariantValue_IsReported(bool importTheUnion)
    {
        var consumer = importTheUnion ? RejectingImportingConsumer : RejectingOwningConsumer;
        var codes = DiagnosticCodesOf(consumer, importTheUnion ? LibrarySource : null);
        Assert.Contains(DiagnosticCodes.EffectfulCallInCheckClause, codes);
    }

    private const string RejectingDeclarations = """
        error Boom {
            Bad
        }

        shape Tally {
            Passed: Integer

            transitions {
                init { Passed: 0 }

                handles Ev {
                    Scored(evt): _ => with { Passed: evt.G.Risky() }
                }
            }
        }

        pure Risky(g: Grade): Integer
            rejects Boom
        {
            return 1;
        }
        """;

    private const string RejectingImportingConsumer =
        "module Ship689.App\n\nimport Ship689.Lib\n\n" + RejectingDeclarations;

    private const string RejectingOwningConsumer =
        "module Ship689.App\n\n" + UnionDeclarations + "\n\n" + RejectingDeclarations;

    /// <summary>
    /// <c>LogicHasher.BuildReferenceGraph</c> is the one rewrite caller that
    /// stays module-local (#622), because its output is a cache key and widening
    /// it would invalidate every recorded proof, conjecture and mutation claim.
    /// This is the reason that decision is safe: a cache key must invalidate on
    /// an edit across the module boundary, and the transitive fold does that
    /// although the rewrite saw one module.
    /// </summary>
    [Fact]
    public void ImportedUnionEdit_InvalidatesTheConsumersTargetHash()
    {
        // The raw literal carries the checkout's line endings.
        var library = LibrarySource.ReplaceLineEndings("\n");
        var before = LogicHasher.ComputeTargetHashes(
            [TrulicParser.Parse(library), TrulicParser.Parse(ImportingConsumerSource)]);
        // The edit is in the LIBRARY only: one more variant on the imported
        // union, which the module-local rewrite of the consumer cannot see.
        var edited = library.Replace("    Fail\n", "    Fail\n    Skipped\n", StringComparison.Ordinal);
        Assert.NotEqual(library, edited);
        var after = LogicHasher.ComputeTargetHashes(
            [TrulicParser.Parse(edited), TrulicParser.Parse(ImportingConsumerSource)]);

        Assert.NotEqual(before["Ship689.Lib.Grade"], after["Ship689.Lib.Grade"]);
        Assert.NotEqual(before["Ship689.App.Describe"], after["Ship689.App.Describe"]);
    }

    /// <summary>
    /// The gap the <c>LogicHasher</c> decision left open is closed (#744). A
    /// transition in a module the consumer never imports used to inject a
    /// member into the consumer's error, so the tree every WIDE rewrite lowers
    /// moved while the consumer's module-local target hash stayed put. A block's
    /// refusal now lives in its own channel, so neither moves.
    /// </summary>
    [Fact]
    public void AnUnimportedTransition_LeavesTheWideLoweredTreeUnmoved()
    {
        Assert.Empty(DiagnosticCodesOf(InjectionConsumerSource, GateWithRejectingTransition));

        var withTransition = LogicHasher.ComputeTargetHashes(
            [TrulicParser.Parse(InjectionConsumerSource), TrulicParser.Parse(GateWithRejectingTransition)]);
        var withoutTransition = LogicHasher.ComputeTargetHashes(
            [TrulicParser.Parse(InjectionConsumerSource), TrulicParser.Parse(GateWithoutTransition)]);

        Assert.Equal(
            withTransition["P622.Errors.Classify"], withoutTransition["P622.Errors.Classify"]);
        Assert.Equal(
            WideRewrite(InjectionConsumerSource, GateWithRejectingTransition),
            WideRewrite(InjectionConsumerSource, GateWithoutTransition));
    }

    private const string InjectionConsumerSource = """
        module P622.Errors

        error Boom {
            Bad
            Worse
        }

        pure Classify(e: Boom): Integer
            verify "classifies" {
                (Boom.Bad) == 1
                (Boom.Worse) == 2
            }
        {
            return match e {
                Bad => 1
                Worse => 2
            };
        }
        """;

    private const string GateWithRejectingTransition = """
        module P622.Gate

        import P622.Errors

        union Phase {
            Idle
            Done
        }

        shape Gate {
            Stage: Phase
            Count: Integer

            transitions on Stage {
                Finish {
                    Idle => Done
                        check Count > 0
                            rejects Boom.Bad
                            because "a gate with no items cannot finish"
                }
            }
        }
        """;

    private const string GateWithoutTransition = """
        module P622.Gate

        import P622.Errors

        union Phase {
            Idle
            Done
        }

        shape Gate {
            Stage: Phase
            Count: Integer
        }
        """;

    /// <summary>The tree the code-gen, manifest, VC and proof-key paths lower —
    /// the rewrite over the whole module set.</summary>
    private static string WideRewrite(string consumerSource, string otherSource)
    {
        IReadOnlyList<ModuleDecl> modules =
            [TrulicParser.Parse(consumerSource), TrulicParser.Parse(otherSource)];
        return AstDump.Render(
            UfcsRewriter.RewriteModule(
                modules[0],
                allModules: modules,
                moduleLookup: UfcsRewriter.BuildModuleLookup(modules),
                calleeEmits: UfcsRewriter.BuildCalleeEmits(modules)),
            includeSpans: false);
    }

    private static List<string> DiagnosticCodesOf(string consumerSource, string? librarySource = null)
    {
        var app = TrulicParser.Parse(consumerSource);
        var modules = librarySource is null
            ? (IReadOnlyList<ModuleDecl>)[app]
            : [TrulicParser.Parse(librarySource), app];
        return SemanticAnalyzer.Analyze(modules).ModuleDiagnostics
            .Where(md => string.Equals(md.ModuleName, app.Name, StringComparison.Ordinal))
            .Select(md => md.Diagnostic.Code)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
