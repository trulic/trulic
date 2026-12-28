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
    public const string ExtractDecisionCommand = "trulic.extractDecision";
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
        new() { Commands = new Container<string>(ExtractDecisionCommand, MoveCommand, ExtractTypeCommand, ExtractFunctionCommand, ConvertToPreconditionCommand) };

    /// <summary>The edit a refactoring command makes, with its label, or the message of a refusal.</summary>
    internal sealed record CommandPlan(string Label, WorkspaceEdit? Edit, string? Error)
    {
        public static CommandPlan Refused(string error) => new("", null, error);
    }

    public override async Task<MediatR.Unit> Handle(
        ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        if (Plan(_workspace, _capabilities.FileCreateSupported, request) is not { } plan)
            return MediatR.Unit.Value;
        if (plan.Error is { } error)
        {
            _server.Window.LogError(error);
            return MediatR.Unit.Value;
        }
        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams { Label = plan.Label, Edit = plan.Edit! }, cancellationToken)
            .ConfigureAwait(false);
        return MediatR.Unit.Value;
    }

    /// <summary>The edit of <paramref name="request"/>, or null when the command makes none. The edits of each document
    /// name the version they were planned against, so a client whose document has moved on refuses them.</summary>
    internal static CommandPlan? Plan(TrulicWorkspace workspace, bool fileCreateSupported, ExecuteCommandParams request)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(request);
        var args = request.Arguments;
        // A referenced project's module is read-only (ADR-0050). A list pattern on a JArray reads its object-key
        // indexer, which refuses the index it passes, so the first argument is read by its integer index.
        if (args is { Count: > 0 } && args[0]?.ToString() is { } target && workspace.IsReadOnly(target))
            return null;
        return request.Command switch
        {
            ExtractDecisionCommand => PlanDecision(workspace, args),
            MoveCommand => PlanMove(workspace, fileCreateSupported, args),
            ExtractTypeCommand => PlanExtractType(workspace, args),
            ExtractFunctionCommand => PlanExtractFunction(workspace, args),
            ConvertToPreconditionCommand => PlanConvertToPrecondition(workspace, args),
            _ => null,
        };
    }

    private static int IntAt(Newtonsoft.Json.Linq.JArray args, int index) => args[index]?.ToObject<int>() ?? 0;

    private static string StringAt(Newtonsoft.Json.Linq.JArray args, int index) => args[index]?.ToString() ?? "";

    private static CommandPlan? PlanConvertToPrecondition(TrulicWorkspace workspace, Newtonsoft.Json.Linq.JArray? args)
    {
        if (args is null || args.Count < 2)
            return null;

        var uri = StringAt(args, 0);
        var (guardLine, _) = LspPositionConverter.ToTrulic(IntAt(args, 1), 0);

        // The text, the rewrites and the version come from one snapshot.
        if (workspace.Snapshot(uri) is not { Source: not null } snapshot)
            return null;

        var source = snapshot.Content;
        var options = workspace.ProjectConfig?.Formatting ?? Trulic.Compiler.Formatting.FormattingOptions.Default;
        var rewrites = snapshot.PreconditionRewrites.Where(rewrite => rewrite.Guard.Location.Line == guardLine).ToList();
        var plan = Trulic.Compiler.Analysis.IfRejectRewriter.PlanEdits(source, rewrites, options);

        if (plan.Edits is null)
        {
            var reason = plan.Diagnostics.Count > 0 ? plan.Diagnostics[0].Message : "rewrite failed";
            return CommandPlan.Refused($"Convert to precondition check: {reason}");
        }

        if (!plan.Changed)
            return null;

        var lines = snapshot.Tree.Lines;
        var textEdits = plan.Edits.Select(e => plan.WholeDocument
            ? new TextEdit { Range = WholeDocumentRange(source), NewText = e.NewText }
            : LspTextEdits.From(lines, e)).ToArray();

        return new CommandPlan("Convert to precondition check", new WorkspaceEdit
        {
            DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(uri),
                    Version = snapshot.Version,
                },
                Edits = new TextEditContainer(textEdits),
            })),
        }, null);
    }

    internal static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range WholeDocumentRange(string source) =>
        LspTextEdits.RangeOf(new Trulic.Compiler.Syntax.Tree.LineMap(source), new Trulic.Compiler.Syntax.Tree.SourceSpan(0, source.Length));

    private static CommandPlan? PlanDecision(TrulicWorkspace workspace, Newtonsoft.Json.Linq.JArray? args)
    {
        if (args is not { Count: 5 })
            return null;
        var (line, column) = LspPositionConverter.ToTrulic(IntAt(args, 1), IntAt(args, 2));
        var outcome = Refactoring.DecisionEdits.Extract(workspace, StringAt(args, 0), line, column,
            args[3]?.ToObject<int?>(), StringAt(args, 4));
        return ExtractPlan(outcome, "Extract to decision record");
    }

    private static CommandPlan? PlanExtractType(TrulicWorkspace workspace, Newtonsoft.Json.Linq.JArray? args)
    {
        if (args is null || args.Count < 4)
            return null;

        var uri = StringAt(args, 0);
        var (line, col) = LspPositionConverter.ToTrulic(IntAt(args, 1), IntAt(args, 2));
        var newName = StringAt(args, 3);

        var outcome = Refactoring.ExtractEngine.ExtractType(workspace, uri, line, col, newName);
        return ExtractPlan(outcome, $"Extract type {newName}");
    }

    private static CommandPlan? PlanExtractFunction(TrulicWorkspace workspace, Newtonsoft.Json.Linq.JArray? args)
    {
        if (args is null || args.Count < 6)
            return null;

        var uri = StringAt(args, 0);
        var (startLine, startCol) = LspPositionConverter.ToTrulic(IntAt(args, 1), IntAt(args, 2));
        var (endLine, endCol) = LspPositionConverter.ToTrulic(IntAt(args, 3), IntAt(args, 4));
        var newName = StringAt(args, 5);

        var outcome = Refactoring.ExtractEngine.ExtractFunction(
            workspace, uri, startLine, startCol, endLine, endCol, newName);
        return ExtractPlan(outcome, $"Extract function {newName}");
    }

    private static CommandPlan? ExtractPlan(Refactoring.ExtractOutcome outcome, string label)
    {
        if (outcome.Refusal is { } refusal)
            return CommandPlan.Refused($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return null;

        return new CommandPlan(label, new WorkspaceEdit
        {
            DocumentChanges = new Container<WorkspaceEditDocumentChange>(BuildDocumentChanges(outcome.Edits)),
        }, null);
    }

    /// <summary>One versioned document edit for each document of <paramref name="rangeEdits"/>. A document's edits were
    /// planned against one version, which each of them names, so the edit names that version and not the document's
    /// version now.</summary>
    internal static List<WorkspaceEditDocumentChange> BuildDocumentChanges(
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
                    Version = uriGroup.First().Version,
                },
                Edits = new TextEditContainer(edits),
            }));
        }
        return documentChanges;
    }

    private static CommandPlan? PlanMove(TrulicWorkspace workspace, bool fileCreateSupported, Newtonsoft.Json.Linq.JArray? args)
    {
        if (args is null || args.Count < 4)
            return null;

        var sourceUri = StringAt(args, 0);
        var lspLine = IntAt(args, 1);
        var lspCharacter = IntAt(args, 2);
        var targetModule = StringAt(args, 3);
        var newModuleUri = args.Count > 4 ? args[4]?.ToString() : null;

        if (newModuleUri is not null && !fileCreateSupported)
        {
            return CommandPlan.Refused(
                $"[{Trulic.Compiler.Diagnostics.DiagnosticCodes.RefactorRequiresFileOperations}] " +
                "Cannot move to a new module: the client does not support workspace file operations.");
        }

        var (line, col) = LspPositionConverter.ToTrulic(lspLine, lspCharacter);
        var outcome = Refactoring.MoveEngine.Move(
            workspace, sourceUri, line, col, targetModule, newModuleUri);

        if (outcome.Refusal is { } refusal)
            return CommandPlan.Refused($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return null;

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

        return new CommandPlan($"Move to {targetModule}", new WorkspaceEdit
        {
            DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
        }, null);
    }
}
