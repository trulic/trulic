using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Xunit.Abstractions;
using SyntaxKind = Trulic.Compiler.Syntax.Tree.SyntaxKind;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Compiles modules that nobody wrote: a module of the documentation or the examples with one to three
/// changes. A change puts another node of the same kind in the place of a node, most often one of the same module, or
/// replaces or deletes a token. Most changed modules are wrong, and a diagnostic must say so.</summary>
public sealed class GeneratedModuleTests(ITestOutputHelper output)
{
    private static readonly int? NightlySeed =
        int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed) ? seed : null;

    /// <summary>Holds the module under test. A stack overflow ends the process, and the file then names its input.</summary>
    private static readonly string Current = Path.Combine(Path.GetTempPath(), $"trulic-changed-module-{Environment.ProcessId}.trulic");

    private enum Outcome { NotParsed, Refused, Accepted }

    [Fact]
    public void AChangedModule_IsRefusedOrCompiled_AndNoStageThrows()
    {
        var seed = NightlySeed ?? 2032;
        var random = new Random(seed);
        var trees = Modules().Where(source => Run(source).Outcome == Outcome.Accepted).Select(SyntaxTree.Parse).ToList();
        var kinds = trees
            .SelectMany(tree => tree.Root.DescendantNodes())
            .Where(node => node.Span.Length > 0)
            .GroupBy(node => node.Kind)
            .OrderBy(nodes => nodes.Key)
            .ToDictionary(nodes => nodes.Key, nodes => nodes.ToList());
        var order = kinds.Keys.ToList();

        var outcomes = new Dictionary<Outcome, int>();
        var failures = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < (NightlySeed.HasValue ? 50_000 : 1_000); i++)
        {
            // The first change picks the kind before the node, so a rare construct changes as often as a common one.
            var ofKind = kinds[order[random.Next(order.Count)]];
            var source = Replace(ofKind[random.Next(ofKind.Count)], kinds, random);
            for (var more = random.Next(3); more > 0; more--)
                source = Change(SyntaxTree.Parse(source), kinds, random);

            var (outcome, problem) = Run(source);
            outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
            if (problem is not null && failures.TryAdd(problem, ""))
                failures[problem] = $"{problem}\n{Reduce(source, problem)}";
        }

        output.WriteLine($"seed {seed}: {string.Join(", ", outcomes.OrderBy(o => o.Key).Select(o => $"{o.Value} {o.Key}"))}");
        Assert.True(failures.Count == 0, $"seed {seed}: {string.Join("\n\n", failures.Values)}");
        Assert.True(outcomes.GetValueOrDefault(Outcome.Refused) > 200, "too few changed modules reach the analysis");
        Assert.True(outcomes.GetValueOrDefault(Outcome.Accepted) > 100, "too few changed modules compile");
    }

    private static IEnumerable<string> Modules() =>
        DocsSnippetsCompilationTests.AllSnippets(GoldenFile.RepoRoot())
            .Where(snippet => !snippet.IsIgnored)
            .Select(snippet => DocSnippetChecker.Prepare(snippet.Code))
            .Concat(new[] { "examples", "stdlib", "patterns" }
                .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, folder), "*.trulic", SearchOption.AllDirectories))
                .Order(StringComparer.Ordinal)
                .Select(path => File.ReadAllText(path).ReplaceLineEndings("\n")))
            .Distinct(StringComparer.Ordinal);

    /// <summary>What the toolchain makes of <paramref name="source"/>, and the exception or the hang that stops it.</summary>
    private static (Outcome Outcome, string? Problem) Run(string source)
    {
        File.WriteAllText(Current, source);
        var outcome = Outcome.NotParsed;
        Exception? thrown = null;
        // On a thread of its own, a module that the toolchain never finishes fails the test.
        var thread = new Thread(() =>
        {
            try { Compile(source, ref outcome); }
            catch (Exception e) { thrown = e; }
        }) { IsBackground = true };
        thread.Start();
        var ended = thread.Join(HangGuard.Bound);
        File.Delete(Current);
        return (outcome, !ended ? "no answer within the time limit" : thrown is null ? null : Describe(thrown));
    }

    private static void Compile(string source, ref Outcome outcome)
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            Assert.NotEmpty(parseDiagnostics);
            return;
        }

        outcome = Outcome.Refused;
        var analysis = SemanticAnalyzer.Analyze([module]);
        if (analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return;

        outcome = Outcome.Accepted;
        IReadOnlyList<ParsedModule> modules = [.. analysis.Modules];
        _ = CSharpEmitter.Emit(modules[0], modules).ToList();
        _ = DocRender.Markdown(modules[0]);
        _ = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, ["Changed.trulic"], config: null), filter: null, CancellationToken.None);
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        _ = ProofConjectureDispatcher.Run(modules, ["Changed.trulic"]);
    }

    /// <summary>The exception and the first Trulic frame, which tell one defect from another.</summary>
    private static string Describe(Exception thrown)
    {
        while (thrown.InnerException is { } inner)
            thrown = inner;
        var frame = thrown.StackTrace?.Split('\n').FirstOrDefault(line => line.Contains("Trulic.", StringComparison.Ordinal))?.Trim();
        return $"{thrown.GetType().Name}: {thrown.Message.Split('\n')[0]}\n  {frame}";
    }

    // The source without each declaration that the problem does not need.
    private static string Reduce(string source, string problem)
    {
        for (var smaller = true; smaller;)
        {
            smaller = false;
            foreach (var item in SyntaxTree.Parse(source).Root.ChildNode(SyntaxKind.Module)!.ChildNodes().Skip(1))
            {
                var without = source.Remove(item.Span.Start, item.Span.Length);
                if (Run(without).Problem != problem)
                    continue;
                source = without;
                smaller = true;
                break;
            }
        }
        return source;
    }

    private static string Change(SyntaxTree tree, Dictionary<SyntaxKind, List<SyntaxNode>> kinds, Random random)
    {
        if (random.Next(4) > 0)
        {
            var nodes = tree.Root.DescendantNodes().Where(node => node.Span.Length > 0).ToList();
            return nodes.Count == 0 ? tree.Text : Replace(nodes[random.Next(nodes.Count)], kinds, random);
        }
        var tokens = tree.Root.DescendantTokens().Where(token => token.Text.Length > 0).ToList();
        var token = tokens[random.Next(tokens.Count)];
        var text = random.Next(2) == 0 ? "" : tokens[random.Next(tokens.Count)].Text;
        return Splice(tree.Text, token.Span.Start, token.Span.End, text);
    }

    private static string Replace(SyntaxNode node, Dictionary<SyntaxKind, List<SyntaxNode>> kinds, Random random)
    {
        var siblings = random.Next(10) < 7
            ? node.Tree.Root.DescendantNodes().Where(other => other.Kind == node.Kind && other != node && other.Span.Length > 0).ToList()
            : [];
        var from = siblings.Count > 0 ? siblings : kinds.GetValueOrDefault(node.Kind) ?? [node];
        return Splice(node.Tree.Text, node.Span.Start, node.Span.End, from[random.Next(from.Count)].ToString());
    }

    private static string Splice(string text, int start, int end, string replacement) =>
        string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
}
