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
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The time TYPE SET after ADR-0029. <c>Instant</c> names the timeline point.
/// <c>LocalDateTime</c> names a <c>Date</c> and a <c>Time</c> with no zone.
/// <c>ZonedDate</c> is withdrawn.
/// <para>
/// Every claim here goes through emit and Roslyn compilation, or through
/// analysis on a real module. So a clean verdict means the emitted C# compiles
/// too. Analysis passing is not evidence that it does.
/// </para>
/// </summary>
public class TimeTypeSetTests
{
    // -------------------------------------------------------------------------
    // The two names, and what each one denotes.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each literal spelling round-trips through <c>.Text</c>. The text a value
    /// renders to is the text that spells it back. The <c>verify</c> row is
    /// emitted, compiled AND RUN. So the claim is about the value rather than
    /// about the source text. A row that only compiles asserts nothing about
    /// what it computes.
    /// </summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00.0000000+00:00")]
    [InlineData("Date", "2026-01-01", "2026-01-01")]
    [InlineData("Time", "09:30:00", "09:30:00")]
    [InlineData("LocalDateTime", "2026-01-01T09:30", "2026-01-01T09:30:00")]
    [InlineData("Duration", "P180D", "180.00:00:00")]
    public void EachLiteralSpelling_RendersTheValueItNames(string type, string text, string rendered)
    {
        var entry = Assert.Single(RunnableRows($$"""
            module Test.RoundTrip

            pure Rendered(): String
            {
              return {{type}}("{{text}}").Text

              verify "the literal renders the value it names" {
                () == "{{rendered}}"
              }
            }
            """));

        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        Assert.True(ctx.Outcome == VerifyOutcome.Pass,
            $"`{type}(\"{text}\").Text` reported {ctx.Outcome}: "
            + $"actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message}");
    }

    /// <summary>
    /// The rendered text spells the value back. Each pair above feeds the
    /// spelling its own rendering. So the round trip closes, rather than making
    /// two separate claims about one value.
    /// </summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T00:00:00.0000000+00:00")]
    [InlineData("Date", "2026-01-01")]
    [InlineData("Time", "09:30:00")]
    [InlineData("LocalDateTime", "2026-01-01T09:30:00")]
    [InlineData("Duration", "180.00:00:00")]
    public void TheRenderedText_SpellsTheSameValueBack(string type, string rendered)
    {
        var entry = Assert.Single(RunnableRows($$"""
            module Test.RoundTrip

            pure Same(): Boolean
            {
              return {{type}}("{{rendered}}").Text == "{{rendered}}"

              verify "the rendered text spells the same value" {
                () == true
              }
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
    // A LocalDateTime holds no zone; a zoned text is TRULIC2109 (ADR-0029).
    [InlineData("LocalDateTime", "2026-01-01T09:30", null)]
    [InlineData("LocalDateTime", "2026-01-01T00:00:00Z", DiagnosticCodes.ZonedDateTimeLiteral)]
    [InlineData("LocalDateTime", "2026-01-01T09:30:00+02:00", DiagnosticCodes.ZonedDateTimeLiteral)]
    // Neither refusal is only about the zone. A text that names no date and
    // time at all reaches the same code with the other explanation.
    [InlineData("LocalDateTime", "not a date", DiagnosticCodes.ZonedDateTimeLiteral)]
    [InlineData("Instant", "not a date", DiagnosticCodes.InstantLiteralWithoutOffset)]
    public void ALiteralSpelling_IsRefusedExactlyWhenItsZoneDisagreesWithItsType(
        string type, string text, string? expectedCode)
    {
        var source = $$"""
            module Test.Zones
            pure Value(): {{type}} { return {{type}}("{{text}}") }
            """;
        var module = TrulicParser.Parse(source);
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
        // Line 2 is the function, and the fixture is a generated one-liner.
        // So the literal's column is computable, not merely non-trivial.
        Assert.Equal(2, hit.Location.Line);
        var line = source.Split('\n')[1];
        Assert.Equal(line.IndexOf($"\"{text}\"", StringComparison.Ordinal) + 1, hit.Location.Column);
    }

    /// <summary>
    /// A literal spelling and the target-typed spelling of one value are ONE
    /// rule. So the same text is refused in both, with the same code. Two rules
    /// could agree today and drift tomorrow.
    /// </summary>
    [Fact]
    public void TheSpellingAndTheDeclaredPosition_RefuseTheSameTextWithTheSameCode()
    {
        var spelled = Codes("""
            module Test.Both
            pure Value(): LocalDateTime { return LocalDateTime("2026-01-01T00:00:00Z") }
            """);
        var declared = Codes("""
            module Test.Both
            shape S {
              Label: LocalDateTime
            }
            pure Value(s: S): LocalDateTime {
              return s.Label
            }
            pure Bad(): S {
              return S { Label: "2026-01-01T00:00:00Z" }
            }
            """);

        Assert.Equal([DiagnosticCodes.ZonedDateTimeLiteral], spelled);
        Assert.Equal([DiagnosticCodes.ZonedDateTimeLiteral], declared);
    }

    /// <summary>
    /// Each refusal carries TWO explanations, and they must not collapse into
    /// one. A stated zone takes a different edit from a text that names no date
    /// and time at all. A message that gave one answer
    /// for both would send half its readers to the wrong fix.
    /// </summary>
    [Theory]
    [InlineData("LocalDateTime", "2026-01-01T00:00:00Z", "not a date", "remove the 'Z'")]
    [InlineData("Instant", "2026-01-01T09:30", "not a date", "add 'Z'")]
    public void EachRefusal_NamesWhichOfTheTwoQuestionsFailed(
        string type, string wellFormed, string nonsense, string wellFormedRemedy)
    {
        var first = Assert.Single(Diagnostics(
            $"module Test.Two\npure A(): {type} {{ return {type}(\"{wellFormed}\") }}"),
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var second = Assert.Single(Diagnostics(
            $"module Test.Two\npure A(): {type} {{ return {type}(\"{nonsense}\") }}"),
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
    // TRULIC2107 names the types the author wrote.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The refusal names <c>Instant</c>, never <c>LocalDateTime</c>. A message that
    /// kept the old name would send an author to the wrong type. Those values
    /// do not order against a window at all.
    /// </summary>
    [Fact]
    public void TheTemporalRefusal_NamesInstant()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.Mixed
                pure Op(a: Instant, d: Duration): Boolean { return a >= d }
                """),
            d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);

        Assert.Contains("`Instant >= Duration`", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Compare two `Instant` values", hit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("`LocalDateTime`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    /// <summary>
    /// The remedy names the types the author WROTE, in the order they were
    /// written. A zoneless <c>LocalDateTime</c> reaches this table against a
    /// <c>Duration</c>, and no instant is written there. A remedy that named
    /// one would send the author to a type the source never mentions.
    /// <para>
    /// Each advised comparison also has to LAND. The named type is always a
    /// temporal operand, and every temporal name orders against itself.
    /// </para>
    /// <para>
    /// The first two rows read left-then-right because #793 made <c>Date</c>
    /// and <c>LocalDateTime</c> temporal bases: both operands are temporal now, so
    /// the remedy offers BOTH names rather than only the one the old predicate
    /// recognised.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("a: LocalDateTime, b: Duration", "a >= b", "A `LocalDateTime` and a `Duration`", "Instant")]
    [InlineData("a: Date, b: Duration", "a < b", "A `Date` and a `Duration`", "Instant")]
    [InlineData("a: Instant, b: Duration", "a >= b", "An `Instant` and a `Duration`", "LocalDateTime")]
    public void TheComparisonRemedy_NamesTheOperandsTheAuthorWrote(
        string parameters, string body, string expectedPhrase, string absentType)
    {
        var source = $$"""
            module Test.Remedy
            pure Op({{parameters}}): Boolean { return {{body}} }
            """;

        // The WHOLE set, so a second refusal firing alongside fails here.
        Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], Codes(source));

        var hit = Assert.Single(
            Diagnostics(source), d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);

        Assert.Contains(expectedPhrase, hit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain($"`{absentType}`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
        Assert.Equal(source.Split('\n')[1].IndexOf(body, StringComparison.Ordinal) + 1,
            hit.Location.Column);
    }

    /// <summary>
    /// A zoneless <c>LocalDateTime</c> takes NO arithmetic, so
    /// <c>LocalDateTime + Duration</c> is refused. #793 settled this against
    /// ADR-0029's sort table rather than leaving #796–#798 to rediscover it:
    /// the <c>Duration</c> row promises that TIMELINE arithmetic discharges,
    /// and a <c>LocalDateTime</c> is not on the timeline (#831), so the promise does
    /// not reach the pair and the <c>LocalDateTime</c> row's "arithmetic refuses"
    /// stands. The ADR says which tier each column of that table speaks for.
    /// <para>
    /// Ordering is a different answer, and it stays clean. <c>LocalDateTime</c> IS
    /// a temporal base, and <c>ClassifyTemporalArithmetic</c> carries a defined
    /// row for two values of one civil name. The rule reaches this expression
    /// and permits it. The proof tier still refuses the same ordering.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("a: LocalDateTime, b: Duration", "a + b", true)]
    [InlineData("a: LocalDateTime, b: Duration", "a - b", true)]
    [InlineData("a: LocalDateTime, b: LocalDateTime", "a < b", false)]
    [InlineData("a: LocalDateTime, b: LocalDateTime", "a >= b", false)]
    public void ZonelessArithmetic_IsRefusedAndOrderingIsNot(
        string parameters, string body, bool refused)
    {
        var codes = Codes($$"""
            module Test.Zoneless
            pure Op({{parameters}}): Boolean { let r = {{body}}; return r == r }
            """);

        if (refused)
        {
            Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], codes);
            return;
        }
        Assert.Empty(codes);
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
    /// give. A value compared with its own spelling is <c>&gt;=</c> and not
    /// <c>&lt;</c> itself. A row that only compiled would pass while the
    /// literal lowered to some other value.
    /// </remarks>
    [Theory]
    [InlineData("Duration", ">=", "\"180.00:00:00\"", true)]
    [InlineData("Duration", "<", "\"180.00:00:00\"", false)]
    [InlineData("Instant", ">=", "\"2026-01-01T00:00:00Z\"", true)]
    [InlineData("Instant", "<", "\"2026-01-01T00:00:00Z\"", false)]
    [InlineData("LocalDateTime", ">=", "\"2026-01-01T09:30\"", true)]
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
            {
              return v {{op}} {{literal}};

              verify "a value compared with its own spelling" {
                ({{literal}}) == {{(expected ? "true" : "false")}}
              }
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
    [InlineData("a: Instant, d: Duration", "a >= d", "Instant", "Duration")]
    [InlineData("a: Instant, d: Duration", "d + a", "Duration", "Instant")]
    [InlineData("d: Duration, a: Instant", "d * a", "Duration", "Instant")]
    public void AGenuineMixup_StillReportsTheTemporalRefusal(
        string parameters, string body, string left, string right)
    {
        var source = $$"""
            module Test.Mixup
            pure Op({{parameters}}): Boolean { let r = {{body}}; return r == r }
            """;

        // The WHOLE set, so a second refusal firing alongside fails here.
        Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], Codes(source));

        var hit = Assert.Single(
            Diagnostics(source), d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);
        // The message names the offending operation, with both operand types.
        Assert.Contains($"`{left} ", hit.Message, StringComparison.Ordinal);
        Assert.Contains($" {right}`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
        Assert.Equal(source.Split('\n')[1].IndexOf(body, StringComparison.Ordinal) + 1,
            hit.Location.Column);
    }

    /// <summary>
    /// A literal whose TEXT is no value of the target type keeps its refusal in
    /// operand position too. Target-typing decides which rule applies; it never
    /// waives one.
    /// </summary>
    [Theory]
    [InlineData("Duration", "P1M", DiagnosticCodes.DurationLiteralNotADuration)]
    [InlineData("Instant", "2026-01-01T09:30", DiagnosticCodes.InstantLiteralWithoutOffset)]
    [InlineData("LocalDateTime", "2026-01-01T09:30:00Z", DiagnosticCodes.ZonedDateTimeLiteral)]
    public void ALiteralOperandWithBadText_KeepsItsOwnRefusal(string type, string text, string code)
    {
        var body = $"return v >= \"{text}\";";
        var source = $$"""
            module Test.BadOperand
            pure Compare(v: {{type}}): Boolean { {{body}} }
            """;

        // The WHOLE set: the text rule fires, and TRULIC2107 does NOT.
        Assert.Equal([code], Codes(source));

        var hit = Assert.Single(Diagnostics(source), d => d.Code == code);
        // The message names the offending literal and the type it answers to.
        Assert.Contains(text, hit.Message, StringComparison.Ordinal);
        Assert.Contains($"`{type}`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
        Assert.Equal(source.Split('\n')[1].IndexOf($"\"{text}\"", StringComparison.Ordinal) + 1,
            hit.Location.Column);
    }

    [Theory]
    [InlineData("Instant", "2026-01-01T23:30:00Z", "2026-01-02T00:30:00Z", "2026-01-02T01:30:00Z")]
    [InlineData("LocalDateTime", "2026-01-01T23:30:00", "2026-01-02T00:30:00", "2026-01-02T01:30:00")]
    [InlineData("Time", "09:30:00", "10:30:00", "11:30:00")]
    [InlineData("Duration", "PT30M", "PT1H30M", "PT2H30M")]
    public void ADurationLiteral_FillsTheArgumentOfAdd(string type, string from, string oneLater, string twoLater)
    {
        var rows = RunnableRows($$"""
            module Test.Later

            pure Later(at: {{type}}, one: Boolean): {{type}}
            {
              return one ? at.add("PT1H") : at.add(one ? "PT1H" : "PT2H")

              verify "adds the written duration" {
                ("{{from}}", true) == "{{oneLater}}"
                ("{{from}}", false) == "{{twoLater}}"
              }
            }
            """);

        Assert.Equal(2, rows.Count);
        foreach (var row in rows)
        {
            var ctx = new RecordingRunContext();
            row.Run(ctx);
            Assert.True(ctx.Outcome == VerifyOutcome.Pass, $"actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message}");
        }
    }

    [Theory]
    [InlineData("\"P1M\"", DiagnosticCodes.DurationLiteralNotADuration, "Literal \"P1M\" cannot be a `Duration`")]
    [InlineData("\"PT\" + \"1H\"", DiagnosticCodes.IntrinsicArgumentType, "`\"PT\" + \"1H\"` has type `String`")]
    [InlineData("text", DiagnosticCodes.IntrinsicArgumentType, "`text` has type `String`")]
    public void AnArgumentOfAddThatIsNoDuration_IsRefused(string argument, string code, string reason)
    {
        var source = $$"""
            module Test.Later
            pure Later(at: Instant, text: String): Instant { return at.add({{argument}}) }
            """;

        var refusal = Assert.Single(Diagnostics(source), found =>
            found.Code is DiagnosticCodes.IntrinsicArgumentType or DiagnosticCodes.DurationLiteralNotADuration);
        Assert.Equal(code, refusal.Code);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Silence corpus. TRULIC2109 is a non-overridable band-2 error, so an
    // over-fire refuses a legal program with no way to suppress it.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Legal programs the new rules must stay quiet on. Each one carries a text
    /// that LOOKS like a case the rules refuse. None is refused, because the
    /// position states a different type, or no type at all.
    /// </summary>
    [Theory]
    // An instant text in an `Instant` position stays legal. The rule keys on
    // the declared type, never on the shape of the text.
    [InlineData("pure F(): Instant { return Instant(\"2026-01-01T00:00:00Z\") }")]
    [InlineData("pure F(a: Instant): Boolean { return a >= \"2026-01-01T00:00:00Z\" }")]
    // A plain String holds any text at all. Neither rule reaches it.
    [InlineData("pure F(): String { return \"2026-01-01T00:00:00Z\" }")]
    [InlineData("pure F(s: String): Boolean { return s >= \"2026-01-01T00:00:00Z\" }")]
    [InlineData("pure F(s: String): Boolean { return s == \"2026-01-01T09:30\" }")]
    // Two string literals name no type to read, so the operand rule declines.
    [InlineData("pure F(): Boolean { return \"2026-01-01T00:00:00Z\" == \"2026-01-01T09:30\" }")]
    // A zoneless text in a zoneless position is the accepted case.
    [InlineData("pure F(): LocalDateTime { return LocalDateTime(\"2026-01-01T09:30\") }")]
    [InlineData("pure F(a: LocalDateTime): Boolean { return a >= \"2026-01-01T09:30\" }")]
    // A user declaration of the same name owns that call.
    [InlineData("pure LocalDateTime(t: String): String { return t }\npure F(): String { return LocalDateTime(\"2026-01-01T00:00:00Z\") }")]
    public void TheNewRules_StaySilentOnLegalPrograms(string body)
    {
        Assert.Empty(Codes("module Test.Silence\n" + body));
    }

    /// <summary>
    /// A DOTTED head is never a literal spelling. <c>Classify</c> requires a
    /// bare <c>IdentifierExpr</c>. Reading a dotted head's last segment would
    /// claim <c>Lib.Instant("nope")</c> is a literal on the strength of a name.
    /// <para>
    /// The text is DELIBERATELY no value of the scalar. A rule that DID read
    /// the last segment would refuse here. A well-formed text would make this
    /// vacuous.
    /// </para>
    /// <para>
    /// Every spelling a dotted head takes: a module short name, an <c>as</c>
    /// alias, and the full module path. Trulic admits all three for a directly
    /// imported function, so all three must decline.
    /// </para>
    /// <para>
    /// A plain import also brings the name into the CLAIM set. So these rows
    /// carry two guards, and neither is isolated.
    /// <see cref="ADottedHead_DeclinesEvenWhenNothingClaimsTheName"/> removes
    /// the second guard, so the bare-identifier test is the only thing left.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("L")]
    [InlineData("Test.Lib")]
    public void ADottedHead_IsNeverALiteralSpelling(string qualifier)
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib
            pure Instant(t: String): String { return t }
            pure LocalDateTime(t: String): String { return t }
            pure Duration(t: String): String { return t }
            """);
        var caller = TrulicParser.Parse($$"""
            module Test.Caller
            import Test.Lib as L
            pure UseInstant(): String { return {{qualifier}}.Instant("nope") }
            pure UseLocalDateTime(): String { return {{qualifier}}.LocalDateTime("nope") }
            pure UseDuration(): String { return {{qualifier}}.Duration("nope") }
            """);

        var codes = SemanticAnalyzer.Analyze([lib, caller]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(codes);
    }

    /// <summary>
    /// The dotted-head guard, ISOLATED. A selective <c>import Test.Lib { Other }</c>
    /// does not bring <c>Instant</c> into the claim set, because the claim scan
    /// honours the import list. So the declaration check declines, and
    /// <c>Classify</c>'s bare-identifier test is the only guard left.
    /// <para>
    /// Measured: teaching <c>Classify</c> to read a dotted head's last segment
    /// makes this fixture report TRULIC2105 as well. The sibling theory above
    /// stays green under the same edit, which is why this row exists
    /// separately. The fixture is not a legal program: the selective list does
    /// not admit <c>Instant</c>, so TRULIC2002 refuses the call (#1036).
    /// </para>
    /// </summary>
    [Fact]
    public void ADottedHead_DeclinesEvenWhenNothingClaimsTheName()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib
            pure Instant(t: String): String { return t }
            pure Other(t: String): String { return t }
            """);
        var caller = TrulicParser.Parse("""
            module Test.Caller
            import Test.Lib { Other }
            pure UseInstant(): String { return Test.Lib.Instant("nope") }
            """);

        var codes = SemanticAnalyzer.Analyze([lib, caller]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // The literal spelling declines, so no TRULIC2105. The selective list
        // does not admit `Instant`, so the qualified call names no function
        // this module can see (TRULIC2002, #1036); emitted, it was CS0234.
        Assert.Equal([DiagnosticCodes.UndefinedSymbol], codes);
    }

    /// <summary>
    /// A DECLARATION of a scalar's name owns every call to it, whatever kind of
    /// declaration it is. The literal spelling must decline, because reading
    /// the call as a literal refuses a legal program through a non-overridable
    /// error. TRULIC2105, TRULIC2108 and TRULIC2109 are all band 2, so
    /// <c>trulic.json</c> cannot silence one.
    /// <para>
    /// The KIND is a theory dimension, never a list in a method body. S1 was
    /// caused by a predicate that declined for declaration kinds nobody had
    /// enumerated. A test that enumerates them by hand repeats that cause.
    /// <see cref="EveryNamedDeclarationKind_HasAFixtureOrAStatedReason"/>
    /// derives the axis from the AST. A new kind fails there until it gains a
    /// cell or a reason.
    /// </para>
    /// <para>
    /// The argument text is DELIBERATELY no value of the scalar. A valid text
    /// makes this assertion vacuous. The wrongly-applied rule then finds
    /// nothing to refuse, and the defect stays invisible until emission.
    /// <see cref="ADeclaredCallee_IsStillCalledInTheEmittedCode"/> covers the
    /// other half.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclarationCells))]
    public void ADeclarationOfAScalarsName_OwnsTheCall(string type, string kind)
    {
        var codes = Codes(DeclarationFixture(kind, type));

        // The literal-TEXT codes must not fire for ANY kind. A kind that cannot
        // be called still reports something, such as an undefined call. That is
        // the right answer. Reading the call as a literal is not.
        foreach (var literalCode in LiteralTextCodes)
            Assert.DoesNotContain(literalCode, codes);

        // A kind whose fixture is a legal program must be wholly clean. The
        // rows above cannot then pass by being broken for another reason.
        if (kind == "TypeAliasDeclarationSyntax")
            Assert.Contains(DiagnosticCodes.DuplicateDeclaration, codes);
        else if (CleanKinds.Contains(kind))
            Assert.Empty(codes);
    }

    /// <summary>The three refusals a literal spelling can produce.</summary>
    private static readonly string[] LiteralTextCodes =
    [
        DiagnosticCodes.InstantLiteralWithoutOffset,
        DiagnosticCodes.DurationLiteralNotADuration,
        DiagnosticCodes.ZonedDateTimeLiteral,
    ];

    /// <summary>
    /// The declaration kinds whose fixture is a LEGAL program. The assertion
    /// can then demand silence, not only the absence of a literal refusal.
    /// </summary>
    private static readonly HashSet<string> CleanKinds = new(StringComparer.Ordinal)
    {
        "FunctionDeclarationSyntax", "FunctionDeclarationSyntax.Rejects", "FunctionDeclarationSyntax.Generic",
    };

    /// <summary>
    /// One fixture per declaration kind that can bind a scalar's NAME, keyed by
    /// the syntax view that carries it. The function rows are sub-shapes of one
    /// kind, and each is a separate route by which
    /// <c>CallReturnTypeName</c> declines.
    /// <para>
    /// A shape, entity, union, trait or tag cannot be CALLED, so its fixture
    /// only rebinds the name. The assertion over those rows is the one that
    /// matters anyway: a bound name is never read as a literal.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> DeclarationFixtures =
        new(StringComparer.Ordinal)
        {
            ["FunctionDeclarationSyntax"] = """
                pure {T}(t: String): String { return t; }
                pure F(): String { return {T}("nope"); }
                """,
            // Result-shaped, so no return type indexes for it. The caller
            // declares the same rejection, which auto-propagates.
            ["FunctionDeclarationSyntax.Rejects"] = """
                error TextError { Bad(Text: String) }
                pure {T}(t: String): String
                  rejects TextError
                  check t.Length > 0 rejects TextError.Bad(t)
                {
                  return t;

                  verify "an empty text is refused" {
                    ("") rejects TextError.Bad
                  }
                }
                pure F(): String
                  rejects TextError
                { return {T}("nope"); }
                """,
            ["FunctionDeclarationSyntax.Generic"] = """
                pure {T}(t: String): Option<String> { return Some(t); }
                pure F(): Option<String> { return {T}("nope"); }
                """,
            // The alias owns the call, so the literal rule leaves it to the
            // binder's validating alias-call plan.
            ["TypeAliasDeclarationSyntax"] = """
                type {T}: String
                pure F(): {T} { return {T}("nope"); }
                """,
            ["ShapeDeclarationSyntax"] = """
                shape {T} { Label: String }
                pure F(s: {T}): String { return s.Label; }
                """,
            ["EntityDeclarationSyntax"] = """
                entity {T}(Id) { Id: String }
                pure F(e: {T}): String { return e.Id; }
                """,
            ["UnionDeclarationSyntax"] = """
                union {T} {
                  Held
                  Released
                }
                pure F(u: {T}): Boolean { return u == {T}.Held; }
                """,
            ["EnumDeclarationSyntax"] = """
                enum {T} {
                  Held
                  Released
                }
                pure F(u: {T}): Boolean { return u == {T}.Held; }
                """,
            ["ErrorDeclarationSyntax"] = """
                error {T} { Bad(Text: String) }
                pure F(t: String): String
                  rejects {T}
                  check t.Length > 0 rejects {T}.Bad(t)
                { return t; }
                """,
            ["ConstDeclarationSyntax"] = """
                const {T}: String = "nope"
                pure F(): String { return {T}; }
                """,
            ["TraitDeclarationSyntax"] = """
                trait {T} { Label: String }
                shape Holder { Label: String }
                pure F(h: Holder): String { return h.Label; }
                """,
        };

    /// <summary>
    /// The kinds with no fixture, each with the reason it cannot carry one.
    /// Asserted as an EXACT partition of the derived axis. A kind that gains a
    /// way to bind a scalar name then fails rather than staying uncovered.
    /// </summary>
    private static readonly Dictionary<string, string> DeclarationKindsWithNoFixture =
        new(StringComparer.Ordinal)
        {
            ["ProjectionDeclarationSyntax"] = "names a projection over an event union; no bare call binds it",
            ["TagDeclarationSyntax"] = "written `@Tag(…)`, so a bare call never resolves to it",
        };

    /// <summary>
    /// The declaration kinds the syntax tree HAS, read off the assembly. A
    /// declaration that carries a <c>string? Name</c> can bind a scalar's name.
    /// So it belongs to one of the two tables above.
    /// </summary>
    private static string[] NamedDeclarationKinds() =>
        typeof(Trulic.Compiler.Syntax.Views.DeclarationSyntax).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(Trulic.Compiler.Syntax.Views.DeclarationSyntax).IsAssignableFrom(t))
            .Where(t => t.GetProperty("Name")?.PropertyType == typeof(string))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// The axis is DERIVED, and the derivation is not vacuous. An accessor
    /// that returned nothing would make the theory pass with no cells.
    /// </summary>
    [Fact]
    public void EveryNamedDeclarationKind_HasAFixtureOrAStatedReason()
    {
        var kinds = NamedDeclarationKinds();
        Assert.NotEmpty(kinds);

        // The function sub-shapes key off FunctionDecl, so strip the suffix
        // before comparing against the AST's own record names.
        var covered = DeclarationFixtures.Keys
            .Select(k => k.Split('.')[0])
            .Concat(DeclarationKindsWithNoFixture.Keys)
            .ToHashSet(StringComparer.Ordinal);

        var uncovered = kinds.Where(k => !covered.Contains(k)).ToArray();
        Assert.True(uncovered.Length == 0,
            "Declaration kind(s) with neither a fixture nor a stated reason: "
            + string.Join(", ", uncovered)
            + ". A kind that can bind a scalar's name needs a cell in "
            + "DeclarationFixtures; one that cannot needs a reason in "
            + "DeclarationKindsWithNoFixture.");

        // The other direction: neither table may name a kind the AST lost.
        var phantom = covered.Where(k => !kinds.Contains(k, StringComparer.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.True(phantom.Length == 0,
            "Table entr(ies) naming no AST declaration kind: " + string.Join(", ", phantom));
    }

    public static TheoryData<string, string> DeclarationCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var type in new[] { "Instant", "LocalDateTime", "Duration" })
        {
            foreach (var kind in DeclarationFixtures.Keys.OrderBy(k => k, StringComparer.Ordinal))
                data.Add(type, kind);
        }
        return data;
    }

    private static string DeclarationFixture(string kind, string type) =>
        "module Test.Owned\n" + DeclarationFixtures[kind].Replace("{T}", type);

    /// <summary>
    /// The <c>extern</c> arm of the axis above. An extern module is its own
    /// file, so it cannot ride the theory's single-module fixture.
    /// </summary>
    [Theory]
    [InlineData("Instant")]
    [InlineData("LocalDateTime")]
    [InlineData("Duration")]
    public void AnExternDeclarationOfAScalarsName_OwnsTheCall(string type)
    {
        var module = TrulicParser.Parse($$"""
            extern module Test.Ext impl "Ext.impl.cs"
            public extern {{type}}(t: String): String
              verify "the host implements it" {
                ("nope") == "nope"
              }
            """);
        // A bare extern's synthetic rejection is `ExternFault`; declaring it
        // auto-propagates the call.
        var caller = TrulicParser.Parse($$"""
            module Test.ExtCaller
            import Test.Ext
            pure F(): String
              rejects ExternFault
            { return {{type}}("nope") }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([module, caller]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    /// <summary>
    /// The second failure mode, which analysis cannot see. The
    /// emitter replaces the call to the module's own function with a literal
    /// parse. The program then compiles clean and computes something else. Or
    /// it fails at Roslyn, with the user's <c>rejects</c> contract erased from
    /// the call site. So the claim is checked at emit, and it names the callee.
    /// </summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T00:00:00Z")]
    [InlineData("LocalDateTime", "2026-01-01T09:30")]
    [InlineData("Duration", "P180D")]
    public void ADeclaredCallee_IsStillCalledInTheEmittedCode(string type, string text)
    {
        var source = $$"""
            module Test.Owned

            error TextError {
              Bad(Text: String)
            }

            pure {{type}}(t: String): String
              rejects TextError
              check t.Length > 0 rejects TextError.Bad(t)
            {
              return t

              verify "the declaration answers for its own name" {
                ("{{text}}") == "{{text}}"
              }
              verify "the rejection" {
                ("") rejects TextError.Bad
              }
            }

            pure Use(): String
              rejects TextError
            {
              return {{type}}("{{text}}")

              verify "the call reaches the declaration" {
                () == "{{text}}"
              }
            }
            """;

        CodeGenCompilationTests.AssertEmittedCodeCompiles(source);

        // The emitted body must CALL the declaration, never a parse of the text.
        var emitted = string.Join("\n", CSharpEmitter.Emit(TrulicParser.Parse(source))
            .Select(e => e.SourceText));
        Assert.Contains($"{type}__Body(\"{text}\")", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain($"Parse(\"{text}\"", emitted, StringComparison.Ordinal);

        foreach (var entry in RunnableRows(source))
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            Assert.True(ctx.Outcome == VerifyOutcome.Pass,
                $"{entry.Name}: {ctx.Outcome} actual={ctx.Actual} expected={ctx.Expected}");
        }
    }

    /// <summary>
    /// The verify rows an emitted module carries, ready to run. Analysis must
    /// be clean first. Production aborts before any verify phase runs, so a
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
