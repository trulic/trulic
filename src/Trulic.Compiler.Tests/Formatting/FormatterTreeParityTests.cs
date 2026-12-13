using System.IO;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>The formatter that reads the lossless tree writes, for every source the formatter that read the
/// Ast accepts, the same bytes.</summary>
public class FormatterTreeParityTests
{
    private static readonly FormattingOptions[] Options =
    [
        FormattingOptions.Default,
        new(LineWidth: 40, IndentStyle: IndentStyle.Spaces2),
        new(LineWidth: 80, IndentStyle: IndentStyle.Tab),
    ];

    [Fact]
    public void The_tree_formatter_writes_what_the_ast_formatter_writes()
    {
        var inputs = SyntaxTreeTests.Corpus().ToList();
        foreach (var relative in FormatterCorpus.RelativeInputs())
            inputs.Add((relative, File.ReadAllText(FormatterCorpus.InputPath(relative))));

        var failures = new List<string>();
        var compared = 0;
        foreach (var (name, source) in inputs)
        {
            foreach (var options in Options)
            {
                var old = Formatter.Format(source, options);
                var tree = Formatter.Format(SyntaxTree.Parse(source), options);
                if (old.Output is null)
                    continue;
                compared++;
                if (tree.Output != old.Output)
                    failures.Add($"{name} ({options.LineWidth}): " + (tree.Output is null
                        ? string.Join("; ", tree.Diagnostics.Select(d => d.Code + " " + d.Message))
                        : FirstDifference(old.Output, tree.Output)));
            }
        }
        Assert.True(compared > 600, $"only {compared} comparisons");
        Assert.True(failures.Count == 0, $"{failures.Count} differ:\n" + string.Join("\n", failures));
    }

    private static string FirstDifference(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        for (var i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            var el = i < e.Length ? e[i] : "<eof>";
            var al = i < a.Length ? a[i] : "<eof>";
            if (el != al)
                return $"line {i + 1}: old `{el}`, tree `{al}`";
        }
        return "same lines";
    }
}
