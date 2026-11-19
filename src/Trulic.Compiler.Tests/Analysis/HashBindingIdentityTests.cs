using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class HashBindingIdentityTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DocumentationOrigin_DoesNotChangeRecordOrSemanticEquality(bool accessible, bool contested)
    {
        var module = TrulicParser.Parse("module Origin.Library\nshape Item { V: Integer }");
        var baseline = new BoundType(TypeRef.Simple("Item"), new BoundTypeIdentity.Declared(module.Name, "Item"), []);
        var annotated = BoundTypeOrigins.Record(new BoundType(baseline.Type, baseline.Identity, baseline.TypeArguments),
            new VariantDomains.TypeOwnership(module, accessible, contested));
        Assert.Equal(accessible && !contested, BoundTypeOrigins.IsVisible(annotated));
        Assert.False(BoundTypeOrigins.IsVisible(baseline));
        Assert.Equal(baseline, annotated);
        Assert.Equal(baseline.GetHashCode(), annotated.GetHashCode());
        Assert.True(ModuleAnalysis.SameType(baseline, annotated));
        Assert.Equal(baseline.ToString(), annotated.ToString());
        var print = typeof(BoundType).GetMethod("PrintMembers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        string Members(BoundType type)
        {
            var text = new System.Text.StringBuilder();
            Assert.Equal(true, print.Invoke(type, [text]));
            return text.ToString();
        }
        Assert.Equal(Members(baseline), Members(annotated));
        var (type, identity, arguments) = annotated;
        Assert.Same(baseline.Type, type);
        Assert.Same(baseline.Identity, identity);
        Assert.Same(baseline.TypeArguments, arguments);
        Assert.Equal(BoundTypeOrigins.IsVisible(annotated), BoundTypeOrigins.IsVisible(annotated with { }));
        Assert.Throws<ArgumentException>(() => BoundTypeOrigins.Record(annotated, new(module, true, false)));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    public void DocumentationOrigin_NarrowingPreservesTheRoute(bool accessible, bool contested, bool typeCase)
    {
        var module = TrulicParser.Parse("module Origin.Library\nshape Item { V: Integer }\nunion Choice(Item) { Full(Value: Item) }");
        var owner = ModuleAnalysis.Build(module);
        var original = owner.BindType(TypeRef.Simple("Choice"))!;
        var recovered = BoundTypeOrigins.Record(new BoundType(original.Type, original.Identity, original.TypeArguments),
            new(module, accessible, contested));
        var narrowed = owner.CaseTypeOf(recovered, typeCase ? "Item" : "Full", owner.VariantInjectionScope())!;
        Assert.Equal(accessible && !contested, BoundTypeOrigins.IsVisible(narrowed));
        if (!typeCase)
        {
            Assert.Equal(accessible && !contested, BoundTypeOrigins.IsVisible(owner.UnionOfCase(narrowed)!));
            Assert.Equal(accessible && !contested, BoundTypeOrigins.IsVisible(owner.MemberTypeOf(narrowed, "Value")!));
        }
        Assert.True(ModuleAnalysis.SameType(original, recovered));
        Assert.True(BoundTypeOrigins.IsVisible(original));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DocumentationOrigin_DerivedTypeArgumentsKeepTheirRoute(bool accessible, bool contested)
    {
        var module = TrulicParser.Parse("module Origin.Library\nshape Item { V: Integer }\nunion Choice(List<Item>) { Empty }");
        var owner = ModuleAnalysis.Build(module);
        var original = owner.BindType(TypeRef.Simple("Choice"))!;
        var recovered = BoundTypeOrigins.Record(new BoundType(original.Type, original.Identity, original.TypeArguments),
            new(module, accessible, contested));
        var narrowed = owner.CaseTypeOf(recovered, "List<Item>", owner.VariantInjectionScope())!;
        Assert.IsType<BoundTypeIdentity.BuiltIn>(narrowed.Identity);
        Assert.False(BoundTypeOrigins.IsVisible(narrowed));
        Assert.Equal(accessible && !contested, BoundTypeOrigins.IsVisible(narrowed.TypeArguments.Single()));
        var clean = owner.CaseTypeOf(original, "List<Item>", owner.VariantInjectionScope())!;
        Assert.True(ModuleAnalysis.SameType(clean, narrowed));
        Assert.Equal(clean.ToString(), narrowed.ToString());
    }

    [Theory]
    [InlineData(false, "bare")]
    [InlineData(false, "construction")]
    [InlineData(false, "pattern")]
    [InlineData(true, "bare")]
    [InlineData(true, "construction")]
    [InlineData(true, "pattern")]
    public void DocumentationOrigin_QualifiedRoutesKeepTheCallersAccess(bool hidden, string route)
    {
        var modules = new[] {
            $"module Origin.Library\n{(hidden ? "private " : "")}union Choice {{ Full }}",
            "module Origin.Use\nimport Origin.Library as L"
        }.Select(TrulicParser.Parse).ToList();
        var owner = ModuleAnalysis.Build(modules[1], modules);
        var bound = route switch
        {
            "bare" => owner.BindType(TypeRef.Simple("Choice")),
            "construction" => owner.ConstructType(TypeRef.Simple("L.Choice")),
            _ => owner.BindPatternQualifier(new QualifiedIdentifierExpr(["L", "Choice", "Full"], new(0, 0))),
        };
        Assert.NotNull(bound);
        Assert.Equal(new BoundTypeIdentity.Declared("Origin.Library", "Choice"), bound.Identity);
        Assert.Equal(!hidden, BoundTypeOrigins.IsVisible(bound));
    }

    [Fact]
    public void DocumentationOrigin_SharedDependenciesAreVisitedOnce()
    {
        const int depth = 20;
        var module = TrulicParser.Parse("module Origin.Library\nshape Item { V: Integer }");
        var type = BoundTypeOrigins.Record(new BoundType(TypeRef.Simple("Item"), new BoundTypeIdentity.Declared(module.Name, "Item"), []),
            new(module, true, false));
        for (var i = 0; i < depth; i++) type = BoundTypeOrigins.Through(type, type);
        Assert.True(BoundTypeOrigins.IsVisible(type, out var visited));
        Assert.Equal(depth + 1, visited);
    }

    [Fact]
    public void DocumentationOrigin_CachedTypesAreAddOnly_AndBuiltInsRemainUnannotated()
    {
        var module = TrulicParser.Parse("module Origin.Library\nshape Item { V: Integer }\nprivate pure Read(item: Item): Integer { return item.V; }");
        var owner = ModuleAnalysis.Build(module);
        var written = ((FunctionDecl)module.Declarations[1]).Params[0].Type;
        var cached = owner.BindType(written)!;
        Assert.Same(cached, owner.BindType(written));
        Assert.Throws<ArgumentException>(() => BoundTypeOrigins.Record(cached, new(module, false, true)));
        var moved = owner.Relocate(cached, new SourceLocation(0, 0));
        Assert.True(BoundTypeOrigins.IsVisible(moved));
        var table = owner.Typed;
        var adopted = ModuleAnalysis.Build(module);
        Assert.Same(table, adopted.Typed);
        Assert.True(BoundTypeOrigins.IsVisible(adopted.BindType(written)!));
        var builtIn = owner.BuiltInType("Integer", new SourceLocation(0, 0));
        Assert.Same(builtIn, BoundTypeOrigins.Record(builtIn, new(module, true, false)));
        Assert.Same(builtIn, BoundTypeOrigins.Record(builtIn, new(module, false, true)));
        Assert.False(BoundTypeOrigins.IsVisible(builtIn));
        Assert.False(BoundTypeOrigins.IsVisible(builtIn with { }));
        var missing = new BoundType(cached.Type, cached.Identity, cached.TypeArguments);
        Assert.False(BoundTypeOrigins.IsVisible(missing));
        Assert.False(BoundTypeOrigins.IsVisible(owner.Relocate(missing, new SourceLocation(0, 0))));
        Assert.False(BoundTypeOrigins.IsVisible(BoundTypeOrigins.Through(cached, missing)));
        Assert.True(BoundTypeOrigins.IsVisible(cached));
    }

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
