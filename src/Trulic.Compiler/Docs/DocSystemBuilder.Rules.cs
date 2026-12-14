using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static DocRule? Rule(ModuleScope scope, BoundFunctionDecl function, string target)
    {
        // The rule disclosure walk still reads the written body (#1651): it hides what the body reads by name.
        if (function.Written.Body is not { } body)
            return null;
        var disclosure = new RuleDisclosure(scope, function);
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
                    [.. table.InputVars.Select(column => (DocValue)new DocValue.Shown(Expression(column, null), null))],
                    [.. table.Rows.Select((row, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var cells = row.Patterns.Select((pattern, column) =>
                            disclosure.Pattern(pattern, hidden[column], bound)).ToList();
                        return new DocRuleRow(cells, disclosure.Result(row.Result, bound, Expression),
                            Outcome(target, table.Location, BranchSiteKind.Table, ordinal));
                    })]);
            }
            case MatchExpr match:
            {
                var hidden = disclosure.Reads(match.Subject, []);
                return new DocRule.Cases(
                    hidden && !IsNamePath(match.Subject) ? new DocValue.Redacted() : disclosure.Shown(match.Subject, Expression),
                    [.. match.Arms.Select((arm, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var pattern = disclosure.Pattern(arm.Pattern, hidden, bound);
                        return new DocRuleCase(
                            pattern,
                            arm.Guard is null ? null : disclosure.Value(arm.Guard, bound, Expression),
                            disclosure.Result(arm.Body, bound, (node, redacted) => Formatter.FormatArmBody(AstFragmentText.ArmBody(node, redacted))),
                            Outcome(target, match.Location, BranchSiteKind.Match, ordinal));
                    })]);
            }
            case null:
                return new DocRule.Source(disclosure.Result(body, [], (node, redacted) => Formatter.FormatBlock(AstFragmentText.Block((Block)node, redacted))));
            default:
                return new DocRule.Formula(disclosure.Result(returned, [], Expression));
        }
    }

    private static string Expression(AstNode node, ISet<AstNode>? redacted) => Formatter.FormatExpression(AstFragmentText.Expression(node, redacted));

    private static DocOutcomeId Outcome(string target, SourceLocation site, BranchSiteKind kind, int ordinal) =>
        new(target, site.Line, site.Column, kind, ordinal);

    private static bool IsNamePath(AstNode node) => node switch
    {
        IdentifierExpr or QualifiedIdentifierExpr => true,
        MemberAccessExpr member => IsNamePath(member.Object),
        _ => false,
    };

    private static HashSet<string> RedactingReturns(IEnumerable<BoundModule> modules, HashSet<string> redactingTagNames) =>
        new(modules.SelectMany(module => module.DeclarationsOf<BoundFunctionDecl>())
            .Where(function => DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames))
            .Select(function => function.Name), StringComparer.Ordinal);

    private sealed class RuleDisclosure(ModuleScope scope, BoundFunctionDecl function)
    {
        private readonly Context _context = scope.Context;
        private readonly BoundModule _hir = scope.Hir;
        private readonly HashSet<string> _parameters = DocRowDisclosure.RedactingParameters(function, scope.Context.RedactingTagNames);
        private readonly bool _result = DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames);

        private List<int>? ProtectedArguments(CallExpr call) =>
            DocRowDisclosure.ProtectedArguments(call, scope.Analysis, _context.RedactingTagNames);

        public bool Reads(AstNode node, HashSet<string> bound) =>
            ReadsUnder(node, bound.Count == 0 ? _parameters : new HashSet<string>(_parameters.Concat(bound), StringComparer.Ordinal));

        private bool ReadsUnder(AstNode node, HashSet<string> hidden)
        {
            if (DocRowDisclosure.ReadsHiddenAt(node, hidden, _context.RedactingFunctions, _context.TaggedFields))
                return true;
            switch (node)
            {
                case MatchExpr match:
                {
                    if (ReadsUnder(match.Subject, hidden))
                        return true;
                    return match.Arms.Any(arm =>
                    {
                        var inner = With(hidden, Binders(arm.Pattern));
                        return ReadsUnder(arm.Pattern, hidden) || arm.Guard is { } guard && ReadsUnder(guard, inner) || ReadsUnder(arm.Body, inner);
                    });
                }
                case TableExpr table:
                {
                    if (table.InputVars.Any(column => ReadsUnder(column, hidden)))
                        return true;
                    return table.Rows.Any(row =>
                    {
                        var inner = new HashSet<string>(hidden, StringComparer.Ordinal);
                        for (var column = 0; column < row.Patterns.Count && column < table.InputVars.Count; column++)
                        {
                            if (ReadsUnder(row.Patterns[column], hidden))
                                return true;
                            inner.UnionWith(Binders(row.Patterns[column]));
                        }
                        return ReadsUnder(row.Result, inner);
                    });
                }
                default:
                    return AstWalk.Children(node).Any(child => ReadsUnder(child, hidden));
            }
        }

        private static HashSet<string> With(HashSet<string> hidden, HashSet<string> more)
        {
            if (more.Count == 0)
                return hidden;
            var joined = new HashSet<string>(hidden, StringComparer.Ordinal);
            joined.UnionWith(more);
            return joined;
        }

        /// <summary>The names a pattern binds below a field whose tags redact it, or below a case whose spelling the
        /// page redacts.</summary>
        public HashSet<string> Binders(AstNode pattern)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Walk(BoundPattern node)
            {
                var destructures = node.Syntax is CallExpr or ConstructExpr or SomeExpr;
                var spelled = destructures && node.Positions.Any(position => position.Field is null)
                    && _context.TaggedFields.Redacts(node.Syntax);
                foreach (var position in node.Positions)
                {
                    var tagged = position.Field is { } field
                        ? DocRedaction.ShouldRedact(field.Tags, _context.RedactingTagNames)
                        : spelled;
                    if (tagged)
                        names.UnionWith(position.Pattern.Binders.Select(binder => binder.Name));
                    else
                        Walk(position.Pattern);
                }
            }
            if (_hir.Pattern(pattern) is { } bound)
                Walk(bound);
            return names;
        }

        public DocValue Pattern(AstNode pattern, bool hidden, HashSet<string> bound)
        {
            if (pattern is IdentifierExpr { Name: "_" })
                return Shown(pattern, Pattern);
            if (hidden)
            {
                bound.UnionWith(_hir.Pattern(pattern)?.Binders.Select(binder => binder.Name) ?? []);
                return new DocValue.Redacted();
            }
            bound.UnionWith(Binders(pattern));
            return Shown(pattern, Pattern);
        }

        private static string Pattern(AstNode pattern, ISet<AstNode>? redacted) => Formatter.FormatPattern(AstFragmentText.Pattern(pattern, redacted));

        public DocValue Result(AstNode node, HashSet<string> bound, Func<AstNode, ISet<AstNode>?, string> format) =>
            _result ? new DocValue.Redacted() : Value(node, bound, format);

        public DocValue Value(AstNode node, HashSet<string> bound, Func<AstNode, ISet<AstNode>?, string> format) =>
            Reads(node, bound) ? new DocValue.Redacted() : Shown(node, format);

        public DocValue Shown(AstNode node, Func<AstNode, ISet<AstNode>?, string> format)
        {
            var redacted = _context.TaggedFields.CollectRedacted(node, ProtectedArguments);
            return redacted is not null && redacted.Contains(node) ? new DocValue.Redacted() : new DocValue.Shown(format(node, redacted), null);
        }
    }
}
