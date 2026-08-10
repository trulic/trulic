using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592 review round 20. Round 19 removed the alias-walk owner's depth cap but
/// did not re-read the walks that had kept their own, so
/// <c>TransitionAnalyzer.ResolveAliasChain</c> — the fallback used by the
/// STANDALONE overloads and by the module overload called without
/// <c>allModules</c> — stayed bounded at 32 while the module pipeline became
/// unbounded.
/// <para>
/// The consequence was not a truncation but a FALSE REFUSAL. Past the bound the
/// chain stopped at an alias, <c>DomainOf</c> returned null, the match was
/// treated as open-domain, and a legal program — a guarded arm followed by
/// unguarded arms covering every variant — took a <b>non-overridable</b>
/// TRULIC2097. Measured at the regressed head:
/// </para>
/// <list type="table">
///   <item><term>2 and 32 hops</term><description>all three paths
///   clean</description></item>
///   <item><term>33 and 40 hops</term><description>standalone
///   <b>TRULIC2097</b>, module-without-module-set <b>TRULIC2097</b>, module
///   pipeline clean</description></item>
/// </list>
/// <para>
/// A false unsuppressable diagnostic on legal code is the failure mode
/// AGENTS.md singles out, and this PR is what introduced the diagnostic. The
/// suite asserts AGREEMENT ACROSS ENTRY POINTS rather than a boundary, because
/// a boundary test would follow whatever bound survives — the mistake round 19
/// already made once.
/// </para>
/// </summary>
public class AliasChainDepthAgreementTests
{
    /// <summary>A LEGAL program behind <paramref name="hops"/> same-module
    /// aliases: one guarded arm, then unguarded arms covering every variant, so
    /// nothing is open and TRULIC2097 must not fire at any depth.</summary>
    private static string Source(int hops)
    {
        var sb = new StringBuilder();
        sb.AppendLine("module P.Deep");
        sb.AppendLine("union Status {");
        sb.AppendLine("  Draft");
        sb.AppendLine("  Active(Level: Integer)");
        sb.AppendLine("}");
        sb.AppendLine("type A0: Status");
        for (var i = 1; i < hops; i++)
            sb.AppendLine($"type A{i}: A{i - 1}");
        sb.AppendLine($"pure Pick(s: A{hops - 1}, n: Integer): Integer {{");
        sb.AppendLine("  return match s {");
        sb.AppendLine("    Draft when n > 0 => 0");
        sb.AppendLine("    Draft => 1");
        sb.AppendLine("    Active(k) => k");
        sb.AppendLine("  };");
        sb.AppendLine("}");
        return sb.ToString();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void EveryEntryPoint_AcceptsALegalMatch_AtAnyChainDepth(int hops)
    {
        var module = TrulicParser.Parse(Source(hops));
        var table = new SymbolTable(module.Name);
        table.Register(module);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        // All three paths that can reach the subject-domain walk. Asserted
        // empty, not "no TRULIC2097": any refusal of a legal program is the
        // defect, whichever code it arrives under.
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(module, table));
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(module, table, [module]));
    }

    // ------------------------------------------------------------------
    // Round 21 — THE AXIS THE FIXTURES ABOVE NEVER VARY.
    //
    // Every chain above lives in ONE module, so no hop ever leaves the
    // consumer's scope and the fallback's scope handling is never exercised.
    // The agreement claim therefore held over a fixture that could not
    // disagree. This half supplies the missing axis: a chain whose base union
    // is in a THIRD module, plus a DIFFERENT union of the same simple name
    // visible to the consumer.
    //
    // That is not a collision `SymbolTable` refuses. `AddImportedTypes` takes
    // only the source module's OWN declarations, so `P.Chain`'s selective
    // `import P.Base { Status }` is not re-exported: the consumer's unfiltered
    // `import P.Chain` brings the alias chain and NOT its base, leaving
    // `Status` free for an unrelated module with no TRULIC2003/2082 to report.
    // Both tables are asserted clean below so that stays a fact, not a belief.
    //
    // Measured before the fix, at 2, 32, 33 AND 64 hops — the divergence never
    // depended on chain length, so round 20's cap removal neither caused nor
    // unmasked it:
    //
    //   base union wider    standalone (none) | no-allModules (none) | pipeline TRULIC2097
    //   consumer's wider    standalone 2097   | no-allModules 2097   | pipeline (none)
    //
    // The second row is the serious one: a false, NON-OVERRIDABLE refusal of a
    // legal program, from the diagnostic this PR adds.
    // ------------------------------------------------------------------

    /// <summary>A four-module set: the real union, a chain that renames it
    /// through <paramref name="hops"/> aliases, an unrelated same-named union,
    /// and a consumer that can see the chain and the unrelated union but never
    /// the real base. <paramref name="baseIsWider"/> chooses which of the two
    /// unions carries the extra variant the arms do not cover.</summary>
    private static (ModuleDecl App, SymbolTable Table, IReadOnlyList<ModuleDecl> All) SameNamedUnionSet(
        int hops, bool baseIsWider)
    {
        static string Union(string module, bool wide) =>
            $"module {module}\nunion Status {{\n  Draft\n  Active(Level: Integer)\n"
            + (wide ? "  Archived\n" : "") + "}\n";

        var chain = new StringBuilder();
        chain.AppendLine("module P.Chain");
        chain.AppendLine("import P.Base { Status }");
        chain.AppendLine("type A0: Status");
        for (var i = 1; i < hops; i++)
            chain.AppendLine($"type A{i}: A{i - 1}");

        var app = new StringBuilder();
        app.AppendLine("module P.App");
        app.AppendLine("import P.Chain");
        app.AppendLine("import P.Other { Status }");
        app.AppendLine($"pure Pick(s: A{hops - 1}, n: Integer): Integer {{");
        app.AppendLine("  return match s {");
        app.AppendLine("    Draft when n > 0 => 0");
        app.AppendLine("    Draft => 1");
        app.AppendLine("    Active(k) => k");
        app.AppendLine("  };");
        app.AppendLine("}");

        var baseM = TrulicParser.Parse(Union("P.Base", baseIsWider));
        var otherM = TrulicParser.Parse(Union("P.Other", !baseIsWider));
        var chainM = TrulicParser.Parse(chain.ToString());
        var appM = TrulicParser.Parse(app.ToString());

        var baseT = new SymbolTable(baseM.Name); baseT.Register(baseM);
        var otherT = new SymbolTable(otherM.Name); otherT.Register(otherM);
        var chainT = new SymbolTable(chainM.Name); chainT.Register(chainM);
        foreach (var import in chainM.Imports)
            chainT.ImportFrom(baseT, import);
        var appT = new SymbolTable(appM.Name); appT.Register(appM);
        foreach (var import in appM.Imports)
            appT.ImportFrom(import.ModulePath == "P.Chain" ? chainT : otherT, import);

        // The premise, asserted rather than assumed: this really is a legal
        // module set, and the consumer really does bind `Status` to the union
        // the chain does NOT rename. If either stopped holding, every row below
        // would pass for the wrong reason.
        Assert.Empty(chainT.Diagnostics);
        Assert.Empty(appT.Diagnostics);
        Assert.Equal("P.Other", appT.ResolveType("Status", includeErrorTypes: true)?.ModuleName);

        return (appM, appT, [baseM, otherM, chainM, appM]);
    }

    private static string[] Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// The direction that must hold ABSOLUTELY: no entry point may refuse a
    /// program the module pipeline — the path with the most information, and
    /// the only one production calls — accepts. Here the consumer's same-named
    /// union carries a variant the real one does not, and reading the chain in
    /// the consumer's table refused a legal match under a non-overridable code.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void NoEntryPoint_RefusesALegalMatch_WhenAConsumerUnionSharesTheBasesName(int hops)
    {
        var (module, table, all) = SameNamedUnionSet(hops, baseIsWider: false);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(module, table, all)));
        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)));
        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(module, table)));
    }

    /// <summary>
    /// The other direction, and the honest statement of what the fallback can
    /// promise. Holding one symbol table, it cannot reach a base union the
    /// consumer never imported, so it DECLINES — it does not answer from a
    /// same-named union that happens to be in reach. The pipeline, which can
    /// follow the chain into <c>P.Chain</c>'s scope, reports the real defect.
    /// <para>
    /// So the entry points are not equal in POWER; they are ordered. The claim
    /// asserted here — and the one worth having — is that the weaker paths
    /// never CONTRADICT the pipeline: what they report is a subset of what it
    /// reports. Before the fix this failed in both directions at once, reporting
    /// a code the pipeline did not and missing the one it did.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void TheFallbackDeclines_RatherThanAnsweringFromASameNamedUnion(int hops)
    {
        var (module, table, all) = SameNamedUnionSet(hops, baseIsWider: true);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        // The pipeline follows the chain into P.Chain and finds `Archived` open
        // under a guarded arm.
        Assert.Equal(["TRULIC2097"], Codes(TransitionAnalyzer.CheckMatchExhaustiveness(module, table, all)));

        // The fallback cannot get there, so it says nothing — rather than
        // reading P.Other's `Status` and calling the match closed on a union
        // the subject has nothing to do with.
        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)));
        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(module, table)));
    }

    /// <summary>
    /// The fallback must not have been fixed by making it decline on
    /// EVERYTHING. When the consumer can see the base union itself — the entry
    /// its own table binds was declared in the very module the chain continues
    /// in — the foreign hop is answerable, and the fallback still agrees with
    /// the pipeline exactly.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(33)]
    public void TheFallbackStillFollowsAChain_WhenItsTableBindsTheDeclaringModulesOwnEntry(int hops)
    {
        var chain = new StringBuilder();
        chain.AppendLine("module P.Lib");
        chain.AppendLine("union Status {");
        chain.AppendLine("  Draft");
        chain.AppendLine("  Active(Level: Integer)");
        chain.AppendLine("  Archived");
        chain.AppendLine("}");
        chain.AppendLine("type A0: Status");
        for (var i = 1; i < hops; i++)
            chain.AppendLine($"type A{i}: A{i - 1}");

        var app = new StringBuilder();
        app.AppendLine("module P.User");
        app.AppendLine("import P.Lib");
        app.AppendLine($"pure Pick(s: A{hops - 1}, n: Integer): Integer {{");
        app.AppendLine("  return match s {");
        app.AppendLine("    Draft when n > 0 => 0");
        app.AppendLine("    Draft => 1");
        app.AppendLine("    Active(k) => k");
        app.AppendLine("  };");
        app.AppendLine("}");

        var libM = TrulicParser.Parse(chain.ToString());
        var appM = TrulicParser.Parse(app.ToString());
        var libT = new SymbolTable(libM.Name); libT.Register(libM);
        var appT = new SymbolTable(appM.Name); appT.Register(appM);
        foreach (var import in appM.Imports)
            appT.ImportFrom(libT, import);
        Assert.Empty(appT.Diagnostics);
        var func = appM.Declarations.OfType<FunctionDecl>().Single();

        // `Archived` is open under a guarded arm, and EVERY path must say so —
        // the fallback included, because here it can positively determine the
        // domain.
        Assert.Equal(["TRULIC2097"], Codes(TransitionAnalyzer.CheckMatchExhaustiveness(appM, appT, [libM, appM])));
        Assert.Equal(["TRULIC2097"], Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, appT)));
        Assert.Equal(["TRULIC2097"], Codes(TransitionAnalyzer.CheckMatchExhaustiveness(appM, appT)));
    }
}
