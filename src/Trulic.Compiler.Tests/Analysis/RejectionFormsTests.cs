using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The owner every consumer reads to decide which error member a rejection
/// spells, and which declaration that member names: the contract validator's
/// obligation count, the row analyzer's diagnostics, the manifest's emitted row
/// check, and the rejection witness index.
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


    /// <summary>
    /// A consumer and the library it imports, each declaring its own error type.
    /// <paramref name="importClause"/> is written verbatim, so a selective list
    /// can hide the imported type.
    /// <para>
    /// The two types are deliberately NOT same-named: a local declaration and an
    /// import that share a name is a module <c>TRULIC2003</c> refuses, so a
    /// fixture built on one would measure the mechanism on a program the
    /// compiler never accepts.
    /// </para>
    /// </summary>
    private static (AstNode Row, string Channel, RejectionScope Scope) Scoped(
        string spelling, string importClause = "import Probe.Lib as L")
    {
        var consumer = TrulicParser.Parse($$"""
            module Probe.Consumer

            {{importClause}}

            error Mine {
              Boom
            }

            pure F(n: Integer): Integer
              rejects Mine
              verify "row" { (1) rejects {{spelling}} }
            {
              if (n == 1) { reject Mine.Boom; }
              return n;
            }
            """);
        var lib = TrulicParser.Parse("""
            module Probe.Lib

            shape Other {
              N: Integer
            }

            error Hidden {
              Boom
            }
            """);

        var function = consumer.Declarations.OfType<FunctionDecl>().Single();
        var value = function.VerifyBlocks[0].Assertions[0].Expected.RejectsValue;
        Assert.NotNull(value);
        return (value!, "Mine", RejectionScope.For(consumer, [lib]));
    }

    /// <summary>
    /// A QUALIFIED owner resolves as a pair: the prefix names a module and the
    /// type is looked up in THAT module. The domain that comes back carries the
    /// module that declared it, so the answer is checkable rather than a name
    /// that two modules could both have supplied.
    /// </summary>
    [Fact]
    public void AnImportedOwner_ResolvesInTheModuleThePrefixNames()
    {
        var (row, channel, scope) = Scoped("L.Hidden.Boom");

        var target = RejectionForms.ResolveTarget(row, channel, scope);

        Assert.Equal(RejectionTargetKind.ForeignOwner, target.Kind);
        Assert.Equal("Probe.Lib", target.Domain!.DeclaringModule);
    }

    /// <summary>The consumer's own module name is a prefix too, and it names the
    /// consumer's declaration.</summary>
    [Fact]
    public void TheConsumersOwnModuleName_QualifiesItsOwnDeclaration()
    {
        var (row, channel, scope) = Scoped("Probe.Consumer.Mine.Boom");

        var target = RejectionForms.ResolveTarget(row, channel, scope);

        Assert.Equal(RejectionTargetKind.Resolved, target.Kind);
        Assert.Equal("Probe.Consumer", target.Domain!.DeclaringModule);
    }

    /// <summary>A prefix the module binds to nothing names no owner, even when
    /// the type half alone is a name the module can see.</summary>
    [Fact]
    public void APrefixTheModuleNeverBound_NamesNoOwner()
    {
        var (row, channel, scope) = Scoped("Nowhere.Mine.Boom");

        Assert.Equal(
            RejectionTargetKind.UnknownOwner,
            RejectionForms.ResolveTarget(row, channel, scope).Kind);
    }

    /// <summary>A selective import binds only the names it lists, so a type it
    /// leaves out is not reachable through the import's qualifier — the face
    /// <c>probes/967-rejection-owner-behind-a-qualifier</c> holds end to
    /// end.</summary>
    [Fact]
    public void ATypeASelectiveImportLeavesOut_IsNotReachableThroughItsQualifier()
    {
        var (row, channel, scope) = Scoped(
            "L.Hidden.Boom", "import Probe.Lib as L { Other }");

        Assert.Equal(
            RejectionTargetKind.UnknownOwner,
            RejectionForms.ResolveTarget(row, channel, scope).Kind);
    }
}
