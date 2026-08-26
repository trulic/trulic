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
            // The qualified constructor doors are newly WALKED by this rule, so
            // their silence is newly load-bearing: an over-fire here is a
            // non-overridable error on a legal program. The payload is
            // `Decimal`, so the division lands in a slot that accepts it.
            "a division into a qualified variant payload whose slot is Decimal",
            """
            module Test.SilenceVariantPayload
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Announce(x: Decimal): Signal
              verify "announces" { (4.0) == Signal.Ready(2.0) }
            { return Signal.Ready(x / 2); }
            """
        },
        {
            "a division into a qualified error-form payload whose slot is Decimal",
            """
            module Test.SilenceErrorPayload
            error E { Bad(Amount: Decimal) }
            pure Positive(x: Decimal): Decimal
              rejects E
              verify "accepts a positive, refuses the rest" {
                (4.0) == 4.0
                (0.0) rejects E.Bad
              }
              check x > 0.0 rejects E.Bad(x / 2)
            { return x; }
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

        var (compilation, emitted) = Lower(module, rows: true);
        RoslynCompilationAssert.NoErrors(compilation, emitted, $"{what}: emitted C# does not compile");
    }

    /// <summary>
    /// Lowers a module to C#. <paramref name="rows"/> adds the manifest, which
    /// is where a `verify` row is lowered — and a row input is the slot this
    /// rule is about, so leaving it out is what makes the corpus vacuous.
    /// </summary>
    private static (CSharpCompilation Compilation, List<(string HintName, string SourceText)> Emitted)
        Lower(Trulic.Compiler.Ast.ModuleDecl module, bool rows)
    {
        var emitted = CSharpEmitter.Emit(module)
            .Concat(rows ? ManifestEmitter.Emit(module) : [])
            .ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ProofSurfaceNarrowing_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        return (compilation, emitted);
    }

    private static List<string> RoslynErrors(CSharpCompilation compilation) =>
        compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The corpus above certifies "this program is legal", and half that claim
    /// is that the emitted C# compiles. A `verify` row is lowered by
    /// <c>ManifestEmitter</c>, not by <c>CSharpEmitter</c>, so a harness that
    /// compiles only the domain code cannot see a row-slot type error at all —
    /// it would certify this program, which the real pipeline refuses.
    /// </summary>
    [Fact]
    public void TheHarnessLowersTheRows_NotOnlyTheDomainCode()
    {
        var module = TrulicParser.Parse("""
            module Test.RowSlot
            pure Twice(n: Integer): Integer
              verify "a Decimal in an Integer row slot" { (4.0) == 8 }
            { return n + n; }
            """);

        Assert.Empty(RoslynErrors(Lower(module, rows: false).Compilation));
        Assert.Equal(["CS1503"], RoslynErrors(Lower(module, rows: true).Compilation));
    }

    /// <summary>
    /// The fire case through the real pipeline: the narrowing is refused at
    /// <c>compile check</c>, so the program never reaches the encoder backstop
    /// (#840) at all.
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
