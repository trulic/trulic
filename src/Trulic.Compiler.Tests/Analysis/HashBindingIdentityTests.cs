using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class HashBindingIdentityTests
{
    [Theory]
    [InlineData("logic")]
    [InlineData("rows")]
    [InlineData("specified")]
    public void UnimportedEvidenceType_DoesNotChangeMutationPolicyLogicOrJudges(string kind)
    {
        var source = File.ReadAllText(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "src/Trulic.Verification/MutationPolicy.trulic"));
        var policy = TrulicParser.Parse(source);
        var unrelated = TrulicParser.Parse("module Unrelated.NewType\nunion Evidence { Added }");
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([policy, unrelated]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        IReadOnlyDictionary<string, ulong> Hash(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules) => kind switch
        {
            "logic" => LogicHasher.ComputeTargetHashes(modules),
            "rows" => LogicHasher.ComputeRowHashes(modules),
            "specified" => LogicHasher.ComputeSpecifiedHashes(modules),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var before = Hash([policy]);
        var after = Hash([policy, unrelated]);
        var population = policy.Declarations.Select(LogicHasher.DeclName).OfType<string>().Distinct().Count();
        Assert.Equal(population, before.Count);
        var changed = before.Keys.Where(target => after[target] != before[target]).OrderBy(target => target, StringComparer.Ordinal).ToArray();
        Assert.True(changed.Length == 0, $"{kind}: {changed.Length} existing declarations changed: {string.Join(", ", changed)}");
        Assert.Equal(before.OrderBy(pair => pair.Key), after.Where(pair => before.ContainsKey(pair.Key)).OrderBy(pair => pair.Key));
    }
    [Theory]
    [InlineData("direct")]
    [InlineData("alias")]
    [InlineData("ufcs")]
    [InlineData("local")]
    [InlineData("literal")]
    [InlineData("field")]
    public void DependencyGraph_FollowsResolvedIdentityAcrossReferenceAndNonReferenceForms(string form)
    {
        var selected = TrulicParser.Parse("module Helpers.Selected pure Compute(n: Integer): Integer verify \"row\" { (1) == 2 } { return n + 1; }");
        var other = TrulicParser.Parse("module Helpers.Unseen pure Compute(n: Integer): Integer verify \"row\" { (1) == 0 } { return n - 1; }");
        var imports = form is "direct" or "ufcs" ? "import Helpers.Selected { Compute }" : form == "alias" ? "import Helpers.Selected as Pick" : "";
        var body = form switch
        {
            "direct" => "pure Use(n: Integer): Integer { return Compute(n); }",
            "alias" => "pure Use(n: Integer): Integer { return Pick.Compute(n); }",
            "ufcs" => "pure Use(n: Integer): Integer { return n.Compute(); }",
            "local" => "pure Use(compute: Integer): Integer { return compute; }",
            "literal" => "pure Use(): String { return \"Compute\"; }",
            "field" => "shape Box { Compute: Integer } pure Use(n: Box): Integer { return n.Compute; }",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var source = TrulicParser.Parse("module Probe.BoundScope\n" + imports + "\n" + body.Replace("pure Use", "private pure Use", StringComparison.Ordinal));
        var modules = new[] { selected, other, source };
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var (_, graph) = LogicHasher.BuildReferenceGraph(modules);
        Assert.Equal(form is "direct" or "alias" or "ufcs" ? new[] { "Helpers.Selected.Compute" }
            : form == "field" ? new[] { "Probe.BoundScope.Box" } : [], graph["Probe.BoundScope.Use"].Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DependencyFolding_RefusesAHashMapWithoutSourceBindingContext()
    {
        var block = TrulicParser.Parse("module Probe.Bound pure Use(): Integer { return 1; }").Declarations.Single();
        Assert.Throws<ArgumentException>(() => LogicHasher.FoldReferencedDependencies(1, block, "Probe.Bound.Use", new Dictionary<string, ulong>()));
    }

    [Fact]
    public void SpecificationUfcsDependency_UsesTheSelectedCalleeInSourceBoundFolding()
    {
        var source = TrulicParser.Parse("module Probe.SpecDependency import Helpers.Selected { Compute } pure Use(n: Integer): Integer verify \"two\" { (2) == 1.Compute() } { return n; }");
        var selected = TrulicParser.Parse("module Helpers.Selected pure Compute(n: Integer): Integer verify \"one\" { (1) == 2 } { return n + 1; }");
        var changed = TrulicParser.Parse("module Helpers.Selected pure Compute(n: Integer): Integer verify \"one\" { (1) == 3 } { return n + 2; }");
        var modules = new[] { selected, source };
        var altered = new[] { changed, source };
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        Assert.Empty(SemanticAnalyzer.Analyze(altered).Diagnostics);
        var assertion = ((Trulic.Compiler.Ast.FunctionDecl)source.Declarations.Single()).VerifyBlocks.Single().Assertions.Single();
        var original = LogicHasher.ComputeTargetHashes(modules);
        var updated = LogicHasher.ComputeTargetHashes(altered);
        Assert.Equal(original["Probe.SpecDependency.Use"], updated["Probe.SpecDependency.Use"]);
        Assert.NotEqual(LogicHasher.FoldReferencedDependencies(1, assertion, "Probe.SpecDependency.Use", original),
            LogicHasher.FoldReferencedDependencies(1, assertion, "Probe.SpecDependency.Use", updated));
        Assert.NotEqual(LogicHasher.ComputeRowHashes(modules)["Probe.SpecDependency.Use"], LogicHasher.ComputeRowHashes(altered)["Probe.SpecDependency.Use"]);
        var analyses = LogicHasher.ReferenceAnalyses(modules);
        Assert.Equal(new[] { "Helpers.Selected.Compute" }, LogicHasher.BoundReferences(assertion,
            analyses.For(analyses.Modules.Single(module => module.Name == source.Name))).Order(StringComparer.Ordinal));
    }

}
