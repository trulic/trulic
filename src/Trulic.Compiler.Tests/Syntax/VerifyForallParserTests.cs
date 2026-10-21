using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The parse of <c>verify "label" [fulfills(...)] forall (...) [where ...] { rows }</c>
/// into a <see cref="ForallBlock"/>, and the line between it and a
/// <c>verify</c> block without <c>forall</c> (#922).
/// </summary>
public class VerifyForallParserTests
{
    private static FunctionDecl ParseFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        return module.Declarations.OfType<FunctionDecl>().Single();
    }

    [Fact]
    public void VerifyForall_WithSingleBinding_NoWhere_Parses()
    {
        var fn = ParseFunction(@"
module Test.Forall

pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
  verify ""Zero rate is identity"" forall (item) {
    (item, 0.0) == item
  }
{
  return item;
}
");
        var p = Assert.Single(fn.ForallBlocks);
        Assert.Equal("Zero rate is identity", p.Name);
        var b = Assert.Single(p.Bindings);
        Assert.Equal("item", b.Name);
        Assert.Null(b.Type);
        Assert.Null(p.Where);
        Assert.Single(p.Assertions);
    }

    [Fact]
    public void VerifyForall_WithMultipleBindings_WithWhere_Parses()
    {
        var fn = ParseFunction(@"
module Test.Forall

pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
  verify ""Discount never exceeds the total"" forall (item, rate) where rate >= 0.0 {
    (item, rate) <= item
  }
{
  return item;
}
");
        var p = Assert.Single(fn.ForallBlocks);
        Assert.Equal(2, p.Bindings.Count);
        Assert.NotNull(p.Where);
    }

    [Fact]
    public void VerifyForall_WithExplicitlyTypedBinding_Parses()
    {
        var fn = ParseFunction(@"
module Test.Forall

pure Encode(data: Integer): Integer
  verify ""roundtrip"" forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var p = Assert.Single(fn.ForallBlocks);
        var b = Assert.Single(p.Bindings);
        Assert.Equal("raw", b.Name);
        Assert.NotNull(b.Type);
        Assert.Equal("Integer", b.Type!.Name);
    }

    [Fact]
    public void VerifyForall_WithFulfills_Parses()
    {
        var fn = ParseFunction(@"
module Test.Forall

pure Encode(data: Integer): Integer
  verify ""roundtrip"" fulfills(""REQ-501"", ""SPEC-7"") forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var p = Assert.Single(fn.ForallBlocks);
        Assert.Equal(2, p.Fulfills.Count);
        Assert.Equal("REQ-501", p.Fulfills[0]);
        Assert.Equal("SPEC-7", p.Fulfills[1]);
    }

    [Fact]
    public void Function_CanHaveVerifyRowsAndForallClaims_Mixed()
    {
        var fn = ParseFunction(@"
module Test.Mix

pure Identity(n: Integer): Integer
  verify ""one"" {
    (1) == 1
  }
  verify ""identity"" forall (n) {
    (n) == n
  }
  verify ""sampled"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Equal("one", Assert.Single(fn.VerifyBlocks).Name);
        Assert.Equal(new[] { "identity", "sampled" }, fn.ForallBlocks.Select(b => b.Name));
    }

    [Theory]
    [InlineData("verify \"forall\" {\n    (1) == 1\n  }")]
    [InlineData("verify \"rows\" fulfills(\"REQ-1\") {\n    (1) == 1\n  }")]
    public void AVerifyBlockWithoutForall_StaysAnExampleBlock(string block)
    {
        var fn = ParseFunction($$"""
            module Test.Rows

            pure Identity(n: Integer): Integer
              {{block}}
            {
              return n;
            }
            """);

        Assert.Single(fn.VerifyBlocks);
        Assert.Empty(fn.ForallBlocks);
    }
}
