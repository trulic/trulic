using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis.Binding;

/// <summary>
/// Tests for <see cref="SelfFieldReads"/>: where no <c>self</c> is in scope, a transition reads <c>self.Field</c> as the
/// field <c>Field</c>, and a reader of that scope takes the read as written, with the field at the head of its path.
/// </summary>
public class SelfFieldReadsTests
{
    private static SourceLocation Loc => new(1, 1);

    private static AstNode Self => new IdentifierExpr("self", Loc);

    [Fact]
    public void ADottedRead_ThroughSelf_ReadsThePathAfterIt()
    {
        Assert.Equal(["Count"], SelfFieldReads.PathOf(new QualifiedIdentifierExpr(["self", "Count"], Loc)));
        Assert.Equal(["Inner", "Size"], SelfFieldReads.PathOf(new QualifiedIdentifierExpr(["self", "Inner", "Size"], Loc)));
        Assert.Equal(["Count"], SelfFieldReads.PathOf(new MemberAccessExpr(Self, "Count", Loc)));
    }

    [Fact]
    public void ARead_NotThroughSelf_ReadsNoField()
    {
        Assert.Null(SelfFieldReads.PathOf(Self));
        Assert.Null(SelfFieldReads.PathOf(new IdentifierExpr("Count", Loc)));
        Assert.Null(SelfFieldReads.PathOf(new QualifiedIdentifierExpr(["Order", "Count"], Loc)));
        Assert.Null(SelfFieldReads.PathOf(new MemberAccessExpr(new IdentifierExpr("order", Loc), "Count", Loc)));
    }

    [Fact]
    public void TheHeads_OfAReadThroughSelf_AreItsField()
    {
        var guard = new BinaryExpr(
            new QualifiedIdentifierExpr(["self", "Inner", "Size"], Loc), ">",
            new IdentifierExpr("k", Loc), Loc);
        var heads = new HashSet<string>(StringComparer.Ordinal);

        SelfFieldReads.CollectHeads(guard, heads);

        Assert.Equal(["Inner", "k"], heads.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AnOperand_ByName_SpellsEachReadThroughSelfByItsField_AndKeepsTheRestAsWritten()
    {
        var untouched = new IdentifierExpr("k", Loc);
        var operand = new BinaryExpr(new QualifiedIdentifierExpr(["self", "N"], Loc), "-", untouched, Loc);

        var byName = Assert.IsType<BinaryExpr>(SelfFieldReads.ByName(operand));

        Assert.Equal("N", Assert.IsType<IdentifierExpr>(byName.Left).Name);
        Assert.Same(untouched, byName.Right);
        var plain = new BinaryExpr(new IdentifierExpr("N", Loc), "-", untouched, Loc);
        Assert.Same(plain, SelfFieldReads.ByName(plain));
    }
}
