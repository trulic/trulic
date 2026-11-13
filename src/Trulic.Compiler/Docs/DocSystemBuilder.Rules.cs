using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Docs;

/// <summary>The rule of a function (#1384).</summary>
public static partial class DocSystemBuilder
{
    /// <summary>
    /// The rule <paramref name="function"/>'s body states, or null for a
    /// bodyless extern. A body that returns a table or a match, by a
    /// <c>return</c> or as its trailing expression, is that table or those
    /// cases; one that returns another expression is a formula; any other
    /// body is its source. Each row and case names its outcome as the branch
    /// table does: the table's or the match's site under
    /// <paramref name="target"/>, and its source ordinal.
    /// </summary>
    private static DocRule? Rule(ModuleScope scope, FunctionDecl function, string target)
    {
        if (function.Body is not { } body)
            return null;
        var disclosure = new RuleDisclosure(scope.Context, function);
        var returned = body switch
        {
            { Statements.Count: 0, TrailingExpr: { } trailing } => trailing,
            { Statements: [ReturnStatement only], TrailingExpr: null } => only.Value,
            _ => null,
        };
        switch (returned)
        {
            case TableExpr table:
            {
                var hidden = table.InputVars.Select(column => disclosure.Reads(column, [])).ToArray();
                return new DocRule.Table(
                    [.. table.InputVars.Select(column => (DocValue)new DocValue.Shown(Formatter.FormatExpression(column), null))],
                    [.. table.Rows.Select((row, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var cells = row.Patterns.Select((pattern, column) => RuleDisclosure.Pattern(pattern, hidden[column], bound)).ToList();
                        return new DocRuleRow(cells, disclosure.Result(row.Result, bound, Expression),
                            Outcome(target, table.Location, BranchSiteKind.Table, ordinal));
                    })]);
            }
            case MatchExpr match:
            {
                var hidden = disclosure.Reads(match.Subject, []);
                return new DocRule.Cases(
                    hidden && !IsNamePath(match.Subject) ? new DocValue.Redacted() : new DocValue.Shown(Formatter.FormatExpression(match.Subject), null),
                    [.. match.Arms.Select((arm, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var pattern = RuleDisclosure.Pattern(arm.Pattern, hidden, bound);
                        return new DocRuleCase(
                            pattern,
                            arm.Guard is null ? null : disclosure.Value(arm.Guard, bound, Expression),
                            disclosure.Result(arm.Body, bound, Formatter.FormatArmBody),
                            Outcome(target, match.Location, BranchSiteKind.Match, ordinal));
                    })]);
            }
            case null:
                return new DocRule.Source(disclosure.Result(body, [], node => Formatter.FormatBlock((Block)node)));
            default:
                return new DocRule.Formula(disclosure.Result(returned, [], Expression));
        }
    }

    private static string Expression(AstNode node) => Formatter.FormatExpression(node);

    private static DocOutcomeId Outcome(string target, SourceLocation site, BranchSiteKind kind, int ordinal) =>
        new(target, site.Line, site.Column, kind, ordinal);

    /// <summary>Whether <paramref name="node"/> is a name or a member path,
    /// which holds no literal a page could leak.</summary>
    private static bool IsNamePath(AstNode node) => node switch
    {
        IdentifierExpr or QualifiedIdentifierExpr => true,
        MemberAccessExpr member => IsNamePath(member.Object),
        _ => false,
    };

    /// <summary>The functions whose return carries a redacting tag, by name.</summary>
    private static HashSet<string> RedactingReturns(IReadOnlyList<ModuleDecl> modules, HashSet<string> redactingTagNames) =>
        new(modules.SelectMany(module => module.Declarations.OfType<FunctionDecl>())
            .Where(function => DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames))
            .Select(function => function.Name), StringComparer.Ordinal);

    /// <summary>
    /// What a rule shows of a function's body (ADR-0017): a pattern matched
    /// against a hidden value, a cell that reads one
    /// (<see cref="DocRowDisclosure.ReadsHidden"/>) and a result of a
    /// function whose return is hidden are <see cref="DocValue.Redacted"/>;
    /// any other cell reads its tagged fields as the placeholder
    /// (<see cref="DocTaggedFields"/>).
    /// </summary>
    private sealed class RuleDisclosure(Context context, FunctionDecl function)
    {
        private readonly HashSet<string> _parameters = DocRowDisclosure.RedactingParameters(function, context.RedactingTagNames);
        private readonly bool _result = DocRowDisclosure.RedactsResult(function, context.RedactingTagNames);

        /// <summary>Whether <paramref name="node"/> reads a hidden value: a
        /// redacting parameter, a name in <paramref name="bound"/>, a tagged
        /// field or a hidden return.</summary>
        public bool Reads(AstNode node, HashSet<string> bound) =>
            DocRowDisclosure.ReadsHidden(node, bound.Count == 0 ? _parameters : new HashSet<string>(_parameters.Concat(bound), StringComparer.Ordinal),
                context.RedactingFunctions);

        /// <summary>A pattern matched against a value that is hidden when
        /// <paramref name="hidden"/>: any pattern but <c>_</c> is then
        /// redacted, and the names it binds join <paramref name="bound"/>.</summary>
        public static DocValue Pattern(AstNode pattern, bool hidden, HashSet<string> bound)
        {
            if (!hidden || pattern is IdentifierExpr { Name: "_" })
                return Shown(pattern, Formatter.FormatPattern);
            FreeIdentifiers.CollectHeads(pattern, bound);
            return new DocValue.Redacted();
        }

        /// <summary>A result of the function, hidden when its return is.</summary>
        public DocValue Result(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            _result ? new DocValue.Redacted() : Value(node, bound, format);

        /// <summary>A cell, hidden when it reads a hidden value.</summary>
        public DocValue Value(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            Reads(node, bound) ? new DocValue.Redacted() : Shown(node, format);

        private static DocValue Shown(AstNode node, Func<AstNode, string> format)
        {
            var disclosed = DocTaggedFields.Current?.Redact(node) ?? node;
            return DocRowDisclosure.IsPlaceholder(disclosed) ? new DocValue.Redacted() : new DocValue.Shown(format(disclosed), null);
        }
    }
}
