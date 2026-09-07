using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The owner three consumers read to decide which error member a rejection
/// spells — the contract validator's obligation count, the manifest's emitted
/// row check, and the rejection witness index. Each held its own switch and
/// they disagreed: the manifest saw one spelling of four, the witness index
/// three.
/// </summary>
public class RejectionFormsTests
{
    /// <summary>The rejection expression of the single row in a module built
    /// around <paramref name="spelling"/>.</summary>
    private static AstNode RowValue(string spelling)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.Forms

            error E {
              Alpha(Max: Integer)
            }

            pure F(n: Integer): Integer
              rejects E
              verify "happy" { (5) == 5 }
              verify "row" { (1) rejects {{spelling}} }
            {
              if (n == 1) { reject E.Alpha { Max: 10 }; }
              return n;
            }
            """);

        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var value = function.VerifyBlocks[1].Assertions[0].Expected.RejectsValue;
        Assert.NotNull(value);
        return value!;
    }

    [Theory]
    [InlineData("Alpha", null)]
    [InlineData("E.Alpha", "E")]
    [InlineData("Alpha(10)", null)]
    [InlineData("E.Alpha(10)", "E")]
    [InlineData("Alpha { Max: 10 }", null)]
    [InlineData("E.Alpha { Max: 10 }", "E")]
    public void EverySpelling_NamesTheSameMember_AndReportsTheOwnerItWrote(
        string spelling, string? owner)
    {
        var form = RejectionForms.Resolve(RowValue(spelling));

        Assert.NotNull(form);
        Assert.Equal("Alpha", form!.Value.Variant);
        Assert.Equal(owner, form.Value.Owner);
        Assert.Equal("Alpha", RejectionForms.VariantOf(RowValue(spelling)));
    }

    [Theory]
    [InlineData("Alpha", false)]
    [InlineData("E.Alpha", false)]
    [InlineData("Alpha(10)", true)]
    [InlineData("E.Alpha { Max: 10 }", true)]
    public void OnlyASpellingThatWritesAPayload_CarriesOne(string spelling, bool writesPayload)
    {
        var form = RejectionForms.Resolve(RowValue(spelling));

        Assert.NotNull(form);
        Assert.Equal(writesPayload, form!.Value.HasPayload);
    }

    [Fact]
    public void APositionalPayload_IsTheCallsArguments()
    {
        var form = RejectionForms.Resolve(RowValue("Alpha(10)"));

        var argument = Assert.Single(form!.Value.PositionalPayload!);
        Assert.Equal("10", Assert.IsType<LiteralExpr>(argument).RawValue);
        Assert.Null(form.Value.NamedPayload);
    }

    [Fact]
    public void ABracedPayload_IsTheConstructorsAssignments()
    {
        var form = RejectionForms.Resolve(RowValue("Alpha { Max: 10 }"));

        var assignment = Assert.Single(form!.Value.NamedPayload!);
        Assert.Equal(["Max"], assignment.Path);
        Assert.Null(form.Value.PositionalPayload);
    }

    /// <summary>
    /// An import qualifier sits in front of the error type, so the owner is
    /// every segment before the member rather than the one before it. A
    /// consumer that needs the type name takes the owner's last segment.
    /// </summary>
    [Fact]
    public void AQualifiedOwner_KeepsEverySegmentBeforeTheMember()
    {
        var form = RejectionForms.Resolve(
            new QualifiedIdentifierExpr(["L", "E", "Alpha"], new SourceLocation(1, 1)));

        Assert.Equal("Alpha", form!.Value.Variant);
        Assert.Equal("L.E", form.Value.Owner);
    }

    /// <summary>
    /// A decline returns nothing. The manifest reads that as an undischarged
    /// row rather than a pass, so a spelling this owner does not know costs a
    /// row that stops claiming.
    /// </summary>
    [Fact]
    public void AnExpressionThatNamesNoMember_Declines()
    {
        Assert.Null(RejectionForms.Resolve(
            new LiteralExpr(LiteralKind.Integer, "5", new SourceLocation(1, 1))));
    }
}
