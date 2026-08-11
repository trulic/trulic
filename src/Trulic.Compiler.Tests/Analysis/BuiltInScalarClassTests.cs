using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #673 review (Codex P1) — <c>MatchPatternPolicy.ClassOfType</c> is an
/// allow-list, and an allow-list written by hand is complete only by accident.
/// Eleven of the twenty-one names in <see cref="SymbolTable"/>'s built-in table
/// carried a row; the other ten fell through <c>_ =&gt; Unclassified</c>, so
/// TRULIC2101 and TRULIC2102 both declined on a <c>Byte</c> subject with no
/// record that anyone had decided to.
/// <para>
/// The axis is DERIVED — it comes from <c>SymbolTable.AllBuiltInTypeNames</c>,
/// the same accessor the compiler resolves types through — and the expectation
/// is written down here, in the test, so the two sides come from different
/// places. A built-in added later has no entry below and fails, rather than
/// silently joining the fall-through; a policy row deleted later disagrees with
/// its entry and fails. Reading the accessor on both sides would shrink both
/// together, which is exactly the vacuous derivation
/// <c>SymbolTable.AllBuiltInTypeNames</c>'s own remarks record (#592 round 25).
/// </para>
/// <para>
/// Every <c>Unclassified</c> expectation carries a REASON string. A decline is
/// a decision here, not an omission — the distinction the fall-through erased.
/// </para>
/// </summary>
public class BuiltInScalarClassTests
{
    /// <summary>
    /// What each built-in classifies as, and why the declines decline. Read
    /// from what the name LOWERS to, never from the name: `Byte` because
    /// <c>TypeMappingPolicy.CsType</c> emits <c>Byte</c> and a numeric constant
    /// pattern against it compiles; `Money` because
    /// <c>SmtEncodingPolicy.SortFamily</c> discharges it as Real and the
    /// binder's arithmetic widening treats it as a Real base; `Duration`
    /// because its documented lowering (TimeSpan) has no literal spelling.
    /// </summary>
    private static readonly Dictionary<string, (ScalarClass Class, string Why)> Expected =
        new(StringComparer.Ordinal)
        {
            ["Boolean"] = (ScalarClass.Bool, "bool"),
            ["Integer"] = (ScalarClass.Integral, "long"),
            ["Int32"] = (ScalarClass.Integral, "int"),
            ["Int64"] = (ScalarClass.Integral, "long"),
            ["Byte"] = (ScalarClass.Integral, "System.Byte — 8-bit unsigned, §3.1"),
            ["Decimal"] = (ScalarClass.Fractional, "decimal"),
            ["Money"] = (ScalarClass.Fractional, "Real-sorted; IsRealBase groups it with Decimal"),
            ["String"] = (ScalarClass.Text, "string"),
            ["Date"] = (ScalarClass.Opaque, "DateOnly — no literal spelling"),
            ["Time"] = (ScalarClass.Opaque, "TimeOnly — no literal spelling"),
            ["DateTime"] = (ScalarClass.Opaque, "DateTimeOffset — no literal spelling"),
            ["Duration"] = (ScalarClass.Opaque, "TimeSpan — no literal spelling"),
            ["Uuid"] = (ScalarClass.Opaque, "Guid — no literal spelling"),
            ["Bytes"] = (ScalarClass.Opaque, "byte[] — one letter from Byte, and a different class"),

            // The declines, each with the reason the policy states.
            ["Quantity"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Sku"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Email"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Weight"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Length"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Volume"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["ExternFault"] = (ScalarClass.Unclassified, "an error record with fields, not a scalar"),
            ["List"] = (ScalarClass.Unclassified, "generic container"),
            ["Map"] = (ScalarClass.Unclassified, "generic container"),
            ["Option"] = (ScalarClass.Unclassified, "generic container closed by Some/None arms"),
            ["Result"] = (ScalarClass.Unclassified, "generic container closed by Ok/Err arms"),
        };

    private static string[] Axis() =>
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void EveryBuiltInTypeName_HasAClassification()
    {
        var axis = Axis();

        // The derivation is not vacuous: if the accessor ever returned nothing,
        // the sweep below would pass without asserting anything.
        Assert.NotEmpty(axis);

        var missing = axis.Where(n => !Expected.ContainsKey(n)).ToArray();
        Assert.True(
            missing.Length == 0,
            "Built-in type name(s) with no scalar-class expectation: "
            + string.Join(", ", missing)
            + ". Add a row to MatchPatternPolicy.ClassOfType, or record the decline and its reason here.");
    }

    [Fact]
    public void NoExpectation_NamesSomethingThatIsNotABuiltIn()
    {
        var axis = Axis().ToHashSet(StringComparer.Ordinal);
        var stale = Expected.Keys.Where(n => !axis.Contains(n)).ToArray();
        Assert.True(stale.Length == 0, "Stale expectation(s): " + string.Join(", ", stale));
    }

    [Fact]
    public void EveryBuiltInTypeName_ClassifiesAsExpected()
    {
        foreach (var name in Axis())
        {
            // A name with no expectation is EveryBuiltInTypeName_HasAClassification's
            // finding to report, in its own words — not a KeyNotFoundException here.
            if (!Expected.TryGetValue(name, out var entry))
                continue;

            var actual = MatchPatternPolicyFunctions.ClassOfType(name);
            Assert.True(
                actual.Equals(entry.Class),
                $"{name} ({entry.Why}): expected {entry.Class}, policy said {actual}");
        }
    }

    [Theory]
    // The WIDTH table and the CLASS table must agree on which built-ins are
    // integral, or the range check silently applies to the wrong set. Derived
    // from the same accessor and asked through the analyzer's own behaviour
    // rather than by reflecting on a private helper: a subject that is
    // `Integral` must refuse an obviously over-wide literal, and one that is
    // not must say nothing about it. `9223372036854775808` is 2^63 — outside
    // every signed width the ABI maps, and inside `Decimal`.
    [InlineData(true)]
    [InlineData(false)]
    public void TheWidthTableAndTheClassTable_AgreeOnWhichBuiltInsAreIntegral(bool integral)
    {
        var names = Axis()
            .Where(n => Expected.TryGetValue(n, out var e)
                        && (e.Class is ScalarClass.Variants.Integral) == integral)
            // Only names a subject position can actually carry a literal over:
            // the generic containers take type arguments, and the declined
            // no-ABI names emit as undeclared C# types.
            .Where(n => Expected[n].Class is not ScalarClass.Variants.Unclassified)
            .ToArray();

        Assert.NotEmpty(names);

        foreach (var name in names)
        {
            // The WIDTH diagnostic specifically, not the class one — over a
            // Bool/Text/Opaque subject this literal is refused for its CLASS,
            // and counting that would make every row pass for the wrong reason.
            var refused = TransitionAnalyzer.CheckMatchExhaustiveness(
                    Parse(name, "9223372036854775808"), Symbols(name))
                .Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch
                          && d.Message.Contains("whose values run", StringComparison.Ordinal));

            Assert.True(
                refused == integral,
                $"{name}: ClassOfType says {(integral ? "Integral" : "not Integral")}, "
                + $"but the width check {(refused ? "fired" : "declined")}.");
        }
    }

    private static Trulic.Compiler.Ast.ModuleDecl Parse(string subjectType, string literal) =>
        Trulic.Compiler.Syntax.TrulicParser.Parse($$"""
            module Test.Width
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 0
              };
            }
            """);

    private static SymbolTable Symbols(string subjectType)
    {
        var module = Parse(subjectType, "1");
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return symbols;
    }

    [Fact]
    public void EveryLiteralKind_HasAClassification()
    {
        // The other axis of the same table, derived from the AST enum the
        // parser builds — Codex's finding was a literal KIND with no row, not a
        // type name. `None` is the one kind the parser never constructs
        // (`none` parses to NoneExpr), so it declines; every other kind
        // reaches an arm.
        var expected = new Dictionary<LiteralKind, ScalarClass>
        {
            [LiteralKind.Boolean] = ScalarClass.Bool,
            [LiteralKind.Integer] = ScalarClass.Integral,
            [LiteralKind.HexByte] = ScalarClass.Integral,
            [LiteralKind.Decimal] = ScalarClass.Fractional,
            [LiteralKind.String] = ScalarClass.Text,
            [LiteralKind.None] = ScalarClass.Unclassified,
        };

        var axis = Enum.GetValues<LiteralKind>();
        Assert.NotEmpty(axis);
        Assert.All(axis, kind => Assert.True(
            expected.ContainsKey(kind),
            $"LiteralKind.{kind} has no scalar-class expectation — add a row to ClassOfLiteral or record the decline."));

        foreach (var kind in axis)
        {
            var actual = MatchPatternPolicyFunctions.ClassOfLiteral(kind.ToString());
            Assert.True(
                actual.Equals(expected[kind]),
                $"LiteralKind.{kind}: expected {expected[kind]}, policy said {actual}");
        }
    }
}
