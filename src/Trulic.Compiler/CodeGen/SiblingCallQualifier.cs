using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class SiblingCallQualifier
{
    internal readonly struct Context
    {
        public Context(
            ISet<string> localFunctions, ISet<string> variantNames, string functionsClass,
            Func<AstNode, int, IEnumerable<string>> armBinders, Func<AstNode, bool>? callsFunction = null)
        {
            LocalFunctions = localFunctions;
            VariantNames = variantNames;
            FunctionsClass = functionsClass;
            ArmBinders = armBinders;
            CallsFunction = callsFunction;
        }

        public ISet<string> LocalFunctions { get; }
        public ISet<string> VariantNames { get; }
        public string FunctionsClass { get; }

        /// <summary>The names the arm or row at an index of a <c>match</c> or <c>table</c> binds.</summary>
        public Func<AstNode, int, IEnumerable<string>> ArmBinders { get; }

        public Func<AstNode, bool>? CallsFunction { get; }

        public static Context For(
            ModuleDecl module, VariantDomainIndex visibleDomains, string functionsClass,
            Func<AstNode, int, IEnumerable<string>> armBinders, Func<AstNode, bool>? callsFunction = null)
        {
            var functions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var decl in module.Declarations)
                if (decl is FunctionDecl f)
                    functions.Add(f.Name);
            var variants = new HashSet<string>(StringComparer.Ordinal);
            foreach (var domain in visibleDomains.Domains)
                foreach (var variant in domain.EffectiveVariants)
                    variants.Add(variant.Name);
            return new Context(functions, variants, functionsClass, armBinders, callsFunction);
        }
    }

    public static VerifyAssertion RewriteRow(VerifyAssertion assertion, in Context ctx)
    {
        var inputs = RewriteAll(assertion.Inputs, ctx, EmptyShadow);
        var expected = RewriteExpectation(assertion.Expected, ctx);
        return ReferenceEquals(inputs, assertion.Inputs) && ReferenceEquals(expected, assertion.Expected)
            ? assertion
            : assertion with { Inputs = inputs, Expected = expected };
    }

    public static VerifyAssertion RewriteTransitionRow(VerifyAssertion assertion, in Context ctx)
    {
        var inputs = assertion.Inputs;
        if (inputs.Count > 0 && inputs[0] is CallExpr call)
        {
            var arguments = RewriteAll(call.Arguments, ctx, EmptyShadow);
            if (!ReferenceEquals(arguments, call.Arguments))
            {
                var next = new List<AstNode>(inputs) { [0] = call with { Arguments = arguments } };
                inputs = next;
            }
        }
        var expected = RewriteExpectation(assertion.Expected, ctx);
        return ReferenceEquals(inputs, assertion.Inputs) && ReferenceEquals(expected, assertion.Expected)
            ? assertion
            : assertion with { Inputs = inputs, Expected = expected };
    }

    private static VerifyExpectation RewriteExpectation(VerifyExpectation expected, in Context ctx)
    {
        var equality = expected.EqualityValue is null
            ? null
            : Rewrite(expected.EqualityValue, ctx, EmptyShadow);
        var emits = expected.EmitsValues is null
            ? null
            : RewriteAll(expected.EmitsValues, ctx, EmptyShadow);
        var rejects = expected.RejectsValue is null
            ? null
            : RewriteRejection(expected.RejectsValue, ctx);

        IReadOnlyList<VerifyPatternItem>? items = expected.PatternItems;
        if (items is not null)
        {
            List<VerifyPatternItem>? rewrittenItems = null;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Field is { } field)
                {
                    var value = Rewrite(field.Value, ctx, EmptyShadow);
                    if (!ReferenceEquals(value, field.Value))
                    {
                        rewrittenItems ??= new List<VerifyPatternItem>(items);
                        rewrittenItems[i] = item with { Field = field with { Value = value } };
                    }
                }
            }
            if (rewrittenItems is not null)
                items = rewrittenItems;
        }

        return ReferenceEquals(equality, expected.EqualityValue)
               && ReferenceEquals(emits, expected.EmitsValues)
               && ReferenceEquals(items, expected.PatternItems)
               && ReferenceEquals(rejects, expected.RejectsValue)
            ? expected
            : expected with
            {
                EqualityValue = equality,
                EmitsValues = emits,
                PatternItems = items,
                RejectsValue = rejects,
            };
    }

    private static AstNode RewriteRejection(AstNode value, in Context ctx)
    {
        var below = new Context(ctx.LocalFunctions, NoVariantNames, ctx.FunctionsClass, ctx.ArmBinders, ctx.CallsFunction);

        switch (value)
        {
            case IdentifierExpr or QualifiedIdentifierExpr:
                return value;

            case CallExpr call:
            {
                var arguments = RewritePayloadValues(call.Arguments, below);
                return ReferenceEquals(arguments, call.Arguments)
                    ? value
                    : call with { Arguments = arguments };
            }

            case ConstructExpr construct:
            {
                List<FieldAssignment>? rewritten = null;
                for (var i = 0; i < construct.Assignments.Count; i++)
                {
                    var assignment = construct.Assignments[i];
                    var rewrite = RewritePayloadValue(assignment.Value, below);
                    if (ReferenceEquals(rewrite, assignment.Value))
                        continue;
                    rewritten ??= new List<FieldAssignment>(construct.Assignments);
                    rewritten[i] = assignment with { Value = rewrite };
                }
                return rewritten is null ? value : construct with { Assignments = rewritten };
            }

            default:
                return value;
        }
    }

    private static AstNode RewritePayloadValue(AstNode value, in Context below) =>
        value switch
        {
            IdentifierExpr => value,
            CallExpr { Target: IdentifierExpr } call =>
                RewriteAll(call.Arguments, below, EmptyShadow) is var arguments
                && !ReferenceEquals(arguments, call.Arguments)
                    ? call with { Arguments = arguments }
                    : value,
            _ => Rewrite(value, below, EmptyShadow),
        };

    private static IReadOnlyList<AstNode> RewritePayloadValues(
        IReadOnlyList<AstNode> values, in Context below)
    {
        List<AstNode>? rewritten = null;
        for (var i = 0; i < values.Count; i++)
        {
            var rewrite = RewritePayloadValue(values[i], below);
            if (ReferenceEquals(rewrite, values[i]))
                continue;
            rewritten ??= new List<AstNode>(values);
            rewritten[i] = rewrite;
        }
        return rewritten ?? values;
    }

    private static readonly ISet<string> NoVariantNames =
        new HashSet<string>(StringComparer.Ordinal);

    private static readonly ISet<string> EmptyShadow = new HashSet<string>(StringComparer.Ordinal);

    internal static AstNode Rewrite(AstNode node, in Context ctx, ISet<string> shadowed)
    {
        switch (node)
        {
            case CallExpr call:
            {
                var target = call.Target;
                if (target is IdentifierExpr id
                    && ctx.LocalFunctions.Contains(id.Name)
                    && (!ctx.VariantNames.Contains(id.Name) || ctx.CallsFunction?.Invoke(call) == true)
                    && !shadowed.Contains(id.Name))
                {
                    target = new QualifiedIdentifierExpr([ctx.FunctionsClass, id.Name], id.Location);
                }
                else if (target is not IdentifierExpr and not QualifiedIdentifierExpr)
                {
                    target = Rewrite(target, ctx, shadowed);
                }
                var arguments = RewriteAll(call.Arguments, ctx, shadowed);
                return ReferenceEquals(target, call.Target) && ReferenceEquals(arguments, call.Arguments)
                    ? call
                    : call with { Target = target, Arguments = arguments };
            }

            case BinaryExpr bin:
            {
                var left = Rewrite(bin.Left, ctx, shadowed);
                var right = Rewrite(bin.Right, ctx, shadowed);
                return ReferenceEquals(left, bin.Left) && ReferenceEquals(right, bin.Right)
                    ? bin
                    : bin with { Left = left, Right = right };
            }

            case UnaryExpr un:
            {
                var operand = Rewrite(un.Operand, ctx, shadowed);
                return ReferenceEquals(operand, un.Operand) ? un : un with { Operand = operand };
            }

            case MemberAccessExpr ma:
            {
                var obj = Rewrite(ma.Object, ctx, shadowed);
                return ReferenceEquals(obj, ma.Object) ? ma : ma with { Object = obj };
            }

            case IndexExpr idx:
            {
                var collection = Rewrite(idx.Collection, ctx, shadowed);
                var index = Rewrite(idx.Index, ctx, shadowed);
                return ReferenceEquals(collection, idx.Collection) && ReferenceEquals(index, idx.Index)
                    ? idx
                    : idx with { Collection = collection, Index = index };
            }

            case ListExpr list:
            {
                var elements = RewriteAll(list.Elements, ctx, shadowed);
                return ReferenceEquals(elements, list.Elements) ? list : list with { Elements = elements };
            }

            case SomeExpr some:
            {
                var value = Rewrite(some.Value, ctx, shadowed);
                return ReferenceEquals(value, some.Value) ? some : some with { Value = value };
            }

            case IfExpr ife:
            {
                var condition = Rewrite(ife.Condition, ctx, shadowed);
                var thenBranch = Rewrite(ife.ThenBranch, ctx, shadowed);
                var elseBranch = Rewrite(ife.ElseBranch, ctx, shadowed);
                return ReferenceEquals(condition, ife.Condition)
                       && ReferenceEquals(thenBranch, ife.ThenBranch)
                       && ReferenceEquals(elseBranch, ife.ElseBranch)
                    ? ife
                    : ife with { Condition = condition, ThenBranch = thenBranch, ElseBranch = elseBranch };
            }

            case WithExpr withExpr:
            {
                var @base = Rewrite(withExpr.Base, ctx, shadowed);
                var assignments = RewriteAll(withExpr.Assignments, ctx, shadowed);
                return ReferenceEquals(@base, withExpr.Base) && ReferenceEquals(assignments, withExpr.Assignments)
                    ? withExpr
                    : withExpr with { Base = @base, Assignments = assignments };
            }

            case ConstructExpr ctor:
            {
                List<FieldAssignment>? rewritten = null;
                for (var i = 0; i < ctor.Assignments.Count; i++)
                {
                    var next = (FieldAssignment)Rewrite(ctor.Assignments[i], ctx, shadowed);
                    if (!ReferenceEquals(next, ctor.Assignments[i]))
                        rewritten ??= new List<FieldAssignment>(ctor.Assignments);
                    if (rewritten is not null)
                        rewritten[i] = next;
                }
                return rewritten is null ? ctor : ctor with { Assignments = rewritten };
            }

            case FieldAssignment fa:
            {
                var value = Rewrite(fa.Value, ctx, shadowed);
                return ReferenceEquals(value, fa.Value) ? fa : fa with { Value = value };
            }

            case IndexedFieldAssignment ifa:
            {
                List<PathSegment>? segments = null;
                for (var i = 0; i < ifa.Segments.Count; i++)
                {
                    var segment = ifa.Segments[i];
                    if (segment.Index is not null)
                    {
                        var index = Rewrite(segment.Index, ctx, shadowed);
                        if (!ReferenceEquals(index, segment.Index))
                        {
                            segments ??= new List<PathSegment>(ifa.Segments);
                            segments[i] = segment with { Index = index };
                        }
                    }
                }
                var ifaValue = Rewrite(ifa.Value, ctx, shadowed);
                return segments is null && ReferenceEquals(ifaValue, ifa.Value)
                    ? ifa
                    : ifa with { Segments = segments ?? ifa.Segments, Value = ifaValue };
            }

            case RoundedExpr rounded:
            {
                var operand = Rewrite(rounded.Operand, ctx, shadowed);
                return ReferenceEquals(operand, rounded.Operand) ? rounded : rounded with { Operand = operand };
            }

            case LambdaExpr lambda:
            {
                // The parameter shadows a same-named sibling for the body.
                var body = Rewrite(lambda.Body, ctx, Extend(shadowed, lambda.Parameter));
                return ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };
            }

            case MatchExpr match:
            {
                var subject = Rewrite(match.Subject, ctx, shadowed);
                List<MatchArm>? arms = null;
                for (var i = 0; i < match.Arms.Count; i++)
                {
                    var arm = match.Arms[i];
                    var armShadow = Extend(shadowed, ctx.ArmBinders(match, i));
                    var guard = arm.Guard is null ? null : Rewrite(arm.Guard, ctx, armShadow);
                    var body = Rewrite(arm.Body, ctx, armShadow);
                    if (!ReferenceEquals(guard, arm.Guard) || !ReferenceEquals(body, arm.Body))
                    {
                        arms ??= new List<MatchArm>(match.Arms);
                        arms[i] = arm with { Guard = guard, Body = body };
                    }
                }
                return ReferenceEquals(subject, match.Subject) && arms is null
                    ? match
                    : match with { Subject = subject, Arms = arms ?? match.Arms };
            }

            case TableExpr table:
            {
                var inputVars = RewriteAll(table.InputVars, ctx, shadowed);
                List<TableRow>? rows = null;
                for (var i = 0; i < table.Rows.Count; i++)
                {
                    var row = table.Rows[i];
                    var rowShadow = Extend(shadowed, ctx.ArmBinders(table, i));
                    var result = Rewrite(row.Result, ctx, rowShadow);
                    if (!ReferenceEquals(result, row.Result))
                    {
                        rows ??= new List<TableRow>(table.Rows);
                        rows[i] = row with { Result = result };
                    }
                }
                return ReferenceEquals(inputVars, table.InputVars) && rows is null
                    ? table
                    : table with { InputVars = inputVars, Rows = rows ?? table.Rows };
            }

            case Block block:
            {
                var blockShadow = shadowed;
                List<AstNode>? statements = null;
                for (var i = 0; i < block.Statements.Count; i++)
                {
                    var statement = block.Statements[i];
                    AstNode next;
                    if (statement is LetStatement let)
                    {
                        var value = Rewrite(let.Value, ctx, blockShadow);
                        next = ReferenceEquals(value, let.Value) ? let : let with { Value = value };
                        blockShadow = Extend(blockShadow, let.Name);
                    }
                    else
                    {
                        next = Rewrite(statement, ctx, blockShadow);
                    }
                    if (!ReferenceEquals(next, statement))
                        statements ??= new List<AstNode>(block.Statements);
                    if (statements is not null)
                        statements[i] = next;
                }
                var trailing = block.TrailingExpr is null
                    ? null
                    : Rewrite(block.TrailingExpr, ctx, blockShadow);
                return statements is null && ReferenceEquals(trailing, block.TrailingExpr)
                    ? block
                    : block with { Statements = statements ?? block.Statements, TrailingExpr = trailing };
            }

            case ExprStatement es:
            {
                var expression = Rewrite(es.Expression, ctx, shadowed);
                return ReferenceEquals(expression, es.Expression) ? es : es with { Expression = expression };
            }

            case ReturnStatement ret:
            {
                var value = Rewrite(ret.Value, ctx, shadowed);
                return ReferenceEquals(value, ret.Value) ? ret : ret with { Value = value };
            }

            case IfStatement ifs:
            {
                var condition = Rewrite(ifs.Condition, ctx, shadowed);
                var thenBlock = (Block)Rewrite(ifs.ThenBlock, ctx, shadowed);
                var elseBlock = ifs.ElseBlock is null ? null : (Block)Rewrite(ifs.ElseBlock, ctx, shadowed);
                return ReferenceEquals(condition, ifs.Condition)
                       && ReferenceEquals(thenBlock, ifs.ThenBlock)
                       && ReferenceEquals(elseBlock, ifs.ElseBlock)
                    ? ifs
                    : ifs with { Condition = condition, ThenBlock = thenBlock, ElseBlock = elseBlock };
            }

            // Leaves: nothing to qualify, nothing bound.
            case LiteralExpr:
            case IdentifierExpr:
            case QualifiedIdentifierExpr:
            case NoneExpr:
            case ItExpr:
                return node;

            // Anything else is declined WHOLE — see the class remarks.
            default:
                return node;
        }
    }

    private static IReadOnlyList<AstNode> RewriteAll(
        IReadOnlyList<AstNode> nodes, in Context ctx, ISet<string> shadowed)
    {
        List<AstNode>? rewritten = null;
        for (var i = 0; i < nodes.Count; i++)
        {
            var next = Rewrite(nodes[i], ctx, shadowed);
            if (!ReferenceEquals(next, nodes[i]))
                rewritten ??= new List<AstNode>(nodes);
            if (rewritten is not null)
                rewritten[i] = next;
        }
        return rewritten ?? nodes;
    }

    private static ISet<string> Extend(ISet<string> shadowed, string name)
    {
        if (shadowed.Contains(name)) return shadowed;
        var next = new HashSet<string>(shadowed, StringComparer.Ordinal) { name };
        return next;
    }

    private static ISet<string> Extend(ISet<string> shadowed, IEnumerable<string> names)
    {
        HashSet<string>? next = null;
        foreach (var name in names)
        {
            if (shadowed.Contains(name) && next is null) continue;
            next ??= new HashSet<string>(shadowed, StringComparer.Ordinal);
            next.Add(name);
        }
        return next ?? shadowed;
    }
}
