using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>ImportBindings</c> answers "what does the spelling <c>prefix.member</c>
/// name here" for the code-gen path, which has no <see cref="SymbolTable"/>.
/// That makes it a SECOND model of the import-binding rules, and a second model
/// maintained beside an owner is a model that drifts — which is exactly what
/// happened: round 3 poisoned at <c>(prefix)</c> while the table binds at
/// <c>(prefix, member)</c>, so two disjoint selective imports under one alias
/// made a legal pattern un-lowerable while the table resolved it fine. No test
/// caught it, because the table's own suite never asks the registry anything.
/// <para>
/// This file is that missing oracle: every fixture is fed to BOTH, and the two
/// must agree. It is deliberately written as one parameterised comparison
/// rather than hand-written expectations per case, so a future divergence shows
/// up as a disagreement instead of as two independently-plausible answers.
/// </para>
/// </summary>
public class ImportBindingsAgreementTests
{
    /// <summary>
    /// Builds the consuming module's symbol table exactly as
    /// <c>SemanticAnalyzer</c> does — register own declarations, then import —
    /// alongside the registry built from the same modules.
    /// </summary>
    private static (SymbolTable Table, ImportBindings Bindings, ModuleDecl Consumer) Build(
        params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var consumer = modules[^1];

        var tables = new Dictionary<string, SymbolTable>(StringComparer.Ordinal);
        foreach (var m in modules)
        {
            var t = new SymbolTable(m.Name);
            t.Register(m);
            tables[m.Name] = t;
        }

        var consumerTable = tables[consumer.Name];
        foreach (var import in consumer.Imports)
        {
            if (tables.TryGetValue(import.ModulePath, out var source))
                consumerTable.ImportFrom(source, import);
        }

        return (
            consumerTable,
            ImportBindings.For(consumer, UfcsRewriter.BuildModuleLookup(modules)),
            consumer);
    }

    /// <summary>
    /// The agreement: for a qualified spelling, the table resolves it to a type
    /// entry iff the registry binds it — and when both answer, they name the
    /// SAME declaring module.
    /// </summary>
    private static void AssertAgree(SymbolTable table, ImportBindings bindings, string spelling)
    {
        var split = spelling.LastIndexOf('.');
        var prefix = spelling.Substring(0, split);
        var member = spelling.Substring(split + 1);

        var fromTable = table.ResolveType(spelling, includeErrorTypes: true);
        var fromBindings = bindings.Bind(prefix, member);

        Assert.True(
            (fromTable is not null) == (fromBindings is not null),
            $"Disagreement on '{spelling}': SymbolTable "
            + $"{(fromTable is null ? "does NOT resolve" : "resolves")} it, ImportBindings "
            + $"{(fromBindings is null ? "does NOT bind" : "binds")} it.");

        if (fromTable is not null && fromBindings is not null)
        {
            Assert.True(
                string.Equals(fromTable.ModuleName, fromBindings, StringComparison.Ordinal),
                $"Disagreement on '{spelling}': SymbolTable says it is declared in "
                + $"'{fromTable.ModuleName}', ImportBindings says '{fromBindings}'.");
        }
    }

    private const string QcShared = """
        module Qc.Shared
        union Status {
          Draft
        }
        shape Holder {
          V: Status
        }
        """;

    private const string QdShared = """
        module Qd.Shared
        union Thing {
          One
        }
        """;

    /// <summary>
    /// The case that exposed the granularity error, taken from
    /// <c>SymbolTableContestedNamesTests.SharedAliasWithDisjointTypes_ContestsNoQualifiedTypeName</c>:
    /// one alias, two modules, DISJOINT members. Nothing is contested and both
    /// qualified spellings resolve.
    /// </summary>
    [Theory]
    [InlineData("Shared.Holder")]
    [InlineData("Shared.Status")]
    [InlineData("Shared.Thing")]
    public void ImplicitSharedAlias_DisjointMembers_Agree(string spelling)
    {
        var (table, bindings, _) = Build(QcShared, QdShared, """
            module P.C
            import Qc.Shared
            import Qd.Shared
            """);

        Assert.Empty(table.ContestedTypeNames);
        AssertAgree(table, bindings, spelling);
    }

    [Theory]
    [InlineData("Shared.Status")]
    [InlineData("Shared.Thing")]
    public void ExplicitSharedAlias_DisjointSelectiveImports_Agree(string spelling)
    {
        var (table, bindings, _) = Build(QcShared, QdShared, """
            module P.C
            import Qc.Shared as Shared { Status }
            import Qd.Shared as Shared { Thing }
            """);

        AssertAgree(table, bindings, spelling);
    }

    [Fact]
    public void SameMemberFromTwoModules_UnderOneAlias_IsPoisoned_DELIBERATELY_STRICTER()
    {
        // The must-poison twin: the SAME member from two modules under one
        // alias is genuinely ambiguous.
        //
        // A DOCUMENTED DIFFERENCE, not a drift. The table registers the first
        // binding and refuses the second, so `ResolveType` still answers
        // first-wins; the registry declines instead. That is the #624
        // rounds-12-16 rule — "taking the first would state an ownership claim
        // that was never determined" — and it costs nothing, because such a
        // program already carries TRULIC2082 and never reaches codegen. Pinned
        // here so the asymmetry is a decision on the record rather than an
        // accident nobody notices.
        var (table, bindings, _) = Build(QcShared, """
            module Qd.Shared
            union Status {
              One
            }
            """, """
            module P.C
            import Qc.Shared as Shared { Status }
            import Qd.Shared as Shared { Status }
            """);

        Assert.Null(bindings.Bind("Shared", "Status"));
        Assert.NotNull(table.ResolveType("Shared.Status"));
    }

    [Theory]
    // A member the selective import does not admit.
    [InlineData("Qc.Shared.Holder")]
    // The implicit alias of a plain import.
    [InlineData("Shared.Status")]
    public void SelectiveImport_AdmitsOnlyItsListedMembers(string spelling)
    {
        var (table, bindings, _) = Build(QcShared, """
            module P.C
            import Qc.Shared { Status }
            """);

        AssertAgree(table, bindings, spelling);
    }

    [Theory]
    [InlineData("L.Status")]
    [InlineData("L.Holder")]
    public void ExplicitAlias_Spells_AndAgrees(string spelling)
    {
        var (table, bindings, _) = Build(QcShared, """
            module P.C
            import Qc.Shared as L
            """);

        AssertAgree(table, bindings, spelling);
    }

    [Theory]
    // Every spelling of one import, with an alias written and without. The
    // table and the registry read the SAME list (`ImportBindings.QualifiersOf`),
    // so the module-path spelling this test once recorded as a difference is a
    // difference no longer (#714 review).
    [InlineData("import Qc.Shared as L", "L.Status")]
    [InlineData("import Qc.Shared as L", "Shared.Status")]
    [InlineData("import Qc.Shared as L", "Qc.Shared.Status")]
    [InlineData("import Qc.Shared", "Shared.Status")]
    [InlineData("import Qc.Shared", "Qc.Shared.Status")]
    public void EverySpellingOfAnImport_Resolves_AndAgrees(string importLine, string spelling)
    {
        var (table, bindings, _) = Build(QcShared, $"""
            module P.C
            {importLine}
            """);

        AssertAgree(table, bindings, spelling);
        Assert.NotNull(table.ResolveType(spelling));
    }

    /// <summary>
    /// The qualifier list is this accessor's whole contract, and no sweep over
    /// committed modules can hold it: a spelling the accessor stops admitting
    /// leaves the swept set instead of failing anything, and one it starts
    /// admitting is written by no module. So the expected side is read off the
    /// <c>import</c> LINE — the three spellings
    /// <c>docs/language-reference.md</c> §"Qualified names" lists, and nothing
    /// else — with the parser the only thing between the two sides.
    /// <para>
    /// EXACTNESS is the half that is only here. The sibling above asserts each
    /// documented spelling resolves, so a dropped qualifier reddens it; an
    /// ADDED one reddens nothing else in the suite, and admitting a qualifier
    /// the author never wrote re-roots a spelling onto a module the module
    /// cannot legally see.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("import Qc.Shared")]
    [InlineData("import Qc.Shared { Status }")]
    [InlineData("import Qc.Shared as L")]
    [InlineData("import Qc.Shared as L { Status }")]
    // The alias repeats the path's last segment: two spellings, not three.
    [InlineData("import Qc.Shared as Shared")]
    // A single-segment path collapses the last segment onto the whole path.
    [InlineData("import Shared")]
    [InlineData("import A.B.C.D as Q")]
    public void QualifiersOf_ReturnsExactlyWhatTheImportLineSpells(string importLine)
    {
        var import = Assert.Single(TrulicParser.Parse($"""
            module P.C
            {importLine}
            """).Imports);

        var head = importLine.Substring("import ".Length);
        var brace = head.IndexOf('{', StringComparison.Ordinal);
        if (brace >= 0)
            head = head.Substring(0, brace);
        head = head.Trim();

        string? alias = null;
        var asAt = head.IndexOf(" as ", StringComparison.Ordinal);
        if (asAt >= 0)
        {
            alias = head.Substring(asAt + " as ".Length).Trim();
            head = head.Substring(0, asAt).Trim();
        }

        var spelled = new List<string>();
        foreach (var spelling in new[] { alias, head.Substring(head.LastIndexOf('.') + 1), head })
            if (!string.IsNullOrEmpty(spelling)
                && !spelled.Contains(spelling!, StringComparer.Ordinal))
            {
                spelled.Add(spelling!);
            }

        Assert.Equal(spelled, ImportBindings.QualifiersOf(import));
    }

    [Fact]
    public void TheModulePathSpelling_IsStillBoundedByVisibility()
    {
        // Widening the spellings is permissive about SYNTAX, never about
        // VISIBILITY: a member the import hides is bound through none of them.
        var (table, filtered, _) = Build(QcShared, """
            module P.C
            import Qc.Shared { Status }
            """);

        Assert.Null(filtered.Bind("Qc.Shared", "Holder"));
        Assert.Null(table.ResolveType("Qc.Shared.Holder"));
    }

    [Fact]
    public void UnimportedModulePath_BindsNothing()
    {
        var (_, bindings, _) = Build(QcShared, QdShared, """
            module P.C
            import Qc.Shared
            """);

        Assert.Null(bindings.Bind("Qd.Shared", "Thing"));
    }

    // -----------------------------------------------------------------------
    // The registry's own contract, where it has no SymbolTable counterpart:
    // the module's OWN declarations, spellable by its own name.
    // -----------------------------------------------------------------------

    [Fact]
    public void OwnModuleName_BindsItsOwnDeclarations_AndNotAnImportsUnlistedOnes()
    {
        var (table, bindings, consumer) = Build(QcShared, """
            module P.C
            import Qc.Shared { Status }
            union Local {
              Only
            }
            """);

        Assert.Equal("P.C", bindings.Bind(consumer.Name, "Local"));
        Assert.Null(bindings.Bind(consumer.Name, "Status"));

        // The ASYMMETRY half, which this test asserted only on the registry
        // until #592 review round 14. `Register` binds bare names, so the
        // module's own name is not a qualified spelling the table resolves —
        // and `VariantDomains`'s doc cites this test as the evidence for that.
        // Without this line a change making `Register` bind `P.C.Local` would
        // leave the test green and the cited claim false, which is the sibling
        // module-path test's shape one construct over.
        Assert.Null(table.ResolveType(consumer.Name + ".Local", includeErrorTypes: true));
    }

    [Fact]
    public void PrefixNames_AcceptsOnlyTheDeclaringModule()
    {
        var (_, bindings, _) = Build(QcShared, """
            module P.C
            import Qc.Shared
            union Status {
              Mine
            }
            """);

        // An unqualified pattern carries no claim.
        Assert.True(bindings.PrefixNames(null, "Status", "P.C"));
        // The prefix must name the module that DECLARED the owner. `Status` is
        // declared in both, so each prefix answers for its own.
        Assert.True(bindings.PrefixNames("P.C", "Status", "P.C"));
        Assert.False(bindings.PrefixNames("P.C", "Status", "Qc.Shared"));
        Assert.True(bindings.PrefixNames("Qc.Shared", "Status", "Qc.Shared"));
        Assert.False(bindings.PrefixNames("Qc.Shared", "Status", "P.C"));
        // An unknown origin cannot be confirmed against any prefix.
        Assert.False(bindings.PrefixNames("P.C", "Status", null));
    }
}
