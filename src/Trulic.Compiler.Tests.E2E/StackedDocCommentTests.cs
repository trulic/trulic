using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>&lt;/summary&gt;</c> immediately followed by a <c>&lt;summary&gt;</c>
/// means a new member was inserted between an existing doc comment and the
/// member it documented: the doc now describes the wrong method, and the
/// member it was written for is undocumented.
/// <para>
/// Nothing else sees this. The compiler accepts it under
/// <c>GenerateDocumentationFile</c> with <c>TreatWarningsAsErrors</c>, so it
/// builds clean and ships — it arrived three times in one commit that way,
/// which is what this gate exists for.
/// </para>
/// </summary>
public class StackedDocCommentTests
{
    /// <summary>
    /// The sites present under <c>src/</c>. None: every one this gate was
    /// written over has been repaired, so a stacked summary anywhere under
    /// <c>src/</c> moves the number and fails here, listing every site so the
    /// new one is obvious.
    /// </summary>
    private const int KnownStackedSites = 0;

    private const string Open = "<summary>";
    private const string Close = "</summary>";

    [Fact]
    public void NoNewStackedDocComment_IsIntroducedAnywhereUnderSrc()
    {
        var root = Path.Combine(GoldenFile.RepoRoot(), "src");
        var found = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var line in StackedLines(File.ReadAllText(file)))
                found.Add($"  {Path.GetRelativePath(root, file)}:{line}");
        }

        Assert.True(
            found.Count == KnownStackedSites,
            $"Stacked <summary> sites moved from {KnownStackedSites} to {found.Count}. "
            + (found.Count > KnownStackedSites
                ? "A new one means a doc comment describes the member below it rather than the one "
                  + "it was written for, leaving that member undocumented. Move the inserted member "
                  + "below the comment it displaced."
                : "One fewer means a site was repaired, which is welcome — lower the count so the "
                  + "gate keeps its grip.")
            + " Every site now present:\n"
            + string.Join('\n', found.OrderBy(f => f, StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("/// <summary>First.</summary>\n/// <summary>Second.</summary>\nclass C {}", 2)]
    [InlineData("/** <summary>First.</summary>\n <summary>Second.</summary> */\nclass C {}", 2)]
    [InlineData("/// <summary>First.</summary>\nclass C { const string Text = \"<summary>\"; }", 0)]
    [InlineData("// </summary>\n// <summary>\nclass C {}", 0)]
    [InlineData("class C { const string Text = @\"</summary>\n<summary>\"; }", 0)]
    [InlineData("class C { const string Text = \"\"\"\n/// <summary>First.</summary>\n/// <summary>Second.</summary>\n\"\"\"; }", 0)]
    [InlineData("class C {\n/// <summary>First.</summary>\nint First;\n/// <summary>Second.</summary>\nint Second;\n}", 0)]
    [InlineData("/// <summary>First.</summary>\n/// &lt;summary&gt;\nclass C {}", 0)]
    public void TheScanner_ReportsOnlyDocumentationCommentLines(string source, int expectedLine)
    {
        Assert.Equal(expectedLine == 0 ? Array.Empty<int>() : [expectedLine], StackedLines(source));
    }

    private static List<int> StackedLines(string source)
    {
        source = source.ReplaceLineEndings("\n");
        var lines = source.Split('\n');
        var found = new List<int>();
        for (var i = 0; i < lines.Length - 1; i++)
            if (lines[i].Contains(Close, StringComparison.Ordinal) && lines[i + 1].Contains(Open, StringComparison.Ordinal))
                found.Add(i + 2);
        if (found.Count == 0) return found;

        var tree = CSharpSyntaxTree.ParseText(source);
        var text = tree.GetText();
        var root = tree.GetRoot();
        return found.Where(line =>
        {
            var closing = root.FindTrivia(text.Lines[line - 2].Start + lines[line - 2].IndexOf(Close, StringComparison.Ordinal));
            var opening = root.FindTrivia(text.Lines[line - 1].Start + lines[line - 1].IndexOf(Open, StringComparison.Ordinal));
            return IsDocumentation(closing) && IsDocumentation(opening);
        }).ToList();

        static bool IsDocumentation(SyntaxTrivia trivia) =>
            trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
            || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);
    }
}
