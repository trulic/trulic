using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Which tier answers an ordering over a written type, and with which verdict
/// (#908).
/// <para>
/// Two tiers refuse an ordering and they refuse different types.
/// <c>ScalarArithmeticAnalyzer</c> owns the governed scalars the LANGUAGE
/// leaves unordered, and TRULIC2117 is an error before any obligation exists.
/// The proof tier owns the types it cannot ENCODE an ordering for, and its
/// verdict is <c>Refused</c> — a warning, because the program can be correct
/// and only the tier is narrow.
/// </para>
/// <para>
/// A <c>String</c> is the case that separates them. §3.1.2 gives a
/// <c>String</c> an ordering, so no analyzer refuses it, and ADR-0028 keeps the
/// name on the uninterpreted sort family, so the tier cannot state one. It
/// belongs in the second row and it reported the first row's severity:
/// <c>Unverified</c> with <c>EncoderError</c>, which fails the build on a
/// correct program and blames arithmetic for a comparison that never asked for
/// it.
/// </para>
/// <para>
/// The ROUTE is an axis because the two tiers do not read the same text. A
/// <c>where</c> clause holds a <c>BinaryExpr</c>, which
/// <c>ScalarArithmeticAnalyzer</c> reads; a row expectation holds a
/// <c>ComparisonOp</c>, which it does not. So <c>Uuid</c> and <c>Boolean</c>
/// carry a different answer per route, and the grid states both. <c>Bytes</c>
/// belongs beside them and has no row here: no literal fills a <c>Bytes</c>
/// slot, so the fixture cannot express the case.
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
        /// The language defines no ordering over the type, so TRULIC2117 rejects
        /// the program and no obligation is ever built. An error.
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
    /// One row per written type: the type, a literal that fills its slot, the
    /// declaration it needs, the name a refusal over it prints, and the answer
    /// each route gives it. <see cref="Answer.Discharges"/> is the clean cell;
    /// every other cell names the tier that owns the refusal.
    /// <para>
    /// The printed name is the ALIAS-COLLAPSED base type, and a generic name
    /// loses its arguments on the way to a sort, so <c>Label</c> reads `String`
    /// and <c>List&lt;Integer&gt;</c> reads `List`. That is what every refusal in
    /// this encoder prints, and this column states it rather than implying it.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string, string, Answer, Answer> Types() => new()
    {
        // The language orders these and the tier encodes them as whole numbers.
        { "Integer", "5", "", "Integer", Answer.Discharges, Answer.Discharges },
        { "Date", "\"2026-01-01\"", "", "Date", Answer.Discharges, Answer.Discharges },

        // The language orders a `String` (§3.1.2) and the tier cannot. #908.
        { "String", "\"a\"", "", "String", Answer.RefusedByTheTier, Answer.RefusedByTheTier },
        { "Label", "\"a\"", "type Label: String", "String", Answer.RefusedByTheTier, Answer.RefusedByTheTier },

        // #831 took `DateTime` off the Int sort. The one name the guard held
        // before it was stated as a property; it keeps its answer.
        { "DateTime", "\"2026-01-01T09:30\"", "", "DateTime", Answer.RefusedByTheTier, Answer.RefusedByTheTier },

        // An aggregate reaches one uninterpreted sort per name, and no analyzer
        // answers for it, so the tier is the only tier that says anything.
        { "Box", "Box { N: 1 }", "shape Box { N: Integer }", "Box", Answer.RefusedByTheTier, Answer.RefusedByTheTier },
        { "List<Integer>", "[1]", "", "List", Answer.RefusedByTheTier, Answer.RefusedByTheTier },

        // The language gives an identifier and a truth value no order, and
        // TRULIC2117 says so — but only where it reads, which is the `where`
        // clause. The row route reaches the tier, and the tier answers for the
        // sort rather than for the language.
        { "Uuid", "\"0195b7a0-0000-7000-8000-000000000000\"", "", "Uuid", Answer.RefusedByTheTier, Answer.RejectedByAnalysis },
        { "Boolean", "true", "", "Boolean", Answer.RefusedByTheTier, Answer.RejectedByAnalysis },
    };

    public static TheoryData<string, string, string, Answer, Route> Grid()
    {
        var grid = new TheoryData<string, string, string, Answer, Route>();
        foreach (var row in Types())
        {
            var type = (string)row[0];
            var literal = (string)row[1];
            var extra = (string)row[2];
            grid.Add(type, literal, extra, (Answer)row[4], Route.RowExpectation);
            grid.Add(type, literal, extra, (Answer)row[5], Route.WhereClause);
        }
        return grid;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void AnOrderingOverAWrittenType_IsAnsweredByTheTierThatOwnsIt(
        string type, string literal, string extra, Answer answer, Route route)
    {
        var run = Run(Module(type, literal, extra, route));

        if (answer == Answer.RejectedByAnalysis)
        {
            Assert.Contains(
                run.Diagnostics,
                d => d.Code == DiagnosticCodes.UndefinedScalarArithmetic
                    && d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(run.Results);
            return;
        }

        // The fixture is a program `compile check` accepts, so the tier really
        // is the tier that answers. The TRULIC3 band is the verdict this test
        // asserts below, not an analysis error.
        Assert.DoesNotContain(
            run.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error
                && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));

        var result = Single(run, "ordering");
        if (answer == Answer.Discharges)
        {
            Assert.Equal(VerificationState.Verified, result.State);
            Assert.Null(result.Reason);
            return;
        }

        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, result.Reason);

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
    /// The expected name comes from the theory row and the refused name from the
    /// encoder, so the two sides of the comparison have different sources.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedTypes))]
    public void ARefusedOrdering_NamesTheTypeAndNotArithmetic(
        string type, string literal, string extra, string namedAs, Route route)
    {
        var message = Single(Run(Module(type, literal, extra, route)), "ordering").Message!;

        Assert.Contains($"`{namedAs}`", message, StringComparison.Ordinal);
        Assert.DoesNotContain("arithmetic", message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string, string, Route> RefusedTypes()
    {
        var refused = new TheoryData<string, string, string, string, Route>();
        foreach (var row in Types())
        {
            foreach (var (answer, route) in new[]
            {
                ((Answer)row[4], Route.RowExpectation),
                ((Answer)row[5], Route.WhereClause),
            })
            {
                if (answer == Answer.RefusedByTheTier)
                    refused.Add((string)row[0], (string)row[1], (string)row[2], (string)row[3], route);
            }
        }
        return refused;
    }

    /// <summary>
    /// An ordering across two sorts that do not meet names BOTH types rather
    /// than picking one side and calling it unorderable. Handing Z3 the pair
    /// would show the author a solver error instead of a reason.
    /// </summary>
    [Fact]
    public void AnOrderingAcrossTwoSortsThatDoNotMeet_NamesBothTypes()
    {
        var run = Run("""
            module Test.Ordering

            pure Keep(v: String): String
              verify "keeps its input" {
                ("a") == "a"
              }
              proof "ordering" forall (v: String) {
                (v) >= 5
              }
            {
              return v;
            }
            """);

        var result = Single(run, "ordering");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("`String`", result.Message!, StringComparison.Ordinal);
        Assert.Contains("`Integer`", result.Message!, StringComparison.Ordinal);
    }

    private static string Module(string type, string literal, string extra, Route route)
    {
        var proof = route == Route.RowExpectation
            ? $"proof \"ordering\" forall (v: {type}) {{\n    (v) >= v\n  }}"
            : $"proof \"ordering\" forall (v: {type}) where ((v) >= v) {{\n    (v) == v\n  }}";

        return $$"""
            module Test.Ordering

            {{extra}}

            pure Keep(v: {{type}}): {{type}}
              verify "keeps its input" {
                ({{literal}}) == {{literal}}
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
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
        GC.SuppressFinalize(this);
    }
}
