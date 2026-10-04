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
/// A <c>Some(&lt;literal&gt;)</c> is the literal one envelope in (#970). The
/// payload reads as the <c>Option</c> element of the slot it fills or the
/// operand it is compared with, through the one owner that narrows a bare
/// literal. Before, the payload took its own host type: <c>Option.Some(0)</c>
/// is an <c>Option&lt;int&gt;</c>, which no <c>Option&lt;T&gt;</c> converts
/// to, so a body comparison was CS0411 and a row over an alias element
/// reported <c>Failed</c> with <c>expected Some(0)</c> / <c>actual Some(0)</c>.
/// </summary>
public class OptionPayloadLiteralE2ETests
{
    /// <summary>
    /// The element axis: every host-mapped number, the one width outside the
    /// numeric ranks (<c>Byte</c>), and an alias over a number. Crossed with
    /// the four positions a payload literal stands in: a body comparison on
    /// each side, a row input, and a row expectation.
    /// </summary>
    public static IEnumerable<object[]> Elements() =>
        [["Byte"], ["Int32"], ["Int64"], ["Integer"], ["Decimal"], ["Age"]];

    [Theory]
    [MemberData(nameof(Elements))]
    public void APayloadLiteral_ReadsAsTheElement_InEveryPosition(string element)
    {
        var entries = CompileManifest($$"""
            module Test.OptionPayload

            type Age: Integer

            pure IsZero(o: Option<{{element}}>): Boolean
              verify "zero" { (Some(0)) == true }
              verify "one" { (Some(1)) == false }
              verify "none" { (None) == false }
            {
              return o == Some(0);
            }

            pure IsZeroFlipped(o: Option<{{element}}>): Boolean
              verify "zero" { (Some(0)) == true }
              verify "one" { (Some(1)) == false }
            {
              return Some(0) == o;
            }

            pure Zero(): Option<{{element}}>
              verify "the envelope" { () == Some(0) }
            {
              return Some(0);
            }
            """);

        Assert.Equal(6, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// The issue's differential: the row over <c>Option&lt;Byte&gt;</c> is
    /// <c>Verified</c>, and the same row with <c>Some(1)</c> is <c>Failed</c>
    /// with the two values rendered. The twin over an alias element is the
    /// row that reported <c>Failed</c> on a true claim.
    /// </summary>
    [Theory]
    [InlineData("""
        module Test.OptionByteRow

        pure First(d: Bytes): Option<Byte>
          verify "the first byte" { (Bytes.FromHex("00ff")) == Some(0) }
          verify "off by one" { (Bytes.FromHex("00ff")) == Some(1) }
        {
          return d.get(0);
        }
        """)]
    [InlineData("""
        module Test.OptionAliasRow

        type Age: Integer

        pure Pick(a: Age): Option<Age>
          verify "the age" { (0) == Some(0) }
          verify "off by one" { (0) == Some(1) }
        {
          return Some(a);
        }
        """)]
    public void ARowExpectation_PassesOnTheValueAndFailsOffIt(string source)
    {
        var entries = CompileManifest(source);

        Assert.Equal(2, entries.Count);
        Assert.Equal(VerifyOutcome.Pass, Run(entries[0]).Outcome);
        var twin = Run(entries[1]);
        Assert.Equal(VerifyOutcome.Fail, twin.Outcome);
        Assert.Equal("Some(1)", twin.Expected);
        Assert.Equal("Some(0)", twin.Actual);
    }

    /// <summary>A negated payload and a text payload read the same way: the
    /// unary minus and the literal spelling a bare operand already takes.</summary>
    [Fact]
    public void ANegatedOrSpelledPayload_ReadsAsTheElement()
    {
        var entries = CompileManifest("""
            module Test.OptionPayloadSpellings

            pure IsMinusSeven(o: Option<Int32>): Boolean
              verify "minus seven" { (Some(-7)) == true }
              verify "seven" { (Some(7)) == false }
            {
              return o == Some(-7);
            }

            pure IsADay(o: Option<Duration>): Boolean
              verify "a day" { (Some("1.00:00:00")) == true }
              verify "an hour" { (Some("01:00:00")) == false }
            {
              return o == Some("1.00:00:00");
            }

            pure IsHexZero(d: Bytes): Boolean
              verify "hex zero" { (Bytes.FromHex("00ff")) == true }
              verify "hex one" { (Bytes.FromHex("01ff")) == false }
            {
              return d.get(0) == Some(0x00);
            }
            """);

        Assert.Equal(6, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// The refusal side of the same rule: a payload that does not spell the
    /// element is the element against the literal's own base, exactly as
    /// <c>count == 1.5</c> over an <c>Integer</c> is. One analyzer, both
    /// spellings, in a body comparison and in a row expectation; the pair
    /// that is accepted stays silent.
    /// </summary>
    [Theory]
    [InlineData("body", "Integer", "1.5", DiagnosticCodes.MismatchedScalarEquality)]
    [InlineData("body", "Decimal", "1.5", null)]
    [InlineData("body", "Duration", "\"not a window\"", DiagnosticCodes.DurationLiteralNotADuration)]
    [InlineData("body", "Duration", "\"180.00:00:00\"", null)]
    [InlineData("row", "Integer", "1.5", DiagnosticCodes.MismatchedScalarEquality)]
    [InlineData("row", "Decimal", "1.5", null)]
    public void APayloadThatDoesNotSpellTheElement_IsRefusedLikeABareLiteral(
        string position, string element, string payload, string? code)
    {
        var source = position switch
        {
            "body" => $$"""
                module Test.OptionPayloadRefusal

                pure Same(o: Option<{{element}}>): Boolean
                  verify "none" { (None) == false }
                {
                  return o == Some({{payload}});
                }
                """,
            "row" => $$"""
                module Test.OptionPayloadRefusal

                pure Pass(o: Option<{{element}}>): Option<{{element}}>
                  verify "the row" { (None) == Some({{payload}}) }
                {
                  return o;
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
        };
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();

        string[] expected = code is null ? [] : [code];
        Assert.Equal(expected, errors);
    }

    private static RecordingRunContext Run(VerifyEntry entry)
    {
        var context = new RecordingRunContext();
        entry.Run(context);
        return context;
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module, [module]).ToList();
        emitted.AddRange(ManifestEmitter.Emit(module, [module]));
        var compilation = CSharpCompilation.Create(
            "OptionPayload_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(
            compilation, pe, emitted, "An Option payload literal emitted C# that does not compile");
        return EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
    }
}
