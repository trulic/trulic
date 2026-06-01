using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="BytesConstructorAnalyzer"/> (#280): the total,
/// literal-argument-only <c>Bytes</c> compile-time constructors, validated
/// with <c>TRULIC2042</c>.
/// </summary>
public class BytesConstructorAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        BytesConstructorAnalyzer.Analyze(TrulicParser.Parse(source))
            .Where(d => d.Code == DiagnosticCodes.InvalidBytesLiteral)
            .ToList();

    private const string Header = """
        extern module Test.Crypto impl "Crypto.impl.cs"
        public extern Hash(data: Bytes): Bytes
        """;

    [Fact]
    public void ValidHexAndStringAndEmptyVectors_ProduceNoDiagnostic()
    {
        var diags = Analyze(Header + """

              verify "vectors" {
                (Bytes.Empty)             == Bytes.FromHex("e3b0c442")
                (Bytes.FromString("abc")) == Bytes.FromHex("")
              }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void OddLengthHexLiteral_IsRejected_WithTRULIC2042()
    {
        var diags = Analyze(Header + """

              verify "bad" {
                (Bytes.Empty) == Bytes.FromHex("abc")
              }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("abc", d.Message);
    }

    [Fact]
    public void NonHexCharacterLiteral_IsRejected()
    {
        var diags = Analyze(Header + """

              verify "bad" {
                (Bytes.Empty) == Bytes.FromHex("zz")
              }
            """);
        Assert.Single(diags);
    }

    [Fact]
    public void FromHexWithNonLiteralArgument_IsRejected()
    {
        // Literal-argument-only: a variable argument is the runtime-decode
        // case, which stays Standard.Encoding.FromHex → Result.
        var diags = Analyze("""
            module Test.App
            pure F(s: String): Bytes { return Bytes.FromHex(s); }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("string literal", d.Message);
    }

    [Fact]
    public void BytesConstructorsInFunctionBody_AreAlsoValidated()
    {
        var diags = Analyze("""
            module Test.App
            pure F(): Bytes { return Bytes.FromHex("0g"); }
            """);
        Assert.Single(diags);
    }

    [Fact]
    public void BytesEmptyCalledAsFunction_IsRejected()
    {
        var diags = Analyze("""
            module Test.App
            pure F(): Bytes { return Bytes.Empty(); }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("without parentheses", d.Message);
    }

    [Fact]
    public void FromStringWithNonLiteralArgument_IsRejected()
    {
        var diags = Analyze("""
            module Test.App
            pure F(s: String): Bytes { return Bytes.FromString(s); }
            """);
        Assert.Single(diags);
    }

    [Fact]
    public void InvalidHexLiteral_InTableRowPattern_IsRejected()
    {
        // Table row patterns are full expressions; a Bytes constructor used as
        // a match pattern must be validated like any other occurrence.
        var diags = Analyze("""
            module Test.App
            pure Classify(data: Bytes): Integer {
              return table (data) {
                (Bytes.FromHex("zz")) => 1
                (_) => 0
              };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void InvalidHexLiteral_InMatchArmPattern_IsRejected()
    {
        // Match arm patterns are full expressions; a Bytes constructor used
        // as an equality pattern must be validated like any other occurrence.
        var diags = Analyze("""
            module Test.App
            pure Classify(data: Bytes): Integer {
              return match data {
                Bytes.FromHex("zz") => 1
                _ => 0
              };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void ConstructorsNestedInListAndIndex_AreReached()
    {
        // Exercises the walker's descent through list and index nodes: the one
        // invalid hex nested in the list must still be found, proving those
        // nodes are traversed.
        var diags = Analyze("""
            module Test.App
            pure F(xs: List<Bytes>, i: Integer): Bytes {
              let idx = xs[i];
              let lst = [Bytes.FromHex("00"), Bytes.FromString("x"), Bytes.FromHex("zz")];
              return Bytes.Empty;
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }
}
