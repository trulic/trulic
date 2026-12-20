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

        // A call the author is still typing: its parenthesis is open and the analysis has not read the text.
        const string call = "\npure BenchCall(a: Integer, b: Boolean): Integer {\n  return BenchCall(a, ";
        var typing = _mediumSource + call + "\n}\n";
        _callLine = typing[..(_mediumSource.Length + call.Length)].Count(c => c == '\n') + 1;
        _callColumn = call.Length - call.LastIndexOf('\n');
        _typing = new TrulicWorkspace();
        _typing.OpenDocument("file:///typing.trulic", _mediumSource, version: 1);
        _typing.ReceiveText("file:///typing.trulic", typing, version: 2);
        _formatting = new TrulicDocumentFormattingHandler(_workspace);
        _formatRequest = new DocumentFormattingParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From("file:///bench.trulic") },
            Options = new FormattingOptions { TabSize = 4, InsertSpaces = true },
        };
    }

    private TrulicWorkspace _typing = null!;
    private int _callLine;
    private int _callColumn;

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

    [Benchmark(Description = "Completion in a call being typed (medium)")]
    public object CompletionInACall() =>
        CompletionProvider.GetCompletions(_typing, "file:///typing.trulic", _callLine, _callColumn);

    [Benchmark(Description = "Signature help in a call being typed (medium)")]
    public object? SignatureHelpInACall() =>
        SignatureHelpProvider.GetSignatureHelp(_typing, "file:///typing.trulic", _callLine, _callColumn, CancellationToken.None);

    [Benchmark(Description = "HoverProvider.GetHover")]
    public void Hover()
    {
        HoverProvider.GetHover(_workspace, "file:///bench.trulic", 5, 6);
    }

    [Benchmark(Description = "Format Document (medium)")]
    public Task<TextEditContainer?> FormatDocument() => _formatting.Handle(_formatRequest, CancellationToken.None);
}
