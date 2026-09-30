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
/// <c>TypeMappingPolicy.CsType</c>. Withdrawn domain spellings enter this grid
/// only through declarations and therefore do not belong to this built-in
/// population. The correspondence is checked in both directions by
/// <see cref="ClassifiedExactlyWhenTheSubjectCompiles"/>, so this list cannot
/// drift from the policy's.
/// </para>
/// </summary>
public class LiteralPatternTypingGridTests
{
    /// <summary>One literal spelling per <c>LiteralKind</c> the parser builds in
    /// pattern position. Shared with <see cref="TableCellTypingGridTests"/>, so the
    /// construct axis crosses ONE literal list rather than a copy of it.</summary>
    internal static readonly (string Kind, string Literal)[] Literals =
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
    /// <c>Date("2026-01-01")</c> and its siblings are LITERAL SPELLINGS
    /// (ADR-0029). The emitter lowers each through the same table a
    /// target-typed string literal reads. The differential below answers the
    /// question this grid needs — can the sample move the answer — uniformly.
    /// </para>
    /// </summary>
    internal static readonly (string Type, string Sample)[] Subjects =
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
        ("Instant", "Instant(\"2026-01-01T00:00:00Z\")"),
        ("DateTime", "DateTime(\"2026-01-01T09:30:00\")"),
        ("Uuid", "Uuid(\"00000000-0000-0000-0000-000000000000\")"),
        ("Duration", "Duration(\"P180D\")"),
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
    internal static string[] RoslynErrors(Trulic.Compiler.Ast.ModuleDecl module)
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
    /// TRULIC2003 rejects every declaration whose name is still built in. The
    /// retained declaration must nevertheless own downstream pattern analysis:
    /// the scalar table cannot reinterpret it as the built-in. This axis pins
    /// both facts for every built-in subject and literal kind.
    /// </summary>
    [Theory]
    [MemberData(nameof(RejectedDeclarationCells))]
    public void ARejectedBuiltInDeclarationStillOwnsDownstreamAnalysis(
        string subjectType, string literal)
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

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch);
    }

    public static TheoryData<string, string> RejectedDeclarationCells()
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
    /// level down. Decision-table cells cross the class and range axes in
    /// <see cref="TableCellTypingGridTests"/>, which reads this class's axes.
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

    /// <summary>
    /// THE OPTION PAYLOAD POSITION (#683). The emitter lowers <c>Some(p)</c> to
    /// <c>{ IsSome: true, Value: p }</c>, so a literal there is a constant
    /// pattern over the Option's type argument, and Roslyn answers for it as it
    /// does one level up.
    /// <c>TableCellTypingGridTests.TheClassVerdict_InEveryPosition_IsTheSameInBothConstructs_AndAgreesWithRoslyn</c>
    /// crosses the same position over a table cell and over a lambda body.
    /// </summary>
    [Theory]
    [MemberData(nameof(OptionPayloadCells))]
    public void ALiteralInsideASomePattern_AgreesWithRoslyn(
        string payloadType, string literalKind, string literal)
    {
        var source = $$"""
            module Test.Grid
            pure Pick(o: Option<{{payloadType}}>): Integer
              verify "the wildcard" {
                (None) == 2
              }
            {
              return match o {
                Some({{literal}}) => 1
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
            $"{literalKind} in Some over {payloadType}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{literalKind} literal {literal} in Some over {payloadType}: "
            + $"TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    public static TheoryData<string, string, string> OptionPayloadCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (type, _) in Subjects)
        {
            foreach (var (kind, literal) in Literals)
                data.Add(type, kind, literal);
        }
        return data;
    }

    /// <summary>
    /// THE OWNER DIMENSION. Every position cell above matches a UNION value, so
    /// none of them can ask whether an AGGREGATE value's field pattern is typed
    /// by the aggregate. It is the same literal in the same syntactic place,
    /// read out of a different index.
    /// </summary>
    [Theory]
    [MemberData(nameof(AggregateFieldCells))]
    public void ALiteralInsideAnAggregateFieldPattern_AgreesWithRoslyn(
        string fieldType, string sample, string literalKind, string literal)
    {
        var source = $$"""
            module Test.Grid
            shape S { N: {{fieldType}} }
            pure Pick(s: S): Integer
              verify "the wildcard" {
                (S { N: {{sample}} }) == 2
              }
            {
              return match s {
                S { N: {{literal}} } => 1
                _ => 2
              };
            }
            """;

        AssertBiconditional(
            source, $"{literalKind} in an {fieldType} field of a shape");
    }

    public static TheoryData<string, string, string, string> AggregateFieldCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (type, sample) in Subjects.Where(s => s.Type != "Bytes"))
        {
            foreach (var (kind, literal) in Literals)
                data.Add(type, sample, kind, literal);
        }
        return data;
    }

    /// <summary>
    /// THE COLLISION DIMENSION, crossed with the owner. A shape and a union
    /// variant may legally share a name, so <c>(V, N)</c> keys two declarations
    /// with two different types — and every cell here spells the identical
    /// pattern. Only the subject differs.
    /// <para>
    /// No precedence between the two indexes can pass this grid: whichever index
    /// is read first is right for one subject and wrong for the other, and being
    /// wrong here means a non-overridable error on a program Roslyn compiles.
    /// The biconditional is what makes that unmissable — both halves of the
    /// table are measured, neither is an expectation list.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(CollisionCells))]
    public void ASharedNamesPosition_IsTypedByTheSubject_NotByAnIndexOrder(
        string param, string sample, string literalKind, string literal)
    {
        var subject = param.Split(':')[0].Trim();
        var source = $$"""
            module Test.Grid
            shape V { N: String }
            union U { V(N: Integer), W }
            pure Pick({{param}}): Integer
              verify "the wildcard" {
                ({{sample}}) == 2
              }
            {
              return match {{subject}} {
                V { N: {{literal}} } => 1
                _ => 2
              };
            }
            """;

        AssertBiconditional(source, $"{literalKind} at (V, N) over {param}");
    }

    public static TheoryData<string, string, string, string> CollisionCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (param, sample) in new[]
                 {
                     ("u: U", "U.V(1)"),
                     ("v: V", "V { N: \"x\" }"),
                 })
        {
            foreach (var (kind, literal) in Literals)
                data.Add(param, sample, kind, literal);
        }
        return data;
    }

    /// <summary>
    /// THE ALIAS DIMENSION. A refined alias is a distinct type whose values a
    /// literal of its base still matches — measured by execution at the SUBJECT
    /// position, where the rewriter unwraps to the primitive. One level down it
    /// does not: the emitter leaves the field as the wrapper record struct and
    /// emits a constant pattern against it, which is <b>CS9135</b> on a program
    /// analysis accepts.
    /// <para>
    /// That is codegen's, not this rule's — <b>#679</b> — and the exemption below
    /// is written to expire with it. A cell is exempt only when Roslyn's errors
    /// are EXACTLY <c>CS9135</c> and the analyzer was silent; every other
    /// disagreement, in either direction, fails. When the emitter unwraps, those
    /// cells go clean on both sides and the biconditional simply holds.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(AliasPositionCells))]
    public void AnAliasTypedPosition_AgreesWithRoslyn_ExceptWhereTheEmitterLeavesTheWrapper(
        string declarations, string fieldType, string sample, string shape,
        string literalKind, string literal)
    {
        var pattern = shape == "named" ? $"V {{ N: {literal} }}" : $"V({literal})";
        var source = $$"""
            module Test.Grid
            {{declarations}}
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
            $"{literalKind} in a {shape} {fieldType} payload: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);
        var where = $"{literalKind} literal {literal} in a {shape} {fieldType} payload";

        // #679: the emitter did not unwrap the alias, so the ONLY error is the
        // constant-pattern-against-a-wrapper one. Nothing about the literal's
        // type is in dispute, and this rule has no claim to make.
        if (!refused && roslynErrors is ["CS9135"])
            return;

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{where}: TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
    }

    /// <summary>
    /// The SIZE of #679's gap, pinned. An exemption nobody counts is an
    /// exemption that silently widens — and one that silently narrows never
    /// gets removed. Ten of the thirty alias cells take it today: the two
    /// integral spellings over each of the two Integer-based aliases, and the
    /// String spelling over the String-based one, each in both the named and
    /// positional shape. Every other cell is a class mismatch, which fires and
    /// agrees with Roslyn regardless of the wrapper.
    /// <para>
    /// When the emitter unwraps, this count goes to zero and this test fails —
    /// which is the point. Delete it together with the exemption.
    /// </para>
    /// </summary>
    [Fact]
    public void TheAliasExemption_CoversExactlyTheCellsWhereOnlyTheWrapperIsWrong()
    {
        var exempt = 0;
        foreach (var row in AliasPositionCells())
        {
            var (declarations, fieldType, sample, shape, _, literal) =
                ((string)row[0], (string)row[1], (string)row[2],
                 (string)row[3], (string)row[4], (string)row[5]);
            var pattern = shape == "named" ? $"V {{ N: {literal} }}" : $"V({literal})";
            var module = TrulicParser.Parse($$"""
                module Test.Grid
                {{declarations}}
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
                """);
            var refused = SemanticAnalyzer.Analyze([module]).Diagnostics
                .Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
            if (!refused && RoslynErrors(module) is ["CS9135"])
                exempt++;
        }

        Assert.Equal(10, exempt);
    }

    public static TheoryData<string, string, string, string, string, string> AliasPositionCells()
    {
        var data = new TheoryData<string, string, string, string, string, string>();
        // A direct alias, an alias CHAIN (two `.Value` hops), and one over a
        // non-numeric base, so the axis is not read as an Integer story.
        var aliases = new (string Declarations, string Type, string Sample)[]
        {
            ("type Count: Integer", "Count", "1"),
            ("type Base: Integer\ntype Tally: Base", "Tally", "1"),
            ("type Name: String", "Name", "\"x\""),
        };
        foreach (var (declarations, type, sample) in aliases)
        {
            foreach (var (kind, literal) in Literals)
            {
                data.Add(declarations, type, sample, "named", kind, literal);
                data.Add(declarations, type, sample, "positional", kind, literal);
            }
        }
        return data;
    }

    /// <summary>
    /// THE SCOPE DIMENSION. A payload's declared type is a name the LIBRARY
    /// author wrote, in the library's scope. Every other axis here is
    /// single-module, so none of them can ask whether the CONSUMING module
    /// resolves that name to the same declaration.
    /// <para>
    /// The rule types a position only when it does. Where the consumer can name
    /// the same declaration — locally, or through an import that selects it —
    /// the ill-typed literal is refused. Where it cannot, the position declines
    /// and the ill-typed literal goes unreported: that is <b>#680</b>, asserted
    /// here as a decline rather than left looking like coverage.
    /// </para>
    /// <para>
    /// Every well-typed row is asserted SILENT, in all four scopes. That is the
    /// half that matters: answering in the `shadowed` scope was a measured false
    /// fire on a legal program, from a declaration in a different module.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ScopeCells))]
    public void APositionsTypeIsResolvedInItsDeclaringScope(
        string scope, string ownerShape, string literal, bool expectedFire)
    {
        var isAggregate = ownerShape == "aggregate";
        var param = isAggregate ? "s: S" : "u: U";
        var sample = isAggregate ? "S { N: 2 }" : "U.W";
        var pattern = ownerShape switch
        {
            "aggregate" => $"S {{ N: {literal} }}",
            "positional" => $"V({literal})",
            _ => $"V {{ N: {literal} }}",
        };
        const string Declarations = "union U { V(N: Count), W }\nshape S { N: Count }";

        var sources = scope == "local"
            ? [$"module Test.Grid\ntype Count: Integer\n{Declarations}\n"
               + Consumer(param, sample, pattern)]
            : new[]
            {
                $"module Lib.Types\ntype Count: Integer\n{Declarations}",
                "module Test.Grid\n"
                + (scope == "imported-open"
                    ? "import Lib.Types { U, S, Count }\n"
                    : "import Lib.Types { U, S }\n")
                + (scope == "shadowed" ? "type Count: String\n" : "")
                + Consumer(param, sample, pattern),
            };

        var modules = sources.Select(TrulicParser.Parse).ToList();
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        var otherErrors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();
        Assert.True(otherErrors.Count == 0,
            $"{scope}/{ownerShape}/{literal}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        Assert.True(refused == expectedFire,
            $"{scope}/{ownerShape}/{literal}: TRULIC2101 "
            + $"{(refused ? "fired" : "declined")}, expected "
            + (expectedFire ? "fired" : "declined"));
    }

    private static string Consumer(string param, string sample, string pattern) => $$"""
        pure Pick({{param}}): Integer
          verify "the wildcard" {
            ({{sample}}) == 2
          }
        {
          return match {{param.Split(':')[0].Trim()}} {
            {{pattern}} => 1
            _ => 2
          };
        }
        """;

    public static TheoryData<string, string, string, bool> ScopeCells()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var scope in new[] { "local", "imported-open", "imported-private", "shadowed" })
        {
            // Only where the consumer resolves the SAME `Count` may the rule
            // answer. `imported-private` cannot name it at all; `shadowed` names
            // a different one, and answering there was a measured false fire.
            var resolvable = scope is "local" or "imported-open";
            foreach (var ownerShape in new[] { "named", "positional", "aggregate" })
            {
                data.Add(scope, ownerShape, "true", resolvable);
                data.Add(scope, ownerShape, "1", false);
            }
        }
        return data;
    }

    /// <summary>
    /// THE SPELLING DIMENSION of owner agreement. The owner axis asks WHICH
    /// declaration owns a position; this asks whether the pattern's head names
    /// that declaration — including its MODULE PREFIX, which is the half a
    /// spelling can carry silently. `Gamma.Other.Ev.Started` and a local
    /// `Ev.Started` are different declarations that agree on every segment
    /// except the prefix, so a check that stops at the owner segment cannot
    /// tell them apart.
    /// <para>
    /// Two fixtures, same four spellings. When the subject's union is LOCAL and
    /// a same-named foreign one exists, a prefixed head names the foreign
    /// declaration and the rule must decline — measured, Roslyn's errors there
    /// are about the HEAD (CS0426, CS0246, CS8121), never about the literal, and
    /// firing meant a non-overridable error blaming a correctly-typed literal.
    /// When the subject's union is the IMPORTED one, the same prefixes name its
    /// declaring module and the rule must still answer, so this is not a blanket
    /// refusal of qualified spellings.
    /// </para>
    /// <para>
    /// The prefix is validated through `ImportBindings.PrefixNames` — the same
    /// object the foreign-variant rule and the emitter's re-rooting check ask —
    /// so the implicit alias a plain `import Gamma.Other` creates (`Other`) and
    /// the full dotted path are both spellable without this test enumerating
    /// them.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(QualifiedHeadCells))]
    public void OwnerAgreementIncludesTheModulePrefix(
        string subjectOwner, string head, string literal, bool expectedFire)
    {
        var local = subjectOwner == "local";
        var sources = new[]
        {
            local
                ? "module Gamma.Other\nshape Helper { H: Integer }\nunion Ev { Started(N: Boolean), Done }"
                : "module Gamma.Other\nunion Ev { Started(N: Integer), Done }",
            $$"""
            module Test.Grid
            import Gamma.Other { {{(local ? "Helper" : "Ev")}} }
            {{(local ? "union Ev { Started(N: Integer), Done }" : "")}}
            pure Pick(e: Ev): Integer
              verify "the wildcard" {
                (Ev.Done) == 2
              }
            {
              return match e {
                {{head}} { N: {{literal}} } => 1
                _ => 2
              };
            }
            """,
        };

        var modules = sources.Select(TrulicParser.Parse).ToList();
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        var otherErrors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();
        Assert.True(otherErrors.Count == 0,
            $"{subjectOwner}/{head}/{literal}: unrelated error(s) "
            + string.Join(", ", otherErrors.Select(d => d.Code)));

        Assert.True(refused == expectedFire,
            $"{subjectOwner} subject, head `{head}`, literal `{literal}`: TRULIC2101 "
            + $"{(refused ? "fired" : "declined")}, expected "
            + (expectedFire ? "fired" : "declined"));
    }

    public static TheoryData<string, string, string, bool> QualifiedHeadCells()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var head in new[]
                 {
                     "Started", "Ev.Started", "Other.Ev.Started", "Gamma.Other.Ev.Started",
                 })
        {
            // The subject's union is LOCAL: only an unprefixed head names it.
            var prefixed = head.Contains('.', StringComparison.Ordinal)
                && !head.StartsWith("Ev.", StringComparison.Ordinal);
            data.Add("local", head, "true", !prefixed);
            data.Add("local", head, "1", false);

            // The subject's union is the IMPORTED one: every prefix here names
            // its declaring module, so all four spellings are answered.
            data.Add("imported", head, "true", true);
            data.Add("imported", head, "1", false);
        }
        return data;
    }

    /// <summary>
    /// A QUALIFIED AGGREGATE head declines. `PatternOwnerPrefix` decomposes the
    /// union shape `Prefix.Owner.Variant`, so it splits `Gamma.Other.S` — where
    /// the whole prefix is the module — in the wrong place; only a bare head is
    /// positively determined. Measured, the qualified spellings are CS8121 or
    /// CS0246 about the head, and firing blamed a literal correctly typed for
    /// the aggregate the author named. Tracked as part of #680.
    /// </summary>
    [Theory]
    [InlineData("S", "true", true)]
    [InlineData("S", "1", false)]
    [InlineData("Other.S", "true", false)]
    [InlineData("Other.S", "1", false)]
    [InlineData("Gamma.Other.S", "true", false)]
    [InlineData("Gamma.Other.S", "1", false)]
    public void AQualifiedAggregateHead_Declines(string head, string literal, bool expectedFire)
    {
        var modules = new[]
        {
            "module Gamma.Other\nshape Helper { H: Integer }\nshape S { N: Boolean }",
            $$"""
            module Test.Grid
            import Gamma.Other { Helper }
            shape S { N: Integer }
            pure Pick(s: S): Integer
              verify "the wildcard" {
                (S { N: 2 }) == 2
              }
            {
              return match s {
                {{head}} { N: {{literal}} } => 1
                _ => 2
              };
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        Assert.True(refused == expectedFire,
            $"head `{head}`, literal `{literal}`: TRULIC2101 "
            + $"{(refused ? "fired" : "declined")}, expected "
            + (expectedFire ? "fired" : "declined"));
    }

    /// <summary>
    /// THE PRECONDITION UNDER EVERY OTHER AXIS: a name this policy classifies
    /// must denote a subject that COMPILES. Classifying one that does not says
    /// something about code no program can contain — a mismatched literal gets
    /// a non-overridable error for an invented cause, and an unclosed match
    /// promises a runtime the code never reaches.
    /// <para>
    /// The fixture carries no literal at all, only a wildcard, so nothing here
    /// can fail for a pattern reason. That is what separates "the subject type
    /// does not exist" from "the literal cannot match", and it is what
    /// disqualified <c>Money</c>. It is classified from a real table that does
    /// not govern emission (<c>SortFamily</c>), and <c>CsType</c> has no row
    /// for it. <c>Duration</c> was the same case until #675 gave it a row. It moved
    /// to the measured axis in that commit, rather than by re-argument.
    /// </para>
    /// <para>
    /// This also turns the subject axis's exclusion list from prose into data
    /// and checks it BOTH ways: a name the grid measures must classify and
    /// compile, and a name it excludes must do neither. Asking Roslyn rather
    /// than asking whether <c>CsType</c> has a ROW, because those differ —
    /// <c>CsType</c> falls through to the name itself, and for <c>Byte</c> that
    /// lands on a real BCL type. Presence of a row is not the invariant;
    /// emitting something that exists is.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(SubjectVocabularyCells))]
    public void ClassifiedExactlyWhenTheSubjectCompiles(string name, bool expectedClassified)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Grid
            pure Pick(v: {{name}}): Integer {
              return match v {
                _ => 0
              };
            }
            """);

        var classified = Trulic.Compiler.Analysis.MatchPatternPolicy.MatchPatternPolicyFunctions
                .ClassOfType(name)
            is not Trulic.Compiler.Analysis.MatchPatternPolicy.ScalarClass.Variants.Unclassified;
        var compiles = RoslynErrors(module).Length == 0;

        Assert.True(classified == expectedClassified,
            $"{name}: policy {(classified ? "classifies" : "declines")} it, "
            + $"expected {(expectedClassified ? "classified" : "declined")}.");
        Assert.True(compiles == expectedClassified,
            $"{name}: a wildcard-only subject {(compiles ? "compiles" : "does not compile")}, "
            + $"so it must {(compiles ? "be classified" : "decline")}.");
    }

    public static TheoryData<string, bool> SubjectVocabularyCells()
    {
        var data = new TheoryData<string, bool>();
        foreach (var (type, _) in Subjects)
            data.Add(type, true);
        // The names the subject axis excludes, as data rather than prose.
        foreach (var name in new[]
                 {
                     "Money", "Quantity", "Sku",
                     "Email", "Weight", "Length", "Volume",
                 })
        {
            data.Add(name, false);
        }
        return data;
    }

    /// <summary>
    /// The biconditional, with no cell-specific exemption: TRULIC2101 fires
    /// exactly when Roslyn rejects the emitted C#, and any other analysis error
    /// disqualifies the cell rather than deciding it.
    /// </summary>
    private static void AssertBiconditional(string source, string where)
    {
        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var refused = diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

        var otherErrors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();
        Assert.True(otherErrors.Count == 0,
            $"{where}: unrelated error(s) " + string.Join(", ", otherErrors.Select(d => d.Code)));

        var roslynErrors = RoslynErrors(module);

        Assert.True(
            refused == (roslynErrors.Length > 0),
            $"{where}: TRULIC2101 {(refused ? "fired" : "declined")}, Roslyn reported "
            + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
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
