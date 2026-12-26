using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    /// <summary>Tells for a function of <paramref name="modules"/> whether its page hides a part of its body: the rule has a
    /// redacted value, or the page withholds the source and has no rule for the body.</summary>
    internal static Func<BoundModule, BoundFunctionDecl, bool> HidesBody(IReadOnlyList<BoundModule> modules, TrulicProjectConfig? config)
    {
        var context = new Context([.. modules.Select(module => module.Syntax)], DocInferredTypes.None, new Dictionary<string, int>(),
            modules, config ?? TrulicProjectConfig.Empty, new DocRunFacts());
        return (module, function) =>
        {
            var scope = new ModuleScope(context, module);
            var target = scope.TargetOf(function.Name);
            return context.Withheld.Contains(module.Name) && (context.Redaction.Implementations.Contains(target)
                || Rule(scope, function, target) is not { } rule || Values(rule).Any(value => value is not DocValue.Shown { Text: var text }
                    || text.Contains(DocRedaction.Placeholder)));
        };

        static IEnumerable<DocValue> Values(DocRule rule) => rule.Steps.Select(step => step.Value).Concat(rule switch
        {
            DocRule.Formula formula => [formula.Text],
            DocRule.Conditional conditional => [conditional.Condition, conditional.Then, conditional.Else],
            DocRule.Table table => table.Columns.Concat(table.Rows.SelectMany(row => row.Cells.Append(row.Result))),
            DocRule.Cases cases => cases.Arms.SelectMany(arm => new[] { arm.Pattern, arm.Guard, arm.Result }).OfType<DocValue>().Prepend(cases.Subject),
            DocRule.Source source => [source.Body],
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule.GetType().Name, "not a rule kind"),
        });
    }

    private static DocRule? Rule(ModuleScope scope, BoundFunctionDecl function, string target)
    {
        if (function.Body is not { } body)
            return null;
        var disclosure = new RuleDisclosure(scope, function);
        var count = 0;
        while (count < body.Statements.Length && body.Statements[count] is BoundLet step)
        {
            if (HirWalk.DescendantsAndSelf(step.Value).Any(node => node is BoundMatch or BoundTable or BoundConditional or BoundBlock)
                || scope.HasEffect(step))
                return scope.Context.Embeds(scope.Name) ? new DocRule.Source(disclosure.Result(body, [], ModuleScope.FormatBlock)) : null;
            disclosure.Bind(step);
            count++;
        }
        var tail = count == 0 ? body : body with { Statements = body.Statements.RemoveRange(0, count) };
        var result = ResultRule(tail, disclosure, target);
        if (result is null)
            return scope.Context.Embeds(scope.Name) ? new DocRule.Source(disclosure.Result(body, [], ModuleScope.FormatBlock)) : null;
        return count == 0 ? result : result with { Steps = disclosure.Steps(body, count) };
    }

    private static DocRule? ResultRule(BoundBlock body, RuleDisclosure disclosure, string target)
    {
        var returned = body switch
        {
            { Statements.Length: 0, Result: { } trailing } => trailing,
            { Statements: [BoundReturn only], Result: null } => only.Value,
            { Statements: [BoundExpressionStatement { Expression: var statement }], Result: null }
                when HirBinder.Unwrap(statement) is BoundMatch match => match with { Arms = [.. match.Arms.Select(ReturnedValue)] },
            _ => null,
        };
        if (returned is null && TwoWayReturn(body) is var (decision, whenTrue, otherwise))
            return Conditional(decision.Condition, whenTrue, otherwise, decision.Location);

        DocRule.Conditional Conditional(BoundExpr condition, BoundExpr yes, BoundExpr no, SourceLocation site)
        {
            var shown = disclosure.Value(condition, [], ModuleScope.FormatExpression);
            return new DocRule.Conditional(shown,
                disclosure.Result(yes, [], ModuleScope.FormatExpression),
                disclosure.Result(no, [], ModuleScope.FormatExpression),
                Outcome(target, site, BranchSiteKind.If, 1),
                Outcome(target, site, BranchSiteKind.If, 0))
            {
                Test = shown is DocValue.Shown ? ParameterTest(condition) : null,
                HasLiteralBranches = HirBinder.Unwrap(yes) is BoundLiteral && HirBinder.Unwrap(no) is BoundLiteral,
            };
        }

        switch (returned is null ? null : HirBinder.Unwrap(returned))
        {
            case BoundConditional conditional:
                return Conditional(conditional.Condition, conditional.Then, conditional.Else, conditional.DecisionLocation);
            case BoundTable table:
            {
                var hidden = table.Inputs.Select(column => disclosure.Reads(column, [])).ToArray();
                return new DocRule.Table(
                    [.. table.Inputs.Select(column => disclosure.Shown(column, ModuleScope.FormatExpression))],
                    [.. table.Rows.Select((row, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var cells = row.Patterns.Select((pattern, column) =>
                            disclosure.Pattern(pattern, hidden[column], bound)).ToList();
                        return new DocRuleRow(cells, disclosure.Result(row.Result, bound, ModuleScope.FormatArmBody),
                            Outcome(target, table.Location, BranchSiteKind.Table, ordinal));
                    })]);
            }
            case BoundMatch match:
            {
                var hidden = disclosure.Reads(match.Subject, []);
                return new DocRule.Cases(
                    hidden && !IsNamePath(match.Subject) ? disclosure.Hide(match.Subject) : disclosure.Shown(match.Subject, ModuleScope.FormatExpression),
                    [.. match.Arms.Select((arm, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var pattern = disclosure.Pattern(arm.Pattern, hidden, bound);
                        return new DocRuleCase(
                            pattern,
                            arm.Guard is null ? null : disclosure.Value(arm.Guard, bound, ModuleScope.FormatExpression),
                            disclosure.Result(arm.Body, bound, ModuleScope.FormatArmBody),
                            Outcome(target, match.Location, BranchSiteKind.Match, ordinal));
                    })]);
            }
            case null:
                return null;
            default:
                return new DocRule.Formula(disclosure.Result(returned!, [], ModuleScope.FormatExpression));
        }
    }

    /// <summary>The <c>if</c> and the two values of a body written <c>if (c) { return a } else { return b }</c> or
    /// <c>if (c) { return a } return b</c>; null for any other body.</summary>
    private static (BoundIf Decision, BoundExpr WhenTrue, BoundExpr Otherwise)? TwoWayReturn(BoundBlock body)
    {
        static BoundExpr? Returned(BoundBlock? block) =>
            block is { Statements: [BoundReturn returned], Result: null } ? returned.Value : null;
        return body switch
        {
            { Statements: [BoundIf { Else: { } otherwise } decision], Result: null }
                when Returned(decision.Then) is { } whenTrue && Returned(otherwise) is { } value => (decision, whenTrue, value),
            { Statements: [BoundIf { Else: null } decision, BoundReturn after], Result: null }
                when Returned(decision.Then) is { } whenTrue => (decision, whenTrue, after.Value),
            _ => null,
        };
    }

    /// <summary>A statement <c>match</c> arm whose body only returns a value, with that value as its body.</summary>
    private static BoundMatchArm ReturnedValue(BoundMatchArm arm) =>
        HirBinder.Unwrap(arm.Body) is BoundBlock { Statements: [BoundReturn returned], Result: null }
            ? arm with { Body = returned.Value }
            : arm;

    private static DocParameterTest? ParameterTest(BoundExpr condition)
    {
        switch (condition)
        {
            case BoundParameterReference { Type.Identity: BoundTypeIdentity.BuiltIn("Boolean") } flag:
                return new(flag.Name, DocComparison.Equal, "true");
            case BoundUnary { Operator: "!", Operand: BoundParameterReference { Type.Identity: BoundTypeIdentity.BuiltIn("Boolean") } flag }:
                return new(flag.Name, DocComparison.Equal, "false");
            case BoundBinary { Operator: ">" or ">=" or "<" or "<=" or "==" or "!=" } binary:
                var op = Comparison(binary.Operator);
                return (binary.Left, binary.Right) switch
                {
                    (BoundParameterReference p, var n) => Numeric(p, op, n),
                    (var n, BoundParameterReference p) => Numeric(p, op switch
                    {
                        DocComparison.Greater => DocComparison.Less,
                        DocComparison.GreaterOrEqual => DocComparison.LessOrEqual,
                        DocComparison.Less => DocComparison.Greater,
                        DocComparison.LessOrEqual => DocComparison.GreaterOrEqual,
                        _ => op,
                    }, n),
                    _ => null,
                };
            default:
                return null;
        }

        static DocParameterTest? Numeric(BoundParameterReference parameter, DocComparison op, BoundExpr value)
        {
            if (parameter.Type?.Identity is not BoundTypeIdentity.BuiltIn("Integer" or "Decimal" or "Rational"))
                return null;
            var (sign, operand) = value is BoundUnary { Operator: "-", Operand: var magnitude }
                ? ("-", magnitude) : ("", value);
            return operand is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal
                ? new(parameter.Name, op, sign + literal.Value) : null;
        }
    }

    private static DocOutcomeId Outcome(string target, SourceLocation site, BranchSiteKind kind, int ordinal) =>
        new(target, site.Line, site.Column, kind, ordinal);

    private static bool IsNamePath(BoundExpr node) => HirBinder.Unwrap(node) switch
    {
        BoundReference { SelfObject: null } or BoundPath => true,
        BoundReference { SelfObject: { } self } => IsNamePath(self),
        BoundMemberAccess member => IsNamePath(member.Object),
        _ => false,
    };

    private sealed class RuleDisclosure(ModuleScope scope, BoundFunctionDecl function)
    {
        private readonly DocRedaction _redaction = scope.Context.Redaction;
        private readonly ModuleScope _scope = scope;
        private HashSet<SyntaxNode>? _redacted = scope.Context.Redaction.HiddenExpressions(scope.Hir, function.Body!);
        private readonly HashSet<string> _hidden = DocRowDisclosure.RedactingParameters(function, scope.Context.Redaction.Tags);
        private readonly bool _result = DocRedaction.ShouldRedact(function.ReturnTags, scope.Context.Redaction.Tags);

        public void Bind(BoundLet step)
        {
            if (!Reads(step.Value, [])) return;
            _hidden.Add(step.Name);
            (_redacted ??= []).Add(step.Value.Syntax);
        }

        public DocValue.Redacted Hide(BoundNode node)
        {
            (_redacted ??= []).Add(node.Syntax);
            return new DocValue.Redacted();
        }

        public List<DocRuleStep> Steps(BoundBlock body, int count)
        {
            // A public literal can supply the other side of a protected comparison.
            if (_redacted is not null)
                DocRedaction.HideCalculations(_scope.Hir, _redacted);
            var steps = new List<DocRuleStep>(count);
            for (var i = 0; i < count; i++)
            {
                var step = (BoundLet)body.Statements[i];
                steps.Add(new(step.Name, step.Annotation?.Spelling, Shown(step.Value, ModuleScope.FormatExpression)));
            }
            return steps;
        }

        public bool Reads(BoundNode node, HashSet<string> bound) =>
            ReadsUnder(node, bound.Count == 0 ? _hidden : new HashSet<string>(_hidden.Concat(bound), StringComparer.Ordinal));

        private bool ReadsUnder(BoundNode node, HashSet<string> hidden)
        {
            if (DocRowDisclosure.ReadsHiddenAt(node, hidden, _redaction.Results, _scope.Hir, _redaction.Fields))
                return true;
            switch (node)
            {
                case BoundMatch match:
                {
                    if (ReadsUnder(match.Subject, hidden))
                        return true;
                    return match.Arms.Any(arm =>
                    {
                        var inner = With(hidden, Binders(arm.Pattern));
                        return ReadsUnder(arm.Pattern, hidden)
                            || (arm.Guard is { } guard && ReadsUnder(guard, inner))
                            || ReadsUnder(arm.Body, inner);
                    });
                }
                case BoundTable table:
                {
                    if (table.Inputs.Any(column => ReadsUnder(column, hidden)))
                        return true;
                    return table.Rows.Any(row =>
                    {
                        var inner = new HashSet<string>(hidden, StringComparer.Ordinal);
                        for (var column = 0; column < row.Patterns.Length && column < table.Inputs.Length; column++)
                        {
                            if (ReadsUnder(row.Patterns[column], hidden))
                                return true;
                            inner.UnionWith(Binders(row.Patterns[column]));
                        }
                        return ReadsUnder(row.Result, inner);
                    });
                }
                default:
                    return HirWalk.Children(node).Any(child => ReadsUnder(child, hidden));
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
        public HashSet<string> Binders(BoundPattern pattern)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Walk(BoundPattern node)
            {
                var destructures = node is BoundVariantPattern { Head: not null } or BoundRecordPattern or BoundSomePattern;
                var spelled = destructures && node.Positions.Any(position => position.Field is null)
                    && _redaction.Fields.Redacts(node);
                foreach (var position in node.Positions)
                {
                    var tagged = position.Field is { } field
                        ? field.Tags.Any(tag => tag.Name is { } tagName && _redaction.Tags.Contains(tagName))
                        : spelled;
                    if (tagged)
                        names.UnionWith(position.Pattern.Binders.Select(binder => binder.Name));
                    else
                        Walk(position.Pattern);
                }
            }
            Walk(pattern);
            return names;
        }

        public DocValue Pattern(BoundPattern pattern, bool hidden, HashSet<string> bound)
        {
            if (pattern is BoundWildcardPattern)
                return Shown(pattern, ModuleScope.FormatPattern);
            if (hidden)
            {
                bound.UnionWith(pattern.Binders.Select(binder => binder.Name));
                return new DocValue.Redacted();
            }
            bound.UnionWith(Binders(pattern));
            return Shown(pattern, ModuleScope.FormatPattern);
        }

        public DocValue Result(BoundNode node, HashSet<string> bound, Func<BoundNode, ISet<SyntaxNode>?, string> format) =>
            _result ? Hide(node) : Value(node, bound, format);

        public DocValue Value(BoundNode node, HashSet<string> bound, Func<BoundNode, ISet<SyntaxNode>?, string> format) =>
            Reads(node, bound) ? Hide(node) : Shown(node, format);

        public DocValue Shown(BoundNode node, Func<BoundNode, ISet<SyntaxNode>?, string> format)
            => _redacted?.Contains(node.Syntax) == true
                || !_scope.Context.Embeds(_scope.Name) && HirWalk.DescendantsAndSelf(node).Any(n => n is BoundBlock { Form: BoundBlockForm.Block })
                ? new DocValue.Redacted()
                : new DocValue.Shown(format(node, _redacted), null);
    }
}
