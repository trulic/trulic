using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static DocRule? Rule(ModuleScope scope, FunctionDecl function, string target)
    {
        if (function.Body is not { } body)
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
                    [.. table.InputVars.Select(column => (DocValue)new DocValue.Shown(Formatter.FormatExpression(column), null))],
                    [.. table.Rows.Select((row, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var cells = row.Patterns.Select((pattern, column) =>
                            disclosure.Pattern(pattern, scope.Analysis.Typed.TypeOf(table.InputVars[column]), hidden[column], bound)).ToList();
                        return new DocRuleRow(cells, disclosure.Result(row.Result, bound, Expression),
                            Outcome(target, table.Location, BranchSiteKind.Table, ordinal));
                    })]);
            }
            case MatchExpr match:
            {
                var hidden = disclosure.Reads(match.Subject, []);
                var subject = scope.Analysis.Typed.TypeOf(match.Subject);
                return new DocRule.Cases(
                    hidden && !IsNamePath(match.Subject) ? new DocValue.Redacted() : disclosure.Shown(match.Subject, Expression),
                    [.. match.Arms.Select((arm, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var pattern = disclosure.Pattern(arm.Pattern, subject, hidden, bound);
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

    private static bool IsNamePath(AstNode node) => node switch
    {
        IdentifierExpr or QualifiedIdentifierExpr => true,
        MemberAccessExpr member => IsNamePath(member.Object),
        _ => false,
    };

    private static HashSet<string> RedactingReturns(IReadOnlyList<ModuleDecl> modules, HashSet<string> redactingTagNames) =>
        new(modules.SelectMany(module => module.Declarations.OfType<FunctionDecl>())
            .Where(function => DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames))
            .Select(function => function.Name), StringComparer.Ordinal);

    private sealed class RuleDisclosure(ModuleScope scope, FunctionDecl function)
    {
        private readonly Context _context = scope.Context;
        private readonly ModuleAnalysis _analysis = scope.Analysis;
        private readonly HashSet<string> _parameters = DocRowDisclosure.RedactingParameters(function, scope.Context.RedactingTagNames);
        private readonly bool _result = DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames);

        public bool Reads(AstNode node, HashSet<string> bound) =>
            ReadsUnder(node, bound.Count == 0 ? _parameters : new HashSet<string>(_parameters.Concat(bound), StringComparer.Ordinal));

        private bool ReadsUnder(AstNode node, HashSet<string> hidden)
        {
            if (DocRowDisclosure.ReadsHiddenAt(node, hidden, _context.RedactingFunctions))
                return true;
            switch (node)
            {
                case MatchExpr match:
                {
                    if (ReadsUnder(match.Subject, hidden))
                        return true;
                    var subject = _analysis.Typed.TypeOf(match.Subject);
                    return match.Arms.Any(arm =>
                    {
                        var inner = With(hidden, Binders(arm.Pattern, subject));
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
                            inner.UnionWith(Binders(row.Patterns[column], _analysis.Typed.TypeOf(table.InputVars[column])));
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

        public HashSet<string> Binders(AstNode pattern, BoundType? slot)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Walk(AstNode node, BoundType? at)
            {
                var below = PatternPositions.Below(node, at, null, _analysis);
                var destructures = node is CallExpr or ConstructExpr or SomeExpr;
                var spelled = destructures && below.Any(position => position.Field is null)
                    && DocTaggedFields.Current is { } fields && !ReferenceEquals(fields.Redact(node), node);
                foreach (var position in below)
                {
                    var tagged = position.Field is { } field
                        ? DocRedaction.ShouldRedact(field.Tags, _context.RedactingTagNames)
                        : spelled;
                    if (tagged)
                        names.UnionWith(ExpressionTypes.ArmBindingIdentifiers(position.Node).Select(binder => binder.Name));
                    else
                        Walk(position.Node, position.Slot);
                }
            }
            Walk(pattern, _analysis.Typed.PatternSlotOf(pattern) ?? slot);
            return names;
        }

        public DocValue Pattern(AstNode pattern, BoundType? slot, bool hidden, HashSet<string> bound)
        {
            if (pattern is IdentifierExpr { Name: "_" })
                return Shown(pattern, Formatter.FormatPattern);
            if (hidden)
            {
                bound.UnionWith(ExpressionTypes.ArmBindingIdentifiers(pattern).Select(binder => binder.Name));
                return new DocValue.Redacted();
            }
            bound.UnionWith(Binders(pattern, slot));
            return Shown(pattern, Formatter.FormatPattern);
        }

        public DocValue Result(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            _result ? new DocValue.Redacted() : Value(node, bound, format);

        public DocValue Value(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            Reads(node, bound) ? new DocValue.Redacted() : Shown(node, format);

        public DocValue Shown(AstNode node, Func<AstNode, string> format)
        {
            var disclosed = DocTaggedFields.Current?.Redact(node, scope.ProtectedArguments) ?? node;
            return DocRowDisclosure.IsPlaceholder(disclosed) ? new DocValue.Redacted() : new DocValue.Shown(format(disclosed), null);
        }
    }
}
