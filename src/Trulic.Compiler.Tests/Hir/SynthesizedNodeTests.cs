using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Hir;

/// <summary>A synthesized node has no written syntax, so its written-form accessors read the form it would be written
/// as (<see cref="Synthesis.FormNameOf"/>).</summary>
public sealed class SynthesizedNodeTests
{
    private static readonly SourceLocation At = new(3, 5);

    private static BoundUnresolvedReference Name(string name) =>
        new(Synthesis.NoSyntax, null, name) { Synthesized = true, SynthesizedAt = At };

    [Fact]
    public void ASynthesizedIndex_IsWrittenAsAnIndex_AndIsAReceiver()
    {
        var index = new BoundIndex(Synthesis.NoSyntax, null, Name("items"), Name("i")) { Synthesized = true, SynthesizedAt = At };

        Assert.Equal(nameof(IndexExpr), index.FormName);
        Assert.True(index.IsWrittenReceiver);
        Assert.False(index.IsWrittenName);
        Assert.Null(index.WrittenHead);
        Assert.Null(index.WrittenLocation);
    }

    [Fact]
    public void ASynthesizedSelfFieldInDottedForm_HasSelfAsItsHead()
    {
        var field = new BoundFieldReference(Synthesis.NoSyntax, null, "Balance", new BoundFieldSymbol("Balance"), WrittenWithSelf: true)
        {
            Synthesized = true, SynthesizedAt = At,
        };

        Assert.Equal(nameof(QualifiedIdentifierExpr), field.FormName);
        Assert.True(field.IsWrittenName);
        Assert.Equal("self", field.WrittenHead);
        Assert.Null(field.WrittenName);
    }

    [Fact]
    public void ASynthesizedSelfFieldAsAMemberAccess_HasNoHead()
    {
        var field = new BoundFieldReference(Synthesis.NoSyntax, null, "Balance", new BoundFieldSymbol("Balance"), WrittenWithSelf: true)
        {
            SelfObject = Name("self"), Synthesized = true, SynthesizedAt = At,
        };

        Assert.Equal(nameof(MemberAccessExpr), field.FormName);
        Assert.True(field.IsWrittenReceiver);
        Assert.Null(field.WrittenHead);
    }

    [Fact]
    public void ASynthesizedBareName_IsItsOwnHead()
    {
        var name = Name("amount");

        Assert.Equal(nameof(IdentifierExpr), name.FormName);
        Assert.True(name.IsWrittenName);
        Assert.Equal("amount", name.WrittenHead);
        Assert.Equal(At, name.Location);
    }
}
