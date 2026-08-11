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
/// This grid asserts the BICONDITIONAL over its axes, and neither side is an
/// expectation table: the analyzer supplies one answer and Roslyn the other. A
/// false positive (refusing a cell Roslyn accepts) and a false negative
/// (passing one Roslyn rejects) both fail here, which is what a hand-enumerated
/// cell list cannot do — a literal kind nobody thought to list is exactly what
/// such a list misses.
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
    /// A sample must be a value of its column's type: a hex literal is an
    /// INTEGER, so <c>0xFF</c> is not a <c>Bytes</c> value and does not belong
    /// here even though it cannot move the measurement
    /// (<see cref="TheSampleValue_CannotInfluenceTheMeasurement"/>).
    /// </para>
    /// <para>
    /// The samples are NOT auditable by emit-compiling them, and the reason is
    /// worth recording so the next reader does not try: <c>Date("2026-01-01")</c>
    /// and its siblings are calls whose head is a built-in TYPE NAME, which
    /// analysis accepts and the emitter lowers verbatim (<b>#677</b>). Such a
    /// gate would fail for a reason unrelated to whether the sample is a
    /// well-typed value. The differential below answers the question this grid
    /// actually needs — can the sample move the answer — uniformly.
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
    /// THE SAME GRID WITH THE ARMS SWAPPED. Every cell above puts the literal
    /// BEFORE the wildcard, so every arm is live and "does the rule respect the
    /// emission boundary" cannot be asked. Here the literal follows an unguarded
    /// wildcard, so codegen drops it (<c>MatchArmSubsumption.LiveArms</c>),
    /// Roslyn is clean in all 60 cells, and the biconditional demands silence.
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
    /// The provenance axis is NOT expressible as the biconditional, and saying
    /// why is the point. A declaration shadowing a built-in
    /// (<c>shape Money { X: Integer }</c>) must be declined by the scalar table,
    /// but the emitted C# still switches a <c>Money</c> shape against a constant
    /// and Roslyn still reports CS0029 — analyzer silent, Roslyn erroring. That
    /// residual is #661's, not TRULIC2101's, so the axis is pinned by its own
    /// claim instead: silence on every shadowing declaration.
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
    /// THE RANGE DIMENSION. The other axes use in-range values throughout, so
    /// none of them can ask whether a numeric literal FITS its subject — the
    /// classes agree for every numeric pair.
    /// <para>
    /// Boundary values per subject, read from its own lowering: `Lo-1`, `Lo+1`,
    /// `Hi`, `Hi+1`, plus a hexadecimal spelling and a digit-separated one.
    /// </para>
    /// <para>
    /// SUB-CUBES NOT COVERED, named rather than dropped, both belonging to
    /// <b>#676</b> — the emitter picks an integer literal's suffix from its own
    /// magnitude rather than the target's:
    /// the exact `Lo` of a signed width (`-2147483648` is in range and emits
    /// CS0266), and an integer literal decimal can hold whose emitted form
    /// exceeds `ulong` (`20000000000000000000`, CS1021). The analyzer is
    /// correctly silent on both; asserting them here would make #676's bug this
    /// rule's contract.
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
    // Decimal is a BOUND, not an exemption. An in-range Decimal row alone is a
    // control for "the check is not keyed on the literal", which is a real
    // question — but it exercises only the silent side and so cannot see a
    // missing bound. These are decimal's own boundary values, and the .9 row is
    // the one a magnitude comparison would pass: three digits inside MaxValue's
    // leading digits and still unrepresentable.
    [InlineData("Decimal", "9223372036854775808", false)]
    [InlineData("Decimal", "1.5", false)]
    [InlineData("Decimal", "-1.5", false)]
    [InlineData("Decimal", "0.00000000000000000000000000001", false)]
    [InlineData("Decimal", "79228162514264337593543950335.0", false)]
    [InlineData("Decimal", "-79228162514264337593543950335.0", false)]
    [InlineData("Decimal", "79228162514264337593543950335.9", true)]
    [InlineData("Decimal", "79228162514264337593543950336.0", true)]
    [InlineData("Decimal", "-79228162514264337593543950336.0", true)]
    [InlineData("Decimal", "792281625142643375935439503350000.0", true)]
    [InlineData("Decimal", "79228162514264337593543950336", true)]
    [InlineData("Decimal", "0xFF", false)]
    public void ANumericLiteralsRange_AgreesWithRoslyn(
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
    // #676's cells, asserted as they ARE rather than as they should be, so the
    // day it is fixed this fails and points at the grid rows waiting for them.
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
    /// so the answer is about the pattern only if nothing ELSE in the fixture
    /// can produce an error — and the fixture carries one other author-supplied
    /// value, the <c>verify</c> row's sample. It cannot, because
    /// <c>CSharpEmitter.Emit</c> emits the functions file alone and a verify
    /// row's value is lowered only into the verification manifest, which is not
    /// compiled here.
    /// <para>
    /// That is a property of the HARNESS, not of the samples, so it is asserted
    /// by difference rather than read off the emitter: each cell is measured
    /// with its real sample and with a foreign one, and the Roslyn error sets
    /// must match. If the manifest ever joins the compilation this fails, and
    /// the sample question re-opens before a column can go vacuously green.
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

    /// <summary>
    /// THE POSITION DIMENSION. Every other axis puts the literal at the arm's
    /// top level, so none of them can ask whether the rule reaches a literal
    /// INSIDE a destructuring pattern — and the emitter lowers those to constant
    /// patterns just the same.
    /// <para>
    /// The subject axis is the payload field's type rather than the match
    /// subject's, so the same 5 literal kinds cross the same host types one
    /// level down. Decision-table rows are not here: <c>table</c> is a different
    /// construct with its own column resolution, and this is a <c>match</c>
    /// rule.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionCells))]
    public void ALiteralInsideADestructuringPattern_AgreesWithRoslyn(
        string fieldType, string sample, string literalKind, string literal, string shape)
    {
        var pattern = shape == "named" ? $"V {{ N: {literal} }}" : $"V({literal})";
        var source = $$"""
            module Test.Grid
            union U { V(N: {{fieldType}}), W }
            pure Pick(u: U): Integer
              verify "the wildcard" {
                (U.V({{sample}})) == 2
              }
            {
              return match u {
                {{pattern}} => 1
                _ => 2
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
            $"{literalKind} in a {shape} payload of {fieldType}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{literalKind} literal {literal} in a {shape} payload of {fieldType}: "
            + $"TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    public static TheoryData<string, string, string, string, string> PositionCells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        // The payload types with a C# lowering that a payload position can carry.
        foreach (var (type, sample) in Subjects.Where(s => s.Type != "Bytes"))
        {
            foreach (var (kind, literal) in Literals)
            {
                data.Add(type, sample, kind, literal, "named");
                data.Add(type, sample, kind, literal, "positional");
            }
        }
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
