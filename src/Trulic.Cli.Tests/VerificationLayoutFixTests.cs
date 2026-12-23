using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <c>trulic compile fix</c> moves verification written between a function's signature and its body
/// (TRULIC2212) last into the body (ADR-0073). Each case pins the whole file the first run writes, shows that a
/// second run changes nothing, and builds the result, so a row that moved to another function fails the build.
/// </summary>
[Collection("CliConsole")]
public sealed class VerificationLayoutFixTests : IDisposable
{
    private readonly string _dir;

    public VerificationLayoutFixTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-layout-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private string Write(string content)
    {
        var path = Path.Combine(_dir, "a.trulic");
        File.WriteAllText(path, content);
        return path;
    }

    private (int ExitCode, string Output) RunFix() => CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix");

    private void AssertMovedOnce(string source, string expected, int functions)
    {
        var path = Write(source);

        Assert.Equal((0, $"  fixed a.trulic ({functions} fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
        Assert.Equal(expected, File.ReadAllText(path));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", "--no-explore");
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void TheBlocks_KeepTheirCommentsDocsAndOrder()
    {
        AssertMovedOnce("""
            module M

            /// Doubles a number.
            pure Double(n: Integer): Integer
                // The rows a reader checks first.
                verify "doubles" {
                    (2) == 4
                    (0) == 0 // zero stays zero
                }

                /// Doubling keeps the sign.
                verify "keeps the sign" forall (n: Integer) where n > 0 && n < 1000 {
                    (n) > 0
                }
            {
                return n * 2
            }

            """, """
            module M

            /// Doubles a number.
            pure Double(n: Integer): Integer {
                return n * 2

                // The rows a reader checks first.
                verify "doubles" {
                    (2) == 4
                    (0) == 0  // zero stays zero
                }

                /// Doubling keeps the sign.
                verify "keeps the sign" forall (n: Integer) where n > 0 && n < 1000 {
                    (n) > 0
                }
            }

            """, functions: 1);
    }

    /// <summary>Two functions of one signature side by side, one written each way: each block stays with the
    /// function that owned it, which the build checks, since each row holds only for its own function.</summary>
    [Fact]
    public void ALegacyFunctionBesideANewOne_KeepsEachBlockWithItsOwner()
    {
        AssertMovedOnce("""
            module M

            pure Thrice(n: Integer): Integer {
                return n * 3

                verify "thrice" { (2) == 6 }
            }

            pure Twice(n: Integer): Integer
                verify "twice" { (3) == 6 }
            {
                return n * 2
            }

            pure Once(n: Integer): Integer
                verify "once" { (2) == 2 }
            {
                return n
            }

            """, """
            module M

            pure Thrice(n: Integer): Integer {
                return n * 3

                verify "thrice" { (2) == 6 }
            }

            pure Twice(n: Integer): Integer {
                return n * 2

                verify "twice" { (3) == 6 }
            }

            pure Once(n: Integer): Integer {
                return n

                verify "once" { (2) == 2 }
            }

            """, functions: 2);
    }

    [Fact]
    public void AFunctionOnOneLine_OpensItsBodyOntoLines()
    {
        AssertMovedOnce("""
            module M

            pure Id(n: Integer): Integer verify "id" { (1) == 1 } { return n }

            """, """
            module M

            pure Id(n: Integer): Integer {
                return n

                verify "id" { (1) == 1 }
            }

            """, functions: 1);
    }

    [Fact]
    public void ABlockCommentOverTwoLines_KeepsItsTextAndTheFilesLineBreaks()
    {
        var path = Write(string.Join("\r\n",
            "module M",
            "",
            "pure Id(n: Integer): Integer",
            "    verify \"id\" {",
            "        /* the identity,",
            "           kept */",
            "        (1) == 1",
            "    }",
            "{",
            "    return n",
            "}",
            ""));

        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal(string.Join("\r\n",
            "module M",
            "",
            "pure Id(n: Integer): Integer {",
            "    return n",
            "",
            "    verify \"id\" {",
            "        /* the identity,",
            "           kept */",
            "        (1) == 1",
            "    }",
            "}",
            ""), File.ReadAllText(path));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    /// <summary>A block comment on the lines above a block describes the block, as a <c>//</c> line does, so it
    /// moves with the block and does not stay above the statements.</summary>
    [Fact]
    public void ABlockCommentAboveABlock_MovesWithTheBlock()
    {
        AssertMovedOnce("""
            module M

            pure D(n: Integer): Integer
                /* why these examples:
                   the boundary */
                verify "d" { (1) == 1 }
            {
                let m = n
                return m
            }

            """, """
            module M

            pure D(n: Integer): Integer {
                let m = n
                return m

                /* why these examples:
                   the boundary */
                verify "d" { (1) == 1 }
            }

            """, functions: 1);
    }

    /// <summary>A line above a block that holds two comments moves with the block, as a line of one comment does.</summary>
    [Fact]
    public void ALineOfTwoCommentsAboveABlock_MovesWithTheBlock()
    {
        AssertMovedOnce("""
            module M

            pure D(n: Integer): Integer
                /* a */ // b
                verify "d" { (1) == 1 }
            {
                return n
            }

            """, """
            module M

            pure D(n: Integer): Integer {
                return n

                /* a */
                // b
                verify "d" { (1) == 1 }
            }

            """, functions: 1);
    }

    /// <summary>A comment before a block on the block's own line moves with the block.</summary>
    [Fact]
    public void ACommentBeforeABlockOnItsLine_MovesWithTheBlock()
    {
        AssertMovedOnce("""
            module M

            pure Id(n: Integer): Integer /* rows */ verify "id" { (1) == 1 } { return n }

            """, """
            module M

            pure Id(n: Integer): Integer {
                return n

                /* rows */
                verify "id" { (1) == 1 }
            }

            """, functions: 1);
    }

    /// <summary>A comment that ends the signature's line stays there. The formatter would move it, so the fix
    /// leaves the file to the author, the same on each run, and the build names the block.</summary>
    [Fact]
    public void ACommentTheFormatterWouldMove_LeavesTheFileToTheAuthor()
    {
        const string source = "module M\n\npure Id(n: Integer): Integer // the identity\n    verify \"id\" { (1) == 1 } { return n }\n";
        var path = Write(source);
        const string skipped = "  skipped a.trulic (formatting would drop or move a comment)\n"
            + "Fixed 0 of 1 file(s); 1 skipped: move the comment the formatter would drop or move, then run trulic compile fix again.\n";

        Assert.Equal((0, skipped), RunFix());
        Assert.Equal((0, skipped), RunFix());

        Assert.Equal(source, File.ReadAllText(path));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "  ERR TRULIC2212 a.trulic(4,5): the verification of `Id` comes before its body; a function's verification belongs last inside its body",
                "Build aborted due to compilation errors.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output));
    }
}
