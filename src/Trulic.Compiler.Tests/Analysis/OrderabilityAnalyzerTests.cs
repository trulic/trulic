using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class OrderabilityAnalyzerTests
{
    private static List<Diagnostic> Analyze(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return modules.SelectMany(module => OrderabilityAnalyzer.Analyze(
            module, ModuleAnalysis.Build(module, modules))).ToList();
    }

    [Fact]
    public void EveryDeclaredMapPosition_IsChecked()
    {
        var diagnostics = Analyze("""
            module Test.Positions

            type Alias: Map<List<Integer>, Integer>
            trait Contract { Value: Map<Option<Integer>, Integer> }
            shape Shape { Value: Map<Map<String, Integer>, Integer> }
            entity Entity { Id: Integer, Value: Map<Result<Integer, String>, Integer> }
            union Union { Has(Value: Map<List<Integer>, Integer>) }
            error Fault { Has(Value: Map<Option<Integer>, Integer>) }
            tag Mark {
              Value: Map<Map<String, Integer>, Integer>
            }
            pure F(value: Map<List<Integer>, Integer>): Map<Option<Integer>, Integer>
            { return Map<Option<Integer>, Integer> { }; }
            """).Where(d => d.Code == DiagnosticCodes.UnorderableKey).ToList();

        Assert.Equal(10, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.True(diagnostic.Location.Line > 0));
    }

    [Fact]
    public void NestedImportedGeneric_ReportsTheLeafBlameChain()
    {
        var diagnostics = Analyze(
            """
            module Test.Library
            shape Box<T> { Value: T }
            """,
            """
            module Test.App
            import Test.Library { Box }
            pure F(value: Map<Box<List<Integer>>, Integer>): Integer { return value.length; }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
        Assert.Contains("field `Value`", diagnostic.Message);
        Assert.Contains("List<Integer>", diagnostic.Message);
        Assert.Contains("`List` is not orderable", diagnostic.Message);
    }

    [Fact]
    public void BareGenericMapKey_IsRefusedWithoutInventingAConstraint()
    {
        var diagnostics = Analyze("""
            module Test.Generic
            shape Holder<T> { Values: Map<T, Integer> }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
        Assert.Contains("type parameter `T` has no ordering constraint", diagnostic.Message);
    }

    [Theory]
    [InlineData("Value: T, Next: Nest<List<T>>")]
    [InlineData("Next: Nest<List<T>>, Value: T")]
    public void RecursiveGenericInstantiation_DoesNotHideAChangedUnsupportedArgument(
        string fields)
    {
        var diagnostics = Analyze($$"""
            module Test.Recursive
            union Nest<T> {
              End
              More({{fields}})
            }
            pure F(value: Map<Nest<Integer>, Integer>): Integer { return value.length; }
            """);

        var diagnostic = Assert.Single(diagnostics,
            d => d.Code == DiagnosticCodes.UnorderableKey);
        Assert.Contains("List<Integer>", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("`List` is not orderable", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PhantomRecursiveGenericGrowth_TerminatesWithoutInspectingUnusedArguments()
    {
        var diagnostics = Analyze("""
            module Test.PhantomGrowth
            union Nest<T> { End, More(Next: Nest<Option<T>>) }
            pure F(value: Map<Nest<Integer>, Integer>): Integer { return value.length; }
            """);

        Assert.DoesNotContain(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCodes.UnorderableKey);
    }

    [Fact]
    public void RecursiveGenericGrowth_RejectsAnUnsupportedObservedArgument()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.ObservedGrowth
            union Nest<T> { End, More(Value: T, Next: Nest<Option<T>>) }
            pure F(value: Map<Nest<Integer>, Integer>): Integer { return value.length; }
            """), candidate => candidate.Code == DiagnosticCodes.UnorderableKey);

        Assert.Contains("Option<Integer>", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RecursiveGenericPermutation_InspectsEveryObservedPosition()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.Permutation
            union Nest<T, U> { End, More(Value: T, Next: Nest<U, T>) }
            pure F(value: Map<Nest<Integer, List<Integer>>, Integer>): Integer { return value.length; }
            """), candidate => candidate.Code == DiagnosticCodes.UnorderableKey);

        Assert.Contains("List<Integer>", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RecursiveGenericGrowth_DoesNotCollapseChangedArgumentEligibility()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.EligibilityGrowth
            shape Box<T> { Value: T }
            union Nest<A, B> {
              End
              More(Value: A, Next: Nest<Box<B>, Option<A>>)
            }
            trait Contract { Values: Map<Nest<Integer, Integer>, Integer> }
            """), candidate => candidate.Code == DiagnosticCodes.UnorderableKey);

        Assert.Contains("Option<Integer>", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Option<Integer>")]
    [InlineData("List<Integer>")]
    [InlineData("Map<String, Integer>")]
    public void SortRefusesEveryUnsupportedContainerKey(string keyType)
    {
        var diagnostics = Analyze($$"""
            module Test.Sort
            pure F(xs: List<{{keyType}}>): List<{{keyType}}> { return xs.sort(x => x); }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
        Assert.Contains(keyType, diagnostic.Message);
    }

    [Fact]
    public void SortInsideProofAndConjecture_DoesNotGainAnEmitOnlyDiagnostic()
    {
        var diagnostics = Analyze("""
            module Test.Claims

            pure Count(xs: List<List<Integer>>): Integer
              proof "sort is outside emitted code" forall (xs: List<List<Integer>>) {
                (Count(xs.sort(x => x))) == xs.length
              }
              conjecture "sort is outside emitted code" forall (xs: List<List<Integer>>) {
                (Count(xs.sort(x => x))) == xs.length
              }
            {
              return xs.length;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
    }

    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void RelationalClaimRows_KeepTheLoweredComparisonOwnership(string block)
    {
        var source = $$"""
            module Test.Claims
            shape Key { Value: Integer }

            pure Echo(value: Key): Key
              {{block}} "aggregate ordering" forall (value: Key) {
                (Echo(value)) < value
              }
            { return value; }
            """;
        var module = TrulicParser.Parse(source);
        var diagnostics = ComparisonOperatorAnalyzer.Analyze(module, [module]);

        var diagnostic = Assert.Single(diagnostics,
            d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
        Assert.Contains("Key", diagnostic.Message);
    }

    [Fact]
    public void RelationalOperatorsRefuseAggregatesButMapAndSortCanOrderThem()
    {
        var diagnostics = Analyze("""
            module Test.Relation
            shape Key { Value: Integer }
            pure Less(a: Key, b: Key): Boolean { return a < b; }
            """);

        var diagnostic = Assert.Single(diagnostics,
            d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
        Assert.Contains("Key", diagnostic.Message);
        Assert.Equal(3, diagnostic.Location.Line);
    }

    /// <summary>An <c>Option</c> of a payload that orders takes the relational
    /// operators (#1148); its siblings above do not.</summary>
    [Fact]
    public void RelationalOperand_AcceptsAnOptionOfAnOrderablePayload()
    {
        var diagnostics = Analyze("""
            module Test.Relation
            pure Less(a: Option<Integer>, b: Option<Integer>): Boolean { return a < b; }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
    }

    [Theory]
    [InlineData("ShapeKey", "shape ShapeKey { Value: Integer }")]
    [InlineData("UnionKey", "union UnionKey { A\n  B(Value: Integer) }")]
    [InlineData("EntityKey", "entity EntityKey(Id) { Id: Integer }")]
    [InlineData("List<Integer>", "")]
    [InlineData("Option<Bytes>", "")]
    [InlineData("Map<String, Integer>", "")]
    [InlineData("Result<Integer, String>", "")]
    public void RelationalOperandMatrix_RejectsEveryNonScalarFamily(
        string type, string declaration)
    {
        var diagnostics = Analyze($$"""
            module Test.Relation
            {{declaration}}
            pure Less(a: {{type}}, b: {{type}}): Boolean { return a < b; }
            """);

        var diagnostic = Assert.Single(diagnostics,
            d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
        Assert.Contains(type.Split('<')[0], diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInVerdictsCoverTheWholeScalarPopulation()
    {
        var module = TrulicParser.Parse("module Test.Scalars");
        var analysis = ModuleAnalysis.Build(module, [module]);
        var verdicts = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(name => !SymbolTable.BuiltInGenericArities.ContainsKey(name))
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => Orderability.Of(
                analysis.BuiltInType(name, new SourceLocation(1, 1)), analysis).IsOrderable,
                StringComparer.Ordinal);

        var accepted = verdicts.Where(pair => pair.Value).Select(pair => pair.Key).Order().ToArray();
        Assert.Equal(new[]
        {
            "Boolean", "Byte", "Date", "DateTime", "Decimal", "Duration", "Instant",
            "Int32", "Int64", "Integer", "String", "Time", "Uuid",
        }, accepted);
        Assert.Equal(13, verdicts.Count(pair => pair.Value));
        Assert.Equal(verdicts.Count - 13, verdicts.Count(pair => !pair.Value));
        Assert.False(verdicts["Bytes"]);
        Assert.False(verdicts["Locale"]);
        Assert.False(verdicts["ExternFault"]);
    }

    [Theory]
    [InlineData("min")]
    [InlineData("max")]
    public void MinAndMax_RefuseAnUnorderableKey_LikeSort(string member)
    {
        var diagnostics = Analyze($$"""
            module Test.Extremum
            shape Row { Tags: List<Integer> }
            pure F(rows: List<Row>): Option<Row> { return rows.{{member}}(row => row.Tags); }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
        Assert.Equal(
            $"`{member}` key `List<Integer>` is not orderable: `List` is not orderable.",
            diagnostic.Message);
        Assert.Equal((3, 56), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("min")]
    [InlineData("max")]
    public void MinAndMax_AcceptAnOrderableKey(string member)
    {
        var diagnostics = Analyze($$"""
            module Test.Extremum
            shape Row { Name: String }
            pure F(rows: List<Row>): Option<Row> { return rows.{{member}}(row => row.Name); }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnorderableKey);
    }
}
