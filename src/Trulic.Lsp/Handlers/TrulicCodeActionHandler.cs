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
        var parsed = _workspace.GetDocumentSource(uri);
        // A referenced project's module is read-only (ADR-0050): it offers no fix and no refactor.
        if (parsed is null || _workspace.IsReadOnly(uri) || ModuleSyntax.Of(parsed.Tree) is not { } module)
            return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer());

        var actions = new List<CommandOrCodeAction>();

        var (startLine, _) = LspPositionConverter.ToTrulic(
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

        // Extract Function: a non-empty selection inside a function body
        var hasSelection = request.Range.Start != request.Range.End;
        var insideFunctionBody = module.Declarations.OfType<FunctionDeclarationSyntax>()
            .Any(f => f.Body is { } body && startLine >= body.Location.Line);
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

        if (_workspace.PreconditionsOf(uri) is { } analyzed
            && analyzed.Rewrites.Any(rewrite => rewrite.Guard.Location.Line == startLine))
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

        actions.AddRange(AddVerifyRowActions(uri, parsed, request.Context?.Diagnostics));
        actions.AddRange(TakeFactActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(LandingActions(uri, parsed, request.Context?.Diagnostics));
        actions.AddRange(ForallBindingActions(uri, request.Context?.Diagnostics));
        actions.AddRange(MissingImportActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RejectionActions(uri, request.Context?.Diagnostics));
        actions.AddRange(ValueNameActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RowLabelActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(DeadOutcomeActions(uri, parsed, request.Context?.Diagnostics));
        actions.AddRange(SuggestedRowActions(uri, parsed, request.Context?.Diagnostics));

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

    private IEnumerable<CommandOrCodeAction> RowLabelActions(
        string uri, ModuleSyntax module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _workspace.GetDocumentContent(uri) is not { } source)
            yield break;
        SyntaxTree? tree = null;
        foreach (var diagnostic in diagnostics)
        {
            var code = diagnostic.Code?.String;
            if (code is not (DiagnosticCodes.CapabilityLabelCaseMismatch
                or DiagnosticCodes.SameTypedRowInputsShouldBeLabelled))
                continue;
            var line = (int)diagnostic.Range.Start.Line + 1;
            var column = (int)diagnostic.Range.Start.Character + 1;
            if (code == DiagnosticCodes.CapabilityLabelCaseMismatch)
            {
                foreach (var (named, capabilities) in CapabilityInputs(module))
                {
                    if (named.Location.Line != line || named.Location.Column != column
                        || named.PathTokens is not [var written])
                        continue;
                    var spelling = capabilities.FirstOrDefault(
                        candidate => string.Equals(candidate, written.Value, StringComparison.OrdinalIgnoreCase));
                    tree ??= TreeOf(uri, source);
                    if (spelling is null)
                        continue;
                    yield return QuickFix(uri, $"Use capability label `{spelling}`", [diagnostic],
                        [LspTextEdits.From(tree.Lines, SyntaxEdits.Replace(written, spelling))], isPreferred: true);
                    yield break;
                }
                continue;
            }

            tree ??= TreeOf(uri, source);
            var labelled = tree;
            var typedActions = _workspace.ReadHir(uri, module =>
            {
                var result = new List<CommandOrCodeAction>();
                foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                {
                    var rows = function.Verify.SelectMany(block => block.Rows)
                        .Concat(function.Forall.SelectMany(block => block.Rows));
                    foreach (var bound in rows)
                    {
                        var edits = VerifyRowLabelFixPlan.Suffix(bound, new SourceLocation(line, column))
                            .Select(edit => (edit.Label, Input: labelled.FindToken(edit.Location)))
                            .Where(edit => edit.Input is not null)
                            .Select(edit => LspTextEdits.From(labelled.Lines, TextChange.Insert(edit.Input!.Span.Start, edit.Label + ": ")))
                            .ToList();
                        if (edits.Count == 0)
                            continue;
                        result.Add(new CommandOrCodeAction(new CodeAction
                        {
                            Title = "Label this verify-row input and its suffix",
                            Kind = CodeActionKind.QuickFix,
                            IsPreferred = true,
                            Diagnostics = new Container<LspDiagnostic>(diagnostic),
                            Edit = new WorkspaceEdit
                            {
                                Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                                {
                                    [DocumentUri.From(uri)] = edits,
                                },
                            },
                        }));
                        return result;
                    }
                }
                return result;
            });
            if (typedActions is null)
                continue;
            foreach (var action in typedActions)
                yield return action;
            if (typedActions.Count > 0)
                yield break;
        }
    }

    private static IEnumerable<(FieldAssignmentSyntax Input, IReadOnlyList<string> Capabilities)> CapabilityInputs(
        ModuleSyntax module)
    {
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var input in row.Inputs.OfType<FieldAssignmentSyntax>())
                    yield return (input, function.Capabilities);
        }
        foreach (var transitions in TransitionBlocks(module))
        {
            foreach (var row in transitions.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions)))
            {
                // A transition row's call: its head names the transition.
                if (row.Inputs is not [CallExpressionSyntax { Target: NameExpressionSyntax } call, ..])
                    continue;
                foreach (var input in call.Arguments.OfType<FieldAssignmentSyntax>())
                    yield return (input, transitions.Capabilities);
            }
        }
    }

    private static IEnumerable<TransitionsBlockSyntax> TransitionBlocks(ModuleSyntax module) =>
        module.Declarations.Select(declaration => declaration switch
        {
            RecordDeclarationSyntax record => record.Transitions,
            UnionDeclarationSyntax union => union.Transitions,
            _ => null,
        }).OfType<TransitionsBlockSyntax>();

    private static CommandOrCodeAction QuickFix(
        string uri, string title, IEnumerable<LspDiagnostic> diagnostics, IEnumerable<TextEdit> edits, bool isPreferred = false) =>
        new(new CodeAction
        {
            Title = title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = isPreferred,
            Diagnostics = new Container<LspDiagnostic>(diagnostics),
            Edit = new WorkspaceEdit
            {
                Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>> { [DocumentUri.From(uri)] = edits },
            },
        });

    private static CommandOrCodeAction VersionedQuickFix(
        string uri, int? version, string title, LspDiagnostic diagnostic, IEnumerable<TextEdit> edits, bool isPreferred = false) =>
        new(new CodeAction
        {
            Title = title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = isPreferred,
            Diagnostics = new Container<LspDiagnostic>(diagnostic),
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = DocumentUri.From(uri), Version = version },
                    Edits = new TextEditContainer(edits),
                })),
            },
        });

    private IEnumerable<CommandOrCodeAction> MissingImportActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var wanted = diagnostics
            .Select(d => (Diagnostic: d, Import: Handlers.DiagnosticsPublisher.MissingImportOf(d)))
            .Where(d => d.Import is not null)
            .GroupBy(d => d.Import!)
            .ToList();
        if (wanted.Count == 0) yield break;
        // Each import is planned on the tree of the document version.
        if (_workspace.GetDocumentSource(uri) is not { } parsed) yield break;
        var (module, tree) = (parsed.Module, parsed.Tree);
        foreach (var group in wanted)
        {
            var import = group.Key;
            var insertions = MissingImportRewriter.Plan(tree, module, [import]);
            if (insertions.Count == 0) continue;
            var joinsAList = !insertions[0].NewText.Contains("import ", StringComparison.Ordinal);
            yield return QuickFix(uri,
                joinsAList ? $"Add `{import.Name}` to the import of `{import.Module}`" : $"Add `import {import.Module} {{ {import.Name} }}`",
                group.Select(d => d.Diagnostic),
                insertions.Select(insertion => LspTextEdits.From(tree.Lines, insertion)).ToList(),
                isPreferred: true);
        }
    }

    private IEnumerable<CommandOrCodeAction> ForallBindingActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        if (!diagnostics.Any(d => d.Code?.String == DiagnosticCodes.ForallParameterNotBound)) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var plans = ForallBindingRewriter.Plans(source, _workspace.GetAllModules()).Plans;
        LineMap? lines = null;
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
            yield return QuickFix(uri,
                plan.Names.Count == 1 ? $"Add '{plan.Names[0]}' to the forall bindings" : "Add missing parameters to the forall bindings",
                matching,
                [LspTextEdits.From(lines ??= new LineMap(source), plan.Change)],
                isPreferred: true);
        }
    }

    private IEnumerable<CommandOrCodeAction> TakeFactActions(
        string uri, ModuleSyntax module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        SyntaxTree? tree = null;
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
            tree ??= TreeOf(uri, source);
            // The group's `}` stands alone on its line, and the new fact goes on the line before it.
            var groupNode = found.Group.Node;
            if (groupNode.LastToken() is not { Kind: TokenKind.RBrace } close
                || !SyntaxEdits.StartsLine(close) || !SyntaxEdits.EndsLine(close))
                continue;
            var lastFact = groupNode.ChildNodes(SyntaxKind.Fact).LastOrDefault();
            var indent = lastFact is not null ? SyntaxEdits.Indentation(lastFact) : SyntaxEdits.Indentation(close) + "  ";
            var text = $"{variant}: _ => unchanged";
            var typeCase = TransitionFacts.IsTypeCase(_workspace.GetSymbolTable(uri)?.ResolveType(unionName), variant);
            var member = typeCase ? $"`{variant}` of `{unionName}`" : $"`{unionName}.{variant}`";
            yield return QuickFix(uri, $"Take {member} in every state it is not taken: `{text}`", [diagnostic],
                [LspTextEdits.From(tree.Lines, SyntaxEdits.InsertLineBefore(close, text, indent)!.Value)]);
        }
    }

    private IEnumerable<CommandOrCodeAction> LandingActions(
        string uri, SourceModule module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        SyntaxTree? tree = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnprovenLanding) continue;
            if (LandingQuickFixes.Read(diagnostic.Message) is not { } reading) continue;
            var line = diagnostic.Range.Start.Line + 1;
            var column = diagnostic.Range.Start.Character + 1;
            tree ??= TreeOf(uri, source);
            var function = ModuleSyntax.Of(tree)?.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(f => f.Body is { } body && HoldsNodeAt(body.Node, line, column));
            var declarable = diagnostic.Message.Contains("declare the rejection", StringComparison.Ordinal);
            var fixes = new List<LandingQuickFixes.Fix>();
            if (function is not null && declarable
                && LandingQuickFixes.DeclareRejection(tree, function, reading) is { } declared)
                fixes.Add(declared);
            if (LandingQuickFixes.WrapInMatch(tree, module, (int)line, (int)column, reading) is { } wrapped)
                fixes.Add(wrapped);
            foreach (var fix in fixes)
                yield return QuickFix(uri, fix.Title, [diagnostic],
                    fix.Edits.Select(edit => LspTextEdits.From(tree.Lines, edit)).ToList());
        }
    }

    internal IEnumerable<CommandOrCodeAction> RejectionActions(string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _workspace.GetDocumentVersion(uri) is not { } version) yield break;
        var candidates = diagnostics.Where(d => d.Code?.String is DiagnosticCodes.DeadContractMember
            or DiagnosticCodes.UnknownVariantPattern).ToList();
        if (candidates.Count == 0 || _workspace.GetDocumentContent(uri) is not { } source) yield break;
        var tree = TreeOf(uri, source);
        var offered = new HashSet<SourceFix>();
        foreach (var diagnostic in _workspace.GetDiagnostics(uri))
        {
            if (diagnostic.Fix is not { } fix || offered.Contains(fix)) continue;
            var current = candidates.FirstOrDefault(d => d.Code?.String == diagnostic.Code
                && d.Message == diagnostic.Message && d.Range.Start.Line == diagnostic.Location.Line - 1
                && d.Range.Start.Character == diagnostic.Location.Column - 1);
            if (current is null) continue;

            if (_workspace.GetDocumentVersion(uri) != version) yield break;
            offered.Add(fix);
            yield return VersionedQuickFix(uri, version, fix.Title, current,
                RejectionEdits(fix, tree).Select(edit => LspTextEdits.From(tree.Lines, edit)).ToList());
        }
    }

    internal static IEnumerable<TextChange> RejectionEdits(SourceFix fix, SyntaxTree tree)
    {
        var changes = fix.Changes.Select(change =>
        {
            var start = tree.GetOffset(change.Start);
            return new TextChange(new SourceSpan(start, tree.GetOffset(change.End) - start), change.Replacement);
        }).ToList();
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

    /// <summary>The tree of <paramref name="source"/>: the workspace's tree of the document version while the
    /// document still holds that text, so the requests on one version share one tree.</summary>
    private SyntaxTree TreeOf(string uri, string source) =>
        _workspace.GetSyntaxTree(uri, source) ?? SyntaxTree.Parse(source);

    /// <summary>Whether a construct inside <paramref name="root"/> starts at the position, as the Ast starts it.</summary>
    private static bool HoldsNodeAt(SyntaxNode root, int line, int column) =>
        root.DescendantNodesAndSelf().Any(node =>
            SyntaxView.Of(node) is { Location: var start } && start.Line == line && start.Column == column);

    private Func<string, ulong?> CurrentDeadOutcomeHashes(string uri)
    {
        var hashes = new Lazy<Func<string, ulong?>>(() =>
        {
            var component = ImportGraphPartitioner.Partition(TrulicLanguageServer.CollectWorkspaceModules(_workspace))
                .FirstOrDefault(c => c.Members.Any(m => string.Equals(m.FilePath, uri, StringComparison.Ordinal)));
            return component is null
                ? static _ => null
                // IncrementalDriver still hashes the Ast (phase 3 of #1651).
                : Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHashes([.. component.Members.Select(m => m.Module.Module)]);
        });
        return target => hashes.Value(target);
    }

    private IEnumerable<CommandOrCodeAction> DeadOutcomeActions(
        string uri, SourceModule parsed, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _coordinator() is not { } coordinator
            || !Trulic.Verification.DeadOutcomeRemoval.Removes(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var currentHash = CurrentDeadOutcomeHashes(uri);
        SyntaxTree? tree = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnreachableOutcome) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (coordinator.DeadOutcomeFindingAt(uri, line, column, diagnostic.Message) is not var (report, finding))
                continue;
            var named = ModuleSyntax.Of(parsed.Tree)!.Declarations.OfType<FunctionDeclarationSyntax>()
                .Where(f => string.Equals(f.Name, finding.Owner.Name, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            // CheckOwner and the dead-outcome rule still read the Ast (phase 3 of #1651).
            var function = named.Count == 1 && AstBridge.Declaration<Trulic.Compiler.Ast.FunctionDecl>(parsed.Module, named[0]) is { } written
                ? Trulic.Compiler.Analysis.CheckOwner.OfFunction(parsed.Name, written)
                : null;
            if (function is null || Trulic.Verification.DeadOutcomeRule.Fingerprint(function) != report.FunctionFingerprint)
                continue;
            if (currentHash(report.TargetFunction) != report.LogicHash)
                continue;
            var current = finding with { Owner = function };
            tree ??= TreeOf(uri, source);
            if (Trulic.Verification.DeadOutcomeRemoval.Plan(tree, current) is not { } removal) continue;
            var output = Trulic.Verification.DeadOutcomeRemoval.Apply(source, removal);
            var others = TrulicLanguageServer.CollectWorkspaceModules(_workspace)
                .Where(m => !ReferenceEquals(m.Module, parsed))
                .Select(m => m.Module.Module)
                .ToList();
            if (!Trulic.Verification.DeadOutcomeRemoval.KeepsAnalysis(source, output, others, _workspace.ProjectConfig))
                continue;
            var (startLine, startCharacter) = LspPositionConverter.ToLsp(removal.Start.Line, removal.Start.Column);
            var (endLine, endCharacter) = LspPositionConverter.ToLsp(removal.End.Line, removal.End.Column);
            var what = System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"^[^:]+: (.+?) is unreachable");
            var title = what.Success ? $"Remove {what.Groups[1].Value}" : "Remove the dead outcome";
            yield return QuickFix(uri, title, [diagnostic], [new TextEdit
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
            var changes = fix.Outcome.Edits!
                .GroupBy(e => e.Uri)
                .ToDictionary(
                    group => DocumentUri.From(group.Key),
                    group => (IEnumerable<TextEdit>)group.Select(e =>
                    {
                        var (startLine, startChar) = LspPositionConverter.ToLsp(e.Line, e.Column);
                        return new TextEdit
                        {
                            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                startLine, startChar, startLine, startChar + e.Length),
                            NewText = e.NewText,
                        };
                    }).ToList());
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = fix.Title,
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit { Changes = changes },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> SuggestedRowActions(
        string uri, SourceModule module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || !Trulic.Verification.RowSuggestion.Inserts(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var version = _workspace.GetDocumentVersion(uri);
        var currentHash = CurrentDeadOutcomeHashes(uri);
        SyntaxTree? tree = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UntakenOutcome) continue;
            if (Handlers.DiagnosticsPublisher.SuggestedRowOf(diagnostic) is not var (name, row, hash)
                || hash is null
                || currentHash(name.StartsWith("check:", StringComparison.Ordinal)
                    ? Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, name[6..])
                    : $"{module.Name}.{name}") != hash)
                continue;
            tree ??= TreeOf(uri, source);
            if (PlanSuggestedRowEdit(tree, module.Module, name, row, _workspace.ProjectConfig?.Formatting) is not { } textEdit)
                continue;
            yield return VersionedQuickFix(uri, version,
                $"Add verify row `{row}` to {Trulic.Compiler.Analysis.CheckOwners.DeclarationTarget(name)}",
                diagnostic, [textEdit], isPreferred: true);
            yield break;
        }
    }

    /// <summary>The edit that adds <paramref name="row"/> to <paramref name="name"/>, planned on
    /// <paramref name="tree"/>, the parsed text of the document that <paramref name="module"/> comes
    /// from. <see cref="Trulic.Verification.RowSuggestion"/> still reads the Ast (phase 3 of #1651).</summary>
    internal static TextEdit? PlanSuggestedRowEdit(SyntaxTree tree, Trulic.Compiler.Ast.ModuleDecl module, string name, string row,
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
        SourceSpan? replaced = originalBlock is not null
            ? BlockSpan(originalBlock)
            : originalOwner is FunctionDeclarationSyntax function
                ? function.Body is { } body ? new SourceSpan(body.Node.Span.Start, 0) : null
                : ((TypeAliasDeclarationSyntax)originalOwner).Checks is [.., var check] ? new SourceSpan(check.Node.Span.End, 0) : null;
        if (replaced is not { } span)
            return null;
        // A new block holds only the rows: its text, from a formatted copy of the file, takes the file's line break.
        return LspTextEdits.From(tree.Lines, new TextChange(span, originalBlock is not null
            ? blockText
            : (originalOwner is TypeAliasDeclarationSyntax ? newline : "") + blockText.ReplaceLineEndings(newline) + newline));
    }

    private IEnumerable<CommandOrCodeAction> AddVerifyRowActions(
        string uri, SourceModule parsed, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var placed = MutationStatus.Survivors(_workspace, uri);
        SyntaxTree? tree = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.IndistinguishableMutationVariant) continue;
            var match = placed.FirstOrDefault(p =>
                p.Survivor.Row is not null
                && p.Diagnostic.Location.Line - 1 == diagnostic.Range.Start.Line
                && p.Diagnostic.Location.Column - 1 == diagnostic.Range.Start.Character
                && string.Equals(p.Diagnostic.Message, diagnostic.Message, StringComparison.Ordinal));
            if (match is null) continue;
            var row = match.Survivor.Row!;
            tree ??= TreeOf(uri, source);
            var module = ModuleSyntax.Of(tree)!;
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
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = $"Add verify row `{row}` to {ownerName}",
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] =
                        [
                            textEdit,
                        ],
                    },
                },
            });
        }
    }
}
