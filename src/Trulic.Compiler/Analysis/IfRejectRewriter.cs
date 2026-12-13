using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

public static class IfRejectRewriter
{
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

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        if (module is null)
            return new EditResult(null, 0, diagnostics, false);

        var rewrites = IfRejectPreconditionAnalyzer.Collect(module, scopeModules)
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
            foreach (var removed in group.Rewrites.SelectMany(r => r.StatementsToRemove).Distinct())
            {
                if (StatementNode(tree, removed) is not { } statement)
                    return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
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
            if (function is null || CheckAnchor(function) is not { } anchor)
                return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
            var checks = string.Concat(group.Rewrites.Select(r => newline + RenderCheckLine(r.NewCheck, options)));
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

    /// <summary>The statement node of a block that <paramref name="removed"/> was parsed from.</summary>
    private static SyntaxNode? StatementNode(SyntaxTree tree, AstNode removed) =>
        tree.FindNode(removed.Location) is { Parent.Kind: SyntaxKind.Block } statement ? statement : null;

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
            foreach (var removed in group.Rewrites.SelectMany(r => r.StatementsToRemove))
            {
                if (StatementNode(tree, removed) is not { } statement)
                    return false;
                statements.Add(statement);
            }
            if (statements.Count == 0
                || SyntaxEdits.RemoveLines(statements) is not { } removal
                || statements[0].FirstAncestor(SyntaxKind.FunctionDeclaration) is not { } function)
                return false;

            var rendered = group.Rewrites.Select(r => RenderCheckLine(r.NewCheck, options)).ToList();
            if (rendered.Any(c => c.Contains('\n')))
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

    private static string RenderCheckLine(CheckClause check, FormattingOptions options) =>
        $"check {Formatter.FormatExpression(AstFragmentText.Expression(check.Condition), options)} rejects {Formatter.FormatExpression(AstFragmentText.Expression(check.RejectsExpr), options)}";

    private sealed record FunctionGroup(FunctionDecl Function, List<PreconditionRewrite> Rewrites);

    private static List<FunctionGroup> GroupByFunction(IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var groups = new List<FunctionGroup>();
        foreach (var rw in rewrites)
        {
            var idx = groups.FindIndex(g => ReferenceEquals(g.Function, rw.Function));
            if (idx < 0)
            {
                groups.Add(new FunctionGroup(rw.Function, new List<PreconditionRewrite> { rw }));
            }
            else
            {
                groups[idx].Rewrites.Add(rw);
            }
        }
        return groups;
    }
}
