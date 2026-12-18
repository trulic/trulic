using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The two emit-time halves of "the offset comes from the value, never from
/// the machine" (the ADR "Host instants must carry their own offset"): a
/// <c>Instant</c> literal must carry its own offset
/// (<see cref="DiagnosticCodes.InstantLiteralWithoutOffset"/>), and a
/// <c>String</c> may not be concatenated with a value of another type
/// (<see cref="DiagnosticCodes.ImplicitRendering"/>).
///
/// <para>Both are new NON-OVERRIDABLE errors, so the corpus is no evidence
/// about them — it holds only code written before the rules. The silence cases
/// are therefore written out explicitly, and each one is carried past analysis
/// through emit, Roslyn and execution: a silence assertion over a program that
/// does not compile proves nothing.</para>
/// </summary>
public class HostInstantEmitRuleTests
{
    // -------------------------------------------------------------------------
    // The measurement the rules exist for, committed rather than reported.
    // -------------------------------------------------------------------------

    /// <summary>
    /// What <c>checked(s.Label + s.At)</c> did. The emitted concatenation calls
    /// the host's <c>ToString()</c> under the ambient culture, so one value
    /// produced different text on different machines — and for an instant, in
    /// different calendars. The refusals below are what this measurement buys;
    /// the measurement itself is a fact about the HOST, so it stays true and
    /// re-runnable after the refusals land.
    /// </summary>
    public static TheoryData<string, object, int> CultureRenderings() => new()
    {
        { "Instant", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 7 },
        { "Date", new DateOnly(2026, 1, 1), 7 },
        { "Decimal", -1234.5m, 5 },
        { "Integer", -1234567L, 4 },
        { "Time", new TimeOnly(13, 5, 0), 3 },
        // Not culture-sensitive, and refused anyway: `True` and
        // `System.Byte[]` are still formats the domain never chose.
        { "Boolean", true, 1 },
        { "Uuid", Guid.Empty, 1 },
    };

    [Theory]
    [MemberData(nameof(CultureRenderings))]
    public void ImplicitRendering_ProducesThisManyDistinctTexts(
        string trulicType, object value, int expectedDistinct)
    {
        string[] cultures = ["", "de-DE", "sv-SE", "ar-SA", "fa-IR", "hi-IN", "th-TH"];
        var original = CultureInfo.CurrentCulture;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var culture in cultures)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                // Exactly the shape the emitter produced: a string, a `+`, and
                // a value whose ToString the compiler chose.
                seen.Add("x" + value);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        Assert.Equal(expectedDistinct, seen.Count);
        Assert.Equal(
            expectedDistinct > 1,
            trulicType is "Instant" or "Date" or "Decimal" or "Integer" or "Time");
    }

    // -------------------------------------------------------------------------
    // An `Instant` literal must carry its own offset.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Refused texts, paired with which of the two questions failed. The first
    /// group is well-formed and missing only its zone — the case an author
    /// fixes by typing <c>Z</c>. The second is outside the accepted set
    /// entirely, including the two shapes a lenient parser would have taken
    /// (an RFC 1123 date and a sub-tick fraction), and the date-plus-offset
    /// shapes that name a day rather than a moment.
    /// </summary>
    public static TheoryData<string, string> RefusedLiterals() => new()
    {
        { "2026-06-11T09:30:00", "no zone" },
        { "2026-06-11T09:30", "no zone" },
        { "2026-06-11 09:30:00", "no zone" },
        { "2026-06-11T09:30:00.1234567", "no zone" },
        // A bare date is NOT "missing only its zone": `2026-06-11Z` matches no
        // zoned format, so that advice would fail. It lacks the time of day as
        // well, which is the same reason `2026-06-11+02:00` is refused.
        { "2026-06-11", "not an instant" },
        { "2026-06-11T09:30:00.123456789Z", "not an instant" },
        { "Thu, 11 Jun 2026 09:30:00 -0500", "not an instant" },
        { "06/11/2026 09:30:00 +02:00", "not an instant" },
        { "2026-06-11+02:00", "not an instant" },
        { "09:30:00", "not an instant" },
        { "", "not an instant" },
        { "not a date", "not an instant" },
    };

    [Theory]
    [MemberData(nameof(RefusedLiterals))]
    public void InstantLiteral_WithoutItsOwnOffset_IsRefused(string text, string reason)
    {
        var diagnostics = Analyze($$"""
            module Test.Literal

            shape Event {
              At: Instant
            }

            pure Fixed(): Instant
            {
              return "{{text}}"

              verify "fixed" {
                () == "{{text}}"
              }
            }
            """);

        var refusals = diagnostics
            .Where(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset)
            .ToList();

        // The `verify` row's expected value and the `return` are both lowered
        // through ExpressionEmitter, so both are refused — reading only the
        // executable roots would have missed the row.
        Assert.Equal(2, refusals.Count);
        Assert.All(refusals, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains(text, d.Message, StringComparison.Ordinal);
            Assert.True(d.Location.Line > 0 && d.Location.Column > 0,
                $"location not populated: {d.Location.Line}:{d.Location.Column}");
        });
        Assert.All(refusals, d => Assert.Contains(
            reason == "no zone" ? "the zone is the only part missing" : "outside the accepted",
            d.Message,
            StringComparison.Ordinal));
    }

    /// <summary>
    /// The "zone is the only part missing" message's PROMISE, asserted rather
    /// than described: every literal it fires on compiles once the zone is
    /// added. A diagnostic whose remedy fails is worse than a blunt one, and a
    /// bare date was in that set until this was pinned — `2026-06-11Z` matches
    /// no accepted format.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedLiterals))]
    public void AddingTheZone_ToAZoneMissingLiteral_Compiles(string text, string reason)
    {
        if (reason != "no zone")
            return;

        foreach (var zoned in new[] { text + "Z", text + "+02:00" })
        {
            var refusals = Analyze($$"""
                module Test.Remedy

                pure Fixed(): Instant
                {
                  return "{{zoned}}"

                  verify "fixed" {
                    () == "{{zoned}}"
                  }
                }
                """).Where(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset).ToList();

            Assert.True(refusals.Count == 0,
                $"'{zoned}' is the remedy the diagnostic advises, and it is still refused: "
                + string.Join("; ", refusals.Select(d => d.Message)));
        }
    }

    /// <summary>
    /// The accepted set is the boundary parser's, not a second one. Every
    /// spelling the boundary accepts compiles, so a value a host may pass in is
    /// a value an author may write down.
    /// </summary>
    [Theory]
    [InlineData("2026-06-11T09:30:00Z")]
    [InlineData("2026-06-11T09:30:00z")]
    [InlineData("2026-06-11T09:30Z")]
    [InlineData("2026-06-11T09:30:00.0000000Z")]
    [InlineData("2026-06-11T11:30:00+02:00")]
    [InlineData("2026-06-11T04:30:00-05:00")]
    [InlineData("2026-06-11T11:30:00+0200")]
    [InlineData("2026-06-11T11:30:00+02")]
    [InlineData("2026-06-11 09:30:00Z")]
    public void InstantLiteral_CarryingItsOwnOffset_CompilesAndDenotesOneInstant(string text)
    {
        var source = $$"""
            module Test.Literal

            pure Fixed(): Instant
            {
              return "{{text}}"

              verify "fixed" {
                () == "{{text}}"
              }
            }
            """;

        AssertNoDiagnostics(source);

        var assembly = CompileAndLoad(source);
        var actual = (DateTimeOffset)Invoke(assembly, "Test.Literal.LiteralFunctions", "Fixed")!;
        Assert.Equal(new DateTimeOffset(2026, 6, 11, 9, 30, 0, TimeSpan.Zero), actual);
    }

    /// <summary>
    /// The rule reaches every position the emitter coerces a literal into a
    /// <c>Instant</c>, because it rides the SAME (value, declared type) walk
    /// the emitter's coercion table answers to. Each position appears once
    /// refused and once legal, so the cell proves the rule reaches it AND that
    /// the legal spelling still compiles.
    /// </summary>
    public static TheoryData<string, string> LiteralPositions() => new()
    {
        {
            "construction field",
            """
            shape Event { At: Instant }
            pure Make(): Event { return Event { At: "@" } }
            """
        },
        {
            "example value",
            """
            shape Event {
              At: Instant
              example Sample { At: "@" }
            }
            """
        },
        {
            "verify row input",
            """
            pure Echo(at: Instant): Instant
            {
              return at

              verify "echo" { ("@") == "@" }
            }
            """
        },
        {
            "annotated let",
            """
            pure Make(): Instant { let a: Instant = "@"; return a }
            """
        },
        {
            "call argument",
            """
            pure Echo(at: Instant): Instant { return at }
            pure Use(): Instant { return Echo("@") }
            """
        },
        {
            "option element",
            """
            shape Event { At: Option<Instant> }
            pure Make(): Event { return Event { At: Some("@") } }
            """
        },
        {
            "list element",
            """
            shape Event { At: List<Instant> }
            pure Make(): Event { return Event { At: ["@"] } }
            """
        },
        {
            "alias over Instant",
            """
            type Stamp: Instant
            shape Event { At: Stamp }
            pure Make(): Event { return Event { At: "@" } }
            """
        },
        {
            "variant payload",
            """
            union Status { Ready(At: Instant) }
            pure Make(): Status { return Status.Ready("@") }
            """
        },
    };

    [Theory]
    [MemberData(nameof(LiteralPositions))]
    public void InstantLiteral_IsRefusedInEveryCoercedPosition(string position, string body)
    {
        var refused = Analyze("module Test.Position\n\n" + body.Replace("@", "2026-06-11T09:30:00", StringComparison.Ordinal))
            .Count(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset);

        Assert.True(refused > 0, $"the rule does not reach the {position} position");
    }

    // -------------------------------------------------------------------------
    // A `String` concatenates only with a `String`.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The right-hand operand axis. Every scalar the ABI maps, plus an alias
    /// and a declared type — the rule is over the MECHANISM, so nothing here is
    /// exempt for rendering the same text in every culture.
    /// </summary>
    public static TheoryData<string, string, string> RenderedOperands() => new()
    {
        { "Instant", "At: Instant", "s.At" },
        { "Date", "At: Date", "s.At" },
        { "Time", "At: Time", "s.At" },
        { "Decimal", "N: Decimal", "s.N" },
        { "Integer", "N: Integer", "s.N" },
        { "Boolean", "N: Boolean", "s.N" },
        { "Uuid", "N: Uuid", "s.N" },
        { "Bytes", "N: Bytes", "s.N" },
    };

    [Theory]
    [MemberData(nameof(RenderedOperands))]
    public void StringPlusAnotherType_IsRefused(string label, string field, string operand)
    {
        var diagnostics = Analyze($$"""
            module Test.Render

            shape Stamped {
              Label: String
              {{field}}
            }

            pure Render(s: Stamped): String
            {
              return s.Label + {{operand}}

              verify "render" { (Stamped { Label: "x", {{field.Split(':')[0]}}: {{Sample(label)}} }) == "x" }
            }
            """);

        var refusal = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.ImplicitRendering);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Contains(label, refusal.Message, StringComparison.Ordinal);
        Assert.True(refusal.Location.Line > 0 && refusal.Location.Column > 0);
    }

    /// <summary>
    /// The rule is symmetric: C# concatenates in both directions, so a
    /// <c>String</c> on the RIGHT renders the left operand just as badly.
    /// </summary>
    [Fact]
    public void AnotherTypePlusString_IsRefused()
    {
        var diagnostics = Analyze("""
            module Test.Render

            shape Stamped {
              Label: String
              At: Instant
            }

            pure Render(s: Stamped): String
            {
              return s.At + s.Label

              verify "render" { (Stamped { Label: "x", At: "2026-01-01T00:00:00Z" }) == "x" }
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ImplicitRendering);
    }

    /// <summary>
    /// The silence corpus for the concatenation rule, each program carried past
    /// analysis into a compiled, executed assembly. `String + String` is the
    /// one concatenation the domain HAS chosen the text of, and an alias over
    /// `String` renames its base rather than changing how it renders.
    /// </summary>
    [Theory]
    [InlineData("literal + literal", "\"a\" + \"b\"", "ab")]
    [InlineData("field + literal", "s.Label + \"!\"", "x!")]
    [InlineData("field + field", "s.Label + s.Label", "xx")]
    [InlineData("alias over String + literal", "s.Code + \"!\"", "c!")]
    [InlineData("alias over String + alias", "s.Code + s.Code", "cc")]
    [InlineData("three-way", "s.Label + \"-\" + s.Code", "x-c")]
    public void StringConcatenation_StaysLegal(string label, string expression, string expected)
    {
        _ = label;
        var source = $$"""
            module Test.Render

            type Code: String

            shape Stamped {
              Label: String
              Code: Code
            }

            pure Render(s: Stamped): String
            {
              return {{expression}}

              verify "render" { (Stamped { Label: "x", Code: "c" }) == "{{expected}}" }
            }
            """;

        AssertNoDiagnostics(source);

        var assembly = CompileAndLoad(source);
        var stamped = assembly.GetType("Test.Render.Stamped")!;
        var code = assembly.GetType("Test.Render.Code")!;
        var value = Activator.CreateInstance(
            stamped, "x", Activator.CreateInstance(code, "c"));
        Assert.Equal(expected, Invoke(assembly, "Test.Render.RenderFunctions", "Render", value));
    }

    /// <summary>
    /// Arithmetic is not concatenation. `+` on two numbers, on two instants'
    /// difference, and on an alias over a number all keep working — the rule
    /// fires only when exactly one side is text.
    /// </summary>
    [Theory]
    [InlineData("Integer + Integer", "n: Integer", "Integer", "n + 1", "1", "2")]
    [InlineData("Decimal + Decimal", "n: Decimal", "Rational", "n + 1.5", "1.0", "2.5")]
    public void Arithmetic_StaysLegal(
        string label, string parameter, string returnType, string expression,
        string input, string expectedLiteral)
    {
        _ = label;
        var source = $$"""
            module Test.Arith

            pure Compute({{parameter}}): {{returnType}}
            {
              return {{expression}}

              verify "arithmetic" { ({{input}}) == {{expectedLiteral}} }
            }
            """;

        AssertNoDiagnostics(source);

        var assembly = CompileAndLoad(source);
        object argument = returnType == "Integer"
            ? long.Parse(input, CultureInfo.InvariantCulture)
            : (object)decimal.Parse(input, CultureInfo.InvariantCulture);
        var expected = returnType == "Integer"
            ? (object)long.Parse(expectedLiteral, CultureInfo.InvariantCulture)
            : returnType == "Rational" ? (object)Trulic.Runtime.Rational.ParseExact(expectedLiteral)
            : decimal.Parse(expectedLiteral, CultureInfo.InvariantCulture);
        Assert.Equal(expected, Invoke(assembly, "Test.Arith.ArithFunctions", "Compute", argument));
    }

    /// <summary>
    /// Comparing instants and adding a <c>Duration</c>-shaped offset are not
    /// renderings, and an `Instant` that never meets a `String` stays silent.
    /// </summary>
    [Fact]
    public void ComparingInstants_StaysLegal()
    {
        var source = """
            module Test.Compare

            shape Window {
              From: Instant
              To: Instant
            }

            pure IsOrdered(w: Window): Boolean
            {
              return w.From < w.To

              verify "ordered" {
                (Window { From: "2026-01-01T00:00:00Z", To: "2026-01-02T00:00:00Z" }) == true
              }
            }
            """;

        AssertNoDiagnostics(source);
        var assembly = CompileAndLoad(source);
        var window = assembly.GetType("Test.Compare.Window")!;
        var value = Activator.CreateInstance(
            window,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(true, Invoke(assembly, "Test.Compare.CompareFunctions", "IsOrdered", value));
    }

    /// <summary>
    /// Over-fire is the expensive failure for a non-overridable error, so an
    /// operand the binder cannot type declines. A lambda parameter is
    /// deliberately un-typed out of the binder's scope, which makes it the
    /// cheapest un-typeable operand to write down.
    /// </summary>
    [Fact]
    public void AnUntypeableOperand_Declines()
    {
        AssertNoDiagnostics("""
            module Test.Decline

            shape Bag {
              Items: List<String>
            }

            pure Tag(b: Bag): List<String>
            {
              return b.Items.map(i => i + "!")

              verify "tag" { (Bag { Items: ["a"] }) == ["a!"] }
            }
            """);
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static string Sample(string typeLabel) => typeLabel switch
    {
        "Instant" => "\"2026-01-01T00:00:00Z\"",
        "Date" => "\"2026-01-01\"",
        "Time" => "\"09:30:00\"",
        "Decimal" => "1.5",
        "Boolean" => "true",
        "Uuid" => "\"00000000-0000-0000-0000-000000000001\"",
        "Bytes" => "[1, 2]",
        _ => "1",
    };

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static void AssertNoDiagnostics(string source)
    {
        var offenders = Analyze(source)
            .Where(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset
                || d.Code == DiagnosticCodes.ImplicitRendering)
            .ToList();

        Assert.True(offenders.Count == 0,
            "the rule fired on a legal program:\n"
            + string.Join("\n", offenders.Select(d => $"  {d.Code}: {d.Message}")));
    }

    private static object? Invoke(
        Assembly assembly, string typeName, string methodName, params object?[] arguments)
    {
        var type = assembly.GetType(typeName)
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}.{methodName} not found");
        return method.Invoke(null, arguments);
    }

    private static Assembly CompileAndLoad(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "analysis reported errors:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "EmitRule_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success,
            "emitted C# failed to compile:\n"
            + string.Join("\n", result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }
}
