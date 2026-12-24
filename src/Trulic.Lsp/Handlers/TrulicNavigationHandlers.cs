using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Verification;

namespace Trulic.Lsp;

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; DefinitionResolver is tested directly.")]
internal sealed class TrulicDefinitionHandler : DefinitionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDefinitionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var result = DefinitionResolver.Resolve(_workspace, uri, line, col);
        if (result is null)
            return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks());

        var (lspLine, lspChar) = LspPositionConverter.ToLsp(result.Line, result.Column);
        var location = new Location
        {
            Uri = DocumentUri.From(result.Uri),
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(lspLine, lspChar),
                new Position(lspLine, lspChar)),
        };

        return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks(location));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; HoverProvider is tested directly.")]
internal sealed class TrulicHoverHandler : HoverHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;

    public TrulicHoverHandler(
        TrulicWorkspace workspace,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?> liveMutation)
    {
        _workspace = workspace;
        _coordinator = coordinator;
        _liveMutation = liveMutation;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<Hover?> Handle(HoverParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var result = Handlers.HoverProvider.GetHover(
            _workspace, uri, line, col, _coordinator()?.States, _liveMutation());
        if (result is null)
            return Task.FromResult<Hover?>(null);

        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(
                new MarkupContent { Kind = MarkupKind.Markdown, Value = result.Markdown }),
        });
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; InferredTypeProvider is tested directly.")]
internal sealed class TrulicInlayHintsHandler : InlayHintsHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicInlayHintsHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override InlayHintRegistrationOptions CreateRegistrationOptions(
        InlayHintClientCapabilities capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic"), ResolveProvider = false };

    public override Task<InlayHintContainer?> Handle(InlayHintParams request, CancellationToken token) =>
        Task.FromResult<InlayHintContainer?>(new InlayHintContainer(
            InferredTypeProvider.LetHints(_workspace, request.TextDocument.Uri.ToString())
                .Select(hint => new InlayHint
                {
                    Position = new Position(hint.Line - 1, hint.Column - 1),
                    Label = new StringOrInlayHintLabelParts(hint.Label),
                    Kind = InlayHintKind.Type,
                })));

    public override Task<InlayHint> Handle(InlayHint request, CancellationToken token) => Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; DocumentSymbolExtractor is tested directly.")]
internal sealed class TrulicDocumentSymbolHandler : DocumentSymbolHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDocumentSymbolHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var source = _workspace.GetDocumentSource(uri);

        if (source is null)
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer());

        var symbols = DocumentSymbolExtractor.Extract(source.Tree);

        return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer(
            symbols.Select(s => new SymbolInformationOrDocumentSymbol(s))));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; CompletionProvider is tested directly.")]
internal sealed class TrulicCompletionHandler : CompletionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicCompletionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            TriggerCharacters = new Container<string>(":", "."),
        };

    public override Task<CompletionList> Handle(
        CompletionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var items = Handlers.CompletionProvider.GetCompletions(_workspace, uri, line, col, token);

        var lspItems = items.Select(i => new OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem
        {
            Label = i.Label,
            Kind = CompletionItemKindMapper.Map(i.Kind),
            Detail = i.Detail,
            InsertText = i.InsertText,
            SortText = $"{i.Rank}{i.Label}",
        }).ToList();

        return Task.FromResult(new CompletionList(lspItems));
    }

    public override Task<OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem> Handle(
        OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem request, CancellationToken cancellationToken) =>
        Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; SemanticTokensEncoder is tested directly.")]
internal sealed class TrulicSemanticTokensHandler : SemanticTokensHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicSemanticTokensHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(
        SemanticTokensCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            Full = new SemanticTokensCapabilityRequestFull { Delta = false },
            Legend = new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            },
        };

    protected override Task Tokenize(
        SemanticTokensBuilder builder,
        ITextDocumentIdentifierParams identifier,
        CancellationToken cancellationToken)
    {
        var uri = identifier.TextDocument.Uri.ToString();
        // The tokens, the names and the tree come from one snapshot, so they describe one version.
        var snapshot = _workspace.Snapshot(uri);
        var encoded = SemanticTokensEncoder.Encode(
            snapshot?.Tokens ?? [], snapshot?.SymbolTable, snapshot is { Source: not null } ? snapshot.Tree : null);

        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            builder.Push(
                encoded[i],     // deltaLine
                encoded[i + 1], // deltaStartChar
                encoded[i + 2], // length
                encoded[i + 3], // tokenType
                encoded[i + 4]  // tokenModifiers
            );
        }

        return Task.CompletedTask;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP handler boilerplate; legend is static data.")]
    protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(
        ITextDocumentIdentifierParams @params, CancellationToken cancellationToken) =>
        Task.FromResult(new SemanticTokensDocument(
            new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            }));
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; VerifyCodeLensProvider is tested directly.")]
internal sealed class TrulicCodeLensHandler : CodeLensHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;

    public TrulicCodeLensHandler(
        TrulicWorkspace workspace,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?>? liveMutation = null)
    {
        _workspace = workspace;
        _coordinator = coordinator;
        _liveMutation = liveMutation ?? (() => null);
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CodeLensRegistrationOptions CreateRegistrationOptions(
        CodeLensCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            ResolveProvider = false,
        };

    public override Task<CodeLensContainer?> Handle(
        CodeLensParams request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.TextDocument.Uri.ToString();
        // The lenses read one snapshot: the document's parse and the other modules as the workspace held them with it.
        // A referenced project's module is not verified here, so it shows no verdict (ADR-0050).
        if (_workspace.Snapshot(uri) is not { Source: { } parsed, IsReadOnly: false } snapshot)
            return Task.FromResult<CodeLensContainer?>(new CodeLensContainer());
        var module = parsed.Module;

        static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range At(int line, int column)
        {
            var (lspLine, lspChar) = LspPositionConverter.ToLsp(line, column);
            return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(lspLine, lspChar),
                new Position(lspLine, lspChar));
        }

        var lspLenses = new List<CodeLens>();
        var coordinator = _coordinator();
        if (coordinator is not null)
        {
            lspLenses.AddRange(VerifyCodeLensProvider.GetCodeLenses(module, uri, coordinator.States).Select(l => new CodeLens
            {
                Range = At(l.Line, l.Column),
                Command = new Command
                {
                    Title = l.Title,
                    Name = "trulic.showObligationDetails",
                    Arguments = new Newtonsoft.Json.Linq.JArray { l.TargetFunction },
                },
            }));
        }

        IReadOnlyList<SourceModule> sources = [.. snapshot.Documents.Select(d => d.Source)];
        lspLenses.AddRange(ObligationCodeLensProvider.GetCodeLenses(
            parsed, sources,
            coordinator?.MeasuredObligationsForFile(uri, parsed, () => sources)).Select(l => new CodeLens
        {
            Range = At(l.Line, l.Column),
            Command = new Command
            {
                Title = l.Title,
                Name = ObligationCodeLensProvider.GoToCommand,
                Arguments = new Newtonsoft.Json.Linq.JArray { uri, l.TargetLine, l.TargetCharacter },
            },
        }));

        if (snapshot.Module is { } syntax)
        {
            lspLenses.AddRange(MutationAndExplorationCodeLensProvider.GetCodeLenses(
                _workspace, uri, syntax, module.Name, coordinator?.States, _liveMutation()).Select(l => new CodeLens
            {
                Range = At(l.Line, l.Column),
                Command = new Command
                {
                    Title = l.Title,
                    Name = l.Command,
                    Arguments = new Newtonsoft.Json.Linq.JArray(l.Arguments),
                },
            }));
        }

        return Task.FromResult<CodeLensContainer?>(new CodeLensContainer(lspLenses));
    }

    public override Task<CodeLens> Handle(CodeLens request, CancellationToken cancellationToken) =>
        Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; ReferencesResolver is tested directly.")]
internal sealed class TrulicReferencesHandler : ReferencesHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicReferencesHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override ReferenceRegistrationOptions CreateRegistrationOptions(
        ReferenceCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<LocationContainer?> Handle(
        ReferenceParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var results = ReferencesResolver.Resolve(
            _workspace, uri, line, col, request.Context?.IncludeDeclaration ?? false);

        var locations = results.Select(r =>
        {
            var (lspLine, lspChar) = LspPositionConverter.ToLsp(r.Line, r.Column);
            return new Location
            {
                Uri = DocumentUri.From(r.Uri),
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(lspLine, lspChar),
                    new Position(lspLine, lspChar + r.Length)),
            };
        }).ToList();

        return Task.FromResult<LocationContainer?>(new LocationContainer(locations));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; ReferencesResolver is tested directly.")]
internal sealed class TrulicCustomReferencesHandler
    : OmniSharp.Extensions.JsonRpc.IJsonRpcRequestHandler<Refactoring.TrulicReferencesRequest, Refactoring.TrulicReferencesResponse?>
{
    private readonly TrulicWorkspace _workspace;

    public TrulicCustomReferencesHandler(TrulicWorkspace workspace) => _workspace = workspace;

    public Task<Refactoring.TrulicReferencesResponse?> Handle(
        Refactoring.TrulicReferencesRequest request, CancellationToken cancellationToken)
    {
        var (line, col) = LspPositionConverter.ToTrulic(request.Line, request.Character);

        var result = ReferencesResolver.ResolveWithKinds(_workspace, request.Uri, line, col);
        if (result is null)
            return Task.FromResult<Refactoring.TrulicReferencesResponse?>(null);

        var response = new Refactoring.TrulicReferencesResponse(
            result.Name,
            result.Kind.ToString(),
            result.Module,
            result.Container,
            result.Definition is null ? null : ToDto(result.Definition),
            result.References.Select(ToDto).ToList());

        return Task.FromResult<Refactoring.TrulicReferencesResponse?>(response);
    }

    private static Refactoring.TrulicReferenceDto ToDto(ReferenceLocation location)
    {
        var (lspLine, lspChar) = LspPositionConverter.ToLsp(location.Line, location.Column);
        return new Refactoring.TrulicReferenceDto(
            location.Uri, lspLine, lspChar, location.Length, location.Usage.ToString());
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; ExplorationStatus.ExploreRuleAt is tested directly.")]
internal sealed class TrulicExploreHandler
    : OmniSharp.Extensions.JsonRpc.IJsonRpcRequestHandler<TrulicExploreRequest, TrulicExploreResponse?>
{
    private readonly TrulicWorkspace _workspace;

    public TrulicExploreHandler(TrulicWorkspace workspace) => _workspace = workspace;

    public Task<TrulicExploreResponse?> Handle(
        TrulicExploreRequest request, CancellationToken cancellationToken)
    {
        var (line, col) = LspPositionConverter.ToTrulic(request.Line, request.Character);
        return Task.Run(
            () => ExplorationStatus.ExploreRuleAt(
                _workspace, request.Uri, line, col, request.Budget, cancellationToken),
            cancellationToken);
    }
}
