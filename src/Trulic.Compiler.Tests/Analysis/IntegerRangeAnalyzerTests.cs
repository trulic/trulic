using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="IntegerRangeAnalyzer"/> (#372): a <c>check</c> comparing
/// a bounded-integer operand against an out-of-range or boundary integer literal
/// is dead in the emitted 64-bit code even though the unbounded-ℤ verification
/// tiers see it as satisfiable.
/// </summary>
public class IntegerRangeAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src) =>
        IntegerRangeAnalyzer.Analyze(TrulicParser.Parse(src));

    [Fact]
    public void Flags_GreaterThan_LongMax_OnIntegerAlias_AsDead()
    {
        // The exact #372 example: `value > long.MaxValue` can never hold for an
        // Integer (lowered to long), so the constraint is dead.
        var d = Analyze(@"
module T
type Big: Integer
  check value > 9223372036854775807 rejects E(""x"")
");
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Equal(DiagnosticSeverity.Warning, hit.Severity);
        Assert.Contains("value", hit.Message);
    }

    [Fact]
    public void LabelledCheck_NamesTheLabelInTheMessage()
    {
        // #210: a diagnostic about a labelled check references it by label so
        // the message is stable across refactors; the location is unchanged.
        var d = Analyze(@"
module T
type Big: Integer
  check ""upper-bound"" value > 9223372036854775807 rejects E(""x"")
");
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Contains("check 'upper-bound'", hit.Message);
    }

    [Fact]
    public void UnlabelledCheck_UsesBarePlainCheckPrefix()
    {
        var d = Analyze(@"
module T
type Big: Integer
  check value > 9223372036854775807 rejects E(""x"")
");
        var hit = Assert.Single(d);
        Assert.DoesNotContain("check '", hit.Message);
    }

    [Fact]
    public void Flags_LiteralBeyondLongRange_AsOutOfRange()
    {
        var d = Analyze(@"
module T
type Huge: Integer
  check value < 99999999999999999999999999 rejects E(""x"")
");
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal("integer literal `99999999999999999999999999` is outside the runtime integer range "
            + "[-9223372036854775808, 9223372036854775807] for this `Integer` comparison", hit.Message);
    }

    [Fact]
    public void Flags_LessThan_LongMin_ViaNegativeLiteral()
    {
        var d = Analyze(@"
module T
type Lo: Integer
  check value < -9223372036854775808 rejects E(""x"")
");
        Assert.Single(d);
    }

    [Fact]
    public void DoesNotFlag_InRangeComparison()
    {
        // `value > 0` is the ordinary positive-quantity invariant — never flagged.
        var d = Analyze(@"
module T
type Quantity: Integer
  check value > 0 rejects E(""x"")
");
        Assert.Empty(d);
    }

    [Fact]
    public void DoesNotFlag_TheMaximumLiteralInAnAlwaysTrueForm()
    {
        // long.MaxValue is representable; `value <= long.MaxValue` is always
        // true but the literal is in range, so we don't flag (only
        // out-of-range and never-holds boundary forms are dead).
        var d = Analyze(@"
module T
type Narrow: Integer
  check value <= 9223372036854775807 rejects E(""x"")
");
        Assert.Empty(d);
    }

    [Fact]
    public void Flags_ShapeFieldComparison()
    {
        var d = Analyze(@"
module T
shape Counter {
  Count: Integer
  check Count > 9223372036854775807 rejects E(""x"")
}
");
        Assert.Single(d);
    }

    // A field PATH is the same bounded-integer operand as a bare field. The
    // parser spells `Inner.Count` as a dotted name and `o.Count` as a member
    // access; the binder types both, so neither spelling escapes the rule.
    [Theory]
    [InlineData("Inner.Count < -9223372036854775808")]
    [InlineData("Inner.Qty > 9223372036854775807")]
    public void Flags_FieldPathComparison_InAShapeCheck(string condition)
    {
        var d = Analyze($@"
module T
type Small: Integer
shape Inner {{
  Count: Integer
  Qty: Small
}}
shape Outer {{
  Inner: Inner
  check {condition} rejects E(""x"")
}}
");
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Contains("`Integer`", hit.Message);
        Assert.Contains(condition.Split(' ')[0], hit.Message);
    }

    [Fact]
    public void Flags_MemberAccessPathComparison_InAFunctionCheck()
    {
        var d = Analyze(@"
module T
shape Inner {
  Count: Integer
}
pure F(o: Inner): Integer
  check o.Count > 9223372036854775807 rejects E(""x"")
{ return o.Count; }
");
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Contains("o.Count", hit.Message);
    }

    private static string ScopedModule(string parameters, string condition) => $@"
module T
shape Small {{
  Count: Integer
}}
shape Wide {{
  Count: Decimal
}}
union WideSlot {{
  NoWide
  HoldsWide(Value: Wide)
}}
union SmallSlot {{
  NoSmall
  HoldsSmall(Value: Small)
}}
union DecimalSlot {{
  NoDecimal
  HoldsDecimal(Value: Decimal)
}}
pure F({parameters}): Integer
  check {condition} rejects E(""x"")
{{ return 1; }}
";

    // An operand is typed by the binder's scope at its own site. A lambda
    // parameter or an arm binder that shadows a parameter carries the type the
    // binder gives it, not the parameter's, so a check over a `Decimal` the
    // binder rebinds stays silent.
    [Theory]
    // A value name is lowercase (#1241, D16): the PascalCase `Inner` row
    // that once shadowed a parameter is the `o` row below.
    [InlineData("o: Small, s: WideSlot", "match s { HoldsWide(o) => o.Count > 9223372036854775807, _ => true }")]
    [InlineData("o: Small, ws: List<Wide>", "ws.all(o => o.Count > 9223372036854775807)")]
    [InlineData("n: Integer, ws: List<Decimal>", "ws.all(n => n > 9223372036854775807)")]
    [InlineData("n: Integer, s: DecimalSlot", "match s { HoldsDecimal(n) => n > 9223372036854775807, _ => true }")]
    public void DoesNotFlag_AnOperandAShadowingBinderRetypes(string parameters, string condition)
    {
        Assert.Empty(Analyze(ScopedModule(parameters, condition)));
    }

    // The firing side: the arm binder is the Integer value, and the outer
    // parameter of the same name is a Decimal one.
    [Fact]
    public void Flags_AnArmBinderPath_ThatTheBinderTypesAsInteger()
    {
        var d = Analyze(ScopedModule("o: Wide, s: SmallSlot", "match s { HoldsSmall(o) => o.Count > 9223372036854775807, _ => true }"));
        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, hit.Code);
        Assert.Contains("`o.Count > 9223372036854775807` can never hold for type `Integer`", hit.Message);
    }

    // Only a path is an operand. A sum can overflow, so `n + 1 > MAX` is live.
    [Theory]
    [InlineData("a: Integer, b: Integer", "a + b > 9223372036854775807")]
    [InlineData("a: Integer, b: Integer", "b + a > 9223372036854775807")]
    [InlineData("n: Integer", "n + 1 > 9223372036854775807")]
    public void DoesNotFlag_AnArithmeticOperand(string parameters, string condition)
    {
        Assert.Empty(Analyze(ScopedModule(parameters, condition)));
    }

    // The silence side of the path rule: an in-range bound, a Decimal field,
    // and a path the binder cannot type all stay silent.
    [Theory]
    [InlineData("Inner.Count < 9223372036854775807")]
    [InlineData("Inner.Amount < 99999999999999999999999999")]
    [InlineData("Missing.Count > 9223372036854775807")]
    [InlineData("Inner.Nope > 9223372036854775807")]
    public void DoesNotFlag_FieldPath_ThatCanHold_OrDoesNotType(string condition)
    {
        var d = Analyze($@"
module T
shape Inner {{
  Count: Integer
  Amount: Decimal
}}
shape Outer {{
  Inner: Inner
  check {condition} rejects E(""x"")
}}
");
        Assert.Empty(d);
    }

    [Fact]
    public void Flags_ComparisonNestedInCall()
    {
        // The comparison is buried inside a call argument — the analyzer must
        // traverse generically (not only Binary/Unary/If) or it under-reports.
        var d = Analyze(@"
module T
type Big: Integer
  check Valid(value > 9223372036854775807) rejects E(""x"")
");
        Assert.Single(d);
    }

    [Fact]
    public void Flags_ComparisonNestedInMatchArm()
    {
        var d = Analyze(@"
module T
type Big: Integer
  check (match value { _ => value > 9223372036854775807 }) rejects E(""x"")
");
        Assert.Single(d);
    }

    [Fact]
    public void DoesNotThrow_OnDuplicateAliasDeclarations()
    {
        // Duplicate declarations are TRULIC2003 (flagged elsewhere) but remain
        // in the AST; this analyzer runs unconditionally and must not crash on
        // the duplicate dictionary key.
        var d = Analyze(@"
module T
type Foo: Integer
type Foo: Integer
");
        Assert.NotNull(d);
    }

    [Fact]
    public void DoesNotThrow_OnDuplicateParameterNames()
    {
        var d = Analyze(@"
module T
pure F(n: Integer, n: Integer): Integer
  check n > 0 rejects E(""x"")
{ return n; }
");
        Assert.NotNull(d);
    }

    [Fact]
    public void Flags_ImportedBoundedAlias_FromAnotherModule()
    {
        // The bounded alias `Quantity: Integer` is declared in another module
        // and used as a parameter type here. Cross-module alias resolution must
        // still see it as bounded-integer, or the dead `> long.MaxValue` check
        // escapes (#372 cross-module).
        var lib = TrulicParser.Parse("module Lib\ntype Quantity: Integer\n");
        var main = TrulicParser.Parse(@"
module Main
import Lib
pure F(q: Quantity): Integer
  check q > 9223372036854775807 rejects E(""x"")
{ return q; }
");
        var d = IntegerRangeAnalyzer.Analyze(main, new[] { lib, main });
        Assert.Single(d);
    }

    [Fact]
    public void DoesNotFlag_ImportedBoundedAlias_WhenOtherModuleNotProvided()
    {
        // Single-module build can't resolve the imported alias, so it is not
        // bounded-integer in scope and nothing is flagged — confirms the
        // cross-module map is what closes the gap.
        var main = TrulicParser.Parse(@"
module Main
import Lib
pure F(q: Quantity): Integer
  check q > 9223372036854775807 rejects E(""x"")
{ return q; }
");
        var d = IntegerRangeAnalyzer.Analyze(main);
        Assert.Empty(d);
    }

    [Fact]
    public void DoesNotFlag_DecimalAliasLiteral()
    {
        // A large integer literal flowing into a Decimal-backed alias is valid
        // (decimal holds it); only bounded-integer operands are in scope.
        var d = Analyze(@"
module T
type Price: Decimal
  check value < 99999999999999999999999999 rejects E(""x"")
");
        Assert.Empty(d);
    }
    // ------------------------------------------------------------------
    // #1150 — the rule walks into a callback
    // ------------------------------------------------------------------

    private static string Dead(string operand) =>
        $"check `{operand} > 9223372036854775807` can never hold for type `Integer` "
        + "(range [-9223372036854775808, 9223372036854775807]) — the constraint is dead in the emitted code";

    /// <summary>
    /// A comparison inside a callback is judged at the bound type of its
    /// operand: an entry field and the element of a <c>List</c>, over a
    /// <c>Map</c> and a <c>List</c>, a field read in a callback over a
    /// <c>String</c>, a nested callback, and each check surface (#1150). The
    /// parameter of a callback over a <c>String</c> is no <c>Integer</c>, so
    /// no row compares it.
    /// </summary>
    [Theory]
    [InlineData("shape S {\n  Counts: Map<String, Integer>\n  check Counts.all(kv => kv.Value > 9223372036854775807) rejects E.Bad\n}", "kv.Value")]
    [InlineData("shape S {\n  Keys: Map<Integer, String>\n  check Keys.all(kv => kv.Key > 9223372036854775807) rejects E.Bad\n}", "kv.Key")]
    [InlineData("shape S {\n  Xs: List<Integer>\n  check Xs.all(c => c > 9223372036854775807) rejects E.Bad\n}", "c")]
    [InlineData("shape S {\n  Name: String\n  Count: Integer\n  check Name.all(c => Count > 9223372036854775807) rejects E.Bad\n}", "Count")]
    [InlineData("shape S {\n  Counts: Map<String, Integer>\n  Xs: List<Integer>\n  check Counts.all(kv => Xs.any(c => c > 9223372036854775807)) rejects E.Bad\n}", "c")]
    [InlineData("entity S {\n  Counts: Map<String, Integer>\n  check Counts.any(kv => kv.Value > 9223372036854775807) rejects E.Bad\n}", "kv.Value")]
    [InlineData("pure F(xs: List<Integer>): Boolean\n  check xs.all(c => c > 9223372036854775807) rejects E.Bad\n{\n  return true;\n}", "c")]
    [InlineData("type Counts: List<Integer>\n  check value.all(c => c > 9223372036854775807) rejects E.Bad", "c")]
    public void Flags_ADeadBoundary_InsideACallback(string declaration, string operand)
    {
        var d = Analyze($"module T\n\nerror E {{\n  Bad\n}}\n\n{declaration}\n");
        Assert.Equal(
            [$"{DiagnosticCodes.IntegerCheckOutOfRange} Warning {Dead(operand)}"],
            d.Select(x => $"{x.Code} {x.Severity} {x.Message}").ToList());
    }

    /// <summary>An element or an entry field of a type whose range holds the
    /// literal is not flagged.</summary>
    [Theory]
    [InlineData("Counts: Map<String, Integer>\n  check Counts.all(kv => kv.Value < 3000000000)")]
    [InlineData("Xs: List<Decimal>\n  check Xs.all(c => c > 9223372036854775807)")]
    [InlineData("Counts: Map<String, Integer>\n  check Counts.all(kv => kv.Key.length < 3000000000)")]
    public void DoesNotFlag_AnInRangeLiteral_InsideACallback(string body)
    {
        var d = Analyze($"module T\n\nerror E {{\n  Bad\n}}\n\nshape S {{\n  {body} rejects E.Bad\n}}\n");
        Assert.Empty(d);
    }

    public static TheoryData<string, string, string, string, string, bool> UnrepresentableComparisonCells()
    {
        var cells = new TheoryData<string, string, string, string, string, bool>();
        foreach (var type in new[] { "Integer", "Count" })
        foreach (var operand in new[] { "v", "(if (v > 0) { v } else { v })", "(match v { _ => v })",
                     "(table (v) { (_) => v })", "(v + 0)", "Read(v)" })
        foreach (var surface in new[] { "check", "body" })
        foreach (var op in new[] { "<", "<=", ">", ">=", "==", "!=" })
        foreach (var literal in new[] { "9223372036854775808", "-9223372036854775809" })
        foreach (var reversed in new[] { false, true })
            cells.Add(type, operand, surface, op, literal, reversed);
        return cells;
    }

    [Fact]
    public void TheUnrepresentableComparisonCube_HasEveryCell()
    {
        Assert.Equal(576, UnrepresentableComparisonCells().Count);
    }

    [Theory]
    [MemberData(nameof(UnrepresentableComparisonCells))]
    public void Refuses_AnUnrepresentableComparisonLiteral(
        string type, string operand, string surface, string op, string literal, bool reversed)
    {
        var comparison = reversed ? $"{literal} {op} {operand}" : $"{operand} {op} {literal}";
        var source = $"module T\ntype Count: Integer\npure Read(v: {type}): {type} {{ return v; }}\n"
            + (surface == "check"
                ? $"pure F(v: {type}): Boolean\n  check {comparison} rejects E.Bad\n{{ return true; }}\n"
                : $"pure F(v: {type}): Boolean {{ return {comparison}; }}\n");
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        // A sum is typed at the alias's base: `+` is defined on the
        // `Integer` the alias stands for, not on the alias.
        var named = operand == "(v + 0)" ? "Integer" : type;
        Assert.Equal($"integer literal `{literal}` is outside the runtime integer range "
            + $"[-9223372036854775808, 9223372036854775807] for this `{named}` comparison", diagnostic.Message);
        var literalOffset = source.IndexOf(literal, System.StringComparison.Ordinal);
        Assert.Equal(source[..literalOffset].Count(c => c == '\n') + 1, diagnostic.Location.Line);
        Assert.Equal(literalOffset - source.LastIndexOf('\n', literalOffset), diagnostic.Location.Column);
    }

    [Fact]
    public void Refuses_TheReportedIfWrapperWithALiteralBranch()
    {
        var source = "module T\npure F(v: Integer): Boolean { return (if (v > 0) { v } else { 0 }) < 9223372036854775808; }";
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void ThePolicy_MapsAllFourFactCombinations()
    {
        // One range (ADR-0038): no operand width can narrow it, so the two
        // facts are the whole of the judgment.
        var outcomes = new Dictionary<(bool OutsideHost, bool DeadBoundary), string>();
        foreach (var outsideHost in new[] { false, true })
        foreach (var deadBoundary in new[] { false, true })
        {
            outcomes[(outsideHost, deadBoundary)] = global::Trulic.Compiler.Analysis.IntegerRangePolicy
                .IntegerRangePolicyFunctions.Judge(outsideHost, deadBoundary).GetType().Name;
        }

        Assert.Equal(
            new Dictionary<(bool, bool), string>
            {
                [(false, false)] = "Accepted",
                [(false, true)] = "DeadBoundary",
                [(true, false)] = "Unrepresentable",
                [(true, true)] = "Unrepresentable",
            },
            outcomes);
    }

    [Fact]
    public void Refuses_AnUnrepresentableLiteralInEveryEmittedRootButNotAClaimRoot()
    {
        var source = """
            module T

            tag Limit {
              Value: Boolean
            }

            shape S {
              N: Integer
              @Limit(Value: S.Start.N < 9223372036854775808)
              B: Boolean

              example Start {
                N: 1
                B: S.Start.N < 9223372036854775808
              }
            }

            pure F(v: Integer): Boolean
              verify "row" { (1) == S.Start.N < 9223372036854775808 }
              verify "claim" forall (v: Integer) where v < 9223372036854775808 {
                (v) == v < 9223372036854775808
              }
              verify "second claim" forall (v: Integer) where v < 9223372036854775808 {
                (v) == v < 9223372036854775808
              }
            {
              return v < 9223372036854775808;
            }
            """;

        var diagnostics = Analyze(source);
        Assert.Equal(4, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        });
        Assert.Equal([9, 14, 19, 27], diagnostics.Select(d => d.Location.Line).OrderBy(x => x));
    }

    [Fact]
    public void ImportedAndLocalAliases_UseTheirBoundBaseIdentity()
    {
        var lib = TrulicParser.Parse("module Lib\ntype Count: Integer\n");
        var main = TrulicParser.Parse("""
            module Main
            import Lib
            type Local: Count
            pure Read(v: Local): Local { return v; }
            pure F(v: Count): Boolean {
              return Read(v) < 9223372036854775808;
            }
            """);

        var diagnostic = Assert.Single(IntegerRangeAnalyzer.Analyze(main, [lib, main]));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("integer literal `9223372036854775808` is outside the runtime integer range "
            + "[-9223372036854775808, 9223372036854775807] for this `Local` comparison", diagnostic.Message);
    }

    [Fact]
    public void DecimalComparisons_WithLargeIntegerLiteralsStaySilent()
    {
        Assert.Empty(Analyze("""
            module T
            pure F(v: Decimal): Boolean {
              return (if (v > 0.0) { v } else { 0.0 }) < 79228162514264337593543950335;
            }
            """));
    }

    [Fact]
    public void TransitionArrowCheck_PreservesItsLabelAndAdvisoryRangeDiagnostic()
    {
        var diagnostic = Assert.Single(Analyze("""
            module T
            error E { Bad }
            union State { Draft, Live }
            shape S {
              Status: State
              Count: Integer
              transitions on Status {
                Go() {
                  Draft => Live
                    check "within-cap" Count > 9223372036854775807 rejects E.Bad
                }
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(
            "check 'within-cap' `Count > 9223372036854775807` can never hold for type `Integer` "
            + "(range [-9223372036854775808, 9223372036854775807]) — the constraint is dead in the emitted code",
            diagnostic.Message);
        Assert.Equal(10, diagnostic.Location.Line);
        Assert.Equal(36, diagnostic.Location.Column);
    }

    [Fact]
    public void TransitionArrowCheck_AcceptsTheRepresentableBoundary()
    {
        Assert.Empty(Analyze("""
            module T
            error E { Bad }
            union State { Draft, Live }
            shape S {
              Status: State
              Count: Integer
              transitions on Status {
                Go() {
                  Draft => Live
                    check "at-cap" Count <= 9223372036854775807 rejects E.Bad
                }
              }
            }
            """));
    }

    [Fact]
    public void TransitionArrowCheck_RefusesAHostUnrepresentableLiteralAtTheLiteral()
    {
        var diagnostic = Assert.Single(Analyze("""
            module T
            error E { Bad }
            union State { Draft, Live }
            shape S {
              Status: State
              Count: Integer
              transitions on Status {
                Go() {
                  Draft => Live
                    check "host-limit" Count < 9223372036854775808 rejects E.Bad
                }
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "integer literal `9223372036854775808` is outside the runtime integer range "
            + "[-9223372036854775808, 9223372036854775807] for this `Integer` comparison",
            diagnostic.Message);
        Assert.Equal(10, diagnostic.Location.Line);
        Assert.Equal(36, diagnostic.Location.Column);
    }

    [Fact]
    public void EmittedNonCheckComparison_DoesNotTurnADeadBoundaryIntoAWarning()
    {
        Assert.Empty(Analyze("""
            module T
            pure F(value: Integer): Boolean {
              return value > 9223372036854775807;
            }
            """));
    }
}
