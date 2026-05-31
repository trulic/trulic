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
}
