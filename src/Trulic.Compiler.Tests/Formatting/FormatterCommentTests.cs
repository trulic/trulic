using System.IO;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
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
        const string source = "module M\n\ntype Age: Integer\n    check value >= 0 /* nonneg */ rejects E.Bad\n\nerror E { Bad }\n";

        var result = Formatter.Format(source);

        Assert.Null(result.Output);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.FormatterWouldDropComment, diagnostic.Code);
        Assert.Contains("'nonneg'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new Ast.SourceLocation(4, 22), diagnostic.Location);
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

    private static List<string> Comments(string source) =>
        [.. SyntaxTree.Parse(source).Root.DescendantTokens()
            .SelectMany(token => token.LeadingTrivia.Concat(token.TrailingTrivia))
            .Where(trivia => trivia.IsComment)
            .Select(trivia => trivia.Text.Trim())
            .Order(StringComparer.Ordinal)];
}
