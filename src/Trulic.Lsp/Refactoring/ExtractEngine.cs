using Trulic.Compiler.Analysis.Binding;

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

        var lines = SplitLines(content);

        // The check clause under the cursor
        var subject = FindCheckAt(module, line);
        if (subject is null)
            return ExtractOutcome.NotApplicable();

        var (function, check) = subject.Value;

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

        var canonical = CanonicalCheckText(lines, check, subjectParam.Name);

        var matches = new List<(FunctionDecl Function, CheckClause Check, ParamDecl Param)>();
        foreach (var declaration in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var candidate in declaration.Checks)
            {
                var candidateParam = SingleConstrainedParameter(declaration, candidate);
                if (candidateParam is null || candidateParam.Type.Name != baseTypeName)
                    continue;

                if (CanonicalCheckText(lines, candidate, candidateParam.Name) == canonical)
                    matches.Add((declaration, candidate, candidateParam));
            }
        }

        // Build the edits
        var edits = new List<RangeEdit>();

        var insertLine = matches
            .Select(m => MoveEngine.GetDeclarationSpan(module, m.Function, lines).StartLine)
            .Min();
        edits.Add(new RangeEdit(
            uri, insertLine, 1, insertLine, 1,
            $"type {newTypeName}: {baseTypeName}\n{IndentBlock(canonical)}\n\n"));

        foreach (var (_, matchedCheck, matchedParam) in matches)
        {
            var typeLoc = matchedParam.Type.Location;
            var typeEnd = matchedParam.Type.End is { } end && end.Line == typeLoc.Line
                ? end.Column
                : typeLoc.Column + baseTypeName.Length;
            edits.Add(new RangeEdit(
                uri,
                typeLoc.Line, typeLoc.Column,
                typeLoc.Line, typeEnd,
                newTypeName));

            var matchEndLine = matchedCheck.End?.Line ?? matchedCheck.Location.Line;
            edits.Add(new RangeEdit(
                uri, matchedCheck.Location.Line, 1, matchEndLine + 1, 1, ""));
        }

        return new ExtractOutcome(
            edits.OrderBy(e => e.StartLine).ThenBy(e => e.StartColumn).ToList(), null);
    }

    private static string CanonicalCheckText(string[] lines, CheckClause check, string subjectName)
    {
        var startLine = check.Location.Line;
        var endLine = check.End?.Line ?? startLine;
        // Clamp to the available lines (defensive against stale positions).
        endLine = Math.Clamp(endLine, startLine, lines.Length);

        var first = lines[startLine - 1];
        var baseIndent = first.Length - first.AsSpan().TrimStart().Length;

        var sb = new System.Text.StringBuilder();
        for (var i = startLine; i <= endLine; i++)
        {
            if (i > startLine)
                sb.Append('\n');
            sb.Append(ReplaceWholeWord(StripIndent(lines[i - 1], baseIndent).TrimEnd(), subjectName, "value"));
        }
        return sb.ToString();
    }

    private static string StripIndent(string line, int count)
    {
        var take = Math.Min(count, line.Length);
        if (line.AsSpan(0, take).IsWhiteSpace())
            return line[take..];
        return line.TrimStart();
    }

    private static string IndentBlock(string block) =>
        string.Join("\n", block.Split('\n').Select(l => "  " + l));

    private static (FunctionDecl Function, CheckClause Check)? FindCheckAt(ModuleDecl module, int line)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var check in function.Checks)
            {
                if (check.Location.Line == line)
                    return (function, check);
            }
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

        var lines = SplitLines(content);

        // The enclosing function whose body contains the selection
        var enclosing = FindEnclosingFunction(module, lines, startLine);
        if (enclosing is null || enclosing.Body is null || startLine < enclosing.Body.Location.Line)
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
        var selectedText = ExtractText(lines, startLine, startColumn, endLine, endColumn);
        var analysis = ModuleAnalysis.Build(module, workspace.GetAllModules());
        var site = CodeRootEnumerator.Enumerate(module, enclosing, workspace.GetAllModules())
            .Where(root => root.Kind == CodeRootKind.FunctionBody)
            .SelectMany(root => BoundSites.Collect(root, analysis, node => node.End is not null))
            .Where(candidate => candidate.Node.End is { } end
                && MatchesSelection(candidate.Node.WrittenLocation ?? candidate.Node.Location, end))
            .Cast<BoundSite?>().FirstOrDefault();
        bool MatchesSelection(SourceLocation start, SourceLocation end)
        {
            var text = ExtractText(lines, start.Line, start.Column, end.Line, end.Column);
            var selectedOffset = ExtractText(lines, 1, 1, startLine, startColumn).Length
                + selectedText.Length - selectedText.TrimStart().Length;
            var candidateOffset = ExtractText(lines, 1, 1, start.Line, start.Column).Length
                + text.Length - text.TrimStart().Length;
            return candidateOffset == selectedOffset && text.Trim() == selectedText.Trim();
        }
        var expression = site?.Node;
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

        var paramTypes = site!.Value.Types.ToDictionary(pair => pair.Key, pair => (string?)pair.Value.Format());
        var freeVariables = orderedDistinct
            .Where(name => site.Value.Binders.Contains(name) && !capabilities.Contains(name))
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
        var bound = site!.Value;
        var returnType = ExpressionTypes.Read(expression, bound.Scope, bound.Types,
            bound.BoundTypes, analysis, bound.Binders)?.Type.Format();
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

        var functionText =
            $"\n{kind} {newFunctionName}({paramList}): {returnType}{usingClause}\n" +
            "{\n" +
            $"  return {selectedText};\n" +
            "}\n";

        var callText = $"{newFunctionName}({string.Join(", ", freeVariables)})";
        var (_, enclosingEnd) = MoveEngine.GetDeclarationSpan(module, enclosing, lines);

        var edits = new List<RangeEdit>
        {
            new(uri, startLine, startColumn, endLine, endColumn, callText),
            new(uri, enclosingEnd + 1, 1, enclosingEnd + 1, 1, functionText),
        };

        return new ExtractOutcome(edits, null);
    }

    private static FunctionDecl? FindEnclosingFunction(ModuleDecl module, string[] lines, int line)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            var (start, end) = MoveEngine.GetDeclarationSpan(module, function, lines);
            if (line >= start && line <= end)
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

    private static string ReplaceWholeWord(string text, string word, string replacement)
    {
        var result = new System.Text.StringBuilder();
        var index = 0;

        while (index < text.Length)
        {
            var found = text.IndexOf(word, index, StringComparison.Ordinal);
            if (found < 0)
            {
                result.Append(text, index, text.Length - index);
                break;
            }

            var beforeOk = found == 0 || !TrulicIdentifier.IsContinue(text[found - 1]);
            var afterIndex = found + word.Length;
            var afterOk = afterIndex >= text.Length || !TrulicIdentifier.IsContinue(text[afterIndex]);

            result.Append(text, index, found - index);
            result.Append(beforeOk && afterOk ? replacement : word);
            index = found + word.Length;
        }

        return result.ToString();
    }

    private static string ExtractText(
        string[] lines, int startLine, int startColumn, int endLine, int endColumn)
    {
        if (startLine < 1 || startLine > lines.Length || endLine < 1 || endLine > lines.Length)
            return "";

        if (startLine == endLine)
        {
            var line = lines[startLine - 1];
            var from = Math.Clamp(startColumn, 1, line.Length + 1);
            var to = Math.Clamp(endColumn, from, line.Length + 1);
            return line[(from - 1)..(to - 1)];
        }

        var firstLine = lines[startLine - 1];
        var lastLine = lines[endLine - 1];
        var clampedStart = Math.Clamp(startColumn, 1, firstLine.Length + 1);
        var clampedEnd = Math.Clamp(endColumn, 1, lastLine.Length + 1);

        var parts = new List<string> { firstLine[(clampedStart - 1)..] };
        for (var i = startLine + 1; i < endLine; i++)
            parts.Add(lines[i - 1]);
        parts.Add(lastLine[..(clampedEnd - 1)]);
        return string.Join("\n", parts);
    }

    private static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n").Split('\n');
}
