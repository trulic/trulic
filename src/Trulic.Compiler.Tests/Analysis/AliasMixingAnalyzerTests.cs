using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="AliasMixingAnalyzer"/> (#374, TRULIC2093/TRULIC2094):
/// nominal isolation of constrained aliases. <c>==</c>/<c>!=</c> mixing two
/// distinct aliases, an alias with its base, or a numeric alias with another
/// raw numeric representation, and a call argument
/// passing one alias where a distinct alias is declared, are refused.
/// Alias→base widening stays implicit and legal, chain-related aliases widen
/// (<c>type A: B</c> is not a sibling of <c>B</c>), and an unresolvable
/// operand type stays silent — honest refusal, never a false positive.
/// </summary>
public class AliasMixingAnalyzerTests
{
    public static IEnumerable<object[]> NumericAliasComparisons()
    {
        foreach (var alias in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric))
        foreach (var raw in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric))
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var carrier in new[] { "scalar", "List", "Option", "Map", "MapKey", "Nested" })
            yield return new object[] { alias, raw, reverse, op, carrier };
    }

    [Fact]
    public void NumericAliasComparisons_Population() => Assert.Equal(216, NumericAliasComparisons().Count());

    [Theory]
    [MemberData(nameof(NumericAliasComparisons))]
    public void NumericAliasComparisons_ProtectEveryRepresentation(string alias, string raw, bool reverse, string op, string carrier)
    {
        string Wrap(string t) => carrier switch { "scalar" => t, "Map" => $"Map<String, {t}>", "MapKey" => $"Map<{t}, String>", "Nested" => $"List<Option<{t}>>", _ => $"{carrier}<{t}>" };
        var comparison = reverse ? $"b {op} a" : $"a {op} b";
        var diagnostics = Analyze($"module Test.NumericAlias\ntype Price: {alias}\npure Equal(a: {Wrap("Price")}, b: {Wrap(raw)}): Boolean {{ return {comparison}; }}");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var inside = carrier != "scalar";
        Assert.Equal($"operator `{op}` compares `Price` with {(alias == raw ? "its base type" : "raw numeric type")} `{raw}`{(inside ? " inside its operands" : "")} — the base {(inside ? "value" : "operand")} has not passed `Price`'s validation, so the comparison crosses the alias's nominal boundary", diagnostic.Message);
        Assert.Equal(alias == raw
            ? $"unwrap the alias explicitly (`.Value`) to compare raw `{raw}` values, or widen it first through a `{raw}`-annotated `let`"
            : "unwrap the alias explicitly (`.Value`) to compare the numeric values", diagnostic.Help);
        Assert.Equal(3, diagnostic.Location.Line);
        var line = $"pure Equal(a: {Wrap("Price")}, b: {Wrap(raw)}): Boolean {{ return {comparison}; }}";
        Assert.Equal(line.IndexOf(comparison, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    public static IEnumerable<object[]> NumericAliasBuilderComparisons()
    {
        foreach (var cell in NumericAliasComparisons().Where(cell => (string)cell[4] is "List" or "Option" or "Nested"))
        {
            yield return cell;
            if ((string)cell[4] == "List")
                yield return new object[] { cell[0], cell[1], cell[2], cell[3], "ListRepeat" };
        }
    }

    [Fact]
    public void NumericAliasBuilderComparisons_Population() => Assert.Equal(144, NumericAliasBuilderComparisons().Count());

    [Theory]
    [MemberData(nameof(NumericAliasBuilderComparisons))]
    public void NumericAliasBuilderComparisons_NameTheActualRelationship(string alias, string raw, bool reverse, string op, string carrier)
    {
        string Build(string value) => carrier switch
        {
            "List" => $"[{value}]",
            "ListRepeat" => $"List.Repeat({value}, 1)",
            "Nested" => $"[Some({value})]",
            _ => $"Some({value})",
        };
        var built = Build("p");
        var expression = reverse ? $"xs {op} {built}" : $"{built} {op} xs";
        var slot = carrier switch { "Nested" => $"List<Option<{raw}>>", "ListRepeat" => $"List<{raw}>", _ => $"{carrier}<{raw}>" };
        var line = $"pure Equal(p: Price, xs: {slot}): Boolean verify \"one\" {{ (1, {Build("1")}) == {(op == "==" ? "true" : "false")} }} {{ return {expression}; }}";
        var source = $"module BuilderComparison\ntype Price: {alias}\n{line}";
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var form = carrier switch { "List" => "list literal", "ListRepeat" => "`List.Repeat(…)`", _ => "`Some(…)`" };
        Assert.Equal($"operator `{op}` converts `Price` to {(alias == raw ? "its base type" : "raw numeric type")} `{raw}` inside its operands, because the {form} takes the type of the other operand — the `{raw}` values have not passed `Price`'s validation, so the comparison crosses the alias's nominal boundary", diagnostic.Message);
        Assert.Equal(alias == raw
            ? $"unwrap the alias explicitly (`.Value`) to compare raw `{raw}` values"
            : "unwrap the alias explicitly (`.Value`) to compare the numeric values", diagnostic.Help);
        Assert.Equal(3, diagnostic.Location.Line);
        Assert.Equal(line.IndexOf(expression, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
        var remedy = source.Replace(built, Build("p.Value"), StringComparison.Ordinal);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(remedy)]).Diagnostics);
    }

    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return AliasMixingAnalyzer.Analyze(module, new[] { module }, symbols).ToList();
    }

    // --- Error path: distinct aliases at `==` / `!=` -------------------------

    [Fact]
    public void SiblingAliasComparison_IsError_NamingBothTypesAndUnwrap()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Same(a: UserId, b: OrderId): Boolean
            { return a == b; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Contains("`==`", d.Message);
        Assert.Contains(".Value", d.Help ?? "");
        Assert.Equal(7, d.Location.Line);
        Assert.Equal(10, d.Location.Column);
    }

    [Theory]
    [InlineData("==")]
    [InlineData("!=")]
    public void BothEqualityOperators_AreFlagged(string op)
    {
        var diags = Analyze($$"""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Same(a: UserId, b: OrderId): Boolean
            { return a {{op}} b; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains($"`{op}`", d.Message);
    }

    [Fact]
    public void DistinctAliasesOfDifferentBases_Comparison_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String
            type UserId: Integer

            pure Cmp(e: Email, u: UserId): Boolean
            { return e == u; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`Email`", d.Message);
        Assert.Contains("`UserId`", d.Message);
    }

    // --- Error path: alias vs its own base at `==` / `!=` --------------------

    [Fact]
    public void AliasBaseComparison_IsError_NamingAliasAndBase()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email, s: String): Boolean
            { return e == s; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`Email`", d.Message);
        Assert.Contains("`String`", d.Message);
        Assert.Contains(".Value", d.Help ?? "");
        Assert.Equal(6, d.Location.Line);
        Assert.Equal(10, d.Location.Column);
    }

    [Fact]
    public void AliasComparedToBaseLiteral_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email): Boolean
            { return e == "junk"; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, d.Code);
        Assert.Contains("`Email`", d.Message);
        Assert.Contains("`String`", d.Message);
    }

    // --- Error path: distinct alias in argument position ---------------------

    [Fact]
    public void SiblingAliasArgument_IsError_NamingFunctionParameterAndTypes()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Find(user: UserId): Boolean
            { return true; }

            pure Caller(o: OrderId): Boolean
            { return Find(o); }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`Find`", d.Message);
        Assert.Contains("`user`", d.Message);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(10, d.Location.Line);
        Assert.Equal(15, d.Location.Column);
    }

    // --- Error path: every mix is reported, with exact counts ----------------

    [Fact]
    public void AllMixesReported_WithExactCodesAndLocations()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Multi(a: UserId, b: OrderId, n: Integer): Boolean
            {
              let first = a == b;
              let second = a == n;
              return first && second;
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diags[0].Code);
        Assert.Equal(8, diags[0].Location.Line);
        Assert.Equal(15, diags[0].Location.Column);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diags[1].Code);
        Assert.Equal(9, diags[1].Location.Line);
        Assert.Equal(16, diags[1].Location.Column);
    }

    // --- Error path: non-function code roots ---------------------------------

    [Fact]
    public void ShapeCheckComparison_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            shape Link {
              A: UserId
              B: OrderId
              check A == B rejects Mismatch("ids must match")
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(9, d.Location.Line);
        Assert.Equal(9, d.Location.Column);
    }

    [Fact]
    public void MatchArmBinding_ComparedToDistinctAlias_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            union Ref {
              ById(Id: UserId)
              Anonymous
            }

            pure Matches(r: Ref, o: OrderId): Boolean
            {
              return match r {
                ById(id) => id == o
                Anonymous => false
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(14, d.Location.Line);
        Assert.Equal(17, d.Location.Column);
    }

    // --- Negative path: legal comparisons stay silent ------------------------

    [Fact]
    public void SameAliasComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer

            pure Same(a: UserId, b: UserId): Boolean
            { return a == b; }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void BaseOnlyComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            pure Same(a: Integer, b: Integer): Boolean
            { return a == b; }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void WideningViaLet_ThenBaseComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Widen(e: Email, s: String): Boolean
            {
              let raw: String = e;
              return raw == s;
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ChainAliasComparedToItsAliasedBase_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type B: Integer
            type A: B

            pure Chain(a: A, b: B): Boolean
            { return a == b; }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ChainAliasArgument_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type B: Integer
            type A: B

            pure TakesBase(b: B): Boolean
            { return true; }

            pure Caller(a: A): Boolean
            { return TakesBase(a); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void AliasToItsBaseArgument_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure TakesString(s: String): Boolean
            { return true; }

            pure Caller(e: Email): Boolean
            { return TakesString(e); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void BaseToAliasArgument_NoDiagnostic()
    {
        // Base→alias narrowing at a call is the construction seam's concern
        // (#371: the emitted conversion validates); the first slice flags only
        // the distinct-alias mix here.
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure TakesEmail(e: Email): Boolean
            { return true; }

            pure Caller(s: String): Boolean
            { return TakesEmail(s); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ExplicitValueUnwrap_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email, s: String): Boolean
            { return e.Value == s; }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void LetFromCall_ComparisonMixesTheCalleesDeclaredAlias()
    {
        // #603: a call result carries the callee's DECLARED return type, so the
        // `let` binds `OrderId` and comparing it to a `UserId` is the very mix
        // TRULIC2093 exists to refuse.
        var diag = Assert.Single(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o; }

            pure Cmp(u: UserId, o: OrderId): Boolean
            {
              let x = Get(o);
              return x == u;
            }
            """));

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diag.Code);
        Assert.Contains("OrderId", diag.Message, StringComparison.Ordinal);
        Assert.Contains("UserId", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CallResultComparison_MixesDistinctAliases()
    {
        var diag = Assert.Single(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o; }

            pure Cmp(u: UserId, o: OrderId): Boolean
            { return Get(o) == u; }
            """));

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diag.Code);
    }

    [Fact]
    public void CallResultComparison_SameAlias_StaysSilent()
    {
        // The differential companion: typing the call did not turn the rule into
        // "any call comparison is a mix" — the same alias on both sides is legal.
        Assert.Empty(Analyze("""
            module Test.Alias

            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o; }

            pure Cmp(a: OrderId, o: OrderId): Boolean
            { return Get(o) == a; }
            """));
    }

    [Fact]
    public void UntypeableCallResult_ComparisonStaysSilent()
    {
        // The residual: an unresolvable callee leaves the result untyped, so the
        // shadowing `let` drops the name and the comparison stays silent rather
        // than reasoning over a stale type.
        Assert.Empty(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Cmp(u: UserId, o: OrderId): Boolean
            {
              let x = Nowhere(o);
              return x == u;
            }
            """));
    }

    // --- Ambiguity poison: cross-module alias-name clashes refuse ------------

    [Fact]
    public void OwnerScopedAliasChain_ProtectsNumericComparisonDespiteForeignNames()
    {
        // A's base binds in ModA, even though the consumer imports ModB.Amount.
        var modB = TrulicParser.Parse("""
            module Test.ModB

            type Amount: Decimal
            """);
        var modA = TrulicParser.Parse("""
            module Test.ModA

            type Amount: Integer
            type A: Amount
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.ModB { Amount }
            import Test.ModA { A }

            pure H(a: A): Boolean
            { return a == 0.0; }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { modB, modA, consumer });

        var analysis = ModuleAnalysis.Build(consumer, [modB, modA, consumer]);
        var function = Assert.Single(consumer.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>());
        var parameter = analysis.BindType(function.Params[0].Type)!;
        Assert.Equal("Integer", analysis.ResolveBaseType(parameter)!.Base.Type.Name);
        var nominal = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.AliasBaseComparison);
        Assert.Equal(DiagnosticSeverity.Error, nominal.Severity);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.DistinctAliasMixing);
    }

    [Fact]
    public void UnambiguousCrossModuleChain_StillResolves()
    {
        // Companion pin: with a single visible `Amount`, the imported chain
        // A → Amount → Integer resolves and alias-vs-base still fires — the
        // ambiguity refusal must not over-silence unpoisoned chains.
        var shared = TrulicParser.Parse("""
            module Test.Shared

            type Amount: Integer
            type A: Amount
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Shared { A }

            pure H(a: A, n: Integer): Boolean
            { return a == n; }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { shared, consumer });

        var d = Assert.Single(
            result.Diagnostics, x => x.Code == DiagnosticCodes.AliasBaseComparison);
        Assert.Contains("`A`", d.Message);
        Assert.Contains("`Integer`", d.Message);
    }

    // --- Wiring: SemanticAnalyzer phase, cross-module aliases ----------------

    [Fact]
    public void ImportedAliases_MixedInConsumerModule_IsReportedThroughSemanticAnalyzer()
    {
        var shared = TrulicParser.Parse("""
            module Test.Shared

            type UserId: Integer
            type OrderId: Integer
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Shared { UserId, OrderId }

            pure Same(a: UserId, b: OrderId): Boolean
            { return a == b; }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { shared, consumer });

        var mixing = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing)
            .ToList();
        var d = Assert.Single(mixing);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.DoesNotContain(result.Diagnostics, x => x.Code == DiagnosticCodes.AliasBaseComparison);
    }

    [Fact]
    public void AnAliasThatNamesItself_IsReadOnce_WhereItIsCompared()
    {
        // `type Pile: List<Option<Pile>>` read as an operand was expanded
        // without end, and the build died of a stack overflow (#751): a
        // recurring alias is read by its name alone.
        var diags = Analyze("""
            module Test.Recursive

            type Pile: List<Option<Pile>>

            type Ledger: Map<String, Result<Integer, Ledger>>

            pure Same(p: Pile, q: Pile, l: Ledger, m: Ledger): Boolean
            { return p == q && l == m && p == [Some([None]), None]; }
            """);

        Assert.Empty(diags);
    }
}
