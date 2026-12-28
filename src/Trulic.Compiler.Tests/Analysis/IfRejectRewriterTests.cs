using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>When the guard does not stand on lines of its own, the rewrite removes the guard from the text,
/// adds the check clause, and formats the result (#1651). Each comment stays where it was, and a comment
/// inside the guard stops the rewrite.</summary>
public class IfRejectRewriterTests
{
    [Fact]
    public void AGuardThatSharesItsLine_IsRewritten_AndEachCommentStaysInPlace()
    {
        const string source = """
            module M
            error E { Bad }
            // About F.
            pure F(n: Integer): Integer
                rejects E // the channel
            {
                // Guard first.
                if (n == 7) { reject E.Bad } return n // done

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """;

        var result = IfRejectRewriter.Rewrite(source);

        Assert.Equal(1, result.Applied);
        Assert.Equal("""
            module M

            error E {
                Bad
            }

            // About F.
            pure F(n: Integer): Integer
                rejects E  // the channel
                check n != 7 rejects E.Bad
            {
                // Guard first.
                return n  // done

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }

            """, result.Output);
    }

    [Theory]
    [InlineData("if (n == 7) [#Policy] { reject E.Bad }")]
    [InlineData("if (n == 7) { reject E.Bad [#Policy] }")]
    public void APreconditionCannotReplaceADecisionTarget(string guard)
    {
        var source = $$"""
            module M
            error E { Bad }
            pure F(n: Integer): Integer rejects E {
                {{guard}}
                return n
                verify "f" { (1) == 1 }
            }
            @Secret
            [#Policy]: "Internal"
            """;
        var module = TrulicParser.Parse(source);
        Assert.Empty(IfRejectPreconditionAnalyzer.Collect(module));
        Assert.Equal(0, IfRejectRewriter.Rewrite(source).Applied);
    }

    [Fact]
    public void ACommentInsideTheGuard_StopsTheRewrite()
    {
        const string source = """
            module M
            error E { Bad }
            pure F(n: Integer): Integer
                rejects E
            {
                if (n == 7) { /* why */ reject E.Bad } return n

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """;

        var result = IfRejectRewriter.Rewrite(source);

        Assert.Null(result.Output);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.FormatterWouldDropComment, diagnostic.Code);
        Assert.Equal(new SourceLocation(6, 19), diagnostic.Location);
    }

    [Fact]
    public void ANewCheckBeforeABodyOnTheSameLine_GetsALineOfItsOwn()
    {
        const string source = """
            module M
            error E { Bad }
            pure F(n: Integer): Integer
                rejects E {
                if (n == 7) { reject E.Bad } return n

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """;

        var result = IfRejectRewriter.Rewrite(source);

        Assert.Equal(1, result.Applied);
        Assert.Equal("""
            module M

            error E {
                Bad
            }

            pure F(n: Integer): Integer
                rejects E
                check n != 7 rejects E.Bad
            {
                return n

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """ + "\n", result.Output);
    }
}
