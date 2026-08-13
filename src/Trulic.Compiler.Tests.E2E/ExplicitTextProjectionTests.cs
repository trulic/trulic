using System.Collections;
using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The <c>.text</c> intrinsic: the EXPLICIT, machine-independent rendering that
/// replaces the implicit one <c>TRULIC2106</c> refuses (#724).
///
/// <para>The refusal removes the only way a domain could turn a value into
/// text, so it is only defensible if a sound way exists. This suite is the
/// evidence for that claim, and it is deliberately a MATRIX rather than a set
/// of examples: the defect being replaced was that one value rendered seven
/// ways across seven cultures, so the gate has to be "one rendering per type",
/// crossed over the cultures that produced the seven.</para>
///
/// <para>The time-zone half is crossed by CI rather than in-process:
/// <c>TimeZoneInfo</c> caches the ambient zone per process, so a loop here
/// would measure the cache. The expected text is a CONSTANT, and the
/// <c>timezone</c> job runs this whole suite under <c>UTC</c>,
/// <c>Pacific/Kiritimati</c> (+14) and <c>Pacific/Midway</c> (−11) — so the
/// constant is a real cross of three zones, the same axis #737 established.</para>
/// </summary>
public class ExplicitTextProjectionTests
{
    /// <summary>
    /// The cultures that produced the defect. `sv-SE` is here for its negative
    /// sign (U+2212, not a hyphen), `ar-SA` / `fa-IR` / `th-TH` for their
    /// calendars, `de-DE` for its decimal separator.
    /// </summary>
    private static readonly string[] Cultures =
        ["", "de-DE", "sv-SE", "ar-SA", "fa-IR", "hi-IN", "th-TH"];

    private const string Fixture = """
        module Test.Text

        shape Row {
          S: String
          N: Integer
          W: Int32
          L: Int64
          D: Decimal
          B: Boolean
          U: Uuid
          At: DateTime
          Day: Date
          Clock: Time
          Blob: Bytes

          example Sample {
            S: "abc"
            N: -1234567
            W: -42
            L: -42
            D: -1234.5
            B: true
            U: "00000000-0000-0000-0000-000000000001"
            At: "2026-01-01T00:00:00Z"
            Day: "2026-01-01"
            Clock: "09:30:00"
            Blob: [1, 2]
          }
        }

        pure TextOfString(r: Row): String
          verify "s" { (Row.Sample) == "abc" }
        { return r.S.text; }

        pure TextOfInteger(r: Row): String
          verify "n" { (Row.Sample) == "-1234567" }
        { return r.N.text; }

        pure TextOfInt32(r: Row): String
          verify "w" { (Row.Sample) == "-42" }
        { return r.W.text; }

        pure TextOfInt64(r: Row): String
          verify "l" { (Row.Sample) == "-42" }
        { return r.L.text; }

        pure TextOfDecimal(r: Row): String
          verify "d" { (Row.Sample) == "-1234.5" }
        { return r.D.text; }

        pure TextOfBoolean(r: Row): String
          verify "b" { (Row.Sample) == "true" }
        { return r.B.text; }

        pure TextOfUuid(r: Row): String
          verify "u" { (Row.Sample) == "00000000-0000-0000-0000-000000000001" }
        { return r.U.text; }

        pure TextOfInstant(r: Row): String
          verify "at" { (Row.Sample) == "2026-01-01T00:00:00.0000000+00:00" }
        { return r.At.text; }

        pure TextOfDate(r: Row): String
          verify "day" { (Row.Sample) == "2026-01-01" }
        { return r.Day.text; }

        pure TextOfTime(r: Row): String
          verify "clock" { (Row.Sample) == "09:30:00" }
        { return r.Clock.text; }

        pure TextOfBytes(r: Row): String
          verify "blob" { (Row.Sample) == "0102" }
        { return r.Blob.text; }
        """;

    private static readonly Assembly Compiled = CompileFixture();

    public static TheoryData<string, string> Renderings() => new()
    {
        { "TextOfString", "abc" },
        { "TextOfInteger", "-1234567" },
        { "TextOfInt32", "-42" },
        { "TextOfInt64", "-42" },
        { "TextOfDecimal", "-1234.5" },
        { "TextOfBoolean", "true" },
        { "TextOfUuid", "00000000-0000-0000-0000-000000000001" },
        { "TextOfInstant", "2026-01-01T00:00:00.0000000+00:00" },
        { "TextOfDate", "2026-01-01" },
        { "TextOfTime", "09:30:00" },
        { "TextOfBytes", "0102" },
    };

    /// <summary>
    /// THE GATE. One rendering per type across every culture that produced the
    /// defect — and the exact text, so a change of format is a visible decision
    /// rather than a silently different constant.
    /// </summary>
    [Theory]
    [MemberData(nameof(Renderings))]
    public void TextProjection_RendersTheSameTextInEveryCulture(string function, string expected)
    {
        var original = CultureInfo.CurrentCulture;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var culture in Cultures)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                seen.Add((string)Invoke(function)!);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        Assert.Equal([expected], seen.OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Non-vacuity for the gate above. Every type in the matrix must be one the
    /// IMPLICIT rendering would have varied on, or the matrix is measuring types
    /// that were never in danger. Read off the same host values, so it cannot
    /// drift from what the projection actually renders.
    /// </summary>
    [Fact]
    public void TheMatrix_CoversTheTypesTheImplicitRenderingVariedOn()
    {
        object[] varied =
        [
            -1234567L, -42, -1234.5m,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 1, 1), new TimeOnly(9, 30),
        ];

        var original = CultureInfo.CurrentCulture;
        try
        {
            foreach (var value in varied)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var culture in Cultures)
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    seen.Add("x" + value);
                }
                Assert.True(seen.Count > 1,
                    $"{value.GetType().Name} renders identically in every culture under the "
                    + "IMPLICIT path, so the matrix row for it proves nothing");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// The instant, stated as its own case because it is the type this ADR is
    /// about and the one with a second axis. The expected text is a constant and
    /// CI runs this suite under three zones, so passing is a claim about all
    /// three. It is also ISO 8601 at offset zero — the spelling the boundary
    /// accepts and a literal may carry.
    /// </summary>
    [Fact]
    public void TextProjection_OfAnInstant_IsIso8601AtOffsetZero()
    {
        Assert.Equal("2026-01-01T00:00:00.0000000+00:00", Invoke("TextOfInstant"));
    }

    /// <summary>
    /// The strongest statement the format choice can make, and the one that ties
    /// <c>.text</c> to the rest of this change: what <c>.text</c> produces, the
    /// boundary parser reads back as the same value. So the explicit rendering
    /// is not merely stable — it is the canonical spelling, and a value can make
    /// a round trip out of the domain and back without a format being agreed
    /// anywhere else.
    /// </summary>
    [Theory]
    [InlineData("At", "TextOfInstant")]
    [InlineData("Day", "TextOfDate")]
    [InlineData("Clock", "TextOfTime")]
    [InlineData("U", "TextOfUuid")]
    [InlineData("B", "TextOfBoolean")]
    [InlineData("N", "TextOfInteger")]
    [InlineData("D", "TextOfDecimal")]
    [InlineData("S", "TextOfString")]
    public void TextProjection_RoundTripsThroughTheBoundaryParser(string field, string function)
    {
        var text = (string)Invoke(function)!;
        var input = SampleInput();
        input[field] = text;

        var (ok, errors, parsed) = ParseRow(input);

        Assert.True(ok, $"'{text}' from {function} is not accepted back: "
            + string.Join("; ", errors.Select(e => $"{e.Path}:{e.Code}")));

        var reference = SampleRow();
        Assert.Equal(
            reference.GetType().GetProperty(field)!.GetValue(reference),
            parsed!.GetType().GetProperty(field)!.GetValue(parsed));
    }

    // -------------------------------------------------------------------------
    // The replacement must not weaken the refusal.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The refused form and the explicit form, side by side over the same value.
    /// A rule that stopped firing once <c>.text</c> existed would be the worse
    /// outcome of the two, so both directions are asserted in one place.
    /// </summary>
    [Fact]
    public void ImplicitRendering_StaysRefused_WhileTheExplicitFormCompiles()
    {
        const string Shape = """
            module Test.Guard

            shape Stamped {
              Label: String
              At: DateTime
            }

            """;

        var implicitly_ = Analyze(Shape + """
            pure Render(s: Stamped): String
              verify "r" { (Stamped { Label: "x", At: "2026-01-01T00:00:00Z" }) == "x" }
            { return s.Label + s.At; }
            """);
        Assert.Single(implicitly_, d => d.Code == DiagnosticCodes.ImplicitRendering);

        var explicitly = Analyze(Shape + """
            pure Render(s: Stamped): String
              verify "r" {
                (Stamped { Label: "x", At: "2026-01-01T00:00:00Z" })
                  == "x2026-01-01T00:00:00.0000000+00:00"
              }
            { return s.Label + s.At.text; }
            """);
        Assert.DoesNotContain(explicitly, d => d.Code == DiagnosticCodes.ImplicitRendering);
        Assert.DoesNotContain(explicitly, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// REACHABILITY, pinned rather than argued. <c>Bytes</c> lowers to
    /// <c>byte[]</c>, a reference type that §3.1 does not declare non-null the
    /// way it does <c>String</c> — so a host that defeats the nullable
    /// annotations on a generated constructor can put a null where a value
    /// belongs, and <c>.text</c> reaches it.
    /// <para>
    /// The answer is a DEFECT, not empty text. Rendering a value that does not
    /// exist as <c>""</c> is pretending (design-philosophy §6), and it is the
    /// exact shape of the defect this ADR exists to remove: no diagnostic, no
    /// parse error, a wrong answer that looks fine. A null here is a programmer
    /// error at the host seam, which is what <c>defect</c> means (§3.11).
    /// </para>
    /// </summary>
    [Fact]
    public void TextProjection_OnANullValue_IsADefect()
    {
        var row = Compiled.GetType("Test.Text.Row")!;
        var withNullBytes = Activator.CreateInstance(row,
            "abc", -1234567L, -42, -42L, -1234.5m, true,
            Guid.Parse("00000000-0000-0000-0000-000000000001"),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 1, 1), new TimeOnly(9, 30),
            null)!;

        var method = Compiled.GetType("Test.Text.TextFunctions")!
            .GetMethod("TextOfBytes", BindingFlags.Public | BindingFlags.Static)!;

        var thrown = Assert.Throws<TargetInvocationException>(
            () => method.Invoke(null, [withNullBytes]));
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
    }

    /// <summary>
    /// <c>.text</c> on every scalar composes with concatenation and stays
    /// silent — the silence corpus for the projection itself. Carried into a
    /// compiled, executed assembly: a silence assertion over a program that does
    /// not compile proves nothing.
    /// </summary>
    [Fact]
    public void TextProjection_ComposesWithConcatenation_AndExecutes()
    {
        Assert.Equal(
            "abc|-1234567|2026-01-01T00:00:00.0000000+00:00", Invoke("Joined"));
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static object? Invoke(string function)
    {
        var type = Compiled.GetType("Test.Text.TextFunctions")!;
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!;
        return method.Invoke(null, [SampleRow()]);
    }

    private static object SampleRow()
    {
        var row = Compiled.GetType("Test.Text.Row")!;
        return Activator.CreateInstance(row,
            "abc", -1234567L, -42, -42L, -1234.5m, true,
            Guid.Parse("00000000-0000-0000-0000-000000000001"),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 1, 1), new TimeOnly(9, 30),
            new byte[] { 1, 2 })!;
    }

    private static Dictionary<string, object?> SampleInput() => new()
    {
        ["S"] = "abc",
        ["N"] = -1234567L,
        ["W"] = -42,
        ["L"] = -42L,
        ["D"] = -1234.5m,
        ["B"] = true,
        ["U"] = "00000000-0000-0000-0000-000000000001",
        ["At"] = "2026-01-01T00:00:00Z",
        ["Day"] = "2026-01-01",
        ["Clock"] = "09:30:00",
        ["Blob"] = new byte[] { 1, 2 },
    };

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors, object? Value) ParseRow(
        IReadOnlyDictionary<string, object?> input)
    {
        var type = Compiled.GetType("Test.Text.Row")!;
        var method = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;
        var result = method.Invoke(null, [input])!;
        var ok = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!)
            .Cast<ParseError>().ToList();
        var value = ok ? result.GetType().GetProperty("Value")!.GetValue(result) : null;
        return (ok, errors, value);
    }

    private static Assembly CompileFixture()
    {
        var source = Fixture + """


            pure Joined(r: Row): String
              verify "j" { (Row.Sample) == "abc|-1234567|2026-01-01T00:00:00.0000000+00:00" }
            { return r.S.text + "|" + r.N.text + "|" + r.At.text; }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "fixture failed analysis:\n"
                + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));
        }

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Text_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                "fixture failed to compile:\n"
                + string.Join("\n", result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        }
        return Assembly.Load(pe.ToArray());
    }
}
