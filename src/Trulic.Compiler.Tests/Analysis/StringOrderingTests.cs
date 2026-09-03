using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Which ordering sites <c>Analysis.StringOrdering</c> claims, read off the
/// text each one lowers to (#907). The collector runs on the REWRITTEN tree,
/// so the operand it sees carries the <c>.Value</c> unwraps the code-gen
/// rewriter wrote — one per alias hop.
/// <para>
/// <c>StringOrderingSeamE2ETests</c> compiles and runs these shapes. This
/// class states the lowering itself, which is the claim a mutation to the
/// collector changes.
/// </para>
/// </summary>
public class StringOrderingTests
{
    [Fact]
    public void TwoBareStrings_LowerThroughTheSeam()
    {
        Assert.Equal(
            "return (global::Trulic.Runtime.TrulicOrdering.Compare(a, b) < 0);",
            OrderingLine("""
                module Test.Raw

                pure Below(a: String, b: String): Boolean
                  verify "B is below a" { ("B", "a") == true }
                {
                  return a < b;
                }
                """));
    }

    [Fact]
    public void AnAliasAgainstALiteral_LowersTheUnwrappedOperandThroughTheSeam()
    {
        // The rewriter unwraps the alias to its text, so the site is text on
        // both sides and lowers to the seam.
        Assert.Equal(
            "return (global::Trulic.Runtime.TrulicOrdering.Compare(code.Value, \"M\") < 0);",
            OrderingLine("""
                module Test.Alias

                type Sku: String
                  check value.length > 0 rejects InvalidSku("must be non-empty")

                pure Below(code: Sku): Boolean
                  verify "B is below M" { ("B") == true }
                {
                  return code < "M";
                }
                """));
    }

    [Fact]
    public void AnAliasChainAgainstALiteral_LowersEveryHopThroughTheSeam()
    {
        // One `.Value` per hop. A collector that counts one hop and stops
        // declines this site, and the emitter then writes `<` over two
        // strings, which the host compiler rejects.
        Assert.Equal(
            "return (global::Trulic.Runtime.TrulicOrdering.Compare(code.Value.Value, \"M\") < 0);",
            OrderingLine("""
                module Test.Chain

                type Mid: String
                  check value.length > 0 rejects InvalidMid("must be non-empty")

                type Sku: Mid
                  check value.length < 8 rejects InvalidSku("at most 7 code points")

                pure Below(code: Sku): Boolean
                  verify "B is below M" { ("B") == true }
                {
                  return code < "M";
                }
                """));
    }

    [Fact]
    public void TwoOperandsOfOneAlias_KeepTheWrappersOwnOperators()
    {
        // The rewriter leaves this pair whole, so no `.Value` reaches the
        // collector and the site must stay with the alias's own `<`, which
        // calls the seam through its `CompareTo`.
        Assert.Equal(
            "return (left < right);",
            OrderingLine("""
                module Test.SameAlias

                type Sku: String
                  check value.length > 0 rejects InvalidSku("must be non-empty")

                pure Below(left: Sku, right: Sku): Boolean
                  verify "B is below a" { ("B", "a") == true }
                {
                  return left < right;
                }
                """));
    }

    [Fact]
    public void AnAliasTypedFieldNamedValue_KeepsTheFieldAndUnwrapsTheAlias()
    {
        // `listing.Value` is a shape FIELD that happens to be named `Value`,
        // and its type is an alias over String. The rewriter adds its own
        // `.Value` on top, so the emitted operand carries two — one authored,
        // one generated — and only the generated one is an unwrap.
        Assert.Equal(
            "return (global::Trulic.Runtime.TrulicOrdering.Compare(listing.Value.Value, \"M\") < 0);",
            OrderingLine("""
                module Test.FieldNamedValue

                type Sku: String
                  check value.length > 0 rejects InvalidSku("must be non-empty")

                shape Listing {
                  Value: Sku
                }

                pure Below(listing: Listing): Boolean
                  verify "B is below M" { (Listing { Value: "B" }) == true }
                {
                  return listing.Value < "M";
                }
                """));
    }

    [Fact]
    public void AFieldNamedValue_OverANonTextBase_IsNotAnOrdering()
    {
        // The same shape, one type away: the field is a number, so nothing
        // here is text and the site keeps the host's own `<`.
        Assert.Equal(
            "return (listing.Value < 4);",
            OrderingLine("""
                module Test.FieldNamedNumber

                shape Listing {
                  Value: Integer
                }

                pure Below(listing: Listing): Boolean
                  verify "3 is below 4" { (Listing { Value: 3 }) == true }
                {
                  return listing.Value < 4;
                }
                """));
    }

    /// <summary>The one <c>return</c> the module's function emits, trimmed.</summary>
    private static string OrderingLine(string source)
    {
        var module = TrulicParser.Parse(source);
        var emitted = CSharpEmitter.Emit(module)
            .Single(file => file.HintName.EndsWith("Functions.g.cs", StringComparison.Ordinal))
            .SourceText;
        return emitted.Split('\n')
            .Select(line => line.Trim())
            .Single(line => line.StartsWith("return ", StringComparison.Ordinal));
    }
}
