using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A verify row's expectation is lifted into the alias its function returns,
/// and the lift VALIDATES: the alias carries a checking conversion from its
/// base. An expectation the alias check refuses therefore throws where a plain
/// mismatch compares.
/// <para>
/// A claim the function cannot satisfy is one the VALUES decide, not one the
/// row failed to run, so an <c>==</c> row reports <c>Failed</c> with the raw
/// expected and actual — the rendering a plain mismatch uses. TWO positions
/// take that rule, and each words the mismatch the way its own position does:
/// a row's own expectation, and a field inside an <c>is { … }</c> pattern.
/// </para>
/// <para>
/// A PAYLOAD field — an <c>emits</c> event's or a <c>rejects</c> member's —
/// does not. Its expectation local is declared at the field's declared type, so
/// a refusal leaves no expectation to compare and the row DECLINES naming the
/// field. That is the answer a construct expectation's alias-typed field
/// already read (<c>probes/961-construct-expectation-alias-field</c>), so the
/// two spellings of one claim no longer answer two ways.
/// </para>
/// <para>
/// A refusal is not a verdict of its own. The row compares the RAW value the
/// author wrote, which is what the comparison did before the lift existed, so
/// the OPERATOR keeps deciding: <c>==</c> reports the mismatch, <c>!=</c> and
/// an ordering answer over the values. Every cell below reads the verdict its
/// merge-base counterpart reads.
/// </para>
/// <para>
/// The scope is a STATEMENT, not a set of exception types. Only the assignment
/// the manifest guards is caught, and everything that assignment can raise says
/// one thing: the row wrote a value the alias does not admit. A refusal, an
/// index inside a <c>check</c>, and a division by the expected value itself all
/// fall back the same way. A row that throws ANYWHERE ELSE reports
/// <c>Unverified</c>: its own call raises the same exception one statement
/// earlier and the row keeps that verdict, which is the line between a claim
/// the values decide and a row that could not run.
/// </para>
/// <para>
/// The guard reaches exactly the conversion the MANIFEST writes — the one-hop
/// lift. A longer alias chain and a construct expectation's alias-typed field
/// are conversions the coercion already spelled into the expectation itself,
/// and both still report <c>Unverified</c>, identically at the merge-base
/// (<c>probes/961-construct-expectation-alias-field</c>). The two cells below
/// pin that boundary rather than leaving a reader to find it.
/// </para>
/// <para>
/// The differential is the point of the file: a true claim, a false claim the
/// alias ACCEPTS and a false claim the alias REFUSES, in each position that
/// moved.
/// <c>BytesValueSemanticsE2ETests.AVerifyRowWhoseVectorIsNotADigest_ReportsFailedWithTheRawVector</c>
/// is the same cell over a <c>Bytes</c> digest alias.
/// </para>
/// </summary>
public class AliasExpectationRefusalE2ETests
{
    private const string AliasRows = """
        module Probe.AliasRows

        type Positive: Integer
          check value > 0 rejects InvalidPositive("must be positive")

        type Name: String
          check value.length > 0 rejects InvalidName("must not be empty")

        shape Ticket {
          Price: Positive
        }

        union OrderEvent {
          Submitted(Total: Positive)
        }

        pure Raw(): Integer
          verify "raw value" { () == 1 }
        {
          return 1;
        }

        pure One(): Positive
          verify "a true claim" {
            () == 1
          }
          verify "a false claim the alias accepts" {
            () == 2
          }
          verify "a computed expectation lands in the alias" {
            () == Raw()
          }
          verify "an inequality the alias refuses" {
            () != -1
          }
          verify "an ordering the alias refuses" {
            () > -1
          }
          verify "a greater-or-equal the alias refuses" {
            () >= -1
          }
          verify "a less-than the alias refuses" {
            () < -1
          }
          verify "a less-or-equal the alias refuses" {
            () <= -1
          }
        {
          return 1;
        }

        pure Label(): Name
          verify "a false claim the alias refuses" {
            () == ""
          }
        {
          return "x";
        }

        pure Cheapest(): Ticket
          verify "a field the alias refuses" {
            () is { Price: 0 }
          }
          verify "a construct expectation the alias refuses" {
            () == Ticket { Price: 0 }
          }
        {
          return Ticket { Price: 1 };
        }

        pure Submit(total: Positive): Positive
          verify "an emitted field the alias accepts" {
            (1) == 1 emits [ OrderEvent.Submitted { Total: 1 } ]
          }
          verify "an emitted field the alias refuses" {
            (1) == 1 emits [ OrderEvent.Submitted { Total: 0 } ]
          }
        {
          emit OrderEvent.Submitted { Total: total };
          return total;
        }
        """;

    /// <summary>A row whose expectation the alias accepts and the function
    /// satisfies still passes: the lift is unchanged where it never
    /// throws.</summary>
    [Fact]
    public void ATrueClaimOverAConstrainedAlias_Passes()
    {
        var row = Run(RowOf("a true claim"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    [Fact]
    public void AComputedConcreteExpectation_LandsInTheResultAlias()
    {
        var row = Run(RowOf("a computed expectation lands in the alias"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>The control cell: an expectation the alias ACCEPTS compares,
    /// so a false claim reports Failed with both values. This row reads the
    /// same at the merge-base.</summary>
    [Fact]
    public void AFalseClaimTheAliasAccepts_ReportsFailedWithTheValues()
    {
        var row = Run(RowOf("a false claim the alias accepts"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal("2", row.Expected);
    }

    /// <summary>The moved cell: an expectation the alias REFUSES reports
    /// Failed with the raw values, where the throwing lift made it
    /// Unverified.</summary>
    [Fact]
    public void AFalseClaimTheAliasRefuses_ReportsFailedWithTheRawValues()
    {
        var row = Run(RowOf("a false claim the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("x", row.Actual);
        Assert.Equal("", row.Expected);
    }

    /// <summary>A refusal is the same false claim in a PATTERN field, and that
    /// position words a failure as the field that missed. The rendering is
    /// stated whole, because the position has one.</summary>
    [Fact]
    public void AFieldExpectationTheAliasRefuses_ReportsFailed()
    {
        var row = Run(RowOf("a field the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("mismatch at Price", row.Actual);
        Assert.Equal("<pattern>", row.Expected);
    }

    /// <summary>The operator decides, not the refusal. Every valid
    /// <c>Positive</c> differs from <c>-1</c>, so the inequality is TRUE and
    /// the row passes, as it does at the merge-base.</summary>
    [Fact]
    public void AnInequalityTheAliasRefuses_Passes()
    {
        var row = Run(RowOf("an inequality the alias refuses"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>The same for an ordering the values satisfy: <c>1</c> is above
    /// <c>-1</c> either way, so both rows pass.</summary>
    [Theory]
    [InlineData("an ordering the alias refuses")]
    [InlineData("a greater-or-equal the alias refuses")]
    public void AnOrderingTheAliasRefuses_AnswersOverTheValues(string block)
    {
        var row = Run(RowOf(block));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// The two operators whose FAILING rendering carries the operator itself,
    /// so the raw value reaches an interpolation hole rather than a bare
    /// argument. Both read what the merge-base reads: <c>1</c> is not below
    /// <c>-1</c>, and the expected side names the operator with the raw value.
    /// </summary>
    [Theory]
    [InlineData("a less-than the alias refuses", "< -1")]
    [InlineData("a less-or-equal the alias refuses", "<= -1")]
    public void AnOrderingTheAliasRefuses_RendersTheOperatorWithTheRawValue(
        string block, string expected)
    {
        var row = Run(RowOf(block));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal(expected, row.Expected);
    }

    /// <summary>
    /// The third position: an <c>emits</c> event's field. It DECLINES, naming
    /// the field and the alias's own refusal.
    /// <para>
    /// A payload field is a target-typed position — the expectation local is
    /// declared at the field's type — so when the alias refuses the value there
    /// is no expectation to compare against, and reporting a mismatch would
    /// state that the actual differs from a value the language will not
    /// represent. This is the same answer
    /// <see cref="AConstructExpectationWhoseFieldTheAliasRefuses_StaysUnverified"/>
    /// already read one spelling over: the boundary that made two spellings of
    /// one claim answer two ways is gone for this position.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEmittedFieldTheAliasRefuses_DeclinesNamingTheField()
    {
        var row = Run(RowOf("an emitted field the alias refuses"));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
        Assert.StartsWith("events[0].Total states a value the slot refused: ", row.Message);
    }

    /// <summary>The control for the position above: an emitted field the alias
    /// accepts still compares, and a true claim over it passes.</summary>
    [Fact]
    public void AnEmittedFieldTheAliasAccepts_Passes()
    {
        var row = Run(RowOf("an emitted field the alias accepts"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// The boundary, pinned rather than described. The guard reaches the
    /// conversion the MANIFEST writes, and a construct expectation spells its
    /// own field conversion, so the same claim answers two ways: the pattern
    /// spelling reports the mismatch, and the construct spelling reports
    /// Unverified. Both read that way at the merge-base too, so the boundary is
    /// pre-existing rather than something this change drew
    /// (<c>probes/961-construct-expectation-alias-field</c>).
    /// </summary>
    [Fact]
    public void AConstructExpectationWhoseFieldTheAliasRefuses_StaysUnverified()
    {
        var pattern = Run(RowOf("a field the alias refuses"));
        var construct = Run(RowOf("a construct expectation the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, pattern.Outcome);
        Assert.Equal(VerifyOutcome.Unverified, construct.Outcome);
        Assert.Equal("Value '0' is not a valid Positive (Parameter 'value')", construct.Message);
    }

    /// <summary>
    /// The other half of the same boundary: a two-hop chain. The coercion
    /// spells both hops into the expectation itself, so the manifest adds no
    /// lift of its own and the outer hop's refusal is outside the guard. This
    /// reads the same at the merge-base.
    /// </summary>
    [Fact]
    public void AnExpectationATwoHopChainRefuses_StaysUnverified()
    {
        var entries = CompileManifest("""
            module Probe.Chain

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            type Big: Positive
              check value > 10 rejects InvalidBig("must be big")

            pure Ten(): Big
              verify "an outer hop refuses the expectation" {
                () == 5
              }
            {
              return 20;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
        Assert.Equal("Value '5' is not a valid Big (Parameter 'value')", row.Message);
    }

    /// <summary>
    /// A throw the lift raises from INSIDE the check, rather than the alias's
    /// own refusal: an index past the end. The row reports the mismatch, and
    /// the merge-base reports the same row the same way, through a comparison
    /// rather than a catch.
    /// </summary>
    [Fact]
    public void AnExpectationWhoseCheckThrows_ReportsFailedWithTheRawValues()
    {
        var entries = CompileManifest("""
            module Probe.Throwing

            type Sixth: List<Integer>
              check value[5] > 0 rejects InvalidSixth("the sixth entry must be positive")

            pure Six(): Sixth
              verify "an expectation whose check throws" {
                () == [1]
              }
            {
              return [0, 0, 0, 0, 0, 9];
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("[0, 0, 0, 0, 0, 9]", row.Actual);
        Assert.Equal("[1]", row.Expected);
    }

    /// <summary>
    /// An overflow inside the <c>check</c>, which is a third way for the lift
    /// to throw and the same fallback. The merge-base reports this row as the
    /// mismatch it is.
    /// </summary>
    [Fact]
    public void AnExpectationWhoseCheckOverflows_ReportsFailedWithTheRawValues()
    {
        var entries = CompileManifest("""
            module Probe.Overflow

            type Small: Integer
              check value * 9223372036854775807 > 0 rejects InvalidSmall("must stay small")

            pure One(): Small
              verify "an expectation the check overflows on" {
                () == 2
              }
            {
              return 1;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal("2", row.Expected);
    }

    /// <summary>
    /// The same rule for a throw that is no <c>ArgumentException</c> at all:
    /// the <c>check</c> divides BY the expected value, so lifting <c>0</c>
    /// raises <c>DivideByZeroException</c>. The row states a false claim either
    /// way — <c>0</c> is no <c>NonZero</c> — and the merge-base reports it as a
    /// mismatch, so an exception-type bound here would move that verdict.
    /// </summary>
    [Fact]
    public void AnExpectationWhoseCheckDividesByIt_ReportsFailedWithTheRawValues()
    {
        var entries = CompileManifest("""
            module Probe.NonZero

            type NonZero: Integer
              check 100 / value > 0 rejects InvalidNonZero("must not be zero")

            pure Five(): NonZero
              verify "an expectation the check divides by" {
                () == 0
              }
            {
              return 5;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("5", row.Actual);
        Assert.Equal("0", row.Expected);
    }

    /// <summary>
    /// The guard is scoped to the EXPECTATION's own lift, not to the row. Here
    /// the alias refuses the value the function returns, with an expectation
    /// the alias accepts: the row never reached a comparison, so it stays
    /// Unverified. A row that cannot run is still not a false claim, and this
    /// cell is the line the widened catch must not cross.
    /// </summary>
    [Fact]
    public void ARowWhoseCallRefusesTheValue_StaysUnverified()
    {
        var entries = CompileManifest("""
            module Probe.Refusing

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Echo(n: Integer): Positive
              verify "the function itself refuses the value" {
                (-1) == 1
              }
            {
              return n;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
    }

    // -------------------------------------------------------------------------

    private static VerifyEntry RowOf(string block) =>
        CompileManifest(AliasRows).Single(entry => entry.Block == block);

    private static RecordingRunContext Run(VerifyEntry entry)
    {
        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        return ctx;
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "AliasExpectation_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "An alias-expectation row emitted C# that does not compile");
        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()));
    }
}
