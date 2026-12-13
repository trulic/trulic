using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Formatting;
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
        var module = _workspace.GetDocumentModule(uri);
        // A referenced project's module is read-only (ADR-0050): it offers no fix and no refactor.
        if (module is null || _workspace.IsReadOnly(uri))
            return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer());

        var actions = new List<CommandOrCodeAction>();

        var (startLine, _) = LspPositionConverter.ToTrulic(
            (int)request.Range.Start.Line, (int)request.Range.Start.Character);

        // Extract Type: the range starts on a function check clause
        var hasCheckHere = module.Declarations.OfType<FunctionDecl>()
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
        var insideFunctionBody = module.Declarations.OfType<FunctionDecl>()
            .Any(f => f.Body is not null && startLine >= f.Body.Location.Line);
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

        actions.AddRange(AddVerifyRowActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(TakeFactActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(LandingActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(ForallBindingActions(uri, request.Context?.Diagnostics));
        actions.AddRange(MissingImportActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RejectionActions(uri, request.Context?.Diagnostics));
        actions.AddRange(ValueNameActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RowLabelActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(DeadOutcomeActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(SuggestedRowActions(uri, module, request.Context?.Diagnostics));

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
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
            yield break;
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
                        || named.Path is not [var label])
                        continue;
                    var spelling = capabilities.FirstOrDefault(
                        candidate => string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase));
                    if (spelling is null)
                        continue;
                    yield return ReplaceLabel(uri, diagnostic, named.Location, label.Length, spelling,
                        $"Use capability label `{spelling}`");
                    yield break;
                }
                continue;
            }

            var typedActions = _workspace.ReadHir(uri, module =>
            {
                var result = new List<CommandOrCodeAction>();
                foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                {
                    var rows = function.Verify.SelectMany(block => block.Rows)
                        .Concat(function.Forall.SelectMany(block => block.Rows));
                    foreach (var bound in rows)
                    {
                        var row = bound.Written;
                        var first = row.Inputs.FirstOrDefault(input =>
                            input is not FieldAssignment
                            && input.Location.Line == line
                            && input.Location.Column == column);
                        if (first is null)
                            continue;
                        var edits = VerifyRowLabelFixPlan.Suffix(row, first, input => bound.SlotOf(input)?.Name)
                            .Select(edit => new TextEdit
                            {
                                Range = At(edit.Location),
                                NewText = edit.Label + ": ",
                            }).ToList();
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

    private static IEnumerable<(FieldAssignment Input, IReadOnlyList<string> Capabilities)> CapabilityInputs(
        ModuleDecl module)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var input in row.Inputs.OfType<FieldAssignment>())
                    yield return (input, function.Capabilities);
        }
        foreach (var transitions in module.Declarations.Select(declaration => declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        }).Where(block => block is not null))
        {
            foreach (var row in transitions!.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var input in row.TransitionHead()?.Arguments.OfType<FieldAssignment>() ?? [])
                    yield return (input, transitions.Capabilities);
        }
    }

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

    private static CommandOrCodeAction ReplaceLabel(
        string uri, LspDiagnostic diagnostic, SourceLocation location, int length, string text, string title)
    {
        var start = new Position(location.Line - 1, location.Column - 1);
        return QuickFix(uri, title, [diagnostic], [new TextEdit
        {
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(start, new Position(start.Line, start.Character + length)),
            NewText = text,
        }], isPreferred: true);
    }

    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range At(SourceLocation location) =>
        new(location.Line - 1, location.Column - 1, location.Line - 1, location.Column - 1);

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
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        foreach (var group in wanted)
        {
            var import = group.Key;
            var insertions = MissingImportRewriter.Plan(source, [import]);
            if (insertions.Count == 0) continue;
            var joinsAList = !insertions[0].Text.Contains("import ", StringComparison.Ordinal);
            yield return QuickFix(uri,
                joinsAList ? $"Add `{import.Name}` to the import of `{import.Module}`" : $"Add `import {import.Module} {{ {import.Name} }}`",
                group.Select(d => d.Diagnostic),
                insertions.Select(insertion =>
                {
                    var (line, character) = LspPositionConverter.ToLsp(insertion.Line, insertion.Column);
                    return new TextEdit
                    {
                        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, character, line, character),
                        NewText = insertion.Text,
                    };
                }).ToList(),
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
            var (line, character) = LspPositionConverter.ToLsp(plan.InsertAt.Line, plan.InsertAt.Column);
            yield return QuickFix(uri,
                plan.Names.Count == 1 ? $"Add '{plan.Names[0]}' to the forall bindings" : "Add missing parameters to the forall bindings",
                matching,
                [new TextEdit { Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, character, line, character), NewText = plan.Text }],
                isPreferred: true);
        }
    }

    private IEnumerable<CommandOrCodeAction> TakeFactActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var lines = source.Split('\n');
        var blocks = module.Declarations
            .Select(d => d switch { UnionDecl u => u.Transitions, ShapeDecl sh => sh.Transitions, EntityDecl e => e.Transitions, _ => null })
            .OfType<TransitionsBlock>()
            .ToList();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.NonExhaustiveProjection) continue;
            if (System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"does not handle fact '([^']+)' of '") is not { Success: true } named)
                continue;
            var variant = named.Groups[1].Value;
            var found = blocks
                .SelectMany(block => block.Handles.Select(group => (Block: block, Group: group)))
                .FirstOrDefault(x => x.Group.Union.Location.Line - 1 == diagnostic.Range.Start.Line
                    && x.Group.Union.Location.Column - 1 == diagnostic.Range.Start.Character);
            if (found.Group is not { End: { } end } group || found.Block.Entries.Any(e => e.Name == variant))
                continue;
            var closingLine = end.Line - 1;
            if (closingLine < 0 || closingLine >= lines.Length || lines[closingLine].Trim().TrimEnd('\r') != "}")
                continue;
            var indent = group.Facts.Count > 0
                ? new string(' ', group.Facts[^1].Location.Column - 1)
                : lines[closingLine][..(lines[closingLine].Length - lines[closingLine].TrimStart().Length)] + "  ";
            var text = $"{variant}: _ => unchanged";
            var typeCase = _workspace.GetSymbolTable(uri)?.ResolveType(group.Union.Name)?.Declaration is UnionDecl union
                && !union.Variants.Any(v => v.Name == variant)
                && TransitionFacts.MembersOf(union).Contains(variant);
            var member = typeCase ? $"`{variant}` of `{group.Union.Name}`" : $"`{group.Union.Name}.{variant}`";
            yield return QuickFix(uri, $"Take {member} in every state it is not taken: `{text}`", [diagnostic],
                [new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(closingLine, 0, closingLine, 0),
                    NewText = indent + text + Formatter.DetectNewline(source),
                }]);
        }
    }

    private IEnumerable<CommandOrCodeAction> LandingActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnprovenLanding) continue;
            if (LandingQuickFixes.Read(diagnostic.Message) is not { } reading) continue;
            var line = diagnostic.Range.Start.Line + 1;
            var column = diagnostic.Range.Start.Character + 1;
            var function = module.Declarations.OfType<FunctionDecl>()
                .FirstOrDefault(f => f.Body is not null && HoldsNodeAt(f.Body, line, column));
            var declarable = diagnostic.Message.Contains("declare the rejection", StringComparison.Ordinal);
            var fixes = new List<LandingQuickFixes.Fix>();
            if (function is not null && declarable
                && LandingQuickFixes.DeclareRejection(source, _workspace.GetTokens(uri), function, reading) is { } declared)
                fixes.Add(declared);
            if (LandingQuickFixes.WrapInMatch(source, module, line, column, reading) is { } wrapped)
                fixes.Add(wrapped);
            foreach (var fix in fixes)
                yield return QuickFix(uri, fix.Title, [diagnostic], fix.Edits.Select(edit => new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        edit.StartLine, edit.StartCharacter, edit.EndLine, edit.EndCharacter),
                    NewText = edit.Text,
                }).ToList());
        }
    }

    internal IEnumerable<CommandOrCodeAction> RejectionActions(string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _workspace.GetDocumentVersion(uri) is not { } version) yield break;
        var candidates = diagnostics.Where(d => d.Code?.String is DiagnosticCodes.DeadContractMember
            or DiagnosticCodes.UnknownVariantPattern).ToList();
        if (candidates.Count == 0 || _workspace.GetDocumentContent(uri) is not { } source) yield break;
        var lexed = Lexer.Tokenize(source);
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
            yield return VersionedQuickFix(uri, version, fix.Title, current, RejectionEdits(fix, lexed, Formatter.DetectNewline(source)));
        }
    }

    internal static IEnumerable<TextEdit> RejectionEdits(SourceFix fix, LexResult lexed, string newline)
    {
        foreach (var change in fix.RemoveTrailingComma ? fix.Changes : KeepRejectsWithItsFirstKind(fix.Changes, lexed, newline))
        {
            if (!fix.RemoveTrailingComma)
            {
                foreach (var edit in PreserveClauseComments(change, lexed))
                    yield return AsTextEdit(edit);
                continue;
            }

            yield return AsTextEdit(change);
            if (lexed.Tokens.FirstOrDefault(token => token.Kind != TokenKind.Newline
                && (token.Line, token.Column).CompareTo((change.End.Line, change.End.Column)) >= 0)
                is { Kind: TokenKind.Comma } comma)
                yield return AsTextEdit(new SourceChange(new SourceLocation(comma.Line, comma.Column),
                    new SourceLocation(comma.EndLine, comma.EndColumn), ""));
        }
    }

    internal static IReadOnlyList<SourceChange> KeepRejectsWithItsFirstKind(
        IReadOnlyList<SourceChange> changes, LexResult lexed, string newline)
    {
        if (changes is not [var leading, ..] || leading.Replacement.Length != 0 || leading.Start.Line == leading.End.Line)
            return changes;
        var start = (leading.Start.Line, leading.Start.Column);
        var end = (leading.End.Line, leading.End.Column);
        if (lexed.Tokens.TakeWhile(token => (token.Line, token.Column).CompareTo(start) < 0)
            .LastOrDefault(token => token.Kind != TokenKind.Newline) is not { Kind: TokenKind.Rejects } keyword
            || !lexed.Trivia.Any(trivia => trivia.Kind != TriviaKind.BlankLine
                && (trivia.Line, trivia.Column).CompareTo(start) >= 0 && (trivia.Line, trivia.Column).CompareTo(end) < 0))
            return changes;

        // A line break after `rejects` cannot precede its first kind.
        var updated = changes.ToList();
        var inlineWithSignature = lexed.Tokens.Any(token => token.Line == keyword.Line && token.Column < keyword.Column);
        updated[0] = leading with
        {
            Start = new SourceLocation(keyword.Line, keyword.Column),
            Replacement = inlineWithSignature ? newline + new string(' ', leading.End.Column - 1) : "",
        };
        if (updated.Count > 1 && updated[1].Start == leading.End)
            updated[1] = updated[1] with { Replacement = "rejects " + updated[1].Replacement };
        else
            updated.Insert(1, new SourceChange(leading.End, leading.End, "rejects "));
        return updated;
    }

    internal static IEnumerable<SourceChange> PreserveClauseComments(SourceChange change, LexResult lexed)
    {
        var start = (change.Start.Line, change.Start.Column);
        var end = (change.End.Line, change.End.Column);
        var comments = lexed.Trivia.Where(trivia => trivia.Kind != TriviaKind.BlankLine
                && (trivia.Line, trivia.Column).CompareTo(start) >= 0
                && (trivia.Line, trivia.Column).CompareTo(end) < 0)
            .Select(trivia => (trivia.Line, trivia.Column)).ToList();
        if (comments.Count == 0)
        {
            yield return change;
            yield break;
        }

        var runs = lexed.Tokens.Where(token => token.Kind != TokenKind.Newline
                && (token.Line, token.Column).CompareTo(start) >= 0 && (token.EndLine, token.EndColumn).CompareTo(end) <= 0)
            .GroupBy(token => comments.Count(comment => comment.CompareTo((token.Line, token.Column)) < 0));
        var replacement = change.Replacement;
        foreach (var run in runs)
        {
            var first = run.First();
            var last = run.Last();
            var cut = (last.EndLine, last.EndColumn);
            var beforeComment = run.Key < comments.Count && comments[run.Key].Line == cut.EndLine;
            if (beforeComment)
                cut = comments[run.Key];
            else if (run.Key == comments.Count && change.End.Line == cut.EndLine)
                cut = end;
            yield return new SourceChange(new SourceLocation(first.Line, first.Column),
                new SourceLocation(cut.Item1, cut.Item2),
                beforeComment && replacement.Length > 0 && !char.IsWhiteSpace(replacement[^1]) ? replacement + " " : replacement);
            replacement = "";
        }
    }

    private static TextEdit AsTextEdit(SourceChange change) => new()
    {
        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            change.Start.Line - 1, change.Start.Column - 1, change.End.Line - 1, change.End.Column - 1),
        NewText = change.Replacement,
    };

    private static bool HoldsNodeAt(AstNode root, int line, int column)
    {
        if (root.Location.Line == line && root.Location.Column == column)
            return true;
        foreach (var child in Trulic.Compiler.Analysis.AstWalk.Children(root))
            if (HoldsNodeAt(child, line, column))
                return true;
        return false;
    }

    private Func<string, ulong?> CurrentDeadOutcomeHashes(string uri)
    {
        var hashes = new Lazy<Func<string, ulong?>>(() =>
        {
            var component = ImportGraphPartitioner.Partition(TrulicLanguageServer.CollectWorkspaceModules(_workspace))
                .FirstOrDefault(c => c.Members.Any(m => string.Equals(m.FilePath, uri, StringComparison.Ordinal)));
            return component is null
                ? static _ => null
                : Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHashes([.. component.Members.Select(m => m.Module)]);
        });
        return target => hashes.Value(target);
    }

    private IEnumerable<CommandOrCodeAction> DeadOutcomeActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _coordinator() is not { } coordinator
            || !Trulic.Verification.DeadOutcomeRemoval.Removes(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var currentHash = CurrentDeadOutcomeHashes(uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnreachableOutcome) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (coordinator.DeadOutcomeFindingAt(uri, line, column, diagnostic.Message) is not var (report, finding))
                continue;
            var named = module.Declarations.OfType<FunctionDecl>()
                .Where(f => string.Equals(f.Name, finding.Function.Name, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            var function = named.Count == 1 ? named[0] : null;
            if (function is null || Trulic.Verification.DeadOutcomeRule.Fingerprint(function) != report.FunctionFingerprint)
                continue;
            if (currentHash(report.TargetFunction) != report.LogicHash)
                continue;
            var current = finding with { Function = function };
            if (Trulic.Verification.DeadOutcomeRemoval.Plan(source, current) is not { } removal) continue;
            var output = Trulic.Verification.DeadOutcomeRemoval.Apply(source, removal);
            var others = TrulicLanguageServer.CollectWorkspaceModules(_workspace)
                .Select(m => m.Module)
                .Where(m => !ReferenceEquals(m, module))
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
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || !Trulic.Verification.RowSuggestion.Inserts(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var version = _workspace.GetDocumentVersion(uri);
        var currentHash = CurrentDeadOutcomeHashes(uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UntakenOutcome) continue;
            if (Handlers.DiagnosticsPublisher.SuggestedRowOf(diagnostic) is not var (name, row, hash)
                || hash is null
                || currentHash(name.StartsWith("check:", StringComparison.Ordinal)
                    ? Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, name[6..])
                    : $"{module.Name}.{name}") != hash)
                continue;
            if (PlanSuggestedRowEdit(source, module, name, row, _workspace.ProjectConfig?.Formatting) is not { } textEdit)
                continue;
            yield return VersionedQuickFix(uri, version,
                $"Add verify row `{row}` to {Trulic.Compiler.Analysis.CheckOwners.DeclarationTarget(name)}",
                diagnostic, [textEdit], isPreferred: true);
            yield break;
        }
    }

    internal static TextEdit? PlanSuggestedRowEdit(string source, ModuleDecl module, string name, string row,
        Trulic.Compiler.Formatting.FormattingOptions? formatting)
    {
        if (Trulic.Verification.RowSuggestion.PlanOne(source, module, name, [row], formatting)
            is not var (planned, insertion, formatted))
            return null;
        if (!formatted)
        {
            var (line, character) = LspPositionConverter.ToLsp(insertion.At.Line, insertion.At.Column);
            return new TextEdit
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, character, line, character),
                // Plan writes the source's own line break.
                NewText = insertion.Text,
            };
        }

        static AstNode Owner(ModuleDecl m, string n) => m.Declarations.Single(declaration => declaration switch {
            FunctionDecl function => function.Name == n,
            TypeAliasDecl alias => "check:" + alias.Name == n,
            _ => false,
        });
        static IReadOnlyList<VerifyBlock> Blocks(AstNode owner) => owner switch {
            FunctionDecl function => function.VerifyBlocks,
            TypeAliasDecl alias => alias.VerifyBlocks,
            _ => [],
        };
        var originalOwner = Owner(module, name);
        var originalBlock = Blocks(originalOwner) is { Count: > 0 } blocks ? blocks[0] : null;
        var updated = Trulic.Verification.RowSuggestion.Apply(planned, insertion);
        var parsed = Trulic.Compiler.Syntax.TrulicParser.TryParse(updated).Module!;
        var updatedBlock = Blocks(Owner(parsed, name))[0];
        // The block's text as the plan wrote it: its line breaks, also those in a comment, stay as they are.
        var blockText = updated[Trulic.Verification.RowSuggestion.OffsetOf(updated, updatedBlock.Location)
            ..Trulic.Verification.RowSuggestion.OffsetOf(updated, updatedBlock.End!)];
        var newline = Trulic.Verification.RowSuggestion.NewlineOf(source);
        var start = originalBlock?.Location
            ?? (originalOwner is FunctionDecl function ? function.Body!.Location : ((TypeAliasDecl)originalOwner).Checks[^1].End!);
        var end = originalBlock?.End ?? start;
        return new TextEdit
        {
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                start.Line - 1, start.Column - 1, end.Line - 1, end.Column - 1),
            // A new block holds only the rows: its text, from a formatted copy of the file, takes the file's
            // line break.
            NewText = originalBlock is not null
                ? blockText
                : (originalOwner is TypeAliasDecl ? newline : "") + blockText.ReplaceLineEndings(newline) + newline,
        };
    }

    private IEnumerable<CommandOrCodeAction> AddVerifyRowActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var placed = MutationStatus.Survivors(_workspace, uri);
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
            var function = match.SubjectKind == MutationSubjectKind.Function
                ? module.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(module.Name + "." + f.Name, match.Target, StringComparison.Ordinal))
                : null;
            var alias = match.SubjectKind == MutationSubjectKind.TypeAlias
                ? module.Declarations.OfType<TypeAliasDecl>()
                    .FirstOrDefault(a => string.Equals(module.Name + "." + a.Name, match.Target, StringComparison.Ordinal))
                : null;
            if (function is null && alias is null) continue;
            TextEdit textEdit;
            string ownerName;
            if (function is not null)
            {
                if (VerifyRowInsertion.For(source, _workspace.GetTokens(uri), function, row) is not { } edit) continue;
                textEdit = new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        edit.StartLine, edit.StartCharacter, edit.EndLine, edit.EndCharacter),
                    NewText = edit.Text,
                };
                ownerName = function.Name;
            }
            else
            {
                ownerName = alias!.Name;
                if (PlanSuggestedRowEdit(source, module, "check:" + ownerName, row,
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
