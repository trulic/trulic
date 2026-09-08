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
    /// Two modules: the consumer declares its own <c>Err</c> and imports a
    /// same-named one. <paramref name="importClause"/> is written verbatim, so
    /// a selective list can hide the imported type.
    /// </summary>
    private static (AstNode Row, string Channel, RejectionScope Scope) Collision(
        string spelling, string importClause = "import Probe.Lib as L")
    {
        var consumer = TrulicParser.Parse($$"""
            module Probe.Consumer

            {{importClause}}

            error Err {
              Boom
            }

            pure F(n: Integer): Integer
              rejects Err
              verify "row" { (1) rejects {{spelling}} }
            {
              if (n == 1) { reject Err.Boom; }
              return n;
            }
            """);
        var lib = TrulicParser.Parse("""
            module Probe.Lib

            error Err {
              Boom
            }
            """);

        var function = consumer.Declarations.OfType<FunctionDecl>().Single();
        var value = function.VerifyBlocks[0].Assertions[0].Expected.RejectsValue;
        Assert.NotNull(value);
        return (value!, "Err", RejectionScope.For(consumer, [lib]));
    }

    /// <summary>
    /// A QUALIFIED owner resolves as a pair: the prefix names a module and the
    /// type is looked up in THAT module. Taking the owner's last segment and
    /// resolving it by name alone re-roots the spelling onto whichever
    /// same-named type the scope happens to list first — here the consumer's
    /// own — so a claim about the imported error silently became a claim about
    /// the local one.
    /// </summary>
    [Fact]
    public void AnImportedOwner_ResolvesInTheModuleThePrefixNames_NotTheFirstSameNamedType()
    {
        var (row, channel, scope) = Collision("L.Err.Boom");

        var target = RejectionForms.ResolveTarget(row, channel, scope);

        Assert.Equal(RejectionTargetKind.ForeignOwner, target.Kind);
        Assert.Equal("Probe.Lib", target.Domain!.DeclaringModule);
    }

    /// <summary>The consumer's own module name is a prefix too, and it names the
    /// consumer's declaration rather than the import that shares its name.</summary>
    [Fact]
    public void TheConsumersOwnModuleName_QualifiesItsOwnDeclaration()
    {
        var (row, channel, scope) = Collision("Probe.Consumer.Err.Boom");

        var target = RejectionForms.ResolveTarget(row, channel, scope);

        Assert.Equal(RejectionTargetKind.Resolved, target.Kind);
        Assert.Equal("Probe.Consumer", target.Domain!.DeclaringModule);
    }

    /// <summary>A prefix the module binds to nothing names no owner. Resolving
    /// the type half alone accepts it, because a real same-named type is
    /// visible unqualified.</summary>
    [Fact]
    public void APrefixTheModuleNeverBound_NamesNoOwner()
    {
        var (row, channel, scope) = Collision("Nowhere.Err.Boom");

        Assert.Equal(
            RejectionTargetKind.UnknownOwner,
            RejectionForms.ResolveTarget(row, channel, scope).Kind);
    }

    /// <summary>A selective import binds only the names it lists, so a type it
    /// leaves out is not reachable through the import's qualifier.</summary>
    [Fact]
    public void ATypeASelectiveImportLeavesOut_IsNotReachableThroughItsQualifier()
    {
        var (row, channel, scope) = Collision(
            "L.Err.Boom", "import Probe.Lib as L { Nothing }");

        Assert.Equal(
            RejectionTargetKind.UnknownOwner,
            RejectionForms.ResolveTarget(row, channel, scope).Kind);
    }
}
