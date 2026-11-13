using System.Linq;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// What a doc page shows of a mutation variant's text (#1392, ADR-0017):
/// every text that states a redacting subject's inputs or result, and every
/// text that renders a tagged field, reads as the placeholder; other text
/// and the variant's counts and verdicts stay as the run measured them.
/// </summary>
public class DocMutationRedactionTests
{
    private static readonly DocMutationRedaction Redaction = new([TrulicParser.Parse("""
        module M
        tag Secret propagates blocks [Logging]
        tag PII propagates
        union Grant {
          Open(@Secret S: Integer)
          Shut(@Secret S: Integer)
        }
        pure Secret(pin: @Secret Integer): Boolean { return pin > 1; }
        pure Hidden(n: Integer): @Secret Boolean { return n > 1; }
        pure Mailed(mail: @PII Integer): Boolean { return mail > 1; }
        """)]);

    private static DocMutationVariant Variant(string subject, string edit) =>
        new(subject, [subject], "RelationalSwap", edit, 1, DocMutationVerdict.EquivalentBySampling, DocEquivalenceVerdict.EquivalentBySampling,
            "TRULIC3017", "cause 41", "pin = 41", "(41) == false",
            new DocSamplingEvidence(7, 10, 10, 9, 1, 0, 2, true, ["pin = 41", "pin = 42"], new string('a', 64), ["pin: Integer"],
                "limit 41", "TRULIC3018", "prover 41"),
            OracleRows: 2, ExecutedRows: 2, SiteReached: true, InDenominator: true,
            ComparedInput: [new DocMutationInputValue("pin", "41")], VariantRejectionDisplay: "E.Bad(41)");

    [Theory]
    [InlineData("M.Secret")]
    [InlineData("M.Hidden")]
    public void ASubjectWhoseInputsOrResultCarryARedactingTag_ShowsNoTextThatStatesThem(string subject)
    {
        var shown = Redaction.Shown(Variant(subject, "> -> >="));

        const string placeholder = "[redacted]";
        Assert.Equal(
            Variant(subject, "> -> >=") with
            {
                Cause = placeholder, Witness = placeholder, Row = placeholder,
                ComparedInput = [new DocMutationInputValue("pin", placeholder)], VariantRejectionDisplay = placeholder,
                Sampling = Variant(subject, "> -> >=").Sampling! with
                {
                    BoundaryInputs = [placeholder, placeholder], Limitation = placeholder, ProverCause = placeholder,
                },
            },
            shown, new VariantComparer());
        // The edit of a relational swap states operators, not a value
        // (MutationDisclosurePolicy.TextOf).
        Assert.Equal("> -> >=", shown.Edit);
    }

    [Fact]
    public void ANonRedactingSubject_KeepsItsText_AndATaggedFieldEditIsThePlaceholder()
    {
        var plain = Variant("M.Mailed", "> -> >=");
        Assert.Equal(plain, Redaction.Shown(plain), new VariantComparer());

        var edit = Redaction.Shown(Variant("M.Mailed", "Grant.Open { S: 9 } -> Grant.Shut { S: 9 }"));
        Assert.Equal("[redacted]", edit.Edit);
        Assert.Equal("pin = 41", edit.Witness);
    }

    /// <summary>
    /// Every operator the generator can emit maps to the policy, and the
    /// policy's text per operator is the one an independent reading of each
    /// producer gives: an operator, mode, precision or name list prints no
    /// value; an expression prints the values it writes; a guard deletion
    /// prints its condition.
    /// </summary>
    [Fact]
    public void EveryMutationOperator_MapsToThePolicy_WithItsText()
    {
        var expected = new Dictionary<(string Op, bool ByIncrement), string>
        {
            [("RelationalSwap", false)] = "Operator",
            [("ArithmeticSwap", false)] = "Operator",
            [("BooleanConnectiveSwap", false)] = "Operator",
            [("NegationRemoval", false)] = "Expression",
            [("RoundingModeFlip", false)] = "Operator",
            [("RejectionKindSwap", false)] = "Expression",
            [("TableCellFlip", false)] = "Expression",
            [("MatchArmResultStep", false)] = "Expression",
            [("IntrinsicCallReplacement", false)] = "Expression",
            [("CollationCapabilityElision", false)] = "Expression",
            [("ArrowTargetSwap", false)] = "Expression",
            [("ArrowGuardEdit", false)] = "Expression",
            [("ArrowReorder", false)] = "Expression",
            [("ArgumentTransposition", false)] = "Expression",
            [("ParameterTransposition", false)] = "Operator",
            [("RoundingDigitStep", false)] = "Operator",
            [("RoundingDigitStep", true)] = "Expression",
            [("VariantValueStep", false)] = "Expression",
            [("GuardDeletion", false)] = "Guard",
            [("CheckOperandDrop", false)] = "Expression",
            [("ConditionNegation", false)] = "Guard",
        };
        var operators = Enum.GetValues<Trulic.Compiler.Analysis.Mutation.MutationOp>();
        Assert.Equal(20, operators.Length);
        Assert.Equal(20, operators.Select(DocMutationRedaction.OperatorOf).Distinct().Count());
        // A rounding step has two forms: `to N` and `by` an increment.
        var actual = new Dictionary<(string Op, bool ByIncrement), string>();
        foreach (var op in operators)
            foreach (var byIncrement in op == Trulic.Compiler.Analysis.Mutation.MutationOp.RoundingDigitStep ? new[] { false, true } : [false])
                actual[(op.ToString(), byIncrement)] = MutationDisclosurePolicy.MutationDisclosurePolicyFunctions
                    .TextOf(DocMutationRedaction.OperatorOf(op), byIncrement).GetType().Name;
        Assert.Equal(expected.OrderBy(e => e.Key.ToString(), StringComparer.Ordinal), actual.OrderBy(e => e.Key.ToString(), StringComparer.Ordinal));
        Assert.Equal([("Expression", 13), ("Guard", 2), ("Operator", 6)],
            actual.GroupBy(e => e.Value).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
    }

    /// <summary>The policy hides an edit in exactly one of its 18
    /// combinations: an expression in a value position of a function whose
    /// return redacts.</summary>
    [Fact]
    public void ShowsEdit_HidesOnlyAnExpressionInAProtectedValuePosition()
    {
        var texts = new[] { MutationDisclosurePolicy.EditText.Operator, MutationDisclosurePolicy.EditText.Expression, MutationDisclosurePolicy.EditText.Guard };
        var positions = new[] { MutationDisclosurePolicy.EditPosition.Value, MutationDisclosurePolicy.EditPosition.Condition, MutationDisclosurePolicy.EditPosition.Rejection };
        var hidden = (from text in texts from position in positions from redacts in new[] { false, true }
                      where !MutationDisclosurePolicy.MutationDisclosurePolicyFunctions.ShowsEdit(text, position, redacts)
                      select $"{text.GetType().Name} {position.GetType().Name} {redacts}").ToList();
        Assert.Equal(["Expression Value True"], hidden);
    }

    /// <summary>
    /// The position each edit of a real source takes: a returned value, a
    /// let-bound value and an arm's result can reach the result; an
    /// <c>if</c> condition, an arm's pattern and guard, a check's condition
    /// and a rejection's payload cannot. The variants and their identities
    /// come from the generator, as a build files them.
    /// </summary>
    [Fact]
    public void AnEditsPosition_DecidesWhetherATaggedReturnHidesIt()
    {
        var module = TrulicParser.Parse("""
            module P
            tag Secret propagates blocks [Logging]
            union Grant {
              Open(Code: Integer)
              Shut(Code: Integer)
            }
            error E {
              Bad(Code: Integer)
              Worse(Code: Integer)
            }
            pure Pick(n: Integer, s: Grant): @Secret Grant
              rejects E
              check n >= 0 rejects E.Bad(1)
            {
              if (n > 9000) {
                reject E.Worse(2);
              }
              let g = Grant.Open(3);
              return match s {
                Grant.Open(c) when c > 5 => g
                _ => Grant.Shut(4)
              };
            }
            pure Plain(n: Integer): Grant {
              return Grant.Open(5);
            }
            """);
        var redaction = new DocMutationRedaction([module]);
        var variants = Trulic.Verification.Mutation.MutationRatchet.InRunOrder(
            Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(module, [module]));
        var identities = Trulic.Verification.Mutation.MutationRatchet.Identities(variants);
        var shown = variants.Select(variant =>
        {
            var (op, edit, occurrence) = identities[variant];
            var doc = new DocMutationVariant(variant.TargetFqn, [variant.TargetFqn], op, edit, occurrence,
                DocMutationVerdict.DistinguishedByRowFailure, null, null, null, null, null, null);
            return $"{variant.TargetFqn} {op}: {edit} => {redaction.Shown(doc).Edit}";
        }).ToList();

        Assert.Equal(string.Join("\n", (string[])[
            "P.Pick CheckOperandDrop: n >= 0 -> true => n >= 0 -> true",
            "P.Pick RelationalSwap: >= -> > => >= -> >",
            "P.Pick RejectionKindSwap: E.Bad(1) -> E.Worse(1) => E.Bad(1) -> E.Worse(1)",
            "P.Pick GuardDeletion: if (n > 9000) { … } -> (removed) => if (n > 9000) { … } -> (removed)",
            "P.Pick RelationalSwap: > -> >= => > -> >=",
            "P.Pick RejectionKindSwap: E.Worse(2) -> E.Bad(2) => E.Worse(2) -> E.Bad(2)",
            "P.Pick VariantValueStep: Grant.Open(3) -> Grant.Shut(3) => [redacted]",
            "P.Pick GuardDeletion: Grant.Open(c) when c > 5 -> Grant.Open(c) => Grant.Open(c) when c > 5 -> Grant.Open(c)",
            "P.Pick RelationalSwap: > -> >= => > -> >=",
            "P.Pick MatchArmResultStep: Grant.Shut(4) -> Grant.Open(4) => [redacted]",
            "P.Plain VariantValueStep: Grant.Open(5) -> Grant.Shut(5) => Grant.Open(5) -> Grant.Shut(5)",
        ]), string.Join("\n", shown));
    }

    /// <summary>Records compare their lists by reference; this compares them by content.</summary>
    private sealed class VariantComparer : System.Collections.Generic.IEqualityComparer<DocMutationVariant>
    {
        public bool Equals(DocMutationVariant? x, DocMutationVariant? y) =>
            System.Text.Json.JsonSerializer.Serialize(x, DocJson.Options) == System.Text.Json.JsonSerializer.Serialize(y, DocJson.Options);

        public int GetHashCode(DocMutationVariant obj) => 0;
    }
}
