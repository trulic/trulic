using Trulic.Compiler.Analysis;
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
    /// What a rule shows of a function's body (ADR-0017). A cell is
    /// <see cref="DocValue.Redacted"/> when it reads a hidden value: a
    /// redacting parameter, a name a pattern binds at a declared field that
    /// carries a redacting tag (<see cref="PatternPositions"/>) or below a
    /// hidden subject, in every <c>match</c> and <c>table</c> it holds, a tagged
    /// member, or a function whose return carries one. A result of a function
    /// whose return is hidden is redacted too. Any other cell reads as the
    /// placeholder the values written at a tagged field and the arguments
    /// passed to a redacting parameter (<see cref="ModuleAnalysis.CallParameterSlots"/>).
    /// </summary>
    private sealed class RuleDisclosure(ModuleScope scope, FunctionDecl function)
    {
        private readonly Context _context = scope.Context;
        private readonly ModuleAnalysis _analysis = scope.Analysis;
        private readonly HashSet<string> _parameters = DocRowDisclosure.RedactingParameters(function, scope.Context.RedactingTagNames);
        private readonly bool _result = DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames);

        /// <summary>Whether <paramref name="node"/> reads a hidden value, with
        /// the names in <paramref name="bound"/> hidden besides the redacting
        /// parameters.</summary>
        public bool Reads(AstNode node, HashSet<string> bound) =>
            ReadsUnder(node, bound.Count == 0 ? _parameters : new HashSet<string>(_parameters.Concat(bound), StringComparer.Ordinal));

        private bool ReadsUnder(AstNode node, HashSet<string> hidden)
        {
            if (DocRowDisclosure.ReadsHiddenAt(node, hidden, _context.RedactingFunctions) || PassesReceiverToHiddenSlot(node))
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

        /// <summary>
        /// The names <paramref name="pattern"/>, matched against a value of
        /// <paramref name="slot"/>, binds at a hidden position: at or below a
        /// declared field that carries a redacting tag. Where the binder
        /// cannot name the field of a payload position, a position the docs
        /// already hide by the field's name (<see cref="DocTaggedFields"/>)
        /// hides what it binds.
        /// </summary>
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

        /// <summary>A pattern matched against a value of <paramref name="slot"/>.
        /// When the value is <paramref name="hidden"/>, any pattern but
        /// <c>_</c> is redacted and every name it binds joins
        /// <paramref name="bound"/>; otherwise the names it binds at a hidden
        /// position join it.</summary>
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

        /// <summary>A result of the function, hidden when its return is.</summary>
        public DocValue Result(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            _result ? new DocValue.Redacted() : Value(node, bound, format);

        /// <summary>A cell, hidden when it reads a hidden value.</summary>
        public DocValue Value(AstNode node, HashSet<string> bound, Func<AstNode, string> format) =>
            Reads(node, bound) ? new DocValue.Redacted() : Shown(node, format);

        /// <summary><paramref name="node"/> as the page shows it, with the
        /// values at tagged fields and the arguments at redacting parameters
        /// read as the placeholder.</summary>
        public DocValue Shown(AstNode node, Func<AstNode, string> format)
        {
            var disclosed = DocTaggedFields.Current?.Redact(node, scope.ProtectedArguments) ?? node;
            return DocRowDisclosure.IsPlaceholder(disclosed) ? new DocValue.Redacted() : new DocValue.Shown(format(disclosed), null);
        }

        /// <summary>
        /// Whether <paramref name="node"/> is a call with its receiver written
        /// first (<c>v.Check()</c>) whose function takes that receiver at a
        /// redacting parameter. The receiver is part of the call's target, so
        /// no argument can be replaced: the cell hides.
        /// </summary>
        private bool PassesReceiverToHiddenSlot(AstNode node)
        {
            if (node is not CallExpr call || _analysis.CallParameterSlots(call.Target) is not null)
                return false;
            var name = call.Target switch
            {
                MemberAccessExpr member => member.MemberName,
                QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified => qualified.Parts[^1],
                _ => null,
            };
            return name is not null
                && _analysis.CallParameterSlots(new IdentifierExpr(name, call.Target.Location)) is { Count: > 0 } slots
                && slots.Count == call.Arguments.Count + 1
                && slots[0] is { } receiver
                && DocRedaction.ShouldRedact(receiver.Tags, _context.RedactingTagNames);
        }
    }
}
