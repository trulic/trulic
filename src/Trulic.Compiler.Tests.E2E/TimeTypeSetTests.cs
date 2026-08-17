using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The time TYPE SET after ADR-0029: <c>Instant</c> names the timeline point,
/// <c>DateTime</c> names a <c>Date</c> and a <c>Time</c> with no zone, and
/// <c>ZonedDate</c> is withdrawn.
/// <para>
/// Every claim here goes through <see cref="InvariantClassifier"/> or through
/// analysis on a real module, so a clean verdict means the emitted C# compiles
/// too. <c>compile check</c> passing is not evidence that it does.
/// </para>
/// </summary>
public class TimeTypeSetTests
{
    // -------------------------------------------------------------------------
    // The two names, and what each one denotes.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each literal spelling round-trips through <c>.text</c>: the text a value
    /// renders to is the text that spells it back. The <c>verify</c> row is
    /// emitted, compiled AND RUN, so the claim is about the value rather than
    /// about the source text — a row that only compiles asserts nothing about
    /// what it computes.
    /// </summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00.0000000+00:00")]
    [InlineData("Date", "2026-01-01", "2026-01-01")]
    [InlineData("Time", "09:30:00", "09:30:00")]
    [InlineData("DateTime", "2026-01-01T09:30", "2026-01-01T09:30:00")]
    [InlineData("Duration", "P180D", "180.00:00:00")]
    public void EachLiteralSpelling_RendersTheValueItNames(string type, string text, string rendered)
    {
        var entry = Assert.Single(RunnableRows($$"""
            module Test.RoundTrip

            pure Rendered(): String
              verify "the literal renders the value it names" {
                () == "{{rendered}}"
              }
            {
              return {{type}}("{{text}}").text;
            }
            """));

        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        Assert.True(ctx.Outcome == VerifyOutcome.Pass,
            $"`{type}(\"{text}\").text` reported {ctx.Outcome}: "
            + $"actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message}");
    }

    /// <summary>
    /// The rendered text spells the value back. Each pair above feeds the
    /// spelling its own rendering, so the round trip closes rather than being
    /// two separate claims about one value.
    /// </summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T00:00:00.0000000+00:00")]
    [InlineData("Date", "2026-01-01")]
    [InlineData("Time", "09:30:00")]
    [InlineData("DateTime", "2026-01-01T09:30:00")]
    [InlineData("Duration", "180.00:00:00")]
    public void TheRenderedText_SpellsTheSameValueBack(string type, string rendered)
    {
        var entry = Assert.Single(RunnableRows($$"""
            module Test.RoundTrip

            pure Same(): Boolean
              verify "the rendered text spells the same value" {
                () == true
              }
            {
              return {{type}}("{{rendered}}").text == "{{rendered}}";
            }
            """));

        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        Assert.True(ctx.Outcome == VerifyOutcome.Pass,
            $"`{type}(\"{rendered}\")` did not round-trip: {ctx.Outcome} "
            + $"actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message}");
    }

    /// <summary>
    /// The two date-and-time types accept exactly opposite texts. One table
    /// decides both, so this pair is the whole rule rather than two samples of
    /// it.
    /// </summary>
    [Theory]
    // An Instant needs its zone; a zoneless text is TRULIC2105 (ADR-0022).
    [InlineData("Instant", "2026-01-01T00:00:00Z", null)]
    [InlineData("Instant", "2026-01-01T09:30", DiagnosticCodes.InstantLiteralWithoutOffset)]
    // A DateTime holds no zone; a zoned text is TRULIC2109 (ADR-0029).
    [InlineData("DateTime", "2026-01-01T09:30", null)]
    [InlineData("DateTime", "2026-01-01T00:00:00Z", DiagnosticCodes.ZonedDateTimeLiteral)]
    [InlineData("DateTime", "2026-01-01T09:30:00+02:00", DiagnosticCodes.ZonedDateTimeLiteral)]
    // Neither refusal is only about the zone. A text that names no date and
    // time at all reaches the same code with the other explanation.
    [InlineData("DateTime", "not a date", DiagnosticCodes.ZonedDateTimeLiteral)]
    [InlineData("Instant", "not a date", DiagnosticCodes.InstantLiteralWithoutOffset)]
    public void ALiteralSpelling_IsRefusedExactlyWhenItsZoneDisagreesWithItsType(
        string type, string text, string? expectedCode)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Zones
            pure Value(): {{type}} { return {{type}}("{{text}}"); }
            """);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        if (expectedCode is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var hit = Assert.Single(diagnostics);
        Assert.Equal(expectedCode, hit.Code);
        Assert.Contains(text, hit.Message, StringComparison.Ordinal);
        Assert.Contains($"`{type}`", hit.Message, StringComparison.Ordinal);
        // Line 2 is the function; the literal sits inside the return.
        Assert.Equal(2, hit.Location.Line);
        Assert.True(hit.Location.Column > 1, "the refusal points at the literal, not at the line start");
    }

    /// <summary>
    /// A literal spelling and the target-typed spelling of one value are ONE
    /// rule, so the same text is refused in both with the same code. Two rules
    /// could agree today and drift tomorrow.
    /// </summary>
    [Fact]
    public void TheSpellingAndTheDeclaredPosition_RefuseTheSameTextWithTheSameCode()
    {
        var spelled = Codes("""
            module Test.Both
            pure Value(): DateTime { return DateTime("2026-01-01T00:00:00Z"); }
            """);
        var declared = Codes("""
            module Test.Both
            shape S {
              Label: DateTime
            }
            pure Value(s: S): DateTime {
              return s.Label;
            }
            pure Bad(): S {
              return S { Label: "2026-01-01T00:00:00Z" };
            }
            """);

        Assert.Equal([DiagnosticCodes.ZonedDateTimeLiteral], spelled);
        Assert.Equal([DiagnosticCodes.ZonedDateTimeLiteral], declared);
    }

    /// <summary>
    /// Each refusal carries TWO explanations, and they must not collapse into
    /// one: the remedy for a stated zone is a different edit from the remedy
    /// for a text that names no date and time. A message that gave one answer
    /// for both would send half its readers to the wrong fix.
    /// </summary>
    [Theory]
    [InlineData("DateTime", "2026-01-01T00:00:00Z", "not a date", "remove the 'Z'")]
    [InlineData("Instant", "2026-01-01T09:30", "not a date", "add 'Z'")]
    public void EachRefusal_NamesWhichOfTheTwoQuestionsFailed(
        string type, string wellFormed, string nonsense, string wellFormedRemedy)
    {
        var first = Assert.Single(Diagnostics(
            $"module Test.Two\npure A(): {type} {{ return {type}(\"{wellFormed}\"); }}"),
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var second = Assert.Single(Diagnostics(
            $"module Test.Two\npure A(): {type} {{ return {type}(\"{nonsense}\"); }}"),
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        Assert.Equal(first.Code, second.Code);
        Assert.Contains(wellFormedRemedy, first.Message, StringComparison.Ordinal);
        Assert.Contains("outside the accepted", second.Message, StringComparison.Ordinal);
        Assert.NotEqual(first.Message, second.Message);
    }

    // -------------------------------------------------------------------------
    // `ZonedDate` is withdrawn.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The name is gone, and it reports as any other undefined name would.
    /// It never reached <c>SymbolTable.BuiltInTypeNames</c>, so this asserts
    /// what an author already saw — pinned so a later tier cannot revive it.
    /// </summary>
    [Fact]
    public void ZonedDate_IsAnUndefinedName()
    {
        var module = TrulicParser.Parse("""
            module Test.Withdrawn
            shape S { When: ZonedDate }
            """);
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.UndefinedType);

        Assert.Contains("ZonedDate", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    // -------------------------------------------------------------------------
    // TRULIC2107 moved with the rename.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The refusal names <c>Instant</c>, never <c>DateTime</c>. A message that
    /// kept the old name would send an author to a type whose values do not
    /// order against a window at all.
    /// </summary>
    [Fact]
    public void TheTemporalRefusal_NamesInstant()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.Mixed
                pure Op(a: Instant, d: Duration): Boolean { return a >= d; }
                """),
            d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);

        Assert.Contains("`Instant >= Duration`", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Compare two `Instant` values", hit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("`DateTime`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    // -------------------------------------------------------------------------
    // A literal target-types as a comparison operand (#794's second scope item).
    // -------------------------------------------------------------------------

    /// <summary>
    /// The reproducer. A temporal literal in operand position target-types the
    /// way a numeric one always did, and the emitted C# compiles.
    /// </summary>
    /// <remarks>
    /// The row is RUN, and the expected answer is the one the comparison must
    /// give: a value compared with its own spelling is <c>&gt;=</c> and not
    /// <c>&lt;</c> itself. A row that only compiled would pass while the
    /// literal lowered to some other value.
    /// </remarks>
    [Theory]
    [InlineData("Duration", ">=", "\"180.00:00:00\"", true)]
    [InlineData("Duration", "<", "\"180.00:00:00\"", false)]
    [InlineData("Instant", ">=", "\"2026-01-01T00:00:00Z\"", true)]
    [InlineData("Instant", "<", "\"2026-01-01T00:00:00Z\"", false)]
    [InlineData("DateTime", ">=", "\"2026-01-01T09:30\"", true)]
    [InlineData("Date", ">=", "\"2026-01-01\"", true)]
    [InlineData("Time", ">=", "\"09:30:00\"", true)]
    [InlineData("Duration", "==", "\"180.00:00:00\"", true)]
    [InlineData("Duration", "!=", "\"180.00:00:00\"", false)]
    public void ALiteralOperand_TargetTypesAgainstTheOtherOperand(
        string type, string op, string literal, bool expected)
    {
        var entry = Assert.Single(RunnableRows($$"""
            module Test.Operand

            pure Compare(v: {{type}}): Boolean
              verify "a value compared with its own spelling" {
                ({{literal}}) == {{(expected ? "true" : "false")}}
              }
            {
              return v {{op}} {{literal}};
            }
            """));

        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        Assert.True(ctx.Outcome == VerifyOutcome.Pass,
            $"`{type} {op} {literal}` reported {ctx.Outcome}: "
            + $"actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message}");
    }

    /// <summary>
    /// The control the fix must not break. A GENUINE mixup keeps TRULIC2107 —
    /// target-typing a literal must not widen the operator set the rule guards.
    /// </summary>
    [Theory]
    [InlineData("a: Instant, d: Duration", "a >= d")]
    [InlineData("a: Instant, d: Duration", "d + a")]
    [InlineData("d: Duration, n: Integer", "d * n")]
    public void AGenuineMixup_StillReportsTheTemporalRefusal(string parameters, string body)
    {
        Assert.Contains(
            DiagnosticCodes.UndefinedTemporalArithmetic,
            Codes($$"""
                module Test.Mixup
                pure Op({{parameters}}): Boolean { let r = {{body}}; return r == r; }
                """));
    }

    /// <summary>
    /// A literal whose TEXT is no value of the target type keeps its refusal in
    /// operand position too. Target-typing decides which rule applies; it never
    /// waives one.
    /// </summary>
    [Theory]
    [InlineData("Duration", "\"P1M\"", DiagnosticCodes.DurationLiteralNotADuration)]
    [InlineData("Instant", "\"2026-01-01T09:30\"", DiagnosticCodes.InstantLiteralWithoutOffset)]
    [InlineData("DateTime", "\"2026-01-01T09:30:00Z\"", DiagnosticCodes.ZonedDateTimeLiteral)]
    public void ALiteralOperandWithBadText_KeepsItsOwnRefusal(string type, string literal, string code)
    {
        Assert.Contains(code, Codes($$"""
            module Test.BadOperand
            pure Compare(v: {{type}}): Boolean { return v >= {{literal}}; }
            """));
    }

    // -------------------------------------------------------------------------
    // Silence corpus. TRULIC2109 is a non-overridable band-2 error, so an
    // over-fire refuses a legal program with no way to suppress it.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Legal programs the new rules must stay quiet on. Each one carries a text
    /// that LOOKS like a case the rules refuse, and each is refused for no
    /// reason: the position states a different type, or no type at all.
    /// </summary>
    [Theory]
    // An instant text in an `Instant` position stays legal — the rule keys on
    // the declared type, never on the shape of the text.
    [InlineData("pure F(): Instant { return Instant(\"2026-01-01T00:00:00Z\"); }")]
    [InlineData("pure F(a: Instant): Boolean { return a >= \"2026-01-01T00:00:00Z\"; }")]
    // A plain String holds any text at all. Neither rule reaches it.
    [InlineData("pure F(): String { return \"2026-01-01T00:00:00Z\"; }")]
    [InlineData("pure F(s: String): Boolean { return s >= \"2026-01-01T00:00:00Z\"; }")]
    [InlineData("pure F(s: String): Boolean { return s == \"2026-01-01T09:30\"; }")]
    // Two string literals name no type to read, so the operand rule declines.
    [InlineData("pure F(): Boolean { return \"2026-01-01T00:00:00Z\" == \"2026-01-01T09:30\"; }")]
    // A zoneless text in a zoneless position is the accepted case.
    [InlineData("pure F(): DateTime { return DateTime(\"2026-01-01T09:30\"); }")]
    [InlineData("pure F(a: DateTime): Boolean { return a >= \"2026-01-01T09:30\"; }")]
    // A dotted head is a call or a member path, never a literal spelling.
    [InlineData("pure DateTime(t: String): String { return t; }\npure F(): String { return DateTime(\"2026-01-01T00:00:00Z\"); }")]
    public void TheNewRules_StaySilentOnLegalPrograms(string body)
    {
        Assert.Empty(Codes("module Test.Silence\n" + body));
    }

    /// <summary>
    /// The verify rows an emitted module carries, ready to run. Analysis must
    /// be clean first: production aborts before any verify phase runs, so a
    /// fixture the pipeline would refuse must never reach a row.
    /// </summary>
    private static IReadOnlyList<VerifyEntry> RunnableRows(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Fixture failed analysis:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module)).ToList();
        var compilation = CSharpCompilation.Create(
            "TimeTypes_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
    }

    private static IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string[] Codes(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
