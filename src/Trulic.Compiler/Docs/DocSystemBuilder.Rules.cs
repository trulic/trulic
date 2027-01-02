using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static IReadOnlyList<DocOperation> OperationsOf(ModuleScope scope, BoundFunctionDecl function)
    {
        if (function.Body is not { } body)
            return [];
        var analysis = scope.Hir.Analysis;
        SortedDictionary<string, DocOperation>? operations = null;
        void Record(string name)
        {
            var behavior = name switch
            {
                "Set" => "A set keeps one copy of each value in ascending order.",
                "Set.Values" => "The list contains each value once in ascending order.",
                "Set.Length" => "The count includes each distinct value once.",
                "Set.contains" => "The result is true if the set contains the value.",
                "Set.add" => "The result includes the value once, even if it was already present.",
                "Set.remove" => "The result excludes the value, even if it was absent.",
                "Set.union" => "The result contains each value in either set once.",
                "Set.intersect" => "The result contains only values in both sets.",
                "Set.except" => "The result contains only values in the first set that the second set lacks.",
                "Set.isSubsetOf" => "The result is true if the second set contains every value in the first.",
                "List.Range" => "A nonpositive count gives an empty list. More than 1,000,000 items or an integer overflow gives None.",
                "List.concat" => "The left list comes first. The result keeps duplicates.",
                "List.zip" => "Unequal lengths give None. Equal lengths give one result per pair, in input order.",
                "List.groupBy" => "Groups follow key order. Each group keeps input order.",
                "Map.Entries" => "Each MapEntry holds its Key and Value. Entries follow ascending key order.",
                "List.indexOf" => "The first match gives its zero-based position. No match gives None.",
                "String.indexOf" => "The first match gives its zero-based position in code points. No match gives None.",
                "Integer.tryParse" => "An optional sign and ASCII digits must fit an Integer. Other inputs give None.",
                "Decimal.tryParse" => "An optional sign, ASCII digits and an optional decimal fraction must fit a Decimal exactly. Other inputs give None.",
                "String.IsAsciiDigit" or "String.IsAsciiLetter" or "String.IsAsciiLetterOrDigit" or "String.IsAsciiHexDigit" =>
                    "The text must contain exactly one character of this class.",
                _ => null,
            };
            if (behavior is not null)
                (operations ??= new(StringComparer.Ordinal))[name] = new DocOperation(name, behavior);
        }

        string QualifiedName(BoundType? owner, string member)
        {
            var resolved = owner is null ? null : analysis.ResolveBaseType(owner)?.Base ?? owner;
            return resolved?.Identity is BoundTypeIdentity.BuiltIn builtIn
                ? builtIn.Name + "." + member
                : member;
        }

        foreach (var node in HirWalk.DescendantsAndSelf(body))
        {
            switch (node)
            {
                case BoundSet:
                    Record("Set");
                    break;
                case BoundMemberAccess member:
                    if (member.Object.Type is { } receiver
                        && analysis.ResolveBaseType(receiver) is { Base.Identity: BoundTypeIdentity.BuiltIn builtIn } resolved
                        && !(resolved.AliasHops > 0 && member.Member == "Value" && !MapEntry.Is(resolved.Base))
                        && !analysis.DeclaresMember(receiver, member.Member))
                    {
                        Record(builtIn.Name + "." + member.Member);
                    }
                    break;
                case BoundCall call:
                    switch (call.Target)
                    {
                        case BoundIntrinsicSymbol intrinsic when HirBinder.Unwrap(call.Callee) is BoundMemberAccess { Symbol: BoundIntrinsicSymbol } method:
                            Record(QualifiedName(call.ReceiverType ?? method.Object.Type, intrinsic.Name));
                            break;
                        case BoundIntrinsicSymbol intrinsic:
                            Record(QualifiedName(call.ReceiverType, intrinsic.Name));
                            break;
                        case BoundMemberSymbol member:
                            Record(QualifiedName(member.Owner ?? call.ReceiverType, member.Name));
                            break;
                    }
                    break;
            }
        }
        return operations is null ? [] : [.. operations.Values];
    }

    private static DocRule? Rule(ModuleScope scope, BoundFunctionDecl function, string target)
    {
        if (function.Body is not { } body)
            return null;
        var disclosure = new PageRule(scope, function);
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

    private static DocRule? ResultRule(BoundBlock body, PageRule disclosure, string target)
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
                disclosure.BindFoldResults(match);
                var hidden = disclosure.Reads(match.Subject, []);
                return new DocRule.Cases(
                    hidden && !RuleDisclosure.IsNamePath(match.Subject) ? disclosure.Hide(match.Subject) : disclosure.Shown(match.Subject, ModuleScope.FormatExpression),
                    [.. match.Arms.Select((arm, ordinal) =>
                    {
                        var bound = new HashSet<string>(StringComparer.Ordinal);
                        var pattern = disclosure.Pattern(arm.Pattern, hidden, bound);
                        return new DocRuleCase(
                            pattern,
                            arm.Guard is null ? null : disclosure.Value(arm.Guard, bound, ModuleScope.FormatExpression),
                            disclosure.Result(arm.Body, bound, ModuleScope.FormatArmBody),
                            Outcome(target, match.Location, BranchSiteKind.Match, ordinal));
                    })]) { IsFold = match.IsFold };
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

    /// <summary>The <see cref="RuleDisclosure"/> of <paramref name="function"/> as the values of a page.</summary>
    private sealed class PageRule(ModuleScope scope, BoundFunctionDecl function)
    {
        private readonly RuleDisclosure _rule = new(scope.Context.Redaction, scope.Hir, function);

        public void Bind(BoundLet step) => _rule.Bind(step);
        public void BindFoldResults(BoundMatch match) => _rule.BindFoldResults(match, []);

        public DocValue.Redacted Hide(BoundNode node)
        {
            _rule.Hide(node);
            return new DocValue.Redacted();
        }

        public List<DocRuleStep> Steps(BoundBlock body, int count)
        {
            _rule.HideCalculations();
            var steps = new List<DocRuleStep>(count);
            for (var i = 0; i < count; i++)
            {
                var step = (BoundLet)body.Statements[i];
                steps.Add(new(step.Name, step.Annotation?.Spelling, Shown(step.Value, ModuleScope.FormatExpression)));
            }
            return steps;
        }

        public bool Reads(BoundNode node, HashSet<string> bound) => _rule.Reads(node, bound);

        public DocValue Pattern(BoundPattern pattern, bool hidden, HashSet<string> bound) =>
            _rule.HidesPattern(pattern, hidden, bound) ? new DocValue.Redacted() : Shown(pattern, ModuleScope.FormatPattern);

        public DocValue Result(BoundNode node, HashSet<string> bound, Func<BoundNode, ISet<SyntaxNode>?, string> format) =>
            _rule.HidesResults ? Hide(node) : Value(node, bound, format);

        public DocValue Value(BoundNode node, HashSet<string> bound, Func<BoundNode, ISet<SyntaxNode>?, string> format) =>
            Reads(node, bound) ? Hide(node) : Shown(node, format);

        public DocValue Shown(BoundNode node, Func<BoundNode, ISet<SyntaxNode>?, string> format)
            => _rule.Hidden?.Contains(node.Syntax) == true
                || !scope.Context.Embeds(scope.Name) && HirWalk.DescendantsAndSelf(node).Any(n => n is BoundBlock { Form: BoundBlockForm.Block })
                ? new DocValue.Redacted()
                : new DocValue.Shown(format(node, _rule.Hidden), null);
    }
}
