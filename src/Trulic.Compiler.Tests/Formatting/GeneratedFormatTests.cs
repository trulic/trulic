using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Tests.Syntax;
using Xunit.Abstractions;
using SyntaxKind = Trulic.Compiler.Syntax.Tree.SyntaxKind;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>Formats modules that nobody wrote: a module of the corpus with one to three changes. A change adds a
/// comment before a node, or puts another node of the same kind in its place. The first change picks the kind
/// before the node, so a rare construct changes as often as a common one.</summary>
public class GeneratedFormatTests(ITestOutputHelper output)
{
    private static readonly int? NightlySeed =
        int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed) ? seed : null;

    [Fact]
    public void AChangedModule_KeepsItsTreeAndItsComments_OrTheFormatStopsAtAComment()
    {
        var seed = NightlySeed ?? 2032;
        var random = new Random(seed);
        var kinds = SyntaxTreeTests.Corpus()
            .Select(module => SyntaxTree.Parse(module.Source))
            .Where(IsAccepted)
            .SelectMany(tree => tree.Root.DescendantNodes())
            .Where(node => node.Span.Length > 0)
            .GroupBy(node => node.Kind)
            .OrderBy(nodes => nodes.Key)
            .ToDictionary(nodes => nodes.Key, nodes => nodes.ToList());
        var order = kinds.Keys.ToList();

        var cases = new List<(string Source, FormattingOptions Options)>();
        for (var i = 0; i < (NightlySeed.HasValue ? 20_000 : 1_500); i++)
        {
            var ofKind = kinds[order[random.Next(order.Count)]];
            var source = Change(ofKind[random.Next(ofKind.Count)], kinds, random);
            for (var more = random.Next(3); more > 0 && SyntaxTree.Parse(source) is var tree && IsAccepted(tree); more--)
            {
                var nodes = tree.Root.DescendantNodes().Where(node => node.Span.Length > 0).ToList();
                source = Change(nodes[random.Next(nodes.Count)], kinds, random);
            }
            if (!IsAccepted(SyntaxTree.Parse(source)))
                continue;

            cases.Add((source, new FormattingOptions(random.Next(2) == 0 ? 100 : 40)));
        }

        var formatted = 0;
        var stopped = 0;
        var failures = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        Parallel.ForEach(cases, item =>
        {
            var problem = Problem(item.Source, item.Options, out var stoppedAtComment);
            if (stoppedAtComment)
                Interlocked.Increment(ref stopped);
            else
                Interlocked.Increment(ref formatted);
            if (problem is not null && failures.TryAdd(problem, ""))
                failures[problem] = $"{problem}, width {item.Options.LineWidth}\n{Reduce(item.Source, item.Options)}";
        });

        output.WriteLine($"seed {seed}: {formatted} formatted, {stopped} stopped at a comment");
        Assert.True(failures.Count == 0, $"seed {seed}: {string.Join("\n\n", failures.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value))}");
        Assert.True(formatted > 500, $"only {formatted} changed modules formatted");
    }

    private static string? Problem(string source, FormattingOptions options, out bool stoppedAtComment)
    {
        var result = Formatter.Format(source, options);
        stoppedAtComment = result.Output is null;
        var comments = Comments(source);
        if (result.Output is not { } text)
        {
            return comments.Count > 0 && result.Diagnostics is [{ Code: DiagnosticCodes.FormatterWouldDropComment }]
                ? null
                : "the format stops at no comment: " + result.Diagnostics[0].Message;
        }
        if (!IsAccepted(SyntaxTree.Parse(text)))
            return "the output does not parse";
        if (!comments.SequenceEqual(Comments(text), StringComparer.Ordinal))
            return "the comments differ";
        var before = FormatterCorpusRoundTripTests.Meaning(source).Split('\n');
        var after = FormatterCorpusRoundTripTests.Meaning(text).Split('\n');
        if (before.SequenceEqual(after, StringComparer.Ordinal))
            return null;
        var at = before.Zip(after).TakeWhile(lines => lines.First == lines.Second).Count();
        return $"the tree differs: `{before.ElementAtOrDefault(at)?.Trim()}` becomes `{after.ElementAtOrDefault(at)?.Trim()}`";
    }

    // The source without each declaration that the problem does not need.
    private static string Reduce(string source, FormattingOptions options)
    {
        var problem = Problem(source, options, out _);
        for (var smaller = true; smaller;)
        {
            smaller = false;
            foreach (var item in SyntaxTree.Parse(source).Root.ChildNode(SyntaxKind.Module)!.ChildNodes().Skip(1))
            {
                var without = source.Remove(item.Span.Start, item.Span.Length);
                if (!IsAccepted(SyntaxTree.Parse(without)) || Problem(without, options, out _) != problem)
                    continue;
                source = without;
                smaller = true;
                break;
            }
        }
        return source;
    }

    private static string Change(SyntaxNode node, Dictionary<SyntaxKind, List<SyntaxNode>> kinds, Random random)
    {
        var text = node.Tree.Text;
        var start = node.Span.Start;
        // An earlier change can make a kind that no module of the corpus has. Such a node keeps its text.
        var sameKind = kinds.GetValueOrDefault(node.Kind) ?? [node];
        return random.Next(6) switch
        {
            0 => text.Insert(start, "// added\n"),
            1 => text.Insert(start, "/* added */ "),
            2 => text.Insert(start, "/// added\n"),
            _ => string.Concat(text.AsSpan(0, start), sameKind[random.Next(sameKind.Count)].ToString(),
                text.AsSpan(node.Span.End)),
        };
    }

    private static bool IsAccepted(SyntaxTree tree) =>
        tree.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);

    private static List<string> Comments(string source) =>
        [.. SyntaxTree.Parse(source).Root.DescendantTokens()
            .SelectMany(token => token.LeadingTrivia.Concat(token.TrailingTrivia)
                .Where(piece => piece.IsComment)
                .Select(piece => piece.Text.Trim())
                .Concat(token.Kind == Trulic.Compiler.Syntax.TokenKind.DocComment ? ["/// " + token.Value.Trim()] : []))
            .Order(StringComparer.Ordinal)];
}
