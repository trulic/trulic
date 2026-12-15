using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis.Binding;

/// <summary>
/// Tests for <see cref="SelfFieldReads"/>: where no <c>self</c> is in scope, a transition reads <c>self.Field</c> as the
/// field <c>Field</c>, and a reader of that scope takes the read as written, with the field at the head of its path.
/// </summary>
public class SelfFieldReadsTests
{
    private static SyntaxView Expr(string source) => TrulicParser.ParseExpression(source);

    [Fact]
    public void ADottedRead_ThroughSelf_ReadsThePathAfterIt()
    {
        Assert.Equal(["Count"], SelfFieldReads.PathOf(Expr("self.Count")));
        Assert.Equal(["Inner", "Size"], SelfFieldReads.PathOf(Expr("self.Inner.Size")));
        Assert.Equal(["Count"], SelfFieldReads.PathOf(Expr("(self).Count")));
    }

    [Fact]
    public void ARead_NotThroughSelf_ReadsNoField()
    {
        Assert.Null(SelfFieldReads.PathOf(Expr("self")));
        Assert.Null(SelfFieldReads.PathOf(Expr("Count")));
        Assert.Null(SelfFieldReads.PathOf(Expr("Order.Count")));
        Assert.Null(SelfFieldReads.PathOf(Expr("order.Count")));
    }

    [Fact]
    public void TheHeads_OfAReadThroughSelf_AreItsField()
    {
        var guard = Expr("self.Inner.Size > k");
        var heads = new HashSet<string>(StringComparer.Ordinal);

        SelfFieldReads.CollectHeads(guard, heads);

        Assert.Equal(["Inner", "k"], heads.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AnOperand_ByName_SpellsEachReadThroughSelfByItsField_AndKeepsTheRestAsWritten()
    {
        var operand = Assert.IsType<BinaryExpressionSyntax>(Expr("self.N - k"));

        var byName = Assert.IsType<BinaryExpressionSyntax>(SelfFieldReads.ByName(operand));

        Assert.Equal("N", Assert.IsType<NameExpressionSyntax>(byName.Left).Name);
        Assert.Same(operand.Right!.Node.Green, byName.Right!.Node.Green);
        var plain = Expr("N - k");
        Assert.Same(plain, SelfFieldReads.ByName(plain));
    }
}
