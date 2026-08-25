using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A row input answers to its slot's declared type whichever KIND of row it
/// sits in — <c>verify</c>, <c>proof</c> or <c>conjecture</c> (routed from
/// #853).
/// <para>
/// <c>TypeChecker.CheckVerifyRowInputs</c> walked <c>fn.VerifyBlocks</c> alone.
/// A <c>proof</c> and a <c>conjecture</c> row bind the SAME slots through the
/// same owner — <c>RowInputSlots.Of</c>, which <c>SmtEncoder.EncodeAssertion</c>
/// also binds from — so their inputs reached neither that walk nor
/// <c>ScalarLiteralOperands.Collect</c>. Not the <c>where</c> clause: a
/// comparison operand there is covered, and
/// <see cref="AWhereClauseOperand_WasAlreadyCovered"/> keeps that measured
/// rather than assumed.
/// </para>
/// <para>
/// The dangerous text is the one that parses LENIENTLY. The emitted literal
/// parse carries <c>AssumeUniversal</c>, so a text stating no zone still yields
/// a number — inventing the midnight and the <c>Z</c> nobody wrote. A text
/// that spells no instant at all is the harmless case: it fails every parse.
/// Both axes are crossed below, because a gate closed only against the second
/// would read as closed.
/// </para>
/// </summary>
public class RowInputTextGateTests
{
    /// <summary>
    /// The three row kinds, spelled as the source fragment each takes. A
    /// <c>proof</c> and a <c>conjecture</c> bind their tuple positionally into
    /// the same parameters a <c>verify</c> row does.
    /// </summary>
    /// <summary>A text that names a value of each slot type, for the happy-path
    /// row a claim-bearing function is required to carry (TRULIC3001).</summary>
    private static string Sample(string slotType) => slotType switch
    {
        "Instant" => "\"2026-06-11T09:30:00Z\"",
        "DateTime" => "\"2026-06-11T09:30\"",
        "Duration" => "\"P180D\"",
        "Date" => "\"2026-06-11\"",
        "Time" => "\"09:30:00\"",
        "Uuid" => "\"11111111-1111-1111-1111-111111111111\"",
        _ => throw new ArgumentOutOfRangeException(nameof(slotType), slotType, "No sample"),
    };

    private static string Row(string kind, string slotType, string input)
    {
        if (kind == "verify")
            return $"  verify \"the row under test\" {{\n    ({input}) == {input}\n  }}\n";

        // A claim row needs a concrete happy path beside it, and its `forall`
        // binds the SLOT's type — the tuple binds positionally into the same
        // parameter, so a binding of any other type would measure a slot
        // mismatch instead of the text rule.
        return $"  verify \"the required happy path\" {{\n    ({Sample(slotType)}) == {Sample(slotType)}\n  }}\n"
            + $"  {kind} \"the row under test\" forall (at: {slotType}) {{\n"
            + $"    ({input}) == {input}\n  }}\n";
    }

    private static string Module(string kind, string slotType, string input) => $$"""
        module Test.RowInput

        pure Echo(at: {{slotType}}): {{slotType}}
        {{Row(kind, slotType, input)}}{
          return at;
        }
        """;

    private static readonly string[] RowKinds = ["verify", "proof", "conjecture"];

    /// <summary>
    /// The text axis, crossed against every row kind. Each row names the slot,
    /// the text, and the code the text rule owes it.
    /// <para>
    /// The first two <c>Instant</c> rows are the ones that matter: both PARSE
    /// under the emitted styles and neither states a zone, so accepting either
    /// stores an instant the author never wrote. The third spells no instant at
    /// all and is the easy case — a gate that caught only it would look closed.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string, string> DangerousTexts()
    {
        (string Slot, string Text, string Code)[] rows =
        [
            ("Instant", "\"2026-06-11\"", DiagnosticCodes.InstantLiteralWithoutOffset),
            ("Instant", "\"2026-06-11T09:30\"", DiagnosticCodes.InstantLiteralWithoutOffset),
            ("Instant", "\"abc\"", DiagnosticCodes.InstantLiteralWithoutOffset),
            ("DateTime", "\"2026-06-11T09:30:00Z\"", DiagnosticCodes.ZonedDateTimeLiteral),
            ("Duration", "\"P1M\"", DiagnosticCodes.DurationLiteralNotADuration),
            ("Date", "\"abc\"", DiagnosticCodes.ScalarLiteralNamesNoValue),
            ("Time", "\"abc\"", DiagnosticCodes.ScalarLiteralNamesNoValue),
            ("Uuid", "\"abc\"", DiagnosticCodes.ScalarLiteralNamesNoValue),
        ];

        var data = new TheoryData<string, string, string, string>();
        foreach (var kind in RowKinds)
        foreach (var (slot, text, code) in rows)
            data.Add(kind, slot, text, code);
        return data;
    }

    [Theory]
    [MemberData(nameof(DangerousTexts))]
    public void ARowInputNamingNoValue_IsRefusedInEveryRowKind(
        string kind, string slotType, string text, string code)
    {
        Assert.Equal([code], Codes(Module(kind, slotType, text)));
    }

    /// <summary>
    /// Silence, at the same three row kinds: a text that DOES name a value of
    /// the slot. Every one analyses clean and emit-compiles, so the widened
    /// walk cannot be refusing the legal half of the axis.
    /// </summary>
    public static TheoryData<string, string, string> AcceptedTexts()
    {
        (string Slot, string Text)[] rows =
        [
            ("Instant", "\"2026-06-11T09:30:00Z\""),
            ("Instant", "\"2026-06-11T11:30:00+02:00\""),
            ("DateTime", "\"2026-06-11T09:30\""),
            ("Duration", "\"P180D\""),
            ("Date", "\"2026-06-11\""),
            ("Time", "\"09:30:00\""),
            ("Uuid", "\"11111111-1111-1111-1111-111111111111\""),
        ];

        var data = new TheoryData<string, string, string>();
        foreach (var kind in RowKinds)
        foreach (var (slot, text) in rows)
            data.Add(kind, slot, text);
        return data;
    }

    [Theory]
    [MemberData(nameof(AcceptedTexts))]
    public void ARowInputNamingAValue_StaysLegalInEveryRowKind(
        string kind, string slotType, string text)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module(kind, slotType, text))]);

        Assert.True(outcome.Render() == "clean",
            $"A {kind} row input {text} at a `{slotType}` slot is '{outcome.Render()}' but names "
            + "a value of that type.\n" + outcome.Detail);
    }

    /// <summary>
    /// The sharpest silence row: a <c>proof</c> row whose input is the
    /// <c>forall</c> BINDING rather than a literal. The widened walk reads row
    /// inputs in an EMPTY scope, so an identifier resolves to nothing and the
    /// rule declines — which is the conservative direction. A walk that guessed
    /// a type here would refuse the ordinary spelling of every proof row.
    /// </summary>
    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void ARowInputNamingAForallBinding_IsNotJudged(string kind)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.BindingInput

            pure Echo(at: Instant): Instant
              verify "the required happy path" {
                ("2026-06-11T09:30:00Z") == "2026-06-11T09:30:00Z"
              }
              {{kind}} "the binding fills its own slot" forall (at: Instant) {
                (at) == at
              }
            {
              return at;
            }
            """)]);

        Assert.True(outcome.Render() == "clean", outcome.Detail);
    }

    /// <summary>
    /// The half #853's review had right, kept measured. A comparison operand
    /// inside a <c>where</c> filter reaches <c>ScalarLiteralOperands.Collect</c>
    /// and was already refused, so the hole was never the <c>where</c> clause.
    /// Without this row the fix above could be credited with coverage it did
    /// not add.
    /// </summary>
    [Fact]
    public void AWhereClauseOperand_WasAlreadyCovered()
    {
        Assert.Equal(
            [DiagnosticCodes.InstantLiteralWithoutOffset],
            Codes("""
                module Test.WhereOperand

                pure Echo(at: Instant): Instant
                  verify "the required happy path" {
                    ("2026-06-11T09:30:00Z") == "2026-06-11T09:30:00Z"
                  }
                  proof "the filter compares a text" forall (at: Instant) where (at >= "2026-06-11") {
                    (at) == at
                  }
                {
                  return at;
                }
                """));
    }

    /// <summary>
    /// The EXPECTED side of a claim row, which is a slot too — the row's
    /// <c>==</c> puts the expectation against the function's success type. A
    /// walk that read only the input tuple would leave it open, which is the
    /// blindness `ExpressionRootEnumerator` documents.
    /// </summary>
    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void TheExpectedSideOfAClaimRow_IsJudgedToo(string kind)
    {
        Assert.Equal(
            [DiagnosticCodes.InstantLiteralWithoutOffset],
            Codes($$"""
                module Test.ExpectedSide

                pure Echo(at: Instant): Instant
                  verify "the required happy path" {
                    ("2026-06-11T09:30:00Z") == "2026-06-11T09:30:00Z"
                  }
                  {{kind}} "the expectation names a bare date" forall (at: Instant) {
                    (at) == "2026-06-11"
                  }
                {
                  return at;
                }
                """));
    }

    /// <summary>
    /// The axis is DERIVED from the AST, not listed here. Every row-bearing
    /// block kind a <c>FunctionDecl</c> carries — found by reading its
    /// constructor parameters and properties for a list whose element type has
    /// an <c>Assertions</c> list of <c>VerifyAssertion</c> — must be gated.
    /// <para>
    /// One side comes from reflection and the other from the pipeline, so this
    /// is not a claim about a claim. The keyword each kind is spelled with is
    /// derived too (<c>ProofBlock</c> to <c>proof</c>), and a kind whose
    /// keyword that guess gets wrong fails as a PARSE error, which
    /// <c>InvariantClassifier</c> reports as a harness fault rather than a
    /// classification.
    /// </para>
    /// <para>
    /// This is what makes the gate survive a fourth row kind. Enumerating the
    /// three by hand would pass on the day one was added and gate nothing —
    /// which is the shape of the hole this test exists because of.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryRowKindAFunctionCarries_IsGated()
    {
        var kinds = RowBearingKinds().ToList();

        Assert.True(kinds.Count >= 3,
            "The reflection found " + kinds.Count + " row-bearing block kind(s) on FunctionDecl. "
            + "It must find at least verify, proof and conjecture; a derivation that returns "
            + "less than the axis makes every assertion below vacuous.");

        var ungated = new List<string>();
        foreach (var keyword in kinds)
        {
            var codes = Codes(Module(keyword, "Instant", "\"2026-06-11\""));
            if (!codes.Contains(DiagnosticCodes.InstantLiteralWithoutOffset, StringComparer.Ordinal))
                ungated.Add($"{keyword} (got [{string.Join(", ", codes)}])");
        }

        Assert.True(ungated.Count == 0,
            "Row kind(s) whose inputs no walk gates: " + string.Join(", ", ungated)
            + ".\nAdd the kind to TypeChecker.RowsOf. A row that reaches neither "
            + "ScalarLiteralOperands.Collect nor CheckVerifyRowInputs carries a text nothing "
            + "reads, and a claim row is never emitted so Roslyn will not catch it either.");
    }

    /// <summary>
    /// The keyword for each block kind on <c>FunctionDecl</c> that holds a list
    /// of <c>VerifyAssertion</c>.
    /// </summary>
    private static IEnumerable<string> RowBearingKinds()
    {
        var fn = typeof(Trulic.Compiler.Ast.FunctionDecl);
        var members = fn.GetProperties()
            .Select(p => p.PropertyType)
            .Concat(fn.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType));

        return members
            .Where(t => t.IsGenericType
                && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            .Select(t => t.GetGenericArguments()[0])
            .Where(HoldsAssertions)
            .Select(t => t.Name.EndsWith("Block", StringComparison.Ordinal)
                ? t.Name.Substring(0, t.Name.Length - "Block".Length).ToLowerInvariant()
                : t.Name.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);
    }

    private static bool HoldsAssertions(Type blockType) =>
        blockType.GetProperties().Any(p =>
            p.Name == "Assertions"
            && p.PropertyType.IsGenericType
            && p.PropertyType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
            && p.PropertyType.GetGenericArguments()[0] == typeof(Trulic.Compiler.Ast.VerifyAssertion));

    private static IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string[] Codes(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
