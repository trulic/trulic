using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A compile types each module once (#1241): an analysis built from the same
/// inputs as one already typed reads that table, and an analysis built from
/// other inputs types its own.
/// </summary>
public class TypedTablesTests
{
    private static ModuleDecl Parse(string name, string body = "") =>
        TrulicParser.Parse($$"""
            module {{name}}

            pure Twice(n: Integer): Integer
              verify "two" { (1) == 2 }
            {
              return n * 2;
            }
            {{body}}
            """);

    [Fact]
    public void TwoAnalysesOfOneModuleOverOneSet_ShareOneTable()
    {
        var module = Parse("Test.Once");
        var other = Parse("Test.Other");
        IReadOnlyList<ModuleDecl> set = [module, other];

        var first = ModuleAnalysis.Build(module, set).Typed;
        var second = ModuleAnalysis.Build(module, [module, other]).Typed;

        Assert.Same(first, second);
    }

    [Fact]
    public void TheSameHandlingForms_ReadFromTwoRewrites_ShareOneTable()
    {
        var module = Parse("Test.Forms");
        var first = ModuleAnalysis.Build(module, [module]);
        first.HandlingForms = Forms();
        var second = ModuleAnalysis.Build(module, [module]);
        second.HandlingForms = Forms();

        Assert.Same(first.Typed, second.Typed);
    }

    private static Dictionary<SourceLocation, RejectionHandling> Forms() => new()
    {
        [new SourceLocation(1, 1)] = new(TypeRef.Simple("Integer"), TypeRef.Simple("Problem"), null, ["Broken"]),
    };

    [Fact]
    public void AnalysesBuiltFromOtherInputs_EachTypeTheirOwn()
    {
        var module = Parse("Test.Apart");
        var other = Parse("Test.Other");
        var baseline = ModuleAnalysis.Build(module, [module, other]).Typed;

        // Another set, the same set in another order, the lower tier, and
        // handling forms: each is another key.
        Assert.NotSame(baseline, ModuleAnalysis.Build(module, [module]).Typed);
        Assert.NotSame(baseline, ModuleAnalysis.Build(module, [other, module]).Typed);
        Assert.NotSame(baseline, ModuleAnalysis.BuildWithoutCallReturnTypes(module, [module, other]).Typed);
        var withForms = ModuleAnalysis.Build(module, [module, other]);
        withForms.HandlingForms = Forms();
        Assert.NotSame(baseline, withForms.Typed);

        // A rewrite that marked no form is not the source as written: the
        // pass reads a tree with no forms known as unmarked.
        var noForms = ModuleAnalysis.Build(module, [module, other]);
        noForms.HandlingForms = new Dictionary<SourceLocation, RejectionHandling>();
        Assert.NotSame(baseline, noForms.Typed);

        // A rewrite or an edit is a new module, so a new key.
        var edited = Parse("Test.Apart");
        Assert.NotSame(baseline, ModuleAnalysis.Build(edited, [edited, other]).Typed);
    }

    /// <summary>A table typed while another table answers (a typing pass
    /// or a reader's question is open on the thread) is typed in that scope,
    /// so it is not kept for the analyses that come after.</summary>
    [Fact]
    public void ATableTypedWhileAnotherAnswers_IsNotShared()
    {
        var module = Parse("Test.Scoped");
        TypedModule inScope;
        using (ExpressionTypes.KnownTypes(_ => null))
            inScope = ModuleAnalysis.Build(module, [module]).Typed;

        var after = ModuleAnalysis.Build(module, [module]).Typed;

        Assert.NotSame(inScope, after);
        Assert.Same(after, ModuleAnalysis.Build(module, [module]).Typed);
    }

    [Fact]
    public void AModuleKeepsItsLastKeys_AndTypesAgainPastThem()
    {
        var module = Parse("Test.Bounded");
        var sets = Enumerable.Range(0, TypedTables.PerModule + 1)
            .Select(i => (IReadOnlyList<ModuleDecl>)[module, Parse($"Test.Other{i}")])
            .ToList();
        var tables = sets.Select(set => ModuleAnalysis.Build(module, set).Typed).ToList();

        // The newest keys are kept; the oldest went when the last one came.
        Assert.Same(tables[^1], ModuleAnalysis.Build(module, sets[^1]).Typed);
        Assert.Same(tables[1], ModuleAnalysis.Build(module, sets[1]).Typed);
        Assert.NotSame(tables[0], ModuleAnalysis.Build(module, sets[0]).Typed);
    }

    /// <summary>
    /// The pass binds the types it builds in the analysis it runs on (here
    /// the entry of a map, which no declaration spells), and a reader binds a
    /// type the table gives back by that reference: an analysis that takes
    /// the table binds them too, so the arm's binder is in scope.
    /// </summary>
    [Fact]
    public void AnAnalysisThatTakesATable_BindsTheTypesItsPassBuilt()
    {
        var module = TrulicParser.Parse("""
            module Test.EntrySome

            pure Use(m: Map<String, Integer>): String {
              return match m.min(kv => kv.Value) {
                Some(e) => e.Key
                None => ""
              };
            }
            """);
        var typing = ModuleAnalysis.Build(module, [module]);
        var reading = ModuleAnalysis.Build(module, [module]);
        Assert.Same(typing.Typed, reading.Typed);

        var bound = ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => BoundSites.Collect(root, reading, node => node is IdentifierExpr { Name: "e" }))
            .Select(site => site.BoundTypes.TryGetValue("e", out var type) ? type.Type.Format() : null)
            .ToList();

        Assert.Equal(["Entry<String, Integer>"], bound);
    }

    [Fact]
    public void ASharedTable_AnswersAsATableOfItsOwnWould()
    {
        var module = Parse("Test.Answers");
        var first = ModuleAnalysis.Build(module, [module]).Typed;
        var shared = ModuleAnalysis.Build(module, [module]).Typed;
        var ret = module.Declarations.OfType<FunctionDecl>().Single().Body!
            .Statements.OfType<ReturnStatement>().Single().Value;

        Assert.Same(first, shared);
        Assert.Equal("Integer", shared.TypeOf(ret)!.Type.Format());
    }
}
