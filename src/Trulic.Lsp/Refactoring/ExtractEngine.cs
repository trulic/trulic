using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Refactoring;

public sealed record ExtractOutcome(
    IReadOnlyList<RangeEdit>? Edits,
    RenameRefusal? Refusal)
{
    public static ExtractOutcome Refused(RenameRefusal refusal) => new(null, refusal);

    public static ExtractOutcome NotApplicable() => new(null, null);
}

public static class ExtractEngine
{

    public static ExtractOutcome ExtractType(
        TrulicWorkspace workspace, string uri, int line, int column, string newTypeName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        // Every step reads this one snapshot, so the plan and its ranges come from one version.
        if (workspace.Snapshot(uri) is not { Source: not null, SymbolTable: { } table, Module: { } module } snapshot)
            return ExtractOutcome.NotApplicable();
        var tree = snapshot.Tree;

        // The check clause under the cursor
        var subject = FindCheckAt(module, tree, line, column);
        if (subject is null)
            return ExtractOutcome.NotApplicable();

        var (function, check, checkNode) = subject.Value;

        // Name validation and conflicts
        if (!IsValidTypeName(newTypeName))
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameInvalidName,
                $"'{newTypeName}' is not a valid type name (must start with an uppercase letter and contain only letters, digits, and underscores).",
                uri, line, column));
        }

        if (table.ResolveType(newTypeName, includeErrorTypes: true) is { } existing)
        {
            var what = existing.IsBuiltIn
                ? "a built-in type"
                : $"already declared in module '{existing.ModuleName}'";
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameConflict,
                $"Cannot extract type '{newTypeName}': '{newTypeName}' is {what}.",
                uri, line, column));
        }

        // The check must constrain exactly one parameter
        var subjectParam = SingleConstrainedParameter(function, check);
        if (subjectParam is null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                "The check clause must constrain exactly one parameter to be extractable as a type alias.",
                uri, line, column));
        }

        var baseTypeName = subjectParam.Type?.Name;

        var canonical = string.Join("\n", CheckLines(checkNode, subjectParam.Name!, comments: false));
        // The selected clause's comments go to the alias, so its removal drops none of them.
        var selectedRemoval = RefactorSpan.OfClause(checkNode).Removal(blankLineAfter: false);

        // A matching clause elsewhere that holds a comment stays as written.
        var matches = new List<(FunctionDeclarationSyntax Function, ParameterSyntax Param, TextChange Removal)>();
        foreach (var declaration in module.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            foreach (var candidate in declaration.Checks)
            {
                if (candidate.Equals(check))
                {
                    matches.Add((declaration, subjectParam, selectedRemoval));
                    continue;
                }

                var candidateParam = SingleConstrainedParameter(declaration, candidate);
                if (candidateParam is null || candidateParam.Type?.Name != baseTypeName)
                    continue;

                var candidateNode = candidate.Node;
                var candidateSpan = RefactorSpan.OfClause(candidateNode);
                if (string.Join("\n", CheckLines(candidateNode, candidateParam.Name!, comments: false)) == canonical
                    && SyntaxEdits.CommentIn(tree, candidateSpan.Start, candidateSpan.End) is null)
                    matches.Add((declaration, candidateParam, candidateSpan.Removal(blankLineAfter: false)));
            }
        }

        // Build the edits
        var lineBreak = tree.Lines.LineBreak;
        var changes = new List<TextChange>();

        var insertAt = matches
            .Select(m => RefactorSpan.OfDeclaration(m.Function).LineStart)
            .Min();
        var typeNodes = matches.Select(m => m.Param.Type?.Node).ToList();
        if (typeNodes.Any(n => n is null))
            return ExtractOutcome.NotApplicable();

        var body = string.Join(lineBreak, CheckLines(checkNode, subjectParam.Name!, comments: true).Select(l => "  " + l));
        changes.Add(TextChange.Insert(
            insertAt, $"type {newTypeName}: {baseTypeName}{lineBreak}{body}{lineBreak}{lineBreak}"));

        for (var i = 0; i < matches.Count; i++)
        {
            changes.Add(SyntaxEdits.Replace(typeNodes[i]!, newTypeName));
            changes.Add(matches[i].Removal);
        }

        return new ExtractOutcome(
            changes.Select(c => RangeEdit.From(uri, tree.Lines, c, snapshot.Version))
                .OrderBy(e => e.StartLine).ThenBy(e => e.StartColumn).ToList(), null);
    }

    /// <summary>The lines of a check clause written over <c>value</c>: the clause's tokens with each use of
    /// <paramref name="subjectName"/> renamed, its continuation lines without the clause's indentation, and,
    /// with <paramref name="comments"/>, the comments that go with it (<see cref="RefactorSpan.OfClause"/>).</summary>
    private static List<string> CheckLines(SyntaxNode check, string subjectName, bool comments)
    {
        var span = comments ? RefactorSpan.OfClause(check) : new RefactorSpan(check.Tree, check.Span.Start, check.Span.End);
        var indentation = SyntaxEdits.Indentation(check).Length;
        var lines = new List<string>();
        var line = new System.Text.StringBuilder();
        var atLineStart = false;
        SyntaxToken? previous = null;
        foreach (var piece in span.Pieces())
        {
            if (piece.IsLineBreak)
            {
                lines.Add(line.ToString().TrimEnd());
                line.Clear();
                atLineStart = true;
            }
            else if (piece.Trivia is { Kind: SyntaxTriviaKind.Whitespace })
            {
                line.Append(atLineStart ? piece.Text[Math.Min(indentation, piece.Text.Length)..] : piece.Text);
            }
            else if (piece.Trivia is { IsComment: true })
            {
                if (comments)
                {
                    line.Append(piece.Text);
                    atLineStart = false;
                }
            }
            else if (piece.Token is { } token)
            {
                var renamed = token.Kind == TokenKind.Identifier && token.Text == subjectName
                    && previous?.Kind != TokenKind.Dot;
                line.Append(renamed ? "value" : piece.Text);
                atLineStart = false;
                previous = token;
            }
        }
        lines.Add(line.ToString().TrimEnd());
        return lines;
    }

    /// <summary>The check clause at the cursor (<see cref="RefactorPositions.IndexAt"/>); else the first one that
    /// starts on the cursor's line.</summary>
    private static (FunctionDeclarationSyntax Function, CheckClauseSyntax Check, SyntaxNode Node)? FindCheckAt(
        ModuleSyntax module, SyntaxTree tree, int line, int column)
    {
        var checks = module.Declarations.OfType<FunctionDeclarationSyntax>()
            .SelectMany(function => function.Checks.Select(check => (Function: function, Check: check, check.Node)))
            .ToList();
        var at = RefactorPositions.IndexAt(
            checks.Select(c => RefactorSpan.OfClause(c.Node)).ToList(), RefactorPositions.Offset(tree, line, column));
        if (at >= 0)
            return checks[at];
        foreach (var candidate in checks)
        {
            if (candidate.Node.Location.Line == line)
                return candidate;
        }
        return null;
    }

    private static ParameterSyntax? SingleConstrainedParameter(FunctionDeclarationSyntax function, CheckClauseSyntax check)
    {
        if (check.Condition is not { } condition)
            return null;
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        CollectEvaluatedHeads(condition.Node, referenced);

        var constrained = function.Params.Where(p => p.Name is { } name && referenced.Contains(name)).ToList();
        return constrained.Count == 1 ? constrained[0] : null;
    }

    public static ExtractOutcome ExtractFunction(
        TrulicWorkspace workspace, string uri,
        int startLine, int startColumn, int endLine, int endColumn,
        string newFunctionName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        // Every step reads this one snapshot, so the plan and its ranges come from one version.
        if (workspace.Snapshot(uri) is not { Source: not null, SymbolTable: { } table, Module: { } module } snapshot)
            return ExtractOutcome.NotApplicable();
        var tree = snapshot.Tree;
        var selectionStart = RefactorPositions.Offset(tree, startLine, startColumn);
        var selectionEnd = RefactorPositions.Offset(tree, endLine, endColumn);

        // The enclosing function whose body contains the selection
        var enclosing = FindEnclosingFunction(module, selectionStart);
        var enclosingBody = enclosing?.Body?.Node;
        if (enclosing is null || enclosingBody is null || enclosing.StatementsSpan is not { } statements
            || selectionStart < statements.Start || selectionStart >= statements.End)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                "The selection must be inside a function body.",
                uri, startLine, startColumn));
        }

        // Name validation and conflicts
        if (!IsValidTypeName(newFunctionName))
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameInvalidName,
                $"'{newFunctionName}' is not a valid function name (must start with an uppercase letter and contain only letters, digits, and underscores).",
                uri, startLine, startColumn));
        }

        if ((table.ResolveFunction(newFunctionName) ?? table.ResolveType(newFunctionName, includeErrorTypes: true)) is { } existing)
        {
            var location = existing.IsBuiltIn
                ? "a built-in"
                : $"already declared in module '{existing.ModuleName}' at line {existing.Location.Line}";
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameConflict,
                $"Cannot extract function '{newFunctionName}': '{newFunctionName}' is {location}.",
                uri, startLine, startColumn));
        }

        // The selected text must parse as an expression
        (int Start, int End) selection = selectionStart >= 0 && selectionEnd >= selectionStart ? Trimmed(tree.Text, selectionStart, selectionEnd) : (-1, -1);
        var selectedText = selection.Start >= 0 ? tree.Text[selectionStart..selectionEnd] : "";
        var hir = snapshot.Hir;
        var body = hir?.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => f.Location == enclosing.Location)?.Body;
        var selected = body is null || selection.Start < 0 ? null : HirWalk.DescendantsAndSelf(body)
            .Where(candidate => candidate is not (BoundConversion or BoundLanding) && candidate.End is { } end
                && MatchesSelection(candidate.WrittenLocation ?? candidate.Location, end))
            .FirstOrDefault();
        var scope = selected is null ? null : hir!.ScopeAt(selected);
        bool MatchesSelection(SourceLocation start, SourceLocation end)
        {
            var (from, to) = (tree.GetOffset(start), tree.GetOffset(end));
            return from >= 0 && to >= from && Trimmed(tree.Text, from, to) == selection;
        }
        if (scope is null || selected is null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                "The selection is not a single expression and cannot be extracted into a function.",
                uri, startLine, startColumn));
        }

        var identifiers = new List<string>();
        if (tree.FindCoveringNode(new SourceSpan(selection.Start, selection.End - selection.Start)) is { } selectedNode)
            CollectEvaluatedHeads(selectedNode, identifiers);
        var orderedDistinct = identifiers.Distinct().ToList();

        var capabilities = enclosing.Capabilities.Where(orderedDistinct.Contains).ToList();

        var paramTypes = scope.TypeSpellings.ToDictionary(pair => pair.Key, pair => (string?)pair.Value);
        foreach (var (name, bound) in scope.BoundTypes)
            paramTypes.TryAdd(name, bound.Name.Format());
        var freeVariables = orderedDistinct
            .Where(name => scope.Binders.Contains(name) && !capabilities.Contains(name))
            .ToList();

        var untyped = freeVariables.FirstOrDefault(name => !paramTypes.TryGetValue(name, out var type) || type is null);
        if (untyped is not null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                $"Cannot extract: the type of '{untyped}' cannot be determined, so the new function's parameter list would be a guess.",
                uri, startLine, startColumn));
        }

        // Build the new function
        var kind = capabilities.Count > 0 ? "contextual" : "pure";
        var paramList = string.Join(", ", freeVariables.Select(v => $"{v}: {paramTypes[v]}"));
        var returnType = (selected as BoundExpr)?.Type?.Name.Format();
        if (returnType is null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                "Cannot extract: the selection's return type cannot be determined.",
                uri, startLine, startColumn));
        }
        var usingClause = capabilities.Count > 0
            ? $"\n  using [{string.Join(", ", capabilities)}]"
            : "";

        var lineBreak = tree.Lines.LineBreak;
        var usingLine = capabilities.Count > 0
            ? $"{lineBreak}  using [{string.Join(", ", capabilities)}]"
            : "";
        var functionText =
            $"{kind} {newFunctionName}({paramList}): {returnType}{usingLine}{lineBreak}" +
            $"{{{lineBreak}" +
            $"  return {selectedText}{lineBreak}" +
            "}";

        var callText = $"{newFunctionName}({string.Join(", ", freeVariables)})";
        var enclosingSpan = RefactorSpan.OfDeclaration(enclosing);

        var changes = new[]
        {
            new TextChange(new SourceSpan(selectionStart, selectionEnd - selectionStart), callText),
            enclosingSpan.InsertAfter(functionText),
        };

        return new ExtractOutcome(changes.Select(c => RangeEdit.From(uri, tree.Lines, c, snapshot.Version)).ToList(), null);
    }

    /// <summary>The span from <paramref name="start"/> to <paramref name="end"/> without the whitespace at its
    /// ends.</summary>
    private static (int Start, int End) Trimmed(string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;
        return (start, end);
    }

    private static FunctionDeclarationSyntax? FindEnclosingFunction(ModuleSyntax module, int offset)
    {
        if (offset < 0)
            return null;
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            var span = RefactorSpan.OfDeclaration(function);
            if (offset >= span.Start && offset < span.End)
                return function;
        }
        return null;
    }

    private static void CollectEvaluatedHeads(SyntaxNode node, ICollection<string> into)
    {
        switch (node.Kind)
        {
            case SyntaxKind.NameExpression:
                if (SyntaxView.Of(node) is NameExpressionSyntax { Name: { } name })
                    into.Add(name);
                return;
            case SyntaxKind.QualifiedNameExpression:
                if (SyntaxView.Of(node) is QualifiedNameExpressionSyntax { Parts.Count: > 0 } qualified)
                    into.Add(qualified.Parts[0]);
                return;
            case SyntaxKind.TypeReference:
            case SyntaxKind.FieldPath:
            case SyntaxKind.TypeCasePattern:
                return;
            case SyntaxKind.MatchArm:
                if (SyntaxView.Of(node) is MatchArmSyntax arm)
                {
                    if (arm.Guard is not null)
                        CollectEvaluatedHeads(arm.Guard.Node, into);
                    if (arm.Body is not null)
                        CollectEvaluatedHeads(arm.Body.Node, into);
                }
                return;
            case SyntaxKind.TableRow:
                if (SyntaxView.Of(node) is TableRowSyntax { Result: { } result })
                    CollectEvaluatedHeads(result.Node, into);
                return;
            case SyntaxKind.FieldAssignment:
                if (SyntaxView.Of(node) is FieldAssignmentSyntax { Value: { } assigned })
                    CollectEvaluatedHeads(assigned.Node, into);
                return;
            case SyntaxKind.IndexedFieldAssignment:
                if (SyntaxView.Of(node) is IndexedFieldAssignmentSyntax indexed)
                {
                    foreach (var segment in indexed.Segments)
                        if (segment.Index is not null)
                            CollectEvaluatedHeads(segment.Index.Node, into);
                    if (indexed.Value is not null)
                        CollectEvaluatedHeads(indexed.Value.Node, into);
                }
                return;
            default:
                foreach (var child in node.ChildNodes())
                    CollectEvaluatedHeads(child, into);
                return;
        }
    }

    private static bool IsValidTypeName(string name) =>
        !string.IsNullOrEmpty(name) &&
        char.IsUpper(name[0]) &&
        TrulicIdentifier.IsValid(name);
}
