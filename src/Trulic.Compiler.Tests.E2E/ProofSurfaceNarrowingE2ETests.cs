using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #839 — TRULIC2076 reaches the specification surfaces nothing lowers: a
/// <c>proof</c> row, a <c>conjecture</c> row, and their <c>where</c> filters.
/// Firing on a new surface makes the rule effectively a new diagnostic there,
/// and a new diagnostic gets no evidence from the corpus (AGENTS.md) — the
/// corpus holds no division on any of these surfaces, so a byte-identical sweep
/// says nothing. These are the targeted cases instead.
/// <para>
/// TRULIC2076 is a band-2, non-overridable error, so an over-fire on legal code
/// cannot even be suppressed. Each silence fixture is therefore asserted twice:
/// analysis reports no error at all, AND the module emits C# that Roslyn
/// compiles — the second half being what an analyzer-level assertion alone
/// cannot see.
/// </para>
/// </summary>
public class ProofSurfaceNarrowingE2ETests
{
    /// <summary>The programs the rule must stay quiet on. Each is a complete
    /// module: a narrowing on any of them would be unsuppressable.</summary>
    public static TheoryData<string, string> SilenceCorpus() => new()
    {
        {
            "a division into a Decimal slot on a proof row",
            """
            module Test.SilenceDecimalSlot
            pure Half(x: Decimal): Decimal
              verify "halves" { (4.0) == 2.0 }
              proof "half is at or below x" forall (x: Decimal) where x >= 0.0 {
                (x / 2) <= x
              }
            { return x / 2; }
            """
        },
        {
            "decorated division into an Integer slot on a proof row",
            """
            module Test.SilenceDecorated
            pure Twice(n: Integer): Integer
              verify "doubles" { (5) == 10 }
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n / 1 rounded Floor to 0) >= n
              }
            { return n + n; }
            """
        },
        {
            "integer-only arithmetic into an Integer slot on a proof row",
            """
            module Test.SilenceIntegerArithmetic
            pure Twice(n: Integer): Integer
              verify "doubles" { (5) == 10 }
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n + 1 - 1) >= n
              }
            { return n + n; }
            """
        },
        {
            "a division inside a where clause over Decimal bindings",
            """
            module Test.SilenceDecimalWhere
            pure Scale(x: Decimal): Decimal
              verify "scales" { (2.0) == 4.0 }
              proof "scaling keeps the sign" forall (x: Decimal) where x / 2 >= 0.0 {
                (x) >= 0.0
              }
            { return x * 2; }
            """
        },
        {
            "an Integer forall binding whose row body has no division",
            """
            module Test.SilenceNoDivision
            pure Twice(n: Integer): Integer
              verify "doubles" { (5) == 10 }
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n) >= n
              }
              conjecture "twice is non-negative" forall (n: Integer) where n >= 0 {
                (n) >= 0
              }
            { return n + n; }
            """
        },
        {
            "a division bound to a Decimal parameter in a where clause",
            """
            module Test.SilenceDecimalArgument
            pure Wrap(x: Decimal): Decimal
              verify "wraps" { (1.0) == 1.0 }
            { return x; }
            pure Twice(n: Integer): Integer
              verify "doubles" { (5) == 10 }
              proof "twice is at or above n" forall (n: Integer) where Wrap(n / 1) >= 0.0 {
                (n) >= n
              }
            { return n + n; }
            """
        },
    };

    [Theory]
    [MemberData(nameof(SilenceCorpus))]
    public void LegalProofSurface_AnalysesClean_AndEmitCompiles(string what, string source)
    {
        var module = TrulicParser.Parse(source);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"{what}: analysis is not clean:\n  " + string.Join("\n  ", errors));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ProofSurfaceNarrowing_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(compilation, emitted, $"{what}: emitted C# does not compile");
    }

    /// <summary>
    /// The fire case through the real pipeline: the narrowing is refused at
    /// <c>compile check</c>, so the program never reaches the encoder whose
    /// backstop (#840) used to be the only thing standing between it and a
    /// false <c>Verified</c>.
    /// </summary>
    [Fact]
    public void DivisionIntoAnIntegerSlotOnAProofRow_FailsCompileCheck()
    {
        var module = TrulicParser.Parse("""
            module Test.FireProofRow
            pure Twice(n: Integer): Integer
              verify "doubles" { (5) == 10 }
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n / 1) >= n
              }
            { return n + n; }
            """);

        var d = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            x => x.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message, StringComparison.Ordinal);
    }
}
