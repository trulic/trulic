using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Which tier answers an ordering over a written type, and with which verdict
/// (#908).
/// <para>
/// Analysis rejects language-level orderless operands before any obligation
/// exists. The proof tier refuses only orderings the language grants but the
/// tier cannot encode.
/// </para>
/// <para>
/// A <c>String</c> is the case that separates them. §3.1.2 gives a
/// <c>String</c> an ordering, so no analyzer refuses it, and ADR-0028 keeps the
/// name on the uninterpreted sort family, so the tier cannot state one. It
/// belongs in the second row and it reported the first row's severity:
/// <c>Unverified</c> with <c>EncoderError</c>, which fails the build on a
/// correct module and blames arithmetic for a comparison that never asked for
/// it.
/// </para>
/// <para>
/// The ROUTE is an axis because correctness depended on it. A <c>where</c>
/// clause holds a <c>BinaryExpr</c> and a row expectation holds a
/// <c>ComparisonOp</c>, and only the first was read, so a <c>Uuid</c> ordering
/// was an error written one way and a warning written the other. Both routes now
/// answer from one table, and every row below carries ONE answer for both.
/// </para>
/// </summary>
public class UnorderableSortRefusalTests : IDisposable
{
    /// <summary>Which tier answers, and how, for one written type.</summary>
    public enum Answer
    {
        /// <summary>The tier states the ordering and discharges the claim.</summary>
        Discharges,

        /// <summary>
        /// The tier cannot state an ordering over the sort, so it refuses with a
        /// reason true of what it refuses. A warning: the build passes.
        /// </summary>
        RefusedByTheTier,

        /// <summary>
        /// The language defines no relational ordering over the type, so an
        /// analysis diagnostic rejects the program before an obligation exists.
        /// </summary>
        RejectedByAnalysis,
    }

    /// <summary>
    /// The two routes an ordering reaches the encoder by. A row expectation runs
    /// <c>SmtEncoder.BuildComparison</c> and a <c>where</c> clause runs
    /// <c>SmtExprEncoder.Compare</c>; a pin on one says nothing about the other.
    /// </summary>
    public enum Route
    {
        RowExpectation,
        WhereClause,
    }

    /// <summary>
    /// One written type, a literal that fills its slot, the declaration it
    /// needs, the name a refusal over it prints, and the answer both routes give.
    /// <para>
    /// <see cref="NamedAs"/> is the ALIAS-COLLAPSED base type, and a generic name
    /// loses its arguments on the way to a sort, so <c>Label</c> reads `String`
    /// and <c>List&lt;Integer&gt;</c> reads `List`. That is what every refusal in
    /// this encoder prints, and this field states it rather than implying it.
    /// </para>
    /// </summary>
    public sealed record Row(
        string Type, string Literal, string Extra, string NamedAs, Answer Answer);

    /// <summary>
    /// The inventory this grid crosses with both routes.
    /// <see cref="Answer.Discharges"/> is the clean cell; every other row names
    /// the tier that owns the refusal.
    /// <para>
    /// One row per SORT FAMILY the encoder maps a name to, plus the cases that
    /// separate the two tiers within a family. Every family is present: `Int`
    /// (a number and the four timeline names), `Real`, `Bool`, the sequence sort,
    /// and the uninterpreted sort in each of its shapes — an opaque scalar, an
    /// alias over one, a shape, an entity and a map.
    /// </para>
    /// <para>
    /// <c>Bytes</c> belongs beside <c>Uuid</c> and has no row: no literal fills a
    /// <c>Bytes</c> slot, so this fixture cannot express it.
    /// <c>ComparisonOperatorAnalyzerTests</c> carries the <c>Bytes</c> cells,
    /// where an `extern` declaration gives the type its constructors.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Row> Inventory { get; } =
    [
        // The language orders these and the tier encodes them as whole numbers
        // or reals, so the claim discharges.
        new("Integer", "5", "", "Integer", Answer.Discharges),
        new("Decimal", "1.5", "", "Decimal", Answer.Discharges),
        new("Date", "\"2026-01-01\"", "", "Date", Answer.Discharges),
        new("Instant", "\"2026-01-01T00:00:00Z\"", "", "Instant", Answer.Discharges),
        new("Duration", "\"PT1H\"", "", "Duration", Answer.Discharges),
        new("Time", "\"09:30\"", "", "Time", Answer.Discharges),

        // The language orders a `String` (§3.1.2) and the tier cannot. #908.
        new("String", "\"a\"", "", "String", Answer.RefusedByTheTier),
        new("Label", "\"a\"", "type Label: String", "String", Answer.RefusedByTheTier),

        // #831 took `LocalDateTime` off the Int sort. The one name the guard held
        // before it was stated as a property; it keeps its answer.
        new("LocalDateTime", "\"2026-01-01T09:30\"", "", "LocalDateTime", Answer.RefusedByTheTier),

        // Aggregate and container order is internal to maps and sort. Source
        // relational operators reject these before an obligation exists (#791).
        new("Box", "Box { N: 1 }", "shape Box { N: Integer }", "Box", Answer.RejectedByAnalysis),
        new("Choice", "Choice.A", "union Choice { A\n  B(Value: Integer) }", "Choice", Answer.RejectedByAnalysis),
        new("Cust", "Cust { Id: 1 }", "entity Cust(Id) { Id: Integer }", "Cust", Answer.RejectedByAnalysis),
        new("List<Integer>", "[1]", "", "List", Answer.RejectedByAnalysis),
        new("Map<String, Integer>", "Map<String, Integer> { \"a\": 1 }", "", "Map", Answer.RejectedByAnalysis),

        // The language gives an identifier and a truth value no order, and it
        // says so on BOTH routes. Before #908 the row route reached the tier.
        new("Uuid", "\"0195b7a0-0000-7000-8000-000000000000\"", "", "Uuid", Answer.RejectedByAnalysis),
        new("Boolean", "true", "", "Boolean", Answer.RejectedByAnalysis),
    ];

    /// <summary>
    /// The size of each family, asserted. With one answer per row, a new type
    /// added to the inventory is absorbed by the theory and passes on its own;
    /// only a count notices that the population moved.
    /// </summary>
    [Fact]
    public void TheInventoryCoversEachAnswerAtTheStatedSize()
    {
        Assert.Equal(6, Inventory.Count(r => r.Answer == Answer.Discharges));
        Assert.Equal(3, Inventory.Count(r => r.Answer == Answer.RefusedByTheTier));
        Assert.Equal(7, Inventory.Count(r => r.Answer == Answer.RejectedByAnalysis));
        Assert.Equal(16, Inventory.Count);
    }

    public static TheoryData<Row, Route> Grid()
    {
        var grid = new TheoryData<Row, Route>();
        foreach (var row in Inventory)
        {
            grid.Add(row, Route.RowExpectation);
            grid.Add(row, Route.WhereClause);
        }
        return grid;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void AnOrderingOverAWrittenType_IsAnsweredByTheTierThatOwnsIt(Row row, Route route)
    {
        ArgumentNullException.ThrowIfNull(row);
        var run = Run(Module(row, route));

        if (row.Answer == Answer.RejectedByAnalysis)
        {
            // ONE code, whichever way the claim is written: a row is lowered to
            // the comparison it states, so both routes reach the rule that owns
            // the pair. A route-keyed expectation is what the row having a code
            // of its own used to need.
            var expectedCode = row.Type is "Uuid" or "Boolean"
                ? DiagnosticCodes.UndefinedScalarArithmetic
                : DiagnosticCodes.NonScalarRelationalOperand;
            Assert.Contains(
                run.Diagnostics,
                d => d.Severity == DiagnosticSeverity.Error
                    && d.Code == expectedCode);
            Assert.Empty(run.Results);
            return;
        }

        AssertAnalysisClean(run);

        var result = Single(run, "ordering");
        if (row.Answer == Answer.Discharges)
        {
            Assert.Equal(VerificationState.Verified, result.State);
            Assert.Null(result.Reason);
            return;
        }

        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);

        // A refusal is a warning, so the build passes. The whole cost of the
        // wrong verdict was here: `Unverified` took the build down.
        Assert.False(run.HasFailures);
    }

    /// <summary>
    /// The refusal names the type the AUTHOR wrote and never blames arithmetic.
    /// A reason must be true of what it refuses (#807): <c>&lt;</c> asks for an
    /// ordering, so "expected arithmetic operand, got String" answers a question
    /// the program never put.
    /// <para>
    /// The expected name comes from the inventory row and the refused name from
    /// the encoder, so the two sides of the comparison have different sources.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedGrid))]
    public void ARefusedOrdering_NamesTheTypeAndNotArithmetic(Row row, Route route)
    {
        ArgumentNullException.ThrowIfNull(row);
        var message = Single(Run(Module(row, route)), "ordering").Message!;

        Assert.Contains($"`{row.NamedAs}`", message, StringComparison.Ordinal);
        Assert.DoesNotContain("arithmetic", message, StringComparison.Ordinal);
    }

    public static TheoryData<Row, Route> RefusedGrid()
    {
        var refused = new TheoryData<Row, Route>();
        foreach (var row in Inventory.Where(r => r.Answer == Answer.RefusedByTheTier))
        {
            refused.Add(row, Route.RowExpectation);
            refused.Add(row, Route.WhereClause);
        }
        return refused;
    }

    /// <summary>
    /// The former mismatched-sort exit is now unreachable from source. The
    /// aggregate operand is rejected before an obligation reaches Z3 (#791).
    /// </summary>
    [Fact]
    public void AnOrderingAcrossTwoSortsThatDoNotMeet_IsRejectedByAnalysis()
    {
        var run = Run("""
            module Test.Ordering

            shape Box { N: Integer }

            pure Keep(v: Box): Box
              verify "keeps its input" {
                (Box { N: 1 }) == Box { N: 1 }
              }
              verify "ordering" forall (v: Box) {
                (v) >= 5
              }
            {
              return v;
            }
            """);

        var diagnostic = Assert.Single(run.Diagnostics,
            d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
        Assert.Contains("`Box`", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("`Integer`", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(run.Results);
    }

    /// <summary>
    /// EVERY exit the ordering path can refuse through carries the reason an
    /// ordering means. The <c>RefusedOperator</c> contract says an ordering
    /// never answers with the equality reason, and an absolute is only worth
    /// writing down if every exit holds it.
    /// <para>
    /// The path has three, and one of them was moved while two kept the equality
    /// reason: the sort this tier cannot order, the pair whose sorts do not meet
    /// (<c>MismatchedSorts</c>), and the pair whose timeline names disagree
    /// (<c>SharedBaseType</c>, which every row operator runs before the guard).
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("an unorderable sort", "String", "\"a\"", "", "(v) >= v", false)]
    [InlineData("sorts that do not meet", "Box", "Box { N: 1 }", "shape Box { N: Integer }", "(v) >= 5", true)]
    public void EveryFormerOrderingExit_IsAnsweredByItsCurrentOwner(
        string exit, string type, string literal, string extra, string row, bool rejectedByAnalysis)
    {
        Assert.NotEmpty(exit);
        var run = Run($$"""
            module Test.Ordering

            {{extra}}

            pure Keep(v: {{type}}): {{type}}
              verify "keeps its input" {
                ({{literal}}) == {{literal}}
              }
              verify "ordering" forall (v: {{type}}) {
                {{row}}
              }
            {
              return v;
            }
            """);

        if (rejectedByAnalysis)
        {
            Assert.Contains(run.Diagnostics,
                d => d.Code == DiagnosticCodes.NonScalarRelationalOperand);
            Assert.Empty(run.Results);
            return;
        }

        AssertAnalysisClean(run);
        var result = Single(run, "ordering");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);
    }

    /// <summary>
    /// The boundary of the rule above, stated so it cannot be mistaken for a
    /// fourth exit. An OPERAND this encoder cannot state refuses while the
    /// operand is being encoded, before any operator is looked at, and it keeps
    /// its own reason.
    /// <para>
    /// The property is that the two operators AGREE. `>=` and `==` over the same
    /// refused literal report the same verdict, the same reason and the same
    /// message, because the fault is the literal and neither operator is
    /// mentioned in it. That is what makes it an operand refusal rather than an
    /// ordering one, and it is why typing this by the enclosing operator would
    /// be wrong: it would give one fault two reasons.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOperandRefusal_IsNotAnOrderingRefusal_AndBothOperatorsAgree()
    {
        static string Module(string op) => $$"""
            module Test.Operand

            pure Keep(v: String): String
              verify "keeps its input" {
                ("a") == "a"
              }
              verify "ordering" forall (v: String) {
                (v) {{op}} "b"
              }
            {
              return v;
            }
            """;

        var ordering = Single(Run(Module(">=")), "ordering");
        var equality = Single(Run(Module("==")), "ordering");

        Assert.Equal(VerificationState.Refused, ordering.State);
        Assert.Equal(equality.State, ordering.State);
        Assert.Equal(equality.Reason, ordering.Reason);
        Assert.Equal(equality.Message, ordering.Message);

        // Named, so the boundary is stated and not merely equal on both sides:
        // the literal's own refusal reason. It is `RefusedOperator`, and it was
        // `EqualityInexpressible` until #897: an operand the tier cannot state
        // reaches no `==`, so calling it an inexpressible equality counted it as
        // demand for a datatype encoding it never asked for. Both spellings
        // still answer identically, which is the property this test holds.
        Assert.Equal(VerificationFailureReason.RefusedOperator, ordering.Reason);
        Assert.DoesNotContain("ordering", ordering.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The third exit: two timeline names that disagree. `SharedBaseType` runs
    /// on every row operator BEFORE the ordering guard, so this refusal never
    /// reaches <c>OrderableOperands</c> and kept the equality reason while the
    /// guard's own exit moved.
    /// <para>
    /// No program reaches this exit any more, on either route: `Integer &gt;=
    /// Instant` is TRULIC2107 before any obligation exists, whether it is
    /// written as a row or as a `where` clause (#908). So the fixture takes the
    /// direct-discharge route with no analyzer in the path, and asserts the
    /// analysis refusal alongside — the repo's shape for an encoder guard the
    /// language now answers first, and the only shape that can still state this
    /// exit at all.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOrderingWhoseTimelineNamesDisagree_CarriesTheOrderingReason()
    {
        var source = """
            module Test.RowTimeline

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "ordering" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) >= q
              }
            {
              return n;
            }
            """;

        var module = TrulicParser.Parse(source);
        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic
                && d.Severity == DiagnosticSeverity.Error);

        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var result = ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);
    }

    /// <summary>
    /// An ordering over two <c>Option</c> values is legal (#1148), and this
    /// tier encodes no order for an <c>Option</c>. Each operator, with a
    /// <c>Some(5)</c>, a <c>None</c> or a typed operand, over an
    /// <c>Option</c> and over an alias of one, in the function body and in a
    /// <c>where</c> clause, is <c>Refused</c> with the ordering reason: never
    /// <c>Verified</c>, and never an encoder error. The claim is false, so a
    /// tier that encoded the ordering wrongly and proved it would read
    /// <c>Verified</c> here. A <c>Some</c> or <c>None</c> operand is refused
    /// by <c>ProofRefusalPredicate</c> and a typed one by the encoder, and the
    /// two give one message.
    /// </summary>
    [Theory]
    [MemberData(nameof(OptionOrderings))]
    public void AnOptionOrdering_IsRefusedByTheTier(string op, string other, bool inWhere, bool aliased)
    {
        var type = aliased ? "MaybeInt" : "Option<Integer>";
        var comparison = $"o {op} {other}";
        var proof = inWhere
            ? $"verify \"ordering\" forall (o, p) where {comparison} {{\n    (o, p) == false\n  }}"
            : "verify \"ordering\" forall (o, p) {\n    (o, p) == false\n  }";
        var run = Run($$"""
            module Test.Ordering

            type MaybeInt: Option<Integer>

            pure Cmp(o: {{type}}, p: {{type}}): Boolean
              verify "none" {
                (None, None) == {{(inWhere || NoneHolds(op, other != "Some(5)") ? "true" : "false")}}
              }
              {{proof}}
            {
              return {{(inWhere ? "true" : comparison)}};
            }
            """);

        AssertAnalysisClean(run);
        var result = Single(run, "ordering");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);
        // The encoder names the base of an alias, so every cell names `Option`.
        // Z3's refusal sends the claim to the sampler, which has no generator
        // for an `Option` either, so Z3's refusal stands and leads (#922).
        Assert.StartsWith(
            $"this tier cannot state `{op}` over an `Option`: the sort it encodes carries no ordering"
            + "; the sampler did not answer either: ",
            result.Message);
    }

    /// <summary>Whether <c>None op other</c> holds when the other side is
    /// <c>None</c> or not: <c>None</c> is below every <c>Some</c> and equal to
    /// <c>None</c>.</summary>
    private static bool NoneHolds(string op, bool otherIsNone) => op switch
    {
        "<" => !otherIsNone,
        "<=" => true,
        ">" => false,
        _ => otherIsNone,
    };

    public static TheoryData<string, string, bool, bool> OptionOrderings()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var op in new[] { "<", "<=", ">", ">=" })
            foreach (var other in new[] { "Some(5)", "None", "p" })
                foreach (var inWhere in new[] { false, true })
                    foreach (var aliased in new[] { false, true })
                        data.Add(op, other, inWhere, aliased);
        return data;
    }

    /// <summary>
    /// The fixture is a program analysis accepts, so the tier really is
    /// the tier that answers. The TRULIC3 band is the verdict the caller asserts,
    /// not an analysis error.
    /// </summary>
    private static void AssertAnalysisClean(VerifyRun run) =>
        Assert.DoesNotContain(
            run.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error
                && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));

    private static string Module(Row row, Route route)
    {
        var proof = route == Route.RowExpectation
            ? $"verify \"ordering\" forall (v: {row.Type}) {{\n    (v) >= v\n  }}"
            : $"verify \"ordering\" forall (v: {row.Type}) where ((v) >= v) {{\n    (v) == v\n  }}";

        return $$"""
            module Test.Ordering

            {{row.Extra}}

            pure Keep(v: {{row.Type}}): {{row.Type}}
              verify "keeps its input" {
                ({{row.Literal}}) == {{row.Literal}}
              }
              {{proof}}
            {
              return v;
            }
            """;
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-unorderable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Diagnostics.Select(d => $"  {d.Code} {d.Message}"))
            + "\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
