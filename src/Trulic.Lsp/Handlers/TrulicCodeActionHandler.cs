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
        actions.AddRange(AddVerifyRowActions(snapshot, parsed, diagnostics));
        actions.AddRange(TakeFactActions(snapshot, module, diagnostics));
        actions.AddRange(LandingActions(snapshot, parsed, diagnostics));
        actions.AddRange(ForallBindingActions(snapshot, diagnostics));
        actions.AddRange(MissingImportActions(snapshot, parsed, diagnostics));
        actions.AddRange(SourceFixActions(snapshot, diagnostics));
        actions.AddRange(ValueNameActions(uri, diagnostics));
        actions.AddRange(RowLabelActions(snapshot, diagnostics));
        actions.AddRange(DeadOutcomeActions(snapshot, parsed, diagnostics));
        actions.AddRange(SuggestedRowActions(snapshot, parsed, diagnostics));
        actions.AddRange(MissingCaseActions(snapshot, diagnostics));
        actions.AddRange(BlankRowActions(snapshot, diagnostics));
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

    private static IEnumerable<CommandOrCodeAction> RowLabelActions(
        DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
            yield break;
        var tree = snapshot.Tree;
        foreach (var diagnostic in diagnostics)
        {
            var code = diagnostic.Code?.String;
            if (code != DiagnosticCodes.SameTypedRowInputsShouldBeLabelled)
                continue;
            var line = (int)diagnostic.Range.Start.Line + 1;
            var column = (int)diagnostic.Range.Start.Character + 1;
            if (snapshot.Hir is not { } typed)
                continue;
            var typedActions = Labelled(typed);
            foreach (var action in typedActions)
                yield return action;
            if (typedActions.Count > 0)
                yield break;

            List<CommandOrCodeAction> Labelled(BoundModule module)
            {
                var result = new List<CommandOrCodeAction>();
                foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                {
                    var rows = function.Verify.SelectMany(block => block.Rows)
                        .Concat(function.Forall.SelectMany(block => block.Rows));
                    foreach (var bound in rows)
                    {
                        var edits = VerifyRowLabelFixPlan.Suffix(bound, new SourceLocation(line, column))
                            .Select(edit => (edit.Label, Input: tree.FindToken(edit.Location)))
                            .Where(edit => edit.Input is not null)
                            .Select(edit => LspTextEdits.From(tree.Lines, TextChange.Insert(edit.Input!.Span.Start, edit.Label + ": ")))
                            .ToList();
                        if (edits.Count == 0)
                            continue;
                        result.Add(QuickFix(snapshot, "Label this verify-row input and its suffix", [diagnostic], edits,
                            isPreferred: true));
                        return result;
                    }
                }
                return result;
            }
        }
    }

    /// <summary>Adds the cases a <c>match</c> does not cover after its last arm, in the order the union declares
    /// them, each with the blank for its result. The arms already written, and their guards, stay as they are.</summary>
    private static IEnumerable<CommandOrCodeAction> MissingCaseActions(
        DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || snapshot.Hir is not { } module)
            yield break;
        var analysis = module.Analysis;
        var lineBreak = snapshot.Tree.Lines.LineBreak;
        foreach (var group in diagnostics.Where(d => d.Code?.String == DiagnosticCodes.NonExhaustiveVariantMatch)
                     .GroupBy(d => (d.Range.Start.Line, d.Range.Start.Character)))
        {
            var (line, column) = LspPositionConverter.ToTrulic(group.Key.Line, group.Key.Character);
            var match = module.AllNodes().OfType<BoundMatch>().FirstOrDefault(candidate =>
                SyntaxView.Of(candidate.Syntax) is MatchExpressionSyntax { Location: var at } && at.Line == line && at.Column == column);
            if (match is null || SyntaxView.Of(match.Syntax) is not MatchExpressionSyntax written
                || HirBinder.Unwrap(match.Subject).Type is not { } subject
                || analysis.VariantDomainOf(subject, analysis.VariantInjectionScope()) is not { } domain
                || written.Node.LastToken() is not { Kind: TokenKind.RBrace } close
                || !SyntaxEdits.StartsLine(close) || !SyntaxEdits.EndsLine(close))
                continue;
            var covered = MatchArmSubsumption.CoveredVariants(written, payloadOf: null, analysis)
                .Select(domain.CaseName).ToHashSet(StringComparer.Ordinal);
            var missing = domain.EffectiveVariants.Where(variant => !covered.Contains(variant.Name)).ToList();
            if (missing.Count == 0)
                continue;
            var indent = written.Arms.Count > 0 ? SyntaxEdits.Indentation(written.Arms[^1].Node) : SyntaxEdits.Indentation(close) + "  ";
            // ADR-0013: a case with one payload field is matched by position, and one with more names each field.
            var arms = missing.Select(variant =>
                (domain.TypeCaseOf(variant.Name) is not null ? variant.Name : domain.PayloadOf(variant.Name) switch
                {
                    { Count: 1 } => $"{variant.Name}(_)",
                    { Count: > 1 } fields => $"{variant.Name} {{ {string.Join(", ", fields.Select(field => $"{field.Name}: _"))} }}",
                    _ => variant.Name,
                }) + $" => {TrulicIdentifier.RowBlank}");
            var names = string.Join(", ", missing.Select(variant => $"`{variant.Name}`"));
            yield return QuickFix(snapshot,
                missing.Count == 1 ? $"Add the missing case {names}, then state its result" : $"Add the missing cases {names}, then state their results",
                group,
                [LspTextEdits.From(snapshot.Tree.Lines,
                    SyntaxEdits.InsertLineBefore(close, string.Join(lineBreak + indent, arms), indent)!.Value)]);
        }
    }

    /// <summary>A row for a function with no happy-path row (TRULIC3001) or no row for a rejection it raises
    /// (TRULIC3002). The row names each parameter and declared capability and leaves every value blank: the
    /// contract names the rejection, but only the author knows an input that should meet it.</summary>
    private static IEnumerable<CommandOrCodeAction> BlankRowActions(DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || snapshot.Module is not { } module)
            yield break;
        foreach (var diagnostic in diagnostics)
        {
            string? kind = null;
            if (diagnostic.Code?.String == DiagnosticCodes.MissingRejectionVerification)
            {
                // The message spells the kind as a row's `rejects` names it.
                if (MissingRejection.Match(diagnostic.Message) is not { Success: true } found)
                    continue;
                kind = found.Groups[1].Value;
            }
            else if (diagnostic.Code?.String != DiagnosticCodes.MissingHappyPathVerification)
                continue;
            var (line, column) = LspPositionConverter.ToTrulic(diagnostic.Range.Start.Line, diagnostic.Range.Start.Character);
            if (module.Declarations.OfType<FunctionDeclarationSyntax>()
                    .FirstOrDefault(f => f.Location.Line == line && f.Location.Column == column) is not { Name: { } name } function
                || function.Params.Any(p => p.Name is null))
                continue;
            var blank = TrulicIdentifier.RowBlank;
            var inputs = function.Params.Select(p => p.Name!).Concat(function.Capabilities).Select(label => $"{label}: {blank}");
            var row = $"({string.Join(", ", inputs)}) " + (kind is null ? $"== {blank}" : $"rejects {kind}");
            if (VerifyRowInsertion.For(snapshot.Tree, function, row, name) is not { } edit)
                continue;
            var title = (function.VerifyBlocks.Count == 0 ? $"Add a verify block to {name} with the row `{row}`" : $"Add verify row `{row}` to {name}")
                + (kind is null ? ", then state its inputs and result" : ", then state its inputs");
            yield return QuickFix(snapshot, title, [diagnostic], [LspTextEdits.From(snapshot.Tree.Lines, edit)]);
        }
    }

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

    private static readonly System.Text.RegularExpressions.Regex MissingRejection =
        new("^Rejection '([^']+)' is used in function '[^']+' but has no verification$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static IEnumerable<TransitionsBlockSyntax> TransitionBlocks(ModuleSyntax module) =>
        module.Declarations.Select(declaration => declaration switch
        {
            RecordDeclarationSyntax record => record.Transitions,
            UnionDeclarationSyntax union => union.Transitions,
            _ => null,
        }).OfType<TransitionsBlockSyntax>();

    /// <summary>A quick fix whose edits were planned on <paramref name="snapshot"/>. The edits carry the snapshot's
    /// version, so a client whose document has moved on refuses them instead of applying them at the wrong place.
    /// </summary>
    private static CommandOrCodeAction QuickFix(
        DocumentSnapshot snapshot, string title, IEnumerable<LspDiagnostic> diagnostics, IEnumerable<TextEdit> edits,
        bool isPreferred = false) =>
        new(new CodeAction
        {
            Title = title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = isPreferred,
            Diagnostics = new Container<LspDiagnostic>(diagnostics),
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(DocumentEdit(snapshot.Uri, snapshot.Version, edits)),
            },
        });

    /// <summary>The edits of one document, for the version they were planned against.</summary>
    private static WorkspaceEditDocumentChange DocumentEdit(string uri, int? version, IEnumerable<TextEdit> edits) =>
        new(new TextDocumentEdit
        {
            TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = DocumentUri.From(uri), Version = version },
            Edits = new TextEditContainer(edits),
        });

    private static IEnumerable<CommandOrCodeAction> MissingImportActions(
        DocumentSnapshot snapshot, SourceModule parsed, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var wanted = diagnostics
            .Select(d => (Diagnostic: d, Import: Handlers.DiagnosticsPublisher.MissingImportOf(d)))
            .Where(d => d.Import is not null)
            .GroupBy(d => d.Import!)
            .ToList();
        if (wanted.Count == 0) yield break;
        var (module, tree) = (parsed.Module, snapshot.Tree);
        foreach (var group in wanted)
        {
            var import = group.Key;
            var insertions = MissingImportRewriter.Plan(tree, module, [import]);
            if (insertions.Count == 0) continue;
            var joinsAList = !insertions[0].NewText.Contains("import ", StringComparison.Ordinal);
            yield return QuickFix(snapshot,
                joinsAList ? $"Add `{import.Name}` to the import of `{import.Module}`" : $"Add `import {import.Module} {{ {import.Name} }}`",
                group.Select(d => d.Diagnostic),
                insertions.Select(insertion => LspTextEdits.From(tree.Lines, insertion)).ToList(),
                isPreferred: true);
        }
    }

    private static IEnumerable<CommandOrCodeAction> ForallBindingActions(
        DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        if (!diagnostics.Any(d => d.Code?.String == DiagnosticCodes.ForallParameterNotBound)) yield break;
        var source = snapshot.Content;
        var plans = ForallBindingRewriter.Plans(source, [.. snapshot.Documents.Select(d => d.Source.Module)]).Plans;
        foreach (var plan in plans)
        {
            var matching = diagnostics.Where(d =>
            {
                if (d.Code?.String != DiagnosticCodes.ForallParameterNotBound) return false;
                var at = LspPositionConverter.ToTrulic(
                    (int)d.Range.Start.Line, (int)d.Range.Start.Character);
                return plan.ReadLocations.Contains(new SourceLocation(at.Line, at.Column));
            }).ToList();
            if (matching.Count == 0) continue;
            yield return QuickFix(snapshot,
                plan.Names.Count == 1 ? $"Add '{plan.Names[0]}' to the forall bindings" : "Add missing parameters to the forall bindings",
                matching,
                [LspTextEdits.From(snapshot.Tree.Lines, plan.Change)],
                isPreferred: true);
        }
    }

    private static IEnumerable<CommandOrCodeAction> TakeFactActions(
        DocumentSnapshot snapshot, ModuleSyntax module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var tree = snapshot.Tree;
        var blocks = TransitionBlocks(module).ToList();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.NonExhaustiveProjection) continue;
            if (System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"does not handle fact '([^']+)' of '") is not { Success: true } named)
                continue;
            var variant = named.Groups[1].Value;
            var found = blocks
                .SelectMany(block => block.Handles.Select(group => (Block: block, Group: group)))
                .FirstOrDefault(x => x.Group.Union is { } union
                    && union.Location.Line - 1 == diagnostic.Range.Start.Line
                    && union.Location.Column - 1 == diagnostic.Range.Start.Character);
            if (found.Group?.Union?.Name is not { } unionName || found.Block.Entries.Any(e => e.Name == variant))
                continue;
            // The group's `}` stands alone on its line, and the new fact goes on the line before it.
            var groupNode = found.Group.Node;
            if (groupNode.LastToken() is not { Kind: TokenKind.RBrace } close
                || !SyntaxEdits.StartsLine(close) || !SyntaxEdits.EndsLine(close))
                continue;
            var lastFact = groupNode.ChildNodes(SyntaxKind.Fact).LastOrDefault();
            var indent = lastFact is not null ? SyntaxEdits.Indentation(lastFact) : SyntaxEdits.Indentation(close) + "  ";
            var text = $"{variant}: _ => unchanged";
            var typeCase = TransitionFacts.IsTypeCase(snapshot.SymbolTable?.ResolveType(unionName), variant);
            var member = typeCase ? $"`{variant}` of `{unionName}`" : $"`{unionName}.{variant}`";
            yield return QuickFix(snapshot, $"Take {member} in every state it is not taken: `{text}`", [diagnostic],
                [LspTextEdits.From(tree.Lines, SyntaxEdits.InsertLineBefore(close, text, indent)!.Value)]);
        }
    }

    private static IEnumerable<CommandOrCodeAction> LandingActions(
        DocumentSnapshot snapshot, SourceModule module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var tree = snapshot.Tree;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnprovenLanding) continue;
            if (LandingQuickFixes.Read(diagnostic.Message) is not { } reading) continue;
            var line = diagnostic.Range.Start.Line + 1;
            var column = diagnostic.Range.Start.Character + 1;
            var function = snapshot.Module?.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(f => f.Body is { } body && body.Statements.Any(statement => HoldsNodeAt(statement.Node, line, column)));
            var declarable = diagnostic.Message.Contains("declare the rejection", StringComparison.Ordinal);
            var fixes = new List<LandingQuickFixes.Fix>();
            if (function is not null && declarable
                && LandingQuickFixes.DeclareRejection(tree, function, reading) is { } declared)
                fixes.Add(declared);
            if (LandingQuickFixes.WrapInMatch(tree, module, (int)line, (int)column, reading, snapshot.Hir) is { } wrapped)
                fixes.Add(wrapped);
            foreach (var fix in fixes)
                yield return QuickFix(snapshot, fix.Title, [diagnostic],
                    fix.Edits.Select(edit => LspTextEdits.From(tree.Lines, edit)).ToList());
        }
    }

    internal IEnumerable<CommandOrCodeAction> SourceFixActions(string uri, Container<LspDiagnostic>? diagnostics) =>
        _workspace.Snapshot(uri) is { } snapshot ? SourceFixActions(snapshot, diagnostics) : [];

    /// <summary>The fix that a compiler diagnostic carries. A rejection fix also keeps the commas and comments of its
    /// clause. A fix is the preferred action unless it is a rejection fix or an opt-in fix.</summary>
    private static IEnumerable<CommandOrCodeAction> SourceFixActions(DocumentSnapshot snapshot, Container<LspDiagnostic>? diagnostics)
    {
        // A fix is offered only for a document whose version the client gave.
        if (diagnostics is null || snapshot.Version is null) yield break;
        var candidates = diagnostics.Where(d => d.Code?.String is { } code && (IsRejectionFix(code) || code
            is DiagnosticCodes.BinderSpellsCase or DiagnosticCodes.UnusedPatternBinder or DiagnosticCodes.UnusedBinding
                or DiagnosticCodes.DeclaredMethodCall or DiagnosticCodes.VariantsHolderSpelling or DiagnosticCodes.UndefinedSymbol
                or DiagnosticCodes.UndefinedType or DiagnosticCodes.VerificationBeforeBody
                or DiagnosticCodes.RowLeadingSubject or DiagnosticCodes.MissingCapabilityLabel or DiagnosticCodes.CapabilityLabelCaseMismatch
                or DiagnosticCodes.RetiredIsComparison or DiagnosticCodes.RowTagClaim or DiagnosticCodes.IgnoredEntityField
                or DiagnosticCodes.RetiredTableKeyword or DiagnosticCodes.UnusedImport)).ToList();
        if (candidates.Count == 0) yield break;
        var tree = snapshot.Tree;
        var offered = new HashSet<SourceFix>();
        // The fixes come from the analysis of the snapshot's version, so their positions are positions in its tree.
        foreach (var diagnostic in snapshot.Diagnostics)
        {
            if (diagnostic.Fix is not { } fix || offered.Contains(fix)) continue;
            var current = candidates.FirstOrDefault(d => d.Code?.String == diagnostic.Code
                && d.Message == diagnostic.Message && d.Range.Start.Line == diagnostic.Location.Line - 1
                && d.Range.Start.Character == diagnostic.Location.Column - 1);
            if (current is null) continue;

            offered.Add(fix);
            var rejection = IsRejectionFix(diagnostic.Code);
            var edits = rejection ? RejectionEdits(fix, tree) : Changes(fix, tree);
            yield return QuickFix(snapshot, fix.Title, [current],
                edits.Select(edit => LspTextEdits.From(tree.Lines, edit)).ToList(), isPreferred: !rejection && !fix.OptIn);
        }
    }

    private static bool IsRejectionFix(string code) =>
        code is DiagnosticCodes.DeadContractMember or DiagnosticCodes.UnknownVariantPattern;

    private static List<TextChange> Changes(SourceFix fix, SyntaxTree tree) =>
        fix.Changes.Select(change =>
        {
            var start = tree.GetOffset(change.Start);
            return new TextChange(new SourceSpan(start, tree.GetOffset(change.End) - start), change.Replacement);
        }).ToList();

    internal static IEnumerable<TextChange> RejectionEdits(SourceFix fix, SyntaxTree tree)
    {
        var changes = Changes(fix, tree);
        foreach (var change in fix.RemoveTrailingComma ? changes : KeepRejectsWithItsFirstKind(changes, tree))
        {
            if (!fix.RemoveTrailingComma)
            {
                foreach (var edit in PreserveClauseComments(change, tree))
                    yield return edit;
                continue;
            }

            yield return change;
            if (TokenFrom(tree, change.Span.End) is { Kind: TokenKind.Comma } comma)
                yield return SyntaxEdits.Replace(comma, "");
        }
    }

    /// <summary>The first token, other than a line break, that starts at or after <paramref name="offset"/>.</summary>
    private static SyntaxToken? TokenFrom(SyntaxTree tree, int offset)
    {
        SyntaxToken? token = tree.FindToken(offset);
        if (token.Span.Start < offset) token = token.NextToken();
        while (token is { Kind: TokenKind.Newline }) token = token.NextToken();
        return token;
    }

    /// <summary>The comments that start in <c>[start, end)</c>, in source order.</summary>
    private static List<SyntaxTrivia> CommentsIn(SyntaxTree tree, int start, int end)
    {
        var comments = new List<SyntaxTrivia>();
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Position < end; token = token.NextToken())
            comments.AddRange(token.LeadingTrivia.Concat(token.TrailingTrivia)
                .Where(trivia => trivia.IsComment && trivia.Position >= start && trivia.Position < end));
        return comments;
    }

    internal static IReadOnlyList<TextChange> KeepRejectsWithItsFirstKind(IReadOnlyList<TextChange> changes, SyntaxTree tree)
    {
        if (changes is not [var leading, ..] || leading.NewText.Length != 0
            || tree.GetLocation(leading.Span.Start).Line == tree.GetLocation(leading.Span.End).Line)
            return changes;
        SyntaxToken? keyword = tree.FindToken(leading.Span.Start);
        if (keyword.Span.Start >= leading.Span.Start) keyword = keyword.PreviousToken();
        while (keyword is { Kind: TokenKind.Newline }) keyword = keyword.PreviousToken();
        if (keyword is not { Kind: TokenKind.Rejects } || CommentsIn(tree, leading.Span.Start, leading.Span.End).Count == 0)
            return changes;

        // A line break after `rejects` cannot precede its first kind.
        var updated = changes.ToList();
        var end = leading.Span.End;
        updated[0] = new TextChange(new SourceSpan(keyword.Span.Start, end - keyword.Span.Start),
            SyntaxEdits.StartsLine(keyword) ? "" : tree.Lines.LineBreak + new string(' ', tree.GetLocation(end).Column - 1));
        if (updated.Count > 1 && updated[1].Span.Start == end)
            updated[1] = updated[1] with { NewText = "rejects " + updated[1].NewText };
        else
            updated.Insert(1, TextChange.Insert(end, "rejects "));
        return updated;
    }

    internal static IEnumerable<TextChange> PreserveClauseComments(TextChange change, SyntaxTree tree)
    {
        var start = change.Span.Start;
        var end = change.Span.End;
        var comments = CommentsIn(tree, start, end).Select(comment => comment.Position).ToList();
        if (comments.Count == 0)
        {
            yield return change;
            yield break;
        }

        var tokens = new List<SyntaxToken>();
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Span.Start < end; token = token.NextToken())
            if (token.Kind != TokenKind.Newline && token.Span.Start >= start && token.Span.End <= end)
                tokens.Add(token);
        var runs = tokens.GroupBy(token => comments.Count(comment => comment < token.Span.Start));
        var replacement = change.NewText;
        int Line(int offset) => tree.GetLocation(offset).Line;
        foreach (var run in runs)
        {
            var first = run.First();
            var cut = run.Last().Span.End;
            var beforeComment = run.Key < comments.Count && Line(comments[run.Key]) == Line(cut);
            if (beforeComment)
                cut = comments[run.Key];
            else if (run.Key == comments.Count && Line(end) == Line(cut))
                cut = end;
            yield return new TextChange(new SourceSpan(first.Span.Start, cut - first.Span.Start),
                beforeComment && replacement.Length > 0 && !char.IsWhiteSpace(replacement[^1]) ? replacement + " " : replacement);
            replacement = "";
        }
    }

    /// <summary>Whether a construct inside <paramref name="root"/> starts at the position, as the Ast starts it.</summary>
    private static bool HoldsNodeAt(SyntaxNode root, int line, int column) =>
        root.DescendantNodesAndSelf().Any(node =>
            SyntaxView.Of(node) is { Location: var start } && start.Line == line && start.Column == column);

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

    private IEnumerable<CommandOrCodeAction> DeadOutcomeActions(
        DocumentSnapshot snapshot, SourceModule parsed, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _coordinator() is not { } coordinator
            || !Trulic.Verification.DeadOutcomeRemoval.Removes(_workspace.ProjectConfig))
            yield break;
        var (uri, source, tree) = (snapshot.Uri, snapshot.Content, snapshot.Tree);
        var currentHash = CurrentDeadOutcomeHashes(snapshot);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnreachableOutcome) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (coordinator.DeadOutcomeFindingAt(uri, line, column, diagnostic.Message) is not var (report, finding))
                continue;
            var named = snapshot.Module!.Declarations.OfType<FunctionDeclarationSyntax>()
                .Where(f => string.Equals(f.Name, finding.Owner.Name, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            var bound = named.Count == 1
                ? (snapshot.Hir ?? HirBinder.Bind([parsed.Module])[0])
                    .DeclarationsOf<BoundFunctionDecl>()
                    .FirstOrDefault(f => f.Location == named[0].Location)
                : null;
            if (bound is null || Trulic.Verification.DeadOutcomeRule.Fingerprint(bound) != report.FunctionFingerprint)
                continue;
            if (currentHash(report.TargetFunction) != report.LogicHash)
                continue;
            if (Trulic.Verification.DeadOutcomeRemoval.Plan(tree, finding.Key, finding.IsTransitionOwner) is not { } removal) continue;
            var output = Trulic.Verification.DeadOutcomeRemoval.Apply(source, removal);
            var others = snapshot.Documents
                .Where(m => !ReferenceEquals(m.Source, parsed))
                .Select(m => m.Source.Module)
                .ToList();
            if (!Trulic.Verification.DeadOutcomeRemoval.KeepsAnalysis(source, output, others, _workspace.ProjectConfig))
                continue;
            var (startLine, startCharacter) = LspPositionConverter.ToLsp(removal.Start.Line, removal.Start.Column);
            var (endLine, endCharacter) = LspPositionConverter.ToLsp(removal.End.Line, removal.End.Column);
            var what = System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"^[^:]+: (.+?) is unreachable");
            var title = what.Success ? $"Remove {what.Groups[1].Value}" : "Remove the dead outcome";
            yield return QuickFix(snapshot, title, [diagnostic], [new TextEdit
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(startLine, startCharacter, endLine, endCharacter),
                NewText = removal.Text,
            }], isPreferred: true);
        }
    }

    private IEnumerable<CommandOrCodeAction> ValueNameActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.PascalCaseValueName) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (Refactoring.ValueNameFix.At(_workspace, uri, line, column) is not { } fix) continue;
            // Rename gives the version of each document it edits.
            var changes = fix.Outcome.Edits!
                .GroupBy(e => e.Uri)
                .Select(group => DocumentEdit(group.Key, fix.Outcome.DocumentVersions.GetValueOrDefault(group.Key), group.Select(e =>
                {
                    var (startLine, startChar) = LspPositionConverter.ToLsp(e.Line, e.Column);
                    return new TextEdit
                    {
                        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                            startLine, startChar, startLine, startChar + e.Length),
                        NewText = e.NewText,
                    };
                }).ToList()))
                .ToList();
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = fix.Title,
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit { DocumentChanges = new Container<WorkspaceEditDocumentChange>(changes) },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> SuggestedRowActions(
        DocumentSnapshot snapshot, SourceModule module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
            yield break;
        var tree = snapshot.Tree;
        var currentHash = CurrentDeadOutcomeHashes(snapshot);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UntakenOutcome) continue;
            if (Handlers.DiagnosticsPublisher.SuggestedRowOf(diagnostic) is not var (name, row, hash)
                || hash is null
                || currentHash(name.StartsWith("check:", StringComparison.Ordinal)
                    ? Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, name[6..])
                    : $"{module.Name}.{name}") != hash)
                continue;
            if (PlanSuggestedRowEdit(tree, module.Module, name, row, _workspace.ProjectConfig?.Formatting) is not { } textEdit)
                continue;
            yield return QuickFix(snapshot,
                $"Add verify row `{row}` to {Trulic.Compiler.Analysis.CheckOwners.DeclarationTarget(name)}, then state the result",
                [diagnostic], [textEdit], isPreferred: true);
            yield break;
        }
    }

    /// <summary>The edit that adds <paramref name="row"/> to <paramref name="name"/>, planned on
    /// <paramref name="tree"/>, the parsed text of the document that <paramref name="module"/> comes
    /// from. <see cref="Trulic.Verification.RowSuggestion"/> still reads the Ast (phase 3 of #1651).</summary>
    internal static TextEdit? PlanSuggestedRowEdit(SyntaxTree tree, Trulic.Compiler.Syntax.ParsedModule module, string name, string row,
        Trulic.Compiler.Formatting.FormattingOptions? formatting)
    {
        if (Trulic.Verification.RowSuggestion.PlanOne(tree, module, name, [row], formatting)
            is not var (planned, insertion, formatted))
            return null;
        if (!formatted)
            // Plan writes the source's own line break.
            return LspTextEdits.From(tree.Lines, insertion);

        static DeclarationSyntax Owner(SyntaxTree t, string n) => ModuleSyntax.Of(t)!.Declarations.Single(declaration => declaration switch {
            FunctionDeclarationSyntax function => function.Name == n,
            TypeAliasDeclarationSyntax alias => "check:" + alias.Name == n,
            _ => false,
        });
        static IReadOnlyList<VerifyBlockSyntax> Blocks(DeclarationSyntax owner) => owner switch {
            FunctionDeclarationSyntax function => function.VerifyBlocks,
            TypeAliasDeclarationSyntax alias => alias.VerifyBlocks,
            _ => [],
        };
        // A block's text runs from its `verify` keyword; a doc comment above it stays.
        static SourceSpan? BlockSpan(VerifyBlockSyntax block) =>
            block.Node.ChildToken(TokenKind.Verify) is { } verify
                ? new SourceSpan(verify.Span.Start, block.Node.Span.End - verify.Span.Start)
                : null;
        var originalOwner = Owner(tree, name);
        var originalBlock = Blocks(originalOwner) is { Count: > 0 } blocks ? blocks[0] : null;
        var updated = Trulic.Verification.RowSuggestion.Apply(planned, insertion);
        var (parsed, _, updatedTree) = Trulic.Compiler.Syntax.TrulicParser.TryParseWithTree(updated);
        // The block's text as the plan wrote it: its line breaks, also those in a comment, stay as they are.
        if (parsed is null || BlockSpan(Blocks(Owner(updatedTree, name))[0]) is not { } written)
            return null;
        var blockText = updated.Substring(written.Start, written.Length);
        var newline = tree.Lines.LineBreak;
        // A function without a block takes the formatted body, which ends with the new block.
        if (originalBlock is null && originalOwner is FunctionDeclarationSyntax { Body: { } body }
            && Owner(updatedTree, name) is FunctionDeclarationSyntax { Body: { } updatedBody })
            return LspTextEdits.From(tree.Lines, new TextChange(body.Node.Span,
                updated.Substring(updatedBody.Node.Span.Start, updatedBody.Node.Span.Length).ReplaceLineEndings(newline)));
        SourceSpan? replaced = originalBlock is not null
            ? BlockSpan(originalBlock)
            : originalOwner is TypeAliasDeclarationSyntax alias && alias.Checks is [.., var check] ? new SourceSpan(check.Node.Span.End, 0) : null;
        if (replaced is not { } span)
            return null;
        // A new block holds only the rows: its text, from a formatted copy of the file, takes the file's line break.
        return LspTextEdits.From(tree.Lines, new TextChange(span, originalBlock is not null
            ? blockText
            : (originalOwner is TypeAliasDeclarationSyntax ? newline : "") + blockText.ReplaceLineEndings(newline) + newline));
    }

    private IEnumerable<CommandOrCodeAction> AddVerifyRowActions(
        DocumentSnapshot snapshot, SourceModule parsed, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var tree = snapshot.Tree;
        var placed = MutationStatus.Survivors(_workspace, snapshot.Uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.IndistinguishableMutationVariant) continue;
            var match = placed.FirstOrDefault(p =>
                p.Survivor.Row is not null
                && p.Diagnostic.Location.Line - 1 == diagnostic.Range.Start.Line
                && p.Diagnostic.Location.Column - 1 == diagnostic.Range.Start.Character
                && string.Equals(p.Diagnostic.Message, diagnostic.Message, StringComparison.Ordinal));
            // The survivor's row states what the code does; the author completes its draft with the rule's result.
            if (match is null || Trulic.Compiler.Syntax.RowDraft.Of(match.Survivor.Row!) is not { } row) continue;
            var module = snapshot.Module!;
            var function = match.SubjectKind == MutationSubjectKind.Function
                ? module.Declarations.OfType<FunctionDeclarationSyntax>()
                    .FirstOrDefault(f => string.Equals(parsed.Name + "." + f.Name, match.Target, StringComparison.Ordinal))
                : null;
            var alias = match.SubjectKind == MutationSubjectKind.TypeAlias
                ? module.Declarations.OfType<TypeAliasDeclarationSyntax>()
                    .FirstOrDefault(a => string.Equals(parsed.Name + "." + a.Name, match.Target, StringComparison.Ordinal))
                : null;
            if (function is null && alias is null) continue;
            TextEdit textEdit;
            string ownerName;
            if (function is not null)
            {
                if (VerifyRowInsertion.For(tree, function, row) is not { } edit) continue;
                textEdit = LspTextEdits.From(tree.Lines, edit);
                ownerName = function.Name!;
            }
            else
            {
                ownerName = alias!.Name!;
                if (PlanSuggestedRowEdit(tree, parsed.Module, "check:" + ownerName, row,
                    _workspace.ProjectConfig?.Formatting) is not { } aliasEdit) continue;
                textEdit = aliasEdit;
            }
            yield return QuickFix(snapshot, $"Add verify row `{row}` to {ownerName}, then state the result", [diagnostic], [textEdit]);
        }
    }
}
