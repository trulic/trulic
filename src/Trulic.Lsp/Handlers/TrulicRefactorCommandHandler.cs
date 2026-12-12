using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace Trulic.Lsp;

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; the engines are tested directly.")]
internal sealed class TrulicRefactorCommandHandler : ExecuteCommandHandlerBase
{
    public const string MoveCommand = "trulic.move";
    public const string ExtractTypeCommand = "trulic.extractType";
    public const string ExtractFunctionCommand = "trulic.extractFunction";
    public const string ConvertToPreconditionCommand = "trulic.convertToPrecondition";

    private readonly TrulicWorkspace _workspace;
    private readonly LspCapabilityState _capabilities;
    private readonly ILanguageServerFacade _server;

    public TrulicRefactorCommandHandler(
        TrulicWorkspace workspace, LspCapabilityState capabilities, ILanguageServerFacade server)
    {
        _workspace = workspace;
        _capabilities = capabilities;
        _server = server;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override ExecuteCommandRegistrationOptions CreateRegistrationOptions(
        ExecuteCommandCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { Commands = new Container<string>(MoveCommand, ExtractTypeCommand, ExtractFunctionCommand, ConvertToPreconditionCommand) };

    public override async Task<MediatR.Unit> Handle(
        ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        // A referenced project's module is read-only (ADR-0050).
        if (request.Arguments is [var first, ..] && first?.ToString() is { } target && _workspace.IsReadOnly(target))
            return MediatR.Unit.Value;
        switch (request.Command)
        {
            case MoveCommand:
                await HandleMoveAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ExtractTypeCommand:
                await HandleExtractTypeAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ExtractFunctionCommand:
                await HandleExtractFunctionAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ConvertToPreconditionCommand:
                await HandleConvertToPreconditionAsync(request, cancellationToken).ConfigureAwait(false);
                break;
        }
        return MediatR.Unit.Value;
    }

    private async Task HandleConvertToPreconditionAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 2)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (guardLine, _) = LspPositionConverter.ToTrulic(args[1]?.ToObject<int>() ?? 0, 0);

        if (_workspace.PreconditionsOf(uri) is not { } analyzed)
            return;

        var source = analyzed.Source;
        var options = _workspace.ProjectConfig?.Formatting ?? Trulic.Compiler.Formatting.FormattingOptions.Default;
        var rewrites = analyzed.Rewrites.Where(rewrite => rewrite.Guard.Location.Line == guardLine).ToList();
        var plan = Trulic.Compiler.Analysis.IfRejectRewriter.PlanEdits(source, analyzed.Module, rewrites, options);

        if (plan.Edits is null)
        {
            var reason = plan.Diagnostics.Count > 0 ? plan.Diagnostics[0].Message : "rewrite failed";
            _server.Window.LogError($"Convert to precondition check: {reason}");
            return;
        }

        if (!plan.Changed)
            return;

        var docLines = source.ReplaceLineEndings("\n").Split('\n');
        var lineCount = docLines.Length;

        var textEdits = plan.Edits.Select(e =>
        {
            var range = plan.WholeDocument
                ? WholeDocumentRange(source)
                : new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    ClampToDocument(e.StartLine, e.StartColumn, docLines, lineCount),
                    ClampToDocument(e.EndLine, e.EndColumn, docLines, lineCount));
            return new TextEdit { Range = range, NewText = e.NewText };
        }).ToArray();

        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = "Convert to precondition check",
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier
                    {
                        Uri = DocumentUri.From(uri),
                        Version = _workspace.GetDocumentVersion(uri),
                    },
                    Edits = new TextEditContainer(textEdits),
                })),
            },
        }, cancellationToken).ConfigureAwait(false);
    }

    private static Position ToLspPosition(int line, int column)
    {
        var (lspLine, lspChar) = LspPositionConverter.ToLsp(line, column);
        return new Position(lspLine, lspChar);
    }

    private static Position ClampToDocument(int line, int column, string[] docLines, int lineCount)
    {
        if (line > lineCount)
            return new Position(lineCount - 1, docLines[lineCount - 1].Length);
        return ToLspPosition(line, column);
    }

    internal static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range WholeDocumentRange(string source)
    {
        var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var lastLine = lines.Length - 1;
        return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            new Position(0, 0),
            new Position(lastLine, lines[lastLine].Length));
    }

    private async Task HandleExtractTypeAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 4)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (line, col) = LspPositionConverter.ToTrulic(
            args[1]?.ToObject<int>() ?? 0, args[2]?.ToObject<int>() ?? 0);
        var newName = args[3]?.ToString() ?? "";

        var outcome = Refactoring.ExtractEngine.ExtractType(_workspace, uri, line, col, newName);
        await ApplyExtractOutcomeAsync(outcome, $"Extract type {newName}", cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleExtractFunctionAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 6)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (startLine, startCol) = LspPositionConverter.ToTrulic(
            args[1]?.ToObject<int>() ?? 0, args[2]?.ToObject<int>() ?? 0);
        var (endLine, endCol) = LspPositionConverter.ToTrulic(
            args[3]?.ToObject<int>() ?? 0, args[4]?.ToObject<int>() ?? 0);
        var newName = args[5]?.ToString() ?? "";

        var outcome = Refactoring.ExtractEngine.ExtractFunction(
            _workspace, uri, startLine, startCol, endLine, endCol, newName);
        await ApplyExtractOutcomeAsync(outcome, $"Extract function {newName}", cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyExtractOutcomeAsync(
        Refactoring.ExtractOutcome outcome, string label, CancellationToken cancellationToken)
    {
        if (outcome.Refusal is { } refusal)
        {
            _server.Window.LogError($"[{refusal.Code}] {refusal.Message}");
            return;
        }

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return;

        var documentChanges = BuildDocumentChanges(outcome.Edits);
        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = label,
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
            },
        }, cancellationToken).ConfigureAwait(false);
    }

    private List<WorkspaceEditDocumentChange> BuildDocumentChanges(
        IReadOnlyList<Refactoring.RangeEdit> rangeEdits)
    {
        var documentChanges = new List<WorkspaceEditDocumentChange>();
        foreach (var uriGroup in rangeEdits.GroupBy(e => e.Uri))
        {
            var edits = uriGroup.Select(e =>
            {
                var (startLine, startChar) = LspPositionConverter.ToLsp(e.StartLine, e.StartColumn);
                var (endLine, endChar) = LspPositionConverter.ToLsp(e.EndLine, e.EndColumn);
                return new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        new Position(startLine, startChar),
                        new Position(endLine, endChar)),
                    NewText = e.NewText,
                };
            }).ToList();

            documentChanges.Add(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(uriGroup.Key),
                    Version = _workspace.GetDocumentVersion(uriGroup.Key),
                },
                Edits = new TextEditContainer(edits),
            }));
        }
        return documentChanges;
    }

    private async Task HandleMoveAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 4)
            return;

        var sourceUri = args[0]?.ToString() ?? "";
        var lspLine = args[1]?.ToObject<int>() ?? 0;
        var lspCharacter = args[2]?.ToObject<int>() ?? 0;
        var targetModule = args[3]?.ToString() ?? "";
        var newModuleUri = args.Count > 4 ? args[4]?.ToString() : null;

        if (newModuleUri is not null && !_capabilities.FileCreateSupported)
        {
            _server.Window.LogError(
                $"[{Trulic.Compiler.Diagnostics.DiagnosticCodes.RefactorRequiresFileOperations}] " +
                "Cannot move to a new module: the client does not support workspace file operations.");
            return;
        }

        var (line, col) = LspPositionConverter.ToTrulic(lspLine, lspCharacter);
        var outcome = Refactoring.MoveEngine.Move(
            _workspace, sourceUri, line, col, targetModule, newModuleUri);

        if (outcome.Refusal is { } refusal)
        {
            _server.Window.LogError($"[{refusal.Code}] {refusal.Message}");
            return;
        }

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return;

        var documentChanges = new List<WorkspaceEditDocumentChange>();

        // New module file first so subsequent text edits land in an existing file
        if (outcome.NewFile is { } newFile)
        {
            documentChanges.Add(new WorkspaceEditDocumentChange(new CreateFile
            {
                Uri = DocumentUri.From(newFile.Uri),
            }));
            documentChanges.Add(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(newFile.Uri),
                    Version = null,
                },
                Edits = new TextEditContainer(new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        new Position(0, 0), new Position(0, 0)),
                    NewText = newFile.Content,
                }),
            }));
        }

        documentChanges.AddRange(BuildDocumentChanges(outcome.Edits));

        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = $"Move to {targetModule}",
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
            },
        }, cancellationToken).ConfigureAwait(false);
    }
}
