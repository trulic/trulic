using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>#1672 and #1862: a verify row that repeats its own application with <c>it</c>, a pattern or law that
/// reads nothing of the result, and a comparison of the subject with itself on the same inputs.</summary>
public class RowVacuityAnalyzerTests
{
    private static readonly string[] Codes =
    [
        DiagnosticCodes.SelfComparison,
        DiagnosticCodes.RowLeadingSubject,
        DiagnosticCodes.PatternChecksNothing,
        DiagnosticCodes.LawWithoutSubject,
    ];

    private static IReadOnlyList<Diagnostic> Analyze(string doubleBlock, string chargeBlock)
    {
        var source = $$"""
            module Test.Vacuity
            shape Bill { Total: Integer }
            pure Double(n: Integer): Integer
            {
              return n + n
              {{doubleBlock}}
            }
            contextual Charge(n: Integer): Bill using [Moment]
            {
              return Bill { Total: n }
              {{chargeBlock}}
            }
            """;
        return SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
    }

    /// <summary>Each case lists every diagnostic of the four codes as <c>code@line:column</c>; line 6 holds
    /// <c>Double</c>'s block and line 11 holds <c>Charge</c>'s.</summary>
    [Theory]
    // Fires.
    [InlineData("""verify "v" { (10) is { } }""", "", "TRULIC2215@6:21")]
    [InlineData("""verify "v" { (10) is { true } }""", "", "TRULIC2215@6:26")]
    [InlineData("""verify "v" { (10) is { 2 > 1 } }""", "", "TRULIC2215@6:26")]
    [InlineData("""verify "v" { (10) == it(10) }""", "", "TRULIC2188@6:24")]
    [InlineData("""verify "v" { (n: 10) == it(10) }""", "", "TRULIC2188@6:27")]
    [InlineData("""verify "v" forall (n) { (n) == it(n) }""", "", "TRULIC2188@6:34")]
    [InlineData("""verify "v" forall (n) { (n) is { it(n) == it(n) } }""", "", "TRULIC2188@6:36")]
    [InlineData("""verify "v" forall (n) { assert it(n) == it(n) }""", "", "TRULIC2188@6:34")]
    [InlineData("""verify "v" forall (n) { assert Double(n) <= Double(n) }""", "", "TRULIC2188@6:34")]
    [InlineData("""verify "v" forall (n) { assert n == n }""", "", "TRULIC2216@6:34")]
    [InlineData("""verify "v" forall (n) { (n) == Double(n) }""", "", "TRULIC2188@6:34")]
    [InlineData("""verify "v" forall (n) { (n) is { Double(n) == Double(n) } }""", "", "TRULIC2188@6:36")]
    [InlineData("""verify "v" forall (n) { assert Double(n) == it(n) }""", "", "TRULIC2188@6:34")]
    [InlineData("""verify "v" { it(10) == 20 }""", "", "TRULIC2214@6:16")]
    [InlineData("", """verify "v" { (10, Moment: "2026-01-01T00:00:00Z") == it(10, Moment: "2026-01-01T00:00:00Z") }""", "TRULIC2188@11:56")]
    [InlineData("", """verify "v" { (10, Moment: "2026-01-01T00:00:00Z") == it(10) }""", "TRULIC2188@11:56")]
    // Stays silent.
    [InlineData("""verify "v" { (10) == 0 }""", "", "")]
    [InlineData("""verify "v" { (10) == it(5) * 2 }""", "", "")]
    [InlineData("""verify "v" forall (a, b) { assert it(a) + it(b) == it(a + b) }""", "", "")]
    [InlineData("""verify "v" forall (n) { assert it(it(n)) == it(n) + it(n) }""", "", "")]
    [InlineData("""verify "v" forall (n) { (n) is { it(n) - n == n } }""", "", "")]
    [InlineData("""verify "v" forall (n) { assert Double(n) - n == n }""", "", "")]
    [InlineData("""verify "v" forall (n) { (n) is { Double(n) == it(n + 0) } }""", "", "")]
    [InlineData("", """verify "v" { (10) is { Total: 10 } }""", "")]
    [InlineData("", """verify "v" { (10) is { Total > 0 } }""", "")]
    [InlineData("", """verify "v" { (10) == it(10, Moment: "2026-01-01T00:00:00Z") }""", "")]
    [InlineData("", """verify "v" { (10, Moment: "2026-02-01T00:00:00Z") == it(10, Moment: "2026-01-01T00:00:00Z") }""", "")]
    public void EachRule_FiresOnlyOnTheRowsItNames(string doubleBlock, string chargeBlock, string expected)
    {
        var found = Analyze(doubleBlock, chargeBlock)
            .Where(d => Codes.Contains(d.Code))
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}");

        Assert.Equal(expected.Length == 0 ? [] : expected.Split(' '), found);
    }

    [Fact]
    public void BareAndNamedCallsInheritTheClockForSelfComparison()
    {
        const string source = """
            module Probe.Clock
            contextual Now(): Instant using [Moment] {
              return Moment
              verify "time" {
                (Moment: "2026-02-01T10:00:00Z") == it
                (Moment: "2026-02-01T10:00:00Z") == Now()
                (Moment: "2026-02-01T10:00:00Z") != it(Moment: "2026-03-01T10:00:00Z")
              }
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal([(DiagnosticCodes.SelfComparison, 5), (DiagnosticCodes.SelfComparison, 6)],
            errors.Select(d => (d.Code, d.Location.Line)));
    }

    [Theory]
    [InlineData("it(2, Missing: 3)", DiagnosticCodes.UnknownRowLabel, "Missing")]
    [InlineData("it(2, moment: t)", DiagnosticCodes.CapabilityLabelCaseMismatch, "moment")]
    [InlineData("it(2, Moment: t, Moment: t)", DiagnosticCodes.DuplicateRowInput, "Moment")]
    [InlineData("it(2, t)", DiagnosticCodes.MissingCapabilityLabel, "t")]
    public void SubjectCallsRequireDeclaredCapabilityLabels(string application, string code, string token)
    {
        const string prefix = "  verify \"clock\" forall (n, t: Instant) { (n) == ";
        var error = Assert.Single(Analyze("", prefix.TrimStart() + application + " }"),
            d => d.Code is DiagnosticCodes.UnknownRowLabel or DiagnosticCodes.CapabilityLabelCaseMismatch
                or DiagnosticCodes.DuplicateRowInput or DiagnosticCodes.MissingCapabilityLabel);
        Assert.Equal((code, 11, prefix.Length + application.LastIndexOf(token, StringComparison.Ordinal) + 1),
            (error.Code, error.Location.Line, error.Location.Column));
        Assert.Contains(token == "t" ? "Moment" : token, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALeadingIt_IsAnErrorAtTheKeyword_WithAFixThatDeletesIt()
    {
        var diagnostic = Assert.Single(Analyze("""verify "v" { it /* kept */ (10) == 20 }""", ""), d => d.Code == DiagnosticCodes.RowLeadingSubject);

        Assert.Equal(
            (DiagnosticSeverity.Error, 6, 16, 2, "a verify row applies its subject with `(…)`; the `it` before it repeats that"),
            (diagnostic.Severity, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Length, diagnostic.Message));
        var change = Assert.Single(Assert.IsType<SourceFix>(diagnostic.Fix).Changes);
        Assert.Equal(((6, 16), (6, 18), ""), ((change.Start.Line, change.Start.Column), (change.End.Line, change.End.Column), change.Replacement));
    }

    [Theory]
    [InlineData("""verify "v" { (10) is { } }""", "`is { }` names no field and states no predicate, so it checks nothing about the result")]
    [InlineData("""verify "v" { (10) is { 2 > 1 } }""", "the predicate `2 > 1` reads no field of the result and does not apply `Double`, so it checks nothing about the result")]
    [InlineData("""verify "v" forall (n) { assert n == n }""", "the law `n == n` does not apply `Double` itself, with `it(…)` or by its name")]
    [InlineData("""verify "v" { (10) == it(10) }""", "`==` compares the row's call of `Double` with `it(10)`, the same call on the same inputs, so the row holds or fails whatever the function does")]
    [InlineData("""verify "v" forall (n) { assert it(n) == it(n) }""", "`==` compares `it(n)` with the same call on the same inputs, so the claim holds or fails whatever the function does")]
    public void EachRule_IsAnErrorThatNamesTheVacuousCheck(string block, string message)
    {
        var diagnostic = Assert.Single(Analyze(block, ""), d => Codes.Contains(d.Code));

        Assert.Equal((DiagnosticSeverity.Error, message), (diagnostic.Severity, diagnostic.Message));
    }

    /// <summary>A law is analyzed as the same condition written as a predicate would be: each rule that reads a
    /// predicate also reads the law.</summary>
    [Theory]
    [InlineData("it(n) < true")]
    [InlineData("it(n) == \"x\"")]
    [InlineData("it(n, 1) == n")]
    [InlineData("it(n).Total == n")]
    [InlineData("it(n) == missing")]
    [InlineData("it(n) / 0 == n")]
    public void ALaw_GetsTheDiagnosticsOfTheSamePredicate(string condition)
    {
        static string[] Codes(IReadOnlyList<Diagnostic> diagnostics) =>
            [.. diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code).Order(StringComparer.Ordinal)];
        var predicate = Codes(Analyze($$"""verify "v" forall (n) { (n) is { {{condition}} } }""", ""));
        var law = Codes(Analyze($$"""verify "v" forall (n) { assert {{condition}} }""", ""));

        Assert.NotEmpty(predicate);
        Assert.Equal(predicate, law);
    }

    /// <summary>#1861: a predicate in the braces of an expected event or rejection reads a field of that payload, or it
    /// checks nothing about it.</summary>
    [Theory]
    [InlineData("== 1 emits [Ev.Seen { true }]", "TRULIC2215@10:42 the predicate `true` reads no field of `Ev.Seen`, so it checks nothing about it")]
    [InlineData("== 1 emits [Ev.Seen { N: 1, 2 > 1 }]", "TRULIC2215@10:48 the predicate `2 > 1` reads no field of `Ev.Seen`, so it checks nothing about it")]
    [InlineData("rejects Low.Under { true }", "TRULIC2215@10:41 the predicate `true` reads no field of `Low.Under`, so it checks nothing about it")]
    [InlineData("== 1 emits [Ev.Seen { N: > 0 }]", "")]
    [InlineData("== 1 emits [Ev.Seen { it == Ev.Seen(1) }]", "")]
    [InlineData("rejects Low.Under { N: < 0 && > -9 }", "")]
    public void APayloadPredicate_ReadsThePayload(string expectation, string expected)
    {
        var source = $$"""
            module Test.Payload
            union Ev { Seen(N: Integer) }
            error Low { Under(N: Integer) }
            pure Count(n: Integer): Integer
              rejects Low
              check n > 0 rejects Low.Under { N: n }
            {
              emit Ev.Seen { N: n }
              return n
              verify "v" { ({{(expectation.StartsWith("rejects", StringComparison.Ordinal) ? "-1" : "1")}}) {{expectation}} }
            }
            """;
        var found = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => Codes.Contains(d.Code))
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column} {d.Message}");

        Assert.Equal(expected.Length == 0 ? [] : [expected], found);
    }
}
