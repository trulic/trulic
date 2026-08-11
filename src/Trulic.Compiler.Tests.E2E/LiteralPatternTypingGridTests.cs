using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// TRULIC2101 (#642) claims exactly one thing: this arm's literal can never
/// match this subject. Roslyn already answers that question for the code the
/// emitter lowers — a constant pattern of the wrong type is CS0029 — so the two
/// answers must agree, cell for cell.
/// <para>
/// This grid asserts the BICONDITIONAL over the two axes, and neither side is
/// an expectation table: the analyzer supplies one answer and Roslyn the other.
/// A false positive (refusing a cell Roslyn accepts) and a false negative
/// (passing a cell Roslyn rejects) both fail here, which is what a
/// hand-enumerated cell list cannot do — #673's review found the hexadecimal
/// literal kind declining on four subject types, every one of them CS0029, and
/// no committed test could see it because <c>0xFF</c> was in nobody's list.
/// </para>
/// <para>
/// The subject axis is the built-in scalars that have a row in
/// <c>TypeMappingPolicy.CsType</c>. The others (<c>Money</c>, <c>Quantity</c>,
/// <c>Sku</c>, <c>Email</c>, <c>Weight</c>, <c>Length</c>, <c>Volume</c>,
/// <c>Duration</c>) emit as an undeclared C# name — CS0246 for every literal
/// alike — so Roslyn has no opinion to compare against and the policy declines
/// them; <c>BuiltInScalarClassTests</c> is where that decline is pinned.
/// </para>
/// </summary>
public class LiteralPatternTypingGridTests
{
    /// <summary>One literal spelling per <c>LiteralKind</c> the parser builds in
    /// pattern position.</summary>
    private static readonly (string Kind, string Literal)[] Literals =
    [
        ("Boolean", "true"),
        ("Integer", "1"),
        ("HexByte", "0xFF"),
        ("Decimal", "1.5"),
        ("String", "\"s\""),
    ];

    /// <summary>
    /// The built-in scalars with a C# lowering, and a value of each for the
    /// verify row so every fixture is a program the pipeline would run.
    /// <para>
    /// The <c>Bytes</c> sample was <c>0xFF</c> until #673 round 4 (Copilot, in
    /// the suppressed section). A hex literal is an INTEGER — this PR measured
    /// that and corrected §3.1's claim to the contrary — so the fixture carried
    /// a value its own column proved ill-typed. It could not contaminate the
    /// measurement (see
    /// <see cref="TheSampleValue_CannotInfluenceTheMeasurement"/>, which is now
    /// asserted rather than assumed), but a test fixture asserting something
    /// this PR disproved is exactly the class of claim the round has been
    /// retiring.
    /// </para>
    /// <para>
    /// THE OTHER SAMPLES ARE NOT AUDITABLE BY EMIT-COMPILING THEM, and the
    /// reason is worth recording so the next reader does not try. Measured:
    /// <c>Date("2026-01-01")</c>, <c>Time(…)</c> and <c>Uuid(…)</c> in a
    /// <c>return</c> position emit CS0103 and <c>DateTime(…)</c> emits CS1955 —
    /// a call whose head is a built-in TYPE NAME passes analysis and is emitted
    /// verbatim, because <c>UndefinedReferenceAnalyzer</c> cannot tell an alias
    /// constructor (<c>Quantity(5)</c>, legal) from a built-in that has none.
    /// That is <b>#677</b>, general and not an artifact of this harness — both
    /// emit paths agree — and it means those spellings are calls to nothing,
    /// not literals. A "every sample must emit-compile" gate would therefore
    /// fail for a reason that has nothing to do with whether the sample is a
    /// well-typed value of its column. The differential below answers the
    /// question this grid actually needs — can the sample move the answer —
    /// uniformly, without needing each sample independently vouched for.
    /// </para>
    /// </summary>
    private static readonly (string Type, string Sample)[] Subjects =
    [
        ("Boolean", "true"),
        ("Integer", "1"),
        ("Int32", "1"),
        ("Int64", "1"),
        ("Byte", "1"),
        ("Decimal", "1.5"),
        ("String", "\"s\""),
        ("Date", "Date(\"2026-01-01\")"),
        ("Time", "Time(\"10:00:00\")"),
        ("DateTime", "DateTime(\"2026-01-01T00:00:00Z\")"),
        ("Uuid", "Uuid(\"00000000-0000-0000-0000-000000000000\")"),
        ("Bytes", "Bytes.Empty"),
    ];

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (type, sample) in Subjects)
        {
            foreach (var (kind, literal) in Literals)
                data.Add(type, sample, kind, literal);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheAnalyzersVerdict_AgreesWithRoslyn(
        string subjectType, string sample, string literalKind, string literal)
    {
        var source = $$"""
            module Test.Grid
            pure Pick(v: {{subjectType}}): Integer
              verify "the wildcard" {
                ({{sample}}) == 2
              }
            {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        // No OTHER error may decide the cell: the comparison is only meaningful
        // when TRULIC2101 is the sole reason the program is (or is not) refused.
        var otherErrors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();
        Assert.True(otherErrors.Count == 0,
            $"{literalKind} over {subjectType}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{literalKind} literal {literal} over {subjectType}: "
            + $"TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    /// <summary>
    /// The emitted C#'s Roslyn errors. Emission is driven directly rather than
    /// through the pipeline, because the pipeline aborts on the analysis error
    /// under test — and the whole point is to see what Roslyn would have said.
    /// </summary>
    private static string[] RoslynErrors(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "Grid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        return result.Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
    }


    /// <summary>
    /// THE SAME GRID WITH THE ARMS SWAPPED — the axis the first revision was
    /// missing. Every cell above puts the literal BEFORE the wildcard, so every
    /// arm is live and the question "does the rule respect the emission
    /// boundary" could not be asked. Here the literal follows an unguarded
    /// wildcard: codegen drops it (<c>MatchArmSubsumption.LiveArms</c>), so
    /// Roslyn is clean in all 60 cells and the biconditional demands silence.
    /// Before the fix, 48 of them reported a non-overridable TRULIC2101 on a
    /// pattern the output does not contain (Codex, PR #673).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void ADeadArmsVerdict_AlsoAgreesWithRoslyn(
        string subjectType, string sample, string literalKind, string literal)
    {
        var source = $$"""
            module Test.Grid
            pure Pick(v: {{subjectType}}): Integer
              verify "the wildcard" {
                ({{sample}}) == 2
              }
            {
              return match v {
                _ => 2
                {{literal}} => 1
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        var otherErrors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();
        Assert.True(otherErrors.Count == 0,
            $"{literalKind} over {subjectType}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);

        // The dead arm is still reported dead — the fix removes one diagnostic,
        // not two — and that is what makes the silence a scope decision rather
        // than the rule having been switched off.
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"dead {literalKind} literal {literal} over {subjectType}: "
            + $"TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    /// <summary>
    /// The provenance axis is NOT expressible as this biconditional, and saying
    /// why is the point. A module may declare any built-in name
    /// (<c>shape Money { X: Integer }</c>); the declaration shadows the built-in,
    /// so the scalar table must decline — but the emitted C# still switches a
    /// <c>Money</c> shape against a constant and Roslyn still reports CS0029.
    /// Analyzer silent, Roslyn erroring: the biconditional is knowingly false
    /// there, and that residual belongs to #661's shadowed-name gap, not to
    /// TRULIC2101.
    /// <para>
    /// So the axis is pinned by its own claim instead: the analyzer must be
    /// SILENT on every shadowing declaration, and the Roslyn error must still be
    /// the CS0029 that #661 owns rather than something this rule introduced.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ShadowingCells))]
    public void AUserDeclarationShadowingABuiltIn_IsDeclined(string subjectType, string literal)
    {
        var source = $$"""
            module Test.Grid
            shape {{subjectType}} { X: Integer }
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch);
    }

    public static TheoryData<string, string> ShadowingCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (type, _) in Subjects)
        {
            foreach (var (_, literal) in Literals)
                data.Add(type, literal);
        }
        return data;
    }

    /// <summary>
    /// THE RANGE DIMENSION. Every cell above uses an in-range value, so no cell
    /// could ask whether an integral literal FITS its subject — the classes
    /// agree for every integral pair, and that was harmless until `Byte` joined
    /// the vocabulary (Codex, PR #673).
    /// <para>
    /// The axis is derived from each integral subject's own lowering: `Lo+1`,
    /// `Hi`, `Hi+1`, `Lo-1`, plus a hexadecimal spelling of an over-wide value
    /// and a digit-separated in-range one. The biconditional holds on all of
    /// them.
    /// </para>
    /// <para>
    /// THE SUB-CUBE THIS DOES NOT COVER, stated rather than dropped: the exact
    /// `Lo` of a signed width. `-2147483648` is IN range, so the analyzer is
    /// correctly silent, but the emitted `checked(-(2147483648))` is CS0266 —
    /// a negative-literal lowering defect that is not match-specific (a
    /// `return` and a `let` fail identically) and is filed as <b>#676</b> with
    /// `probes/676-negative-minvalue-literal`. Including the cell here would
    /// assert #676's bug as this rule's contract.
    /// </para>
    /// </summary>
    [Theory]
    // subject, literal, expected-to-be-refused
    [InlineData("Byte", "0", false)]
    [InlineData("Byte", "255", false)]
    [InlineData("Byte", "256", true)]
    [InlineData("Byte", "-1", true)]
    [InlineData("Byte", "0xFF", false)]
    [InlineData("Byte", "0x100", true)]
    [InlineData("Byte", "-0x1", true)]
    [InlineData("Int32", "-2147483647", false)]
    [InlineData("Int32", "2147483647", false)]
    [InlineData("Int32", "2147483648", true)]
    [InlineData("Int32", "-2147483649", true)]
    [InlineData("Int32", "0xFFFFFFFF", true)]
    [InlineData("Int32", "1_000", false)]
    [InlineData("Int64", "-9223372036854775807", false)]
    [InlineData("Int64", "9223372036854775807", false)]
    [InlineData("Int64", "9223372036854775808", true)]
    [InlineData("Integer", "-9223372036854775807", false)]
    [InlineData("Integer", "9223372036854775807", false)]
    [InlineData("Integer", "9223372036854775808", true)]
    [InlineData("Integer", "-9223372036854775809", true)]
    [InlineData("Integer", "0xFFFFFFFFFFFFFFFF", true)]
    // A Fractional subject has no width to overflow, so the same value that
    // overflows Integer is legal here. Without this row the check could have
    // been keyed on the literal alone and looked correct.
    [InlineData("Decimal", "9223372036854775808", false)]
    public void AnIntegralLiteralsRange_AgreesWithRoslyn(
        string subjectType, string literal, bool expectedRefused)
    {
        var source = $$"""
            module Test.Grid
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var refused = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        var roslynErrors = RoslynErrors(module);

        // Expected AND measured, so a cell cannot be quietly re-baselined by
        // whichever side moves: the committed expectation says what the rule
        // should do, Roslyn says whether that is right.
        Assert.Equal(expectedRefused, refused);
        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{literal} over {subjectType}: TRULIC2101 {(refused ? "fired" : "declined")}, "
            + "Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    [Theory]
    // #676's cell, asserted as it IS rather than as it should be, so the day it
    // is fixed this fails and points at the grid row waiting for it.
    [InlineData("Int32", "-2147483648", "CS0266")]
    [InlineData("Int64", "-9223372036854775808", "CS0023")]
    public void TheExactMinimumOfASignedWidth_IsInRangeAndStillMisEmitted(
        string subjectType, string literal, string expectedRoslyn)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Grid
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """);

        // The value is in range, so this rule is right to say nothing.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        // …and the emitted C# is broken for a reason that belongs to #676.
        Assert.Equal([expectedRoslyn], RoslynErrors(module));
    }

    /// <summary>
    /// The instrument's own provenance. Every cell asks "does Roslyn error?",
    /// so the answer is only about the pattern if nothing ELSE in the fixture
    /// can produce an error — and the fixture carries one other author-supplied
    /// value, the <c>verify</c> row's sample.
    /// <para>
    /// Measured today: it cannot, because <c>CSharpEmitter.Emit</c> emits the
    /// functions file alone and the verification manifest — the only place a
    /// verify row's value is lowered — is not compiled here. That is a property
    /// of the harness, not of the samples, and it was holding this gate up
    /// silently. Asserted by DIFFERENCE rather than by reading the emitter:
    /// each subject's cell is measured with its real sample and with a
    /// deliberately foreign one, and the Roslyn error set must be identical.
    /// If the manifest ever joins the compilation, this fails and the sample
    /// question is re-opened before a column can go quietly vacuous.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(SubjectsOnly))]
    public void TheSampleValue_CannotInfluenceTheMeasurement(string subjectType, string sample)
    {
        // One literal is enough: the claim is about the sample, and it is the
        // same claim in every column.
        string Source(string s) => $$"""
            module Test.Grid
            pure Pick(v: {{subjectType}}): Integer
              verify "the wildcard" {
                ({{s}}) == 2
              }
            {
              return match v {
                "s" => 1
                _ => 2
              };
            }
            """;

        var withReal = RoslynErrors(TrulicParser.Parse(Source(sample)));
        // Foreign on purpose, and ill-typed for every column in the table —
        // if the sample reached the compilation, this would not match.
        var withForeign = RoslynErrors(TrulicParser.Parse(Source("\"a foreign sample\"")));

        Assert.Equal(withReal, withForeign);
    }

    public static TheoryData<string, string> SubjectsOnly()
    {
        var data = new TheoryData<string, string>();
        foreach (var (type, sample) in Subjects)
            data.Add(type, sample);
        return data;
    }

    [Fact]
    public void TheGrid_CoversEveryLiteralKindTheParserBuilds()
    {
        // The literal axis is DERIVED from the AST enum, so a kind added to the
        // language cannot quietly stay out of the grid — which is exactly how
        // HexByte stayed out of the policy. `None` is excluded because the
        // parser never builds one: `none` parses to NoneExpr.
        var covered = Literals.Select(l => l.Kind).ToHashSet(StringComparer.Ordinal);
        var expected = Enum.GetNames<Trulic.Compiler.Ast.LiteralKind>()
            .Where(n => n != nameof(Trulic.Compiler.Ast.LiteralKind.None))
            .ToArray();

        Assert.NotEmpty(expected);
        Assert.All(expected, kind => Assert.True(
            covered.Contains(kind),
            $"LiteralKind.{kind} has no spelling in the grid."));
    }
}
