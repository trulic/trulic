using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Testing;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Xunit.Abstractions;
using SyntaxKind = Trulic.Compiler.Syntax.Tree.SyntaxKind;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Compiles modules that nobody wrote: a module of the documentation, the examples, the emitter snapshots or
/// <c>Constructs</c> with one to three changes. A change puts another node in the place of a node, most often one of the
/// same kind and the same module, or replaces or deletes a token. Most changed modules are wrong, and a diagnostic must
/// say so.</summary>
public sealed class GeneratedModuleTests(ITestOutputHelper output)
{
    private static readonly int? NightlySeed =
        int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed) ? seed : null;

    /// <summary>Holds the module under test. A stack overflow ends the process, and the file then names its input.</summary>
    private static readonly string Current = Path.Combine(Path.GetTempPath(), $"trulic-changed-module-{Environment.ProcessId}.trulic");

    private static readonly Lazy<Dictionary<string, ParsedModule>> Library = new(() =>
        Files("examples", "stdlib", "patterns").Select(TrulicParser.Parse).ToDictionary(module => module.Name));

    /// <summary>The constructs that a change cannot start from. The root is the whole file, <c>HistoryState</c> has no text,
    /// and no valid module holds the others.</summary>
    private static readonly HashSet<SyntaxKind> OutOfReach =
    [
        SyntaxKind.SourceFile, SyntaxKind.HistoryState, SyntaxKind.Error,
        // Retired spellings that still parse, so that a diagnostic can name the new one.
        SyntaxKind.RemovedNamespaceClause, SyntaxKind.ProjectionDeclaration, SyntaxKind.ProjectionInit, SyntaxKind.WhenHandler,
        SyntaxKind.TaggedClause, SyntaxKind.IsExpectation, SyntaxKind.IsNotExpectation, SyntaxKind.NeverBlock,
        // Forms that the analysis always refuses.
        SyntaxKind.IndexExpression, SyntaxKind.ListPattern, SyntaxKind.MemberAccessPattern,
    ];

    private enum Outcome { NotParsed, Refused, Accepted }

    /// <summary>The nodes of the valid modules. A change picks a kind before a node, so a rare construct changes as often
    /// as a common one.</summary>
    private sealed class Nodes
    {
        public Nodes(IEnumerable<SyntaxTree> trees)
        {
            var all = trees.SelectMany(tree => tree.Root.DescendantNodes()).Where(node => node.Span.Length > 0).ToList();
            ByKind = ByKindOf(all);
            ByParent = all.GroupBy(node => node.Parent!.Kind).ToDictionary(place => place.Key, ByKindOf);
            OneSpelling = [.. ByKind.Where(own => own.Value.DistinctBy(node => node.ToString()).Count() == 1).Select(own => own.Key)];
        }

        public SortedDictionary<SyntaxKind, List<SyntaxNode>> ByKind { get; }

        /// <summary>The nodes that stand in the same kind of place, by the kind of their parent.</summary>
        public Dictionary<SyntaxKind, SortedDictionary<SyntaxKind, List<SyntaxNode>>> ByParent { get; }

        /// <summary>The kinds with one text, such as <c>_</c> and <c>unchanged</c>. Another node of the kind changes nothing.</summary>
        public HashSet<SyntaxKind> OneSpelling { get; }

        public static SyntaxNode Any(SortedDictionary<SyntaxKind, List<SyntaxNode>> nodes, Random random)
        {
            var ofKind = nodes.ElementAt(random.Next(nodes.Count)).Value;
            return ofKind[random.Next(ofKind.Count)];
        }

        private static SortedDictionary<SyntaxKind, List<SyntaxNode>> ByKindOf(IEnumerable<SyntaxNode> nodes) =>
            new(nodes.GroupBy(node => node.Kind).ToDictionary(own => own.Key, own => own.ToList()));
    }

    /// <summary>How far a module went. An accepted module can have no row to run and no claim to answer.</summary>
    private sealed class Journey
    {
        public HashSet<SyntaxKind> Changed { get; } = [];
        public Outcome Outcome { get; set; }
        public bool RanRow { get; set; }
        public bool AnsweredClaim { get; set; }
    }

    [Fact]
    public void AChangedModule_IsRefusedOrCompiled_AndNoStageThrows()
    {
        var seed = NightlySeed ?? 2032;
        var random = new Random(seed);
        var candidates = Modules().ToArray();
        var accepted = new bool[candidates.Length];
        Parallel.For(0, candidates.Length, i => accepted[i] = IsAccepted(candidates[i]));
        var nodes = new Nodes(candidates.Where((_, i) => accepted[i]).Select(SyntaxTree.Parse));
        // Put a new construct in a module of the folder Constructs.
        Assert.Equal(OutOfReach.Order(), Enum.GetValues<SyntaxKind>().Except(nodes.ByKind.Keys));

        var total = NightlySeed.HasValue ? 50_000 : 1_000;
        var cases = new List<(string Source, Journey Journey)>(total);
        for (var i = 0; i < total; i++)
        {
            var journey = new Journey();
            var source = Replace(Nodes.Any(nodes.ByKind, random), nodes, random, journey);
            for (var more = random.Next(3); more > 0; more--)
                source = Change(SyntaxTree.Parse(source), nodes, random, journey);

            if (journey.Changed.Count == 0)
                continue;
            cases.Add((source, journey));
        }

        var failures = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var nextIndex = -1;
        var workerCount = Math.Max(1, Math.Min(Environment.ProcessorCount, cases.Count));
        var workers = Enumerable.Range(0, workerCount).Select(workerId => Task.Run(() =>
        {
            var breadcrumb = Path.Combine(Path.GetTempPath(), $"trulic-changed-module-{Environment.ProcessId}-{workerId}.trulic");
            try
            {
                while (true)
                {
                    var index = Interlocked.Increment(ref nextIndex);
                    if (index >= cases.Count) break;
                    var (source, journey) = cases[index];
                    var problem = Run(source, journey, breadcrumb);
                    if (problem is not null && failures.TryAdd(problem, ""))
                        failures[problem] = $"{problem}\n{Reduce(source, problem, breadcrumb)}";
                }
            }
            finally
            {
                if (File.Exists(breadcrumb)) File.Delete(breadcrumb);
            }
        })).ToArray();
        Task.WaitAll(workers);

        var journeys = cases.Select(c => c.Journey).ToList();
        Report(seed, journeys);
        Assert.True(failures.Count == 0, $"seed {seed}: {string.Join("\n\n", failures.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value))}");
        Assert.True(journeys.Count(journey => journey.Outcome == Outcome.Refused) > 200, "too few changed modules reach the analysis");
        Assert.True(journeys.Count(journey => journey.Outcome == Outcome.Accepted) > 75, "too few changed modules compile");
    }

    private void Report(int seed, List<Journey> journeys)
    {
        var constructs = Enum.GetValues<SyntaxKind>().Except(OutOfReach)
            .Select(kind => (Kind: kind, Changed: journeys.Where(journey => journey.Changed.Contains(kind)).ToList())).ToList();
        string Without(Func<Journey, bool> stage) =>
            string.Join(", ", constructs.Where(c => c.Changed.Count > 0 && !c.Changed.Any(stage)).Select(c => c.Kind));
        var rows = constructs.Where(c => c.Changed.Count > 0).Select(c =>
            $"| {c.Kind} | {c.Changed.Count} | {c.Changed.Count(j => j.Outcome == Outcome.Refused)} "
            + $"| {c.Changed.Count(j => j.Outcome == Outcome.Accepted)} | {c.Changed.Count(j => j.RanRow)} | {c.Changed.Count(j => j.AnsweredClaim)} |");
        ControlReport.Write(output, $"""
            ### Changed modules, seed {seed}

            {string.Join(", ", journeys.CountBy(j => j.Outcome).OrderBy(o => o.Key).Select(o => $"{o.Value} {o.Key}"))}.

            - **Never changed:** {string.Join(", ", constructs.Where(c => c.Changed.Count == 0).Select(c => c.Kind))}
            - **Changed, never compiled:** {Without(j => j.Outcome == Outcome.Accepted)}
            - **Changed, never with an answered claim:** {Without(j => j.AnsweredClaim)}

            <details><summary>Modules by changed construct</summary>

            | Construct | Changed | Refused | Compiled | Ran a row | Answered a claim |
            | --- | ---: | ---: | ---: | ---: | ---: |
            {string.Join("\n", rows)}

            </details>
            """);
    }

    private static bool IsAccepted(string source)
    {
        var journey = new Journey();
        var breadcrumb = Path.Combine(Path.GetTempPath(), $"trulic-changed-module-{Environment.ProcessId}-seed-{Environment.CurrentManagedThreadId}.trulic");
        try { return Run(source, journey, breadcrumb) is null && journey.Outcome == Outcome.Accepted; }
        finally { if (File.Exists(breadcrumb)) File.Delete(breadcrumb); }
    }

    private static IEnumerable<string> Modules() =>
        DocsSnippetsCompilationTests.AllSnippets(GoldenFile.RepoRoot())
            .Where(snippet => !snippet.IsIgnored)
            .Select(snippet => DocSnippetChecker.Prepare(snippet.Code))
            .Concat(Files("examples", "stdlib", "patterns"))
            .Concat(Files(TestFolder("CodeGen", "Snapshots"), TestFolder("Constructs")))
            .Distinct(StringComparer.Ordinal);

    private static string TestFolder(params string[] path) =>
        Path.Combine([GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", .. path]);

    private static IEnumerable<string> Files(params string[] folders) =>
        folders.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, folder), "*.trulic", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal)
            .Select(path => File.ReadAllText(path).ReplaceLineEndings("\n"));

    /// <summary><paramref name="module"/> and each module of the examples, the patterns and the standard library that it
    /// imports.</summary>
    private static List<ParsedModule> WithImports(ParsedModule module)
    {
        List<ParsedModule> all = [module];
        for (var i = 0; i < all.Count; i++)
            foreach (var import in all[i].Imports)
                if (import.ModulePath is { } name && Library.Value.TryGetValue(name, out var imported) && all.All(other => other.Name != imported.Name))
                    all.Add(imported);
        return all;
    }

    /// <summary>The exception or the hang that stops the toolchain on <paramref name="source"/>.</summary>
    private static string? Run(string source, Journey journey, string breadcrumb)
    {
        File.WriteAllText(breadcrumb, source);
        Exception? thrown = null;
        // On a thread of its own, a module that the toolchain never finishes fails the test.
        var thread = new Thread(() =>
        {
            try { Compile(source, journey); }
            catch (Exception e) { thrown = e; }
        }) { IsBackground = true };
        thread.Start();
        var ended = thread.Join(HangGuard.Bound);
        return !ended ? "no answer within the time limit" : thrown is null ? null : Describe(thrown);
    }

    private static void Compile(string source, Journey journey)
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            Assert.NotEmpty(parseDiagnostics);
            return;
        }

        journey.Outcome = Outcome.Refused;
        var analysis = SemanticAnalyzer.Analyze(WithImports(module));
        if (analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return;

        journey.Outcome = Outcome.Accepted;
        IReadOnlyList<ParsedModule> modules = [.. analysis.Modules];
        var paths = modules.Select(m => m.Name + ".trulic").ToList();
        _ = CSharpEmitter.Emit(modules[0], modules).ToList();
        _ = DocRender.Markdown(modules[0]);
        journey.RanRow = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), row => row.Entry.SourceFile == paths[0], CancellationToken.None)
            .Any(row => row.Result is not null);
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        journey.AnsweredClaim = ProofConjectureDispatcher.Run(modules, paths, limitToModules: new HashSet<string> { modules[0].Name }).Results
            .Any(claim => claim.State is VerificationState.Verified or VerificationState.Failed);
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
    private static string Reduce(string source, string problem, string breadcrumb)
    {
        for (var smaller = true; smaller;)
        {
            smaller = false;
            foreach (var item in SyntaxTree.Parse(source).Root.ChildNode(SyntaxKind.Module)!.ChildNodes().Skip(1))
            {
                var without = source.Remove(item.Span.Start, item.Span.Length);
                if (Run(without, new(), breadcrumb) != problem)
                    continue;
                source = without;
                smaller = true;
                break;
            }
        }
        return source;
    }

    private static string Change(SyntaxTree tree, Nodes nodes, Random random, Journey journey)
    {
        if (random.Next(4) > 0)
        {
            var own = tree.Root.DescendantNodes().Where(node => node.Span.Length > 0).ToList();
            return own.Count == 0 ? tree.Text : Replace(own[random.Next(own.Count)], nodes, random, journey);
        }
        var tokens = tree.Root.DescendantTokens().Where(token => token.Text.Length > 0).ToList();
        var token = tokens[random.Next(tokens.Count)];
        var text = random.Next(2) == 0 ? "" : tokens[random.Next(tokens.Count)].Text;
        return Splice(token.Parent!, token.Span.Start, token.Span.End, text, journey);
    }

    private static string Replace(SyntaxNode node, Nodes nodes, Random random, Journey journey)
    {
        SyntaxNode other;
        if ((nodes.OneSpelling.Contains(node.Kind) || random.Next(10) == 0) && nodes.ByParent.TryGetValue(node.Parent!.Kind, out var place))
        {
            other = Nodes.Any(place, random);
        }
        else
        {
            var siblings = random.Next(10) < 7
                ? node.Tree.Root.DescendantNodes().Where(sibling => sibling.Kind == node.Kind && sibling != node && sibling.Span.Length > 0).ToList()
                : [];
            var from = siblings.Count > 0 ? siblings : nodes.ByKind.GetValueOrDefault(node.Kind) ?? [node];
            other = from[random.Next(from.Count)];
        }
        return Splice(node, node.Span.Start, node.Span.End, other.ToString(), journey);
    }

    // Equal text in another place is no change.
    private static string Splice(SyntaxNode changed, int start, int end, string replacement, Journey journey)
    {
        var text = changed.Tree.Text;
        if (!text.AsSpan(start, end - start).SequenceEqual(replacement))
            journey.Changed.Add(changed.Kind);
        return string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
    }
}
