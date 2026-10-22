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
/// literal.
/// </summary>
public class OptionPayloadLiteralE2ETests
{
    /// <summary>
    /// The element axis: every host-mapped number and the one width outside
    /// the numeric ranks (<c>Byte</c>), crossed with the four positions a
    /// payload literal stands in: a body comparison on each side, a row
    /// input, and a row expectation. An alias element has its own cells
    /// below: a slot pins it, a comparison takes it, and a comparison over a
    /// constrained alias refuses it.
    /// </summary>
    public static IEnumerable<object[]> Elements() =>
        [["Byte"], ["Int32"], ["Int64"], ["Integer"], ["Decimal"]];

    [Theory]
    [MemberData(nameof(Elements))]
    public void APayloadLiteral_ReadsAsTheElement_InEveryPosition(string element)
    {
        var entries = CompileManifest($$"""
            module Test.OptionPayload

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
    /// The operand-form axis for a body comparison: how the <c>Option</c>
    /// operand's type is resolved decides whether the payload has an element
    /// to read, and the rewrite before emission rebuilds some of these forms.
    /// Each form runs a true row and a false row. Omitted cells: a lambda
    /// parameter and a match-arm binder, which the binder types the same way
    /// as a parameter and the rewrite leaves alone.
    /// </summary>
    [Theory]
    [InlineData("identifier", "o: Option<Byte>", "o", "Some(0)", "Some(1)")]
    [InlineData("bytes-member", "d: Bytes", "d.get(0)", "Bytes.FromHex(\"00ff\")", "Bytes.FromHex(\"01ff\")")]
    [InlineData("call", "b: Byte", "Wrap(b)", "0", "1")]
    [InlineData("ufcs-call", "b: Byte", "b.Wrap()", "0", "1")]
    [InlineData("alias-over-option", "m: MaybeByte", "m", "Some(0)", "Some(1)")]
    [InlineData("field", "s: Slot", "s.Maybe", "Slot { Maybe: Some(0) }", "Slot { Maybe: Some(1) }")]
    public void APayloadLiteral_ReadsTheElement_ThroughEveryOperandForm(
        string form, string parameter, string operand, string zero, string one)
    {
        _ = form;
        var entries = CompileManifest($$"""
            module Test.OptionPayloadForms

            type MaybeByte: Option<Byte>

            shape Slot {
              Maybe: Option<Byte>
            }

            pure Wrap(b: Byte): Option<Byte>
              verify "wraps" { (0) == Some(0) }
            {
              return Some(b);
            }

            pure IsZero({{parameter}}): Boolean
              verify "zero" { ({{zero}}) == true }
              verify "one" { ({{one}}) == false }
            {
              return {{operand}} == Some(0);
            }
            """);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// An alias element in a slot is pinned to the alias, so the row compares
    /// two <c>Option&lt;Age&gt;</c> values and answers by value.
    /// </summary>
    [Fact]
    public void AnAliasElement_IsPinnedInASlot()
    {
        var entries = CompileManifest("""
            module Test.OptionAliasSlot

            type Age: Integer

            pure Pass(o: Option<Age>): Option<Age>
              verify "zero" { (Some(0)) == Some(0) }
              verify "one" { (Some(1)) == Some(0) }
            {
              return o;
            }

            pure Zero(): Option<Age>
              verify "the envelope" { () == Some(0) }
            {
              return Some(0);
            }
            """);

        Assert.Equal(3, entries.Count);
        Assert.Equal(VerifyOutcome.Pass, Run(entries[0]).Outcome);
        var twin = Run(entries[1]);
        Assert.Equal(VerifyOutcome.Fail, twin.Outcome);
        Assert.Equal("Some(0)", twin.Expected);
        Assert.Equal("Some(1)", twin.Actual);
        Assert.Equal(VerifyOutcome.Pass, Run(entries[2]).Outcome);
    }

    /// <summary>
    /// A payload against an unconstrained alias element takes the alias, as a
    /// constant takes the other operand's type (§3.3), and the comparison
    /// answers by value. A text payload over an alias of <c>String</c> takes
    /// the alias the same way.
    /// </summary>
    [Theory]
    [InlineData("Age", "Some(0)", "Some(1)", "o == Some(0)")]
    [InlineData("Age", "Some(0)", "Some(1)", "Some(0) == o")]
    [InlineData("Name", "Some(\"x\")", "Some(\"y\")", "o == Some(\"x\")")]
    public void AnUnconstrainedAliasElement_IsAcceptedInAComparison(
        string element, string equal, string unequal, string comparison)
    {
        var entries = CompileManifest($$"""
            module Test.OptionAliasAccepted

            type Age: Integer

            type Name: String

            pure Matches(o: Option<{{element}}>): Boolean
              verify "equal" { ({{equal}}) == true }
              verify "unequal" { ({{unequal}}) == false }
              verify "none" { (None) == false }
            {
              return {{comparison}};
            }
            """);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// A comparison with a constrained alias element is refused as the bare
    /// spelling is: <c>a == 0</c> over an <c>Adult</c> is <c>TRULIC2094</c>,
    /// because the literal has not passed the alias's check, and
    /// <c>o == Some(0)</c> over an <c>Option&lt;Adult&gt;</c> is the same
    /// literal one envelope in. Without the refusal the conversion ran the
    /// check and threw on every call, <c>None</c> included. A <c>Some</c>
    /// built from a declared value, <c>Some(a) == Some(0)</c>, converts the
    /// same payload and threw the same way.
    /// </summary>
    [Theory]
    [InlineData("Adult", "18", "o == Some(0)")]
    [InlineData("Adult", "18", "o != Some(0)")]
    [InlineData("Adult", "18", "Some(a) == Some(0)")]
    [InlineData("Flag", "0", "o == Some(0)")]
    [InlineData("Flag", "0", "o == Some(0x00)")]
    public void AConstrainedAliasElement_IsRefusedInAComparison(
        string element, string witness, string comparison)
    {
        var module = TrulicParser.Parse($$"""
            module Test.OptionAliasComparison

            type Adult: Integer
              check value >= 18 rejects TooYoung

            type Flag: Byte
              check value <= 1 rejects NotAFlag

            pure IsZero(o: Option<{{element}}>, a: {{element}}): Boolean
              verify "none" { (None, {{witness}}) == false }
            {
              return {{comparison}};
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();

        Assert.Equal([DiagnosticCodes.AliasBaseComparison], errors);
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
    /// unary minus and the literal spelling a bare operand already takes. A
    /// hexadecimal literal reads as a number wherever a whole number does,
    /// bare against a <c>Decimal</c> included, where it keeps its own spelling
    /// (a <c>0xFFm</c> is not C#).</summary>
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

            pure IsFullHex(p: Decimal): Boolean
              verify "full" { (255) == true }
              verify "one" { (1) == false }
            {
              return p == 0xFF;
            }
            """);

        Assert.Equal(8, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// The refusal side of the same rule: a payload that does not spell the
    /// element is the element against the literal's own base, exactly as
    /// <c>count == 1.5</c> over an <c>Integer</c> is. One analyzer, both
    /// spellings, in a body comparison and in a row expectation; the pair
    /// that is accepted stays silent. A whole number the element's host
    /// type cannot hold, <c>Some(300)</c> over an <c>Option&lt;Byte&gt;</c>,
    /// is refused too: the payload is converted to the element, where the
    /// bare <c>b == 300</c> compares two values. The exact bounds are
    /// accepted (#1160). A fractional payload past <c>Decimal</c> is the
    /// same crossing.
    /// </summary>
    [Theory]
    [InlineData("body", "Integer", "1.5", DiagnosticCodes.MismatchedScalarEquality)]
    [InlineData("body", "Decimal", "1.5", null)]
    [InlineData("body", "Duration", "\"not a window\"", DiagnosticCodes.DurationLiteralNotADuration)]
    [InlineData("body", "Duration", "\"180.00:00:00\"", null)]
    [InlineData("row", "Integer", "1.5", DiagnosticCodes.MismatchedScalarEquality)]
    [InlineData("row", "Decimal", "1.5", null)]
    [InlineData("body", "Byte", "300", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Byte", "-1", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Byte", "0x100", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Byte", "-0x01", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Byte", "255", null)]
    [InlineData("body", "Int32", "3000000000", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Int32", "-2147483648", null)]
    [InlineData("body", "Integer", "9223372036854775808", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("body", "Decimal", "79228162514264337593543950336.0", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("row", "Byte", "300", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("row", "Int32", "3000000000", DiagnosticCodes.OptionPayloadOutsideElementRange)]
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

    /// <summary>
    /// A claim row is a slot: its expectation is target-typed by the subject,
    /// so <c>(a) == Some(0)</c> over an <c>Option&lt;Age&gt;</c> is accepted in
    /// every claim kind, as the bare <c>(a) == 0</c> over an <c>Age</c> is.
    /// Only a body comparison crosses the alias boundary.
    /// </summary>
    [Theory]
    [InlineData("verify \"zero\" { (0) == Some(0) }")]
    [InlineData("verify \"zero\" forall (a: Age) { (a) == Some(0) }")]
    [InlineData("verify \"zero\" forall (a: Age) where a >= 0 { (a) == Some(0) }")]
    public void AnAliasElement_IsAcceptedInEveryClaimKind(string row)
    {
        var module = TrulicParser.Parse($$"""
            module Test.OptionAliasClaim

            type Age: Integer

            pure Pick(a: Age): Option<Age>
              verify "smoke" { (1) == Some(1) }
              {{row}}
            {
              return Some(a);
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();

        Assert.Equal([], errors);
    }

    /// <summary>
    /// The refusal names the operand as written, the compared type, the
    /// element's range and the comparison's position, so a reader can find
    /// and repair it.
    /// </summary>
    [Fact]
    public void ARefusedPayload_NamesTheOperandTheTypeAndTheRange()
    {
        var module = TrulicParser.Parse("""
            module Test.OptionPayloadRangeMessage

            type Flag: Byte
              check value <= 1 rejects NotAFlag

            pure Wide(o: Option<Byte>, f: Option<Flag>, n: Option<Int32>): Boolean
              verify "none" { (None, None, None) == false }
            {
              return o == Some(300) || Some(-0x01) == f || n != Some(3000000000);
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .OrderBy(d => d.Location.Column)
            .ToList();

        Assert.Equal(3, errors.Count);
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.OptionPayloadOutsideElementRange, d.Code));
        Assert.Equal(
            "`Some(300)` is compared with `Option<Byte>`; a `Byte` holds 0 to 255, so the "
            + "payload cannot fill it. Write a payload in that range.",
            errors[0].Message);
        Assert.Equal((9, 10), (errors[0].Location.Line, errors[0].Location.Column));
        Assert.Equal(
            "`Some(-0x01)` is compared with `Option<Flag>`; `Flag` is a `Byte`, which holds "
            + "0 to 255, so the payload cannot fill it. Write a payload in that range.",
            errors[1].Message);
        Assert.Equal(
            "`Some(3000000000)` is compared with `Option<Int32>`; an `Int32` holds "
            + "-2147483648 to 2147483647, so the payload cannot fill it. Write a payload in that range.",
            errors[2].Message);
    }

    /// <summary>
    /// A payload at the element's exact bound is accepted, emitted and run:
    /// the refusal reads the host range and not a narrower one (#1160). A
    /// whole number past <c>ulong</c> over a <c>Decimal</c> element is a
    /// decimal constant in the comparison and in the row input, not a cast of
    /// an integral token the host cannot read.
    /// </summary>
    [Theory]
    [InlineData("Byte", "255", "Some(255)", "Some(0)")]
    [InlineData("Int32", "2147483647", "Some(2147483647)", "Some(0)")]
    [InlineData("Int32", "-2147483648", "Some(-2147483648)", "Some(0)")]
    [InlineData("Decimal", "20000000000000000000", "Some(20000000000000000000)", "Some(0)")]
    [InlineData("Decimal", "-20000000000000000000", "Some(-20000000000000000000)", "Some(0)")]
    public void APayloadAtTheElementsBound_Runs(string element, string payload, string equal, string unequal)
    {
        var entries = CompileManifest($$"""
            module Test.OptionPayloadBound

            pure AtBound(o: Option<{{element}}>): Boolean
              verify "equal" { ({{equal}}) == true }
              verify "unequal" { ({{unequal}}) == false }
              verify "none" { (None) == false }
            {
              return o == Some({{payload}});
            }
            """);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>
    /// A nested payload reads one <c>Option</c> layer per <c>Some</c>, so
    /// <c>Some(Some(300))</c> over an <c>Option&lt;Option&lt;Byte&gt;&gt;</c>
    /// is refused as <c>Some(300)</c> over an <c>Option&lt;Byte&gt;</c> is,
    /// and <c>Some(Some(1.5))</c> over an <c>Option&lt;Option&lt;Integer&gt;&gt;</c>
    /// is <c>TRULIC2116</c>; a nested payload that fits runs.
    /// </summary>
    [Theory]
    [InlineData("Byte", "Some(Some(300))", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("Integer", "Some(Some(1.5))", DiagnosticCodes.MismatchedScalarEquality)]
    public void ANestedPayload_ReadsTheInnermostElement(string element, string operand, string code)
    {
        var module = TrulicParser.Parse($$"""
            module Test.OptionPayloadNested

            pure Same(o: Option<Option<{{element}}>>): Boolean
              verify "none" { (None) == false }
            {
              return o == {{operand}};
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();

        Assert.Equal([code], errors);
    }

    [Fact]
    public void ANestedPayloadThatFits_Runs()
    {
        var entries = CompileManifest("""
            module Test.OptionPayloadNestedRun

            pure IsZero(o: Option<Option<Byte>>): Boolean
              verify "zero" { (Some(Some(0))) == true }
              verify "one" { (Some(Some(1))) == false }
              verify "inner none" { (Some(None)) == false }
              verify "none" { (None) == false }
            {
              return o == Some(Some(0));
            }
            """);

        Assert.Equal(4, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry).Outcome));
    }

    /// <summary>A payload a constrained alias element cannot hold is refused
    /// for its range alone, in a body and in a row: it cannot be built, so
    /// the alias rule has nothing to judge (#1160).</summary>
    [Theory]
    [InlineData("return o == Some(300);", "")]
    [InlineData("return o;", "verify \"wide\" { (None) == Some(300) }")]
    public void APayloadAConstrainedAliasElementCannotHold_IsRefusedOnce(string body, string row)
    {
        var module = TrulicParser.Parse($$"""
            module Test.OptionAliasRange

            type Flag: Byte
              check value <= 1 rejects NotAFlag

            pure Wide(o: Option<Flag>): Option<Flag>
              verify "none" { (None) == None }
              {{row}}
            {
              {{body}}
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();

        Assert.Equal([DiagnosticCodes.OptionPayloadOutsideElementRange], errors);
    }

    /// <summary>A payload that does not spell an alias element is the
    /// element's base against the literal's own, one refusal and not two.</summary>
    [Fact]
    public void APayloadThatDoesNotSpellAnAliasElement_IsRefusedOnce()
    {
        var module = TrulicParser.Parse("""
            module Test.OptionAliasFraction

            type Age: Integer

            pure IsHalf(o: Option<Age>): Boolean
              verify "none" { (None) == false }
            {
              return o == Some(1.5);
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();

        Assert.Equal([DiagnosticCodes.MismatchedScalarEquality], errors);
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
