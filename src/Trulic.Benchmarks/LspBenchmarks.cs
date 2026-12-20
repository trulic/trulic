using BenchmarkDotNet.Attributes;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp;
using Trulic.Lsp.Handlers;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class LspBenchmarks
{
    private string _smallSource = null!;
    private string _mediumSource = null!;
    private TrulicWorkspace _workspace = null!;

    [GlobalSetup]
    public void Setup()
    {
        _smallSource = BenchmarkHelpers.GenerateModule("Bench.Small",
            types: 2, shapes: 2, unions: 1, functions: 2, withVerify: true);

        _mediumSource = BenchmarkHelpers.GenerateModule("Bench.Medium",
            types: 5, shapes: 5, unions: 3, errors: 2, traits: 2,
            tags: 2, functions: 5, withVerify: true);

        _workspace = new TrulicWorkspace();
        _workspace.OpenDocument("file:///bench.trulic", _mediumSource);
        _formatting = new TrulicDocumentFormattingHandler(_workspace);
        _formatRequest = new DocumentFormattingParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From("file:///bench.trulic") },
            Options = new FormattingOptions { TabSize = 4, InsertSpaces = true },
        };
    }

    private TrulicDocumentFormattingHandler _formatting = null!;
    private DocumentFormattingParams _formatRequest = null!;

    [Benchmark(Description = "Workspace.OpenDocument (small)")]
    public void WorkspaceOpen_Small()
    {
        var ws = new TrulicWorkspace();
        ws.OpenDocument("file:///test.trulic", _smallSource);
    }

    [Benchmark(Description = "Workspace.OpenDocument (medium)")]
    public void WorkspaceOpen_Medium()
    {
        var ws = new TrulicWorkspace();
        ws.OpenDocument("file:///test.trulic", _mediumSource);
    }

    [Benchmark(Description = "Workspace.UpdateDocument")]
    public void WorkspaceUpdate()
    {
        _workspace.UpdateDocument("file:///bench.trulic", _mediumSource);
    }

    [Benchmark(Description = "DocumentSymbolExtractor.Extract")]
    public void DocumentSymbols()
    {
        var source = _workspace.GetDocumentSource("file:///bench.trulic");
        if (source is not null)
            DocumentSymbolExtractor.Extract(source.Tree);
    }

    [Benchmark(Description = "SemanticTokensEncoder.Encode")]
    public void SemanticTokens()
    {
        var tokens = _workspace.GetTokens("file:///bench.trulic");
        SemanticTokensEncoder.Encode(tokens);
    }

    [Benchmark(Description = "SymbolFinder.FindSymbolAtPosition")]
    public void SymbolFinderLookup()
    {
        SymbolFinder.FindSymbolAtPosition(_workspace, "file:///bench.trulic", 5, 6);
    }

    [Benchmark(Description = "CompletionProvider.GetCompletions")]
    public void Completions()
    {
        CompletionProvider.GetCompletions(_workspace, "file:///bench.trulic", 5, 10);
    }

    [Benchmark(Description = "HoverProvider.GetHover")]
    public void Hover()
    {
        HoverProvider.GetHover(_workspace, "file:///bench.trulic", 5, 6);
    }

    [Benchmark(Description = "Format Document (medium)")]
    public Task<TextEditContainer?> FormatDocument() => _formatting.Handle(_formatRequest, CancellationToken.None);
}
