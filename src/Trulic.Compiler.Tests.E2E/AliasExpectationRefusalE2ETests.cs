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
/// A claim the function cannot satisfy is FALSE, not unrunnable, so the row
/// reports <c>Failed</c> with the raw expected and actual — the rendering a
/// plain mismatch uses. The manifest catches the alias's own
/// <c>ArgumentException</c> and nothing wider; any other throw still reports
/// <c>Unverified</c>, which is what the last row here holds.
/// </para>
/// <para>
/// The differential is the point of the file: the three scalar rows separate a
/// true claim, a false claim the alias ACCEPTS and a false claim the alias
/// REFUSES, and only the third one moved.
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

        pure One(): Positive
          verify "a true claim" {
            () == 1
          }
          verify "a false claim the alias accepts" {
            () == 2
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
        {
          return Ticket { Price: 1 };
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

    /// <summary>An expectation stands in two positions, and a refusal is the
    /// same false claim in both: a FIELD of a constrained alias reports the
    /// mismatch its own position words, not Unverified.</summary>
    [Fact]
    public void AFieldExpectationTheAliasRefuses_ReportsFailed()
    {
        var row = Run(RowOf("a field the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Contains("Price", row.Actual);
    }

    /// <summary>
    /// The catch is scoped to the EXPECTATION's own lift, not to the row. Here
    /// the same alias throws the same <c>ArgumentException</c> from the
    /// function's own return, with an expectation the alias accepts: the row
    /// never reached a comparison, so it stays Unverified. A row that cannot
    /// run is still not a false claim.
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
