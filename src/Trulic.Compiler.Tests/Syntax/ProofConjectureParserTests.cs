using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class ProofConjectureParserTests
{
    private static FunctionDecl ParseFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        return module.Declarations.OfType<FunctionDecl>().Single();
    }

    [Fact]
    public void Proof_WithSingleBinding_NoWhere_Parses()
    {
        var fn = ParseFunction(@"
module Test.Proof

pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
  proof ""Zero rate is identity"" forall (item) {
    (item, 0.0) == item
  }
{
  return item;
}
");
        var p = Assert.Single(fn.ProofBlocks);
        Assert.Equal("Zero rate is identity", p.Name);
        var b = Assert.Single(p.Bindings);
        Assert.Equal("item", b.Name);
        Assert.Null(b.Type);
        Assert.Null(p.Where);
        Assert.Single(p.Assertions);
    }

    [Fact]
    public void Proof_WithMultipleBindings_WithWhere_Parses()
    {
        var fn = ParseFunction(@"
module Test.Proof

pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
  proof ""Discount never exceeds the total"" forall (item, rate) where rate >= 0.0 {
    (item, rate) <= item
  }
{
  return item;
}
");
        var p = Assert.Single(fn.ProofBlocks);
        Assert.Equal(2, p.Bindings.Count);
        Assert.NotNull(p.Where);
    }

    [Fact]
    public void Proof_WithExplicitlyTypedBinding_Parses()
    {
        var fn = ParseFunction(@"
module Test.Proof

pure Encode(data: Integer): Integer
  proof ""roundtrip"" forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var p = Assert.Single(fn.ProofBlocks);
        var b = Assert.Single(p.Bindings);
        Assert.Equal("raw", b.Name);
        Assert.NotNull(b.Type);
        Assert.Equal("Integer", b.Type!.Name);
    }

    [Fact]
    public void Conjecture_Parses()
    {
        var fn = ParseFunction(@"
module Test.Conj

pure Decode(data: Integer): Integer
  conjecture ""inverse"" forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var c = Assert.Single(fn.ConjectureBlocks);
        Assert.Equal("inverse", c.Name);
    }

    [Fact]
    public void Proof_WithFulfills_Parses()
    {
        var fn = ParseFunction(@"
module Test.Proof

pure Encode(data: Integer): Integer
  proof ""roundtrip"" fulfills(""REQ-501"", ""SPEC-7"") forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var p = Assert.Single(fn.ProofBlocks);
        Assert.Equal(2, p.Fulfills.Count);
        Assert.Equal("REQ-501", p.Fulfills[0]);
        Assert.Equal("SPEC-7", p.Fulfills[1]);
    }

    [Fact]
    public void Conjecture_WithFulfills_Parses()
    {
        var fn = ParseFunction(@"
module Test.Conj

pure Decode(data: Integer): Integer
  conjecture ""inverse"" fulfills(""REQ-602"") forall (raw: Integer) {
    (raw) == raw
  }
{
  return data;
}
");
        var c = Assert.Single(fn.ConjectureBlocks);
        Assert.Single(c.Fulfills);
        Assert.Equal("REQ-602", c.Fulfills[0]);
    }

    [Fact]
    public void Function_CanHaveVerifyProofConjecture_Mixed()
    {
        var fn = ParseFunction(@"
module Test.Mix

pure Identity(n: Integer): Integer
  verify ""one"" {
    (1) == 1
  }
  proof ""identity"" forall (n) {
    (n) == n
  }
  conjecture ""sampled"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Single(fn.VerifyBlocks);
        Assert.Single(fn.ProofBlocks);
        Assert.Single(fn.ConjectureBlocks);
    }
}
