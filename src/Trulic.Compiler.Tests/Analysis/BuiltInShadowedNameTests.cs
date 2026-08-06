using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592 review round 23 — the built-in exemption in
/// <c>TransitionAnalyzer.ScopedStep</c>.
///
/// <para>Rounds 21-22 let a foreign hop through when the consumer's table
/// answered with a BUILT-IN entry, reasoning that built-ins are not
/// module-scoped. The names are not; the BINDINGS are. Measured first, because
/// the whole finding rests on it: <c>union Boolean { Yes No }</c> passes
/// <c>compile check</c> — nothing refuses a declaration that shadows a built-in
/// type name (#653). <see cref="SymbolTable.ResolveType"/> falls back to the
/// built-in only for a name its own table does not hold, so a consumer that
/// never imported the shadowing union is handed <c>bool</c> while the declaring
/// module means the union.</para>
///
/// <para>The consequence was a false, NON-OVERRIDABLE TRULIC2097 on a legal
/// union-exhaustive match. Measured across the round-22 configuration matrix,
/// before:</para>
///
/// <list type="table">
///   <item><term>A shadowed Boolean, legal</term><description>standalone
///   <b>2097</b> / no-allModules <b>2097</b> / pipeline clean</description></item>
///   <item><term>C real Boolean alias, open</term><description>2097 on all
///   three — a TRUE positive</description></item>
///   <item><term>D real Integer alias, open</term><description>2097 on all
///   three — a TRUE positive</description></item>
/// </list>
///
/// <para>A BLANKET DECLINE WAS NOT THE ANSWER, and rows C/D are why. The module
/// pipeline reaches this walk whenever a chain ends at a primitive —
/// <c>DomainThroughAliases</c> yields no domain there and
/// <c>ResolveSubjectDomain</c> falls through — so declining on every built-in
/// would have dropped those true positives IN PRODUCTION, trading a rare false
/// positive for a broad true-negative. Production is NOT unaffected by this
/// walk, which is the thing worth checking before touching it.</para>
///
/// <para>So the two cases are distinguished where the evidence exists: with the
/// module set, the declaring module's declarations and imports settle it; without
/// it, nothing can, and the walk declines. The cost is stated and asserted
/// below — rows C and D go silent on the two no-module-set entry points. That
/// keeps the fallback's output a SUBSET of the pipeline's, the ordering round 21
/// established, and production keeps every true positive.</para>
/// </summary>
public class BuiltInShadowedNameTests
{
    private static (ModuleDecl App, SymbolTable Table, List<ModuleDecl> All) Build(
        string libBody, string appBody)
    {
        var lib = TrulicParser.Parse("module P.Lib\n" + libBody);
        var app = TrulicParser.Parse("module P.App\n" + appBody);
        var libT = new SymbolTable(lib.Name); libT.Register(lib);
        var appT = new SymbolTable(app.Name); appT.Register(app);
        foreach (var import in app.Imports)
            appT.ImportFrom(libT, import);

        // The premise: a legal module set. If an import ever started colliding,
        // every row below would pass for the wrong reason.
        Assert.Empty(appT.Diagnostics);
        return (app, appT, [lib, app]);
    }

    private static string[] Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray();

    private static (string[] Standalone, string[] NoModuleSet, string[] Pipeline) Measure(
        string libBody, string appBody)
    {
        var (app, table, all) = Build(libBody, appBody);
        var func = app.Declarations.OfType<FunctionDecl>().Single();
        return (
            Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)),
            Codes(TransitionAnalyzer.CheckMatchExhaustiveness(app, table)),
            Codes(TransitionAnalyzer.CheckMatchExhaustiveness(app, table, all)));
    }

    private const string ShadowedLib = "union Boolean {\n  Yes\n  No\n}\ntype Flag: Boolean\n";
    private const string GuardedThenCovered =
        "import P.Lib { Flag }\n"
        + "pure Pick(f: Flag, n: Integer): Integer {\n"
        + "  return match f {\n    Yes when n > 0 => 0\n    Yes => 1\n    No => 2\n  };\n}\n";

    /// <summary>The premise the whole finding rests on, asserted rather than
    /// assumed: a module may declare a type whose name is a built-in's, and the
    /// language accepts it. If this ever starts being refused, the defect below
    /// becomes unreachable and this suite should be revisited — which is why it
    /// is a test and not a comment.</summary>
    [Fact]
    public void AUserUnionMayShadowABuiltInTypeName()
    {
        var lib = TrulicParser.Parse("module P.Lib\n" + ShadowedLib);
        var table = new SymbolTable(lib.Name);
        table.Register(lib);

        Assert.Empty(table.Diagnostics);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([lib]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // …and it really is the union that binds the name inside its own module.
        Assert.IsType<UnionDecl>(table.ResolveType("Boolean")!.Declaration);
    }

    /// <summary>
    /// THE DEFECT. A legal program — guarded arm, then unguarded arms covering
    /// every variant — behind an alias whose base union shadows a built-in name
    /// and is hidden from the consumer by a selective import. No path may refuse
    /// it, and the codes are asserted as exact SETS so a different refusal
    /// cannot pass for a fix.
    /// </summary>
    [Fact]
    public void NoEntryPoint_RefusesALegalMatch_WhenTheHiddenBaseShadowsABuiltIn()
    {
        var (standalone, noModuleSet, pipeline) = Measure(ShadowedLib, GuardedThenCovered);

        Assert.Empty(pipeline);
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    /// <summary>
    /// THE COST, stated rather than allowed to happen. Where the base really is
    /// the built-in, the module pipeline still determines the domain and still
    /// reports a genuinely open match — this is the true positive a blanket
    /// decline would have destroyed in production. The two no-module-set entry
    /// points cannot prove the declaring module does not shadow the name, so
    /// they decline.
    /// </summary>
    [Theory]
    // A real Boolean alias, guarded and covering only `true`.
    [InlineData(
        "type Flag: Boolean\n",
        "import P.Lib { Flag }\n"
        + "pure Pick(f: Flag, n: Integer): Integer {\n"
        + "  return match f {\n    true when n > 0 => 0\n    true => 1\n  };\n}\n")]
    // A real Integer alias, guarded with no wildcard.
    [InlineData(
        "type Cents: Integer\n",
        "import P.Lib { Cents }\n"
        + "pure Pick(c: Cents, n: Integer): Integer {\n"
        + "  return match c {\n    0 when n > 0 => 0\n    1 => 1\n  };\n}\n")]
    public void ThePipelineKeepsThePrimitiveTerminal_AndTheNoModuleSetPathsDeclineIt(
        string libBody, string appBody)
    {
        var (standalone, noModuleSet, pipeline) = Measure(libBody, appBody);

        // Production keeps the true positive…
        Assert.Equal(["TRULIC2097"], pipeline);
        // …and the weaker paths stay a SUBSET: silent, never contradicting.
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    /// <summary>
    /// The silence controls, so the theory above is not satisfied by a rule that
    /// fires on every primitive alias. Both programs are legal and every path
    /// must stay quiet.
    /// </summary>
    [Theory]
    // A real Boolean alias, guarded then covered by both literals.
    [InlineData(
        "type Flag: Boolean\n",
        "import P.Lib { Flag }\n"
        + "pure Pick(f: Flag, n: Integer): Integer {\n"
        + "  return match f {\n    true when n > 0 => 0\n    true => 1\n    false => 2\n  };\n}\n")]
    // A real Integer alias, closed by an unguarded wildcard.
    [InlineData(
        "type Cents: Integer\n",
        "import P.Lib { Cents }\n"
        + "pure Pick(c: Cents, n: Integer): Integer {\n"
        + "  return match c {\n    0 when n > 0 => 0\n    _ => 1\n  };\n}\n")]
    public void ALegalPrimitiveAliasMatch_StaysSilentOnEveryPath(string libBody, string appBody)
    {
        var (standalone, noModuleSet, pipeline) = Measure(libBody, appBody);

        Assert.Empty(pipeline);
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    // ------------------------------------------------------------------
    // Round 24 — THE AXIS ROUND 23 HELD FIXED.
    //
    // Every fixture above shadows with a UNION. The shadowing declaration's
    // KIND is an axis, and at its other value — an alias to a primitive —
    // round 23's fix produced a false negative ON THE PIPELINE, which is worse
    // than the false positive it removed:
    //
    //   shadowing kind   fixture                  standalone  no-allMods  pipeline
    //   union            legal Yes/No cover        (none)      (none)      (none)
    //   alias->Integer   OPEN guarded numeric      (none)      (none)      (none)  <- lost
    //
    // The scoped walk resolved that chain to `Integer` correctly and the caller
    // DISCARDED it, restarting in the consumer's table where `Boolean` is
    // unbound and resolves to the built-in — which round 23's shadowing check
    // then refused. A stronger scope had already answered; the defect was the
    // restart, not the decline.
    // ------------------------------------------------------------------

    private const string ShadowingAliasLib = "type Boolean: Integer\ntype Flag: Boolean\n";
    private const string OpenNumeric =
        "import P.Lib { Flag }\n"
        + "pure Pick(f: Flag, n: Integer): Integer {\n"
        + "  return match f {\n    0 when n > 0 => 0\n    1 => 1\n  };\n}\n";

    /// <summary>
    /// The pipeline must still type a subject whose chain ends at a primitive
    /// through a SHADOWING alias, and refuse the open guarded match. Silence
    /// here lets uncovered values reach the generated non-exhaustive-match throw
    /// — demonstrated by execution in <c>ShadowedAliasTerminalE2ETests</c>.
    /// </summary>
    [Fact]
    public void ThePipeline_KeepsTheTerminal_WhenAShadowingAliasEndsAtAPrimitive()
    {
        var (standalone, noModuleSet, pipeline) = Measure(ShadowingAliasLib, OpenNumeric);

        Assert.Equal(["TRULIC2097"], pipeline);
        // The weaker paths cannot see P.Lib's declarations, so they still
        // decline — the ordering is preserved, not the diagnostic.
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    /// <summary>The over-fire control on the same shadowing chain: closed by an
    /// unguarded wildcard, so every path must stay silent.</summary>
    [Fact]
    public void AClosedMatchThroughAShadowingAlias_StaysSilentOnEveryPath()
    {
        var (standalone, noModuleSet, pipeline) = Measure(
            ShadowingAliasLib,
            "import P.Lib { Flag }\n"
            + "pure Pick(f: Flag, n: Integer): Integer {\n"
            + "  return match f {\n    0 when n > 0 => 0\n    _ => 1\n  };\n}\n");

        Assert.Empty(pipeline);
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    // ------------------------------------------------------------------
    // Round 25 — the terminal predicate read ONE built-in set.
    //
    // `List`/`Map`/`Option`/`Result` live in `BuiltInGenericNames`, a sibling
    // of the primitive set the terminal condition consulted, so the terminal
    // was left null for an alias over a generic container. Round 24 had just
    // removed the retry that used to mask that, so it became a PRODUCTION
    // false negative rather than a harmless omission — measured:
    //
    //   alias over List<Integer>,   OPEN guarded   pipeline (none)  <- lost
    //   alias over Option<Integer>, OPEN guarded   pipeline (none)  <- lost
    //   alias over Integer,         OPEN guarded   pipeline 2097    <- control
    //
    // Fixed by one predicate over every set, not by adding `List` to a
    // condition; the derivation is guarded in `BuiltInNameSetTests`.
    // ------------------------------------------------------------------

    /// <summary>
    /// A chain ending at a GENERIC container is typed exactly like one ending
    /// at a primitive: an open guarded match is refused on the pipeline. Both
    /// containers, so the fix is not "List was special-cased".
    /// </summary>
    [Theory]
    [InlineData(
        "type Values: List<Integer>\n",
        "import P.Lib { Values }\n"
        + "pure Pick(v: Values, n: Integer): Integer {\n"
        + "  return match v {\n    [] when n > 0 => 0\n    [x] => x\n  };\n}\n")]
    [InlineData(
        "type Maybe: Option<Integer>\n",
        "import P.Lib { Maybe }\n"
        + "pure Pick(v: Maybe, n: Integer): Integer {\n"
        + "  return match v {\n    None when n > 0 => 0\n    None => 1\n  };\n}\n")]
    public void ThePipeline_KeepsTheTerminal_WhenAChainEndsAtAGenericContainer(
        string libBody, string appBody)
    {
        var (standalone, noModuleSet, pipeline) = Measure(libBody, appBody);

        Assert.Equal(["TRULIC2097"], pipeline);
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    /// <summary>The over-fire control on the same chain: closed by an unguarded
    /// wildcard, so every path stays silent.</summary>
    [Fact]
    public void AClosedMatchOverAGenericContainerAlias_StaysSilentOnEveryPath()
    {
        var (standalone, noModuleSet, pipeline) = Measure(
            "type Values: List<Integer>\n",
            "import P.Lib { Values }\n"
            + "pure Pick(v: Values, n: Integer): Integer {\n"
            + "  return match v {\n    [] when n > 0 => 0\n    _ => 1\n  };\n}\n");

        Assert.Empty(pipeline);
        Assert.Empty(standalone);
        Assert.Empty(noModuleSet);
    }

    /// <summary>
    /// The owner-level half: <see cref="VariantDomains.BindsTypeName"/> is what
    /// separates "the declaring module means the built-in" from "it means its
    /// own declaration", so both answers are pinned — including through a
    /// selective import, since the filter decides what a module's scope binds.
    /// </summary>
    [Theory]
    [InlineData("union Boolean {\n  Yes\n  No\n}\n", "Boolean", true, "its own declaration")]
    [InlineData("type Flag: Boolean\n", "Boolean", false, "a built-in it merely uses")]
    [InlineData("type Flag: Boolean\n", "Flag", true, "its own alias")]
    public void BindsTypeName_AnswersFromTheModulesOwnDeclarations(
        string body, string name, bool expected, string why)
    {
        var lib = TrulicParser.Parse("module P.Lib\n" + body);
        var lookup = UfcsRewriter.BuildModuleLookup([lib]);

        Assert.True(expected == VariantDomains.BindsTypeName(lib, name, lookup), why);
    }

    /// <summary>An imported name counts as bound — and a selective import that
    /// excludes it does not. Without this the check would call a module's scope
    /// "free" of a name it can plainly see.</summary>
    [Theory]
    [InlineData("import P.Src\n", true)]
    [InlineData("import P.Src { Boolean }\n", true)]
    [InlineData("import P.Src { Other }\n", false)]
    public void BindsTypeName_HonoursImportsAndTheirFilters(string importLine, bool expected)
    {
        var src = TrulicParser.Parse(
            "module P.Src\nunion Boolean {\n  Yes\n  No\n}\nunion Other {\n  A\n  B\n}\n");
        var mid = TrulicParser.Parse("module P.Mid\n" + importLine);
        var lookup = UfcsRewriter.BuildModuleLookup([src, mid]);

        Assert.Equal(expected, VariantDomains.BindsTypeName(mid, "Boolean", lookup));
    }
}
