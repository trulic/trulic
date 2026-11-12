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
        pure Hidden(n: Integer): @Secret Integer { return n; }
        pure Mailed(mail: @PII Integer): Boolean { return mail > 1; }
        """)]);

    private static DocMutationVariant Variant(string subject, string edit) =>
        new(subject, [subject], "RelationalSwap", edit, 1, DocMutationVerdict.EquivalentBySampling, DocEquivalenceVerdict.EquivalentBySampling,
            "TRULIC3017", "cause 41", "pin = 41", "(41) == false",
            new DocSamplingEvidence(7, 10, 10, 9, 1, 0, 2, true, ["pin = 41", "pin = 42"], new string('a', 64), ["pin: Integer"],
                "limit 41", "TRULIC3018", "prover 41"),
            OracleRows: 2, ExecutedRows: 2, SiteReached: true, InDenominator: true, RowNote: "note 41");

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
                Cause = placeholder, Witness = placeholder, Row = placeholder, RowNote = placeholder,
                Sampling = Variant(subject, "> -> >=").Sampling! with
                {
                    BoundaryInputs = [placeholder, placeholder], Limitation = placeholder, ProverCause = placeholder,
                },
            },
            shown, new VariantComparer());
        // The edit states the operators of the body, not a value.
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

    /// <summary>Records compare their lists by reference; this compares them by content.</summary>
    private sealed class VariantComparer : System.Collections.Generic.IEqualityComparer<DocMutationVariant>
    {
        public bool Equals(DocMutationVariant? x, DocMutationVariant? y) =>
            System.Text.Json.JsonSerializer.Serialize(x, DocJson.Options) == System.Text.Json.JsonSerializer.Serialize(y, DocJson.Options);

        public int GetHashCode(DocMutationVariant obj) => 0;
    }
}
