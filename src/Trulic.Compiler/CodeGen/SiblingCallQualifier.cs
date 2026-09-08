using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Qualifies a bare call to a SIBLING function of the module into the emitted
/// functions class, inside the verify-row expressions <see cref="ManifestEmitter"/>
/// lowers (#663). The manifest is a static class of its own, so a bare
/// <c>Bump(4)</c> in a row's input or expected expression named nothing there:
/// the row analysed clean and failed the host compile (TRULIC0001 at verify
/// time). Predicates inside <c>is { … }</c> already get this qualification from
/// <see cref="ManifestEmitter.RootSubjectMembers"/>; this walk covers the value
/// positions — inputs, equality/emits expectations, and pattern-item field
/// values.
/// <para>
/// Guarded the #593 way — determine positively, or decline:
/// <list type="bullet">
///   <item>only a call whose target is a BARE identifier that names a
///   module-level function is qualified; a dotted target's head may be a value
///   (a member path), so it is never touched;</item>
///   <item>a name that any visible union/error also declares as a VARIANT is
///   declined up front — a bare <c>Ready(1)</c> with identical syntax is a
///   payload variant construction, and qualifying it would re-bind it;</item>
///   <item>a binding in scope at the call site (lambda parameter, match-arm or
///   table-row payload binding, <c>let</c> local — read through the binder's
///   own reader, <see cref="ExpressionTypes.ArmBoundNames"/>) shadows the
///   sibling and declines the rewrite for that scope (#616's failure mode is a
///   silently re-bound reference);</item>
///   <item>a node kind this walk does not positively model is declined WHOLE —
///   returned unchanged, children unvisited — because an unmodeled construct
///   could bind names; the sibling call inside it stays bare and fails loudly
///   at the host compiler, exactly the pre-#663 behavior.</item>
/// </list>
/// Match-arm and table-row PATTERNS are never rewritten: a pattern
/// <c>Variant(binding)</c> is syntactically a call but binds, it does not
/// invoke.
/// </para>
/// </summary>
internal static class SiblingCallQualifier
{
    /// <summary>The module-level facts the rewrite needs: the sibling function
    /// names, the emitted functions class they resolve in, and the visible
    /// variant names that veto a qualification.</summary>
    internal readonly struct Context
    {
        public Context(ISet<string> localFunctions, ISet<string> variantNames, string functionsClass)
        {
            LocalFunctions = localFunctions;
            VariantNames = variantNames;
            FunctionsClass = functionsClass;
        }

        public ISet<string> LocalFunctions { get; }
        public ISet<string> VariantNames { get; }
        public string FunctionsClass { get; }

        public static Context For(ModuleDecl module, VariantDomainIndex visibleDomains, string functionsClass)
        {
            var functions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var decl in module.Declarations)
                if (decl is FunctionDecl f)
                    functions.Add(f.Name);
            var variants = new HashSet<string>(StringComparer.Ordinal);
            foreach (var domain in visibleDomains.Domains)
                foreach (var variant in domain.EffectiveVariants)
                    variants.Add(variant.Name);
            return new Context(functions, variants, functionsClass);
        }
    }

    /// <summary>Rewrites a function or projection verify row: every input and
    /// the expectation's value positions.</summary>
    public static VerifyAssertion RewriteRow(VerifyAssertion assertion, in Context ctx)
    {
        var inputs = RewriteAll(assertion.Inputs, ctx, EmptyShadow);
        var expected = RewriteExpectation(assertion.Expected, ctx);
        return ReferenceEquals(inputs, assertion.Inputs) && ReferenceEquals(expected, assertion.Expected)
            ? assertion
            : assertion with { Inputs = inputs, Expected = expected };
    }

    /// <summary>Rewrites a transition verify row. The row's shape is a call to
    /// the TRANSITION (<c>Go(Doc.Start, …)</c>) whose target names the
    /// transition entry, not a function — <see cref="ManifestEmitter"/> reads
    /// that name back off the identifier — so only the call's ARGUMENTS and the
    /// expectation are rewritten.</summary>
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

    /// <summary>
    /// Rewrites the expectation's VALUE positions: the equality value, the
    /// <c>emits [ … ]</c> events, <c>is { Field: value }</c> field values, and
    /// the <c>rejects</c> value. Predicates are owned by
    /// <see cref="ManifestEmitter.RootSubjectMembers"/> (which already qualifies
    /// bare local calls) and are not touched here.
    /// <para>
    /// A <c>rejects</c> payload is a value position like any other, so a sibling
    /// call written in one (<c>rejects Err.Bad(Bump(-2))</c>) needs the same
    /// qualifier. Its HEAD is a member, and <see cref="RewriteRejection"/> keeps
    /// the rewrite off it by POSITION.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// A rejection expectation: its HEAD names an error member and its payload
    /// is an ordinary value position. Both facts are decided BY POSITION.
    /// <para>
    /// The head is left alone because of where it sits, so a member is safe here
    /// whatever else shares its spelling. The payload is walked with the
    /// variant-name decline OFF, because that decline exists for the head — it
    /// reads "a bare <c>Ready(1)</c> is a payload variant construction" — and
    /// inside the payload the member meaning is already spent. Leaving the
    /// decline on there left a nested sibling call bare while
    /// <c>ExpressionEmitter</c> lowered the same node as a CALL, so the two
    /// disagreed and the manifest named a symbol nothing binds.
    /// </para>
    /// <para>
    /// The cost is stated rather than hidden: a payload value that is itself a
    /// bare positional variant construction, whose variant shares a name with a
    /// module-level function, is qualified into the functions class. The emitter
    /// lowers that same node as a call, so the rewrite now AGREES with it.
    /// </para>
    /// </summary>
    private static AstNode RewriteRejection(AstNode value, in Context ctx)
    {
        var payloadCtx = new Context(ctx.LocalFunctions, EmptyShadow, ctx.FunctionsClass);
        switch (value)
        {
            case CallExpr call:
            {
                var arguments = RewriteAll(call.Arguments, payloadCtx, EmptyShadow);
                return ReferenceEquals(arguments, call.Arguments)
                    ? call
                    : call with { Arguments = arguments };
            }

            case ConstructExpr ctor:
            {
                List<FieldAssignment>? rewritten = null;
                for (var i = 0; i < ctor.Assignments.Count; i++)
                {
                    var next = (FieldAssignment)Rewrite(ctor.Assignments[i], payloadCtx, EmptyShadow);
                    if (!ReferenceEquals(next, ctor.Assignments[i]))
                        rewritten ??= new List<FieldAssignment>(ctor.Assignments);
                    if (rewritten is not null)
                        rewritten[i] = next;
                }
                return rewritten is null ? ctor : ctor with { Assignments = rewritten };
            }

            // A bare or qualified member carries no payload, so there is
            // nothing under it to rewrite.
            default:
                return value;
        }
    }

    private static readonly ISet<string> EmptyShadow = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The recursive rewrite. <paramref name="shadowed"/> carries every name a
    /// binder between the row root and this position has bound; a call head in
    /// that set belongs to the binding, never the sibling. Returns the ORIGINAL
    /// node (reference-equal) whenever nothing under it qualifies, so an
    /// untouched row emits byte-identically.
    /// </summary>
    internal static AstNode Rewrite(AstNode node, in Context ctx, ISet<string> shadowed)
    {
        switch (node)
        {
            case CallExpr call:
            {
                var target = call.Target;
                if (target is IdentifierExpr id
                    && ctx.LocalFunctions.Contains(id.Name)
                    && !ctx.VariantNames.Contains(id.Name)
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

            case RoundedDivisionExpr rd:
            {
                var left = Rewrite(rd.Left, ctx, shadowed);
                var right = Rewrite(rd.Right, ctx, shadowed);
                return ReferenceEquals(left, rd.Left) && ReferenceEquals(right, rd.Right)
                    ? rd
                    : rd with { Left = left, Right = right };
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
                    // The pattern binds (never invokes) — it is not rewritten;
                    // its bindings shadow the guard and body.
                    var armShadow = Extend(shadowed, ExpressionTypes.ArmBoundNames(arm.Pattern));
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
                    var rowShadow = shadowed;
                    foreach (var pattern in row.Patterns)
                        rowShadow = Extend(rowShadow, ExpressionTypes.ArmBoundNames(pattern));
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
                // Lets shadow onward within the block, so statements are
                // threaded in order.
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
