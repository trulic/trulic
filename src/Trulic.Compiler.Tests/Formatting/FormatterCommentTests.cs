using System.IO;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>The formatter reads comments from the trivia of the lossless tree (#1651). For each source it
/// accepts, the output holds each comment of the source, and a second pass changes nothing. A comment that
/// has no place in the output stops the format with TRULIC9002 at that comment.</summary>
public class FormatterCommentTests
{
    [Fact]
    public void EachAcceptedCorpusFile_KeepsEachComment_AndFormatsToAFixedPoint()
    {
        var inputs = SyntaxTreeTests.Corpus().ToList();
        foreach (var relative in FormatterCorpus.RelativeInputs())
            inputs.Add((relative, File.ReadAllText(FormatterCorpus.InputPath(relative))));

        var failures = new List<string>();
        var accepted = 0;
        var withComments = 0;
        foreach (var (name, source) in inputs)
        {
            if (Formatter.Format(source).Output is not { } output)
                continue;
            accepted++;
            var before = Comments(source);
            if (before.Count > 0)
                withComments++;
            if (!before.SequenceEqual(Comments(output), StringComparer.Ordinal))
                failures.Add($"{name}: the comments differ");
            if (Formatter.Format(output).Output != output)
                failures.Add($"{name}: a second pass changes the output");
        }

        Assert.True(accepted > 200, $"only {accepted} files formatted");
        Assert.True(withComments > 40, $"only {withComments} formatted files have a comment");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void ACommentWithNoPlace_StopsTheFormat_AtThatComment()
    {
        const string source = "module M\n\npure F(xs: List<Integer>): Integer {\n    return xs\n        .take(1) // the first\n        .sum(x => x)\n}\n";

        var result = Formatter.Format(source);

        Assert.Null(result.Output);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.FormatterWouldDropComment, diagnostic.Code);
        Assert.Contains("'the first'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(5, 18), diagnostic.Location);
    }

    [Fact]
    public void ACommentAtTheEndOfAFormattedLine_StaysOnThatLine()
    {
        const string comment = "  // c";
        var failures = new List<string>();
        var checkedLines = 0;
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            // The text of a rationale is prose, where `//` starts no comment.
            if (Formatter.Format(source).Output?.Replace("\r\n", "\n") is not { } formatted
                || formatted.Contains("rationale", StringComparison.Ordinal))
                continue;
            var lines = formatted.Split('\n');
            // A comment that makes a line too wide wraps it, and a line takes one comment.
            var free = lines.Index().Where(line => line.Item.Length > 0
                && line.Item.Length + comment.Length + 4 <= FormattingOptions.Default.LineWidth
                && !line.Item.Contains("//", StringComparison.Ordinal) && !line.Item.Contains("/*", StringComparison.Ordinal))
                .Select(line => line.Index).ToList();
            string With(Func<int, string> commentAt) =>
                string.Join("\n", lines.Select((line, at) => free.BinarySearch(at) >= 0 ? line + commentAt(at) : line));
            foreach (var i in free)
            {
                var commented = With(at => at == i ? comment : "");
                checkedLines++;
                if (Formatter.Format(commented).Output != commented)
                    failures.Add($"{name}:{i + 1}: {lines[i]}");
            }
            var everyLine = With(at => $"{comment}{at}");
            if (Formatter.Format(everyLine) is var all && all.Output != everyLine)
                failures.Add($"{name}, each line: " + (all.Output is null
                    ? string.Join(", ", all.Diagnostics.Select(d => $"{d.Location.Line} {d.Message}"))
                    : string.Join(" | ", everyLine.Split('\n').Except(all.Output.Split('\n')).Take(3))));
        }

        Assert.True(checkedLines > 2000, $"only {checkedLines} lines checked");
        Assert.True(failures.Count == 0, $"{failures.Count} lines:\n" + string.Join("\n", failures.Take(20)));
    }

    /// <summary>A comment moves with the code it ends: the brace that opens a body joins the signature line, and the
    /// imports are sorted.</summary>
    [Fact]
    public void ACommentAfterCode_StaysWithThatCode_WhenTheLayoutChanges()
    {
        const string source = """
            module M // header
            import Z // last
            import A { C, B } // first

            pure F(n: Integer): Integer // signature
            { // body
              if (n > 0) { // then
                return n
              } // done
              else { // other
                return G(n,
                  1)
              }
            } // end of F

            @Note // tag
            pure G(
              a: Integer, // left
              // own line
              b: Integer // right
            ): Integer // result
              // why
              check a > 0 rejects E.Bad // guard
            {
              return [a, // one
                b].sum(x => x)
            }

            union U {
              On, Off
              transitions {
                Flip(n: Integer): On => Off // arrow
                  check n > 0 // condition
                    rejects E.Bad // error
                    because "n counts" // cause
                  // own line of a clause
                  emits E.Bad // event
              } // end of transitions
            } // end of U
            """;
        const string expected = """
            module M  // header

            import A { B, C }  // first
            import Z  // last

            pure F(n: Integer): Integer {  // signature
                // body
                if (n > 0) {  // then
                    return n
                }  // done
                else {  // other
                    return G(n, 1)
                }
            }  // end of F

            @Note  // tag
            pure G(
                a: Integer,  // left
                // own line
                b: Integer  // right
            ): Integer  // result
                // why
                check a > 0 rejects E.Bad  // guard
            {
                return [
                    a,  // one
                    b,
                ].sum(x => x)
            }

            union U {
                On
                Off
                transitions {
                    Flip(n: Integer): On => Off  // arrow
                        check n > 0  // condition
                            rejects E.Bad  // error
                            because "n counts"  // cause
                        // own line of a clause
                        emits E.Bad  // event
                }  // end of transitions
            }  // end of U

            """;

        Assert.Equal(expected, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
        Assert.Equal(expected, Formatter.FormatOrThrow(expected), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("module M\n// dependency\nimport A // note\n", "module M\n\nimport A  // note\n\n// dependency\n")]
    [InlineData("module M\n// dependency\nimport A // note\ntype T: Integer\n", "module M\n\nimport A  // note\n\n// dependency\ntype T: Integer\n")]
    public void ACommentAboveAnImport_GoesBelowTheImports(string source, string expected)
    {
        Assert.Equal(expected, Formatter.Format(source).Output);
        Assert.Equal(expected, Formatter.Format(expected).Output);
    }

    /// <summary>A doc comment stays above the declaration or the <c>transitions</c> block that it describes.</summary>
    [Theory]
    [InlineData("module M\n\n/// Seen by anyone.\ntag Public\n")]
    [InlineData("module M\n\n/// Who answers for it.\n///\n/// One team.\ntag Owner {\n    /// The team.\n    Team: String\n}\n")]
    [InlineData("module M\n\nunion Door {\n    /// Nobody can enter.\n    Closed\n    Open\n    /// A door opens once.\n    transitions {\n        init Closed\n        Unlock: Closed => Open\n    }\n}\n")]
    public void ADocComment_StaysAboveWhatItDescribes(string source)
    {
        Assert.Equal(source, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
    }

    /// <summary>A doc comment that describes nothing has no place in the output, so it stops the format as any
    /// other comment does.</summary>
    [Theory]
    [InlineData("module M\n\nenum E {\n    A\n    /// later\n}\n", 5)]
    [InlineData("module M\n\nunion U {\n    A\n    /// later\n}\n", 5)]
    [InlineData("module M\n\nerror E {\n    A\n    /// later\n    /// or never\n}\n", 5)]
    [InlineData("module M\n\n/// later\nrationale {\n    Why.\n}\n", 3)]
    public void ADocCommentThatDescribesNothing_StopsTheFormat_AtThatComment(string source, int line)
    {
        Assert.Empty(SyntaxTree.Parse(source).Diagnostics);

        var result = Formatter.Format(source);

        Assert.Null(result.Output);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.FormatterWouldDropComment, diagnostic.Code);
        Assert.Equal("Formatter would drop a comment ('later'); refusing to write lossy output.", diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
    }

    [Fact]
    public void CommentsBeforeAMemberAndAfterItsCode_StayWithThatMember()
    {
        const string source = "module M\nshape S {\n  // The amount.\n  A: Integer // never negative\n  B: String\n}\n";

        var output = Formatter.FormatOrThrow(source);

        Assert.Equal(
            "module M\n\nshape S {\n    // The amount.\n    A: Integer  // never negative\n    B: String\n}\n",
            output,
            StringComparer.Ordinal);
    }

    /// <summary>A record literal, an <c>is</c> row or a <c>with</c> update written over lines keeps each comment where it stood: after
    /// the opening brace, on its own line before an item or the closing brace, or after an item.</summary>
    [Fact]
    public void CommentsInABracedItemList_StayWhereTheyStood()
    {
        const string expected = """
            module M

            shape S {
                A: Integer
                B: Integer
            }

            pure F(s: S): S {
                return s with {  // update
                    A: 1  // one
                }

                verify "f" {
                    (S {
                        // first
                        A: 1  // one
                        // second
                        B: 2
                        // last
                    }) == S { A: 1, B: 2 }
                    (S { A: 1, B: 2 }) is {  // head
                        A: 1
                    }
                }
            }

            """;
        const string source = """
            module M
            shape S {
              A: Integer
              B: Integer
            }
            pure F(s: S): S
            {
              return s with { // update
                A: 1 // one
              }

              verify "f" {
                (S {
                  // first
                  A: 1 // one
                  // second
                  B: 2
                  // last
                }) == S { A: 1, B: 2 }
                (S { A: 1, B: 2 }) is { // head
                  A: 1
                }
              }
            }
            """;

        Assert.Equal(expected, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
        Assert.Equal(expected, Formatter.FormatOrThrow(expected), StringComparer.Ordinal);
    }

    /// <summary>A comment in a braced list over lines keeps its line and its order; a block comment before code on
    /// the line moves to the end of that line.</summary>
    [Theory]
    [InlineData("return /* before */ S { // header\n    A: n\n    B: 2", "return S {  /* before */ // header\n        A: n\n        B: 2")]
    [InlineData("return /* before */ S {\n    A: n // item\n    B: 2", "return S {  /* before */\n        A: n  // item\n        B: 2")]
    [InlineData("return S { /* before */ A: n // header\n    // own\n    B: 2", "return S {\n        A: n  /* before */ // header\n        // own\n        B: 2")]
    [InlineData("return S {\n    A: n, /* before */ B: 2 // after", "return S {\n        A: n\n        B: 2  /* before */ // after")]
    [InlineData("return S {\n    A: n, // after\n    B: 2", "return S {\n        A: n  // after\n        B: 2")]
    public void ACommentStaysOnItsLine_InOrder(string written, string formatted)
    {
        var source = "module M\nshape S {\n  A: Integer\n  B: Integer\n}\npure F(n: Integer): S\n{\n  " + written + "\n  }\n}\n";
        var expected = "module M\n\nshape S {\n    A: Integer\n    B: Integer\n}\n\npure F(n: Integer): S {\n    " + formatted + "\n    }\n}\n";

        Assert.Equal(expected, Formatter.Format(source).Output);
        Assert.Equal(expected, Formatter.Format(expected).Output);
    }

    /// <summary>The format stops at a comment it would move out of its order, or that a second format would move:
    /// a comment of a member that waits above a braced list, a block comment before code on a line below
    /// <c>return</c>, a comment of a match arm below a comment that waits for the end of the statement, and a
    /// comment between type arguments.</summary>
    [Theory]
    [InlineData("pure F(k: Integer): Integer\n{\n  return k\n\n  verify \"f\" {\n    (1, // a\n      S { // b\n        A: 1\n        B: 2\n      }) == 1\n  }\n}\n", "12:11 drop b")]
    [InlineData("pure F(n: Integer): S\n{\n  return\n    /* a */ S { // b\n      A: n\n      B: 2\n    }\n}\n", "9:17 drop b")]
    [InlineData("pure F(n: Integer): S\n{\n  return // a\n    match n {\n      0 => S {\n        A: 1 // b\n        B: 2\n      }\n      _ => S { A: n, B: 2 }\n    }\n}\n", "8:10 order a")]
    [InlineData("shape P<T> { V: T }\npure F(n: Integer): P<Integer>\n{\n  return P</* a */ Integer // b\n  > {\n    V: n\n  }\n}\n", "9:12 again a")]
    public void ACommentThatWouldMove_StopsTheFormat(string function, string named)
    {
        var result = Formatter.Format("module M\nshape S {\n  A: Integer\n  B: Integer\n}\n" + function);

        Assert.Null(result.Output);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.FormatterWouldDropComment, diagnostic.Code);
        var at = named.Split(' ');
        var how = at[1] switch
        {
            "drop" => $"would drop a comment ('{at[2]}');",
            "order" => $"would move a comment ('{at[2]}') out of its order or into another comment;",
            _ => $"would move a comment ('{at[2]}') again when the output is formatted;",
        };
        Assert.Equal($"{at[0]} Formatter {how} refusing to write lossy output.",
            $"{diagnostic.Location.Line}:{diagnostic.Location.Column} {diagnostic.Message}");
    }

    /// <summary>The spaces after a line comment do not count for the width, because the printer drops them: a
    /// line that fits without them stays on one line.</summary>
    [Fact]
    public void TheSpacesAfterALineComment_DoNotWrapItsLine()
    {
        const string clause = "check n >= 0 rejects Fault.Bad // xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";
        const string expected = "module M\n\nerror Fault {\n    Bad\n}\n\npure F(n: Integer): Integer\n    rejects Fault\n"
            + "    check n >= 0 rejects Fault.Bad  // xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n{\n    return n\n}\n";

        var source = "module M\nerror Fault { Bad }\npure F(n: Integer): Integer\n  rejects Fault\n  " + clause + " \n{\n  return n\n}\n";

        Assert.Equal(100, expected.Split('\n').Max(line => line.Length));
        Assert.Equal(expected, Formatter.Format(source).Output);
    }

    /// <summary>A comment that waits for the end of its statement keeps its order with the comments of a list in the
    /// statement, a comment brought after a line comment starts a new line, one line for each, and a second format
    /// keeps the text.</summary>
    [Theory]
    [InlineData("let x = n + // first\n    1 /* last */\n  return S { A: x, B: 2 }", "let x = n + 1  // first\n    /* last */\n    return S { A: x, B: 2 }")]
    [InlineData("return // first\n    S {\n      A: n\n      B: 2\n      // second\n    }", "return S {\n        A: n\n        B: 2\n    }  // first\n    // second")]
    [InlineData("return // first\n    S {\n      // second\n      A: n\n      B: 2\n    }", "return S {\n        A: n\n        B: 2\n    }  // first\n    // second")]
    [InlineData("return // first\n    S {\n      A: n\n      B: 2\n    } /* third */ /* fourth */", "return S {\n        A: n\n        B: 2\n    }  // first\n    /* third */\n    /* fourth */")]
    [InlineData("return S { /* first */ A: n +\n      1\n    // second\n  }", "return S {\n        A: n + 1\n    }  /* first */\n    // second")]
    [InlineData("return S { A: n, B: 2 } // spaces after  ", "return S { A: n, B: 2 }  // spaces after")]
    [InlineData("return\n    // first\n    n > 0 ? S {\n      A: n\n      B: 2\n    } : S { A: 0, B: 2 }", "return n > 0 ? S {\n        A: n\n        B: 2\n    } : S { A: 0, B: 2 }\n    // first")]
    [InlineData("return /* first\n     second */\n    S {\n      A: n\n      B: 2\n    } // third", "return S {\n        A: n\n        B: 2\n    }  /* first\n     second */\n    // third")]
    [InlineData("return /* first\r second */\n    S {\n      A: n\n      B: 2\n    } // third", "return S {\n        A: n\n        B: 2\n    }  /* first\r second */\n    // third")]
    public void ACommentThatWaitsForTheEnd_KeepsItsOrder(string written, string formatted)
    {
        var source = "module M\nshape S {\n  A: Integer\n  B: Integer\n}\npure F(n: Integer): S\n{\n  " + written + "\n}\n";
        var expected = "module M\n\nshape S {\n    A: Integer\n    B: Integer\n}\n\npure F(n: Integer): S {\n    " + formatted + "\n}\n";

        Assert.Equal(expected, Formatter.Format(source).Output);
        Assert.Equal(expected, Formatter.Format(expected).Output);
    }

    [Fact]
    public void EachCommentedVariantOfTheCorpus_ThatFormats_FormatsAgainToTheSameText()
    {
        var failures = new List<string>();
        var formatted = 0;
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var tree = SyntaxTree.Parse(source);
            if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                continue;
            var tokens = tree.Root.DescendantTokens().Where(t => t.Kind != Trulic.Compiler.Syntax.TokenKind.Newline).ToList();
            for (var k = 0; k < 6 && k < tokens.Count; k++)
            {
                var at = tokens[k * tokens.Count / 6].Span.Start;
                foreach (var comment in new[] { "// c\n", "/* c */ " })
                {
                    if (Formatter.Format(source[..at] + comment + source[at..]).Output is not { } output)
                        continue;
                    formatted++;
                    var again = Formatter.Format(output);
                    if (again.Output != output)
                        failures.Add($"{name} with {comment.Trim()} at {at}: "
                            + (again.Output is null ? string.Join("; ", again.Diagnostics.Select(d => d.Message)) : "a second pass changes the output"));
                }
            }
        }

        Assert.True(formatted > 1000, $"only {formatted} variants formatted");
        Assert.True(failures.Count == 0, $"{failures.Count} variants:\n" + string.Join("\n", failures.Take(20)));
    }

    [Fact]
    public void ACommentBeforeAMultilineMatch_TrailsTheMatchHeader()
    {
        const string source = "module M\npure F(n: Integer): Integer {\n    return /* C */ match n {\n        1 => 2\n        _ => 3\n    }\n}\n";
        const string expected = "module M\n\npure F(n: Integer): Integer {\n    return match n {  /* C */\n        1 => 2\n        _ => 3\n    }\n}\n";

        Assert.Equal(expected, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
        Assert.Equal(expected, Formatter.FormatOrThrow(expected), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("\n", "/* C\r\nD */")]
    [InlineData("\r\n", "/* C\nD */")]
    public void AMultilineComment_KeepsItsOwnLineBreaks(string newline, string comment)
    {
        var source = $"module M{newline}shape S {{{newline}  A: Integer {comment}{newline}}}{newline}";

        var output = Formatter.FormatOrThrow(source);

        Assert.Equal($"module M{newline}{newline}shape S {{{newline}    A: Integer  {comment}{newline}}}{newline}", output);
    }

    [Fact]
    public void AMultilineCommentInAVerifyBlock_KeepsItsOwnLineBreaks()
    {
        const string source = "module M\npure F(n: Integer): Integer\n{\n    return n\n\n    verify \"f\" { (1) == 1 /* C\r\nD */\n    }\n}\n";
        var tree = SyntaxTree.Parse(source);
        var block = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.VerifyBlock);

        var text = Formatter.FormatVerifyBlock(tree, block);

        Assert.Equal("verify \"f\" {  /* C\r\nD */\n        (1) == 1\n    }", text);
    }

    [Theory]
    [InlineData("// Copyright\nmodule M\n", "module M\n\n// Copyright\n")]
    [InlineData("module M\n// Dependency\nimport P\n", "module M\n\nimport P\n\n// Dependency\n")]
    [InlineData("module M\n// Dependency\nimport Z\n// Other\nimport A\n\nshape S { A: Integer }\n",
        "module M\n\nimport A\nimport Z\n\n// Dependency\n// Other\n\nshape S {\n    A: Integer\n}\n")]
    public void CommentsBeforeTheModuleOrBetweenImports_GoBeforeTheFirstDeclaration(string source, string expected)
    {
        Assert.Equal(expected, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("module M\ncontextual F(): Integer using [] { return 1 }\n",
        "module M\n\ncontextual F(): Integer {\n    return 1\n}\n")]
    [InlineData("module M\nentity E {\n  A: Integer\n  transitions { using [] }\n}\n",
        "module M\n\nentity E {\n    A: Integer\n    transitions { }\n}\n")]
    public void AnEmptyUsingList_IsLeftOut(string source, string expected)
    {
        Assert.Equal(expected, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("module M\n\nrationale /* } */ { Keep positive values. }\n", "module M\n\n/* } */\nrationale {\n    Keep positive values.\n}\n")]
    [InlineData("module M\n\nrationale // why\n{\n  Keep positive values.\n}\n", "module M\n\n// why\nrationale {\n    Keep positive values.\n}\n")]
    public void ACommentBetweenRationaleAndItsBody_GoesBeforeTheRationale(string source, string expected)
    {
        var output = Formatter.FormatOrThrow(source);

        Assert.Equal(expected, output, StringComparer.Ordinal);
        Assert.Empty(SyntaxTree.Parse(output).Diagnostics);
        Assert.Equal(output, Formatter.FormatOrThrow(output), StringComparer.Ordinal);
    }

    [Fact]
    public void AStringLiteral_KeepsItsText_NextToAMultilineComment()
    {
        var literal = "\"\uE000\uE100" + new string('\uE001', 7) + "\"";
        var source = "module M\n\nshape S {\n    A: Integer  /* C\nD */\n}\n\npure F(): String {\n    return " + literal + "\n}\n";

        var output = Formatter.FormatOrThrow(source);

        Assert.Equal(source, output, StringComparer.Ordinal);
    }

    private static List<string> Comments(string source) =>
        [.. SyntaxTree.Parse(source).Root.DescendantTokens()
            .SelectMany(token => token.LeadingTrivia.Concat(token.TrailingTrivia))
            .Where(trivia => trivia.IsComment)
            .Select(trivia => trivia.Text.Trim())
            .Order(StringComparer.Ordinal)];
}
