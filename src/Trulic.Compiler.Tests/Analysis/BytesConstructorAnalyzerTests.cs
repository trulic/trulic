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

    /// <summary>
    /// The argument is a literal, so the encoder's answer is known at analysis.
    /// A lone surrogate has no UTF-8 form; without this arm the program passes
    /// analysis and its verify row reports Unverified, where the twin
    /// `Bytes.FromHex("zz")` is refused at the same position.
    /// </summary>
    [Fact]
    public void AStringLiteralUtf8CannotEncode_IsRejected_WithTRULIC2042()
    {
        var high = ((char)0xD800).ToString();
        var low = ((char)0xDC00).ToString();

        foreach (var (literal, index) in
                 new[] { (high, 0), (low, 0), ("ab" + high + "c", 2), ("a" + low + high, 1) })
        {
            var diags = Analyze(Header + $$"""

                  verify "bad" {
                    (Bytes.Empty) == Bytes.FromString("{{literal}}")
                  }
                """);
            var d = Assert.Single(diags);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains($"index {index}", d.Message, StringComparison.Ordinal);
            Assert.Contains("unpaired surrogate", d.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The silence case: a well-formed surrogate PAIR is one character with a
    /// UTF-8 form, so the rule must not read "holds a surrogate" as the fault.
    /// </summary>
    [Fact]
    public void AWellFormedSurrogatePair_IsAccepted()
    {
        var pair = ((char)0xD800).ToString() + (char)0xDC00;

        Assert.Empty(Analyze(Header + $$"""

              verify "good" {
                (Bytes.Empty) == Bytes.FromString("{{pair}}")
              }
            """));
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
    public void InvalidHexLiteral_InAliasCheckClause_IsRejected()
    {
        // Type aliases carry check clauses (`type Digest: Bytes check ...`);
        // a Bytes constructor inside one is validated like any other.
        var diags = Analyze("""
            module Test.App

            type Digest: Bytes
              check value != Bytes.FromHex("zz") rejects InvalidDigest("malformed digest")
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void InvalidHexLiteral_InTransitionArrowCheck_IsRejected()
    {
        // Transition arrows carry check clauses with full expressions.
        var diags = Analyze("""
            module Test.App

            union OrderStatus {
              Draft
              Paid
            }

            entity Order {
              Id: Uuid
              Status: OrderStatus
              Sig: Bytes

              transitions on Status {
                Pay(sig: Bytes) {
                  Draft => Paid
                    check sig == Bytes.FromHex("zz") rejects OrderError.BadSignature(sig)
                }
              }
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void InvalidHexLiteral_InAFactsWith_IsRejected()
    {
        // A block's `init` and its facts' `with` are executable code.
        // Re-expressed from a projection handler (#744, D5).
        var diags = Analyze("""
            module Test.App

            union PacketEvent {
              PacketReceived(OrderId: Uuid)
            }

            shape Dashboard {
              Marker: Bytes

              transitions {
                init {
                  Marker: Bytes.Empty
                }

                handles PacketEvent {
                  PacketReceived(evt): _ => with { Marker: Bytes.FromHex("zz") }
                }
              }
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void InvalidHexLiteral_InShapeExampleBlock_IsRejected()
    {
        var diags = Analyze("""
            module Test.App

            shape Packet {
              Header: Bytes

              example Sample {
                Header: Bytes.FromHex("zz")
              }
            }
            """);
        var d = Assert.Single(diags);
        Assert.Contains("zz", d.Message);
    }

    [Fact]
    public void ValidConstructors_OutsideFunctionDecls_ProduceNoDiagnostic()
    {
        // Happy path across the non-function surfaces: alias check, shape
        // example block, and a read model's seed and fact with valid
        // constructors (re-expressed from a projection handler, #744 D5).
        var diags = Analyze("""
            module Test.App

            type Digest: Bytes
              check value != Bytes.FromHex("00") rejects InvalidDigest("zero digest")

            shape Packet {
              Header: Bytes

              example Sample {
                Header: Bytes.FromHex("cafe")
              }

              transitions {
                init { Header: Bytes.Empty }

                handles PacketEvent {
                  PacketReceived: _ => with { Header: Bytes.FromString("ok") }
                }
              }
            }

            union PacketEvent {
              PacketReceived(OrderId: Uuid)
            }
            """);
        Assert.Empty(diags);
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

    // -------------------------------------------------------------------------
    // The head must BE the built-in (#976, #706). The binder answers that per
    // site, so a value or a function of the same spelling is not judged here.
    // -------------------------------------------------------------------------

    private const string Blob = """
        shape Blob {
          A: Integer
        }

        pure FromHex(b: Blob, s: String): Integer
        {
          return b.A;
        }

        """;

    [Theory]
    // A parameter: the call is `FromHex(Bytes, s)` through the receiver.
    [InlineData("pure F(Bytes: Blob, s: String): Integer\n{\n  return Bytes.FromHex(s);\n}")]
    // A lambda parameter.
    [InlineData("pure F(xs: List<Blob>, s: String): List<Integer>\n{\n  return xs.map(Bytes => Bytes.FromHex(s));\n}")]
    // A match-arm payload, read in the arm body.
    [InlineData("pure F(o: Option<Blob>): Integer\n{\n  return match o {\n    Some(Bytes) => Bytes.FromHex(\"zz\")\n    None => 0\n  };\n}")]
    public void AValueNamedBytes_IsNotTheConstructor(string function)
    {
        Assert.Empty(Analyze("module Test.App\n" + Blob + function));
    }

    /// <summary>
    /// A value whose declared type IS <c>Bytes</c> keeps the static reading
    /// (Color Color), so the constructor is still checked there.
    /// </summary>
    [Fact]
    public void AValueOfTypeBytesNamedBytes_KeepsTheConstructor()
    {
        var d = Assert.Single(Analyze("""
            module Test.App
            pure F(Bytes: Bytes): Bytes {
              return Bytes.FromHex("zz");
            }
            """));
        Assert.Contains("zz", d.Message);
        Assert.Equal(3, d.Location.Line);
    }

    /// <summary>
    /// An import spelled <c>Bytes</c> whose module declares <c>FromHex</c>
    /// owns the call, so its argument is an ordinary expression.
    /// </summary>
    [Fact]
    public void AnImportNamedBytesThatDeclaresTheFunction_OwnsTheCall()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib
            pure FromHex(s: String): Integer {
              return 7;
            }
            """);
        var app = TrulicParser.Parse("""
            module Test.App
            import Test.Lib as Bytes
            pure F(s: String): Integer {
              return Bytes.FromHex(s);
            }
            """);

        Assert.Empty(BytesConstructorAnalyzer.Analyze(app, [app, lib]));
    }
}
