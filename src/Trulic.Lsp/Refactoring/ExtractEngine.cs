using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Tree;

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
        var module = workspace.GetDocumentModule(uri);
        var content = workspace.GetDocumentContent(uri);
        var table = workspace.GetSymbolTable(uri);
        if (module is null || content is null || table is null)
            return ExtractOutcome.NotApplicable();

        var tree = SyntaxTree.Parse(content);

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
            var what = existing.Declaration is BuiltInMarker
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

        var baseTypeName = subjectParam.Type.Name;

        var canonical = string.Join("\n", CheckLines(checkNode, subjectParam.Name, comments: false));
        var selectedSpan = RefactorSpan.OfClause(checkNode);
        var selectedRemoval = selectedSpan.StartsLine && selectedSpan.EndsLine
            ? selectedSpan.Removal(blankLineAfter: false)
            : SyntaxEdits.Remove(checkNode);
        if (selectedRemoval is null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RefactorWouldDropComment,
                $"Cannot extract type '{newTypeName}': removing the check clause would drop the comment on line {checkNode.Location.Line}.",
                uri, line, column));
        }

        // A matching clause elsewhere that holds a comment stays as written.
        var matches = new List<(FunctionDecl Function, ParamDecl Param, TextChange Removal)>();
        foreach (var declaration in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var candidate in declaration.Checks)
            {
                if (ReferenceEquals(candidate, check))
                {
                    matches.Add((declaration, subjectParam, selectedRemoval.Value));
                    continue;
                }

                var candidateParam = SingleConstrainedParameter(declaration, candidate);
                if (candidateParam is null || candidateParam.Type.Name != baseTypeName
                    || RefactorSpan.Node(tree, candidate.Location, SyntaxKind.CheckClause) is not { } candidateNode)
                    continue;

                if (string.Join("\n", CheckLines(candidateNode, candidateParam.Name, comments: false)) == canonical
                    && SyntaxEdits.Remove(candidateNode) is { } removal)
                    matches.Add((declaration, candidateParam, removal));
            }
        }

        // Build the edits
        var lineBreak = tree.Lines.LineBreak;
        var changes = new List<TextChange>();

        var insertAt = matches
            .Select(m => RefactorSpan.OfDeclaration(tree, m.Function)?.LineStart)
            .Min();
        var typeNodes = matches.Select(m => RefactorSpan.Node(tree, m.Param.Type.Location, SyntaxKind.TypeReference)).ToList();
        if (insertAt is null || typeNodes.Any(n => n is null))
            return ExtractOutcome.NotApplicable();

        var body = string.Join(lineBreak, CheckLines(checkNode, subjectParam.Name, comments: true).Select(l => "  " + l));
        changes.Add(TextChange.Insert(
            insertAt.Value, $"type {newTypeName}: {baseTypeName}{lineBreak}{body}{lineBreak}{lineBreak}"));

        for (var i = 0; i < matches.Count; i++)
        {
            changes.Add(SyntaxEdits.Replace(typeNodes[i]!, newTypeName));
            changes.Add(matches[i].Removal);
        }

        return new ExtractOutcome(
            changes.Select(c => RangeEdit.From(uri, tree.Lines, c))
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

    /// <summary>The check clause whose span holds the cursor; else the first one that starts on the cursor's
    /// line.</summary>
    private static (FunctionDecl Function, CheckClause Check, SyntaxNode Node)? FindCheckAt(
        ModuleDecl module, SyntaxTree tree, int line, int column)
    {
        var checks = module.Declarations.OfType<FunctionDecl>()
            .SelectMany(function => function.Checks.Select(check =>
                (Function: function, Check: check, Node: RefactorSpan.Node(tree, check.Location, SyntaxKind.CheckClause))))
            .Where(c => c.Node is not null)
            .Select(c => (c.Function, c.Check, Node: c.Node!))
            .ToList();
        var offset = RefactorPositions.Offset(tree, line, column);
        foreach (var candidate in checks)
        {
            var span = RefactorSpan.OfClause(candidate.Node);
            if (offset >= span.Start && offset <= span.End)
                return candidate;
        }
        foreach (var candidate in checks)
        {
            if (candidate.Node.Location.Line == line)
                return candidate;
        }
        return null;
    }

    private static ParamDecl? SingleConstrainedParameter(FunctionDecl function, CheckClause check)
    {
        var referenced = new HashSet<string>();
        CollectIdentifiers(check.Condition, referenced);

        var constrained = function.Params.Where(p => referenced.Contains(p.Name)).ToList();
        return constrained.Count == 1 ? constrained[0] : null;
    }

    public static ExtractOutcome ExtractFunction(
        TrulicWorkspace workspace, string uri,
        int startLine, int startColumn, int endLine, int endColumn,
        string newFunctionName)
    {
        var module = workspace.GetDocumentModule(uri);
        var content = workspace.GetDocumentContent(uri);
        var table = workspace.GetSymbolTable(uri);
        if (module is null || content is null || table is null)
            return ExtractOutcome.NotApplicable();

        var tree = SyntaxTree.Parse(content);
        var selectionStart = RefactorPositions.Offset(tree, startLine, startColumn);
        var selectionEnd = RefactorPositions.Offset(tree, endLine, endColumn);

        // The enclosing function whose body contains the selection
        var enclosing = FindEnclosingFunction(module, tree, selectionStart);
        var enclosingBody = enclosing?.Body is { } block ? RefactorSpan.Node(tree, block.Location, SyntaxKind.Block) : null;
        if (enclosing is null || enclosingBody is null || selectionStart < enclosingBody.Span.Start)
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
            var location = existing.Declaration is BuiltInMarker
                ? "a built-in"
                : $"already declared in module '{existing.ModuleName}' at line {existing.Declaration.Location.Line}";
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameConflict,
                $"Cannot extract function '{newFunctionName}': '{newFunctionName}' is {location}.",
                uri, startLine, startColumn));
        }

        // The selected text must parse as an expression
        (int Start, int End) selection = selectionStart >= 0 && selectionEnd >= selectionStart ? Trimmed(tree.Text, selectionStart, selectionEnd) : (-1, -1);
        var selectedText = selection.Start >= 0 ? tree.Text[selectionStart..selectionEnd] : "";
        var hir = workspace.ReadHir(uri, static bound => bound);
        var body = (hir?.Node(enclosing) as BoundFunctionDecl)?.Body;
        var selected = body is null || selection.Start < 0 ? null : HirWalk.DescendantsAndSelf(body)
            .Where(candidate => candidate is not (BoundConversion or BoundLanding) && candidate.End is { } end
                && MatchesSelection(candidate.Syntax.WrittenLocation ?? candidate.Location, end))
            .FirstOrDefault();
        var scope = selected is null ? null : hir!.ScopeAt(selected.Syntax);
        bool MatchesSelection(SourceLocation start, SourceLocation end)
        {
            var (from, to) = (tree.GetOffset(start), tree.GetOffset(end));
            return from >= 0 && to >= from && Trimmed(tree.Text, from, to) == selection;
        }
        var expression = scope is null ? null : selected?.Syntax;
        if (expression is null)
        {
            return ExtractOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.ExtractInvalidSelection,
                "The selection is not a single expression and cannot be extracted into a function.",
                uri, startLine, startColumn));
        }

        var identifiers = new List<string>();
        CollectIdentifiers(expression, identifiers);
        var orderedDistinct = identifiers.Distinct().ToList();

        var capabilities = enclosing.Capabilities.Where(orderedDistinct.Contains).ToList();

        var paramTypes = scope!.Types.ToDictionary(pair => pair.Key, pair => (string?)pair.Value.Format());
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
        var returnType = (selected as BoundExpr)?.Type?.Type.Format();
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
            $"  return {selectedText};{lineBreak}" +
            "}";

        var callText = $"{newFunctionName}({string.Join(", ", freeVariables)})";
        if (RefactorSpan.OfDeclaration(tree, enclosing) is not { } enclosingSpan)
            return ExtractOutcome.NotApplicable();

        var changes = new[]
        {
            new TextChange(new SourceSpan(selectionStart, selectionEnd - selectionStart), callText),
            enclosingSpan.InsertAfter(functionText),
        };

        return new ExtractOutcome(changes.Select(c => RangeEdit.From(uri, tree.Lines, c)).ToList(), null);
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

    private static FunctionDecl? FindEnclosingFunction(ModuleDecl module, SyntaxTree tree, int offset)
    {
        if (offset < 0)
            return null;
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            if (RefactorSpan.OfDeclaration(tree, function) is { } span && offset >= span.Start && offset <= span.End)
                return function;
        }
        return null;
    }

    private static void CollectIdentifiers(AstNode? node, ICollection<string> into)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        FreeIdentifiers.CollectEvaluatedHeads(node, names);
        foreach (var name in names) into.Add(name);
    }

    private static bool IsValidTypeName(string name) =>
        !string.IsNullOrEmpty(name) &&
        char.IsUpper(name[0]) &&
        TrulicIdentifier.IsValid(name);
}
