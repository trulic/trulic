using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Verification.Fixes;
using Trulic.Verification.Mutation;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp;

internal sealed class TrulicCodeActionHandler : CodeActionHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;

    public TrulicCodeActionHandler(TrulicWorkspace workspace, Func<LiveVerificationCoordinator?>? coordinator = null)
    {
        _workspace = workspace;
        _coordinator = coordinator ?? (static () => null);
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CodeActionRegistrationOptions CreateRegistrationOptions(
        CodeActionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            CodeActionKinds = new Container<CodeActionKind>(
                CodeActionKind.RefactorExtract, CodeActionKind.Refactor, CodeActionKind.QuickFix),
            ResolveProvider = false,
        };

    public override Task<CommandOrCodeActionContainer?> Handle(
        CodeActionParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        // Every action reads this one snapshot, so each finds, plans and converts ranges on one version.
        var sent = _workspace.LatestVersion(uri);
        var snapshot = _workspace.Snapshot(uri);
        // A referenced project's module is read-only (ADR-0050): it offers no fix and no refactor. A client applies an
        // action's edit without checking its version, so an action waits until the analysis reads the client's text.
        if (snapshot is not { Source: { } parsed, IsReadOnly: false, Module: { } module }
            || sent is not null && snapshot.Version is not null && sent != snapshot.Version)
            return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer());

        var actions = new List<CommandOrCodeAction>();

        var (startLine, startColumn) = LspPositionConverter.ToTrulic(
            (int)request.Range.Start.Line, (int)request.Range.Start.Character);

        if (DecisionEdits.InlineAt(snapshot, startLine, startColumn) is not null)
        {
            const string title = "Extract to decision record";
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = title,
                Kind = CodeActionKind.RefactorExtract,
                Command = new Command
                {
                    Title = title,
                    Name = "trulic.extractDecision.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                        snapshot.Version, DecisionEdits.NextNumber(snapshot),
                    },
                },
            }));
        }

        // Extract Type: the range starts on a function check clause
        var hasCheckHere = module.Declarations.OfType<FunctionDeclarationSyntax>()
            .Any(f => f.Checks.Any(c => c.Location.Line == startLine));
        if (hasCheckHere)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Extract type alias from check",
                Kind = CodeActionKind.RefactorExtract,
                Command = new Command
                {
                    Title = "Extract type alias from check",
                    Name = "trulic.extractType.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                    },
                },
            }));
        }

        // Extract Function: a non-empty selection that starts in the statements of a function body, the span
        // that ExtractEngine.ExtractFunction accepts.
        var hasSelection = request.Range.Start != request.Range.End;
        var selectionStart = RefactorPositions.Offset(snapshot.Tree, startLine, startColumn);
        var insideFunctionBody = module.Declarations.OfType<FunctionDeclarationSyntax>()
            .Any(f => f.StatementsSpan is { } statements && selectionStart >= statements.Start && selectionStart < statements.End);
        if (hasSelection && insideFunctionBody)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Extract function from selection",
                Kind = CodeActionKind.RefactorExtract,
                Command = new Command
                {
                    Title = "Extract function from selection",
                    Name = "trulic.extractFunction.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri,
                        (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                        (int)request.Range.End.Line, (int)request.Range.End.Character,
                    },
                },
            }));
        }

        if (snapshot.PreconditionRewrites.Any(rewrite => rewrite.Guard.Location.Line == startLine))
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Convert to precondition check",
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<LspDiagnostic>(),
                Command = new Command
                {
                    Title = "Convert to precondition check",
                    Name = TrulicRefactorCommandHandler.ConvertToPreconditionCommand,
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line,
                    },
                },
            }));
        }

        var diagnostics = request.Context?.Diagnostics;
        actions.AddRange(FixActions(snapshot, diagnostics));
        actions.AddRange(ExplorationActions(snapshot, request.Range.Start));
        actions.AddRange(BoundaryRowActions(snapshot, parsed.Name, request.Range.Start));
        if (Handlers.ActiveCall.PositionalLabels(snapshot, new Trulic.Compiler.Syntax.SourceLocation(startLine, startColumn)) is var (callee, labels))
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = $"Name the arguments of `{callee}`",
                Kind = CodeActionKind.RefactorRewrite,
                Edit = new WorkspaceEdit
                {
                    DocumentChanges = new Container<WorkspaceEditDocumentChange>(DocumentEdit(snapshot.Uri, snapshot.Version,
                        labels.Select(label => LspTextEdits.From(snapshot.Tree.Lines, TextChange.Insert(label.Offset, label.Label + ": "))))),
                },
            }));

        // Move: the range starts on a top-level declaration
        var onDeclaration = module.Declarations.Any(d => d.Location.Line == startLine);
        if (onDeclaration)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Move declaration to another module",
                Kind = CodeActionKind.Refactor,
                Command = new Command
                {
                    Title = "Move declaration to another module",
                    Name = "trulic.move.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                    },
                },
            }));
        }

        return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer(actions));
    }

    public override Task<CodeAction> Handle(CodeAction request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private IEnumerable<CommandOrCodeAction> ExplorationActions(DocumentSnapshot snapshot, Position at)
    {
        if (snapshot.Module is not { } syntax) yield break;
        var offset = snapshot.Tree.GetOffset(new SourceLocation(at.Line + 1, at.Character + 1));
        var function = syntax.Declarations.OfType<FunctionDeclarationSyntax>()
            .FirstOrDefault(f => f.Node.Span.Start <= offset && offset <= f.Node.Span.End);
        if (function is null || ExplorationStatus.Build(_workspace, snapshot.Uri) is not { } build
            || _workspace.LatestVersion(snapshot.Uri) != snapshot.Version) yield break;
        foreach (var draft in build.Report.Drafts.Where(d => d.Target == build.Module + "." + function.Name))
        {
            if (VerifyRowInsertion.For(snapshot.Tree, function, draft.Row, "exploration") is not { } edit) continue;
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = $"Add draft `{draft.Row}` for {draft.Gaps.Length} new gap(s), then state the result",
                Kind = CodeActionKind.RefactorRewrite,
                Edit = new WorkspaceEdit
                {
                    DocumentChanges = new Container<WorkspaceEditDocumentChange>(
                        DocumentEdit(snapshot.Uri, snapshot.Version, [LspTextEdits.From(snapshot.Tree.Lines, edit)])),
                },
            });
        }
    }

    /// <summary>Rows at a threshold a parameter is compared with, and one grid step to each side
    /// (<see cref="BoundaryRows"/>). A function whose evidence a protected value decides gets none, since a row there
    /// would state the value.</summary>
    private IEnumerable<CommandOrCodeAction> BoundaryRowActions(DocumentSnapshot snapshot, string moduleName, Position at)
    {
        if (snapshot.Hir is not { } module || snapshot.Module is not { } syntax)
            yield break;
        var offset = snapshot.Tree.GetOffset(new Trulic.Compiler.Syntax.SourceLocation(at.Line + 1, at.Character + 1));
        if (module.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => f.Syntax.Span.Start <= offset && offset <= f.Syntax.Span.End)
                is not { } function
            || BoundaryRows.At(module, function, offset) is not { } plan
            || syntax.Declarations.OfType<FunctionDeclarationSyntax>().FirstOrDefault(f => f.Node == function.Syntax) is not { } declaration
            || new Trulic.Compiler.Docs.DocDiagnosticRedaction(_workspace.GetAnalyzedScope(moduleName)).ProtectsEvidenceAt(moduleName, function.Location, generated: true)
            || VerifyRowInsertion.For(snapshot.Tree, declaration, plan.Rows, "boundary") is not { } edit)
            yield break;
        yield return new CommandOrCodeAction(new CodeAction
        {
            Title = $"Add rows for `{plan.Parameter}` at {string.Join(", ", plan.Values)} around `{plan.Threshold}`, then state their results",
            Kind = CodeActionKind.RefactorRewrite,
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(
                    DocumentEdit(snapshot.Uri, snapshot.Version, [LspTextEdits.From(snapshot.Tree.Lines, edit)])),
            },
        });
    }

    /// <summary>The edits of one document, for the version they were planned against.</summary>
    private static WorkspaceEditDocumentChange DocumentEdit(string uri, int? version, IEnumerable<TextEdit> edits) =>
        new(new TextDocumentEdit
        {
            TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = DocumentUri.From(uri), Version = version },
            Edits = new TextEditContainer(edits),
        });

    /// <summary>The logic hash of each entry of the snapshot's import component, over the modules the snapshot holds.
    /// </summary>
    private static Func<string, ulong?> CurrentDeadOutcomeHashes(DocumentSnapshot snapshot)
    {
        var hashes = new Lazy<Func<string, ulong?>>(() =>
        {
            var component = ImportGraphPartitioner.Partition(WorkspaceModules(snapshot))
                .FirstOrDefault(c => c.Members.Any(m => string.Equals(m.FilePath, snapshot.Uri, StringComparison.Ordinal)));
            return component is null
                ? static _ => null
                // IncrementalDriver still hashes the Ast (phase 3 of #1651).
                : Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHashes([.. component.Members.Select(m => m.Module.Module)]);
        });
        return target => hashes.Value(target);
    }

    private static List<(string, SourceModule)> WorkspaceModules(DocumentSnapshot snapshot) =>
        [.. snapshot.Documents.Select(d => (d.Uri, d.Source))];

    internal IEnumerable<CommandOrCodeAction> FixActions(string uri, Container<LspDiagnostic>? diagnostics) =>
        _workspace.Snapshot(uri) is { } snapshot ? FixActions(snapshot, diagnostics) : [];

    /// <summary>The fixes of <see cref="DiagnosticFixes"/> for the diagnostics the client sent, one action for each
    /// fix. The edits carry the version they were planned on, so a client whose document has moved on refuses them
    /// instead of applying them at the wrong place.</summary>
    private IEnumerable<CommandOrCodeAction> FixActions(DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || snapshot.Source is not { } source) return [];
        var modules = snapshot.Scope.Any(m => m.Uri == snapshot.Uri) ? snapshot.Scope : snapshot.Documents;
        var own = modules.ToList().FindIndex(m => m.Uri == snapshot.Uri);
        if (own < 0) return [];
        var currentHash = CurrentDeadOutcomeHashes(snapshot);
        var survivors = new Lazy<IReadOnlyList<MutationStatus.Placed>>(() => MutationStatus.Survivors(_workspace, snapshot.Uri));
        var scope = new FixScope(
            [.. modules.Select((m, i) => i == own ? new FixModule(source, snapshot.Hir, snapshot.Diagnostics) : new FixModule(m.Source, m.Bound, []))],
            _workspace.ConfigFor(snapshot.Uri))
        {
            DeadOutcomeOf = diagnostic => DeadOutcome(snapshot, source, diagnostic, currentHash),
        };
        // Two diagnostics that one edit answers share its action.
        var offered = new List<(DiagnosticFix Fix, List<LspDiagnostic> Diagnostics)>();
        foreach (var sent in diagnostics)
        {
            if (Reported(snapshot, source, sent, currentHash, survivors) is not { } diagnostic) continue;
            foreach (var fix in DiagnosticFixes.For(scope, own, diagnostic))
            {
                // The client's text of another document must be the text the analysis read.
                if (fix.Edits.Any(edit => edit.Module != own
                        && snapshot.Documents.FirstOrDefault(d => d.Uri == modules[edit.Module].Uri)?.Source.Text != modules[edit.Module].Source.Text))
                    continue;
                if (offered.FirstOrDefault(o => o.Fix.Equals(fix)).Diagnostics is { } same)
                    same.Add(sent);
                else
                    offered.Add((fix, [sent]));
            }
        }
        return offered.Select(o => new CommandOrCodeAction(new CodeAction
        {
            Title = o.Fix.Title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = o.Fix.Preferred,
            Diagnostics = new Container<LspDiagnostic>(o.Diagnostics),
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(o.Fix.Edits.GroupBy(edit => edit.Module).Select(group =>
                {
                    var (uri, version, lines) = group.Key == own
                        ? (snapshot.Uri, snapshot.Version, snapshot.Tree.Lines)
                        : (modules[group.Key].Uri, modules[group.Key].Version, modules[group.Key].Source.Tree.Lines);
                    return DocumentEdit(uri, version, group.Select(edit => LspTextEdits.From(lines, edit.Change)));
                })),
            },
        }));
    }

    /// <summary>The compiler's form of a diagnostic the client sent: the one the snapshot's analysis reports, or for a
    /// finding of the live verification or of the mutation analysis, one read from what the client sent. A row is
    /// suggested only while the code it was found on is current.</summary>
    private static Diagnostic? Reported(
        DocumentSnapshot snapshot, SourceModule source, LspDiagnostic sent, Func<string, ulong?> currentHash,
        Lazy<IReadOnlyList<MutationStatus.Placed>> survivors)
    {
        if (sent.Code?.String is not { } code) return null;
        var (line, column) = LspPositionConverter.ToTrulic((int)sent.Range.Start.Line, (int)sent.Range.Start.Character);
        if (snapshot.Diagnostics.FirstOrDefault(d => d.Code == code && d.Location.Line == line && d.Location.Column == column
                && (d.Message == sent.Message || Handlers.DiagnosticsPublisher.PublishedMessage(d) == sent.Message)) is { } known)
            // A source fix is offered only for a document whose version the client gave.
            return snapshot.Version is null ? known with { Fix = null } : known;
        var row = code switch
        {
            DiagnosticCodes.UntakenOutcome when Handlers.DiagnosticsPublisher.SuggestedRowOf(sent) is var (name, suggested, hash)
                && hash is not null
                && currentHash(name.StartsWith("check:", StringComparison.Ordinal)
                    ? CheckOwners.CheckTarget(source.Name, name[6..])
                    : $"{source.Name}.{name}") == hash => new SuggestedVerifyRow(name, suggested),
            DiagnosticCodes.IndistinguishableMutationVariant => survivors.Value.FirstOrDefault(p =>
                p.Survivor.Row is not null && p.Diagnostic.Location.Line == line && p.Diagnostic.Location.Column == column
                && p.Diagnostic.Message == sent.Message) is { } placed
                    ? MutationSuggestion.For(placed.Target, placed.SubjectKind, placed.Survivor.Row!)
                    : null,
            _ => null,
        };
        return new Diagnostic(code, sent.Message, DiagnosticSeverity.Error, new SourceLocation(line, column))
        {
            MissingImport = Handlers.DiagnosticsPublisher.MissingImportOf(sent),
            SuggestedRow = row,
        };
    }

    /// <summary>The finding of the live verification that <paramref name="diagnostic"/> shows, or null when the code of
    /// its function has changed since.</summary>
    private Trulic.Verification.DeadOutcomeRule.Finding? DeadOutcome(
        DocumentSnapshot snapshot, SourceModule source, Diagnostic diagnostic, Func<string, ulong?> currentHash)
    {
        if (_coordinator()?.DeadOutcomeFindingAt(snapshot.Uri, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message)
            is not var (report, finding))
            return null;
        var named = snapshot.Module!.Declarations.OfType<FunctionDeclarationSyntax>()
            .Where(f => string.Equals(f.Name, finding.Owner.Name, StringComparison.Ordinal))
            .Take(2)
            .ToList();
        var bound = named.Count == 1
            ? (snapshot.Hir ?? HirBinder.Bind([source.Module])[0])
                .DeclarationsOf<BoundFunctionDecl>()
                .FirstOrDefault(f => f.Location == named[0].Location)
            : null;
        return bound is not null && Trulic.Verification.DeadOutcomeRule.Fingerprint(bound) == report.FunctionFingerprint
            && currentHash(report.TargetFunction) == report.LogicHash
                ? finding
                : null;
    }
}
