using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>MatchPatternPolicy.ClassOfType</c> is an allow-list, and an allow-list
/// written by hand is complete only by accident: a name that falls through
/// <c>_ =&gt; Unclassified</c> makes TRULIC2101 and TRULIC2102 both decline,
/// with no record that anyone decided they should.
/// <para>
/// The axis is DERIVED — it comes from <c>SymbolTable.AllBuiltInTypeNames</c>,
/// the same accessor the compiler resolves types through — and the expectation
/// is written down here, in the test, so the two sides come from different
/// places. A built-in added later has no entry below and fails, rather than
/// silently joining the fall-through; a policy row deleted later disagrees with
/// its entry and fails. Reading the accessor on both sides would shrink both
/// together — the vacuous derivation
/// <c>SymbolTable.AllBuiltInTypeNames</c>'s own remarks record.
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
    /// from what the name LOWERS to, and specifically from
    /// <c>TypeMappingPolicy.CsType</c> — the table that governs EMISSION:
    /// `Byte` because <c>CsType</c> emits <c>Byte</c> and a numeric constant
    /// pattern against it compiles; `Date` because it emits <c>DateOnly</c>,
    /// which no constant pattern can spell.
    /// <para>
    /// `Money` is why the source has to be that table and not another one. It
    /// was justified from <c>SmtEncodingPolicy.SortFamily</c>'s <c>RealSort</c>,
    /// a real table that does not decide emission. <c>CsType</c> has no row for
    /// it, so it falls through to its own spelling. A subject of it is CS0246
    /// with a WILDCARD-ONLY match, broken before any literal. It declines with
    /// the other unmapped names.
    /// <para>
    /// `Duration` was the same case until #675 gave it a row. It now reads
    /// <c>TimeSpan</c> off <c>CsType</c> like every other classified name.
    /// </para>
    /// </para>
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
            ["String"] = (ScalarClass.Text, "string"),
            ["Date"] = (ScalarClass.Opaque, "DateOnly — no CONSTANT-pattern spelling"),
            ["Time"] = (ScalarClass.Opaque, "TimeOnly — no CONSTANT-pattern spelling"),
            ["Instant"] = (ScalarClass.Opaque, "DateTimeOffset — no CONSTANT-pattern spelling"),
            ["DateTime"] = (ScalarClass.Opaque, "System.DateTime — no CONSTANT-pattern spelling"),
            ["Uuid"] = (ScalarClass.Opaque, "Guid — no CONSTANT-pattern spelling"),
            ["Duration"] = (ScalarClass.Opaque, "TimeSpan — no CONSTANT-pattern spelling"),
            ["CalendarDuration"] = (ScalarClass.Opaque,
                "Trulic.Runtime.CalendarDuration — no CONSTANT-pattern spelling"),
            ["Bytes"] = (ScalarClass.Opaque, "byte[] — one letter from Byte, and a different class"),

            // The declines, each with the reason the policy states.
            ["Money"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Quantity"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Sku"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Email"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Weight"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Length"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["Volume"] = (ScalarClass.Unclassified, "no CsType row: emits as an undeclared C# name (CS0246)"),
            ["ExternFault"] = (ScalarClass.Unclassified, "an error record with fields, not a scalar"),
            ["DaylightSavingFault"] = (ScalarClass.Unclassified,
                "a closed error union of two rejection kinds, matched by variant name rather "
                + "than compared as a scalar; no literal spells one (ADR-0029)"),
            ["CalendarShiftFault"] = (ScalarClass.Unclassified,
                "a closed error union of one rejection kind, matched by variant name rather "
                + "than compared as a scalar; no literal spells one (ADR-0029)"),
            ["Locale"] = (ScalarClass.Unclassified,
                "a closed union of case tailorings, matched by variant name rather than "
                + "compared as a scalar; no literal spells one"),
            ["DayOfWeek"] = (ScalarClass.Unclassified,
                "a closed union of seven days, matched by variant name rather than compared "
                + "as a scalar; no literal spells one"),
            ["Zone"] = (ScalarClass.Unclassified,
                "zone rules from the bundled release; no literal spells one, and its three "
                + "constructors are the whole surface (ADR-0029)"),
            ["Collation"] = (ScalarClass.Unclassified,
                "a capability-only host order that cannot appear as domain data (ADR-0034)"),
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
    // The RANGE check and the CLASS table must agree on which built-ins are
    // numeric. Asked through the analyzer's own behaviour rather than by
    // reflecting on a private helper, and keyed on the range message so a
    // refusal for the wrong reason cannot pass: a numeric subject must refuse a
    // literal no numeric host type holds, and a non-numeric one must say
    // nothing about its range.
    [InlineData(true)]
    [InlineData(false)]
    public void TheRangeCheckAndTheClassTable_AgreeOnWhichBuiltInsAreNumeric(bool numeric)
    {
        var names = Axis()
            .Where(n => Expected.TryGetValue(n, out var e)
                        && IsNumeric(e.Class) == numeric
                        // Only names a subject position can carry a literal
                        // over: the containers take type arguments, and the
                        // declined no-ABI names emit as undeclared C# types.
                        && e.Class is not ScalarClass.Variants.Unclassified)
            .ToArray();

        Assert.NotEmpty(names);

        foreach (var name in names)
        {
            // Beyond every integral width AND beyond decimal, so one literal
            // exercises every numeric host the ABI maps.
            var refused = TransitionAnalyzer.CheckMatchExhaustiveness(
                    Parse(name, "792281625142643375935439503350000"), Symbols(name))
                .Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch
                          && d.Message.Contains("and holds", StringComparison.Ordinal));

            Assert.True(
                refused == numeric,
                $"{name}: ClassOfType says {(numeric ? "numeric" : "not numeric")}, "
                + $"but the range check {(refused ? "fired" : "declined")}.");
        }
    }

    private static bool IsNumeric(ScalarClass cls) =>
        cls is ScalarClass.Variants.Integral or ScalarClass.Variants.Fractional;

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
        // parser builds, because a literal KIND with no row declines just as
        // silently as a type name with none. `None` is the one kind the parser
        // never constructs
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
