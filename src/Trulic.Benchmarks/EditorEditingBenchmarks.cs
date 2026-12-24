using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

/// <summary>
/// Comprehensive editor editing, interactive request, live verification ("tests"),
/// and exploration/mutation benchmarks across the real multi-project repository
/// workspace and synthetic flat/single-module workspaces.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class EditorEditingBenchmarks : IDisposable
{
    private string _repoRoot = null!;
    private TrulicWorkspace _realWorkspace = null!;
    private LiveVerificationCoordinator _realCoordinator = null!;
    private LiveMutationCoordinator _realMutation = null!;
    private RecordingPublisher _realPublisher = null!;
    private TrulicCodeActionHandler _codeActionHandler = null!;
    private TrulicCodeLensHandler _codeLensHandler = null!;
    private TrulicDocumentFormattingHandler _formattingHandler = null!;

    private string _leafUri = null!;
    private string _leafOriginal = null!;
    private string _sharedUri = null!;
    private string _sharedOriginal = null!;
    private string _ordersUri = null!;
    private string _ordersOriginal = null!;
    private string _propUri = null!;
    private string _propOriginal = null!;
    private string _digestsUri = null!;
    private string _digestsOriginal = null!;
    private string _compilerPolicyUri = null!;
    private string _compilerPolicyOriginal = null!;

    // Flat 16-module workspace (like WorkspaceEditBenchmarks) and 1-module workspace
    private TrulicWorkspace _flatWorkspace = null!;
    private const string FlatLeafUri = "file:///flat/leaf.trulic";
    private TrulicWorkspace _singleWorkspace = null!;
    private const string SingleUri = "file:///single/one.trulic";

    private int _editSeq;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _repoRoot = FindRepoRoot();

        _realWorkspace = new TrulicWorkspace { WorkspaceFolder = _repoRoot };
        TrulicLanguageServer.OpenFolder(_realWorkspace, _repoRoot);

        _leafUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "src", "Trulic.Lsp", "ProgressPolicy.trulic"));
        _sharedUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "examples", "Shared.trulic"));
        _ordersUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "examples", "Orders.trulic"));
        _propUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "examples", "PropertyVerification.trulic"));
        _digestsUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "stdlib", "Digests.trulic"));
        _compilerPolicyUri = TrulicWorkspace.PathToUri(Path.Combine(_repoRoot, "src", "Trulic.Compiler", "Analysis", "ObligationPolicy.trulic"));

        _leafOriginal = _realWorkspace.GetDocumentContent(_leafUri) ?? throw new InvalidOperationException("ProgressPolicy missing");
        _sharedOriginal = _realWorkspace.GetDocumentContent(_sharedUri) ?? throw new InvalidOperationException("Shared missing");
        _ordersOriginal = _realWorkspace.GetDocumentContent(_ordersUri) ?? throw new InvalidOperationException("Orders missing");
        _propOriginal = _realWorkspace.GetDocumentContent(_propUri) ?? throw new InvalidOperationException("PropertyVerification missing");
        _digestsOriginal = _realWorkspace.GetDocumentContent(_digestsUri) ?? throw new InvalidOperationException("Digests missing");
        _compilerPolicyOriginal = _realWorkspace.GetDocumentContent(_compilerPolicyUri) ?? throw new InvalidOperationException("ObligationPolicy missing");

        _realWorkspace.OpenDocument(_leafUri, _leafOriginal, version: 1);
        _realWorkspace.OpenDocument(_sharedUri, _sharedOriginal, version: 1);
        _realWorkspace.OpenDocument(_ordersUri, _ordersOriginal, version: 1);
        _realWorkspace.OpenDocument(_propUri, _propOriginal, version: 1);
        _realWorkspace.OpenDocument(_digestsUri, _digestsOriginal, version: 1);
        _realWorkspace.OpenDocument(_compilerPolicyUri, _compilerPolicyOriginal, version: 1);

        _realPublisher = new RecordingPublisher();
        _realCoordinator = new LiveVerificationCoordinator(
            _realPublisher,
            configuredSeverities: () => _realWorkspace.ProjectConfig,
            projectRules: TrulicLanguageServer.ProjectRules(_realWorkspace));
        _realCoordinator.Initialize(TrulicLanguageServer.CollectWorkspaceModules(_realWorkspace));

        // Seed live verification on the opened files
        foreach (var uri in new[] { _leafUri, _sharedUri, _ordersUri, _propUri, _digestsUri })
        {
            if (_realWorkspace.GetDocumentSource(uri) is { } src)
                await _realCoordinator.OnDocumentChangedAsync(uri, src).ConfigureAwait(false);
        }
        await _realCoordinator.WorkIdle.ConfigureAwait(false);

        _realMutation = new LiveMutationCoordinator(new LiveMutationExecutor(), TimeProvider.System, TimeSpan.FromMinutes(10));
        _realMutation.Initialize(_realWorkspace);

        _codeActionHandler = new TrulicCodeActionHandler(_realWorkspace, () => _realCoordinator);
        _codeLensHandler = new TrulicCodeLensHandler(_realWorkspace, () => _realCoordinator);
        _formattingHandler = new TrulicDocumentFormattingHandler(_realWorkspace);

        // Flat 16-module workspace
        _flatWorkspace = new TrulicWorkspace();
        _flatWorkspace.OpenDocument("file:///flat/root.trulic", FlatSource("Flat.Root", 0));
        _flatWorkspace.OpenDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));
        for (var i = 0; i < 14; i++)
            _flatWorkspace.OpenDocument($"file:///flat/m{i}.trulic", FlatSource($"Flat.M{i}", i));

        // Single-module workspace (20 functions)
        _singleWorkspace = new TrulicWorkspace();
        _singleWorkspace.OpenDocument(SingleUri, FlatSource("Flat.Root", 0));
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    public void Dispose()
    {
        _realMutation?.Dispose();
        _realCoordinator?.Dispose();
        GC.SuppressFinalize(this);
    }

    // ---- BDN benchmarks (covered by --smoke) ----

    [Benchmark(Description = "Real multi-project workspace: edit pure leaf body")]
    public void RealWorkspace_EditPureLeafBody()
    {
        var n = ++_editSeq;
        var edited = _leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
        _realWorkspace.UpdateDocument(_leafUri, edited, version: n + 10);
    }

    [Benchmark(Description = "Real multi-project workspace: edit verify row")]
    public void RealWorkspace_EditVerifyRow()
    {
        var n = ++_editSeq;
        var edited = _leafOriginal.Replace("secondsSinceUpdate: 0) == true", $"secondsSinceUpdate: {n & 1}) == true", StringComparison.Ordinal);
        _realWorkspace.UpdateDocument(_leafUri, edited, version: n + 10);
    }

    [Benchmark(Description = "Real multi-project workspace: hover local var after edit (cold SymbolGraph)")]
    public HoverResult? RealWorkspace_HoverLocalAfterEdit()
    {
        RealWorkspace_EditPureLeafBody();
        // Line 14 col 11 is `processRunning` inside MutationProgressIsLive
        return HoverProvider.GetHover(_realWorkspace, _leafUri, 14, 11, _realCoordinator.States, _realMutation);
    }

    [Benchmark(Description = "Flat 16-module workspace: edit verify row")]
    public void Flat16_EditVerifyRow()
    {
        var n = ++_editSeq;
        _flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, verifyVal: 100000000 + (n & 1)));
    }

    [Benchmark(Description = "Flat 16-module workspace: edit comment only")]
    public void Flat16_EditCommentOnly()
    {
        var n = ++_editSeq;
        _flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, comment: $"// comment {n}"));
    }

    [Benchmark(Description = "Single-module (20 fns): edit 1 function body")]
    public void SingleModule_EditOneBody()
    {
        var n = ++_editSeq;
        _singleWorkspace.UpdateDocument(SingleUri, FlatSource("Flat.Root", n));
    }

    // ---- Comprehensive CLI report mode (--editor-report) ----

    internal static async Task<int> RunFullReportAsync()
    {
        using var bench = new EditorEditingBenchmarks();
        var setupSw = Stopwatch.StartNew();
        await bench.SetupAsync().ConfigureAwait(false);
        setupSw.Stop();

        var rows = new List<(string Category, string Scenario, double MedianMs, double P95Ms, double AllocKb, string Notes)>();

        void Measure(string category, string name, Action action, int warmups = 3, int iters = 15, string notes = "")
        {
            for (var i = 0; i < warmups; i++) action();
            var times = new double[iters];
            long allocTotal = 0;
            for (var i = 0; i < iters; i++)
            {
                var beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                action();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocTotal += GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
            }
            Array.Sort(times);
            var median = times[iters / 2];
            var p95 = times[Math.Min(iters - 1, (int)Math.Ceiling(iters * 0.95) - 1)];
            rows.Add((category, name, median, p95, allocTotal / (double)iters / 1024.0, notes));
        }

        async Task MeasureAsync(string category, string name, Func<Task> action, int warmups = 1, int iters = 5, string notes = "")
        {
            for (var i = 0; i < warmups; i++) await action().ConfigureAwait(false);
            var times = new double[iters];
            for (var i = 0; i < iters; i++)
            {
                var start = Stopwatch.GetTimestamp();
                await action().ConfigureAwait(false);
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(times);
            var median = times[iters / 2];
            var p95 = times[Math.Min(iters - 1, (int)Math.Ceiling(iters * 0.95) - 1)];
            rows.Add((category, name, median, p95, -1, notes));
        }

        var moduleCount = bench._realWorkspace.GetAllDocumentUris().Count;
        var projectCount = bench._realWorkspace.GetProjectScopes().Count;
        await Console.Out.WriteLineAsync($"Real Trulic Workspace: {projectCount} owned projects, {moduleCount} loaded .trulic documents (cold OpenFolder + initial verify setup: {setupSw.Elapsed.TotalMilliseconds:F1} ms)").ConfigureAwait(false);

        // 0. Cold OpenFolder only
        Measure("A. Workspace Init", "OpenFolder (real 8-project repo)", () =>
        {
            var ws = new TrulicWorkspace { WorkspaceFolder = bench._repoRoot };
            TrulicLanguageServer.OpenFolder(ws, bench._repoRoot);
        }, warmups: 1, iters: 5);

        // 1. Real multi-project workspace edits (UpdateDocument = Parse + ReanalyzeAll)
        int seq = 100;
        Measure("B. Real Repo Edits (8 projects)", "Body edit: pure leaf (ProgressPolicy)", () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Verify row edit: pure leaf (ProgressPolicy)", () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate: 0) == true", $"secondsSinceUpdate: {n & 1}) == true", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Comment-only edit (ProgressPolicy)", () =>
        {
            var n = ++seq;
            bench._realWorkspace.UpdateDocument(bench._leafUri, $"// touch {n}\n" + bench._leafOriginal, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Signature edit (ProgressPolicy)", () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate: Integer", $"secondsSinceUpdate{n & 1}: Integer", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Transient syntax error (mid-typing)", () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("return processRunning && secondsSinceUpdate <= 30", "return processRunning && ", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Transient semantic error (undefined id)", () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"unknownVar{n & 1} <= 30", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Shared module body edit (examples/Shared)", () =>
        {
            var n = ++seq;
            var edited = bench._sharedOriginal.Replace("if (value < min)", n % 2 == 0 ? "if (value <= min)" : "if (value < min)", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._sharedUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._sharedUri, bench._sharedOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Transitions edit (examples/Orders)", () =>
        {
            var n = ++seq;
            var edited = bench._ordersOriginal.Replace("return order.Total * (1.0 - discount)", n % 2 == 0 ? "return order.Total * (1.0 - discount) + 0.0" : "return order.Total * (1.0 - discount)", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._ordersUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._ordersUri, bench._ordersOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Forall claim edit (examples/PropertyVerification)", () =>
        {
            var n = ++seq;
            var edited = bench._propOriginal.Replace("where n >= 0", $"where n >= {n & 1}", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._propUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._propUri, bench._propOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Extern module edit (stdlib/Digests)", () =>
        {
            var n = ++seq;
            var edited = bench._digestsOriginal.Replace("value.Length == 32", n % 2 == 0 ? "value.Length >= 32" : "value.Length == 32", StringComparison.Ordinal);
            bench._realWorkspace.UpdateDocument(bench._digestsUri, edited, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._digestsUri, bench._digestsOriginal, version: ++seq);

        Measure("B. Real Repo Edits (8 projects)", "Core referenced project edit (Trulic.Compiler)", () =>
        {
            var n = ++seq;
            bench._realWorkspace.UpdateDocument(bench._compilerPolicyUri, $"// touch {n}\n" + bench._compilerPolicyOriginal, version: n);
        });
        bench._realWorkspace.UpdateDocument(bench._compilerPolicyUri, bench._compilerPolicyOriginal, version: ++seq);

        // 2. Flat 16-module workspace vs Single-module workspace edits (isolation of IncrementalAnalysis gaps)
        Measure("C. Flat/Single Edits", "Flat 16-mod: body edit (incremental hit)", () =>
        {
            var n = ++seq;
            bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", n));
        });
        bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));

        Measure("C. Flat/Single Edits", "Flat 16-mod: verify row edit", () =>
        {
            var n = ++seq;
            bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, verifyVal: 100000000 + (n & 1)));
        });
        bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));

        Measure("C. Flat/Single Edits", "Flat 16-mod: comment-only edit", () =>
        {
            var n = ++seq;
            bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, comment: $"// c{n}"));
        });
        bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));

        Measure("C. Flat/Single Edits", "Flat 16-mod: signature edit", () =>
        {
            var n = ++seq;
            bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, extraParam: (n & 1) == 1));
        });
        bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));

        Measure("C. Flat/Single Edits", "Flat 16-mod: syntax error mid-typing", () =>
        {
            bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0, brokenSyntax: true));
        });
        bench._flatWorkspace.UpdateDocument(FlatLeafUri, FlatSource("Flat.Leaf", 0));

        Measure("C. Flat/Single Edits", "Single-module (20 fns): body edit", () =>
        {
            var n = ++seq;
            bench._singleWorkspace.UpdateDocument(SingleUri, FlatSource("Flat.Root", n));
        });

        // 3. Interactive LSP Requests on Real Repo Workspace
        Measure("D. Editor Requests (Real Repo)", "Hover: declaration (with live verify + mutation)", () =>
        {
            _ = HoverProvider.GetHover(bench._realWorkspace, bench._leafUri, 13, 6, bench._realCoordinator.States, bench._realMutation);
        });

        // Warm SymbolGraph first, measure warm vs cold hover on local var
        _ = bench._realWorkspace.GetSymbolGraph();
        Measure("D. Editor Requests (Real Repo)", "Hover: local var / expr (warm SymbolGraph)", () =>
        {
            _ = HoverProvider.GetHover(bench._realWorkspace, bench._leafUri, 14, 11, bench._realCoordinator.States, bench._realMutation);
        });

        // Cold SymbolGraph right after edit: measure ONLY the Hover call (exclude UpdateDocument)
        {
            var times = new double[10];
            long allocTotal = 0;
            for (var i = 0; i < 12; i++)
            {
                var n = ++seq;
                var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
                bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                _ = HoverProvider.GetHover(bench._realWorkspace, bench._leafUri, 14, 11, bench._realCoordinator.States, bench._realMutation);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var alloc = GC.GetAllocatedBytesForCurrentThread() - before;
                if (i >= 2)
                {
                    times[i - 2] = ms;
                    allocTotal += alloc;
                }
            }
            Array.Sort(times);
            rows.Add(("D. Editor Requests (Real Repo)", "Hover: local var after edit (COLD SymbolGraph!)", times[5], times[9], allocTotal / 10.0 / 1024.0, "AliasRejectionHover triggers full GetSymbolGraph"));
        }
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        Measure("D. Editor Requests (Real Repo)", "Definition: top-level symbol (Orders)", () =>
        {
            _ = DefinitionResolver.Resolve(bench._realWorkspace, bench._ordersUri, 75, 22);
        });

        // Cold SymbolGraph Definition on parameter after edit
        {
            var times = new double[10];
            long allocTotal = 0;
            for (var i = 0; i < 12; i++)
            {
                var n = ++seq;
                var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
                bench._realWorkspace.UpdateDocument(bench._leafUri, edited, version: n);
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                _ = DefinitionResolver.Resolve(bench._realWorkspace, bench._leafUri, 14, 11);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var alloc = GC.GetAllocatedBytesForCurrentThread() - before;
                if (i >= 2)
                {
                    times[i - 2] = ms;
                    allocTotal += alloc;
                }
            }
            Array.Sort(times);
            rows.Add(("D. Editor Requests (Real Repo)", "Definition: local param after edit (COLD SymbolGraph!)", times[5], times[9], allocTotal / 10.0 / 1024.0, "ResolveViaSymbolGraph rebuilds full graph"));
        }
        bench._realWorkspace.UpdateDocument(bench._leafUri, bench._leafOriginal, version: ++seq);

        // Mid-typing completion & signature help on Orders.trulic
        var ordersTyping = bench._ordersOriginal.Replace("return order.Total * (1.0 - discount)", "return AmountDue(order, ", StringComparison.Ordinal);
        bench._realWorkspace.ReceiveText(bench._ordersUri, ordersTyping, version: ++seq);
        Measure("D. Editor Requests (Real Repo)", "Completion: mid-typing call (EditorDraft)", () =>
        {
            _ = CompletionProvider.GetCompletions(bench._realWorkspace, bench._ordersUri, 76, 27);
        });
        Measure("D. Editor Requests (Real Repo)", "SignatureHelp: mid-typing call (EditorDraft)", () =>
        {
            _ = SignatureHelpProvider.GetSignatureHelp(bench._realWorkspace, bench._ordersUri, 76, 27, CancellationToken.None);
        });
        bench._realWorkspace.ReceiveText(bench._ordersUri, bench._ordersOriginal, version: ++seq);

        Measure("D. Editor Requests (Real Repo)", "Completion: dot member access (Orders)", () =>
        {
            _ = CompletionProvider.GetCompletions(bench._realWorkspace, bench._ordersUri, 76, 16);
        });

        Measure("D. Editor Requests (Real Repo)", "SemanticTokens (Orders.trulic)", () =>
        {
            var snap = bench._realWorkspace.Snapshot(bench._ordersUri)!;
            _ = SemanticTokensEncoder.Encode(snap.Tokens, snap.SymbolTable, snap.Tree);
        });

        Measure("D. Editor Requests (Real Repo)", "DocumentSymbols (Orders.trulic)", () =>
        {
            var src = bench._realWorkspace.GetDocumentSource(bench._ordersUri)!;
            _ = DocumentSymbolExtractor.Extract(src.Tree);
        });

        Measure("D. Editor Requests (Real Repo)", "InlayHints (PropertyVerification.trulic)", () =>
        {
            _ = InferredTypeProvider.LetHints(bench._realWorkspace, bench._propUri);
        });

        var codeActionParams = new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(bench._ordersUri) },
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(new Position(75, 10), new Position(75, 10)),
            Context = new CodeActionContext { Diagnostics = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>() },
        };
        Measure("D. Editor Requests (Real Repo)", "CodeActions (cursor in function, Orders)", () =>
        {
            _ = bench._codeActionHandler.Handle(codeActionParams, CancellationToken.None).GetAwaiter().GetResult();
        });

        var formatParams = new DocumentFormattingParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(bench._ordersUri) },
            Options = new FormattingOptions { TabSize = 2, InsertSpaces = true },
        };
        Measure("D. Editor Requests (Real Repo)", "FormatDocument (Orders.trulic)", () =>
        {
            _ = bench._formattingHandler.Handle(formatParams, CancellationToken.None).GetAwaiter().GetResult();
        });

        var codeLensParams = new CodeLensParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(bench._ordersUri) },
        };
        Measure("D. Editor Requests (Real Repo)", "CodeLens (Verify + Obligation + Measured, Orders)", () =>
        {
            _ = bench._codeLensHandler.Handle(codeLensParams, CancellationToken.None).GetAwaiter().GetResult();
        });

        Measure("D. Editor Requests (Real Repo)", "BuildMergedDiagnostics (Orders.trulic)", () =>
        {
            _ = TrulicLanguageServer.BuildMergedDiagnostics(bench._realWorkspace, bench._realCoordinator, bench._ordersUri);
        });

        Measure("D. Editor Requests (Real Repo)", "BuildMergedDiagnostics (ProgressPolicy.trulic)", () =>
        {
            _ = TrulicLanguageServer.BuildMergedDiagnostics(bench._realWorkspace, bench._realCoordinator, bench._leafUri);
        });

        _ = bench._realWorkspace.GetSymbolGraph();
        Measure("D. Editor Requests (Real Repo)", "FindAllReferences warm (Money in Orders)", () =>
        {
            _ = ReferencesResolver.ResolveWithKinds(bench._realWorkspace, bench._ordersUri, 8, 6);
        });

        // 4. Live Verification ("Tests") — End-to-End Edit -> Settled Decorations
        await MeasureAsync("E. Live Verification (Tests)", "Pure leaf body edit -> instant rows (ProgressPolicy)", async () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._leafUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._leafUri, src).ConfigureAwait(false);
        }, warmups: 1, iters: 5, notes: "Core-IR evaluator");
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        await MeasureAsync("E. Live Verification (Tests)", "Pure leaf body edit -> ALL settled (incl. async Z3/dead-outcomes)", async () =>
        {
            var n = ++seq;
            var edited = bench._leafOriginal.Replace("secondsSinceUpdate <= 30", $"secondsSinceUpdate <= {30 + (n & 1)}", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._leafUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._leafUri, src).ConfigureAwait(false);
            await bench._realCoordinator.WorkIdle.ConfigureAwait(false);
        }, warmups: 1, iters: 5);

        await MeasureAsync("E. Live Verification (Tests)", "Failing verify row (with value trace!) -> instant", async () =>
        {
            var n = ++seq;
            var broken = bench._leafOriginal.Replace("(processRunning: true, secondsSinceUpdate: 0) == true", $"(processRunning: true, secondsSinceUpdate: {n & 1}) == false", StringComparison.Ordinal);
            var src = SourceModule.Parse(broken, TrulicWorkspace.LocalPathOrNull(bench._leafUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._leafUri, src).ConfigureAwait(false);
        }, warmups: 1, iters: 5);
        await bench._realCoordinator.OnDocumentChangedAsync(bench._leafUri, SourceModule.Parse(bench._leafOriginal, TrulicWorkspace.LocalPathOrNull(bench._leafUri))).ConfigureAwait(false);
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        await MeasureAsync("E. Live Verification (Tests)", "Comment-only edit -> live verify cache hit", async () =>
        {
            var n = ++seq;
            var src = SourceModule.Parse($"// c{n}\n" + bench._leafOriginal, TrulicWorkspace.LocalPathOrNull(bench._leafUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._leafUri, src).ConfigureAwait(false);
            await bench._realCoordinator.WorkIdle.ConfigureAwait(false);
        }, warmups: 1, iters: 5);

        await MeasureAsync("E. Live Verification (Tests)", "Forall proof edit -> ALL settled (PropertyVerification, cold Z3)", async () =>
        {
            var n = ++seq;
            var edited = bench._propOriginal.Replace("where n >= 0", $"where n >= {n}", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._propUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._propUri, src).ConfigureAwait(false);
            await bench._realCoordinator.WorkIdle.ConfigureAwait(false);
        }, warmups: 1, iters: 5);
        await bench._realCoordinator.OnDocumentChangedAsync(bench._propUri, SourceModule.Parse(bench._propOriginal, TrulicWorkspace.LocalPathOrNull(bench._propUri))).ConfigureAwait(false);
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        await MeasureAsync("E. Live Verification (Tests)", "Orders (Uuid/Instant/transitions) body edit -> instant rows", async () =>
        {
            var n = ++seq;
            var edited = bench._ordersOriginal.Replace("return order.Total * (1.0 - discount)", $"return order.Total * (1.0 - discount) + {n % 2}.0", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._ordersUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._ordersUri, src).ConfigureAwait(false);
        }, warmups: 1, iters: 3, notes: "Checks evaluator vs Roslyn compile fallback");
        await bench._realCoordinator.OnDocumentChangedAsync(bench._ordersUri, SourceModule.Parse(bench._ordersOriginal, TrulicWorkspace.LocalPathOrNull(bench._ordersUri))).ConfigureAwait(false);
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        await MeasureAsync("E. Live Verification (Tests)", "Extern module (stdlib/Digests) edit -> instant rows (Roslyn compile)", async () =>
        {
            var n = ++seq;
            var edited = bench._digestsOriginal.Replace("value.Length == 32", n % 2 == 0 ? "value.Length >= 32" : "value.Length == 32", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._digestsUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._digestsUri, src).ConfigureAwait(false);
        }, warmups: 1, iters: 3, notes: "Roslyn C# compile + collectible ALC");
        await bench._realCoordinator.OnDocumentChangedAsync(bench._digestsUri, SourceModule.Parse(bench._digestsOriginal, TrulicWorkspace.LocalPathOrNull(bench._digestsUri))).ConfigureAwait(false);
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        await MeasureAsync("E. Live Verification (Tests)", "Shared module (cross-file callers) -> ALL settled", async () =>
        {
            var n = ++seq;
            var edited = bench._sharedOriginal.Replace("if (value < min)", n % 2 == 0 ? "if (value <= min)" : "if (value < min)", StringComparison.Ordinal);
            var src = SourceModule.Parse(edited, TrulicWorkspace.LocalPathOrNull(bench._sharedUri));
            await bench._realCoordinator.OnDocumentChangedAsync(bench._sharedUri, src).ConfigureAwait(false);
            await bench._realCoordinator.WorkIdle.ConfigureAwait(false);
        }, warmups: 1, iters: 3);
        await bench._realCoordinator.OnDocumentChangedAsync(bench._sharedUri, SourceModule.Parse(bench._sharedOriginal, TrulicWorkspace.LocalPathOrNull(bench._sharedUri))).ConfigureAwait(false);
        await bench._realCoordinator.WorkIdle.ConfigureAwait(false);

        // 5. Exploration (Fuzzing) in Editor
        var propScope = bench._realWorkspace.ScopeForDocument(bench._propUri)!;
        var propTarget = new LiveMutationTarget(
            "Examples.PropertyVerification.ApplyDiscount",
            "Examples.PropertyVerification",
            InEditedFile: true,
            HasHostCode: false,
            ScopeKey: propScope.Key,
            RunModuleNames: new HashSet<string>(propScope.Modules.Select(m => m.Name), StringComparer.Ordinal),
            BoundImplFiles: []);
        var exploreReq8 = new LiveMutationBatchRequest(
            1, bench._repoRoot,
            TrulicProjectConfig.Empty with { Verify = new VerifyConfig { Explore = new ExplorationConfig(Budget: 8, Seed: 42) } },
            propScope.Modules, propScope.Uris,
            new Dictionary<string, SourceModule>(),
            [propTarget], propTarget.RunModuleNames, [], new Dictionary<string, string>(), 1);
        Measure("F. Exploration (Fuzzing)", "ExplorationStatus.AfterEdit (1 pure fn, budget 8)", () =>
        {
            _ = ExplorationStatus.AfterEdit(exploreReq8, CancellationToken.None);
        }, warmups: 2, iters: 10);

        // Measure ExplorationFeedback.Read when .trulic/exploration.json exists (uncached disk read + SHA + JSON)
        var tempExploreRoot = Path.Combine(Path.GetTempPath(), "trulic-explore-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempExploreRoot);
        try
        {
            var singleMod = new[] { bench._realWorkspace.GetDocumentModule(bench._propUri)! };
            var fakeRun = new VerifyRun([], []) { Modules = singleMod };
            ExplorationFeedback.Write(tempExploreRoot, fakeRun, [], []);
            Measure("F. Exploration (Fuzzing)", "ExplorationFeedback.Read (per hover / code-action)", () =>
            {
                _ = ExplorationFeedback.Read(tempExploreRoot, singleMod, config: null);
            }, warmups: 3, iters: 20, notes: "Reads & deserializes disk file + digests every call");
        }
        finally
        {
            BenchmarkHelpers.DeleteDirectoryBestEffort(tempExploreRoot);
        }

        // Print summary table
        await Console.Out.WriteLineAsync().ConfigureAwait(false);
        await Console.Out.WriteLineAsync("| Category | Scenario | Median (ms) | P95 (ms) | Alloc (KB) | Notes |").ConfigureAwait(false);
        await Console.Out.WriteLineAsync("|---|---|---:|---:|---:|---|").ConfigureAwait(false);
        foreach (var r in rows)
        {
            var allocStr = r.AllocKb < 0 ? "-" : r.AllocKb.ToString("F1", CultureInfo.InvariantCulture);
            await Console.Out.WriteLineAsync(string.Format(
                CultureInfo.InvariantCulture,
                "| {0} | {1} | {2:F2} | {3:F2} | {4} | {5} |",
                r.Category, r.Scenario, r.MedianMs, r.P95Ms, allocStr, r.Notes)).ConfigureAwait(false);
        }
        return 0;
    }

    private static string FlatSource(string name, int edit, int verifyVal = 100000000, string? comment = null, bool extraParam = false, bool brokenSyntax = false)
    {
        var text = new StringBuilder();
        if (comment is not null) text.AppendLine(comment);
        text.Append("module ").Append(name).Append("\n\n");
        var isRoot = name == "Flat.Root";
        var function = isRoot ? "Shared" : "Step";
        if (!isRoot) text.Append("import Flat.Root { Shared0 }\n\n");
        for (var i = 0; i < 20; i++)
        {
            var sigExtra = i == 0 && extraParam ? ", extra: Integer" : "";
            var body = i == 0 && brokenSyntax
                ? "let raised = total + "
                : $"let raised = total + {(i == 0 ? edit : i)}{(!isRoot && i == 1 ? " + Shared0(total, limit)" : "")}";
            var rowVal = i == 0 ? verifyVal : 100000000;
            var rowInputs = i == 0 && extraParam
                ? $"(total: {rowVal}, limit: 10, extra: 0) == 10"
                : $"(total: {rowVal}, limit: 10) == 10";
            text.Append(CultureInfo.InvariantCulture, $$"""
                pure {{function}}{{i}}(total: Integer, limit: Integer{{sigExtra}}): Integer {
                  {{body}}
                  if (raised > limit) { return limit }
                  return raised

                  verify "stops at the limit" {
                    {{rowInputs}}
                  }
                }


                """);
        }
        return text.ToString();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, TrulicProjectConfigLoader.FileName))
                && Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "examples"))
                && Directory.Exists(Path.Combine(dir.FullName, "stdlib")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Trulic repository root.");
    }

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        private readonly ConcurrentQueue<LiveDecorationsParams> _notifications = new();
        public void Publish(LiveDecorationsParams payload) => _notifications.Enqueue(payload);
    }
}
