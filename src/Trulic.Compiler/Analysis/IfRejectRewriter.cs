using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class IfRejectRewriter
{
    private static readonly Dictionary<string, string> EmptyBindings = new(0, StringComparer.Ordinal);

    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics)
    {
        public bool Changed => Output is not null && Applied > 0;
    }

    public sealed record EditResult(
        IReadOnlyList<TextChange>? Edits,
        int Applied,
        IReadOnlyList<Diagnostic> Diagnostics,
        bool WholeDocument)
    {
        public bool Changed => Edits is { Count: > 0 } && Applied > 0;
    }

    public static RewriteResult Rewrite(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        return ApplyPlan(source, PlanEdits(source, options, onlyGuardLine, scopeModules));
    }

    internal static RewriteResult Rewrite(string source, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options) =>
        ApplyPlan(source, PlanEdits(source, rewrites, options));

    private static RewriteResult ApplyPlan(string source, EditResult plan)
    {
        if (plan.Edits is null)
            return new RewriteResult(null, 0, plan.Diagnostics);
        if (plan.Applied == 0)
            return new RewriteResult(source, 0, Array.Empty<Diagnostic>());

        return new RewriteResult(TextChange.Apply(source, plan.Edits), plan.Applied, plan.Diagnostics);
    }

    public static EditResult PlanEdits(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        options ??= FormattingOptions.Default;

        var (parsed, diagnostics, tree) = SourceModule.TryParseWithTree(source);
        if (parsed is null)
            return new EditResult(null, 0, diagnostics, false);

        var rewrites = IfRejectPreconditionAnalyzer.Collect(parsed.Module, scopeModules)
            .Where(f => f.Rewrite is not null)
            .Select(f => f.Rewrite!)
            .Where(r => onlyGuardLine is null || r.Guard.Location.Line == onlyGuardLine)
            .ToList();

        return PlanEdits(source, rewrites, options, tree);
    }

    internal static EditResult PlanEdits(
        string source, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options, SyntaxTree? tree = null)
    {
        if (rewrites.Count == 0)
            return new EditResult(Array.Empty<TextChange>(), 0, Array.Empty<Diagnostic>(), false);
        tree ??= SyntaxTree.Parse(source);

        // Preferred path: surgical, comment-safe minimal edits.
        if (TryPlanMinimal(tree, rewrites, options, out var edits))
            return new EditResult(edits, rewrites.Count, Array.Empty<Diagnostic>(), false);

        return PlanReformat(source, tree, rewrites, options);
    }

    /// <summary>
    /// Removes the guard statements from the text and adds the check clauses after the function's last
    /// check (or before its first block), then formats the edited text. The plan has no edits when a comment
    /// is in a removed statement or when the formatter refuses the edited text.
    /// </summary>
    private static EditResult PlanReformat(
        string source, SyntaxTree tree, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options)
    {
        var newline = tree.Lines.LineBreak;
        var textEdits = new List<TextChange>();
        foreach (var group in GroupByFunction(rewrites))
        {
            SyntaxNode? function = null;
            var removedLocations = new HashSet<SourceLocation>();
            var renderedChecks = new List<string>(group.Rewrites.Count);
            foreach (var rw in group.Rewrites)
            {
                var statements = ResolveStatements(tree, rw);
                if (statements is null || TryRenderCheckLine(statements, options) is not { } checkLine)
                    return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
                renderedChecks.Add(checkLine);
                foreach (var statement in statements)
                {
                    if (!removedLocations.Add(statement.Location))
                        continue;
                    if (CommentInside(statement) is { } comment)
                        return new EditResult(null, 0, new[]
                        {
                            new Diagnostic(
                                DiagnosticCodes.FormatterWouldDropComment,
                                $"Rewrite would drop a comment ('{comment.Text.Trim()}'); refusing to write lossy output.",
                                DiagnosticSeverity.Error,
                                tree.GetLocation(comment.Position)),
                        }, false);
                    textEdits.Add(new TextChange(statement.Span, string.Empty));
                    function ??= statement.FirstAncestor(SyntaxKind.FunctionDeclaration);
                }
            }
            if (function is null || CheckAnchor(function) is not { } anchor)
                return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
            var checks = string.Concat(renderedChecks.Select(line => newline + line));
            // A clause after the anchor on the same line goes to the next line.
            if (!SyntaxEdits.EndsLine(anchor))
                checks += newline;
            textEdits.Add(TextChange.Insert(anchor.FullSpan.End, checks));
        }

        var formatted = Formatter.Format(TextChange.Apply(source, textEdits), options);
        if (formatted.Output is null)
            return new EditResult(null, 0, formatted.Diagnostics, false); // comment-drop guard

        var whole = new TextChange(new SourceSpan(0, source.Length), formatted.Output);
        return new EditResult(new[] { whole }, rewrites.Count, formatted.Diagnostics, true);
    }

    private static List<SyntaxNode>? ResolveStatements(SyntaxTree tree, PreconditionRewrite rewrite)
    {
        var statements = new List<SyntaxNode>(rewrite.StatementsToRemove.Count);
        foreach (var removed in rewrite.StatementsToRemove)
        {
            if (StatementNode(tree, removed.Location) is not { } statement)
                return null;
            statements.Add(statement);
        }
        return statements;
    }

    /// <summary>The statement node of a block at <paramref name="location"/>.</summary>
    private static SyntaxNode? StatementNode(SyntaxTree tree, SourceLocation location) =>
        tree.FindNode(location) is { Parent.Kind: SyntaxKind.Block } statement ? statement : null;

    /// <summary>A comment between the first and the last token of <paramref name="node"/>, or null.</summary>
    private static SyntaxTrivia? CommentInside(SyntaxNode node)
    {
        var tokens = node.DescendantTokens().ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var trivia = (i > 0 ? tokens[i].LeadingTrivia : Array.Empty<SyntaxTrivia>())
                .Concat(i < tokens.Count - 1 ? tokens[i].TrailingTrivia : Array.Empty<SyntaxTrivia>());
            if (trivia.FirstOrDefault(t => t.IsComment) is { } comment)
                return comment;
        }
        return null;
    }

    /// <summary>The token after which a new check clause goes: the last token of the function's last check,
    /// else the last token before its first verify block, forall block or body.</summary>
    private static SyntaxToken? CheckAnchor(SyntaxNode function)
    {
        if (function.ChildNodes(SyntaxKind.CheckClause).LastOrDefault() is { } lastCheck)
            return lastCheck.LastToken();
        var first = function.ChildNodes().FirstOrDefault(n =>
            n.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock or SyntaxKind.Block);
        if (first?.FirstToken() is not { } firstToken)
            return null;
        return function.DescendantTokens()
            .TakeWhile(t => t.Span.Start < firstToken.Span.Start)
            .LastOrDefault(t => t.Kind != TokenKind.Newline);
    }

    /// <summary>Removes the guard statements with their lines and adds each check on its own line after the
    /// function's last check, or before its first verify block, forall block or body. False when a removed
    /// line holds other code or a comment, or when no such line can take the checks.</summary>
    private static bool TryPlanMinimal(
        SyntaxTree tree, IReadOnlyList<PreconditionRewrite> rewrites,
        FormattingOptions options, out IReadOnlyList<TextChange> edits)
    {
        edits = Array.Empty<TextChange>();
        var planned = new List<TextChange>();
        foreach (var group in GroupByFunction(rewrites))
        {
            var statements = new List<SyntaxNode>();
            var rendered = new List<string>(group.Rewrites.Count);
            foreach (var rw in group.Rewrites)
            {
                var rwStatements = ResolveStatements(tree, rw);
                if (rwStatements is null || TryRenderCheckLine(rwStatements, options) is not { } line)
                    return false;
                statements.AddRange(rwStatements);
                rendered.Add(line);
            }
            if (statements.Count == 0
                || SyntaxEdits.RemoveLines(statements) is not { } removal
                || statements[0].FirstAncestor(SyntaxKind.FunctionDeclaration) is not { } function)
                return false;

            if (rendered.Any(c => c.IndexOf('\n') >= 0))
                return false;
            var indent = SyntaxEdits.Indentation(statements.OrderBy(s => s.Span.Start).First());
            var newline = tree.Lines.LineBreak;
            var text = string.Concat(rendered.Select((c, i) => (i == 0 ? "" : newline + indent) + c));
            if (CheckInsertion(function, text, indent) is not { } insertion)
                return false;

            planned.Add(insertion);
            planned.Add(removal);
        }

        edits = planned;
        return true;
    }

    /// <summary>The checks as new lines after the function's last check, or before its first verify block,
    /// forall block or body when that starts a line after the return type.</summary>
    private static TextChange? CheckInsertion(SyntaxNode function, string text, string indent)
    {
        if (function.ChildNodes(SyntaxKind.CheckClause).LastOrDefault() is { } lastCheck)
            return SyntaxEdits.InsertLineAfter(lastCheck, text, indent);
        var first = function.ChildNodes().FirstOrDefault(n =>
            n.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock or SyntaxKind.Block);
        var returnType = function.ChildNodes(SyntaxKind.TypeReference).LastOrDefault();
        return first is not null && (returnType is null || first.Location.Line > returnType.EndLocation.Line)
            ? SyntaxEdits.InsertLineBefore(first, text, indent)
            : null;
    }

    private static string? TryRenderCheckLine(List<SyntaxNode> statements, FormattingOptions options)
    {
        var bindingViews = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var bindingTexts = new Dictionary<string, string>(StringComparer.Ordinal);
        IfStatementSyntax? guard = null;
        foreach (var statement in statements)
        {
            switch (SyntaxView.Of(statement))
            {
                case LetStatementSyntax { Name: { } name, Value: { } value }:
                    bindingViews[name] = value;
                    bindingTexts[name] = RawText(value.Node);
                    break;
                case IfStatementSyntax ifs:
                    guard = ifs;
                    break;
            }
        }
        if (guard?.Condition is not { } rawCondition
            || guard.ThenBlock?.WrittenStatements is not [RejectStatementSyntax { Error: { } errorView }])
            return null;

        var condition = UnwrapParens(rawCondition);
        var condBindings = bindingTexts;
        if (condition is NameExpressionSyntax { Name: { } condName }
            && bindingViews.TryGetValue(condName, out var boundCondition))
        {
            condition = UnwrapParens(boundCondition);
            condBindings = EmptyBindings;
        }

        string conditionText;
        if (condition is BinaryExpressionSyntax { Left: { } left, Right: { } right, Operator: { } op }
            && Flip(op) is { } flipped)
        {
            conditionText = $"({SubstituteText(left, condBindings)}) {flipped} ({SubstituteText(right, condBindings)})";
        }
        else if (condition is UnaryExpressionSyntax { Operator: "!", Operand: { } operand })
        {
            conditionText = SubstituteText(operand, condBindings);
        }
        else
        {
            conditionText = $"!({SubstituteText(condition, condBindings)})";
        }

        var errorText = SubstituteText(errorView, bindingTexts);
        return $"check {Formatter.FormatExpression(conditionText, options)} rejects {Formatter.FormatExpression(errorText, options)}";
    }

    private static SyntaxView UnwrapParens(SyntaxView view)
    {
        while (view is ParenthesizedExpressionSyntax { Expression: { } inner })
            view = inner;
        return view;
    }

    private static string RawText(SyntaxNode node) =>
        node.Tree.Text.Substring(node.Span.Start, node.Span.Length);

    private static string SubstituteText(SyntaxView expr, Dictionary<string, string> bindings)
    {
        var baseSpan = expr.Node.Span;
        var text = expr.Node.Tree.Text.Substring(baseSpan.Start, baseSpan.Length);
        if (bindings.Count == 0)
            return text;
        var changes = new List<TextChange>();
        CollectSubstitutions(expr, baseSpan.Start, bindings, changes);
        return changes.Count == 0 ? text : TextChange.Apply(text, changes);
    }

    private static void CollectSubstitutions(
        SyntaxView view, int baseOffset, Dictionary<string, string> bindings, List<TextChange> changes)
    {
        if (view is NameExpressionSyntax { Name: { } name } && bindings.TryGetValue(name, out var replacement))
        {
            var span = view.Node.Span;
            changes.Add(new TextChange(new SourceSpan(span.Start - baseOffset, span.Length), "(" + replacement + ")"));
            return;
        }
        foreach (var child in SyntaxWalk.Children(view))
            CollectSubstitutions(child, baseOffset, bindings, changes);
    }

    private static string? Flip(string op) => op switch
    {
        ">=" => "<",
        ">" => "<=",
        "<" => ">=",
        "<=" => ">",
        "==" => "!=",
        "!=" => "==",
        _ => null,
    };

    private sealed record FunctionGroup(SourceLocation FunctionLocation, List<PreconditionRewrite> Rewrites);

    private static List<FunctionGroup> GroupByFunction(IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var groups = new List<FunctionGroup>();
        foreach (var rw in rewrites)
        {
            var loc = rw.Function.Location;
            var idx = groups.FindIndex(g => g.FunctionLocation == loc);
            if (idx < 0)
            {
                groups.Add(new FunctionGroup(loc, new List<PreconditionRewrite> { rw }));
            }
            else
            {
                groups[idx].Rewrites.Add(rw);
            }
        }
        return groups;
    }
}
